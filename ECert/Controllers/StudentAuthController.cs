using ECert.Models;
using ECert.Models.ViewModels;
using ECert.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ECert.Controllers;

/// <summary>
/// Student portal sign-in. The normal path is identifier + password; a one-time code remains the
/// first-time activation and reset path. A verified code that needs a password never opens the
/// portal: it only carries a short-lived setup token to the set-password page.
/// </summary>
[Route("portal")]
public class StudentAuthController : Controller
{
    private const string OtpTokenKey = "portal_otp_token";
    private const string OtpMaskKey = "portal_otp_mask";
    private const string OtpChannelKey = "portal_otp_channel";
    private const string PasswordTokenKey = "portal_password_token";
    private const string PasswordModeKey = "portal_password_mode";

    private readonly StudentLoginService _login;
    private readonly StudentAuthService _auth;

    public StudentAuthController(StudentLoginService login, StudentAuthService auth)
    {
        _login = login;
        _auth = auth;
    }

    [HttpGet("login")]
    public async Task<IActionResult> Login(string? returnUrl = null)
    {
        var student = await HttpContext.AuthenticateAsync(StudentAuth.Scheme);
        if (student.Succeeded && student.Principal?.StudentId() is not null)
            return RedirectToAction("Index", "StudentPortal");

        return View(new PortalLoginViewModel
        {
            ReturnUrl = returnUrl,
            Identifier = TempData["portal_otp_identifier"] as string ?? string.Empty
        });
    }

    [HttpPost("login")]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("student-otp")]
    public async Task<IActionResult> Login(PortalLoginViewModel model, CancellationToken ct)
    {
        if (!ModelState.IsValid) return View(model);

        // Older clients and the "sign in with a code" button post only an identifier.
        if (string.IsNullOrWhiteSpace(model.Password))
            return await StartOtpAsync(model.Identifier, model.ReturnUrl,
                StudentOtpChallenge.PurposeLogin, ct);

        var result = await _auth.AuthenticateAsync(model.Identifier, model.Password, ct);
        if (!result.Ok)
        {
            if (result.RequiresPasswordSetup)
            {
                TempData["portal_otp_identifier"] = model.Identifier;
                TempData["portal_login_notice"] = "هذا الحساب يحتاج تفعيلًا أوليًا برمز التحقق قبل استخدام كلمة المرور.";
                return RedirectToAction(nameof(Otp));
            }

            ModelState.AddModelError(string.Empty, result.Error ?? "بيانات الدخول غير صحيحة.");
            return View(model);
        }

        await SignInStudentAsync(result.Student!);
        return RedirectAfterLogin(model.ReturnUrl);
    }

    [HttpGet("otp")]
    public IActionResult Otp(string? returnUrl = null, string? identifier = null)
    {
        ViewData["Notice"] = TempData["portal_login_notice"] as string;
        return View(new PortalOtpRequestViewModel
        {
            Identifier = identifier ?? TempData["portal_otp_identifier"] as string ?? string.Empty,
            ReturnUrl = returnUrl
        });
    }

    [HttpPost("otp")]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("student-otp")]
    public async Task<IActionResult> Otp(PortalOtpRequestViewModel model, CancellationToken ct)
    {
        if (!ModelState.IsValid) return View(model);
        return await StartOtpAsync(model.Identifier, model.ReturnUrl,
            StudentOtpChallenge.PurposeLogin, ct);
    }

    [HttpGet("forgot-password")]
    public IActionResult ForgotPassword() => View(new PortalOtpRequestViewModel());

    [HttpPost("forgot-password")]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("student-otp")]
    public async Task<IActionResult> ForgotPassword(PortalOtpRequestViewModel model, CancellationToken ct)
    {
        if (!ModelState.IsValid) return View(model);
        return await StartOtpAsync(model.Identifier, null,
            StudentOtpChallenge.PurposeReset, ct, nameof(ForgotPassword));
    }

    [HttpGet("verify")]
    public IActionResult Verify()
    {
        var token = TempData[OtpTokenKey] as string;
        if (string.IsNullOrWhiteSpace(token))
            return RedirectToAction(nameof(Login));

        // Peek keeps the values available for the next request (the POST) as well.
        TempData.Keep(OtpTokenKey);
        TempData.Keep(OtpMaskKey);
        TempData.Keep(OtpChannelKey);
        TempData.Keep("portal_otp_return");

        return View(new PortalVerifyViewModel
        {
            Token = token,
            MaskedDestination = TempData[OtpMaskKey] as string ?? string.Empty,
            ChannelLabel = TempData[OtpChannelKey] as string ?? string.Empty,
            Error = TempData["portal_otp_error"] as string,
            Notice = TempData["portal_otp_notice"] as string
        });
    }

    [HttpPost("verify")]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("student-otp")]
    public async Task<IActionResult> Verify(PortalVerifyViewModel model, CancellationToken ct)
    {
        if (!ModelState.IsValid)
            return View(model);

        var verification = await _login.VerifyAsync(model.Token, model.Code, ct);
        if (!verification.Ok || verification.Student is null)
        {
            model.Error = verification.Error;
            TempData.Keep("portal_otp_return");
            TempData[OtpTokenKey] = model.Token;
            TempData[OtpMaskKey] = model.MaskedDestination;
            TempData[OtpChannelKey] = model.ChannelLabel;
            return View(model);
        }

        if (!StudentAuthService.IsEligible(verification.Student))
        {
            model.Error = "الحساب غير متاح حاليًا. راجع الإدارة.";
            return View(model);
        }

        if (verification.Purpose is StudentOtpChallenge.PurposeSetup or StudentOtpChallenge.PurposeReset ||
            string.IsNullOrWhiteSpace(verification.Student.PasswordHash))
        {
            var mode = verification.Purpose == StudentOtpChallenge.PurposeReset
                ? StudentOtpChallenge.PurposeReset
                : StudentOtpChallenge.PurposeSetup;
            TempData[PasswordTokenKey] = _auth.CreatePasswordSetupToken(verification.Student, mode);
            TempData[PasswordModeKey] = mode;
            ClearOtpTempData();
            return Redirect(mode == StudentOtpChallenge.PurposeReset
                ? "/portal/reset-password"
                : "/portal/set-password");
        }

        if (verification.Purpose == StudentOtpChallenge.PurposeChange)
        {
            model.Error = "هذا الرمز مخصص لتغيير كلمة المرور من صفحة الملف الشخصي.";
            return View(model);
        }

        await SignInStudentAsync(verification.Student);
        var returnUrl = TempData["portal_otp_return"] as string;
        ClearOtpTempData();
        return RedirectAfterLogin(returnUrl);
    }

    [HttpGet("set-password")]
    public IActionResult SetPassword() => SetPasswordView();

    [HttpGet("reset-password")]
    public IActionResult ResetPassword() => SetPasswordView();

    [HttpPost("set-password")]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("student-otp")]
    public Task<IActionResult> SetPassword(PortalSetPasswordViewModel model, CancellationToken ct) =>
        SetPasswordCoreAsync(model, ct);

    [HttpPost("reset-password")]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("student-otp")]
    public Task<IActionResult> ResetPassword(PortalSetPasswordViewModel model, CancellationToken ct) =>
        SetPasswordCoreAsync(model, ct);

    private IActionResult SetPasswordView()
    {
        var token = TempData[PasswordTokenKey] as string;
        var info = _auth.ReadPasswordSetupToken(token);
        if (info is null)
            return RedirectToAction(nameof(Login));

        TempData.Keep(PasswordTokenKey);
        TempData.Keep(PasswordModeKey);
        ViewData["PasswordMode"] = info.Purpose;
        return View(nameof(SetPassword), new PortalSetPasswordViewModel { Token = token! });
    }

    private async Task<IActionResult> SetPasswordCoreAsync(PortalSetPasswordViewModel model, CancellationToken ct)
    {
        ViewData["PasswordMode"] = _auth.ReadPasswordSetupToken(model.Token)?.Purpose
            ?? StudentOtpChallenge.PurposeSetup;

        if (!ModelState.IsValid) return View(nameof(SetPassword), model);

        var student = await _auth.CompletePasswordSetupAsync(model.Token, model.NewPassword, ct);
        if (student is null)
        {
            ModelState.AddModelError(string.Empty,
                "انتهت صلاحية جلسة تعيين كلمة المرور. ابدأ من جديد برمز تحقق.");
            return View(nameof(SetPassword), model);
        }

        await SignInStudentAsync(student);
        TempData.Remove(PasswordTokenKey);
        TempData.Remove(PasswordModeKey);
        TempData["portal_profile_notice"] = "تم ضبط كلمة المرور. يمكنك الآن الدخول بها.";
        return RedirectToAction("Index", "StudentPortal");
    }

    [HttpPost("resend")]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("student-otp")]
    public async Task<IActionResult> Resend(string token, string? mask, string? channel, CancellationToken ct)
    {
        var request = await _login.ResendAsync(token, ClientAddressResolver.Resolve(HttpContext), ct);
        if (!request.Ok || request.Token is null)
        {
            TempData[OtpTokenKey] = token;
            TempData[OtpMaskKey] = mask;
            TempData[OtpChannelKey] = channel;
            TempData["portal_otp_error"] = request.Error;
            return RedirectToAction(nameof(Verify));
        }

        TempData[OtpTokenKey] = request.Token;
        TempData[OtpMaskKey] = request.MaskedDestination;
        TempData[OtpChannelKey] = ChannelLabel(request.Channel);
        TempData["portal_otp_notice"] = "أرسلنا رمزًا جديدًا.";
        return RedirectToAction(nameof(Verify));
    }

    [HttpPost("logout")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Logout(CancellationToken ct)
    {
        var id = User.StudentId();
        if (id is not null)
            await _auth.RevokeAllRefreshTokensAsync(id.Value, ct);

        await HttpContext.SignOutAsync(StudentAuth.Scheme);

        // Drop the service-worker caches and the IndexedDB snapshot as soon as the browser sees the
        // logout response, even if the page unloads before the client-side cleanup finishes.
        Response.Headers["Clear-Site-Data"] = "\"cache\", \"storage\"";

        return RedirectToAction(nameof(Login));
    }

    [HttpGet("logout")]
    [AllowAnonymous]
    public IActionResult LogoutGet() => RedirectToAction(nameof(Login));

    private async Task<IActionResult> StartOtpAsync(
        string? identifier, string? returnUrl, string purpose, CancellationToken ct,
        string errorView = nameof(Login))
    {
        var request = await _login.RequestAsync(identifier,
            ClientAddressResolver.Resolve(HttpContext), purpose, ct);

        if (!request.Ok || request.Token is null)
        {
            ModelState.AddModelError("Identifier", request.Error ?? "تعذر إرسال الرمز الآن.");
            return errorView == nameof(ForgotPassword)
                ? View(nameof(ForgotPassword), new PortalOtpRequestViewModel { Identifier = identifier ?? string.Empty })
                : View(nameof(Login), new PortalLoginViewModel { Identifier = identifier ?? string.Empty, ReturnUrl = returnUrl });
        }

        TempData[OtpTokenKey] = request.Token;
        TempData[OtpMaskKey] = request.MaskedDestination;
        TempData[OtpChannelKey] = ChannelLabel(request.Channel);
        TempData["portal_otp_return"] = returnUrl;
        TempData["portal_otp_purpose"] = request.Purpose;
        return RedirectToAction(nameof(Verify));
    }

    private async Task SignInStudentAsync(Student student)
    {
        await HttpContext.SignInAsync(
            StudentAuth.Scheme,
            StudentAuth.BuildPrincipal(student),
            new AuthenticationProperties
            {
                IsPersistent = true,
                AllowRefresh = true,
                ExpiresUtc = DateTimeOffset.UtcNow.AddDays(30)
            });
    }

    private IActionResult RedirectAfterLogin(string? returnUrl)
    {
        if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
            return Redirect(returnUrl);

        return RedirectToAction("Index", "StudentPortal");
    }

    private void ClearOtpTempData()
    {
        TempData.Remove(OtpTokenKey);
        TempData.Remove(OtpMaskKey);
        TempData.Remove(OtpChannelKey);
        TempData.Remove("portal_otp_return");
        TempData.Remove("portal_otp_purpose");
    }

    private static string ChannelLabel(string channel) =>
        channel == StudentOtpChallenge.EmailChannel ? "البريد الإلكتروني" : "واتساب";
}
