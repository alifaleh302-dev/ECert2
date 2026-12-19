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

    private const string EmailOtpTokenKey = "portal_email_otp_token";
    private const string EmailOtpMaskKey = "portal_email_otp_mask";
    private const string EmailOtpChannelKey = "portal_email_otp_channel";
    private const string EmailPendingKey = "portal_email_pending";

    private const string PhoneOtpTokenKey = "portal_phone_otp_token";
    private const string PhoneOtpMaskKey = "portal_phone_otp_mask";
    private const string PhoneOtpChannelKey = "portal_phone_otp_channel";
    private const string PhonePendingKey = "portal_phone_pending";

    private readonly StudentPortalService _portal;
    private readonly StudentAuthService _auth;
    private readonly StudentProfileService _profile;
    private readonly StudentContactChangeService _contact;
    private readonly StudentPasswordChangeService _password;
    private readonly IContentQueryService _content;

    public StudentPortalController(
        StudentPortalService portal,
        StudentAuthService auth,
        StudentProfileService profile,
        StudentContactChangeService contact,
        StudentPasswordChangeService password,
        IContentQueryService content)
    {
        _portal = portal;
        _auth = auth;
        _profile = profile;
        _contact = contact;
        _password = password;
        _content = content;
    }

    [HttpGet("")]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var studentId = User.StudentId();
        if (studentId is null) return await SignOutAndRedirectAsync();

        var dashboard = await _portal.GetDashboardAsync(studentId.Value, ct);
        if (dashboard is null) return await SignOutAndRedirectAsync();

        ViewData["PersonalizedFeed"] = await _portal.GetPersonalizedFeedAsync(studentId.Value, ct, take: 4);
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
        ViewData["CertificateBlockReason"] = await _portal.GetCertificateBlockReasonAsync(studentId.Value, ct);
        return View(certificates);
    }

    [HttpGet("payments")]
    public async Task<IActionResult> Payments(CancellationToken ct)
    {
        var studentId = User.StudentId();
        if (studentId is null) return await SignOutAndRedirectAsync();

        ViewData["Invoices"] = await _portal.GetInvoicesAsync(studentId.Value, ct);
        ViewData["Refunds"] = await _portal.GetRefundsAsync(studentId.Value, ct);
        return View(await _portal.GetPaymentsAsync(studentId.Value, ct));
    }

    [HttpGet("events")]
    public async Task<IActionResult> Events(CancellationToken ct)
    {
        var studentId = User.StudentId();
        if (studentId is null) return await SignOutAndRedirectAsync();

        return View(await _portal.GetEventsAsync(studentId.Value, ct));
    }

    /// <summary>
    /// Opens a content item from the portal and records the read for the signed-in student before
    /// handing off to the public reading surface. Anonymous visitors never reach this route.
    /// </summary>
    [HttpGet("content/{id:int}")]
    public async Task<IActionResult> Content(int id, CancellationToken ct)
    {
        var studentId = User.StudentId();
        if (studentId is null) return await SignOutAndRedirectAsync();

        var item = await _content.GetByIdAsync(id, ct);
        if (item is null) return NotFound();
        if (!ContentStatuses.IsLive(item.Status, item.PublishAt, item.ExpireAt, DateTime.Now)) return NotFound();

        await _content.MarkReadAsync(studentId.Value, id, ct);

        var target = item.LegacyPostId?.ToString() ?? (!string.IsNullOrWhiteSpace(item.Slug) ? item.Slug : id.ToString());
        return Redirect($"/Posts/Details/{target}");
    }

    [HttpGet("notifications")]
    public async Task<IActionResult> Notifications(string? filter, CancellationToken ct)
    {
        var studentId = User.StudentId();
        if (studentId is null) return await SignOutAndRedirectAsync();

        filter = filter is "unread" or "important" ? filter : "all";
        ViewData["NotificationFilter"] = filter;
        ViewData["NotificationPreferences"] = await _portal.GetNotificationPreferencesAsync(studentId.Value, ct);
        return View(await _portal.GetNotificationsPageAsync(studentId.Value, filter, ct));
    }

    [HttpPost("notifications/preferences")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveNotificationPreferences(
        [FromForm] List<string>? enabled, CancellationToken ct)
    {
        var studentId = User.StudentId();
        if (studentId is null) return await SignOutAndRedirectAsync();

        await _portal.SaveNotificationPreferencesAsync(studentId.Value, enabled, ct);
        TempData["portal_notifications_notice"] = "تم حفظ تفضيلات الإشعارات.";
        return RedirectToAction(nameof(Notifications));
    }

    [HttpPost("notifications/read")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MarkNotificationRead([FromForm] string? key, CancellationToken ct)
    {
        var studentId = User.StudentId();
        if (studentId is null) return await SignOutAndRedirectAsync();

        if (!string.IsNullOrWhiteSpace(key))
            await _portal.MarkNotificationReadAsync(studentId.Value, key, ct);

        return RedirectToAction(nameof(Notifications));
    }

    [HttpPost("notifications/read-all")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MarkAllNotificationsRead(CancellationToken ct)
    {
        var studentId = User.StudentId();
        if (studentId is null) return await SignOutAndRedirectAsync();

        await _portal.MarkAllNotificationsReadAsync(studentId.Value, ct);
        return RedirectToAction(nameof(Notifications));
    }

    [HttpGet("profile")]
    public async Task<IActionResult> Profile(CancellationToken ct) =>
        await LoadProfileSectionAsync(ct);

    [HttpGet("profile/contact")]
    public async Task<IActionResult> ProfileContact(CancellationToken ct) =>
        await LoadProfileSectionAsync(ct);

    [HttpGet("profile/security")]
    public async Task<IActionResult> ProfileSecurity(CancellationToken ct) =>
        await LoadProfileSectionAsync(ct);

    private async Task<IActionResult> LoadProfileSectionAsync(CancellationToken ct)
    {
        var studentId = User.StudentId();
        if (studentId is null) return await SignOutAndRedirectAsync();

        // The profile contains the most sensitive identity fields; never persist it in an HTTP or
        // service-worker cache. Offline users are routed back to the cached portal home instead.
        SetProfileNoStoreHeaders();

        var student = await _auth.FindByIdAsync(studentId.Value, ct);
        var profile = await _portal.GetProfileAsync(studentId.Value, ct);
        if (student is null || profile is null) return await SignOutAndRedirectAsync();

        await BuildProfileViewDataAsync(student, profile, ct: ct);
        return View(profile);
    }

    private void SetProfileNoStoreHeaders()
    {
        Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
        Response.Headers.Pragma = "no-cache";
    }

    [HttpPost("profile")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateProfile(PortalProfileEditViewModel model, CancellationToken ct)
    {
        var studentId = User.StudentId();
        if (studentId is null) return await SignOutAndRedirectAsync();

        var result = await _profile.UpdateAsync(
            studentId.Value, model, ModelState.IsValid,
            ClientAddressResolver.Resolve(HttpContext), ct);

        if (result.Status == ProfileUpdateStatus.NotFound) return await SignOutAndRedirectAsync();

        foreach (var error in result.Errors ?? [])
            ModelState.AddModelError(error.Field, error.Message);

        if (result.Status != ProfileUpdateStatus.Updated)
        {
            var student = await _auth.FindByIdAsync(studentId.Value, ct);
            var profile = await _portal.GetProfileAsync(studentId.Value, ct);
            if (student is null || profile is null) return await SignOutAndRedirectAsync();

            await BuildProfileViewDataAsync(student, profile, model, ct: ct);
            return View(nameof(Profile), profile);
        }

        TempData["portal_profile_notice"] = result.NameChangeRequested
            ? "تم إرسال طلب تعديل البيانات إلى الإدارة، وسيُطبّق بعد الموافقة."
            : "لم تتغير البيانات.";
        return RedirectToAction(nameof(Profile));
    }

    [HttpPost("profile/password/request-otp")]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("student-otp")]
    public async Task<IActionResult> RequestPasswordOtp(CancellationToken ct)
    {
        var studentId = User.StudentId();
        if (studentId is null) return await SignOutAndRedirectAsync();

        var result = await _password.RequestOtpAsync(
            studentId.Value, ClientAddressResolver.Resolve(HttpContext), ct);

        if (result.Status == PasswordChangeStatus.NotFound) return await SignOutAndRedirectAsync();

        if (result.Status != PasswordChangeStatus.Ok)
        {
            TempData["portal_profile_error"] = result.Error ?? "تعذر إرسال الرمز الآن.";
            return RedirectToAction(nameof(ProfileSecurity));
        }

        TempData[PasswordOtpTokenKey] = result.Token;
        TempData[PasswordOtpMaskKey] = result.MaskedDestination;
        TempData[PasswordOtpChannelKey] = ChannelLabel(result.Channel);
        TempData["portal_profile_notice"] = "أرسلنا رمز تحقق لتغيير كلمة المرور.";
        return RedirectToAction(nameof(ProfileSecurity));
    }

    [HttpPost("profile/password")]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("student-otp")]
    public async Task<IActionResult> ChangePassword(PortalPasswordChangeViewModel model, CancellationToken ct)
    {
        var studentId = User.StudentId();
        if (studentId is null) return await SignOutAndRedirectAsync();

        var result = await _password.ChangeAsync(
            studentId.Value, model.Token, model.Code, model.CurrentPassword, model.NewPassword,
            ModelState.IsValid, ct);

        if (result.Status == PasswordChangeStatus.NotFound) return await SignOutAndRedirectAsync();

        if (result.Error is not null)
            ModelState.AddModelError(result.Field ?? string.Empty, result.Error);

        if (result.Status != PasswordChangeStatus.Ok || !ModelState.IsValid)
        {
            var student = await _auth.FindByIdAsync(studentId.Value, ct);
            var profile = await _portal.GetProfileAsync(studentId.Value, ct);
            if (student is null || profile is null) return await SignOutAndRedirectAsync();

            await BuildProfileViewDataAsync(student, profile, passwordModel: model, ct: ct);
            return View(nameof(ProfileSecurity), profile);
        }

        // Reissue the current device's cookie with the new password stamp; other devices are
        // rejected by OnValidatePrincipal and can sign in with the new password.
        await HttpContext.SignInAsync(
            StudentAuth.Scheme,
            StudentAuth.BuildPrincipal(result.Student!),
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
        return RedirectToAction(nameof(ProfileSecurity));
    }

    [HttpPost("profile/email/request-otp")]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("student-email-change")]
    public async Task<IActionResult> RequestEmailOtp(PortalEmailViewModel model, CancellationToken ct)
    {
        var studentId = User.StudentId();
        if (studentId is null) return await SignOutAndRedirectAsync();

        if (!ModelState.IsValid)
            return await RenderContactAsync(studentId.Value, ct);

        var result = await _contact.RequestEmailOtpAsync(
            studentId.Value, model.Email, ClientAddressResolver.Resolve(HttpContext), ct);

        if (result.Status == ContactChangeStatus.NotFound) return await SignOutAndRedirectAsync();

        if (result.Status == ContactChangeStatus.ValidationFailed)
        {
            ModelState.AddModelError(result.Field ?? string.Empty, result.Error!);
            return await RenderContactAsync(studentId.Value, ct);
        }

        if (result.Status != ContactChangeStatus.Ok)
        {
            TempData["portal_profile_error"] = result.Error ?? "تعذر إرسال الرمز الآن.";
            return RedirectToAction(nameof(ProfileContact));
        }

        TempData[EmailOtpTokenKey] = result.Token;
        TempData[EmailOtpMaskKey] = result.MaskedDestination;
        TempData[EmailOtpChannelKey] = ChannelLabel(result.Channel);
        TempData[EmailPendingKey] = result.PendingValue;
        TempData["portal_profile_notice"] = "أرسلنا رمز تحقق إلى البريد الجديد.";
        return RedirectToAction(nameof(ProfileContact));
    }

    [HttpPost("profile/email/verify")]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("student-email-change")]
    public async Task<IActionResult> VerifyEmailOtp(PortalVerifyViewModel model, CancellationToken ct)
    {
        var studentId = User.StudentId();
        if (studentId is null) return await SignOutAndRedirectAsync();

        if (!ModelState.IsValid)
            return await RenderContactAsync(studentId.Value, ct);

        var pendingEmail = TempData.Peek(EmailPendingKey) as string;
        var result = await _contact.VerifyEmailOtpAsync(
            studentId.Value, model.Token, model.Code, pendingEmail,
            ClientAddressResolver.Resolve(HttpContext), ct);

        if (result.Status == ContactChangeStatus.NotFound) return await SignOutAndRedirectAsync();

        if (result.Status != ContactChangeStatus.Ok)
        {
            ModelState.AddModelError(result.Field ?? "Code", result.Error ?? "رمز التحقق غير صالح.");
            return await RenderContactAsync(studentId.Value, ct);
        }

        TempData.Remove(EmailOtpTokenKey);
        TempData.Remove(EmailOtpMaskKey);
        TempData.Remove(EmailOtpChannelKey);
        TempData.Remove(EmailPendingKey);
        TempData["portal_profile_notice"] = "تم تأكيد البريد الإلكتروني الجديد.";
        return RedirectToAction(nameof(ProfileContact));
    }

    [HttpPost("profile/phone/request-otp")]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("student-otp")]
    public async Task<IActionResult> RequestPhoneOtp(PortalPhoneChangeViewModel model, CancellationToken ct)
    {
        var studentId = User.StudentId();
        if (studentId is null) return await SignOutAndRedirectAsync();

        if (!ModelState.IsValid)
            return await RenderContactAsync(studentId.Value, ct);

        var result = await _contact.RequestPhoneOtpAsync(
            studentId.Value, model.NewPhone, ClientAddressResolver.Resolve(HttpContext), ct);

        if (result.Status == ContactChangeStatus.NotFound) return await SignOutAndRedirectAsync();

        if (result.Status == ContactChangeStatus.ValidationFailed)
        {
            ModelState.AddModelError(result.Field ?? "NewPhone", result.Error!);
            return await RenderContactAsync(studentId.Value, ct);
        }

        if (result.Status != ContactChangeStatus.Ok)
        {
            TempData["portal_profile_error"] = result.Error ?? "تعذر إرسال الرمز الآن.";
            return RedirectToAction(nameof(ProfileContact));
        }

        TempData[PhoneOtpTokenKey] = result.Token;
        TempData[PhoneOtpMaskKey] = result.MaskedDestination;
        TempData[PhoneOtpChannelKey] = ChannelLabel(result.Channel);
        TempData[PhonePendingKey] = result.PendingValue;
        TempData["portal_profile_notice"] = "أرسلنا رمز تحقق إلى رقمك الحالي لتأكيد الرقم الجديد.";
        return RedirectToAction(nameof(ProfileContact));
    }

    [HttpPost("profile/phone/verify")]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("student-otp")]
    public async Task<IActionResult> VerifyPhoneOtp(PortalVerifyViewModel model, CancellationToken ct)
    {
        var studentId = User.StudentId();
        if (studentId is null) return await SignOutAndRedirectAsync();

        if (!ModelState.IsValid)
            return await RenderContactAsync(studentId.Value, ct);

        var pendingPhone = TempData.Peek(PhonePendingKey) as string;
        var result = await _contact.VerifyPhoneOtpAsync(
            studentId.Value, model.Token, model.Code, pendingPhone,
            ClientAddressResolver.Resolve(HttpContext), ct);

        if (result.Status == ContactChangeStatus.NotFound) return await SignOutAndRedirectAsync();

        if (result.Status != ContactChangeStatus.Ok)
        {
            ModelState.AddModelError(result.Field ?? "Code", result.Error ?? "رمز التحقق غير صالح.");
            return await RenderContactAsync(studentId.Value, ct);
        }

        TempData.Remove(PhoneOtpTokenKey);
        TempData.Remove(PhoneOtpMaskKey);
        TempData.Remove(PhoneOtpChannelKey);
        TempData.Remove(PhonePendingKey);
        TempData["portal_profile_notice"] = "تم تحديث رقم الواتساب.";
        return RedirectToAction(nameof(ProfileContact));
    }

    [HttpPost("profile/phone/request-admin")]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("student-email-change")]
    public async Task<IActionResult> RequestPhoneAdminApproval(
        PortalPhoneChangeViewModel model, CancellationToken ct)
    {
        var studentId = User.StudentId();
        if (studentId is null) return await SignOutAndRedirectAsync();

        if (!ModelState.IsValid)
        {
            TempData["portal_profile_error"] = "تحقق من رقم الواتساب الجديد.";
            return await RenderContactAsync(studentId.Value, ct);
        }

        var result = await _contact.RequestPhoneAdminApprovalAsync(
            studentId.Value, model.NewPhone, ClientAddressResolver.Resolve(HttpContext), ct);

        if (result.Status == ContactChangeStatus.NotFound) return await SignOutAndRedirectAsync();

        if (result.Status == ContactChangeStatus.ValidationFailed)
        {
            TempData["portal_profile_error"] = result.Error;
            ModelState.AddModelError(result.Field ?? "NewPhone", result.Error!);
            return await RenderContactAsync(studentId.Value, ct);
        }

        if (result.Status != ContactChangeStatus.Ok)
        {
            TempData["portal_profile_error"] = result.Error ?? "تعذر إرسال الطلب الآن.";
            return RedirectToAction(nameof(ProfileContact));
        }

        TempData["portal_profile_notice"] = "أرسلنا طلبك إلى الإدارة لتغيير رقم الواتساب.";
        return RedirectToAction(nameof(ProfileContact));
    }

    private async Task<IActionResult> RenderContactAsync(int studentId, CancellationToken ct)
    {
        var student = await _auth.FindByIdAsync(studentId, ct);
        var profile = await _portal.GetProfileAsync(studentId, ct);
        if (student is null || profile is null) return await SignOutAndRedirectAsync();

        await BuildProfileViewDataAsync(student, profile, ct: ct);
        return View(nameof(ProfileContact), profile);
    }

    private async Task<PortalProfileEditViewModel> BuildProfileViewDataAsync(
        Student student,
        PortalProfile profile,
        PortalProfileEditViewModel? edit = null,
        PortalPasswordChangeViewModel? passwordModel = null,
        CancellationToken ct = default)
    {
        var pending = new PortalProfilePendingState(
            EmailPending: TempData.Peek(EmailPendingKey) as string,
            EmailToken: TempData.Peek(EmailOtpTokenKey) as string,
            EmailMaskedDestination: TempData.Peek(EmailOtpMaskKey) as string,
            EmailChannelLabel: TempData.Peek(EmailOtpChannelKey) as string,
            PhonePending: TempData.Peek(PhonePendingKey) as string,
            PhoneToken: TempData.Peek(PhoneOtpTokenKey) as string,
            PhoneMaskedDestination: TempData.Peek(PhoneOtpMaskKey) as string,
            PhoneChannelLabel: TempData.Peek(PhoneOtpChannelKey) as string,
            PasswordToken: TempData.Peek(PasswordOtpTokenKey) as string,
            PasswordMaskedDestination: TempData.Peek(PasswordOtpMaskKey) as string,
            PasswordChannelLabel: TempData.Peek(PasswordOtpChannelKey) as string);

        var viewData = await _profile.BuildViewDataAsync(student, profile, pending, edit, passwordModel, ct);

        ViewData["ProfileEditModel"] = viewData.Edit;
        ViewData["EmailVerification"] = viewData.EmailVerification;
        ViewData["PhoneChange"] = viewData.PhoneChange;
        // Kept for the previous profile markup while the new one rolls out.
        ViewData["EmailModel"] = viewData.EmailModel;
        ViewData["PasswordOtp"] = viewData.PasswordOtp;
        ViewData["PasswordModel"] = viewData.PasswordModel;

        return viewData.Edit;
    }

    private static string ChannelLabel(string? channel) =>
        channel == StudentOtpChallenge.EmailChannel ? "البريد الإلكتروني" : "واتساب";

    private async Task<IActionResult> SignOutAndRedirectAsync()
    {
        await HttpContext.SignOutAsync(StudentAuth.Scheme);
        // Rejected or expired sessions must not leave the offline snapshot or cached portal pages
        // behind on a shared device.
        Response.Headers["Clear-Site-Data"] = "\"cache\", \"storage\"";
        return RedirectToAction("Login", "StudentAuth");
    }
}
