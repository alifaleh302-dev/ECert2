using ECert.Models;
using ECert.Models.ViewModels;
using ECert.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ECert.Controllers;

/// <summary>
/// The student's own space. Every action resolves the student from the portal cookie and passes that
/// id to the service, so a URL can never select a different student's records.
/// </summary>
[Route("portal")]
[Authorize(AuthenticationSchemes = StudentAuth.Scheme)]
public class StudentPortalController : Controller
{
    private const string PasswordOtpTokenKey = "portal_profile_otp";
    private const string PasswordOtpMaskKey = "portal_profile_otp_mask";
    private const string PasswordOtpChannelKey = "portal_profile_otp_channel";

    private readonly StudentPortalService _portal;
    private readonly StudentAuthService _auth;
    private readonly StudentLoginService _login;
    private readonly AuditLogService _audit;

    public StudentPortalController(
        StudentPortalService portal, StudentAuthService auth, StudentLoginService login, AuditLogService audit)
    {
        _portal = portal;
        _auth = auth;
        _login = login;
        _audit = audit;
    }

    [HttpGet("")]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var studentId = User.StudentId();
        if (studentId is null) return await SignOutAndRedirectAsync();

        var dashboard = await _portal.GetDashboardAsync(studentId.Value, ct);
        if (dashboard is null) return await SignOutAndRedirectAsync();

        return View(dashboard);
    }

    [HttpGet("courses")]
    public async Task<IActionResult> Courses(CancellationToken ct)
    {
        var studentId = User.StudentId();
        if (studentId is null) return await SignOutAndRedirectAsync();

        var courses = await _portal.GetCoursesAsync(studentId.Value, ct);
        return View(courses);
    }

    [HttpGet("courses/{id:int}")]
    public async Task<IActionResult> Course(int id, CancellationToken ct)
    {
        var studentId = User.StudentId();
        if (studentId is null) return await SignOutAndRedirectAsync();

        var detail = await _portal.GetCourseAsync(studentId.Value, id, ct);
        if (detail is null) return NotFound();
        return View(detail);
    }

    [HttpGet("certificates")]
    public async Task<IActionResult> Certificates(CancellationToken ct)
    {
        var studentId = User.StudentId();
        if (studentId is null) return await SignOutAndRedirectAsync();

        var certificates = await _portal.GetCertificatesAsync(studentId.Value, ct);
        return View(certificates);
    }

    [HttpGet("payments")]
    public async Task<IActionResult> Payments(CancellationToken ct)
    {
        var studentId = User.StudentId();
        if (studentId is null) return await SignOutAndRedirectAsync();

        ViewData["Invoices"] = await _portal.GetInvoicesAsync(studentId.Value, ct);
        return View(await _portal.GetPaymentsAsync(studentId.Value, ct));
    }

    [HttpGet("profile")]
    public async Task<IActionResult> Profile(CancellationToken ct)
    {
        var studentId = User.StudentId();
        if (studentId is null) return await SignOutAndRedirectAsync();

        var profile = await _portal.GetProfileAsync(studentId.Value, ct);
        if (profile is null) return await SignOutAndRedirectAsync();

        ViewData["EmailModel"] = new PortalEmailViewModel { Email = profile.Email ?? string.Empty };
        ViewData["PasswordOtp"] = new PortalPasswordOtpViewModel
        {
            Token = TempData[PasswordOtpTokenKey] as string,
            MaskedDestination = TempData[PasswordOtpMaskKey] as string,
            ChannelLabel = TempData[PasswordOtpChannelKey] as string
        };
        ViewData["PasswordModel"] = new PortalPasswordChangeViewModel();
        return View(profile);
    }

    [HttpPost("profile/password/request-otp")]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("student-otp")]
    public async Task<IActionResult> RequestPasswordOtp(CancellationToken ct)
    {
        var studentId = User.StudentId();
        if (studentId is null) return await SignOutAndRedirectAsync();

        var student = await _auth.FindByIdAsync(studentId.Value, ct);
        if (student is null) return await SignOutAndRedirectAsync();

        var channel = string.IsNullOrWhiteSpace(student.Email)
            ? StudentOtpChallenge.WhatsAppChannel
            : StudentOtpChallenge.EmailChannel;
        var destination = channel == StudentOtpChallenge.EmailChannel
            ? student.Email!.Trim().ToLowerInvariant()
            : student.Phone;

        var request = await _login.RequestForStudentAsync(
            student, channel, destination, StudentOtpChallenge.PurposeChange,
            ClientAddressResolver.Resolve(HttpContext), ct);

        if (!request.Ok || request.Token is null)
        {
            TempData["portal_profile_error"] = request.Error ?? "تعذر إرسال الرمز الآن.";
            return RedirectToAction(nameof(Profile));
        }

        TempData[PasswordOtpTokenKey] = request.Token;
        TempData[PasswordOtpMaskKey] = request.MaskedDestination;
        TempData[PasswordOtpChannelKey] = channel == StudentOtpChallenge.EmailChannel
            ? "البريد الإلكتروني"
            : "واتساب";
        TempData["portal_profile_notice"] = "أرسلنا رمز تحقق لتغيير كلمة المرور.";
        return RedirectToAction(nameof(Profile));
    }

    [HttpPost("profile/password")]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("student-otp")]
    public async Task<IActionResult> ChangePassword(PortalPasswordChangeViewModel model, CancellationToken ct)
    {
        var studentId = User.StudentId();
        if (studentId is null) return await SignOutAndRedirectAsync();

        var student = await _auth.FindByIdAsync(studentId.Value, ct);
        var profile = await _portal.GetProfileAsync(studentId.Value, ct);
        if (student is null || profile is null) return await SignOutAndRedirectAsync();

        if (string.IsNullOrWhiteSpace(model.Token))
            ModelState.AddModelError(string.Empty, "اطلب رمز التحقق أولًا قبل تغيير كلمة المرور.");

        if (ModelState.IsValid)
        {
            var verification = await _login.VerifyAsync(model.Token, model.Code, ct);
            if (!verification.Ok ||
                verification.Student is null ||
                verification.Student.StudentId != studentId.Value ||
                verification.Purpose != StudentOtpChallenge.PurposeChange)
            {
                ModelState.AddModelError(string.Empty,
                    verification.Error ?? "رمز التحقق غير صالح لتغيير كلمة المرور.");
            }
            else if (!StudentAuthService.VerifyPassword(student, model.CurrentPassword))
            {
                ModelState.AddModelError(nameof(model.CurrentPassword), "كلمة المرور الحالية غير صحيحة.");
            }
        }

        if (!ModelState.IsValid)
        {
            BuildProfileViewData(profile, model);
            return View(nameof(Profile), profile);
        }

        await _auth.SetPasswordAsync(student, model.NewPassword, ct);
        await _audit.LogAsync($"student:{studentId.Value}", "ChangePassword", "Student", studentId.Value);

        // Reissue the current device's cookie with the new password stamp; other devices are
        // rejected by OnValidatePrincipal and can sign in with the new password.
        await HttpContext.SignInAsync(
            StudentAuth.Scheme,
            StudentAuth.BuildPrincipal(student),
            new AuthenticationProperties
            {
                IsPersistent = true,
                AllowRefresh = true,
                ExpiresUtc = DateTimeOffset.UtcNow.AddDays(30)
            });

        TempData.Remove(PasswordOtpTokenKey);
        TempData.Remove(PasswordOtpMaskKey);
        TempData.Remove(PasswordOtpChannelKey);
        TempData["portal_profile_notice"] = "تم تغيير كلمة المرور بنجاح.";
        return RedirectToAction(nameof(Profile));
    }

    [HttpPost("profile/email")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateEmail(PortalEmailViewModel model, CancellationToken ct)
    {
        var studentId = User.StudentId();
        if (studentId is null) return await SignOutAndRedirectAsync();

        var profile = await _portal.GetProfileAsync(studentId.Value, ct);
        if (profile is null) return await SignOutAndRedirectAsync();

        if (!ModelState.IsValid)
        {
            ViewData["EmailModel"] = model;
            return View(nameof(Profile), profile);
        }

        var error = await _portal.UpdateEmailAsync(studentId.Value, model.Email, ct);
        if (error is not null)
        {
            ModelState.AddModelError(nameof(model.Email), error);
            ViewData["EmailModel"] = model;
            return View(nameof(Profile), profile);
        }

        await _audit.LogAsync($"student:{studentId.Value}", "UpdateEmail", "Student", studentId.Value,
            profile.Email, model.Email.Trim().ToLowerInvariant());

        TempData["portal_profile_notice"] = "تم تحديث البريد الإلكتروني.";
        return RedirectToAction(nameof(Profile));
    }

    private object BuildProfileViewData(PortalProfile profile, PortalPasswordChangeViewModel model)
    {
        ViewData["EmailModel"] = new PortalEmailViewModel { Email = profile.Email ?? string.Empty };
        ViewData["PasswordModel"] = model;
        ViewData["PasswordOtp"] = new PortalPasswordOtpViewModel
        {
            Token = model.Token,
            MaskedDestination = TempData[PasswordOtpMaskKey] as string,
            ChannelLabel = TempData[PasswordOtpChannelKey] as string
        };
        return ViewData;
    }

    private async Task<IActionResult> SignOutAndRedirectAsync()
    {
        await HttpContext.SignOutAsync(StudentAuth.Scheme);
        return RedirectToAction("Login", "StudentAuth");
    }
}
