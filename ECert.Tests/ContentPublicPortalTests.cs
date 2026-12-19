using System.Net;
using ECert.Models;
using ECert.Services;
using ECert.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ECert.Tests;

[Collection(AppCollection.Name)]
public class ContentPublicPortalTests
{
    private readonly AppFixture _fixture;

    public ContentPublicPortalTests(AppFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task Public_details_work_by_slug_and_legacy_id()
    {
        var marker = Guid.NewGuid().ToString("N")[..8];
        var slug = $"details-{marker}";
        var title = ContentTestSupport.Unique("تفاصيل بالرابط");
        await ContentTestSupport.InsertContentAsync(_fixture.Factory, title, item =>
        {
            item.Slug = slug;
            item.Status = ContentStatuses.Published;
            item.PublishAt = DateTime.Now.AddMinutes(-5);
        });

        var anonymous = AppClient.Create(_fixture.Factory);
        var bySlug = await anonymous.GetAsync($"/Posts/Details/{slug}");
        Assert.Equal(HttpStatusCode.OK, bySlug.StatusCode);
        Assert.Contains(title, System.Net.WebUtility.HtmlDecode(await bySlug.Content.ReadAsStringAsync()));

        var postTitle = ContentTestSupport.Unique("منشور قديم غير مرحّل");
        var postId = await _fixture.Factory.WithDbAsync(async db =>
        {
            var post = new Post
            {
                Title = postTitle,
                Content = "نص المنشور القديم.",
                PostType = "News",
                Status = "Published",
                Author = "اختبار",
                PublishedAt = DateTime.Now.AddMinutes(-1),
                CreatedAt = DateTime.Now.AddMinutes(-1)
            };
            db.Posts.Add(post);
            await db.SaveChangesAsync();
            return post.PostId;
        });

        var byLegacy = await anonymous.GetAsync($"/Posts/Details/{postId}");
        Assert.Equal(HttpStatusCode.OK, byLegacy.StatusCode);
        Assert.Contains(postTitle, System.Net.WebUtility.HtmlDecode(await byLegacy.Content.ReadAsStringAsync()));

        var mirroredPostTitle = ContentTestSupport.Unique("منشور مرحّل");
        var mirroredContentTitle = ContentTestSupport.Unique("محتوى مرحّل");
        var mirroredPostId = await _fixture.Factory.WithDbAsync(async db =>
        {
            var post = new Post
            {
                Title = mirroredPostTitle,
                Content = "نص المنشور المُرحّل.",
                PostType = "News",
                Status = "Published",
                Author = "اختبار",
                PublishedAt = DateTime.Now.AddMinutes(-1),
                CreatedAt = DateTime.Now.AddMinutes(-1)
            };
            db.Posts.Add(post);
            await db.SaveChangesAsync();

            db.ContentItems.Add(new ContentItem
            {
                Type = ContentTypes.News,
                Title = mirroredContentTitle,
                Slug = $"mirrored-{marker}",
                Body = "نص المحتوى المُرحّل.",
                Status = ContentStatuses.Published,
                AudienceType = ContentAudienceTypes.All,
                Priority = ContentPriorities.Normal,
                PublishAt = DateTime.Now.AddMinutes(-1),
                CreatedAt = DateTime.Now.AddMinutes(-1),
                LegacyPostId = post.PostId
            });
            await db.SaveChangesAsync();
            return post.PostId;
        });

        var byMirrored = await anonymous.GetAsync($"/Posts/Details/{mirroredPostId}");
        Assert.Equal(HttpStatusCode.OK, byMirrored.StatusCode);
        var mirroredHtml = System.Net.WebUtility.HtmlDecode(await byMirrored.Content.ReadAsStringAsync());
        Assert.Contains(mirroredContentTitle, mirroredHtml);
        Assert.DoesNotContain(mirroredPostTitle, mirroredHtml);
    }

    [Fact]
    public async Task Public_index_filters_by_type_and_search()
    {
        var marker = Guid.NewGuid().ToString("N")[..8];
        var newsTitle = ContentTestSupport.Unique($"خبر فريد {marker}");
        var announcementTitle = ContentTestSupport.Unique($"إعلان فريد {marker}");

        await ContentTestSupport.InsertContentAsync(_fixture.Factory, newsTitle, item =>
        {
            item.Type = ContentTypes.News;
            item.Status = ContentStatuses.Published;
            item.PublishAt = DateTime.Now.AddMinutes(-2);
        });
        await ContentTestSupport.InsertContentAsync(_fixture.Factory, announcementTitle, item =>
        {
            item.Type = ContentTypes.Announcement;
            item.Status = ContentStatuses.Published;
            item.PublishAt = DateTime.Now.AddMinutes(-2);
        });

        var anonymous = AppClient.Create(_fixture.Factory);
        var newsHtml = System.Net.WebUtility.HtmlDecode(
            await anonymous.GetStringAsync($"/Posts?type=News&search={marker}"));
        Assert.Contains(newsTitle, newsHtml);
        Assert.DoesNotContain(announcementTitle, newsHtml);

        var announcementHtml = System.Net.WebUtility.HtmlDecode(
            await anonymous.GetStringAsync($"/Posts?type=Announcement&search={marker}"));
        Assert.Contains(announcementTitle, announcementHtml);
        Assert.DoesNotContain(newsTitle, announcementHtml);

        var allHtml = System.Net.WebUtility.HtmlDecode(
            await anonymous.GetStringAsync($"/Posts?search={marker}"));
        Assert.Contains(newsTitle, allHtml);
        Assert.Contains(announcementTitle, allHtml);
        Assert.DoesNotContain(">إعلان</span>", allHtml);
        Assert.DoesNotContain(">خبر</span>", allHtml);
    }

    [Fact]
    public async Task Draft_review_archived_and_future_content_never_appear_publicly()
    {
        var marker = Guid.NewGuid().ToString("N")[..8];
        var draftTitle = ContentTestSupport.Unique("مسودة غير منشورة");
        var reviewTitle = ContentTestSupport.Unique("قيد المراجعة");
        var archivedTitle = ContentTestSupport.Unique("مؤرشف");
        var futureTitle = ContentTestSupport.Unique("مستقبلي");
        var draftSlug = $"draft-{marker}";
        var reviewSlug = $"review-{marker}";
        var archivedSlug = $"archived-{marker}";
        var futureSlug = $"future-{marker}";

        await ContentTestSupport.InsertContentAsync(_fixture.Factory, draftTitle, item =>
        {
            item.Slug = draftSlug;
            item.Status = ContentStatuses.Draft;
        });
        await ContentTestSupport.InsertContentAsync(_fixture.Factory, reviewTitle, item =>
        {
            item.Slug = reviewSlug;
            item.Status = ContentStatuses.InReview;
        });
        await ContentTestSupport.InsertContentAsync(_fixture.Factory, archivedTitle, item =>
        {
            item.Slug = archivedSlug;
            item.Status = ContentStatuses.Archived;
        });
        await ContentTestSupport.InsertContentAsync(_fixture.Factory, futureTitle, item =>
        {
            item.Slug = futureSlug;
            item.Status = ContentStatuses.Published;
            item.PublishAt = DateTime.Now.AddDays(2);
        });

        var anonymous = AppClient.Create(_fixture.Factory);
        var indexHtml = System.Net.WebUtility.HtmlDecode(await anonymous.GetStringAsync("/Posts"));
        Assert.DoesNotContain(draftTitle, indexHtml);
        Assert.DoesNotContain(reviewTitle, indexHtml);
        Assert.DoesNotContain(archivedTitle, indexHtml);
        Assert.DoesNotContain(futureTitle, indexHtml);

        foreach (var slug in new[] { draftSlug, reviewSlug, archivedSlug, futureSlug })
            Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync($"/Posts/Details/{slug}")).StatusCode);
    }

    [Fact]
    public async Task Portal_events_page_keeps_targeted_content_and_order_without_metadata_controls()
    {
        var marker = Guid.NewGuid().ToString("N")[..8];
        var categoryId = await _fixture.Factory.CreateCategoryAsync($"فئة أحداث {marker}");
        var courseId = await _fixture.Factory.CreateCourseInCategoryAsync($"دورة أحداث {marker}", categoryId);
        var phone = ContentTestSupport.NewPhone();
        var seed = await _fixture.Factory.SeedPortalStudentAsync(phone, fullName: "طالب الأحداث المحتوى", courseId: courseId);

        var urgentTitle = ContentTestSupport.Unique("تنبيه عاجل");
        var eventTitle = ContentTestSupport.Unique("فعالية قادمة");
        var targetedTitle = ContentTestSupport.Unique("إعلان للدورة");

        await ContentTestSupport.InsertContentAsync(_fixture.Factory, urgentTitle, item =>
        {
            item.Type = ContentTypes.Alert;
            item.Priority = ContentPriorities.Urgent;
            item.PublishAt = DateTime.Now.AddMinutes(-3);
        });
        await ContentTestSupport.InsertContentAsync(_fixture.Factory, eventTitle, item =>
        {
            item.Type = ContentTypes.Event;
            item.Priority = ContentPriorities.High;
            item.PublishAt = DateTime.Now.AddMinutes(-2);
        });
        await ContentTestSupport.InsertContentAsync(_fixture.Factory, targetedTitle, item =>
        {
            item.Type = ContentTypes.Announcement;
            item.AudienceType = ContentAudienceTypes.Course;
            item.AudienceId = courseId;
            item.PublishAt = DateTime.Now.AddMinutes(-1);
        });

        var client = await SignInPortalAsync(phone);
        var html = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/portal/events"));

        Assert.Contains("الأخبار والإعلانات", html);
        Assert.Contains(urgentTitle, html);
        Assert.Contains(eventTitle, html);
        Assert.Contains(targetedTitle, html);
        Assert.DoesNotContain("aria-label=\"تصفية حسب نوع الخبر\"", html);
        Assert.DoesNotContain("aria-label=\"تصفية حسب نوع البطاقة\"", html);
        Assert.DoesNotContain("data-priority=", html);
        var studentNews = await _fixture.Factory.WithDbAsync(db => db.ContentItems.AsNoTracking()
            .Where(c => c.Title == urgentTitle || c.Title == eventTitle || c.Title == targetedTitle)
            .ToListAsync());
        Assert.Contains(studentNews, n => n.Title == urgentTitle && n.Priority == ContentPriorities.Urgent);
        Assert.Contains(studentNews, n => n.Title == targetedTitle && n.AudienceId == courseId);
    }

    [Fact]
    public async Task Portal_feed_excludes_targeted_content_for_another_course()
    {
        var marker = Guid.NewGuid().ToString("N")[..8];
        var categoryId = await _fixture.Factory.CreateCategoryAsync($"فئة عزل {marker}");
        var ownCourseId = await _fixture.Factory.CreateCourseInCategoryAsync($"دورة الطالب {marker}", categoryId);
        var otherCourseId = await _fixture.Factory.CreateCourseInCategoryAsync($"دورة أخرى {marker}", categoryId);
        var phone = ContentTestSupport.NewPhone();
        var seed = await _fixture.Factory.SeedPortalStudentAsync(phone, fullName: "طالب العزل", courseId: ownCourseId);

        var ownTitle = ContentTestSupport.Unique("محتوى دورتي");
        var otherTitle = ContentTestSupport.Unique("محتوى دورة أخرى");
        await ContentTestSupport.InsertContentAsync(_fixture.Factory, ownTitle, item =>
        {
            item.AudienceType = ContentAudienceTypes.Course;
            item.AudienceId = ownCourseId;
        });
        await ContentTestSupport.InsertContentAsync(_fixture.Factory, otherTitle, item =>
        {
            item.AudienceType = ContentAudienceTypes.Course;
            item.AudienceId = otherCourseId;
        });

        using var scope = _fixture.Factory.Services.CreateScope();
        var portal = scope.ServiceProvider.GetRequiredService<StudentPortalService>();
        var news = await portal.GetNewsAsync(seed.StudentId, take: 100);
        Assert.Contains(news, n => n.Title == ownTitle);
        Assert.DoesNotContain(news, n => n.Title == otherTitle);
    }

    private async Task<AppClient> SignInPortalAsync(string phone)
    {
        var client = AppClient.Create(_fixture.Factory);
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
