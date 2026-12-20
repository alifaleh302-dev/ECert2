using System.Net;
using ECert.Models;
using ECert.Services;
using ECert.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ECert.Tests;

/// <summary>
/// Admin notification workspace: template CRUD with duplicate-key validation, rendered preview,
/// delivery-log visibility with masked PII, and retry of failed WhatsApp rows.
/// </summary>
[Collection(AppCollection.Name)]
public class NotificationTemplateAdminTests
{
    private const string UserPassword = "User@12345";
    private readonly AppFixture _fixture;

    public NotificationTemplateAdminTests(AppFixture fixture) => _fixture = fixture;

    private TestAppFactory Factory => _fixture.Factory;

    [Fact]
    public async Task Template_admin_crud_preview_and_duplicate_validation()
    {
        var admin = await SignInAdminAsync();
        var key = $"AdminTemplate{Guid.NewGuid():N}"[..32];
        var createFields = new Dictionary<string, string>
        {
            ["Key"] = key,
            ["Channel"] = NotificationChannels.WhatsApp,
            ["Language"] = "ar",
            ["Subject"] = "تحية لـ {{studentName}}",
            ["Body"] = "نص {{message}}",
            ["IsActive"] = "true"
        };

        var create = await admin.PostFormAsync("/NotificationsAdmin/CreateTemplate",
            "/NotificationsAdmin/CreateTemplate", createFields);
        create.EnsureSuccessStatusCode();

        var template = await Factory.WithDbAsync(db => db.NotificationTemplates.AsNoTracking()
            .SingleAsync(t => t.Key == key));
        Assert.Equal(NotificationChannels.WhatsApp, template.Channel);
        Assert.True(template.IsActive);

        var duplicate = await admin.PostFormAsync("/NotificationsAdmin/CreateTemplate",
            "/NotificationsAdmin/CreateTemplate", createFields);
        duplicate.EnsureSuccessStatusCode();
        Assert.Contains("يوجد قالب مطابق", Decode(await duplicate.Content.ReadAsStringAsync()));

        var duplicateCount = await Factory.WithDbAsync(db => db.NotificationTemplates
            .CountAsync(t => t.Key == key));
        Assert.Equal(1, duplicateCount);

        var editFields = new Dictionary<string, string>(createFields)
        {
            ["Subject"] = "تحية محدثة لـ {{studentName}}",
            ["IsActive"] = "false"
        };
        var edit = await admin.PostFormAsync($"/NotificationsAdmin/EditTemplate/{template.Id}",
            $"/NotificationsAdmin/EditTemplate/{template.Id}", editFields);
        edit.EnsureSuccessStatusCode();

        var edited = await Factory.WithDbAsync(db => db.NotificationTemplates.AsNoTracking()
            .SingleAsync(t => t.Id == template.Id));
        Assert.Equal("تحية محدثة لـ {{studentName}}", edited.Subject);
        Assert.False(edited.IsActive);

        var listHtml = Decode(await admin.GetStringAsync($"/NotificationsAdmin/Templates?key={key}"));
        Assert.Contains(key, listHtml);

        var previewHtml = Decode(await admin.GetStringAsync(
            $"/NotificationsAdmin/PreviewTemplate/{template.Id}?studentName=سارة&message=رسالة تجريبية"));
        Assert.Contains("تحية محدثة لـ سارة", previewHtml);
        Assert.Contains("نص رسالة تجريبية", previewHtml);

        var deleteToken = await admin.FetchTokenAsync("/NotificationsAdmin/Templates");
        var delete = await admin.PostFormWithTokenAsync(deleteToken,
            $"/NotificationsAdmin/DeleteTemplate/{template.Id}", Array.Empty<KeyValuePair<string, string>>());
        delete.EnsureSuccessStatusCode();

        var remaining = await Factory.WithDbAsync(db => db.NotificationTemplates
            .CountAsync(t => t.Id == template.Id));
        Assert.Equal(0, remaining);
    }

    [Fact]
    public async Task Automatic_admin_updates_a_specific_channel_and_edits_an_arabic_default_without_sending()
    {
        var admin = await SignInAdminAsync();
        const string key = NotificationRoutingService.GuestApplicationSubmitted;
        const string screen = "/NotificationsAdmin/Automatic";
        const string editor = "/NotificationsAdmin/AutomaticTemplate";
        var html = Decode(await admin.GetStringAsync(screen));
        Assert.Contains("استلام طلب زائر موثّق", html);
        Assert.Contains("الأمان والتحقق", html);
        Assert.Contains("بوابة الطالب", html);
        Assert.DoesNotContain("تنبيه على الهاتف", html);
        Assert.Contains("data-an-dialog", html);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, "href=\"[^\"]*AutomaticTemplate\\?eventKey=GuestApplicationSubmitted\"").Cast<System.Text.RegularExpressions.Match>());
        var fields = new Dictionary<string, string>
        {
            ["eventKey"] = key, ["channel"] = NotificationChannels.WhatsApp, ["enabled"] = "false"
        };
        var pendingId = await Factory.WithDbAsync(async db =>
        {
            var row = new AppNotification
            {
                Recipient = "متقدم افتراضي", PhoneNumber = "+12025550146", NotificationType = key,
                Channel = NotificationChannels.WhatsApp, Status = ApplicationWhatsAppReviewService.Pending,
                Message = "إشعار تجريبي ينتظر تأكيد الموظف", ShowInPortal = false,
                RelatedEntityType = ApplicationWhatsAppReviewService.EventEntity, CreatedAt = DateTime.Now
            };
            db.Notifications.Add(row);
            await db.SaveChangesAsync();
            return row.NotificationId;
        });
        var originalRows = await Factory.WithDbAsync(db => db.Notifications.AsNoTracking()
            .Where(n => n.NotificationType == key).OrderBy(n => n.NotificationId)
            .Select(n => new { n.NotificationId, n.Status, n.Message, n.SentAt, n.RetryCount }).ToListAsync());
        try
        {
            (await admin.PostFormAsync(screen, "/NotificationsAdmin/SetAutomaticChannel", fields)).EnsureSuccessStatusCode();
            Assert.False(await Factory.WithDbAsync(db => db.NotificationRoutingRules.Where(r => r.EventKey == key)
                .Select(r => r.IsEnabled).SingleAsync()));
            var invalid = new Dictionary<string, string>(fields) { ["channel"] = NotificationChannels.Email };
            var bad = await admin.PostFormAsync(screen, "/NotificationsAdmin/SetAutomaticChannel", invalid);
            Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
            var security = new Dictionary<string, string>(fields) { ["eventKey"] = NotificationTypes.PasswordChanged };
            var locked = await admin.PostFormAsync(screen, "/NotificationsAdmin/SetAutomaticChannel", security);
            Assert.Equal(HttpStatusCode.BadRequest, locked.StatusCode);

            var form = $"{editor}?eventKey={key}";
            var editorHtml = Decode(await admin.GetStringAsync(form));
            Assert.Contains("data-auto-template", editorHtml);
            Assert.DoesNotContain("معاينة الرسالة", editorHtml);
            var edit = new Dictionary<string, string>(fields) { ["Body"] = "أهلاً {{studentName}}، استلمنا طلبك." };
            (await admin.PostFormAsync(form, editor, edit)).EnsureSuccessStatusCode();
            Assert.Contains("استلمنا طلبك", Decode(await admin.GetStringAsync(form)));
            var template = await Factory.WithDbAsync(db => db.NotificationTemplates.AsNoTracking()
                .SingleAsync(t => t.Key == key && t.Channel == NotificationRoutingService.SharedTemplateChannel));
            Assert.True(template.IsActive);
            Assert.Equal("ar", template.Language);
            (await admin.PostFormAsync(form, "/NotificationsAdmin/ResetAutomaticTemplate", fields)).EnsureSuccessStatusCode();
            Assert.False(await Factory.WithDbAsync(db => db.NotificationTemplates.Where(t => t.Id == template.Id).Select(t => t.IsActive).SingleAsync()));

            fields["enabled"] = "true";
            (await admin.PostFormAsync(screen, "/NotificationsAdmin/SetAutomaticChannel", fields)).EnsureSuccessStatusCode();
            Assert.True(await Factory.WithDbAsync(db => db.NotificationRoutingRules.Where(r => r.EventKey == key)
                .Select(r => r.IsEnabled).SingleAsync()));
            var finalRows = await Factory.WithDbAsync(db => db.Notifications.AsNoTracking()
                .Where(n => n.NotificationType == key).OrderBy(n => n.NotificationId)
                .Select(n => new { n.NotificationId, n.Status, n.Message, n.SentAt, n.RetryCount }).ToListAsync());
            Assert.Equal(originalRows, finalRows);
        }
        finally
        {
            await Factory.WithDbAsync(async db =>
            {
                await db.Notifications.Where(n => n.NotificationId == pendingId).ExecuteDeleteAsync();
                await db.NotificationRoutingRules.Where(r => r.EventKey == key).ExecuteDeleteAsync();
                await db.NotificationTemplates.Where(t => t.Key == key).ExecuteDeleteAsync();
                return true;
            });
        }
    }

    [Fact]
    public async Task Delivery_log_masks_pii_and_retries_failed_whatsapp_rows()
    {
        var marker = Guid.NewGuid().ToString("N")[..8];
        var type = $"RetryTest{marker}";
        var phone = "+967712345678";
        var notificationId = await Factory.WithDbAsync(async db =>
        {
            var notification = new AppNotification
            {
                Recipient = "متدرب اختبار",
                PhoneNumber = phone,
                NotificationType = type,
                Message = "رسالة فاشلة",
                Channel = NotificationChannels.WhatsApp,
                Status = "Failed",
                ErrorMessage = $"تعذر الإرسال إلى {phone}",
                CreatedAt = DateTime.Now
            };
            db.Notifications.Add(notification);
            await db.SaveChangesAsync();
            return notification.NotificationId;
        });

        var admin = await SignInAdminAsync();
        var html = Decode(await admin.GetStringAsync($"/NotificationsAdmin/DeliveryLog?status=Failed&type={type}"));
        Assert.Contains("****5678", html);
        Assert.DoesNotContain(phone, html);
        Assert.Contains("إعادة المحاولة", html);

        var token = await admin.FetchTokenAsync($"/NotificationsAdmin/DeliveryLog?status=Failed&type={type}");
        var retry = await admin.PostFormWithTokenAsync(token,
            $"/NotificationsAdmin/RetryDelivery/{notificationId}", Array.Empty<KeyValuePair<string, string>>());
        retry.EnsureSuccessStatusCode();

        var row = await Factory.WithDbAsync(db => db.Notifications.AsNoTracking()
            .SingleAsync(n => n.NotificationId == notificationId));
        Assert.Equal(1, row.RetryCount);
        Assert.NotEqual("Pending", row.Status);
    }

    [Fact]
    public async Task View_only_role_can_read_templates_but_cannot_write_them()
    {
        // ManageUsers is only here to provide a token-bearing page; it grants no notification write.
        var viewOnly = await CreateUserWithRoleAsync(new[]
        {
            AdminPermissions.ViewNotifications,
            AdminPermissions.ManageUsers
        });
        var client = await SignInAsync(viewOnly.Username, viewOnly.Password);

        Assert.True(await client.CanOpenAsync("/NotificationsAdmin/Templates"));
        Assert.True(await client.IsDeniedAsync("/NotificationsAdmin/CreateTemplate"));
        Assert.True(await client.CanOpenAsync("/NotificationsAdmin/Automatic"));
        Assert.DoesNotContain("role=\"switch\"", await client.GetStringAsync("/NotificationsAdmin/Automatic"));

        var token = await client.FetchTokenAsync("/Users/Create");
        var response = await client.PostFormWithTokenAsync(token,
            "/NotificationsAdmin/CreateTemplate",
            new Dictionary<string, string>
            {
                ["Key"] = "ForbiddenWrite",
                ["Channel"] = NotificationChannels.WhatsApp,
                ["Language"] = "ar",
                ["Body"] = "نص"
            });
        Assert.True(AppClient.IsDenied(response));
        var routingDenied = await client.PostFormWithTokenAsync(token, "/NotificationsAdmin/SetAutomaticChannel",
            new Dictionary<string, string> { ["eventKey"] = NotificationTypes.ApplicationSubmitted,
                ["channel"] = NotificationChannels.InApp, ["enabled"] = "false" });
        Assert.True(AppClient.IsDenied(routingDenied));

        var count = await Factory.WithDbAsync(db => db.NotificationTemplates
            .CountAsync(t => t.Key == "ForbiddenWrite"));
        Assert.Equal(0, count);
    }

    private async Task<AppClient> SignInAdminAsync()
    {
        var client = AppClient.Create(Factory);
        var landing = await client.LoginAsync("admin", TestAppFactory.AdminPassword);
        Assert.Equal("/Dashboard", landing);
        return client;
    }

    private async Task<AppClient> SignInAsync(string username, string password)
    {
        var client = AppClient.Create(Factory);
        var landing = await client.LoginAsync(username, password);
        Assert.Equal("/Dashboard", landing);
        return client;
    }

    private async Task<TestUser> CreateUserWithRoleAsync(IEnumerable<string> permissionNames)
    {
        var admin = await SignInAdminAsync();
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var roleName = $"دور إشعارات {suffix}";
        var username = $"notify{suffix}";

        var permissionIds = new List<int>();
        foreach (var name in permissionNames)
            permissionIds.Add(await Factory.PermissionIdAsync(name));

        var roleFields = new List<KeyValuePair<string, string>>
        {
            new("RoleName", roleName),
            new("Description", "دور اختبار الإشعارات")
        };
        roleFields.AddRange(permissionIds.Select(id =>
            new KeyValuePair<string, string>("PermissionIds", id.ToString())));

        var roleResponse = await admin.PostFormAsync("/Roles/Create", "/Roles/Create", roleFields);
        roleResponse.EnsureSuccessStatusCode();
        Assert.True(await Factory.RoleExistsAsync(roleName), $"role {roleName} was not created");
        var roleId = await Factory.RoleIdAsync(roleName);

        var userFields = new List<KeyValuePair<string, string>>
        {
            new("Username", username),
            new("FullName", "مستخدم الإشعارات"),
            new("Email", $"{username}@example.com"),
            new("Phone", "0500000000"),
            new("Password", UserPassword),
            new("RoleId", roleId.ToString())
        };
        var userResponse = await admin.PostFormAsync("/Users/Create", "/Users/Create", userFields);
        userResponse.EnsureSuccessStatusCode();

        var userId = await Factory.UserIdAsync(username);
        Assert.True(userId > 0, $"user {username} was not created");

        return new TestUser(username, UserPassword);
    }

    private static string Decode(string html) => WebUtility.HtmlDecode(html);

    private sealed record TestUser(string Username, string Password);
}
