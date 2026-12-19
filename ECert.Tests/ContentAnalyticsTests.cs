using ECert.Models;
using ECert.Services;
using ECert.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ECert.Tests;

/// <summary>
/// Admin analytics built from the existing ContentRead and notification tables: aggregates,
/// top lists, read rates, channel outcomes and the permission gates that protect both tabs.
/// </summary>
[Collection(AppCollection.Name)]
public class ContentAnalyticsTests
{
    private readonly AppFixture _fixture;

    public ContentAnalyticsTests(AppFixture fixture) => _fixture = fixture;

    private TestAppFactory Factory => _fixture.Factory;

    [Fact]
    public async Task Content_analytics_aggregates_reads_and_breaks_down_by_type_and_audience()
    {
        var courseId = await Factory.CreateCourseAsync($"دورة التحليلات {Guid.NewGuid():N}"[..24]);
        var students = new List<PortalSeed>();
        for (var i = 0; i < 4; i++)
        {
            students.Add(await Factory.SeedPortalStudentAsync(
                ContentTestSupport.NewPhone(), fullName: $"قارئ تحليلات {i}", courseId: courseId));
        }

        var firstTitle = ContentTestSupport.Unique("أكثر المحتوى قراءة");
        var secondTitle = ContentTestSupport.Unique("محتوى ثانٍ للتحليل");
        var firstId = await ContentTestSupport.InsertContentAsync(Factory, firstTitle);
        var secondId = await ContentTestSupport.InsertContentAsync(Factory, secondTitle, item =>
            item.Type = ContentTypes.Article);

        using var scope = Factory.Services.CreateScope();
        var content = scope.ServiceProvider.GetRequiredService<IContentQueryService>();

        foreach (var student in students)
            await content.MarkReadAsync(student.StudentId, firstId);
        await content.MarkReadAsync(students[0].StudentId, secondId);

        Assert.Equal(4, await content.GetReadCountAsync(firstId));
        Assert.Equal(1, await content.GetReadCountAsync(secondId));

        var snapshot = await content.GetAnalyticsAsync();

        Assert.True(snapshot.TotalPublished >= 2);
        Assert.True(snapshot.TotalReads >= 5);
        Assert.True(snapshot.ItemsRead >= 2);
        Assert.Equal(snapshot.TotalPublished - snapshot.ItemsRead, snapshot.UnreadCount);
        Assert.InRange(snapshot.ReadRate, 0m, 1m);

        Assert.InRange(snapshot.TopContent.Count, 1, 10);
        Assert.All(snapshot.TopContent, row => Assert.True(row.ReadCount > 0));
        var top = Assert.Single(snapshot.TopContent, row => row.ContentItemId == firstId);
        Assert.Equal(4, top.ReadCount);
        Assert.Equal(ContentTypes.Label(ContentTypes.News), top.TypeLabel);

        Assert.Contains(snapshot.ByType, row => row.Key == ContentTypes.News && row.Count >= 1);
        Assert.Contains(snapshot.ByType, row => row.Key == ContentTypes.Article && row.Count >= 1);
        Assert.Contains(snapshot.ByAudience, row => row.Key == ContentAudienceTypes.All && row.Count >= 2);
        Assert.All(snapshot.ByType, row => Assert.False(string.IsNullOrWhiteSpace(row.Label)));
        Assert.All(snapshot.ByAudience, row => Assert.False(string.IsNullOrWhiteSpace(row.Label)));
    }

    [Fact]
    public async Task Content_analytics_page_requires_view_content_permission()
    {
        var viewer = await ContentTestSupport.CreateUserWithRoleAsync(_fixture, AdminPermissions.ViewContent);
        var viewerClient = await ContentTestSupport.SignInAsync(_fixture, viewer.Username, viewer.Password);
        Assert.True(await viewerClient.CanOpenAsync("/Content/Analytics"));

        var html = System.Net.WebUtility.HtmlDecode(await viewerClient.GetStringAsync("/Content/Analytics"));
        Assert.Contains("نظرة عامة على المحتوى", html);
        Assert.Contains("الأكثر قراءة", html);
        Assert.Contains("قراءات الطلاب في البوابة", html);
        Assert.DoesNotContain("/Content/Create", html);
        Assert.DoesNotContain("معدل القراءة", html);

        var editor = await ContentTestSupport.SignInAdminAsync(_fixture);
        var editorHtml = System.Net.WebUtility.HtmlDecode(await editor.GetStringAsync("/Content/Analytics"));
        Assert.Contains("منشور جديد", editorHtml);
        Assert.Contains("/Content/Create", editorHtml);

        var outsider = await ContentTestSupport.CreateUserWithRoleAsync(_fixture, AdminPermissions.ManageUsers);
        var outsiderClient = await ContentTestSupport.SignInAsync(_fixture, outsider.Username, outsider.Password);
        Assert.True(await outsiderClient.IsDeniedAsync("/Content/Analytics"));
    }

    [Fact]
    public async Task Notification_engagement_reports_in_app_reads_channels_and_top_types()
    {
        var marker = Guid.NewGuid().ToString("N")[..8];
        var courseId = await Factory.CreateCourseAsync($"دورة الإشعارات {marker}");
        var seed = await Factory.SeedPortalStudentAsync(
            ContentTestSupport.NewPhone(), fullName: "طالب تحليلات الإشعارات", courseId: courseId);

        var uniqueType = $"PZ_{marker}";
        await Factory.WithDbAsync(async db =>
        {
            for (var i = 0; i < 25; i++)
            {
                db.InAppNotifications.Add(new InAppNotification
                {
                    StudentId = seed.StudentId,
                    NotificationType = uniqueType,
                    Title = $"إشعار تحليل {i}",
                    Body = "نص إشعار التحليل.",
                    Priority = ContentPriorities.Normal,
                    CreatedAt = DateTime.Now.AddMinutes(-i),
                    ReadAt = i < 12 ? DateTime.Now.AddMinutes(-i) : null
                });
            }

            db.Notifications.AddRange(
                new AppNotification
                {
                    Recipient = "تحليل البريد",
                    Email = "analytics@example.com",
                    NotificationType = NotificationTypes.PaymentReminder,
                    Message = "رسالة بريد ناجحة.",
                    Channel = NotificationChannels.Email,
                    Status = "Sent",
                    SentAt = DateTime.Now,
                    CreatedAt = DateTime.Now
                },
                new AppNotification
                {
                    Recipient = "تحليل البريد",
                    Email = "analytics@example.com",
                    NotificationType = NotificationTypes.PaymentReceipt,
                    Message = "رسالة بريد ناجحة.",
                    Channel = NotificationChannels.Email,
                    Status = "Sent",
                    SentAt = DateTime.Now,
                    CreatedAt = DateTime.Now
                },
                new AppNotification
                {
                    Recipient = "تحليل واتساب",
                    PhoneNumber = "+967700000000",
                    NotificationType = NotificationTypes.PaymentReminder,
                    Message = "رسالة واتساب فاشلة.",
                    Channel = NotificationChannels.WhatsApp,
                    Status = "Failed",
                    ErrorMessage = "تعذر الإرسال.",
                    CreatedAt = DateTime.Now
                },
                new AppNotification
                {
                    Recipient = "تحليل SMS",
                    PhoneNumber = "+967711111111",
                    NotificationType = NotificationTypes.CenterAnnouncement,
                    Message = "رسالة SMS في الانتظار.",
                    Channel = NotificationChannels.Sms,
                    Status = "Queued",
                    CreatedAt = DateTime.Now
                });

            await db.SaveChangesAsync();
            return true;
        });

        using var scope = Factory.Services.CreateScope();
        var inbox = scope.ServiceProvider.GetRequiredService<INotificationInboxService>();
        var snapshot = await inbox.GetEngagementAsync();

        Assert.True(snapshot.InAppTotal >= 25);
        Assert.True(snapshot.InAppRead >= 12);
        Assert.True(snapshot.InAppUnread >= 1);
        Assert.Equal(snapshot.InAppTotal - snapshot.InAppRead, snapshot.InAppUnread);
        Assert.InRange(snapshot.InAppReadPercent, 0, 100);

        var email = Assert.Single(snapshot.Channels, row => row.Channel == NotificationChannels.Email);
        Assert.True(email.Sent >= 2);
        Assert.Equal(email.Total, email.Sent + email.Failed + email.Queued + email.Other);

        var whatsApp = Assert.Single(snapshot.Channels, row => row.Channel == NotificationChannels.WhatsApp);
        Assert.True(whatsApp.Failed >= 1);

        var sms = Assert.Single(snapshot.Channels, row => row.Channel == NotificationChannels.Sms);
        Assert.True(sms.Queued >= 1);

        Assert.InRange(snapshot.TopTypes.Count, 1, 10);
        var top = Assert.Single(snapshot.TopTypes, row => row.Type == uniqueType);
        Assert.Equal(25, top.Count);
        Assert.Equal(NotificationTypes.Label(uniqueType), top.Label);
    }

    [Fact]
    public async Task Notification_analytics_page_requires_view_notifications_permission()
    {
        var viewer = await ContentTestSupport.CreateUserWithRoleAsync(_fixture, AdminPermissions.ViewNotifications);
        var viewerClient = await ContentTestSupport.SignInAsync(_fixture, viewer.Username, viewer.Password);
        Assert.True(await viewerClient.CanOpenAsync("/NotificationsAdmin/Analytics"));

        var html = System.Net.WebUtility.HtmlDecode(
            await viewerClient.GetStringAsync("/NotificationsAdmin/Analytics"));
        Assert.Contains("تحليلات الإشعارات", html);
        Assert.Contains("معدل القراءة", html);
        Assert.Contains("نسبة النجاح", html);
        Assert.Contains("aria-live", html);
        Assert.Contains("<caption", html);

        var outsider = await ContentTestSupport.CreateUserWithRoleAsync(_fixture, AdminPermissions.ManageUsers);
        var outsiderClient = await ContentTestSupport.SignInAsync(_fixture, outsider.Username, outsider.Password);
        Assert.True(await outsiderClient.IsDeniedAsync("/NotificationsAdmin/Analytics"));
    }
}
