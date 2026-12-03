using ECert.Models;
using ECert.Services;
using ECert.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ECert.Tests;

/// <summary>
/// Covers the «مخصص لك» feed, its explicit ranking, the enrolled-course exclusion and the
/// per-student content read markers that feed both the feed and the admin analytics.
/// </summary>
[Collection(AppCollection.Name)]
public class PortalPersonalizationTests
{
    private readonly AppFixture _fixture;

    public PortalPersonalizationTests(AppFixture fixture) => _fixture = fixture;

    private TestAppFactory Factory => _fixture.Factory;

    [Fact]
    public async Task Personalized_feed_ranks_alerts_audience_interest_and_excludes_enrolled_courses()
    {
        var marker = Guid.NewGuid().ToString("N")[..8];
        var courseCategoryName = $"تطوير الويب {marker}";
        var courseCategoryId = await Factory.CreateCategoryAsync(courseCategoryName);
        var otherCategoryId = await Factory.CreateCategoryAsync($"فئة أخرى {marker}");
        var enrolledCourseId = await Factory.CreateCourseInCategoryAsync($"دورة مسجلة {marker}", courseCategoryId);
        var suggestedCourseId = await Factory.CreateCourseInCategoryAsync($"دورة مقترحة {marker}", courseCategoryId);
        var otherCourseId = await Factory.CreateCourseInCategoryAsync($"دورة أخرى {marker}", otherCategoryId);

        await CreatePublishedBatchAsync(enrolledCourseId, marker);
        await CreatePublishedBatchAsync(suggestedCourseId, marker);
        await CreatePublishedBatchAsync(otherCourseId, marker);

        var phone = ContentTestSupport.NewPhone();
        var seed = await Factory.SeedPortalStudentAsync(
            phone, fullName: "طالب التخصيص", courseId: enrolledCourseId);

        var contentCategoryId = await CreateContentCategoryAsync(courseCategoryName);
        var pinnedTitle = ContentTestSupport.Unique("تنبيه عاجل");
        var courseTitle = ContentTestSupport.Unique("محتوى الدورة");
        var categoryTitle = ContentTestSupport.Unique("محتوى الفئة");
        var interestTitle = ContentTestSupport.Unique("محتوى الاهتمام");
        var generalTitle = ContentTestSupport.Unique("محتوى عام");
        var foreignTitle = ContentTestSupport.Unique("محتوى دورة أخرى");

        var pinnedId = await InsertContentAsync(pinnedTitle, item =>
        {
            item.Type = ContentTypes.Alert;
            item.Priority = ContentPriorities.Urgent;
            item.IsPinned = true;
            item.PublishAt = DateTime.Now.AddMinutes(-1);
        });
        var courseContentId = await InsertContentAsync(courseTitle, item =>
        {
            item.AudienceType = ContentAudienceTypes.Course;
            item.AudienceId = enrolledCourseId;
            item.PublishAt = DateTime.Now.AddMinutes(-2);
        });
        await InsertContentAsync(categoryTitle, item =>
        {
            item.AudienceType = ContentAudienceTypes.Category;
            item.AudienceId = courseCategoryId;
            item.PublishAt = DateTime.Now.AddMinutes(-3);
        });
        var interestContentId = await InsertCategorizedContentAsync(interestTitle, contentCategoryId, item =>
        {
            item.AudienceType = ContentAudienceTypes.All;
            item.PublishAt = DateTime.Now.AddMinutes(-4);
        });
        await InsertContentAsync(generalTitle, item =>
        {
            item.AudienceType = ContentAudienceTypes.All;
            item.PublishAt = DateTime.Now.AddMinutes(-5);
        });
        await InsertContentAsync(foreignTitle, item =>
        {
            item.AudienceType = ContentAudienceTypes.Course;
            item.AudienceId = otherCourseId;
            item.PublishAt = DateTime.Now.AddMinutes(-1);
        });

        using var scope = Factory.Services.CreateScope();
        var portal = scope.ServiceProvider.GetRequiredService<StudentPortalService>();
        var content = scope.ServiceProvider.GetRequiredService<IContentQueryService>();

        var feed = await portal.GetPersonalizedFeedAsync(seed.StudentId, take: 50);
        var titles = feed.Select(card => card.Title).ToList();

        var pinnedCard = feed.First(card => card.Title == pinnedTitle);
        Assert.True(pinnedCard.IsPriorityAlert);
        Assert.True(Index(titles, pinnedTitle) < Index(titles, courseTitle),
            "a pinned urgent alert must rank above targeted content");

        Assert.True(Index(titles, courseTitle) < Index(titles, categoryTitle),
            "course-targeted content must rank above category-targeted content");
        Assert.True(Index(titles, categoryTitle) < Index(titles, generalTitle),
            "category-targeted content must rank above general content");
        Assert.True(Index(titles, interestTitle) < Index(titles, generalTitle),
            "interest match must lift content above unrelated general content");

        Assert.DoesNotContain(foreignTitle, titles);

        var courseCard = feed.First(card => card.Title == courseTitle);
        Assert.Contains("دورة:", courseCard.Reason);
        Assert.Contains($"دورة مسجلة {marker}", courseCard.Reason);

        var interestCard = feed.First(card => card.Title == interestTitle);
        Assert.True(interestCard.InterestMatch);
        Assert.Contains("اهتماماتك", interestCard.Reason);
        Assert.False(interestCard.IsRead);

        Assert.Contains(feed, card => card.Kind == "course" && card.Title.Contains($"دورة مقترحة {marker}"));
        Assert.DoesNotContain(feed, card => card.Kind == "course" && card.Title.Contains($"دورة مسجلة {marker}"));

        await content.MarkReadAsync(seed.StudentId, interestContentId);
        var refreshed = await portal.GetPersonalizedFeedAsync(seed.StudentId, take: 50);
        Assert.True(refreshed.First(card => card.Title == interestTitle).IsRead);

        var readIds = await content.GetReadContentIdsAsync(seed.StudentId);
        Assert.Contains(interestContentId, readIds);
        Assert.DoesNotContain(pinnedId, readIds);
        Assert.DoesNotContain(courseContentId, readIds);
    }

    [Fact]
    public async Task Read_tracking_is_idempotent_and_scoped_to_the_student()
    {
        var marker = Guid.NewGuid().ToString("N")[..8];
        var courseId = await Factory.CreateCourseAsync($"دورة القراءة {marker}");
        var first = await Factory.SeedPortalStudentAsync(
            ContentTestSupport.NewPhone(), fullName: "قارئ أول", courseId: courseId);
        var second = await Factory.SeedPortalStudentAsync(
            ContentTestSupport.NewPhone(), fullName: "قارئ ثانٍ", courseId: courseId);

        var title = ContentTestSupport.Unique("محتوى يُقرأ");
        var itemId = await InsertContentAsync(title);
        var otherId = await InsertContentAsync(ContentTestSupport.Unique("محتوى آخر"));

        using var scope = Factory.Services.CreateScope();
        var content = scope.ServiceProvider.GetRequiredService<IContentQueryService>();

        Assert.True(await content.MarkReadAsync(first.StudentId, itemId));
        Assert.True(await content.MarkReadAsync(first.StudentId, itemId));
        Assert.Equal(1, await content.GetReadCountAsync(itemId));

        Assert.True(await content.MarkReadAsync(second.StudentId, itemId));
        Assert.Equal(2, await content.GetReadCountAsync(itemId));

        Assert.Contains(itemId, await content.GetReadContentIdsAsync(first.StudentId));
        Assert.Contains(itemId, await content.GetReadContentIdsAsync(second.StudentId));

        var scoped = await content.GetReadContentIdsAsync(first.StudentId, new[] { itemId, otherId });
        Assert.Contains(itemId, scoped);
        Assert.DoesNotContain(otherId, scoped);

        Assert.False(await content.MarkReadAsync(first.StudentId, 0));
        Assert.False(await content.MarkReadAsync(first.StudentId, 99_999_999));
    }

    [Fact]
    public async Task Portal_content_route_marks_read_for_students_and_not_for_anonymous_visitors()
    {
        var marker = Guid.NewGuid().ToString("N")[..8];
        var courseId = await Factory.CreateCourseAsync($"دورة مؤشر القراءة {marker}");
        var phone = ContentTestSupport.NewPhone();
        var seed = await Factory.SeedPortalStudentAsync(
            phone, fullName: "طالب المؤشر", courseId: courseId);

        var title = ContentTestSupport.Unique("محتوى البوابة");
        var slug = $"portal-read-{marker}";
        var itemId = await InsertContentAsync(title, item => item.Slug = slug);

        using var scope = Factory.Services.CreateScope();
        var content = scope.ServiceProvider.GetRequiredService<IContentQueryService>();
        var portal = scope.ServiceProvider.GetRequiredService<StudentPortalService>();
        Assert.Equal(0, await content.GetReadCountAsync(itemId));

        var anonymous = AppClient.Create(Factory);
        var publicDetails = await anonymous.GetAsync($"/Posts/Details/{slug}");
        Assert.Equal(System.Net.HttpStatusCode.OK, publicDetails.StatusCode);
        Assert.Equal(0, await content.GetReadCountAsync(itemId));

        var client = await SignInPortalAsync(phone);
        var eventsHtml = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/portal/events"));
        Assert.Contains(title, eventsHtml);
        Assert.Contains("جديد", eventsHtml);
        Assert.Contains("is-unread", eventsHtml);

        var opened = await client.GetAsync($"/portal/content/{itemId}");
        Assert.Equal(System.Net.HttpStatusCode.OK, opened.StatusCode);
        Assert.Equal($"/Posts/Details/{slug}", opened.RequestMessage?.RequestUri?.AbsolutePath);
        Assert.Equal(1, await content.GetReadCountAsync(itemId));

        var notices = await portal.GetNewsAsync(seed.StudentId, take: 100);
        Assert.True(notices.First(notice => notice.Title == title).IsRead);
    }

    [Fact]
    public async Task Offline_shell_caches_the_personalized_pages_and_guards_server_mutations()
    {
        var anonymous = AppClient.Create(Factory);

        var offlineJs = await anonymous.GetStringAsync("/js/portal-offline.js");
        Assert.Contains("/portal/events", offlineJs);
        Assert.Contains("/portal/notifications", offlineJs);
        Assert.Contains("data-portal-filter-scope", offlineJs);

        var serviceWorker = await anonymous.GetStringAsync("/sw.js");
        Assert.Contains("/portal/profile", serviceWorker);
        Assert.Contains("/portal/content/", serviceWorker);
        Assert.Contains("isCacheablePortalPage", serviceWorker);

        var marker = Guid.NewGuid().ToString("N")[..8];
        var courseId = await Factory.CreateCourseAsync($"دورة أوفلاين {marker}");
        var phone = ContentTestSupport.NewPhone();
        await Factory.SeedPortalStudentAsync(phone, fullName: "طالب أوفلاين", courseId: courseId);

        var title = ContentTestSupport.Unique("محتوى أوفلاين");
        var itemId = await InsertContentAsync(title);

        var client = await SignInPortalAsync(phone);
        var eventsHtml = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/portal/events"));
        Assert.Contains("data-portal-filter-scope=\"feed\"", eventsHtml);
        Assert.Contains("data-portal-list=\"feed\"", eventsHtml);
        Assert.Contains("data-role=\"search\"", eventsHtml);
        Assert.Contains("data-role=\"filter\"", eventsHtml);
        Assert.Contains("data-role=\"sort\"", eventsHtml);
        Assert.Contains($"/portal/content/{itemId}", eventsHtml);
        Assert.Contains("data-requires-network", eventsHtml);
    }

    private static int Index(IReadOnlyList<string> titles, string title)
    {
        for (var index = 0; index < titles.Count; index++)
        {
            if (titles[index] == title) return index;
        }

        Assert.Fail($"expected the feed to contain «{title}»");
        return -1;
    }

    private async Task<int> CreatePublishedBatchAsync(int courseId, string marker) =>
        await Factory.WithDbAsync(async db =>
        {
            var batch = new CourseBatch
            {
                CourseId = courseId,
                BatchCode = $"PZ-{marker}-{Guid.NewGuid().ToString("N")[..4]}",
                StartDate = DateTime.Now.AddDays(7),
                Status = BatchStatuses.Published,
                DeliveryMode = DeliveryModes.InPerson,
                Capacity = 20
            };
            db.CourseBatches.Add(batch);
            await db.SaveChangesAsync();
            return batch.BatchId;
        });

    private async Task<int> CreateContentCategoryAsync(string name) =>
        await Factory.WithDbAsync(async db =>
        {
            var category = new ContentCategory
            {
                Name = name,
                Slug = $"pz-cat-{Guid.NewGuid():N}",
                IsActive = true
            };
            db.ContentCategories.Add(category);
            await db.SaveChangesAsync();
            return category.Id;
        });

    private async Task<int> InsertContentAsync(string title, Action<ContentItem>? configure = null) =>
        await ContentTestSupport.InsertContentAsync(Factory, title, configure);

    private async Task<int> InsertCategorizedContentAsync(
        string title, int contentCategoryId, Action<ContentItem>? configure = null)
    {
        var id = await InsertContentAsync(title, configure);
        await Factory.WithDbAsync(async db =>
        {
            var slug = ContentCategoryTags.Slug(contentCategoryId);
            var tag = await db.ContentTags.FirstOrDefaultAsync(t => t.Slug == slug);
            if (tag is null)
            {
                tag = new ContentTag { Name = ContentCategoryTags.Name("اختبار"), Slug = slug };
                db.ContentTags.Add(tag);
                await db.SaveChangesAsync();
            }

            db.ContentItemTags.Add(new ContentItemTag { ContentItemId = id, ContentTagId = tag.Id });
            await db.SaveChangesAsync();
            return true;
        });
        return id;
    }

    private async Task<AppClient> SignInPortalAsync(string phone)
    {
        var client = AppClient.Create(Factory);
        var token = await client.FetchTokenAsync("/portal/login");
        var response = await client.PostFormWithTokenAsync(token, "/portal/login", new[]
        {
            new KeyValuePair<string, string>("Identifier", phone),
            new KeyValuePair<string, string>("Password", TestAppFactory.PortalPassword)
        });
        Assert.Equal("/portal", response.RequestMessage?.RequestUri?.AbsolutePath);
        return client;
    }
}
