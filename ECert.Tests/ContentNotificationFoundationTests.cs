using ECert.Data;
using ECert.Models;
using ECert.Services;
using ECert.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ECert.Tests;

/// <summary>
/// Guards the shared content/notification foundation: the additive schema, the idempotent mirror of
/// legacy posts, the permission-gated placeholder sections, and the unchanged portal behaviour after
/// <see cref="StudentPortalService"/> was split into partial files.
/// </summary>
[Collection(AppCollection.Name)]
public class ContentNotificationFoundationTests
{
    private const string UserPassword = "User@12345";
    private readonly AppFixture _fixture;

    public ContentNotificationFoundationTests(AppFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task Schema_tables_and_columns_exist_after_startup()
    {
        var factory = _fixture.Factory;

        var tables = new[]
        {
            "ContentItems", "ContentCategories", "ContentTags", "ContentItemTags", "ContentReads",
            "NotificationTemplates", "NotificationPreferences", "InAppNotifications"
        };
        foreach (var table in tables)
            Assert.True(await factory.TableExistsAsync(table), $"missing table {table}");

        var columns = new Dictionary<string, string[]>
        {
            ["ContentItems"] = new[]
            {
                "Id", "Type", "Title", "Slug", "Summary", "Body", "CoverImageUrl", "Status",
                "PublishAt", "ExpireAt", "Priority", "IsPinned", "AudienceType", "AudienceId",
                "Author", "Reviewer", "PublishedBy", "CreatedAt", "UpdatedAt", "LegacyPostId"
            },
            ["ContentCategories"] = new[] { "Id", "Name", "Slug", "SortOrder", "IsActive" },
            ["ContentTags"] = new[] { "Id", "Name", "Slug" },
            ["ContentItemTags"] = new[] { "ContentItemId", "ContentTagId" },
            ["ContentReads"] = new[] { "StudentId", "ContentItemId", "ReadAt" },
            ["NotificationTemplates"] = new[]
            {
                "Id", "Key", "Channel", "Subject", "Body", "Language", "IsActive", "CreatedAt", "UpdatedAt"
            },
            ["NotificationPreferences"] = new[] { "StudentId", "NotificationType", "Channel", "IsEnabled" },
            ["InAppNotifications"] = new[]
            {
                "Id", "StudentId", "NotificationType", "Title", "Body", "Url", "Priority",
                "DedupeKey", "RelatedEntityType", "RelatedEntityId", "CreatedAt", "ReadAt"
            }
        };

        foreach (var (table, names) in columns)
            foreach (var column in names)
                Assert.True(await factory.ColumnExistsAsync(table, column), $"missing column {table}.{column}");
    }

    [Fact]
    public async Task Legacy_posts_migrate_to_content_items_idempotently()
    {
        var marker = Guid.NewGuid().ToString("N")[..8];
        int newsId;
        int postId;

        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ECertDbContext>();
            var news = new Post
            {
                Title = $"خبر ترحيل {marker}",
                Content = "محتوى الخبر المُرحّل",
                PostType = "News",
                Status = "Published",
                Author = "كاتب الاختبار",
                PublishedAt = DateTime.Now.AddDays(-1),
                CreatedAt = DateTime.Now.AddDays(-1)
            };
            var post = new Post
            {
                Title = $"منشور ترحيل {marker}",
                Content = "محتوى المنشور المُرحّل",
                PostType = "Post",
                Status = "Draft",
                Author = "كاتب الاختبار",
                CreatedAt = DateTime.Now.AddDays(-2)
            };
            db.Posts.AddRange(news, post);
            await db.SaveChangesAsync();
            newsId = news.PostId;
            postId = post.PostId;
        }

        await RunContentMigrationAsync();
        await RunContentMigrationAsync();

        var rows = await _fixture.Factory.WithDbAsync(db => db.ContentItems.AsNoTracking()
            .Where(c => c.LegacyPostId == newsId || c.LegacyPostId == postId)
            .ToListAsync());

        Assert.Equal(2, rows.Count);

        var migratedNews = rows.Single(r => r.LegacyPostId == newsId);
        Assert.Equal(ContentTypes.News, migratedNews.Type);
        Assert.Equal($"خبر ترحيل {marker}", migratedNews.Title);
        Assert.Equal("محتوى الخبر المُرحّل", migratedNews.Body);
        Assert.Equal(ContentStatuses.Published, migratedNews.Status);
        Assert.Equal("كاتب الاختبار", migratedNews.Author);
        Assert.NotNull(migratedNews.PublishAt);

        var migratedPost = rows.Single(r => r.LegacyPostId == postId);
        Assert.Equal(ContentTypes.Announcement, migratedPost.Type);
        Assert.Equal(ContentStatuses.Draft, migratedPost.Status);
    }

    [Theory]
    [InlineData("InReview", -1)]
    [InlineData("Archived", -1)]
    [InlineData("Expired", -1)]
    [InlineData("Scheduled", -1)]
    [InlineData("Scheduled", 1)]
    [InlineData("Published", 1)]
    public async Task Legacy_unpublished_and_scheduled_states_become_private_drafts_without_losing_data(string legacyStatus, int days)
    {
        var id = await ContentTestSupport.InsertContentAsync(_fixture.Factory, ContentTestSupport.Unique("محتوى قديم"), item =>
        {
            item.Status = legacyStatus;
            item.PublishAt = DateTime.Now.AddDays(days);
            item.Reviewer = "former-reviewer";
        });
        var before = await _fixture.Factory.WithDbAsync(db => db.ContentItems.AsNoTracking().SingleAsync(c => c.Id == id));

        await RunContentMigrationAsync();
        await RunContentMigrationAsync();

        var after = await _fixture.Factory.WithDbAsync(db => db.ContentItems.AsNoTracking().SingleAsync(c => c.Id == id));
        Assert.Equal(ContentStatuses.Draft, after.Status);
        Assert.False(ContentStatuses.IsLive(after.Status, after.PublishAt, after.ExpireAt, DateTime.Now));
        Assert.Equal(before.PublishAt, after.PublishAt);
        Assert.Equal(before.Reviewer, after.Reviewer);
        Assert.Equal(before.Body, after.Body);
        Assert.Equal(before.Slug, after.Slug);
    }

    [Fact]
    public void Content_constants_expose_the_expected_values()
    {
        Assert.Equal("News", ContentTypes.News);
        Assert.Equal("Announcement", ContentTypes.Announcement);
        Assert.Equal("Alert", ContentTypes.Alert);
        Assert.Equal("Article", ContentTypes.Article);
        Assert.Equal("Event", ContentTypes.Event);
        Assert.Equal(5, ContentTypes.Values.Count);

        Assert.Equal(new[] { "Draft", "Published" },
            ContentStatuses.Values);
        Assert.True(ContentStatuses.IsVisible(ContentStatuses.Published));
        Assert.False(ContentStatuses.IsVisible("Scheduled"));
        Assert.False(ContentStatuses.IsVisible(ContentStatuses.Draft));
        Assert.False(ContentStatuses.IsVisible("Archived"));

        Assert.Equal(new[] { "Normal", "High", "Urgent" }, ContentPriorities.Values);
        Assert.True(ContentPriorities.Weight(ContentPriorities.Urgent)
            > ContentPriorities.Weight(ContentPriorities.High));
        Assert.True(ContentPriorities.Weight(ContentPriorities.High)
            > ContentPriorities.Weight(ContentPriorities.Normal));

        Assert.Equal(new[] { "All", "Students", "Category", "Course", "Batch" },
            ContentAudienceTypes.Values);
        Assert.Equal("All", ContentAudienceTypes.All);
    }

    [Fact]
    public async Task Content_and_notification_sections_are_permission_gated_and_render_placeholders()
    {
        var admin = await SignInAdminAsync();

        var contentHtml = System.Net.WebUtility.HtmlDecode(await admin.GetStringAsync("/Content"));
        var notificationsHtml = System.Net.WebUtility.HtmlDecode(await admin.GetStringAsync("/NotificationsAdmin"));
        Assert.Contains("محتوى جديد", contentHtml);
        Assert.Contains("الفئات", contentHtml);
        Assert.Contains("قيد التجهيز", notificationsHtml);

        var contentOnly = await CreateUserWithRoleAsync(new[] { AdminPermissions.ManageContent });
        var client = await SignInAsync(contentOnly.Username, contentOnly.Password);
        Assert.True(await client.CanOpenAsync("/Content"), "manage-content should open /Content");
        Assert.False(await client.CanOpenAsync("/NotificationsAdmin"),
            "manage-content must not open /NotificationsAdmin");
    }

    [Fact]
    public async Task Sidebar_lists_content_and_notifications_and_keeps_applications()
    {
        var admin = await SignInAdminAsync();
        var html = await admin.GetStringAsync("/Dashboard");

        Assert.Contains("href=\"/Content\"", html);
        Assert.Contains("href=\"/NotificationsAdmin\"", html);
        Assert.Contains("href=\"/Applications\"", html);
    }

    [Fact]
    public async Task Portal_news_and_notification_behaviour_is_unchanged_after_the_split()
    {
        var marker = Guid.NewGuid().ToString("N")[..8];
        var phone = NewPhone();
        var seed = await _fixture.Factory.SeedPortalStudentAsync(phone, fullName: "طالب الأساس");
        var normalized = PhoneNumbers.Normalize(phone)!;
        var postTitle = $"خبر البوابة {marker}";

        await _fixture.Factory.WithDbAsync(async db =>
        {
            db.Notifications.Add(new AppNotification
            {
                Recipient = "طالب الأساس",
                PhoneNumber = normalized,
                NotificationType = "PaymentReminder",
                Message = "يرجى سداد المتبقي من رسوم الدورة.",
                Channel = "SMS",
                Status = "Sent",
                SentAt = DateTime.Now,
                CreatedAt = DateTime.Now
            });
            db.Posts.Add(new Post
            {
                Title = postTitle,
                Content = "نص الخبر المنشور على البوابة.",
                PostType = "News",
                Status = "Published",
                Author = "اختبار",
                PublishedAt = DateTime.Now,
                CreatedAt = DateTime.Now
            });
            await db.SaveChangesAsync();
            return true;
        });

        using var scope = _fixture.Factory.Services.CreateScope();
        var portal = scope.ServiceProvider.GetRequiredService<StudentPortalService>();

        var notifications = await portal.GetNotificationsAsync(seed.StudentId);
        var reminder = Assert.Single(notifications, n => n.Type == "PaymentReminder");
        Assert.False(reminder.IsRead);
        Assert.Equal(1, await portal.GetUnreadNotificationCountAsync(seed.StudentId));

        var news = await portal.GetNewsAsync(seed.StudentId);
        Assert.Contains(news, n => n.Title == postTitle);

        var page = await portal.GetNotificationsPageAsync(seed.StudentId);
        Assert.Equal(1, page.UnreadCount);

        Assert.True(await portal.MarkNotificationReadAsync(seed.StudentId, reminder.Key));
        Assert.Equal(0, await portal.GetUnreadNotificationCountAsync(seed.StudentId));

        using var secondScope = _fixture.Factory.Services.CreateScope();
        var freshPortal = secondScope.ServiceProvider.GetRequiredService<StudentPortalService>();
        var afterRead = await freshPortal.GetNotificationsAsync(seed.StudentId);
        Assert.True(afterRead.Single(n => n.Type == "PaymentReminder").IsRead);
    }

    [Fact]
    public async Task Inbox_service_dedupes_by_key_and_tracks_read_state()
    {
        var seed = await _fixture.Factory.SeedPortalStudentAsync(NewPhone(), fullName: "طالب الصندوق");
        using var scope = _fixture.Factory.Services.CreateScope();
        var inbox = scope.ServiceProvider.GetRequiredService<INotificationInboxService>();
        var request = new InAppNotificationRequest(
            seed.StudentId, "FoundationTest", "عنوان تجريبي", "نص تجريبي",
            DedupeKey: $"dedupe-{Guid.NewGuid():N}");

        var first = await inbox.EnqueueAsync(request);
        var second = await inbox.EnqueueAsync(request);
        Assert.Equal(first.Id, second.Id);
        Assert.Equal(1, await inbox.GetUnreadCountAsync(seed.StudentId));

        Assert.True(await inbox.MarkReadAsync(seed.StudentId, first.Id));
        Assert.Equal(0, await inbox.GetUnreadCountAsync(seed.StudentId));
    }

    private async Task RunContentMigrationAsync()
    {
        using var scope = _fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ECertDbContext>();
        await new ContentNotificationSchemaMigrationService(db).EnsureAsync();
    }

    private async Task<AppClient> SignInAdminAsync()
    {
        var client = AppClient.Create(_fixture.Factory);
        var landing = await client.LoginAsync("admin", TestAppFactory.AdminPassword);
        Assert.Equal("/Dashboard", landing);
        return client;
    }

    private async Task<AppClient> SignInAsync(string username, string password)
    {
        var client = AppClient.Create(_fixture.Factory);
        var landing = await client.LoginAsync(username, password);
        Assert.Equal("/Dashboard", landing);
        return client;
    }

    private async Task<TestUser> CreateUserWithRoleAsync(IEnumerable<string> permissionNames)
    {
        var admin = await SignInAdminAsync();
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var roleName = $"دور محتوى {suffix}";
        var username = $"content{suffix}";

        var permissionIds = new List<int>();
        foreach (var name in permissionNames)
            permissionIds.Add(await _fixture.Factory.PermissionIdAsync(name));

        var roleFields = new List<KeyValuePair<string, string>>
        {
            new("RoleName", roleName),
            new("Description", "دور اختبار المحتوى")
        };
        roleFields.AddRange(permissionIds.Select(id =>
            new KeyValuePair<string, string>("PermissionIds", id.ToString())));

        var roleResponse = await admin.PostFormAsync("/Roles/Create", "/Roles/Create", roleFields);
        roleResponse.EnsureSuccessStatusCode();
        Assert.True(await _fixture.Factory.RoleExistsAsync(roleName), $"role {roleName} was not created");
        var roleId = await _fixture.Factory.RoleIdAsync(roleName);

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

        var userId = await _fixture.Factory.UserIdAsync(username);
        Assert.True(userId > 0, $"user {username} was not created");

        return new TestUser(username, UserPassword);
    }

    private static string NewPhone() => "+9677" + Random.Shared.Next(1000000, 9999999);

    private sealed record TestUser(string Username, string Password);
}
