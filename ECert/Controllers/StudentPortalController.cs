using ECert.Data;
using ECert.Models;
using ECert.Models.ViewModels;
using ECert.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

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
    private readonly StudentLoginService _login;
    private readonly StudentOtpService _otp;
    private readonly AuditLogService _audit;
    private readonly ECertDbContext _db;
    private readonly StudentSecurityNotificationService _security;
    private readonly IContentQueryService _content;

    public StudentPortalController(
        StudentPortalService portal,
        StudentAuthService auth,
        StudentLoginService login,
        StudentOtpService otp,
        AuditLogService audit,
        ECertDbContext db,
        StudentSecurityNotificationService security,
        IContentQueryService content)
    {
        _portal = portal;
        _auth = auth;
        _login = login;
        _otp = otp;
        _audit = audit;
        _db = db;
        _security = security;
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
        if (!await _content.IsVisibleToStudentAsync(studentId.Value, item, ct)) return NotFound();

        await _content.MarkReadAsync(studentId.Value, id, ct);

        var target = !string.IsNullOrWhiteSpace(item.Slug) ? item.Slug : id.ToString();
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

        var student = await _auth.FindByIdAsync(studentId.Value, ct);
        var profile = await _portal.GetProfileAsync(studentId.Value, ct);
        if (student is null || profile is null) return await SignOutAndRedirectAsync();

        var gender = string.IsNullOrWhiteSpace(model.Gender) ? null : model.Gender.Trim();
        if (gender is not null)
        {
            if (string.Equals(gender, "Male", StringComparison.OrdinalIgnoreCase)) gender = "Male";
            else if (string.Equals(gender, "Female", StringComparison.OrdinalIgnoreCase)) gender = "Female";
            else ModelState.AddModelError(nameof(model.Gender), "القيمة غير صحيحة للجنس.");
        }

        University? university = null;
        College? college = null;
        AcademicSpecialization? specialization = null;
        string? level = null;

        var academicSupplied =
            model.UniversityId.HasValue ||
            model.CollegeId.HasValue ||
            model.AcademicSpecializationId.HasValue ||
            !string.IsNullOrWhiteSpace(model.AcademicLevel);

        if (academicSupplied)
        {
            if (!model.UniversityId.HasValue)
                ModelState.AddModelError(nameof(model.UniversityId), "اختر الجامعة من القائمة.");
            if (!model.CollegeId.HasValue)
                ModelState.AddModelError(nameof(model.CollegeId), "اختر الكلية من القائمة.");
            if (!model.AcademicSpecializationId.HasValue)
                ModelState.AddModelError(nameof(model.AcademicSpecializationId), "اختر التخصص من القائمة.");

            level = model.AcademicLevel?.Trim();
            if (string.IsNullOrWhiteSpace(level))
                ModelState.AddModelError(nameof(model.AcademicLevel), "اختر المستوى الدراسي من القائمة.");

            if (model.UniversityId.HasValue && model.CollegeId.HasValue &&
                model.AcademicSpecializationId.HasValue && !string.IsNullOrWhiteSpace(level))
            {
                university = await _db.Universities
                    .FirstOrDefaultAsync(u => u.UniversityId == model.UniversityId.Value && u.IsActive, ct);
                if (university is null)
                {
                    ModelState.AddModelError(nameof(model.UniversityId), "الجامعة المختارة غير متاحة.");
                }
                else
                {
                    college = await _db.Colleges.FirstOrDefaultAsync(c =>
                        c.CollegeId == model.CollegeId.Value &&
                        c.UniversityId == university.UniversityId &&
                        c.IsActive, ct);
                    if (college is null)
                    {
                        ModelState.AddModelError(nameof(model.CollegeId),
                            "الكلية المختارة لا تنتمي إلى الجامعة أو غير متاحة.");
                    }
                    else
                    {
                        specialization = await _db.AcademicSpecializations.FirstOrDefaultAsync(s =>
                            s.AcademicSpecializationId == model.AcademicSpecializationId.Value &&
                            s.CollegeId == college.CollegeId &&
                            s.IsActive, ct);
                        if (specialization is null)
                        {
                            ModelState.AddModelError(nameof(model.AcademicSpecializationId),
                                "التخصص المختار لا ينتمي إلى الكلية أو غير متاح.");
                        }
                        else
                        {
                            var levelValid = await _db.AcademicLevelOptions.AnyAsync(l =>
                                l.AcademicSpecializationId == specialization.AcademicSpecializationId &&
                                l.LevelName == level &&
                                l.IsActive, ct);
                            if (!levelValid)
                            {
                                ModelState.AddModelError(nameof(model.AcademicLevel),
                                    "المستوى المختار غير متاح لهذا التخصص.");
                            }
                        }
                    }
                }
            }
        }

        var hasValidCertificate = await HasValidCertificateAsync(studentId.Value, ct);
        var namesBlank =
            string.IsNullOrWhiteSpace(student.FullNameArabic) ||
            string.IsNullOrWhiteSpace(student.FullNameEnglish);
        var directNameEdit = !hasValidCertificate || namesBlank;

        var requestedArabic = (model.FullNameArabic ?? string.Empty).Trim();
        var requestedEnglish = (model.FullNameEnglish ?? string.Empty).Trim();
        var currentArabic = (student.FullNameArabic ?? string.Empty).Trim();
        var currentEnglish = (student.FullNameEnglish ?? string.Empty).Trim();
        var namesDiffer =
            !string.Equals(requestedArabic, currentArabic, StringComparison.Ordinal) ||
            !string.Equals(requestedEnglish, currentEnglish, StringComparison.Ordinal);

        var requestNameChange = false;
        if (!directNameEdit && namesDiffer)
        {
            var pendingName = await _db.StudentProfileChangeRequests.AnyAsync(r =>
                r.StudentId == studentId.Value &&
                r.Status == StudentProfileChangeRequestStatuses.Pending &&
                r.Kind == StudentProfileChangeRequestKinds.Name, ct);
            if (pendingName)
                ModelState.AddModelError(nameof(model.FullNameArabic),
                    "لديك طلب تغيير اسم قيد المراجعة بالفعل.");
            else
                requestNameChange = true;
        }

        if (!ModelState.IsValid)
        {
            await BuildProfileViewDataAsync(student, profile, model, ct: ct);
            return View(nameof(Profile), profile);
        }

        var oldSummary = $"الاسم: {student.FullName} | الجنس: {student.Gender ?? "-"}";

        if (academicSupplied)
        {
            student.UniversityId = university!.UniversityId;
            student.UniversityNameSnapshot = university.UniversityName;
            student.CollegeId = college!.CollegeId;
            student.CollegeNameSnapshot = college.CollegeName;
            student.AcademicSpecializationId = specialization!.AcademicSpecializationId;
            student.SpecializationNameSnapshot = specialization.SpecializationName;
            student.AcademicLevel = level;
        }
        if (gender is not null)
            student.Gender = gender;

        if (directNameEdit)
        {
            student.FullNameArabic = NullIfBlank(requestedArabic);
            student.FullNameEnglish = NullIfBlank(requestedEnglish);
            if (!string.IsNullOrWhiteSpace(requestedArabic))
                student.FullName = requestedArabic;
        }
        else if (requestNameChange)
        {
            _db.StudentProfileChangeRequests.Add(new StudentProfileChangeRequest
            {
                StudentId = studentId.Value,
                Kind = StudentProfileChangeRequestKinds.Name,
                RequestedFullNameArabic = NullIfBlank(requestedArabic),
                RequestedFullNameEnglish = NullIfBlank(requestedEnglish),
                Status = StudentProfileChangeRequestStatuses.Pending
            });
        }

        student.UpdatedAt = DateTime.Now;
        await _db.SaveChangesAsync(ct);

        var newSummary = requestNameChange
            ? $"الاسم: {student.FullName} | الجنس: {student.Gender ?? "-"} | طلب تغيير اسم قيد المراجعة"
            : $"الاسم: {student.FullName} | الجنس: {student.Gender ?? "-"}";
        await _audit.LogAsync($"student:{studentId.Value}", "UpdateProfile", "Student", studentId.Value,
            oldSummary, newSummary, ClientAddressResolver.Resolve(HttpContext));

        TempData["portal_profile_notice"] = requestNameChange
            ? "تم حفظ التغييرات، وتغيير الاسم بانتظار موافقة الإدارة."
            : "تم تحديث بياناتك.";
        return RedirectToAction(nameof(Profile));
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

        // An unverified address is applicant-supplied and must not receive security codes.
        var channel = string.IsNullOrWhiteSpace(student.Email) || student.EmailVerifiedAt is null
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
            return RedirectToAction(nameof(ProfileSecurity));
        }

        TempData[PasswordOtpTokenKey] = request.Token;
        TempData[PasswordOtpMaskKey] = request.MaskedDestination;
        TempData[PasswordOtpChannelKey] = channel == StudentOtpChallenge.EmailChannel
            ? "البريد الإلكتروني"
            : "واتساب";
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
            await BuildProfileViewDataAsync(student, profile, passwordModel: model, ct: ct);
            return View(nameof(ProfileSecurity), profile);
        }

        await _auth.SetPasswordAsync(student, model.NewPassword, ct);
        await _audit.LogAsync($"student:{studentId.Value}", "ChangePassword", "Student", studentId.Value);
        await _security.NotifyAsync(student, "PasswordChanged", "تم تغيير كلمة المرور لحسابك.", ct);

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
        return RedirectToAction(nameof(ProfileSecurity));
    }

    [HttpPost("profile/email/request-otp")]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("student-email-change")]
    public async Task<IActionResult> RequestEmailOtp(PortalEmailViewModel model, CancellationToken ct)
    {
        var studentId = User.StudentId();
        if (studentId is null) return await SignOutAndRedirectAsync();

        var student = await _auth.FindByIdAsync(studentId.Value, ct);
        var profile = await _portal.GetProfileAsync(studentId.Value, ct);
        if (student is null || profile is null) return await SignOutAndRedirectAsync();

        if (!ModelState.IsValid)
        {
            await BuildProfileViewDataAsync(student, profile, ct: ct);
            return View(nameof(ProfileContact), profile);
        }

        var normalized = StudentDirectoryService.NormalizeEmail(model.Email);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            ModelState.AddModelError(nameof(model.Email), "صيغة البريد الإلكتروني غير صحيحة.");
            await BuildProfileViewDataAsync(student, profile, ct: ct);
            return View(nameof(ProfileContact), profile);
        }

        if (!await _portal.IsEmailAvailableAsync(studentId.Value, normalized, ct))
        {
            ModelState.AddModelError(nameof(model.Email), "هذا البريد مستخدم لحساب طالب آخر.");
            await BuildProfileViewDataAsync(student, profile, ct: ct);
            return View(nameof(ProfileContact), profile);
        }

        var request = await _login.RequestForStudentAsync(
            student, StudentOtpChallenge.EmailChannel, normalized,
            StudentOtpChallenge.PurposeEmailVerify,
            ClientAddressResolver.Resolve(HttpContext), ct);

        if (!request.Ok || request.Token is null)
        {
            TempData["portal_profile_error"] = request.Error ?? "تعذر إرسال الرمز الآن.";
            return RedirectToAction(nameof(ProfileContact));
        }

        TempData[EmailOtpTokenKey] = request.Token;
        TempData[EmailOtpMaskKey] = request.MaskedDestination;
        TempData[EmailOtpChannelKey] = "البريد الإلكتروني";
        TempData[EmailPendingKey] = normalized;

        await _audit.LogAsync($"student:{studentId.Value}", "RequestEmailChange", "Student", studentId.Value,
            profile.Email, normalized, ClientAddressResolver.Resolve(HttpContext));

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

        var student = await _auth.FindByIdAsync(studentId.Value, ct);
        var profile = await _portal.GetProfileAsync(studentId.Value, ct);
        if (student is null || profile is null) return await SignOutAndRedirectAsync();

        var pendingEmail = TempData.Peek(EmailPendingKey) as string;

        if (!ModelState.IsValid)
        {
            await BuildProfileViewDataAsync(student, profile, ct: ct);
            return View(nameof(ProfileContact), profile);
        }

        if (string.IsNullOrWhiteSpace(pendingEmail))
        {
            ModelState.AddModelError(nameof(model.Code), "اطلب رمز التحقق للبريد الجديد أولًا.");
            await BuildProfileViewDataAsync(student, profile, ct: ct);
            return View(nameof(ProfileContact), profile);
        }

        var described = await _otp.DescribeAsync(model.Token, ct);
        if (described is null ||
            described.Value.Student.StudentId != studentId.Value ||
            described.Value.Channel != StudentOtpChallenge.EmailChannel ||
            described.Value.Purpose != StudentOtpChallenge.PurposeEmailVerify ||
            !string.Equals(described.Value.Destination, pendingEmail, StringComparison.Ordinal))
        {
            ModelState.AddModelError(nameof(model.Code), "رمز التحقق غير صالح أو لا يخص هذا البريد.");
            await BuildProfileViewDataAsync(student, profile, ct: ct);
            return View(nameof(ProfileContact), profile);
        }

        var verification = await _login.VerifyAsync(model.Token, model.Code, ct);
        if (!verification.Ok ||
            verification.Student is null ||
            verification.Student.StudentId != studentId.Value ||
            verification.Purpose != StudentOtpChallenge.PurposeEmailVerify)
        {
            ModelState.AddModelError(nameof(model.Code),
                verification.Error ?? "رمز التحقق غير صالح للبريد الجديد.");
            await BuildProfileViewDataAsync(student, profile, ct: ct);
            return View(nameof(ProfileContact), profile);
        }

        var error = await _portal.ConfirmEmailAsync(studentId.Value, pendingEmail, ct);
        if (error is not null)
        {
            ModelState.AddModelError(nameof(model.Code), error);
            await BuildProfileViewDataAsync(student, profile, ct: ct);
            return View(nameof(ProfileContact), profile);
        }

        await _audit.LogAsync($"student:{studentId.Value}", "ConfirmEmailChange", "Student", studentId.Value,
            profile.Email, pendingEmail, ClientAddressResolver.Resolve(HttpContext));
        await _security.NotifyAsync(student, "EmailChanged",
            $"تم تغيير البريد الإلكتروني لحسابك إلى {pendingEmail}.", ct);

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

        var student = await _auth.FindByIdAsync(studentId.Value, ct);
        var profile = await _portal.GetProfileAsync(studentId.Value, ct);
        if (student is null || profile is null) return await SignOutAndRedirectAsync();

        if (!ModelState.IsValid)
        {
            await BuildProfileViewDataAsync(student, profile, ct: ct);
            return View(nameof(ProfileContact), profile);
        }

        var normalized = PhoneNumbers.Normalize(model.NewPhone);
        if (normalized is null)
        {
            ModelState.AddModelError(nameof(model.NewPhone), "رقم الواتساب غير صالح.");
            await BuildProfileViewDataAsync(student, profile, ct: ct);
            return View(nameof(ProfileContact), profile);
        }

        if (!await _portal.IsPhoneAvailableAsync(studentId.Value, normalized, ct))
        {
            ModelState.AddModelError(nameof(model.NewPhone), "هذا الرقم مستخدم لحساب طالب آخر.");
            await BuildProfileViewDataAsync(student, profile, ct: ct);
            return View(nameof(ProfileContact), profile);
        }

        // The code goes to the current number, so only its holder can move it to a new one.
        var request = await _login.RequestForStudentAsync(
            student, StudentOtpChallenge.WhatsAppChannel, student.Phone,
            StudentOtpChallenge.PurposePhoneChange,
            ClientAddressResolver.Resolve(HttpContext), ct);

        if (!request.Ok || request.Token is null)
        {
            TempData["portal_profile_error"] = request.Error ?? "تعذر إرسال الرمز الآن.";
            return RedirectToAction(nameof(ProfileContact));
        }

        TempData[PhoneOtpTokenKey] = request.Token;
        TempData[PhoneOtpMaskKey] = request.MaskedDestination;
        TempData[PhoneOtpChannelKey] = "واتساب";
        TempData[PhonePendingKey] = normalized;

        await _audit.LogAsync($"student:{studentId.Value}", "RequestPhoneChange", "Student", studentId.Value,
            student.Phone, normalized, ClientAddressResolver.Resolve(HttpContext));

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

        var student = await _auth.FindByIdAsync(studentId.Value, ct);
        var profile = await _portal.GetProfileAsync(studentId.Value, ct);
        if (student is null || profile is null) return await SignOutAndRedirectAsync();

        var pendingPhone = TempData.Peek(PhonePendingKey) as string;

        if (!ModelState.IsValid)
        {
            await BuildProfileViewDataAsync(student, profile, ct: ct);
            return View(nameof(ProfileContact), profile);
        }

        if (string.IsNullOrWhiteSpace(pendingPhone))
        {
            ModelState.AddModelError(nameof(model.Code), "اطلب رمز التحقق لتغيير الرقم أولًا.");
            await BuildProfileViewDataAsync(student, profile, ct: ct);
            return View(nameof(ProfileContact), profile);
        }

        var described = await _otp.DescribeAsync(model.Token, ct);
        if (described is null ||
            described.Value.Student.StudentId != studentId.Value ||
            described.Value.Channel != StudentOtpChallenge.WhatsAppChannel ||
            described.Value.Purpose != StudentOtpChallenge.PurposePhoneChange ||
            !string.Equals(described.Value.Destination, student.Phone, StringComparison.Ordinal))
        {
            ModelState.AddModelError(nameof(model.Code), "رمز التحقق غير صالح أو لا يخص رقمك الحالي.");
            await BuildProfileViewDataAsync(student, profile, ct: ct);
            return View(nameof(ProfileContact), profile);
        }

        var verification = await _login.VerifyAsync(model.Token, model.Code, ct);
        if (!verification.Ok ||
            verification.Student is null ||
            verification.Student.StudentId != studentId.Value ||
            verification.Purpose != StudentOtpChallenge.PurposePhoneChange)
        {
            ModelState.AddModelError(nameof(model.Code),
                verification.Error ?? "رمز التحقق غير صالح لتغيير الرقم.");
            await BuildProfileViewDataAsync(student, profile, ct: ct);
            return View(nameof(ProfileContact), profile);
        }

        var error = await _portal.UpdatePhoneAsync(studentId.Value, pendingPhone, ct);
        if (error is not null)
        {
            ModelState.AddModelError(nameof(model.Code), error);
            await BuildProfileViewDataAsync(student, profile, ct: ct);
            return View(nameof(ProfileContact), profile);
        }

        await _audit.LogAsync($"student:{studentId.Value}", "ConfirmPhoneChange", "Student", studentId.Value,
            student.Phone, pendingPhone, ClientAddressResolver.Resolve(HttpContext));
        await _security.NotifyAsync(student, "PhoneChanged",
            $"تم تغيير رقم الواتساب لحسابك إلى {pendingPhone}.", ct);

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

        var student = await _auth.FindByIdAsync(studentId.Value, ct);
        var profile = await _portal.GetProfileAsync(studentId.Value, ct);
        if (student is null || profile is null) return await SignOutAndRedirectAsync();

        if (!ModelState.IsValid)
        {
            TempData["portal_profile_error"] = "تحقق من رقم الواتساب الجديد.";
            await BuildProfileViewDataAsync(student, profile, ct: ct);
            return View(nameof(ProfileContact), profile);
        }

        var normalized = PhoneNumbers.Normalize(model.NewPhone);
        if (normalized is null)
        {
            TempData["portal_profile_error"] = "رقم الواتساب غير صالح.";
            ModelState.AddModelError(nameof(model.NewPhone), "رقم الواتساب غير صالح.");
            await BuildProfileViewDataAsync(student, profile, ct: ct);
            return View(nameof(ProfileContact), profile);
        }

        if (!await _portal.IsPhoneAvailableAsync(studentId.Value, normalized, ct))
        {
            TempData["portal_profile_error"] = "هذا الرقم مستخدم لحساب طالب آخر.";
            ModelState.AddModelError(nameof(model.NewPhone), "هذا الرقم مستخدم لحساب طالب آخر.");
            await BuildProfileViewDataAsync(student, profile, ct: ct);
            return View(nameof(ProfileContact), profile);
        }

        var pending = await _db.StudentProfileChangeRequests.AnyAsync(r =>
            r.StudentId == studentId.Value &&
            r.Status == StudentProfileChangeRequestStatuses.Pending &&
            r.Kind == StudentProfileChangeRequestKinds.Phone, ct);
        if (pending)
        {
            TempData["portal_profile_error"] = "لديك طلب تغيير رقم قيد المراجعة بالفعل.";
            ModelState.AddModelError(nameof(model.NewPhone),
                "لديك طلب تغيير رقم قيد المراجعة بالفعل.");
            await BuildProfileViewDataAsync(student, profile, ct: ct);
            return View(nameof(ProfileContact), profile);
        }

        _db.StudentProfileChangeRequests.Add(new StudentProfileChangeRequest
        {
            StudentId = studentId.Value,
            Kind = StudentProfileChangeRequestKinds.Phone,
            RequestedPhone = normalized,
            Status = StudentProfileChangeRequestStatuses.Pending
        });
        await _db.SaveChangesAsync(ct);

        await _audit.LogAsync($"student:{studentId.Value}", "RequestPhoneChangeApproval", "Student",
            studentId.Value, student.Phone, normalized, ClientAddressResolver.Resolve(HttpContext));

        TempData["portal_profile_notice"] = "أرسلنا طلبك إلى الإدارة لتغيير رقم الواتساب.";
        return RedirectToAction(nameof(ProfileContact));
    }

    private async Task<PortalProfileEditViewModel> BuildProfileViewDataAsync(
        Student student,
        PortalProfile profile,
        PortalProfileEditViewModel? edit = null,
        PortalPasswordChangeViewModel? passwordModel = null,
        CancellationToken ct = default)
    {
        var hasValidCertificate = await HasValidCertificateAsync(student.StudentId, ct);
        var pendingKinds = await _db.StudentProfileChangeRequests.AsNoTracking()
            .Where(r => r.StudentId == student.StudentId &&
                        r.Status == StudentProfileChangeRequestStatuses.Pending)
            .Select(r => r.Kind)
            .ToListAsync(ct);

        edit ??= new PortalProfileEditViewModel
        {
            FullNameArabic = student.FullNameArabic ?? student.FullName,
            FullNameEnglish = student.FullNameEnglish ?? string.Empty,
            Gender = student.Gender,
            UniversityId = student.UniversityId,
            CollegeId = student.CollegeId,
            AcademicSpecializationId = student.AcademicSpecializationId,
            AcademicLevel = student.AcademicLevel
        };

        edit.HasValidCertificate = hasValidCertificate;
        edit.HasPendingNameRequest = pendingKinds.Contains(StudentProfileChangeRequestKinds.Name);
        edit.HasPendingPhoneRequest = pendingKinds.Contains(StudentProfileChangeRequestKinds.Phone);
        edit.NameEditAllowed = !hasValidCertificate ||
            string.IsNullOrWhiteSpace(student.FullNameArabic) ||
            string.IsNullOrWhiteSpace(student.FullNameEnglish);
        edit.NameEditRequiresApproval = !edit.NameEditAllowed;

        edit.Universities = await _db.Universities.AsNoTracking()
            .Where(u => u.IsActive)
            .OrderBy(u => u.UniversityName)
            .Select(u => new AcademicOption(u.UniversityId, u.UniversityName))
            .ToListAsync(ct);
        edit.Colleges = await _db.Colleges.AsNoTracking()
            .Where(c => c.IsActive)
            .OrderBy(c => c.CollegeName)
            .Select(c => new AcademicOption(c.CollegeId, c.CollegeName, c.UniversityId))
            .ToListAsync(ct);
        edit.Specializations = await _db.AcademicSpecializations.AsNoTracking()
            .Where(s => s.IsActive)
            .OrderBy(s => s.SpecializationName)
            .Select(s => new AcademicOption(s.AcademicSpecializationId, s.SpecializationName, s.CollegeId))
            .ToListAsync(ct);
        edit.Levels = await _db.AcademicLevelOptions.AsNoTracking()
            .Where(l => l.IsActive)
            .OrderBy(l => l.SortOrder)
            .ThenBy(l => l.LevelName)
            .Select(l => new AcademicOption(
                l.AcademicLevelOptionId, l.LevelName, l.AcademicSpecializationId))
            .ToListAsync(ct);

        ViewData["ProfileEditModel"] = edit;
        ViewData["EmailVerification"] = new PortalEmailVerificationViewModel
        {
            IsVerified = profile.EmailVerified,
            PendingEmail = TempData.Peek(EmailPendingKey) as string,
            Token = TempData.Peek(EmailOtpTokenKey) as string,
            MaskedDestination = TempData.Peek(EmailOtpMaskKey) as string,
            ChannelLabel = TempData.Peek(EmailOtpChannelKey) as string
        };
        ViewData["PhoneChange"] = new PortalPhoneChangeViewModel
        {
            NewPhone = TempData.Peek(PhonePendingKey) as string,
            Token = TempData.Peek(PhoneOtpTokenKey) as string,
            MaskedDestination = TempData.Peek(PhoneOtpMaskKey) as string,
            ChannelLabel = TempData.Peek(PhoneOtpChannelKey) as string,
            HasPendingAdminRequest = edit.HasPendingPhoneRequest
        };

        // Kept for the previous profile markup while the new one rolls out.
        ViewData["EmailModel"] = new PortalEmailViewModel { Email = profile.Email ?? string.Empty };
        ViewData["PasswordOtp"] = new PortalPasswordOtpViewModel
        {
            Token = passwordModel?.Token ?? TempData.Peek(PasswordOtpTokenKey) as string,
            MaskedDestination = TempData.Peek(PasswordOtpMaskKey) as string,
            ChannelLabel = TempData.Peek(PasswordOtpChannelKey) as string
        };
        ViewData["PasswordModel"] = passwordModel ?? new PortalPasswordChangeViewModel();

        return edit;
    }

    private Task<bool> HasValidCertificateAsync(int studentId, CancellationToken ct) =>
        _db.Certificates.AsNoTracking().AnyAsync(c =>
            c.Registration != null &&
            c.Registration.StudentId == studentId, ct);

    private static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private async Task<IActionResult> SignOutAndRedirectAsync()
    {
        await HttpContext.SignOutAsync(StudentAuth.Scheme);
        // Rejected or expired sessions must not leave the offline snapshot or cached portal pages
        // behind on a shared device.
        Response.Headers["Clear-Site-Data"] = "\"cache\", \"storage\"";
        return RedirectToAction("Login", "StudentAuth");
    }
}
