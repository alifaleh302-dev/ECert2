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
    private readonly StudentPortalRegistrationService _registration;
    private readonly StudentLoginService _login;
    private readonly StudentOtpService _otp;
    private readonly AuditLogService _audit;
    private readonly StudentSecurityNotificationService _notifications;
    private readonly IAntiforgery _antiforgery;

    public StudentPortalApiController(
        StudentPortalService portal,
        StudentPortalRegistrationService registration,
        StudentLoginService login,
        StudentOtpService otp,
        AuditLogService audit,
        StudentSecurityNotificationService notifications,
        IAntiforgery antiforgery)
    {
        _portal = portal;
        _registration = registration;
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

    [HttpGet("registration/{courseId:int}")]
    public async Task<IActionResult> RegistrationForm(int courseId, CancellationToken ct)
    {
        var id = User.StudentId();
        if (id is null) return Unauthorized(ApiResponse.Fail("يجب تسجيل الدخول أولاً"));

        var model = await _registration.BuildFormAsync(id.Value, courseId, ct: ct);
        if (model is null) return NotFound(ApiResponse.Fail("الدورة غير موجودة أو غير متاحة للتسجيل."));

        Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
        return Ok(ApiResponse<PortalRegistrationFormDto>.Ok(MapRegistrationForm(model)));
    }

    [HttpPost("applications")]
    [ValidateAntiforgeryHeader]
    [EnableRateLimiting("portal-registration")]
    public async Task<IActionResult> Apply(
        [FromBody] PortalRegistrationApiRequest request, CancellationToken ct)
    {
        var id = User.StudentId();
        if (id is null) return Unauthorized(ApiResponse.Fail("يجب تسجيل الدخول أولاً"));
        if (request.CourseId <= 0)
            return BadRequest(ApiResponse.Fail("الدورة غير صحيحة."));

        var input = new PortalRegistrationSubmitModel
        {
            CourseId = request.CourseId,
            BatchId = request.BatchId,
            WantsCertificate = request.WantsCertificate,
            HeardFrom = request.HeardFrom,
            AcceptTerms = request.AcceptTerms,
            FullNameArabic = request.FullNameArabic,
            FullNameEnglish = request.FullNameEnglish,
            Gender = request.Gender,
            UniversityId = request.UniversityId,
            CollegeId = request.CollegeId,
            AcademicSpecializationId = request.AcademicSpecializationId,
            AcademicLevel = request.AcademicLevel
        };

        var preparation = await _registration.PrepareAsync(id.Value, request.CourseId, input, ct);
        if (preparation.NotFound)
            return NotFound(ApiResponse.Fail("الدورة غير موجودة أو غير متاحة للتسجيل."));

        if (preparation.Errors.Count > 0)
        {
            var message = string.Join("\n", preparation.Errors
                .Select(error => error.Message)
                .Distinct(StringComparer.Ordinal));
            return BadRequest(ApiResponse.Fail(message));
        }

        try
        {
            var application = await _registration.CommitAsync(preparation, id.Value, ct);
            var receipt = await _registration.GetSuccessAsync(id.Value, application.ApplicationId, ct);
            if (receipt is null)
                return StatusCode(StatusCodes.Status500InternalServerError,
                    ApiResponse.Fail("تم حفظ الطلب لكن تعذر تحميل إيصاله."));

            Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
            return Ok(ApiResponse<PortalApplicationReceiptDto>.Ok(
                new PortalApplicationReceiptDto(
                    receipt.ApplicationId,
                    receipt.ApplicationNumber,
                    receipt.CourseName,
                    receipt.BatchCode,
                    receipt.Stage,
                    receipt.StageLabel,
                    receipt.Waitlisted),
                "تم إرسال طلب التسجيل."));
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(ApiResponse.Fail(ex.Message));
        }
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

    private static PortalRegistrationFormDto MapRegistrationForm(PortalRegistrationViewModel model) =>
        new()
        {
            CourseId = model.CourseId,
            CourseName = model.CourseName,
            CourseNameEnglish = model.CourseNameEnglish,
            RequiresAcademicDetails = model.RequiresAcademicDetails,
            BasePrice = model.BasePrice,
            CertificateFee = model.CertificateFee is null
                ? null
                : new PortalRegistrationFeeDto(
                    model.CertificateFee.Name,
                    model.CertificateFee.Amount,
                    model.CertificateFee.Description),
            Batches = model.Batches.Select(batch => new PortalRegistrationBatchDto(
                batch.BatchId,
                batch.BatchCode,
                batch.Name,
                batch.StartDate,
                batch.EndDate,
                batch.SeatsRemaining,
                batch.WaitlistOnly,
                batch.Price)).ToList(),
            SelectedBatchId = model.SelectedBatchId,
            WaitlistOnly = model.WaitlistOnly,
            WantsCertificate = model.WantsCertificate,
            HeardFrom = model.HeardFrom,
            AcceptTerms = model.AcceptTerms,
            StudentNumber = model.StudentNumber,
            FullNameArabic = model.FullNameArabic,
            FullNameEnglish = model.FullNameEnglish,
            Gender = model.Gender,
            Phone = model.Phone,
            Email = model.Email,
            EmailVerified = model.EmailVerified,
            UniversityName = model.UniversityName,
            CollegeName = model.CollegeName,
            SpecializationName = model.SpecializationName,
            AcademicLevel = model.AcademicLevel,
            NeedsArabicName = model.NeedsArabicName,
            NeedsEnglishName = model.NeedsEnglishName,
            NeedsGender = model.NeedsGender,
            NeedsAcademicCompletion = model.NeedsAcademicCompletion,
            NeedsUniversitySelection = model.NeedsUniversitySelection,
            NeedsCollegeSelection = model.NeedsCollegeSelection,
            NeedsSpecializationSelection = model.NeedsSpecializationSelection,
            NeedsLevelSelection = model.NeedsLevelSelection,
            UniversityId = model.UniversityId,
            CollegeId = model.CollegeId,
            AcademicSpecializationId = model.AcademicSpecializationId,
            Universities = model.Universities.Select(MapAcademicOption).ToList(),
            Colleges = model.Colleges.Select(MapAcademicOption).ToList(),
            Specializations = model.Specializations.Select(MapAcademicOption).ToList(),
            Levels = model.Levels.Select(MapAcademicOption).ToList(),
            GenderLabel = model.GenderLabel,
            EmailStateLabel = model.EmailStateLabel,
            CertificateAmount = model.CertificateAmount,
            TotalWithCertificate = model.TotalWithCertificate
        };

    private static PortalAcademicOptionDto MapAcademicOption(AcademicOption option) =>
        new(option.Id, option.Name, option.ParentId);
}
