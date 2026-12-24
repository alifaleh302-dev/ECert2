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
    public async Task Guest_cannot_edit_before_review()
    {
        var courseId = await Factory.FirstOpenCourseIdAsync();
        var app = await SubmitGuestAsync(courseId);
        var (token, otpToken, _) = await VerifyManageAsync(app);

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
        Assert.False(response.IsSuccessStatusCode);

        var application = await Factory.WithDbAsync(db => db.Applications.AsNoTracking()
            .SingleAsync(a => a.ApplicationId == app.ApplicationId));
        Assert.Equal(app.Name, application.SubmittedFullNameArabic);
        Assert.Null(application.SubmittedDataUpdatedAt);
        Assert.Equal(ApplicationStages.UnderReview, application.Stage);

        var audit = await Factory.WithDbAsync(db => db.AuditLogs.AsNoTracking()
            .Where(l => l.EntityType == "Application" && l.EntityId == app.ApplicationId)
            .Select(l => l.Action).ToListAsync());
        Assert.DoesNotContain("GuestEdit", audit);
    }

    [Fact]
    public async Task Guest_manage_page_is_read_only()
    {
        var courseId = await Factory.FirstOpenCourseIdAsync();
        var app = await SubmitGuestAsync(courseId);
        var (_, _, html) = await VerifyManageAsync(app);
        Assert.Contains("تفاصيل الطلب", html);
        Assert.Contains("لا يمكن تعديل البيانات بعد إرسال الطلب", html);
        Assert.Contains("إلغاء الطلب", html);
        Assert.DoesNotContain("UpdateGuest", html);
        Assert.DoesNotContain("حفظ التعديلات", html);
    }

    [Fact]
    public async Task Guest_can_cancel_while_under_review_and_the_token_is_revoked()
    {
        var courseId = await Factory.FirstOpenCourseIdAsync();
        var app = await SubmitGuestAsync(courseId);
        var (token, otpToken, _) = await VerifyManageAsync(app);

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
    public async Task Staff_can_link_an_unresolved_application_to_an_existing_student()
    {
        var courseId = await Factory.FirstOpenCourseIdAsync();
        var app = await SubmitGuestAsync(courseId);
        var seed = await Factory.SeedPortalStudentAsync(app.Phone, email: $"link.{Guid.NewGuid():N}@example.com",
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
    public async Task Staff_cannot_request_a_guest_correction()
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
        Assert.False(response.IsSuccessStatusCode);

        var application = await Factory.WithDbAsync(db => db.Applications.AsNoTracking()
            .SingleAsync(a => a.ApplicationId == app.ApplicationId));
        Assert.Equal(ApplicationStages.UnderReview, application.Stage);
    }

    [Fact]
    public async Task Existing_linked_applications_still_load_after_the_identity_change()
    {
        var courseId = await Factory.FirstOpenCourseIdAsync();
        var app = await SubmitGuestAsync(courseId);
        var seed = await Factory.SeedPortalStudentAsync(app.Phone, email: $"legacy.{Guid.NewGuid():N}@example.com",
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
        var seed = await Factory.SeedPortalStudentAsync(app.Phone, email: $"legacy.{Guid.NewGuid():N}@example.com",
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

    [Fact]
    public async Task Staff_can_confirm_the_phone_without_resolving_identity()
    {
        var courseId = await Factory.FirstOpenCourseIdAsync();
        var app = await SubmitGuestAsync(courseId);
        var admin = await AdminAsync();

        var response = await admin.PostFormAsync(
            $"/IdentityReview/Details/{app.ApplicationId}",
            "/IdentityReview/ConfirmPhone",
            new Dictionary<string, string> { ["id"] = app.ApplicationId.ToString() });
        response.EnsureSuccessStatusCode();

        var application = await Factory.WithDbAsync(db => db.Applications.AsNoTracking()
            .SingleAsync(a => a.ApplicationId == app.ApplicationId));
        Assert.Null(application.StudentId);
        Assert.Equal(ApplicationIdentityStatuses.Unresolved, application.IdentityStatus);

        var verification = await Factory.WithDbAsync(db => db.ApplicationPhoneVerifications.AsNoTracking()
            .SingleOrDefaultAsync(v => v.ApplicationId == app.ApplicationId &&
                                       v.Channel == ApplicationPhoneVerification.ChannelStaff));
        Assert.NotNull(verification);
        Assert.NotNull(verification!.VerifiedAt);

        var audit = await Factory.WithDbAsync(db => db.AuditLogs.AsNoTracking()
            .Where(l => l.EntityType == "Application" && l.EntityId == app.ApplicationId)
            .Select(l => l.Action).ToListAsync());
        Assert.Contains("IdentityPhoneVerify", audit);
    }

    [Fact]
    public async Task Staff_can_export_selected_applications_as_csv()
    {
        var courseId = await Factory.FirstOpenCourseIdAsync();
        var app = await SubmitGuestAsync(courseId);
        var admin = await AdminAsync();

        var response = await admin.PostFormAsync(
            "/portal/login",
            "/IdentityReview/ExportSelected",
            new List<KeyValuePair<string, string>>
            {
                new("ids", app.ApplicationId.ToString())
            });
        response.EnsureSuccessStatusCode();
        Assert.Equal("text/csv", response.Content.Headers.ContentType?.MediaType);

        var csv = await response.Content.ReadAsStringAsync();
        Assert.Contains(app.ApplicationNumber, csv);
        Assert.Contains("ApplicationNumber", csv);
    }

    [Fact]
    public async Task Staff_cannot_link_before_confirming_the_phone()
    {
        var courseId = await Factory.FirstOpenCourseIdAsync();
        var app = await SubmitGuestAsync(courseId);
        var seed = await Factory.SeedPortalStudentAsync(app.Phone, email: $"gate.{Guid.NewGuid():N}@example.com",
            fullName: "طالب موجود");
        var admin = await AdminAsync();

        var response = await admin.PostFormAsync(
            $"/IdentityReview/Details/{app.ApplicationId}",
            "/IdentityReview/Link",
            new Dictionary<string, string>
            {
                ["id"] = app.ApplicationId.ToString(),
                ["studentId"] = seed.StudentId.ToString()
            });
        response.EnsureSuccessStatusCode();

        var application = await Factory.WithDbAsync(db => db.Applications.AsNoTracking()
            .SingleAsync(a => a.ApplicationId == app.ApplicationId));
        Assert.Null(application.StudentId);
        Assert.Equal(ApplicationIdentityStatuses.Unresolved, application.IdentityStatus);
    }

    [Fact]
    public async Task Quick_review_opens_the_next_unresolved_application_in_the_queue_with_skip_and_finish()
    {
        var courseId = await Factory.FirstOpenCourseIdAsync();
        var current = await SubmitGuestAsync(courseId);
        var next = await SubmitGuestAsync(courseId);
        var admin = await AdminAsync();
        using var response = await admin.GetAsync($"/IdentityReview/Quick?afterId={current.ApplicationId}&returnUrl=%2FPos");
        response.EnsureSuccessStatusCode();
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        Assert.Contains($"reviewId={next.ApplicationId}&", response.RequestMessage?.RequestUri?.Query);
        Assert.Contains($"data-identity-review=\"{next.ApplicationId}\"", html);
        Assert.Contains("id=\"identityQueuePanes\"", html);
        Assert.Contains("data-review-quick", html);
        Assert.Contains("تخطّي", html);
        Assert.Contains("إنهاء المراجعة السريعة", html);
        Assert.Contains("href=\"/Pos\"", html);
    }

    [Fact]
    public async Task Identity_bookmark_resolves_to_the_same_queue_panel_and_controls()
    {
        var courseId = await Factory.FirstOpenCourseIdAsync();
        var app = await SubmitGuestAsync(courseId);
        var admin = await AdminAsync();
        using var response = await admin.GetAsync($"/IdentityReview/Details/{app.ApplicationId}");
        response.EnsureSuccessStatusCode();
        Assert.Equal($"?reviewId={app.ApplicationId}", response.RequestMessage?.RequestUri?.Query);
        Assert.True(response.Headers.CacheControl?.NoStore == true);
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        Assert.Contains("id=\"identityQueuePanes\"", html);
        Assert.Contains($"data-identity-review=\"{app.ApplicationId}\"", html);
        Assert.DoesNotContain("identity-detail-page", html);
        Assert.DoesNotContain("href=\"/IdentityReview/Details/", html);
        Assert.Contains("action=\"/IdentityReview/CreateStudent\"", html);
        var missing = await admin.GetAsync("/IdentityReview?reviewId=2147483647");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task Queue_preview_respects_authentication_course_scope_and_action_permissions()
    {
        var courseId = await Factory.FirstOpenCourseIdAsync();
        var otherCourseId = await Factory.WithDbAsync(db => db.Courses.Where(c => c.CourseId != courseId)
            .Select(c => c.CourseId).FirstAsync());
        var app = await SubmitGuestAsync(courseId);
        var fragmentPath = $"/IdentityReview/QueueReview/{app.ApplicationId}";
        Assert.True(await AppClient.Create(Factory).IsDeniedAsync(fragmentPath));

        var outside = await Factory.CreateStaffUserAsync("other-review", new[] { AdminPermissions.ViewApplications }, otherCourseId);
        var outsideClient = AppClient.Create(Factory);
        await outsideClient.LoginAsync(outside.Username, TestAppFactory.AdminPassword);
        Assert.Equal(HttpStatusCode.NotFound, (await outsideClient.GetAsync(fragmentPath)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await outsideClient.GetAsync($"/IdentityReview?reviewId={app.ApplicationId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await outsideClient.GetAsync($"/IdentityReview/Details/{app.ApplicationId}")).StatusCode);

        var viewer = await Factory.CreateStaffUserAsync("view-review", new[] { AdminPermissions.ViewApplications }, courseId);
        var viewerClient = AppClient.Create(Factory);
        await viewerClient.LoginAsync(viewer.Username, TestAppFactory.AdminPassword);
        using var fragment = await viewerClient.GetAsync(fragmentPath);
        fragment.EnsureSuccessStatusCode();
        Assert.True(fragment.Headers.CacheControl?.NoStore == true);
        var html = WebUtility.HtmlDecode(await fragment.Content.ReadAsStringAsync());
        Assert.Contains(app.ApplicationNumber, html);
        Assert.Contains("لديك صلاحية العرض فقط.", html);
        Assert.DoesNotContain("data-review-form", html);
    }

    [Fact]
    public async Task Queue_preview_approval_uses_existing_staff_verification_and_returns_to_filtered_queue()
    {
        var courseId = await Factory.FirstOpenCourseIdAsync();
        var app = await SubmitGuestAsync(courseId);
        var admin = await AdminAsync();
        var fragmentPath = $"/IdentityReview/QueueReview/{app.ApplicationId}";
        var html = WebUtility.HtmlDecode(await admin.GetStringAsync(fragmentPath));
        Assert.Contains("action=\"/IdentityReview/CreateStudent\"", html);
        Assert.Contains("name=\"phoneVerified\" value=\"true\"", html);
        Assert.Contains("اعتمد فقط بعد التحقّق من الهاتف مع المتقدّم.", html);
        Assert.DoesNotContain("/IdentityReview/ConfirmPhone", html);

        var queue = $"/IdentityReview?courseId={courseId}&sort=oldest&page=1";
        using var response = await admin.PostFormAsync(fragmentPath, "/IdentityReview/CreateStudent", new Dictionary<string, string>
        {
            ["id"] = app.ApplicationId.ToString(),
            ["phoneVerified"] = "true",
            ["returnUrl"] = queue
        });
        response.EnsureSuccessStatusCode();
        Assert.Equal(queue, response.RequestMessage?.RequestUri?.PathAndQuery);
        Assert.DoesNotContain(app.ApplicationNumber, await response.Content.ReadAsStringAsync());

        var saved = await Factory.WithDbAsync(db => db.Applications.Include(a => a.Student)
            .SingleAsync(a => a.ApplicationId == app.ApplicationId));
        Assert.Equal(ApplicationIdentityStatuses.Created, saved.IdentityStatus);
        Assert.Equal(ApplicationStages.UnderReview, saved.Stage);
        Assert.Null(saved.EnrollmentId);
        Assert.Null(saved.SeatHeldUntil);
        Assert.NotNull(saved.Student?.PhoneVerifiedAt);
        Assert.Null(saved.Student!.EmailVerifiedAt);
        Assert.Equal(ApplicationPhoneVerification.ChannelStaff,
            await Factory.WithDbAsync(db => db.ApplicationPhoneVerifications
                .Where(v => v.ApplicationId == app.ApplicationId).Select(v => v.Channel).SingleAsync()));
        AssertNoOtpSent(PhoneNumbers.Normalize(app.Phone)!);
    }

    [Fact]
    public async Task New_account_filter_excludes_applications_matching_an_existing_student()
    {
        var courseId = await Factory.FirstOpenCourseIdAsync();
        var newName = "جديد " + Guid.NewGuid().ToString("N")[..8];
        var newApp = await SubmitGuestAsync(courseId, name: newName);

        var existingPhone = NewLocalPhone();
        await Factory.SeedPortalStudentAsync(existingPhone, fullName: "طالب مطابق");
        var matchedName = "مطابق " + Guid.NewGuid().ToString("N")[..8];
        var matchedApp = await SubmitGuestAsync(courseId, phone: existingPhone, name: matchedName);

        var admin = await AdminAsync();
        var newHtml = await admin.GetStringAsync(
            $"/IdentityReview?accountStatus=new&search={Uri.EscapeDataString(newName)}");
        Assert.Contains(newApp.ApplicationNumber, newHtml);
        Assert.DoesNotContain(matchedApp.ApplicationNumber, newHtml);
        Assert.Contains("مراجعة", newHtml);

        var matchedHtml = await admin.GetStringAsync(
            $"/IdentityReview?accountStatus=matched&search={Uri.EscapeDataString(matchedName)}");
        Assert.Contains(matchedApp.ApplicationNumber, matchedHtml);
        Assert.DoesNotContain(newApp.ApplicationNumber, matchedHtml);
    }

    [Fact]
    public async Task Verified_account_filter_requires_password_and_a_verified_channel()
    {
        var courseId = await Factory.FirstOpenCourseIdAsync();

        var verifiedPhone = NewLocalPhone();
        var verifiedEmail = $"verified-{Guid.NewGuid():N}@example.com";
        await Factory.SeedPortalStudentAsync(verifiedPhone, verifiedEmail, "طالب موثّق");
        var verifiedName = "موثّق " + Guid.NewGuid().ToString("N")[..8];
        var verifiedApp = await SubmitGuestAsync(courseId, phone: verifiedPhone, name: verifiedName);

        var unverifiedPhone = NewLocalPhone();
        var unverifiedEmail = $"unverified-{Guid.NewGuid():N}@example.com";
        await Factory.SeedPortalStudentAsync(unverifiedPhone, unverifiedEmail,
            "طالب بلا كلمة مرور", password: null);
        var unverifiedName = "غير موثّق " + Guid.NewGuid().ToString("N")[..8];
        var unverifiedApp = await SubmitGuestAsync(courseId, phone: unverifiedPhone, name: unverifiedName);

        var admin = await AdminAsync();
        var verifiedHtml = await admin.GetStringAsync(
            $"/IdentityReview?accountStatus=verified&search={Uri.EscapeDataString(verifiedName)}");
        Assert.Contains(verifiedApp.ApplicationNumber, verifiedHtml);
        Assert.DoesNotContain(unverifiedApp.ApplicationNumber, verifiedHtml);
        Assert.Contains("حساب موثّق", verifiedHtml);

        var unverifiedHtml = await admin.GetStringAsync(
            $"/IdentityReview?accountStatus=unverified&search={Uri.EscapeDataString(unverifiedName)}");
        Assert.Contains(unverifiedApp.ApplicationNumber, unverifiedHtml);
        Assert.DoesNotContain(verifiedApp.ApplicationNumber, unverifiedHtml);
        Assert.Contains("حساب موجود غير موثّق", unverifiedHtml);
    }

    [Fact]
    public async Task Bulk_create_students_and_bulk_move_to_trash_then_restore()
    {
        var courseId = await Factory.FirstOpenCourseIdAsync();
        var firstName = "جماعي أول " + Guid.NewGuid().ToString("N")[..6];
        var secondName = "جماعي ثان " + Guid.NewGuid().ToString("N")[..6];
        var first = await SubmitGuestAsync(courseId, name: firstName);
        var second = await SubmitGuestAsync(courseId, name: secondName);
        var admin = await AdminAsync();
        var returnUrl = $"/IdentityReview?accountStatus=new&search={Uri.EscapeDataString("جماعي")}";

        var create = await admin.PostFormAsync(
            "/portal/login",
            "/IdentityReview/BulkCreateStudents",
            new List<KeyValuePair<string, string>>
            {
                new("ids", first.ApplicationId.ToString()),
                new("ids", second.ApplicationId.ToString()),
                new("note", "إنشاء جماعي من الاختبار"),
                new("phoneVerified", "true"),
                new("returnUrl", returnUrl)
            });
        create.EnsureSuccessStatusCode();

        var linked = await Factory.WithDbAsync(db => db.Applications.AsNoTracking()
            .Where(a => a.ApplicationId == first.ApplicationId || a.ApplicationId == second.ApplicationId)
            .Select(a => a.StudentId)
            .ToListAsync());
        Assert.Equal(2, linked.Count);
        Assert.All(linked, id => Assert.NotNull(id));

        var delete = await admin.PostFormAsync(
            "/portal/login",
            "/IdentityReview/BulkDelete",
            new List<KeyValuePair<string, string>>
            {
                new("ids", first.ApplicationId.ToString()),
                new("ids", second.ApplicationId.ToString()),
                new("reason", "بيانات غير مرغوبة"),
                new("returnUrl", returnUrl)
            });
        delete.EnsureSuccessStatusCode();

        var deleted = await Factory.WithDbAsync(db => db.Applications.IgnoreQueryFilters()
            .Where(a => a.ApplicationId == first.ApplicationId || a.ApplicationId == second.ApplicationId)
            .ToListAsync());
        Assert.All(deleted, a => Assert.NotNull(a.DeletedAt));
        Assert.All(deleted, a => Assert.Equal("بيانات غير مرغوبة", a.DeleteReason));

        var visible = await Factory.WithDbAsync(db => db.Applications
            .CountAsync(a => a.ApplicationId == first.ApplicationId || a.ApplicationId == second.ApplicationId));
        Assert.Equal(0, visible);

        var trash = await admin.GetStringAsync($"/IdentityReview/Trash?search={Uri.EscapeDataString("جماعي")}");
        Assert.Contains(first.ApplicationNumber, trash);
        Assert.Contains(second.ApplicationNumber, trash);

        var restore = await admin.PostFormAsync(
            "/IdentityReview/Trash",
            "/IdentityReview/Restore",
            new Dictionary<string, string>
            {
                ["id"] = first.ApplicationId.ToString(),
                ["returnUrl"] = "/IdentityReview/Trash"
            });
        restore.EnsureSuccessStatusCode();

        var restored = await Factory.WithDbAsync(db => db.Applications
            .SingleAsync(a => a.ApplicationId == first.ApplicationId));
        Assert.Null(restored.DeletedAt);
    }

    [Fact]
    public async Task Bulk_delete_requires_a_reason()
    {
        var courseId = await Factory.FirstOpenCourseIdAsync();
        var app = await SubmitGuestAsync(courseId);
        var admin = await AdminAsync();

        var response = await admin.PostFormAsync(
            "/IdentityReview",
            "/IdentityReview/BulkDelete",
            new Dictionary<string, string>
            {
                ["ids"] = app.ApplicationId.ToString()
            });
        response.EnsureSuccessStatusCode();

        var stillVisible = await Factory.WithDbAsync(db => db.Applications
            .CountAsync(a => a.ApplicationId == app.ApplicationId));
        Assert.Equal(1, stillVisible);
    }

    [Fact]
    public async Task Bulk_create_students_requires_explicit_phone_confirmation()
    {
        var courseId = await Factory.FirstOpenCourseIdAsync();
        var app = await SubmitGuestAsync(courseId);
        var admin = await AdminAsync();

        var response = await admin.PostFormAsync(
            "/IdentityReview",
            "/IdentityReview/BulkCreateStudents",
            new Dictionary<string, string>
            {
                ["ids"] = app.ApplicationId.ToString()
            });
        response.EnsureSuccessStatusCode();

        var application = await Factory.WithDbAsync(db => db.Applications.AsNoTracking()
            .SingleAsync(a => a.ApplicationId == app.ApplicationId));
        Assert.Null(application.StudentId);
        Assert.Equal(ApplicationIdentityStatuses.Unresolved, application.IdentityStatus);
    }

    [Fact]
    public async Task Inactive_match_is_shown_but_cannot_be_linked()
    {
        var courseId = await Factory.FirstOpenCourseIdAsync();
        var app = await SubmitGuestAsync(courseId);
        var seed = await Factory.SeedPortalStudentAsync(app.Phone,
            email: $"inactive.{Guid.NewGuid():N}@example.com",
            fullName: "طالب غير معتمد");
        await Factory.WithDbAsync(async db =>
        {
            var student = await db.Students.SingleAsync(s => s.StudentId == seed.StudentId);
            student.Status = StudentStatuses.Inactive;
            await db.SaveChangesAsync();
            return true;
        });
        var admin = await AdminAsync();

        var html = System.Net.WebUtility.HtmlDecode(
            await admin.GetStringAsync($"/IdentityReview/Details/{app.ApplicationId}"));
        Assert.Contains("طالب غير معتمد", html);
        Assert.Contains("سجل الطالب غير معتمد", html);
        Assert.DoesNotContain(">ربط<", html);

        var response = await admin.PostFormAsync(
            $"/IdentityReview/Details/{app.ApplicationId}",
            "/IdentityReview/Link",
            new Dictionary<string, string>
            {
                ["id"] = app.ApplicationId.ToString(),
                ["studentId"] = seed.StudentId.ToString(),
                ["phoneVerified"] = "true"
            });
        response.EnsureSuccessStatusCode();

        var application = await Factory.WithDbAsync(db => db.Applications.AsNoTracking()
            .SingleAsync(a => a.ApplicationId == app.ApplicationId));
        Assert.Null(application.StudentId);
        Assert.Equal(ApplicationIdentityStatuses.Unresolved, application.IdentityStatus);
    }

    /// <summary>
    /// The submit receipt is a text message; no verification code may be sent until the guest asks
    /// for one (activation or manage).
    /// </summary>
    private void AssertNoOtpSent(string phone)
    {
        var last = Factory.Messages.LastCodeFor(phone);
        Assert.False(last is not null && Regex.IsMatch(last, "^[0-9]{6}$"),
            $"unexpected verification code sent to {phone}");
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
        AssertNoOtpSent(normalized);
        Assert.Contains("راجع طلبك", System.Net.WebUtility.HtmlDecode(review));

        var response = await GuestRegistrationFlow.SubmitAsync(client, courseId, draftToken);
        response.EnsureSuccessStatusCode();
        var html = System.Net.WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        Assert.Contains("تم استلام طلبك", html);
        Assert.Contains("تفعيل الحساب الآن", html);
        Assert.Contains("/portal/activate", html);
        var manageUrl = ExtractManageUrl(html);

        var application = await Factory.WithDbAsync(db => db.Applications.AsNoTracking()
            .Where(a => a.SubmittedPhone == normalized && a.CourseId == courseId)
            .OrderByDescending(a => a.ApplicationId)
            .FirstAsync());
        Assert.Null(application.StudentId);
        Assert.Equal(ApplicationIdentityStatuses.Unresolved, application.IdentityStatus);
        Assert.Equal(ApplicationStages.UnderReview, application.Stage);

        return new GuestApp(application.ApplicationId, application.ApplicationNumber, manageUrl,
            localPhone, fullName, client);
    }

    private async Task<(string Token, string OtpToken, string Html)> VerifyManageAsync(GuestApp app)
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
        Assert.Contains("تفاصيل الطلب", verifyHtml);

        return (token, otpToken, verifyHtml);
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
