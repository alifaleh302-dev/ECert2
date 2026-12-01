using ECert.Models.ApiModels;
using ECert.Models.ViewModels;
using ECert.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ECert.Controllers.Api;

/// <summary>
/// JSON twin of the portal pages, intended for a future mobile client. Every response is scoped to
/// the signed-in student, and the same portal cookie (SameSite=Lax, HttpOnly) is the credential.
/// </summary>
[ApiController]
[Route("api/portal")]
[Authorize(AuthenticationSchemes = StudentAuth.Scheme)]
public class StudentPortalApiController : ControllerBase
{
    private readonly StudentPortalService _portal;

    public StudentPortalApiController(StudentPortalService portal) => _portal = portal;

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

    [HttpPost("profile/email")]
    [IgnoreAntiforgeryToken]
    public async Task<IActionResult> UpdateEmail([FromBody] PortalEmailViewModel model, CancellationToken ct)
    {
        var id = User.StudentId();
        if (id is null) return Unauthorized(ApiResponse.Fail("يجب تسجيل الدخول أولاً"));
        if (!ModelState.IsValid) return Ok(ApiResponse.Fail("صيغة البريد الإلكتروني غير صحيحة"));

        var error = await _portal.UpdateEmailAsync(id.Value, model.Email, ct);
        return error is null
            ? Ok(ApiResponse.Ok("تم تحديث البريد الإلكتروني"))
            : Ok(ApiResponse.Fail(error));
    }
}
