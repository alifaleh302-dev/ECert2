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
                Title = mirroredContentTitle,
                Slug = $"mirrored-{marker}",
                Body = "نص المحتوى المُرحّل.",
                Status = ContentStatuses.Published,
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
    public async Task Public_index_uses_search_and_ignores_retired_type_queries()
    {
        var marker = Guid.NewGuid().ToString("N")[..8];
        var newsTitle = ContentTestSupport.Unique($"خبر فريد {marker}");
        var otherTitle = ContentTestSupport.Unique($"نص مستقل");
        await ContentTestSupport.InsertContentAsync(_fixture.Factory, newsTitle);
        await ContentTestSupport.InsertContentAsync(_fixture.Factory, otherTitle);
        var anonymous = AppClient.Create(_fixture.Factory);
        var html = System.Net.WebUtility.HtmlDecode(await anonymous.GetStringAsync($"/Posts?type=Announcement&search={marker}"));
        Assert.Contains(newsTitle, html);
        Assert.DoesNotContain(otherTitle, html);
        Assert.DoesNotContain("name=\"type\"", html);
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
    public async Task Portal_events_show_live_public_posts_without_editorial_metadata_controls()
    {
        var phone = ContentTestSupport.NewPhone();
        await _fixture.Factory.SeedPortalStudentAsync(phone, fullName: "طالب الأحداث المحتوى");
        var live = ContentTestSupport.Unique("منشور عام");
        var draft = ContentTestSupport.Unique("مسودة خاصة");
        await ContentTestSupport.InsertContentAsync(_fixture.Factory, live);
        var draftId = await ContentTestSupport.InsertContentAsync(_fixture.Factory, draft, item => item.Status = ContentStatuses.Draft);
        var client = await SignInPortalAsync(phone);
        var html = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/portal/events"));
        Assert.Contains("الأخبار والإعلانات", html);
        Assert.Contains(live, html);
        Assert.DoesNotContain(draft, html);
        Assert.DoesNotContain("تصفية حسب نوع الخبر", html);
        Assert.DoesNotContain("data-priority=", html);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/portal/content/{draftId}")).StatusCode);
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
