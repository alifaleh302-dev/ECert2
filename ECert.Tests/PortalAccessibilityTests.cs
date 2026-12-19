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
    public async Task Analytics_views_are_rtl_with_one_h1_live_regions_and_appropriate_data_semantics()
    {
        var courseId = await Factory.CreateCourseAsync(ContentTestSupport.Unique("دورة قراءات اللوحة"));
        var student = await Factory.SeedPortalStudentAsync(ContentTestSupport.NewPhone(), courseId: courseId);
        var contentId = await ContentTestSupport.InsertContentAsync(Factory, ContentTestSupport.Unique("قراءات اللوحة"));
        await Factory.WithDbAsync(async db =>
        {
            db.ContentReads.Add(new ECert.Models.ContentRead
            {
                StudentId = student.StudentId, ContentItemId = contentId, ReadAt = DateTime.Now.AddMinutes(-1)
            });
            await db.SaveChangesAsync();
            return true;
        });

        var contentViewer = await ContentTestSupport.CreateUserWithRoleAsync(_fixture, AdminPermissions.ViewContent);
        var contentClient = await ContentTestSupport.SignInAsync(
            _fixture, contentViewer.Username, contentViewer.Password);

        var contentHtml = System.Net.WebUtility.HtmlDecode(
            await contentClient.GetStringAsync("/Content/Analytics"));
        Assert.Equal(1, CountHeadings(contentHtml, "h1"));
        Assert.Contains("dir=\"rtl\"", contentHtml);
        Assert.Contains("aria-labelledby=\"co-recent-title\"", contentHtml);
        Assert.Contains("id=\"co-rank-title\"", contentHtml);
        Assert.Contains("role=\"status\" aria-live=\"polite\"", contentHtml);
        Assert.Contains("<ol class=\"co-ranked-posts\" role=\"list\" aria-labelledby=\"co-rank-title\"", contentHtml);
        Assert.Contains("عدد القراءات:", contentHtml);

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

    /// <summary>
    /// The payments page lists the student's approved refunds with their status and a negative amount,
    /// so a refund is visible as a movement rather than silently reducing the invoice.
    /// </summary>
    [Fact]
    public async Task Payments_page_lists_an_approved_refund_with_its_status()
    {
        var courseId = await Factory.CreateCourseAsync($"دورة استرداد معتمد {Guid.NewGuid():N}"[..28]);
        var phone = ContentTestSupport.NewPhone();
        var seed = await Factory.SeedPortalStudentAsync(phone, fullName: "طالب استرداد",
            courseId: courseId, invoiceTotal: 500m, invoicePaid: 500m);
        await Factory.WithDbAsync(async db =>
        {
            db.Refunds.Add(new ECert.Models.Refund
            {
                InvoiceId = seed.InvoiceId!.Value,
                RegistrationId = seed.RegistrationId,
                Amount = 150m,
                Reason = "انسحاب المتدرب",
                RefundMethod = "Cash",
                ReceiptNumber = $"R-{Guid.NewGuid():N}"[..12],
                RefundDate = DateTime.Now,
                RefundedBy = "اختبار",
                Status = ECert.Models.RefundStatus.Approved
            });
            await db.SaveChangesAsync();
            return true;
        });
        var client = await SignInPortalAsync(phone);

        var html = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/portal/payments"));

        Assert.Contains("سجل الاستردادات", html);
        Assert.Contains("معتمد", html);
        Assert.Contains("-150", html);
    }

    /// <summary>
    /// A pending refund shows as «قيد المراجعة» in the portal and blocks the certificate with its own
    /// reason on the course page instead of the generic completion text.
    /// </summary>
    [Fact]
    public async Task A_pending_refund_shows_as_under_review_and_explains_the_certificate_block()
    {
        var courseId = await Factory.CreateCourseAsync($"دورة استرداد معلّق {Guid.NewGuid():N}"[..28]);
        var phone = ContentTestSupport.NewPhone();
        var seed = await Factory.SeedPortalStudentAsync(phone, fullName: "طالب استرداد معلّق",
            courseId: courseId, invoiceTotal: 500m, invoicePaid: 500m);
        await Factory.WithDbAsync(async db =>
        {
            db.Refunds.Add(new ECert.Models.Refund
            {
                InvoiceId = seed.InvoiceId!.Value,
                RegistrationId = seed.RegistrationId,
                Amount = 100m,
                Reason = "طلب استرداد",
                RefundMethod = "Cash",
                ReceiptNumber = $"R-{Guid.NewGuid():N}"[..12],
                RefundDate = DateTime.Now,
                RefundedBy = "اختبار",
                Status = ECert.Models.RefundStatus.PendingApproval
            });
            await db.SaveChangesAsync();
            return true;
        });
        var client = await SignInPortalAsync(phone);

        var paymentsHtml = System.Net.WebUtility.HtmlDecode(
            await client.GetStringAsync("/portal/payments"));
        Assert.Contains("قيد المراجعة", paymentsHtml);

        var courseHtml = System.Net.WebUtility.HtmlDecode(
            await client.GetStringAsync($"/portal/courses/{seed.RegistrationId}"));
        Assert.Contains("يوجد طلب استرداد قيد المراجعة؛ تُصدر الشهادة بعد اعتماده أو إلغائه.", courseHtml);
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
