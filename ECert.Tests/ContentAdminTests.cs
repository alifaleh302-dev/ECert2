using System.Net;
using ECert.Data;
using ECert.Models;
using ECert.Services;
using ECert.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ECert.Tests;

[Collection(AppCollection.Name)]
public class ContentAdminTests
{
    private readonly AppFixture _fixture;

    public ContentAdminTests(AppFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task Content_workspace_requires_permissions_for_reads_and_writes()
    {
        var viewUser = await ContentTestSupport.CreateUserWithRoleAsync(_fixture, AdminPermissions.ViewContent);
        var viewClient = await ContentTestSupport.SignInAsync(_fixture, viewUser.Username, viewUser.Password);
        Assert.True(await viewClient.CanOpenAsync("/Content"));
        Assert.True(await viewClient.IsDeniedAsync("/Content/Create"));
        var denied = await viewClient.PostFormAsync("/Content", "/Content/Create",
            ContentTestSupport.ContentFields(ContentTestSupport.Unique("مرفوض")));
        Assert.True(AppClient.IsDenied(denied));

        var manageUser = await ContentTestSupport.CreateUserWithRoleAsync(_fixture, AdminPermissions.ManageContent);
        var manageClient = await ContentTestSupport.SignInAsync(_fixture, manageUser.Username, manageUser.Password);
        Assert.True(await manageClient.CanOpenAsync("/Content/Create"));
        Assert.True(await manageClient.CanOpenAsync("/Content/Categories"));
        Assert.True(await manageClient.CanOpenAsync("/Content/Categories/Create"));

        var title = ContentTestSupport.Unique("محتوى بصلاحية");
        var id = await ContentTestSupport.CreateContentViaHttpAsync(manageClient, _fixture.Factory, title);
        Assert.True(await manageClient.CanOpenAsync($"/Content/Edit/{id}"));

        var noContentUser = await ContentTestSupport.CreateUserWithRoleAsync(_fixture, AdminPermissions.ManageUsers);
        var noContentClient = await ContentTestSupport.SignInAsync(_fixture, noContentUser.Username, noContentUser.Password);
        Assert.True(await noContentClient.IsDeniedAsync("/Content"));
    }

    [Fact]
    public async Task Draft_review_publish_workflow_enforces_transitions_and_audits()
    {
        var admin = await ContentTestSupport.SignInAdminAsync(_fixture);
        var title = ContentTestSupport.Unique("مسار تحريري");
        var id = await ContentTestSupport.CreateContentViaHttpAsync(admin, _fixture.Factory, title, body: "نص كامل للمحتوى");

        Assert.Equal(ContentStatuses.Draft, (await ContentTestSupport.GetContentAsync(_fixture.Factory, id)).Status);

        await ContentTestSupport.PostActionAsync(admin, "Approve", id);
        Assert.Equal(ContentStatuses.Draft, (await ContentTestSupport.GetContentAsync(_fixture.Factory, id)).Status);

        await ContentTestSupport.PostActionAsync(admin, "SubmitForReview", id);
        Assert.Equal(ContentStatuses.InReview, (await ContentTestSupport.GetContentAsync(_fixture.Factory, id)).Status);

        await ContentTestSupport.PostActionAsync(admin, "ReturnToDraft", id);
        Assert.Equal(ContentStatuses.Draft, (await ContentTestSupport.GetContentAsync(_fixture.Factory, id)).Status);

        await ContentTestSupport.PostActionAsync(admin, "SubmitForReview", id);
        await ContentTestSupport.PostActionAsync(admin, "Approve", id);
        Assert.Equal(ContentStatuses.Published, (await ContentTestSupport.GetContentAsync(_fixture.Factory, id)).Status);

        await ContentTestSupport.PostActionAsync(admin, "SubmitForReview", id);
        Assert.Equal(ContentStatuses.Published, (await ContentTestSupport.GetContentAsync(_fixture.Factory, id)).Status);

        var auditCount = await _fixture.Factory.WithDbAsync(db => db.AuditLogs.CountAsync(a =>
            a.EntityType == "ContentItem" && a.EntityId == id && a.Action == "ContentStatusChange"));
        Assert.True(auditCount >= 4, $"expected at least 4 status audit rows, got {auditCount}");
    }

    [Fact]
    public async Task Composer_persists_formatting_and_keeps_public_view_hidden_until_approval()
    {
        var admin = await ContentTestSupport.SignInAdminAsync(_fixture);
        var anonymous = AppClient.Create(_fixture.Factory);
        var title = ContentTestSupport.Unique("محرر المنشور");
        var createHtml = await admin.GetStringAsync("/Content/Create");
        Assert.DoesNotContain("name=\"Type\"", createHtml);
        Assert.DoesNotContain("name=\"AudienceType\"", createHtml);
        Assert.DoesNotContain("name=\"CategoryId\"", createHtml);
        Assert.DoesNotContain("name=\"NewTags\"", createHtml);
        Assert.DoesNotContain("name=\"TagIds\"", createHtml);
        var fields = new Dictionary<string, string>
        {
            ["MediaComposer"] = "true",
            ["Title"] = title,
            ["Body"] = "النص للمراجعة",
            ["BodyMarkup"] = "<body-v1><p>النص <strong>للمراجعة</strong></p></body-v1>",
            ["submitAction"] = "review"
        };

        var response = await admin.PostFormAsync("/Content/Create", "/Content/Create", fields);
        response.EnsureSuccessStatusCode();
        var item = await _fixture.Factory.WithDbAsync(db => db.ContentItems.SingleAsync(c => c.Title == title));
        Assert.Equal("النص للمراجعة", item.Body);
        Assert.Equal(ContentTypes.Announcement, item.Type);
        Assert.Equal(ContentAudienceTypes.All, item.AudienceType);
        Assert.Null(item.AudienceId);
        Assert.Equal(ContentStatuses.InReview, item.Status);
        Assert.Contains("<strong>", item.BodyMarkup);
        Assert.Contains("<strong>", await admin.GetStringAsync($"/Content/Details/{item.Id}"));
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync($"/Posts/Details/{item.Slug}")).StatusCode);

        await ContentTestSupport.PostActionAsync(admin, "Approve", item.Id);
        var html = WebUtility.HtmlDecode(await anonymous.GetStringAsync($"/Posts/Details/{item.Slug}"));
        Assert.Contains("<strong>للمراجعة</strong>", html);
        Assert.DoesNotContain(">إعلان</span>", html);
    }

    [Fact]
    public async Task Simplified_edit_preserves_legacy_metadata_permalink_and_cover_until_explicitly_removed()
    {
        var admin = await ContentTestSupport.SignInAdminAsync(_fixture);
        var title = ContentTestSupport.Unique("خبر سابق");
        var category = await ContentTestSupport.CreateCategoryViaHttpAsync(admin, _fixture.Factory,
            ContentTestSupport.Unique("تصنيف سابق"), $"category-{Guid.NewGuid():N}");
        var slug = $"old-{Guid.NewGuid():N}";
        var id = await ContentTestSupport.CreateContentViaHttpAsync(admin, _fixture.Factory, title,
            slug: slug, type: ContentTypes.News, audienceType: ContentAudienceTypes.Category,
            categoryId: category, audienceCategoryId: category, priority: ContentPriorities.Urgent,
            isPinned: true, publishAt: DateTime.Now.AddDays(2), expireAt: DateTime.Now.AddDays(3),
            newTags: ContentTestSupport.Unique("وسم سابق"));
        var old = await _fixture.Factory.WithDbAsync(async db =>
        {
            var item = await db.ContentItems.Include(c => c.Tags).SingleAsync(c => c.Id == id);
            item.CoverImageUrl = "/uploads/content/existing-cover.png";
            item.Summary = "ملخص سابق";
            await db.SaveChangesAsync();
            return item;
        });
        var post = new Dictionary<string, string>
        {
            ["MediaComposer"] = "true",
            ["Title"] = title + " بعد التعديل",
            ["Body"] = "النص بعد التعديل",
            ["submitAction"] = "save"
        };
        var path = $"/Content/Edit/{id}";
        var response = await admin.PostFormAsync(path, path, post);
        response.EnsureSuccessStatusCode();
        var edited = await _fixture.Factory.WithDbAsync(db => db.ContentItems.Include(c => c.Tags).SingleAsync(c => c.Id == id));
        Assert.Equal(post["Title"], edited.Title);
        Assert.Equal(post["Body"], edited.Body);
        Assert.Equal(old.Type, edited.Type);
        Assert.Equal(old.Summary, edited.Summary);
        Assert.Equal(old.Slug, edited.Slug);
        Assert.Equal(old.AudienceType, edited.AudienceType);
        Assert.Equal(old.AudienceId, edited.AudienceId);
        Assert.Equal(old.CoverImageUrl, edited.CoverImageUrl);
        Assert.Equal(old.Priority, edited.Priority);
        Assert.Equal(old.IsPinned, edited.IsPinned);
        Assert.Equal(old.PublishAt, edited.PublishAt);
        Assert.Equal(old.ExpireAt, edited.ExpireAt);
        Assert.NotEmpty(old.Tags);
        Assert.Equal(old.Tags.Select(t => t.ContentTagId).Order(), edited.Tags.Select(t => t.ContentTagId).Order());

        post["RemoveCover"] = "true";
        response = await admin.PostFormAsync(path, path, post);
        response.EnsureSuccessStatusCode();
        Assert.Null(await _fixture.Factory.WithDbAsync(db => db.ContentItems.Where(c => c.Id == id)
            .Select(c => c.CoverImageUrl).SingleAsync()));
    }

    [Fact]
    public async Task Scheduled_content_is_hidden_before_publish_and_visible_after()
    {
        var admin = await ContentTestSupport.SignInAdminAsync(_fixture);
        var title = ContentTestSupport.Unique("محتوى مجدول");
        var future = DateTime.Now.AddHours(2);
        var id = await ContentTestSupport.CreateContentViaHttpAsync(admin, _fixture.Factory, title, publishAt: future);
        var slug = (await ContentTestSupport.GetContentAsync(_fixture.Factory, id)).Slug;
        Assert.False(string.IsNullOrWhiteSpace(slug));

        await ContentTestSupport.PostActionAsync(admin, "Schedule", id,
            new Dictionary<string, string> { ["publishAt"] = future.ToString("yyyy-MM-ddTHH:mm:ss") });
        Assert.Equal(ContentStatuses.Scheduled, (await ContentTestSupport.GetContentAsync(_fixture.Factory, id)).Status);

        var anonymous = AppClient.Create(_fixture.Factory);
        var beforeHtml = System.Net.WebUtility.HtmlDecode(
            await anonymous.GetStringAsync($"/Posts?search={Uri.EscapeDataString(title)}"));
        Assert.DoesNotContain($"/Posts/Details/{slug}", beforeHtml);
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync($"/Posts/Details/{slug}")).StatusCode);

        await ContentTestSupport.PostActionAsync(admin, "PublishNow", id);
        Assert.Equal(ContentStatuses.Scheduled, (await ContentTestSupport.GetContentAsync(_fixture.Factory, id)).Status);

        await _fixture.Factory.WithDbAsync(async db =>
        {
            var item = await db.ContentItems.FirstAsync(c => c.Id == id);
            item.PublishAt = DateTime.Now.AddMinutes(-1);
            await db.SaveChangesAsync();
            return true;
        });

        var afterDue = await ContentTestSupport.GetContentAsync(_fixture.Factory, id);
        Assert.Equal(ContentStatuses.Scheduled, afterDue.Status);
        Assert.True(afterDue.PublishAt < DateTime.Now);

        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var content = scope.ServiceProvider.GetRequiredService<IContentQueryService>();
            var publicItems = await content.GetPublicAsync(search: title, take: 100);
            Assert.Contains(publicItems, c => c.Title == title);
        }

        var indexHtml = System.Net.WebUtility.HtmlDecode(
            await anonymous.GetStringAsync($"/Posts?search={Uri.EscapeDataString(title)}"));
        Assert.Contains($"/Posts/Details/{slug}", indexHtml);
        Assert.Contains(title, indexHtml);
        var details = await anonymous.GetAsync($"/Posts/Details/{slug}");
        Assert.True(details.StatusCode == HttpStatusCode.OK,
            $"Details returned {(int)details.StatusCode}; body: {await details.Content.ReadAsStringAsync()}");
        Assert.Contains(title, System.Net.WebUtility.HtmlDecode(await details.Content.ReadAsStringAsync()));
    }

    [Fact]
    public async Task Expired_content_is_hidden_publicly()
    {
        var title = ContentTestSupport.Unique("محتوى منتهي");
        var slug = $"expired-{Guid.NewGuid():N}";
        await ContentTestSupport.InsertContentAsync(_fixture.Factory, title, item =>
        {
            item.Slug = slug;
            item.Status = ContentStatuses.Published;
            item.PublishAt = DateTime.Now.AddDays(-2);
            item.ExpireAt = DateTime.Now.AddDays(-1);
        });

        var anonymous = AppClient.Create(_fixture.Factory);
        var beforeHtml = System.Net.WebUtility.HtmlDecode(
            await anonymous.GetStringAsync($"/Posts?search={Uri.EscapeDataString(title)}"));
        Assert.DoesNotContain($"/Posts/Details/{slug}", beforeHtml);
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync($"/Posts/Details/{slug}")).StatusCode);

        var phone = ContentTestSupport.NewPhone();
        var seed = await _fixture.Factory.SeedPortalStudentAsync(phone, fullName: "طالب المنتهي");
        using var scope = _fixture.Factory.Services.CreateScope();
        var portal = scope.ServiceProvider.GetRequiredService<StudentPortalService>();
        var news = await portal.GetNewsAsync(seed.StudentId, take: 100);
        Assert.DoesNotContain(news, n => n.Title == title);
    }

    [Fact]
    public async Task Audience_targeting_reaches_only_the_right_student()
    {
        var marker = Guid.NewGuid().ToString("N")[..8];
        var categoryA = await _fixture.Factory.CreateCategoryAsync($"فئة أ {marker}");
        var categoryB = await _fixture.Factory.CreateCategoryAsync($"فئة ب {marker}");
        var courseA = await _fixture.Factory.CreateCourseInCategoryAsync($"دورة أ {marker}", categoryA);
        var courseB = await _fixture.Factory.CreateCourseInCategoryAsync($"دورة ب {marker}", categoryB);

        var phone = ContentTestSupport.NewPhone();
        var seed = await _fixture.Factory.SeedPortalStudentAsync(phone, fullName: "طالب الاستهداف", courseId: courseA);

        var batchId = await _fixture.Factory.WithDbAsync(async db =>
        {
            var batch = new CourseBatch
            {
                CourseId = courseA,
                BatchCode = $"B-{marker}",
                StartDate = DateTime.Now.AddDays(7),
                Status = BatchStatuses.Published,
                DeliveryMode = DeliveryModes.InPerson,
                Capacity = 20
            };
            db.CourseBatches.Add(batch);
            await db.SaveChangesAsync();

            var registration = await db.Registrations.FirstAsync(r => r.StudentId == seed.StudentId);
            registration.BatchId = batch.BatchId;
            await db.SaveChangesAsync();
            return batch.BatchId;
        });

        var generalTitle = ContentTestSupport.Unique("عام");
        var courseATitle = ContentTestSupport.Unique("دورة أ");
        var categoryATitle = ContentTestSupport.Unique("فئة أ");
        var batchATitle = ContentTestSupport.Unique("دفعة أ");
        var courseBTitle = ContentTestSupport.Unique("دورة ب");

        await ContentTestSupport.InsertContentAsync(_fixture.Factory, generalTitle);
        await ContentTestSupport.InsertContentAsync(_fixture.Factory, courseATitle, item =>
        {
            item.AudienceType = ContentAudienceTypes.Course;
            item.AudienceId = courseA;
        });
        await ContentTestSupport.InsertContentAsync(_fixture.Factory, categoryATitle, item =>
        {
            item.AudienceType = ContentAudienceTypes.Category;
            item.AudienceId = categoryA;
        });
        await ContentTestSupport.InsertContentAsync(_fixture.Factory, batchATitle, item =>
        {
            item.AudienceType = ContentAudienceTypes.Batch;
            item.AudienceId = batchId;
        });
        await ContentTestSupport.InsertContentAsync(_fixture.Factory, courseBTitle, item =>
        {
            item.AudienceType = ContentAudienceTypes.Course;
            item.AudienceId = courseB;
        });

        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var content = scope.ServiceProvider.GetRequiredService<IContentQueryService>();
            var feed = await content.GetPortalFeedAsync(seed.StudentId, take: 100);
            var titles = feed.Select(c => c.Title).ToHashSet();
            Assert.Contains(generalTitle, titles);
            Assert.Contains(courseATitle, titles);
            Assert.Contains(categoryATitle, titles);
            Assert.Contains(batchATitle, titles);
            Assert.DoesNotContain(courseBTitle, titles);

            var publicItems = await content.GetPublicAsync(take: 100);
            Assert.Contains(publicItems, c => c.Title == generalTitle);
            Assert.DoesNotContain(publicItems, c => c.Title == courseATitle);
            Assert.DoesNotContain(publicItems, c => c.Title == courseBTitle);
        }

        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var portal = scope.ServiceProvider.GetRequiredService<StudentPortalService>();
            var news = await portal.GetNewsAsync(seed.StudentId, take: 100);
            Assert.Contains(news, n => n.Title == courseATitle);
            Assert.Contains(news, n => n.Title == categoryATitle);
            Assert.Contains(news, n => n.Title == batchATitle);
            Assert.DoesNotContain(news, n => n.Title == courseBTitle);
        }
    }

    [Fact]
    public async Task Portal_feed_orders_pinned_then_urgent_then_normal()
    {
        var phone = ContentTestSupport.NewPhone();
        var seed = await _fixture.Factory.SeedPortalStudentAsync(phone, fullName: "طالب الترتيب");

        var pinnedTitle = ContentTestSupport.Unique("مثبت");
        var urgentTitle = ContentTestSupport.Unique("عاجل");
        var normalTitle = ContentTestSupport.Unique("عادي");

        await ContentTestSupport.InsertContentAsync(_fixture.Factory, pinnedTitle, item =>
        {
            item.IsPinned = true;
            item.Priority = ContentPriorities.Normal;
            item.PublishAt = DateTime.Now.AddMinutes(-20);
        });
        await ContentTestSupport.InsertContentAsync(_fixture.Factory, urgentTitle, item =>
        {
            item.Priority = ContentPriorities.Urgent;
            item.PublishAt = DateTime.Now.AddMinutes(-10);
        });
        await ContentTestSupport.InsertContentAsync(_fixture.Factory, normalTitle, item =>
        {
            item.Priority = ContentPriorities.Normal;
            item.PublishAt = DateTime.Now.AddMinutes(-1);
        });

        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var content = scope.ServiceProvider.GetRequiredService<IContentQueryService>();
            var feed = await content.GetPortalFeedAsync(seed.StudentId, take: 100);
            var order = feed.Select(c => c.Title).ToList();
            var pinnedIndex = order.IndexOf(pinnedTitle);
            var urgentIndex = order.IndexOf(urgentTitle);
            var normalIndex = order.IndexOf(normalTitle);
            Assert.True(pinnedIndex >= 0 && urgentIndex >= 0 && normalIndex >= 0);
            Assert.True(pinnedIndex < urgentIndex, "pinned content must come first");
            Assert.True(urgentIndex < normalIndex, "urgent content must outrank normal content");
        }

        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var portal = scope.ServiceProvider.GetRequiredService<StudentPortalService>();
            var news = await portal.GetNewsAsync(seed.StudentId, take: 100);
            var pinned = news.Single(n => n.Title == pinnedTitle);
            var urgent = news.Single(n => n.Title == urgentTitle);
            Assert.True(pinned.IsImportant);
            Assert.True(urgent.IsImportant);
            Assert.Equal(30, urgent.Priority);
            Assert.Equal("عاجل", ContentPriorities.Label(ContentPriorities.Urgent));
        }
    }

    [Fact]
    public async Task Legacy_manage_routes_redirect_to_content()
    {
        var admin = await ContentTestSupport.SignInAdminAsync(_fixture);

        var posts = await admin.GetAsync("/PostsManage?search=abc");
        Assert.Equal("/Content", posts.RequestMessage?.RequestUri?.AbsolutePath);
        Assert.Contains("search=abc", posts.RequestMessage?.RequestUri?.Query);

        var news = await admin.GetAsync("/NewsManage");
        Assert.Equal("/Content", news.RequestMessage?.RequestUri?.AbsolutePath);

        var create = await admin.GetAsync("/PostsManage/Create");
        Assert.Equal("/Content/Create", create.RequestMessage?.RequestUri?.AbsolutePath);
    }

    [Fact]
    public async Task Content_form_persists_new_tags_and_links_them()
    {
        var admin = await ContentTestSupport.SignInAdminAsync(_fixture);
        var tagName = ContentTestSupport.Unique("وسم");
        var title = ContentTestSupport.Unique("محتوى بوسم");
        var id = await ContentTestSupport.CreateContentViaHttpAsync(
            admin, _fixture.Factory, title, newTags: tagName);

        var tagId = await _fixture.Factory.WithDbAsync(db => db.ContentTags
            .Where(t => t.Name == tagName)
            .Select(t => t.Id)
            .SingleAsync());
        Assert.True(await _fixture.Factory.WithDbAsync(db => db.ContentItemTags
            .AnyAsync(t => t.ContentItemId == id && t.ContentTagId == tagId)));

        var secondTitle = ContentTestSupport.Unique("محتوى بوسم مختار");
        var secondId = await ContentTestSupport.CreateContentViaHttpAsync(
            admin, _fixture.Factory, secondTitle, tagIds: new[] { tagId });
        Assert.True(await _fixture.Factory.WithDbAsync(db => db.ContentItemTags
            .AnyAsync(t => t.ContentItemId == secondId && t.ContentTagId == tagId)));
    }

    [Fact]
    public async Task Category_delete_is_refused_when_content_uses_it()
    {
        var admin = await ContentTestSupport.SignInAdminAsync(_fixture);
        var categoryName = ContentTestSupport.Unique("فئة مرتبطة");
        var categorySlug = $"cat-{Guid.NewGuid():N}";
        var categoryId = await ContentTestSupport.CreateCategoryViaHttpAsync(admin, _fixture.Factory, categoryName, categorySlug);

        var editedName = ContentTestSupport.Unique("فئة معدلة");
        var editResponse = await admin.PostFormAsync($"/Content/Categories/Edit/{categoryId}",
            $"/Content/Categories/Edit/{categoryId}", new[]
            {
                new KeyValuePair<string, string>("Name", editedName),
                new KeyValuePair<string, string>("Slug", categorySlug),
                new KeyValuePair<string, string>("SortOrder", "1"),
                new KeyValuePair<string, string>("IsActive", "true")
            });
        editResponse.EnsureSuccessStatusCode();
        Assert.True(await _fixture.Factory.WithDbAsync(db =>
            db.ContentCategories.AnyAsync(c => c.Id == categoryId && c.Name == editedName)));

        await ContentTestSupport.CreateContentViaHttpAsync(admin, _fixture.Factory,
            ContentTestSupport.Unique("محتوى داخل فئة"), categoryId: categoryId);

        var blocked = await admin.PostFormAsync("/Content",
            $"/Content/Categories/Delete/{categoryId}", Array.Empty<KeyValuePair<string, string>>());
        var blockedHtml = System.Net.WebUtility.HtmlDecode(await blocked.Content.ReadAsStringAsync());
        Assert.Contains("لا يمكن حذف فئة مرتبطة بمحتوى", blockedHtml);
        Assert.True(await _fixture.Factory.WithDbAsync(db =>
            db.ContentCategories.AnyAsync(c => c.Id == categoryId)));

        var emptyName = ContentTestSupport.Unique("فئة فارغة");
        var emptyId = await ContentTestSupport.CreateCategoryViaHttpAsync(admin, _fixture.Factory, emptyName, $"empty-{Guid.NewGuid():N}");
        await admin.PostFormAsync("/Content",
            $"/Content/Categories/Delete/{emptyId}", Array.Empty<KeyValuePair<string, string>>());
        Assert.False(await _fixture.Factory.WithDbAsync(db =>
            db.ContentCategories.AnyAsync(c => c.Id == emptyId)));

        var duplicateSlug = $"dup-{Guid.NewGuid():N}";
        await ContentTestSupport.CreateCategoryViaHttpAsync(admin, _fixture.Factory, ContentTestSupport.Unique("أصل"), duplicateSlug);
        var duplicate = await admin.PostFormAsync("/Content/Categories/Create", "/Content/Categories/Create", new[]
        {
            new KeyValuePair<string, string>("Name", ContentTestSupport.Unique("مكرر")),
            new KeyValuePair<string, string>("Slug", duplicateSlug),
            new KeyValuePair<string, string>("SortOrder", "0"),
            new KeyValuePair<string, string>("IsActive", "true")
        });
        var duplicateHtml = System.Net.WebUtility.HtmlDecode(await duplicate.Content.ReadAsStringAsync());
        Assert.Contains("الرابط المختصر مستخدم بالفعل", duplicateHtml);
    }

    [Fact]
    public async Task Admin_navigation_no_longer_shows_legacy_posts_or_news_tabs()
    {
        var admin = await ContentTestSupport.SignInAdminAsync(_fixture);

        var html = await admin.GetStringAsync("/Dashboard");

        Assert.DoesNotContain("/PostsManage", html);
        Assert.DoesNotContain("/NewsManage", html);
        Assert.Contains("/Content", html);
    }
}

/// <summary>Shared HTTP and database helpers for the content test suites.</summary>
internal static class ContentTestSupport
{
    public const string UserPassword = "User@12345";

    public static string Unique(string prefix) => $"{prefix} {Guid.NewGuid():N}"[..(prefix.Length + 9)];

    public static string NewPhone() => "+9677" + Random.Shared.Next(1000000, 9999999);

    public static async Task<AppClient> SignInAdminAsync(AppFixture fixture)
    {
        var client = AppClient.Create(fixture.Factory);
        var landing = await client.LoginAsync("admin", TestAppFactory.AdminPassword);
        Assert.Equal("/Dashboard", landing);
        return client;
    }

    public static async Task<AppClient> SignInAsync(AppFixture fixture, string username, string password)
    {
        var client = AppClient.Create(fixture.Factory);
        var landing = await client.LoginAsync(username, password);
        Assert.Equal("/Dashboard", landing);
        return client;
    }

    public static async Task<(string Username, string Password)> CreateUserWithRoleAsync(
        AppFixture fixture, params string[] permissionNames)
    {
        var admin = await SignInAdminAsync(fixture);
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var roleName = $"دور محتوى {suffix}";
        var username = $"content{suffix}";

        var permissionIds = new List<int>();
        foreach (var name in permissionNames)
            permissionIds.Add(await fixture.Factory.PermissionIdAsync(name));

        var roleFields = new List<KeyValuePair<string, string>>
        {
            new("RoleName", roleName),
            new("Description", "دور اختبار المحتوى")
        };
        roleFields.AddRange(permissionIds.Select(id =>
            new KeyValuePair<string, string>("PermissionIds", id.ToString())));

        var roleResponse = await admin.PostFormAsync("/Roles/Create", "/Roles/Create", roleFields);
        roleResponse.EnsureSuccessStatusCode();
        Assert.True(await fixture.Factory.RoleExistsAsync(roleName), $"role {roleName} was not created");
        var roleId = await fixture.Factory.RoleIdAsync(roleName);

        var userFields = new List<KeyValuePair<string, string>>
        {
            new("Username", username),
            new("FullName", "مستخدم المحتوى"),
            new("Email", $"{username}@example.com"),
            new("Phone", "0500000000"),
            new("Password", UserPassword),
            new("RoleId", roleId.ToString())
        };
        var userResponse = await admin.PostFormAsync("/Users/Create", "/Users/Create", userFields);
        userResponse.EnsureSuccessStatusCode();

        var userId = await fixture.Factory.UserIdAsync(username);
        Assert.True(userId > 0, $"user {username} was not created");
        return (username, UserPassword);
    }

    public static List<KeyValuePair<string, string>> ContentFields(
        string title,
        string? slug = null,
        string type = ContentTypes.News,
        string body = "نص المحتوى التجريبي الكامل.",
        string? summary = null,
        string audienceType = ContentAudienceTypes.All,
        int? categoryId = null,
        int? audienceCategoryId = null,
        int? audienceCourseId = null,
        int? audienceBatchId = null,
        string priority = ContentPriorities.Normal,
        bool isPinned = false,
        DateTime? publishAt = null,
        DateTime? expireAt = null,
        string? newTags = null,
        IEnumerable<int>? tagIds = null)
    {
        var fields = new List<KeyValuePair<string, string>>
        {
            new("Type", type),
            new("Title", title),
            new("Body", body),
            new("AudienceType", audienceType),
            new("Priority", priority),
            new("IsPinned", isPinned ? "true" : "false")
        };

        if (!string.IsNullOrWhiteSpace(slug)) fields.Add(new("Slug", slug));
        if (!string.IsNullOrWhiteSpace(summary)) fields.Add(new("Summary", summary));
        if (categoryId.HasValue) fields.Add(new("CategoryId", categoryId.Value.ToString()));
        if (audienceCategoryId.HasValue) fields.Add(new("AudienceCategoryId", audienceCategoryId.Value.ToString()));
        if (audienceCourseId.HasValue) fields.Add(new("AudienceCourseId", audienceCourseId.Value.ToString()));
        if (audienceBatchId.HasValue) fields.Add(new("AudienceBatchId", audienceBatchId.Value.ToString()));
        if (publishAt.HasValue) fields.Add(new("PublishAt", publishAt.Value.ToString("yyyy-MM-ddTHH:mm:ss")));
        if (expireAt.HasValue) fields.Add(new("ExpireAt", expireAt.Value.ToString("yyyy-MM-ddTHH:mm:ss")));
        if (!string.IsNullOrWhiteSpace(newTags)) fields.Add(new("NewTags", newTags));
        foreach (var tagId in tagIds ?? Array.Empty<int>())
            fields.Add(new("TagIds", tagId.ToString()));

        return fields;
    }

    public static async Task<int> CreateContentViaHttpAsync(
        AppClient admin,
        TestAppFactory factory,
        string title,
        string? slug = null,
        string type = ContentTypes.News,
        string body = "نص المحتوى التجريبي الكامل.",
        string audienceType = ContentAudienceTypes.All,
        int? categoryId = null,
        int? audienceCategoryId = null,
        int? audienceCourseId = null,
        int? audienceBatchId = null,
        string priority = ContentPriorities.Normal,
        bool isPinned = false,
        DateTime? publishAt = null,
        DateTime? expireAt = null,
        string? newTags = null,
        IEnumerable<int>? tagIds = null)
    {
        var response = await admin.PostFormAsync("/Content/Create", "/Content/Create",
            ContentFields(title, slug, type, body, null, audienceType, categoryId,
                audienceCategoryId, audienceCourseId, audienceBatchId, priority, isPinned,
                publishAt, expireAt, newTags, tagIds));
        response.EnsureSuccessStatusCode();
        return await factory.WithDbAsync(db => db.ContentItems
            .Where(c => c.Title == title)
            .Select(c => c.Id)
            .SingleAsync());
    }

    public static Task<(int Id, string Status, string? Slug, DateTime? PublishAt)> GetContentAsync(
        TestAppFactory factory, int id) =>
        factory.WithDbAsync(async db =>
        {
            var item = await db.ContentItems.AsNoTracking().FirstAsync(c => c.Id == id);
            return (item.Id, item.Status, item.Slug, item.PublishAt);
        });

    public static Task<int> InsertContentAsync(
        TestAppFactory factory, string title, Action<ContentItem>? configure = null) =>
        factory.WithDbAsync(async db =>
        {
            var item = new ContentItem
            {
                Type = ContentTypes.News,
                Title = title,
                Slug = $"test-{Guid.NewGuid():N}",
                Body = "نص المحتوى التجريبي الكامل.",
                Summary = "ملخص المحتوى التجريبي.",
                Status = ContentStatuses.Published,
                AudienceType = ContentAudienceTypes.All,
                Priority = ContentPriorities.Normal,
                PublishAt = DateTime.Now.AddMinutes(-5),
                CreatedAt = DateTime.Now.AddMinutes(-5)
            };
            configure?.Invoke(item);
            db.ContentItems.Add(item);
            await db.SaveChangesAsync();
            return item.Id;
        });

    public static async Task<int> CreateCategoryViaHttpAsync(
        AppClient admin, TestAppFactory factory, string name, string? slug = null)
    {
        var response = await admin.PostFormAsync("/Content/Categories/Create", "/Content/Categories/Create", new[]
        {
            new KeyValuePair<string, string>("Name", name),
            new KeyValuePair<string, string>("Slug", slug ?? $"cat-{Guid.NewGuid():N}"),
            new KeyValuePair<string, string>("SortOrder", "0"),
            new KeyValuePair<string, string>("IsActive", "true")
        });
        response.EnsureSuccessStatusCode();
        return await factory.WithDbAsync(db => db.ContentCategories
            .Where(c => c.Name == name)
            .Select(c => c.Id)
            .SingleAsync());
    }

    public static async Task<HttpResponseMessage> PostActionAsync(
        AppClient admin, string action, int id, IDictionary<string, string>? extra = null)
    {
        var fields = new List<KeyValuePair<string, string>>();
        if (extra is not null)
            fields.AddRange(extra.Select(pair => new KeyValuePair<string, string>(pair.Key, pair.Value)));
        return await admin.PostFormAsync("/Content", $"/Content/{action}/{id}", fields);
    }
}
