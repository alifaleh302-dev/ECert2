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
    private readonly OtpPolicyService _policy;
    private readonly StudentAccountInvitationService _invites;
    private readonly GuestApplicationService _guestApplications;
    private readonly GuestApplicationOtpService _guestOtp;
    private readonly ApplicationIdentityService _identities;
    private readonly StudentPortalService _students;

    public StudentAuthController(StudentLoginService login, StudentAuthService auth, OtpPolicyService policy,
        StudentAccountInvitationService invites, GuestApplicationService guestApplications,
        GuestApplicationOtpService guestOtp, ApplicationIdentityService identities, StudentPortalService students)
    {
        _login = login;
        _auth = auth;
        _policy = policy;
        _invites = invites;
        _guestApplications = guestApplications;
        _guestOtp = guestOtp;
        _identities = identities;
        _students = students;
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
            Identifier = TempData["portal_login_identifier"] as string ?? string.Empty
        });
    }

    [HttpPost("login")]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("student-otp")]
    public async Task<IActionResult> Login(PortalLoginViewModel model, CancellationToken ct)
    {
        if (!ModelState.IsValid) return View(model);

        var result = await _auth.AuthenticateAsync(model.Identifier, model.Password, ct);
        if (!result.Ok)
        {
            if (result.RequiresPasswordSetup)
            {
                // The account exists but never got a password. Signup completes it in place, so the
                // student keeps his enrollments, certificates and payments.
                TempData["portal_login_notice"] =
                    "حسابك موجود لكن لم تُعيّن كلمة مرور بعد. أكمل التسجيل بالرقم نفسه لتعيين كلمة المرور والدخول.";
                TempData["portal_login_identifier"] = model.Identifier;
                return Redirect($"/portal/signup?phone={Uri.EscapeDataString(model.Identifier.Trim())}");
            }

            ModelState.AddModelError(string.Empty, result.Error ?? "بيانات الدخول غير صحيحة.");
            return View(model);
        }

        await SignInStudentAsync(result.Student!);
        await _auth.RecordInteractiveLoginAsync(result.Student!.StudentId, isApp: false, ct);
        return RedirectAfterLogin(model.ReturnUrl);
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

    /// <summary>
    /// Guest account activation. The applicant opens this from his application page, proves the
    /// phone with a WhatsApp code, and the student row is created on success — no staff step.
    /// </summary>
    [HttpGet("activate")]
    public async Task<IActionResult> Activate(string? token, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        var model = new PortalActivationViewModel { Token = token ?? string.Empty };
        var access = await _guestApplications.CheckAccessAsync(token, ct);
        if (access.Status != GuestAccessStatus.Ok || access.Application is null)
        {
            model.Error = access.Status == GuestAccessStatus.ReviewStarted
                ? "بدأ فريق المركز مراجعة هذا الطلب، ولم يعد رابط التفعيل صالحًا. تواصل مع المركز."
                : "رابط التفعيل غير صالح أو انتهت صلاحيته.";
            return View(model);
        }

        var application = access.Application;
        if (application.StudentId is not null)
        {
            model.AccountExists = true;
            model.Error = "تم تفعيل حساب هذا الطلب بالفعل. سجّل الدخول من بوابة الطالب.";
            return View(model);
        }

        return View(FillActivation(model, application));
    }

    [HttpPost("activate/send")]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("guest-application-otp")]
    public async Task<IActionResult> SendActivationCode(string? token, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        var model = new PortalActivationViewModel { Token = token ?? string.Empty };
        var access = await _guestApplications.CheckAccessAsync(token, ct);
        if (access.Status != GuestAccessStatus.Ok || access.Application is null)
        {
            model.Error = "انتهت صلاحية رابط التفعيل. أعد فتح صفحة الطلب.";
            return View(nameof(Activate), model);
        }

        var application = access.Application;
        if (application.StudentId is not null)
        {
            model.AccountExists = true;
            model.Error = "تم تفعيل حساب هذا الطلب بالفعل. سجّل الدخول من بوابة الطالب.";
            return View(nameof(Activate), model);
        }

        var phone = PhoneNumbers.Normalize(application.SubmittedPhone);
        if (phone is null)
        {
            model.Error = "لا يوجد رقم واتساب صالح في الطلب. تواصل مع المركز.";
            return View(nameof(Activate), model);
        }

        var ticket = await _guestOtp.IssueAsync(phone, ApplicationPhoneVerification.PurposeActivate,
            application.ApplicationId, ClientAddressResolver.Resolve(HttpContext), ct);

        FillActivation(model, application);
        if (!ticket.Sent)
        {
            model.Error = ticket.Error ?? "تعذر إرسال الرمز الآن.";
            return View(nameof(Activate), model);
        }

        model.OtpToken = ticket.Token;
        model.Notice = "أرسلنا الرمز إلى رقم الواتساب في الطلب. صلاحية الرمز خمس دقائق.";
        return View(nameof(Activate), model);
    }

    [HttpPost("activate/verify")]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("guest-application-otp")]
    public async Task<IActionResult> VerifyActivationCode(string? token, string? otpToken, string? code,
        CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        var model = new PortalActivationViewModel { Token = token ?? string.Empty };
        var access = await _guestApplications.CheckAccessAsync(token, ct);
        if (access.Status != GuestAccessStatus.Ok || access.Application is null)
        {
            model.Error = "انتهت صلاحية رابط التفعيل. أعد فتح صفحة الطلب.";
            return View(nameof(Activate), model);
        }

        var application = access.Application;
        var phone = PhoneNumbers.Normalize(application.SubmittedPhone);
        if (phone is null)
        {
            model.Error = "لا يوجد رقم واتساب صالح في الطلب. تواصل مع المركز.";
            return View(nameof(Activate), model);
        }

        FillActivation(model, application);
        model.OtpToken = otpToken;

        var verification = await _guestOtp.VerifyAsync(otpToken, code, ct);
        if (!verification.Ok || verification.VerificationId is null ||
            verification.Purpose != ApplicationPhoneVerification.PurposeActivate ||
            !string.Equals(verification.Destination, phone, StringComparison.Ordinal))
        {
            model.Error = verification.Error ?? "الرمز غير صحيح أو انتهت صلاحيته.";
            return View(nameof(Activate), model);
        }

        if (await _students.FindByPhoneAsync(phone, ct) is not null)
        {
            model.AccountExists = true;
            model.Error = "هذا الرقم مرتبط بحساب طالب قائم. سجّل الدخول بحسابك، وسيراجع المركز ربط الطلب به.";
            return View(nameof(Activate), model);
        }

        var outcome = await _identities.ActivateFromVerifiedPhoneAsync(
            application.ApplicationId, verification.VerificationId.Value, ct);
        if (!outcome.Ok || outcome.StudentId is null)
        {
            model.Error = outcome.Error ?? "تعذر تفعيل الحساب.";
            return View(nameof(Activate), model);
        }

        var student = await _auth.FindByIdAsync(outcome.StudentId.Value, ct);
        if (student is null || !StudentAuthService.IsEligible(student))
        {
            model.Error = "تعذر تفعيل الحساب. تواصل مع المركز.";
            return View(nameof(Activate), model);
        }

        TempData[PasswordTokenKey] = _auth.CreatePasswordSetupToken(student, StudentOtpChallenge.PurposeSetup);
        TempData[PasswordModeKey] = StudentOtpChallenge.PurposeSetup;
        TempData["portal_profile_notice"] = "تم توثيق رقمك وإنشاء حسابك. اضبط كلمة المرور لإكمال التفعيل.";
        return Redirect("/portal/set-password");
    }

    private static PortalActivationViewModel FillActivation(PortalActivationViewModel model, Application application)
    {
        model.MaskedPhone = GuestApplicationOtpService.Mask(application.SubmittedPhone ?? string.Empty);
        model.ApplicationNumber = application.ApplicationNumber;
        model.CourseName = application.Course?.CourseNameArabic ?? application.Course?.CourseName;
        model.BatchCode = application.Batch?.BatchCode;
        return model;
    }

    [HttpGet("verify")]
    public async Task<IActionResult> Verify(CancellationToken ct)
    {
        var token = TempData[OtpTokenKey] as string;
        if (string.IsNullOrWhiteSpace(token))
            return RedirectToAction(nameof(Login));

        // Peek keeps the values available for the next request (the POST) as well.
        TempData.Keep(OtpTokenKey);
        TempData.Keep(OtpMaskKey);
        TempData.Keep(OtpChannelKey);
        TempData.Keep("portal_otp_return");

        var model = new PortalVerifyViewModel
        {
            Token = token,
            MaskedDestination = TempData[OtpMaskKey] as string ?? string.Empty,
            ChannelLabel = TempData[OtpChannelKey] as string ?? string.Empty,
            Error = TempData["portal_otp_error"] as string,
            Notice = TempData["portal_otp_notice"] as string
        };

        await ApplyPolicyAsync(model, ct);
        return View(model);
    }

    [HttpPost("verify")]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("student-otp")]
    public async Task<IActionResult> Verify(PortalVerifyViewModel model, CancellationToken ct)
    {
        var policy = await _policy.GetAsync(ct);
        if (!string.IsNullOrWhiteSpace(model.Code) && model.Code.Trim().Length != policy.CodeLength)
            ModelState.AddModelError(nameof(model.Code), $"الرمز مكوّن من {policy.CodeLength} أرقام.");

        if (!ModelState.IsValid)
        {
            await ApplyPolicyAsync(model, ct, policy);
            return View(model);
        }

        var verification = await _login.VerifyAsync(model.Token, model.Code, ct);
        if (!verification.Ok || verification.Student is null)
        {
            model.Error = verification.Error;
            TempData.Keep("portal_otp_return");
            TempData[OtpTokenKey] = model.Token;
            TempData[OtpMaskKey] = model.MaskedDestination;
            TempData[OtpChannelKey] = model.ChannelLabel;
            await ApplyPolicyAsync(model, ct, policy);
            return View(model);
        }

        if (!StudentAuthService.IsEligible(verification.Student))
        {
            model.Error = "الحساب غير متاح حاليًا. راجع الإدارة.";
            await ApplyPolicyAsync(model, ct, policy);
            return View(model);
        }

        if (StudentAccountInvitationService.IsStaffOtp(verification.Purpose))
        {
            var invitationTicket = TempData[AccountLinkKey] as string;
            var invitation = await _invites.ReadVisitorAsync(invitationTicket, ct);
            if (invitation is not { } linked || linked.Student.StudentId != verification.Student.StudentId ||
                StudentAccountInvitationService.StaffOtpPurpose(linked.Link.Purpose) != verification.Purpose)
            {
                model.Error = "لم يعد رابط الحساب صالحاً. اطلب رابطاً جديداً.";
                await ApplyPolicyAsync(model, ct, policy);
                return View(model);
            }
            var mode = linked.Link.Purpose;
            TempData[PasswordTokenKey] = _auth.CreatePasswordSetupToken(verification.Student, mode, invitationTicket);
            TempData[PasswordModeKey] = mode;
            ClearOtpTempData();
            return Redirect(mode == StudentOtpChallenge.PurposeReset ? "/portal/reset-password" : "/portal/set-password");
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
        await _auth.RecordInteractiveLoginAsync(verification.Student.StudentId, isApp: false, ct);
        var returnUrl = TempData["portal_otp_return"] as string;
        ClearOtpTempData();
        return RedirectAfterLogin(returnUrl);
    }

    private const string AccountLinkKey = "portal_staff_account_link";

    [HttpGet("account-link")]
    [EnableRateLimiting("student-otp")]
    public async Task<IActionResult> AcceptAccountLink(string? ticket, CancellationToken ct)
    {
        Response.Headers["Referrer-Policy"] = "no-referrer";
        Response.Headers.CacheControl = "no-store";
        // Move the ticket out of the browser URL before showing a page. GET never sends a code.
        if (!string.IsNullOrEmpty(ticket))
        {
            if (await _invites.ReadVisitorAsync(ticket, ct) is null) return View("AccountLink", false);
            TempData[AccountLinkKey] = ticket;
            return RedirectToAction(nameof(AcceptAccountLink), new { ticket = (string?)null });
        }
        return View("AccountLink", await _invites.ReadVisitorAsync(TempData.Peek(AccountLinkKey) as string, ct) is not null);
    }

    [HttpPost("account-link")]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("student-otp")]
    public async Task<IActionResult> StartAccountLink(CancellationToken ct)
    {
        Response.Headers["Referrer-Policy"] = "no-referrer";
        Response.Headers.CacheControl = "no-store";
        var invitation = await _invites.ReadVisitorAsync(TempData.Peek(AccountLinkKey) as string, ct);
        if (invitation is not { } permitted) return View("AccountLink", false);
        var link = permitted.Link;
        var request = await _login.RequestForStudentAsync(permitted.Student, link.Contact.Channel, link.Contact.Destination,
            StudentAccountInvitationService.StaffOtpPurpose(link.Purpose), ClientAddressResolver.Resolve(HttpContext), ct);
        if (!request.Ok || request.Token is null)
        {
            ModelState.AddModelError(string.Empty, "تعذر إرسال رمز التحقق الآن. حاول لاحقاً.");
            return View("AccountLink", true);
        }
        TempData.Remove("portal_otp_return");
        TempData[OtpTokenKey] = request.Token;
        TempData[OtpMaskKey] = request.MaskedDestination;
        TempData[OtpChannelKey] = ChannelLabel(request.Channel);
        TempData["portal_otp_purpose"] = request.Purpose;
        return RedirectToAction(nameof(Verify));
    }

    [HttpGet("set-password")]
    public IActionResult SetPassword(CancellationToken ct) => SetPasswordViewAsync();

    [HttpGet("reset-password")]
    public IActionResult ResetPassword(CancellationToken ct) => SetPasswordViewAsync();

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

    private IActionResult SetPasswordViewAsync()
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
        var info = _auth.ReadPasswordSetupToken(model.Token);
        ViewData["PasswordMode"] = info?.Purpose ?? StudentOtpChallenge.PurposeSetup;

        if (!ModelState.IsValid) return View(nameof(SetPassword), model);

        if (info is null)
        {
            ModelState.AddModelError(string.Empty,
                "انتهت صلاحية جلسة تعيين كلمة المرور. ابدأ من جديد برمز تحقق.");
            return View(nameof(SetPassword), model);
        }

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
            var message = request.Error ?? "تعذر إرسال الرمز الآن.";
            return errorView switch
            {
                nameof(ForgotPassword) => ForgotPasswordErrorView(message, identifier),
                _ => LoginErrorView(message, identifier, returnUrl)
            };
        }

        TempData[OtpTokenKey] = request.Token;
        TempData[OtpMaskKey] = request.MaskedDestination;
        TempData[OtpChannelKey] = ChannelLabel(request.Channel);
        TempData["portal_otp_return"] = returnUrl;
        TempData["portal_otp_purpose"] = request.Purpose;
        return RedirectToAction(nameof(Verify));
    }

    /// <summary>Copies the live policy onto the view model so the page renders its real limits.</summary>
    private async Task ApplyPolicyAsync(PortalVerifyViewModel model, CancellationToken ct, OtpPolicy? policy = null)
    {
        policy ??= await _policy.GetAsync(ct);
        model.CodeLength = policy.CodeLength;
        model.TtlMinutes = policy.TtlMinutes;
        model.ResendCooldownSeconds = policy.ResendCooldownSeconds;
    }

    private IActionResult LoginErrorView(string error, string? identifier, string? returnUrl)
    {
        ModelState.AddModelError("Identifier", error);
        return View(nameof(Login),
            new PortalLoginViewModel { Identifier = identifier ?? string.Empty, ReturnUrl = returnUrl });
    }

    private IActionResult ForgotPasswordErrorView(string error, string? identifier)
    {
        ModelState.AddModelError("Identifier", error);
        return View(nameof(ForgotPassword),
            new PortalOtpRequestViewModel { Identifier = identifier ?? string.Empty });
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
