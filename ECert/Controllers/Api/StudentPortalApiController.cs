using ECert.Filters;
using ECert.Models;
using ECert.Models.ApiModels;
using ECert.Models.ViewModels;
using ECert.Services;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ECert.Controllers.Api;

/// <summary>
/// JSON twin of the portal pages, intended for a future mobile client. Every response is scoped to
/// the signed-in student, and the same portal cookie (SameSite=Lax, HttpOnly) is the credential.
/// </summary>
[ApiController]
[Route("api/portal")]
[Authorize(AuthenticationSchemes = StudentAuth.ApiSchemes)]
public class StudentPortalApiController : ControllerBase
{
    private readonly StudentPortalService _portal;
    private readonly StudentLoginService _login;
    private readonly StudentOtpService _otp;
    private readonly AuditLogService _audit;
    private readonly StudentSecurityNotificationService _notifications;
    private readonly IAntiforgery _antiforgery;

    public StudentPortalApiController(
        StudentPortalService portal,
        StudentLoginService login,
        StudentOtpService otp,
        AuditLogService audit,
        StudentSecurityNotificationService notifications,
        IAntiforgery antiforgery)
    {
        _portal = portal;
        _login = login;
        _otp = otp;
        _audit = audit;
        _notifications = notifications;
        _antiforgery = antiforgery;
    }

    [HttpGet("antiforgery")]
    public IActionResult Antiforgery()
    {
        var token = _antiforgery.GetAndStoreTokens(HttpContext).RequestToken ?? string.Empty;
        return Ok(ApiResponse<PortalAntiforgeryToken>.Ok(new PortalAntiforgeryToken(token)));
    }

    [HttpGet("me")]
    public async Task<IActionResult> Me(CancellationToken ct)
    {
        var id = User.StudentId();
        if (id is null) return Unauthorized(ApiResponse.Fail("يجب تسجيل الدخول أولاً"));

        var profile = await _portal.GetProfileAsync(id.Value, ct);
        return profile is null
            ? NotFound(ApiResponse.Fail("تعذر العثور على الحساب"))
            : Ok(ApiResponse<PortalProfile>.Ok(profile));
    }

    [HttpGet("dashboard")]
    public async Task<IActionResult> Dashboard(CancellationToken ct)
    {
        var id = User.StudentId();
        if (id is null) return Unauthorized(ApiResponse.Fail("يجب تسجيل الدخول أولاً"));

        var dashboard = await _portal.GetDashboardAsync(id.Value, ct);
        return dashboard is null
            ? NotFound(ApiResponse.Fail("تعذر العثور على الحساب"))
            : Ok(ApiResponse<PortalDashboard>.Ok(dashboard));
    }

    [HttpGet("courses")]
    public async Task<IActionResult> Courses(CancellationToken ct)
    {
        var id = User.StudentId();
        if (id is null) return Unauthorized(ApiResponse.Fail("يجب تسجيل الدخول أولاً"));

        return Ok(ApiResponse<IReadOnlyList<PortalCourseCard>>.Ok(await _portal.GetCoursesAsync(id.Value, ct)));
    }

    [HttpGet("courses/{id:int}")]
    public async Task<IActionResult> Course(int id, CancellationToken ct)
    {
        var studentId = User.StudentId();
        if (studentId is null) return Unauthorized(ApiResponse.Fail("يجب تسجيل الدخول أولاً"));

        var detail = await _portal.GetCourseAsync(studentId.Value, id, ct);
        return detail is null
            ? NotFound(ApiResponse.Fail("الدورة غير موجودة"))
            : Ok(ApiResponse<PortalEnrollmentDetail>.Ok(detail));
    }

    [HttpGet("certificates")]
    public async Task<IActionResult> Certificates(CancellationToken ct)
    {
        var id = User.StudentId();
        if (id is null) return Unauthorized(ApiResponse.Fail("يجب تسجيل الدخول أولاً"));

        return Ok(ApiResponse<IReadOnlyList<PortalCertificateRow>>.Ok(await _portal.GetCertificatesAsync(id.Value, ct)));
    }

    [HttpGet("payments")]
    public async Task<IActionResult> Payments(CancellationToken ct)
    {
        var id = User.StudentId();
        if (id is null) return Unauthorized(ApiResponse.Fail("يجب تسجيل الدخول أولاً"));

        return Ok(ApiResponse<IReadOnlyList<PortalPaymentRow>>.Ok(await _portal.GetPaymentsAsync(id.Value, ct)));
    }

    [HttpGet("invoices")]
    public async Task<IActionResult> Invoices(CancellationToken ct)
    {
        var id = User.StudentId();
        if (id is null) return Unauthorized(ApiResponse.Fail("يجب تسجيل الدخول أولاً"));

        return Ok(ApiResponse<IReadOnlyList<PortalInvoiceRow>>.Ok(await _portal.GetInvoicesAsync(id.Value, ct)));
    }

    [HttpGet("applications")]
    public async Task<IActionResult> Applications(CancellationToken ct)
    {
        var id = User.StudentId();
        if (id is null) return Unauthorized(ApiResponse.Fail("يجب تسجيل الدخول أولاً"));

        return Ok(ApiResponse<IReadOnlyList<PortalApplicationRow>>.Ok(await _portal.GetApplicationsAsync(id.Value, ct)));
    }

    [HttpGet("notifications")]
    public async Task<IActionResult> Notifications(CancellationToken ct)
    {
        var id = User.StudentId();
        if (id is null) return Unauthorized(ApiResponse.Fail("يجب تسجيل الدخول أولاً"));

        return Ok(ApiResponse<PortalNotificationsPage>.Ok(await _portal.GetNotificationsPageAsync(id.Value, ct)));
    }

    /// <summary>Published news and announcements; kept separate from personal notifications.</summary>
    [HttpGet("news")]
    public async Task<IActionResult> News(CancellationToken ct)
    {
        var id = User.StudentId();
        if (id is null) return Unauthorized(ApiResponse.Fail("يجب تسجيل الدخول أولاً"));

        return Ok(ApiResponse<IReadOnlyList<PortalNotice>>.Ok(await _portal.GetNewsAsync(id.Value, ct)));
    }

    /// <summary>Backwards-compatible alias for clients that still call the old notices endpoint.</summary>
    [HttpGet("notices")]
    public Task<IActionResult> Notices(CancellationToken ct) => News(ct);

    [HttpGet("events")]
    public async Task<IActionResult> Events(CancellationToken ct)
    {
        var id = User.StudentId();
        if (id is null) return Unauthorized(ApiResponse.Fail("يجب تسجيل الدخول أولاً"));

        return Ok(ApiResponse<PortalEventsPage>.Ok(await _portal.GetEventsAsync(id.Value, ct)));
    }

    [HttpGet("recommendations")]
    public async Task<IActionResult> Recommendations(CancellationToken ct, [FromQuery] int take = 6)
    {
        var id = User.StudentId();
        if (id is null) return Unauthorized(ApiResponse.Fail("يجب تسجيل الدخول أولاً"));

        return Ok(ApiResponse<IReadOnlyList<PortalRecommendedCourse>>.Ok(
            await _portal.GetRecommendedCoursesAsync(id.Value, ct, take)));
    }

    [HttpGet("offline-snapshot")]
    public async Task<IActionResult> OfflineSnapshot(CancellationToken ct)
    {
        var id = User.StudentId();
        if (id is null) return Unauthorized(ApiResponse.Fail("يجب تسجيل الدخول أولاً"));

        var snapshot = await _portal.GetOfflineSnapshotAsync(id.Value, ct);
        return snapshot is null
            ? NotFound(ApiResponse.Fail("تعذر العثور على الحساب"))
            : Ok(ApiResponse<PortalOfflineSnapshot>.Ok(snapshot));
    }

    [HttpPost("profile/email/request-otp")]
    [ValidateAntiforgeryHeader]
    [EnableRateLimiting("student-email-change")]
    public async Task<IActionResult> RequestEmailChange([FromBody] PortalEmailViewModel model, CancellationToken ct)
    {
        var id = User.StudentId();
        if (id is null) return Unauthorized(ApiResponse.Fail("يجب تسجيل الدخول أولاً"));
        if (!ModelState.IsValid) return BadRequest(ApiResponse.Fail("صيغة البريد الإلكتروني غير صحيحة"));

        var normalized = StudentDirectoryService.NormalizeEmail(model.Email);
        if (string.IsNullOrWhiteSpace(normalized))
            return BadRequest(ApiResponse.Fail("صيغة البريد الإلكتروني غير صحيحة"));

        if (!await _portal.IsEmailAvailableAsync(id.Value, normalized, ct))
            return Ok(ApiResponse.Fail("هذا البريد مستخدم لحساب طالب آخر."));

        var student = await _portal.FindStudentAsync(id.Value, ct);
        if (student is null) return NotFound(ApiResponse.Fail("تعذر العثور على الحساب"));

        var request = await _login.RequestForStudentAsync(
            student,
            StudentOtpChallenge.EmailChannel,
            normalized,
            StudentOtpChallenge.PurposeEmailVerify,
            ClientAddressResolver.Resolve(HttpContext),
            ct);

        if (!request.Ok || request.Token is null)
            return Ok(ApiResponse.Fail(request.Error ?? "تعذر إرسال رمز التحقق الآن."));

        await _audit.LogAsync(User.DisplayName(), "RequestEmailChange", "Student", id.Value,
            newValues: normalized, ip: ClientAddressResolver.Resolve(HttpContext));

        return Ok(ApiResponse<PortalEmailOtpTicket>.Ok(new PortalEmailOtpTicket(
            request.Token,
            request.MaskedDestination ?? string.Empty,
            normalized,
            request.Channel)));
    }

    [HttpPost("profile/email/verify")]
    [ValidateAntiforgeryHeader]
    [EnableRateLimiting("student-email-change")]
    public async Task<IActionResult> VerifyEmailChange([FromBody] PortalEmailVerifyApiRequest model, CancellationToken ct)
    {
        var id = User.StudentId();
        if (id is null) return Unauthorized(ApiResponse.Fail("يجب تسجيل الدخول أولاً"));
        if (!ModelState.IsValid) return BadRequest(ApiResponse.Fail("البيانات غير صحيحة"));

        var normalized = StudentDirectoryService.NormalizeEmail(model.Email);
        if (string.IsNullOrWhiteSpace(normalized))
            return BadRequest(ApiResponse.Fail("صيغة البريد الإلكتروني غير صحيحة"));

        // Read the ticket before VerifyAsync consumes it: the code must belong to this student's
        // email-change challenge for exactly the address being confirmed. VerifyAsync alone would
        // accept a code issued for a different channel or destination.
        var described = await _otp.DescribeAsync(model.Token, ct);
        if (described is null ||
            described.Value.Student.StudentId != id.Value ||
            described.Value.Channel != StudentOtpChallenge.EmailChannel ||
            described.Value.Purpose != StudentOtpChallenge.PurposeEmailVerify ||
            !string.Equals(described.Value.Destination, normalized, StringComparison.Ordinal))
            return Ok(ApiResponse.Fail("رمز التحقق غير صالح أو لا يخص هذا البريد."));

        var verification = await _login.VerifyAsync(model.Token, model.Code, ct);
        if (!verification.Ok || verification.Student is null ||
            !string.Equals(verification.Purpose, StudentOtpChallenge.PurposeEmailVerify, StringComparison.Ordinal) ||
            verification.Student.StudentId != id.Value)
            return Ok(ApiResponse.Fail(verification.Error ?? "رمز التحقق غير صحيح أو منتهي."));

        var error = await _portal.ConfirmEmailAsync(id.Value, normalized, ct);
        if (error is not null) return Ok(ApiResponse.Fail(error));

        var student = verification.Student;
        await _audit.LogAsync(User.DisplayName(), "ConfirmEmailChange", "Student", id.Value,
            newValues: normalized, ip: ClientAddressResolver.Resolve(HttpContext));

        await _notifications.NotifyAsync(student, "EmailChanged",
            "تم تأكيد وتحديث بريدك الإلكتروني في بوابة الطالب.", ct);

        return Ok(ApiResponse.Ok("تم تأكيد البريد الإلكتروني"));
    }
}
