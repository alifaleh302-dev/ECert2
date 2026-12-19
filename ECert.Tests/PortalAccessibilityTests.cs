using System.Text.RegularExpressions;
using ECert.Services;
using ECert.Tests.Infrastructure;
using Xunit;

namespace ECert.Tests;

/// <summary>
/// Accessibility and RTL guardrails for the portal content/notification pages and the new admin
/// analytics tabs: one h1, landmarks, live regions, labelled controls, focus styles and 44px targets.
/// </summary>
[Collection(AppCollection.Name)]
public class PortalAccessibilityTests
{
    private readonly AppFixture _fixture;

    public PortalAccessibilityTests(AppFixture fixture) => _fixture = fixture;

    private TestAppFactory Factory => _fixture.Factory;

    [Theory]
    [InlineData("/portal")]
    [InlineData("/portal/events")]
    [InlineData("/portal/notifications")]
    public async Task Portal_pages_have_one_h1_landmarks_live_regions_and_rtl(string path)
    {
        var courseId = await Factory.CreateCourseAsync($"دورة الوصول {Guid.NewGuid():N}"[..24]);
        var phone = ContentTestSupport.NewPhone();
        await Factory.SeedPortalStudentAsync(phone, fullName: "طالب الوصول", courseId: courseId);
        var client = await SignInPortalAsync(phone);

        var html = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync(path));

        Assert.Equal(1, CountHeadings(html, "h1"));
        Assert.Contains("dir=\"rtl\"", html);
        Assert.Contains("lang=\"ar\"", html);
        Assert.Contains("<main", html);
        Assert.Contains("id=\"portalMain\"", html);
        Assert.Contains("pt-skip", html);
        Assert.Contains("aria-live", html);
        Assert.Contains("role=\"status\"", html);
    }

    [Fact]
    public async Task Feed_and_notification_filters_are_labelled_and_keyboard_operable()
    {
        var courseId = await Factory.CreateCourseAsync($"دورة التصفية {Guid.NewGuid():N}"[..24]);
        var phone = ContentTestSupport.NewPhone();
        var seed = await Factory.SeedPortalStudentAsync(phone, fullName: "طالب التصفية", courseId: courseId);
        await ContentTestSupport.InsertContentAsync(Factory, ContentTestSupport.Unique("محتوى تصفية"));
        await Factory.WithDbAsync(async db =>
        {
            db.InAppNotifications.Add(new ECert.Models.InAppNotification
            {
                StudentId = seed.StudentId,
                NotificationType = ECert.Models.NotificationTypes.CenterAnnouncement,
                Title = "إشعار تصفية",
                Body = "نص إشعار التصفية.",
                Priority = ECert.Models.ContentPriorities.Normal,
                CreatedAt = DateTime.Now
            });
            await db.SaveChangesAsync();
            return true;
        });
        var client = await SignInPortalAsync(phone);

        var eventsHtml = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/portal/events"));
        Assert.Contains("data-portal-filter-scope=\"feed\"", eventsHtml);
        Assert.Contains("data-role=\"search\"", eventsHtml);
        Assert.Contains("data-role=\"filter\"", eventsHtml);
        Assert.Contains("data-role=\"sort\"", eventsHtml);
        Assert.Contains("aria-label=\"البحث في المحتوى المخصص لك\"", eventsHtml);
        Assert.DoesNotContain("aria-label=\"تصفية حسب نوع البطاقة\"", eventsHtml);
        Assert.Contains("aria-label=\"ترتيب المحتوى المخصص\"", eventsHtml);

        var notificationsHtml = System.Net.WebUtility.HtmlDecode(
            await client.GetStringAsync("/portal/notifications"));
        Assert.Contains("data-portal-filter-scope=\"notifications\"", notificationsHtml);
        Assert.Contains("aria-label=\"تصفية الإشعارات\"", notificationsHtml);
        Assert.Contains("aria-label=\"البحث في الإشعارات\"", notificationsHtml);
    }

    [Fact]
    public async Task Portal_styles_expose_focus_states_reduced_motion_and_44px_targets()
    {
        var anonymous = AppClient.Create(Factory);
        var css = await anonymous.GetStringAsync("/css/portal.css");

        Assert.Contains(":focus-visible", css);
        Assert.Contains("outline: 3px solid", css);
        Assert.Contains("min-height: 44px", css);
        Assert.Contains("prefers-reduced-motion", css);
        Assert.Contains(".pt-feed-card", css);
    }

    [Fact]
    public async Task Analytics_views_are_rtl_with_one_h1_live_regions_and_captioned_tables()
    {
        var contentViewer = await ContentTestSupport.CreateUserWithRoleAsync(_fixture, AdminPermissions.ViewContent);
        var contentClient = await ContentTestSupport.SignInAsync(
            _fixture, contentViewer.Username, contentViewer.Password);

        var contentHtml = System.Net.WebUtility.HtmlDecode(
            await contentClient.GetStringAsync("/Content/Analytics"));
        Assert.Equal(1, CountHeadings(contentHtml, "h1"));
        Assert.Contains("dir=\"rtl\"", contentHtml);
        Assert.Contains("aria-live", contentHtml);
        Assert.Contains("<table", contentHtml);
        Assert.Contains("<caption", contentHtml);
        Assert.Contains("role=\"progressbar\"", contentHtml);
        Assert.Contains("aria-valuenow", contentHtml);

        var notificationViewer = await ContentTestSupport.CreateUserWithRoleAsync(
            _fixture, AdminPermissions.ViewNotifications);
        var notificationClient = await ContentTestSupport.SignInAsync(
            _fixture, notificationViewer.Username, notificationViewer.Password);

        var notificationHtml = System.Net.WebUtility.HtmlDecode(
            await notificationClient.GetStringAsync("/NotificationsAdmin/Analytics"));
        Assert.Equal(1, CountHeadings(notificationHtml, "h1"));
        Assert.Contains("dir=\"rtl\"", notificationHtml);
        Assert.Contains("aria-live", notificationHtml);
        Assert.Contains("<table", notificationHtml);
        Assert.Contains("<caption", notificationHtml);
        Assert.Contains("role=\"progressbar\"", notificationHtml);
        Assert.Contains("aria-valuenow", notificationHtml);
    }

    private static int CountHeadings(string html, string tag) =>
        Regex.Matches(html, $"<{tag}[\\s>]", RegexOptions.IgnoreCase).Count;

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
