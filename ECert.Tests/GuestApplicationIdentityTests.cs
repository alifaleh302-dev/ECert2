using System.Net;
using System.Text.RegularExpressions;
using ECert.Models;
using ECert.Services;
using ECert.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ECert.Tests;

/// <summary>
/// End-to-end coverage for guest applications whose identity is unresolved: the guest verifies a
/// phone, manages the application with a token, and staff explicitly links or creates the student.
/// </summary>
[Collection(AppCollection.Name)]
public class GuestApplicationIdentityTests
{
    private readonly AppFixture _fixture;

    public GuestApplicationIdentityTests(AppFixture fixture) => _fixture = fixture;

    private TestAppFactory Factory => _fixture.Factory;

    [Fact]
    public async Task Guest_can_edit_before_review_and_the_edit_is_audited()
    {
        var courseId = await Factory.FirstOpenCourseIdAsync();
        var app = await SubmitGuestAsync(courseId);
        var (token, otpToken) = await VerifyManageAsync(app);

        var response = await app.Client.PostFormAsync(
            ManagePath(app.ManageUrl),
            "/Registration/UpdateGuest",
            new Dictionary<string, string>
            {
                ["token"] = token,
                ["otpToken"] = otpToken,
                ["FullNameArabic"] = "الاسم بعد التعديل",
                ["FullNameEnglish"] = "Edited Name",
                ["Email"] = "edited@example.com",
                ["Gender"] = "Female"
            });
        response.EnsureSuccessStatusCode();

        var application = await Factory.WithDbAsync(db => db.Applications.AsNoTracking()
            .SingleAsync(a => a.ApplicationId == app.ApplicationId));
        Assert.Equal("الاسم بعد التعديل", application.SubmittedFullNameArabic);
        Assert.Equal("edited@example.com", application.SubmittedEmail);
        Assert.NotNull(application.SubmittedDataUpdatedAt);
        Assert.Equal(ApplicationStages.Submitted, application.Stage);

        var audit = await Factory.WithDbAsync(db => db.AuditLogs.AsNoTracking()
            .Where(l => l.EntityType == "Application" && l.EntityId == app.ApplicationId)
            .Select(l => l.Action).ToListAsync());
        Assert.Contains("GuestEdit", audit);
    }

    [Fact]
    public async Task Guest_can_cancel_before_review_and_the_token_is_revoked()
    {
        var courseId = await Factory.FirstOpenCourseIdAsync();
        var app = await SubmitGuestAsync(courseId);
        var (token, otpToken) = await VerifyManageAsync(app);

        var response = await app.Client.PostFormAsync(
            ManagePath(app.ManageUrl),
            "/Registration/CancelGuest",
            new Dictionary<string, string>
            {
                ["token"] = token,
                ["otpToken"] = otpToken,
                ["reason"] = "غيّرت رأيي"
            });
        response.EnsureSuccessStatusCode();

        var application = await Factory.WithDbAsync(db => db.Applications.AsNoTracking()
            .SingleAsync(a => a.ApplicationId == app.ApplicationId));
        Assert.Equal(ApplicationStages.Cancelled, application.Stage);
        Assert.Null(application.StudentId);

        var tokens = await Factory.WithDbAsync(db => db.GuestApplicationAccessTokens.AsNoTracking()
            .Where(t => t.ApplicationId == app.ApplicationId).ToListAsync());
        Assert.NotEmpty(tokens);
        Assert.All(tokens, t => Assert.NotNull(t.RevokedAt));

        var audit = await Factory.WithDbAsync(db => db.AuditLogs.AsNoTracking()
            .Where(l => l.EntityType == "Application" && l.EntityId == app.ApplicationId)
            .Select(l => l.Action).ToListAsync());
        Assert.Contains("GuestCancel", audit);
    }

    [Fact]
    public async Task Edit_and_cancel_are_blocked_after_staff_starts_review()
    {
        var courseId = await Factory.FirstOpenCourseIdAsync();
        var app = await SubmitGuestAsync(courseId);
        var admin = await AdminAsync();

        var started = await admin.PostFormAsync(
            $"/Applications/Details/{app.ApplicationId}",
            "/Applications/StartReview",
            new Dictionary<string, string> { ["id"] = app.ApplicationId.ToString() });
        started.EnsureSuccessStatusCode();

        var page = System.Net.WebUtility.HtmlDecode(
            await app.Client.GetStringAsync(ManagePath(app.ManageUrl)));
        Assert.Contains("بدأ فريق المركز مراجعة", page);

        var send = await app.Client.PostFormAsync(
            $"/Registration/Register?courseId={courseId}",
            "/Registration/SendManageOtp",
            new Dictionary<string, string> { ["token"] = ExtractToken(app.ManageUrl) });
        send.EnsureSuccessStatusCode();
        Assert.Contains("بدأ فريق المركز مراجعة",
            System.Net.WebUtility.HtmlDecode(await send.Content.ReadAsStringAsync()));

        var application = await Factory.WithDbAsync(db => db.Applications.AsNoTracking()
            .SingleAsync(a => a.ApplicationId == app.ApplicationId));
        Assert.Equal(ApplicationStages.UnderReview, application.Stage);
        Assert.Null(application.StudentId);
    }

    [Fact]
    public async Task Staff_can_link_an_unresolved_application_to_an_existing_student()
    {
        var courseId = await Factory.FirstOpenCourseIdAsync();
        var app = await SubmitGuestAsync(courseId);
        var phone = "+96777" + Random.Shared.Next(1000000, 9999999);
        var seed = await Factory.SeedPortalStudentAsync(phone, email: $"link.{Guid.NewGuid():N}@example.com",
            fullName: "طالب موجود");

        var admin = await AdminAsync();
        var response = await admin.PostFormAsync(
            $"/IdentityReview/Details/{app.ApplicationId}",
            "/IdentityReview/Link",
            new Dictionary<string, string>
            {
                ["id"] = app.ApplicationId.ToString(),
                ["studentId"] = seed.StudentId.ToString(),
                ["note"] = "تحقق من الهوية عبر الاتصال",
                ["phoneVerified"] = "true"
            });
        response.EnsureSuccessStatusCode();

        var application = await Factory.WithDbAsync(db => db.Applications.AsNoTracking()
            .SingleAsync(a => a.ApplicationId == app.ApplicationId));
        Assert.Equal(seed.StudentId, application.StudentId);
        Assert.Equal(ApplicationIdentityStatuses.Linked, application.IdentityStatus);
        Assert.NotNull(application.IdentityResolvedAt);
        Assert.False(string.IsNullOrWhiteSpace(application.IdentityResolvedBy));

        var audit = await Factory.WithDbAsync(db => db.AuditLogs.AsNoTracking()
            .Where(l => l.EntityType == "Application" && l.EntityId == app.ApplicationId)
            .Select(l => l.Action).ToListAsync());
        Assert.Contains("IdentityLink", audit);

        // A linked application is a normal application and still loads in the staff workspace.
        var details = await admin.GetAsync($"/Applications/Details/{app.ApplicationId}");
        Assert.Equal(HttpStatusCode.OK, details.StatusCode);
    }

    [Fact]
    public async Task Staff_can_create_a_student_from_the_submitted_data()
    {
        var courseId = await Factory.FirstOpenCourseIdAsync();
        var app = await SubmitGuestAsync(courseId);
        var admin = await AdminAsync();

        var response = await admin.PostFormAsync(
            $"/IdentityReview/Details/{app.ApplicationId}",
            "/IdentityReview/CreateStudent",
            new Dictionary<string, string>
            {
                ["id"] = app.ApplicationId.ToString(),
                ["note"] = "لا توجد هوية سابقة",
                ["phoneVerified"] = "true"
            });
        response.EnsureSuccessStatusCode();

        var application = await Factory.WithDbAsync(db => db.Applications.AsNoTracking()
            .SingleAsync(a => a.ApplicationId == app.ApplicationId));
        Assert.NotNull(application.StudentId);
        Assert.Equal(ApplicationIdentityStatuses.Created, application.IdentityStatus);

        var student = await Factory.WithDbAsync(db => db.Students.AsNoTracking()
            .SingleAsync(s => s.StudentId == application.StudentId));
        Assert.Equal(PhoneNumbers.Normalize(app.Phone), student.Phone);
        Assert.Equal(app.Name, student.FullNameArabic);
        // Staff explicitly confirmed the phone check before creating the student.
        Assert.NotNull(student.PhoneVerifiedAt);
        var staffVerification = await Factory.WithDbAsync(db => db.ApplicationPhoneVerifications.AsNoTracking()
            .SingleOrDefaultAsync(v => v.ApplicationId == app.ApplicationId &&
                                       v.Channel == ApplicationPhoneVerification.ChannelStaff));
        Assert.NotNull(staffVerification);
        Assert.NotNull(staffVerification!.VerifiedAt);

        var audit = await Factory.WithDbAsync(db => db.AuditLogs.AsNoTracking()
            .Where(l => l.EntityType == "Application" && l.EntityId == app.ApplicationId)
            .Select(l => l.Action).ToListAsync());
        Assert.Contains("IdentityCreateStudent", audit);
    }

    [Fact]
    public async Task Staff_must_confirm_phone_verification_before_creating_a_student()
    {
        var courseId = await Factory.FirstOpenCourseIdAsync();
        var app = await SubmitGuestAsync(courseId);
        var admin = await AdminAsync();

        var response = await admin.PostFormAsync(
            $"/IdentityReview/Details/{app.ApplicationId}",
            "/IdentityReview/CreateStudent",
            new Dictionary<string, string>
            {
                ["id"] = app.ApplicationId.ToString(),
                ["note"] = "بدون تأكيد التحقق"
            });
        response.EnsureSuccessStatusCode();

        var application = await Factory.WithDbAsync(db => db.Applications.AsNoTracking()
            .SingleAsync(a => a.ApplicationId == app.ApplicationId));
        Assert.Null(application.StudentId);
        Assert.Equal(ApplicationIdentityStatuses.Unresolved, application.IdentityStatus);
    }

    [Fact]
    public async Task Creating_a_student_is_blocked_when_the_phone_belongs_to_an_existing_identity()
    {
        var courseId = await Factory.FirstOpenCourseIdAsync();
        var phone = NewLocalPhone();
        var normalized = PhoneNumbers.Normalize(phone)!;
        var seed = await Factory.SeedPortalStudentAsync(normalized,
            email: $"existing.{Guid.NewGuid():N}@example.com", fullName: "هوية مسجلة");
        var app = await SubmitGuestAsync(courseId, phone);

        var admin = await AdminAsync();
        var response = await admin.PostFormAsync(
            $"/IdentityReview/Details/{app.ApplicationId}",
            "/IdentityReview/CreateStudent",
            new Dictionary<string, string>
            {
                ["id"] = app.ApplicationId.ToString(),
                ["phoneVerified"] = "true"
            });
        response.EnsureSuccessStatusCode();

        var application = await Factory.WithDbAsync(db => db.Applications.AsNoTracking()
            .SingleAsync(a => a.ApplicationId == app.ApplicationId));
        Assert.Null(application.StudentId);
        Assert.Equal(ApplicationIdentityStatuses.Unresolved, application.IdentityStatus);

        var students = await Factory.WithDbAsync(db => db.Students.AsNoTracking()
            .Where(s => s.Phone == normalized && s.Status != StudentStatuses.Merged).ToListAsync());
        Assert.Single(students);
        Assert.Equal(seed.StudentId, students[0].StudentId);
    }

    [Fact]
    public async Task Duplicate_application_in_the_same_batch_is_surfaced_to_staff()
    {
        var courseId = await Factory.FirstOpenCourseIdAsync();
        var phone = NewLocalPhone();
        var first = await SubmitGuestAsync(courseId, phone);
        var firstBatchId = await Factory.WithDbAsync(db => db.Applications.AsNoTracking()
            .Where(a => a.ApplicationId == first.ApplicationId).Select(a => a.BatchId).SingleAsync());

        var second = await SubmitGuestAsync(courseId, phone, batchId: firstBatchId);
        Assert.NotEqual(first.ApplicationId, second.ApplicationId);

        var admin = await AdminAsync();
        var page = System.Net.WebUtility.HtmlDecode(
            await admin.GetStringAsync($"/IdentityReview/Details/{first.ApplicationId}"));
        Assert.Contains("طلب مكرر", page);
    }

    [Fact]
    public async Task Staff_can_transfer_an_unresolved_application_to_another_batch()
    {
        var courseId = await Factory.FirstOpenCourseIdAsync();
        var app = await SubmitGuestAsync(courseId);
        var targetBatchId = await CreateOpenBatchAsync(courseId);

        var admin = await AdminAsync();
        var response = await admin.PostFormAsync(
            $"/IdentityReview/Details/{app.ApplicationId}",
            "/IdentityReview/Transfer",
            new Dictionary<string, string>
            {
                ["id"] = app.ApplicationId.ToString(),
                ["targetBatchId"] = targetBatchId.ToString()
            });
        response.EnsureSuccessStatusCode();

        var application = await Factory.WithDbAsync(db => db.Applications.AsNoTracking()
            .SingleAsync(a => a.ApplicationId == app.ApplicationId));
        Assert.Equal(targetBatchId, application.BatchId);

        var audit = await Factory.WithDbAsync(db => db.AuditLogs.AsNoTracking()
            .Where(l => l.EntityType == "Application" && l.EntityId == app.ApplicationId)
            .Select(l => l.Action).ToListAsync());
        Assert.Contains("TransferApplication", audit);
    }

    [Fact]
    public async Task Requesting_a_correction_reopens_the_guest_edit_link()
    {
        var courseId = await Factory.FirstOpenCourseIdAsync();
        var app = await SubmitGuestAsync(courseId);
        var admin = await AdminAsync();

        var response = await admin.PostFormAsync(
            $"/IdentityReview/Details/{app.ApplicationId}",
            "/IdentityReview/RequestCorrection",
            new Dictionary<string, string>
            {
                ["id"] = app.ApplicationId.ToString(),
                ["note"] = "يرجى تصحيح الاسم"
            });
        response.EnsureSuccessStatusCode();

        var application = await Factory.WithDbAsync(db => db.Applications.AsNoTracking()
            .SingleAsync(a => a.ApplicationId == app.ApplicationId));
        Assert.Equal(ApplicationStages.CorrectionRequested, application.Stage);

        // The old link is revoked; the replacement link shown to staff is editable after OTP.
        var oldPage = System.Net.WebUtility.HtmlDecode(
            await app.Client.GetStringAsync(ManagePath(app.ManageUrl)));
        Assert.Contains("رابط الطلب غير صالح", oldPage);

        var staffPage = System.Net.WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        var replacementUrl = ExtractManageUrl(staffPage);
        var replacementPage = System.Net.WebUtility.HtmlDecode(
            await app.Client.GetStringAsync(ManagePath(replacementUrl)));
        Assert.Contains("إدارة الطلب", replacementPage);
    }

    [Fact]
    public async Task Existing_linked_applications_still_load_after_the_identity_change()
    {
        var courseId = await Factory.FirstOpenCourseIdAsync();
        var app = await SubmitGuestAsync(courseId);
        var phone = "+96777" + Random.Shared.Next(1000000, 9999999);
        var seed = await Factory.SeedPortalStudentAsync(phone, email: $"legacy.{Guid.NewGuid():N}@example.com",
            fullName: "طلب قديم");
        var admin = await AdminAsync();

        await admin.PostFormAsync(
            $"/IdentityReview/Details/{app.ApplicationId}",
            "/IdentityReview/Link",
            new Dictionary<string, string>
            {
                ["id"] = app.ApplicationId.ToString(),
                ["studentId"] = seed.StudentId.ToString(),
                ["phoneVerified"] = "true"
            });

        var linked = await Factory.WithDbAsync(db => db.Applications.AsNoTracking()
            .Include(a => a.Student)
            .SingleAsync(a => a.ApplicationId == app.ApplicationId));
        Assert.NotNull(linked.Student);

        var details = await admin.GetAsync($"/Applications/Details/{app.ApplicationId}");
        Assert.Equal(HttpStatusCode.OK, details.StatusCode);
    }

    [Fact]
    public async Task Identity_review_queue_and_duplicate_dashboard_load_for_staff()
    {
        var courseId = await Factory.FirstOpenCourseIdAsync();
        await SubmitGuestAsync(courseId);
        var admin = await AdminAsync();

        var queue = await admin.GetAsync("/IdentityReview");
        Assert.Equal(HttpStatusCode.OK, queue.StatusCode);
        Assert.Contains("مراجعة هوية الطلبات",
            System.Net.WebUtility.HtmlDecode(await queue.Content.ReadAsStringAsync()));

        var duplicates = await admin.GetAsync("/IdentityReview/Duplicates");
        Assert.Equal(HttpStatusCode.OK, duplicates.StatusCode);
        Assert.Contains("لوحة التكرارات والهويات",
            System.Net.WebUtility.HtmlDecode(await duplicates.Content.ReadAsStringAsync()));
    }

    [Fact]
    public async Task Unresolved_application_loads_in_the_staff_workspace_with_a_review_link()
    {
        var courseId = await Factory.FirstOpenCourseIdAsync();
        var app = await SubmitGuestAsync(courseId);
        var admin = await AdminAsync();

        var response = await admin.GetAsync($"/Applications/Details/{app.ApplicationId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var html = System.Net.WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        Assert.Contains("هوية هذا الطلب غير محلولة", html);
        Assert.Contains("مراجعة الهوية", html);
    }

    [Fact]
    public async Task Schema_backfill_marks_existing_student_links_as_linked()
    {
        var courseId = await Factory.FirstOpenCourseIdAsync();
        var app = await SubmitGuestAsync(courseId);
        var phone = "+96777" + Random.Shared.Next(1000000, 9999999);
        var seed = await Factory.SeedPortalStudentAsync(phone, email: $"legacy.{Guid.NewGuid():N}@example.com",
            fullName: "طلب قديم");
        var admin = await AdminAsync();

        await admin.PostFormAsync(
            $"/IdentityReview/Details/{app.ApplicationId}",
            "/IdentityReview/Link",
            new Dictionary<string, string>
            {
                ["id"] = app.ApplicationId.ToString(),
                ["studentId"] = seed.StudentId.ToString(),
                ["phoneVerified"] = "true"
            });

        // Simulate a pre-migration row that has a student link but the new column default.
        await Factory.WithDbAsync(async db =>
        {
            var application = await db.Applications.SingleAsync(a => a.ApplicationId == app.ApplicationId);
            application.IdentityStatus = ApplicationIdentityStatuses.Unresolved;
            await db.SaveChangesAsync();
            return true;
        });

        using var scope = Factory.Services.CreateScope();
        var schema = scope.ServiceProvider.GetRequiredService<GuestApplicationSchemaMigrationService>();
        await schema.EnsureAsync();

        var backfilled = await Factory.WithDbAsync(db => db.Applications.AsNoTracking()
            .SingleAsync(a => a.ApplicationId == app.ApplicationId));
        Assert.Equal(ApplicationIdentityStatuses.Linked, backfilled.IdentityStatus);
        Assert.False(backfilled.IsIdentityUnresolved);
    }

    private sealed record GuestApp(
        int ApplicationId, string ApplicationNumber, string ManageUrl, string Phone, string Name,
        AppClient Client);

    private async Task<GuestApp> SubmitGuestAsync(
        int courseId, string? phone = null, int? batchId = null, string? name = null)
    {
        var localPhone = phone ?? NewLocalPhone();
        var normalized = PhoneNumbers.Normalize(localPhone)!;
        var fullName = name ?? "متقدم ضيف " + Guid.NewGuid().ToString("N")[..6];
        var client = AppClient.Create(Factory);

        var fields = new Dictionary<string, string>
        {
            ["CourseId"] = courseId.ToString(),
            ["FullNameArabic"] = fullName,
            ["FullNameEnglish"] = "Guest Applicant",
            ["Gender"] = "Male",
            ["Phone"] = localPhone
        };
        if (batchId.HasValue) fields["BatchId"] = batchId.Value.ToString();

        var (draftToken, review) = await GuestRegistrationFlow.StartWithHtmlAsync(client, courseId, fields);
        Assert.Null(Factory.Messages.LastCodeFor(normalized));
        Assert.Contains("راجع طلبك", System.Net.WebUtility.HtmlDecode(review));

        var response = await GuestRegistrationFlow.SubmitAsync(client, courseId, draftToken);
        response.EnsureSuccessStatusCode();
        var html = System.Net.WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        Assert.Contains("تم استلام طلبك", html);
        var manageUrl = ExtractManageUrl(html);

        var application = await Factory.WithDbAsync(db => db.Applications.AsNoTracking()
            .Where(a => a.SubmittedPhone == normalized && a.CourseId == courseId)
            .OrderByDescending(a => a.ApplicationId)
            .FirstAsync());
        Assert.Null(application.StudentId);
        Assert.Equal(ApplicationIdentityStatuses.Unresolved, application.IdentityStatus);

        return new GuestApp(application.ApplicationId, application.ApplicationNumber, manageUrl,
            localPhone, fullName, client);
    }

    private async Task<(string Token, string OtpToken)> VerifyManageAsync(GuestApp app)
    {
        var path = ManagePath(app.ManageUrl);
        var page = await app.Client.GetStringAsync(path);
        var token = GuestRegistrationFlow.HiddenValue(page, "token");

        var send = await app.Client.PostFormAsync(path, "/Registration/SendManageOtp",
            new Dictionary<string, string> { ["token"] = token });
        send.EnsureSuccessStatusCode();
        var sendHtml = System.Net.WebUtility.HtmlDecode(await send.Content.ReadAsStringAsync());
        var otpToken = GuestRegistrationFlow.HiddenValue(sendHtml, "otpToken");

        var code = Factory.Messages.LastCodeFor(PhoneNumbers.Normalize(app.Phone)!);
        Assert.NotNull(code);

        var verify = await app.Client.PostFormAsync(path, "/Registration/VerifyManageOtp",
            new Dictionary<string, string>
            {
                ["token"] = token,
                ["otpToken"] = otpToken,
                ["code"] = code!
            });
        verify.EnsureSuccessStatusCode();
        var verifyHtml = System.Net.WebUtility.HtmlDecode(await verify.Content.ReadAsStringAsync());
        Assert.Contains("تعديل الطلب", verifyHtml);

        return (token, otpToken);
    }

    private async Task<int> CreateOpenBatchAsync(int courseId)
    {
        return await Factory.WithDbAsync(async db =>
        {
            var source = await db.CourseBatches.AsNoTracking()
                .Where(b => b.CourseId == courseId)
                .OrderBy(b => b.BatchId)
                .FirstAsync();
            var batch = new CourseBatch
            {
                CourseId = courseId,
                BatchCode = "TR-" + Guid.NewGuid().ToString("N")[..8],
                Name = "دفعة نقل اختبار",
                Status = BatchStatuses.Open,
                Capacity = 10,
                Price = source.Price,
                StartDate = DateTime.Today.AddDays(30),
                EndDate = DateTime.Today.AddDays(60),
                CreatedAt = DateTime.Now
            };
            db.CourseBatches.Add(batch);
            await db.SaveChangesAsync();
            return batch.BatchId;
        });
    }

    private async Task<AppClient> AdminAsync()
    {
        var client = AppClient.Create(Factory);
        var landing = await client.LoginAsync("admin", TestAppFactory.AdminPassword);
        Assert.Equal("/Dashboard", landing);
        return client;
    }

    private static string ExtractManageUrl(string html)
    {
        var match = Regex.Match(html, "href=\"([^\"]*/Registration/Manage\\?token=[^\"]*)\"");
        Assert.True(match.Success, "manage link not found on the success page");
        return WebUtility.HtmlDecode(match.Groups[1].Value);
    }

    private static string ExtractToken(string manageUrl) =>
        Uri.UnescapeDataString(manageUrl[(manageUrl.IndexOf("token=", StringComparison.Ordinal) + 6)..]);

    private static string ManagePath(string manageUrl) =>
        new Uri(new Uri("http://localhost"), manageUrl).PathAndQuery;

    private static string NewLocalPhone() =>
        "77" + Random.Shared.Next(1000000, 9999999).ToString("D7");
}
