using ECert.Data;
using ECert.Models;
using ECert.Models.ViewModels;
using ECert.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace ECert.Controllers;

public class RegistrationController : Controller
{
    /// <summary>Registrations are always recorded against this country (Yemen).</summary>
    private const string DefaultCountryCode = "+967";

    private readonly ECertDbContext _db;
    private readonly TurnstileService _turnstile;
    private readonly EnrollmentWorkflowService _workflow;
    private readonly BatchCapacityService _capacity;
    private readonly StudentPortalService _portal;
    private readonly StudentEnrollmentStatusService _enrollmentStatus;
    private readonly NotificationService _notifications;
    private readonly IStudentMessageSender _studentMessages;
    private readonly GuestApplicationService _guestApplications;
    private readonly GuestApplicationOtpService _guestOtp;
    private readonly ILogger<RegistrationController> _logger;

    public RegistrationController(ECertDbContext db, TurnstileService turnstile,
        EnrollmentWorkflowService workflow, BatchCapacityService capacity,
        StudentPortalService portal, StudentEnrollmentStatusService enrollmentStatus,
        NotificationService notifications, IStudentMessageSender studentMessages,
        GuestApplicationService guestApplications, GuestApplicationOtpService guestOtp,
        ILogger<RegistrationController> logger)
    {
        _db = db;
        _turnstile = turnstile;
        _workflow = workflow;
        _capacity = capacity;
        _portal = portal;
        _enrollmentStatus = enrollmentStatus;
        _notifications = notifications;
        _studentMessages = studentMessages;
        _guestApplications = guestApplications;
        _guestOtp = guestOtp;
        _logger = logger;
    }

    [HttpGet]
    public async Task<IActionResult> Register(int courseId, int? batchId)
    {
        var course = await _db.Courses
            .FirstOrDefaultAsync(c => c.CourseId == courseId && !c.IsDeleted &&
                                      c.Status == CourseStatuses.Published);
        if (course == null) return NotFound();

        var batch = await ResolveOpenBatchAsync(courseId, batchId);
        if (batch == null)
        {
            TempData["Error"] = "التسجيل غير متاح لهذه الدورة حالياً.";
            return RedirectToAction("Details", "PublicCourses", new { id = courseId });
        }

        var hasSeat = await _capacity.HasCapacityAsync(batch.BatchId);
        var occupied = await _capacity.OccupiedSeatsAsync(batch.BatchId);

        var vm = new PublicRegistrationViewModel
        {
            CourseId = courseId,
            CourseName = course.CourseNameArabic,
            CourseNameEnglish = course.CourseNameEnglish,
            CourseNameArabic = course.CourseNameArabic,
            BatchId = batch.BatchId,
            BatchCode = batch.BatchCode,
            BatchName = batch.Name,
            BatchStartDate = batch.StartDate,
            BatchEndDate = batch.EndDate,
            SeatsRemaining = batch.Capacity > 0 ? Math.Max(0, batch.Capacity - occupied) : null,
            WaitlistOnly = !hasSeat,
            IncludeAcademicDetails = course.RequiresAcademicDetails
        };
        PopulateFeeOptions(vm, course, batch);

        // Guests can always register; a signed-in portal student simply gets the form pre-filled.
        var portalStudent = await LoadPortalStudentAsync();
        ViewBag.IsStudentAuthenticated = portalStudent != null;
        if (portalStudent != null)
        {
            var existingEnrollment = await _enrollmentStatus.FindActiveAsync(portalStudent.StudentId, batch.BatchId);
            if (existingEnrollment is not null)
            {
                return View("AlreadyRegistered", new RegistrationBlockedViewModel
                {
                    CourseId = course.CourseId,
                    CourseName = course.CourseNameArabic ?? course.CourseName,
                    BatchCode = batch.BatchCode,
                    Enrollment = existingEnrollment
                });
            }

            ApplyPortalStudentPrefill(vm, portalStudent, course);
            await PopulateAcademicDisplayNamesAsync(vm);
        }

        await PopulateRegistrationFormAsync(course);
        return View(vm);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("public-registration")]
    public async Task<IActionResult> Register(PublicRegistrationViewModel model)
    {
        var course = await _db.Courses
            .FirstOrDefaultAsync(c => c.CourseId == model.CourseId && !c.IsDeleted &&
                                      c.Status == CourseStatuses.Published);
        if (course == null) return NotFound();

        var batch = await ResolveOpenBatchAsync(course.CourseId, model.BatchId);
        if (batch == null)
        {
            var message = model.BatchId.HasValue
                ? "الدفعة المختارة لم تعد متاحة للتسجيل: أُغلق التسجيل أو انتهت النافذة الزمنية أو اكتمل العدد. اختر دفعة أخرى إن توفرت."
                : "لا توجد دفعة مفتوحة للتسجيل في هذه الدورة حالياً.";
            ModelState.AddModelError(nameof(model.BatchId), message);
            return await ReturnFormAsync(model, course);
        }

        model.BatchId = batch.BatchId;
        model.BatchCode = batch.BatchCode;
        model.BatchName = batch.Name;
        model.BatchStartDate = batch.StartDate;
        model.BatchEndDate = batch.EndDate;

        if (!string.IsNullOrWhiteSpace(model.WebsiteUrl))
        {
            // Silently accept the request without persisting bot submissions.
            return View("Success");
        }

        if (!await _turnstile.VerifyRequestAsync(HttpContext))
        {
            ModelState.AddModelError(string.Empty, "تعذر التحقق من أنك مستخدم حقيقي. أعد المحاولة بعد اكتمال التحقق.");
            return await ReturnFormAsync(model, course);
        }

        if (model.Gender is not ("Male" or "Female"))
            ModelState.AddModelError(nameof(model.Gender), "اختر الجنس من القائمة.");
        if (!ModelState.IsValid)
            return await ReturnFormAsync(model, course);

        var country = await _db.PhoneCountries.FirstOrDefaultAsync(c => c.CountryCode == DefaultCountryCode && c.IsActive);
        if (country == null)
        {
            ModelState.AddModelError(string.Empty, "تعذر تحديد الدولة الافتراضية. تواصل مع الدعم.");
            return await ReturnFormAsync(model, course);
        }

        var phone = model.Phone.Trim();
        if (phone.StartsWith("0")) phone = phone[1..];
        if (phone.Length < country.MinPhoneLength || phone.Length > country.MaxPhoneLength)
        {
            ModelState.AddModelError(nameof(model.Phone), $"رقم الهاتف يجب أن يكون بين {country.MinPhoneLength} و {country.MaxPhoneLength} أرقام.");
            return await ReturnFormAsync(model, course);
        }
        if (!phone.All(char.IsDigit))
        {
            ModelState.AddModelError(nameof(model.Phone), "رقم الهاتف يجب أن يحتوي على أرقام فقط.");
            return await ReturnFormAsync(model, course);
        }
        if (!string.IsNullOrEmpty(country.Prefixes))
        {
            var allowedPrefixes = country.Prefixes.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (allowedPrefixes.Length > 0 && !allowedPrefixes.Any(p => phone.StartsWith(p)))
            {
                ModelState.AddModelError(nameof(model.Phone), $"رقم الهاتف يجب أن يبدأ بأحد البادئات: {string.Join(", ", allowedPrefixes)}.");
                return await ReturnFormAsync(model, course);
            }
        }

        var normalizedPhone = $"{country.CountryCode}{phone}";

        var hasAnyAcademicValue = model.UniversityId.HasValue || model.CollegeId.HasValue ||
                                  model.AcademicSpecializationId.HasValue || !string.IsNullOrWhiteSpace(model.AcademicLevel);
        var needsAcademicDetails = course.RequiresAcademicDetails || model.IncludeAcademicDetails || hasAnyAcademicValue;
        AcademicSelection? academic = null;
        if (needsAcademicDetails)
        {
            academic = await ValidateAcademicSelectionAsync(model);
            if (academic == null) return await ReturnFormAsync(model, course);
        }

        var portalStudentId = await CurrentPortalStudentIdAsync();
        if (portalStudentId is null)
            return await StartGuestVerificationAsync(model, course, batch, normalizedPhone, academic);

        // Signed-in portal student: keep the direct submission path. The student already owns the
        // identity, so there is nothing to resolve.
        var existingStudent = await FindExistingStudentAsync(normalizedPhone, model.Email);
        // Reuse the existing identity's phone so the directory finds it and ApplyProfile only fills
        // blanks; the public form never rewrites a stored phone (SEC-01).
        var submissionPhone = PhoneNumbers.Normalize(existingStudent?.Phone) ?? normalizedPhone;

        Application application;
        try
        {
            application = await _workflow.SubmitAsync(new ApplicationSubmission
            {
                BatchId = batch.BatchId,
                Source = ApplicationSources.Public,
                CertificateFeeSelected = model.WantsCertificate && batch.CertificateFee != null,
                Profile = new StudentProfile
                {
                    FullNameArabic = model.FullNameArabic!.Trim(),
                    FullNameEnglish = model.FullNameEnglish!.Trim(),
                    Gender = model.Gender,
                    Phone = submissionPhone,
                    Email = string.IsNullOrWhiteSpace(model.Email) ? null : model.Email.Trim().ToLowerInvariant(),
                    UniversityId = academic?.University.UniversityId,
                    CollegeId = academic?.College.CollegeId,
                    AcademicSpecializationId = academic?.Specialization.AcademicSpecializationId,
                    AcademicLevel = academic?.AcademicLevel,
                    UniversityNameSnapshot = academic?.University.UniversityName,
                    CollegeNameSnapshot = academic?.College.CollegeName,
                    SpecializationNameSnapshot = academic?.Specialization.SpecializationName
                }
            });
        }
        catch (InvalidOperationException ex)
        {
            ModelState.AddModelError(string.Empty, ex.Message);
            return await ReturnFormAsync(model, course);
        }

        await SendExistingAccountSecurityAlertAsync(application, existingStudent, portalStudentId, course, batch);

        ViewBag.RequestNumber = application.ApplicationNumber;
        ViewBag.FullName = model.FullNameArabic;
        ViewBag.FullNameArabic = model.FullNameArabic;
        ViewBag.FullNameEnglish = model.FullNameEnglish;
        ViewBag.CourseName = course.CourseNameArabic;
        ViewBag.CourseNameEnglish = course.CourseNameEnglish;
        ViewBag.CourseNameArabic = course.CourseNameArabic;
        ViewBag.BatchCode = batch.BatchCode;
        ViewBag.BatchStartDate = batch.StartDate;
        ViewBag.Waitlisted = application.Stage == ApplicationStages.Waitlisted;
        ViewBag.UsedExistingProfile = application.ReusedExistingStudent;
        ViewBag.PortalProfileUrl = "/portal/profile";
        ViewBag.PortalLoginUrl = "/portal/login";
        return View("Success");
    }

    /// <summary>
    /// Anonymous visitor: validate, then send an application-scoped phone code. No student lookup
    /// happens here, so the response is identical whether or not the phone belongs to an account.
    /// </summary>
    private async Task<IActionResult> StartGuestVerificationAsync(
        PublicRegistrationViewModel model, Course course, CourseBatch batch,
        string normalizedPhone, AcademicSelection? academic)
    {
        var draft = new GuestApplicationDraft(
            course.CourseId,
            batch.BatchId,
            model.FullNameArabic!.Trim(),
            model.FullNameEnglish!.Trim(),
            model.Gender,
            normalizedPhone,
            string.IsNullOrWhiteSpace(model.Email) ? null : model.Email.Trim().ToLowerInvariant(),
            academic?.University.UniversityId,
            academic?.College.CollegeId,
            academic?.Specialization.AcademicSpecializationId,
            academic?.AcademicLevel,
            academic?.University.UniversityName,
            academic?.College.CollegeName,
            academic?.Specialization.SpecializationName,
            model.WantsCertificate && course.CertificateFee != null,
            model.IncludeAcademicDetails);

        var ticket = await _guestOtp.IssueAsync(
            normalizedPhone,
            ApplicationPhoneVerification.PurposeSubmit,
            null,
            ClientAddressResolver.Resolve(HttpContext),
            HttpContext.RequestAborted);

        if (!ticket.Sent)
        {
            ModelState.AddModelError(string.Empty, ticket.Error ?? "تعذر إرسال رمز التحقق.");
            return await ReturnFormAsync(model, course);
        }

        return View("VerifyPhone", new GuestVerifyViewModel
        {
            DraftToken = _guestApplications.ProtectDraft(draft),
            OtpToken = ticket.Token,
            MaskedPhone = ticket.MaskedDestination,
            FullNameArabic = draft.FullNameArabic,
            CourseName = course.CourseNameArabic ?? course.CourseName,
            BatchCode = batch.BatchCode
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("guest-application-otp")]
    public async Task<IActionResult> VerifyPhone(string draftToken, string otpToken, string code)
    {
        var draft = _guestApplications.UnprotectDraft(draftToken);
        if (draft is null)
            return View("ManageUnavailable", new GuestManageUnavailableViewModel
            {
                Message = "انتهت صلاحية النموذج. أعد تعبئة طلب التسجيل."
            });

        var verification = await _guestOtp.VerifyAsync(otpToken, code, HttpContext.RequestAborted);
        if (!verification.Ok ||
            verification.Purpose != ApplicationPhoneVerification.PurposeSubmit ||
            !string.Equals(verification.Destination, draft.Phone, StringComparison.Ordinal))
        {
            return View("VerifyPhone", new GuestVerifyViewModel
            {
                DraftToken = draftToken,
                OtpToken = otpToken,
                MaskedPhone = GuestApplicationOtpService.Mask(draft.Phone),
                FullNameArabic = draft.FullNameArabic,
                Error = verification.Error ?? "الرمز غير صحيح أو انتهت صلاحيته."
            });
        }

        var batch = await _db.CourseBatches.AsNoTracking()
            .Include(b => b.Fees)
            .FirstOrDefaultAsync(b => b.BatchId == draft.BatchId);
        var course = await _db.Courses.AsNoTracking()
            .FirstOrDefaultAsync(c => c.CourseId == draft.CourseId);
        if (batch is null || course is null)
            return View("ManageUnavailable", new GuestManageUnavailableViewModel
            {
                Message = "لم تعد الدورة أو الدفعة متاحة. ابدأ طلباً جديداً."
            });

        var certificateFee = batch.Fees.FirstOrDefault(f =>
            f.IsActive && CourseFeeTypes.IsCertificate(f.FeeType));

        return View("Review", new GuestReviewViewModel
        {
            DraftToken = draftToken,
            OtpToken = otpToken,
            Draft = draft,
            CourseName = course.CourseNameArabic ?? course.CourseName,
            CourseNameEnglish = course.CourseNameEnglish,
            BatchCode = batch.BatchCode,
            BatchName = batch.Name,
            BatchStartDate = batch.StartDate,
            BasePrice = batch.FinalPrice,
            CertificateFeeName = certificateFee?.Name,
            CertificateFeeAmount = certificateFee?.Amount
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("guest-application-otp")]
    public async Task<IActionResult> ResendGuestOtp(string draftToken)
    {
        var draft = _guestApplications.UnprotectDraft(draftToken);
        if (draft is null)
            return View("ManageUnavailable", new GuestManageUnavailableViewModel
            {
                Message = "انتهت صلاحية النموذج. أعد تعبئة طلب التسجيل."
            });

        var ticket = await _guestOtp.IssueAsync(
            draft.Phone,
            ApplicationPhoneVerification.PurposeSubmit,
            null,
            ClientAddressResolver.Resolve(HttpContext),
            HttpContext.RequestAborted);

        return View("VerifyPhone", new GuestVerifyViewModel
        {
            DraftToken = draftToken,
            OtpToken = ticket.Token,
            MaskedPhone = GuestApplicationOtpService.Mask(draft.Phone),
            FullNameArabic = draft.FullNameArabic,
            Error = ticket.Sent ? null : ticket.Error
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("guest-application-otp")]
    public async Task<IActionResult> SubmitGuest(string draftToken, string otpToken)
    {
        var draft = _guestApplications.UnprotectDraft(draftToken);
        if (draft is null)
            return View("ManageUnavailable", new GuestManageUnavailableViewModel
            {
                Message = "انتهت صلاحية النموذج. أعد تعبئة طلب التسجيل."
            });

        var read = _guestOtp.ReadToken(otpToken);
        if (read is null || read.Value.Purpose != ApplicationPhoneVerification.PurposeSubmit)
            return View("ManageUnavailable", new GuestManageUnavailableViewModel
            {
                Message = "انتهت صلاحية التحقق من رقم الهاتف. ابدأ طلباً جديداً."
            });

        var result = await _guestApplications.SubmitAsync(
            draft, read.Value.VerificationId, ClientAddressResolver.Resolve(HttpContext),
            HttpContext.RequestAborted);

        if (result.Application is null || result.AccessToken is null)
        {
            return View("ManageUnavailable", new GuestManageUnavailableViewModel
            {
                Message = result.Error ?? "تعذر إتمام الطلب. أعد المحاولة."
            });
        }

        var application = result.Application;
        return View("GuestSuccess", new GuestSuccessViewModel
        {
            ApplicationNumber = application.ApplicationNumber,
            Stage = ApplicationStages.Label(application.Stage),
            FullNameArabic = application.SubmittedFullNameArabic,
            CourseName = application.Course?.CourseNameArabic ?? application.Course?.CourseName,
            BatchCode = application.Batch?.BatchCode,
            ManageUrl = Url.Action(nameof(Manage), new { token = result.AccessToken }) ?? string.Empty,
            Waitlisted = application.Stage == ApplicationStages.Waitlisted
        });
    }

    [HttpGet]
    public async Task<IActionResult> Manage(string token)
    {
        var access = await _guestApplications.CheckAccessAsync(token, HttpContext.RequestAborted);
        return access.Status switch
        {
            GuestAccessStatus.Ok => View("ManageVerify", BuildManageVerify(access, token)),
            GuestAccessStatus.ReviewStarted => View("ManageUnavailable", new GuestManageUnavailableViewModel
            {
                ReviewStarted = true,
                Message = "بدأ فريق المركز مراجعة هذا الطلب، لذا لم يعد رابط التعديل أو الإلغاء صالحاً. تواصل مع المركز إن كنت بحاجة إلى تغيير بياناتك."
            }),
            _ => View("ManageUnavailable", new GuestManageUnavailableViewModel
            {
                Message = "رابط الطلب غير صالح أو منتهي الصلاحية."
            })
        };
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("guest-application-otp")]
    public async Task<IActionResult> SendManageOtp(string token)
    {
        var access = await _guestApplications.CheckAccessAsync(token, HttpContext.RequestAborted);
        if (access.Status != GuestAccessStatus.Ok || access.Application is null)
            return await Manage(token);

        var phone = access.Application.SubmittedPhone ?? string.Empty;
        var ticket = await _guestOtp.IssueAsync(
            phone,
            ApplicationPhoneVerification.PurposeManage,
            access.Application.ApplicationId,
            ClientAddressResolver.Resolve(HttpContext),
            HttpContext.RequestAborted);

        var model = BuildManageVerify(access, token);
        if (!ticket.Sent)
        {
            model.Error = ticket.Error ?? "تعذر إرسال رمز التحقق.";
            return View("ManageVerify", model);
        }

        model.OtpToken = ticket.Token;
        model.MaskedPhone = ticket.MaskedDestination;
        return View("ManageVerify", model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("guest-application-otp")]
    public async Task<IActionResult> VerifyManageOtp(string token, string otpToken, string code)
    {
        var access = await _guestApplications.CheckAccessAsync(token, HttpContext.RequestAborted);
        if (access.Status != GuestAccessStatus.Ok || access.Application is null)
            return await Manage(token);

        var verification = await _guestOtp.VerifyAsync(otpToken, code, HttpContext.RequestAborted);
        if (!verification.Ok ||
            verification.Purpose != ApplicationPhoneVerification.PurposeManage ||
            verification.VerificationId is null ||
            !string.Equals(verification.Destination, access.Application.SubmittedPhone, StringComparison.Ordinal))
        {
            var failed = BuildManageVerify(access, token);
            failed.OtpToken = otpToken;
            failed.Error = verification.Error ?? "الرمز غير صحيح أو انتهت صلاحيته.";
            return View("ManageVerify", failed);
        }

        var application = access.Application;
        var batch = await _db.CourseBatches.AsNoTracking()
            .Include(b => b.Fees)
            .FirstOrDefaultAsync(b => b.BatchId == application.BatchId);
        var certificateFee = batch?.Fees.FirstOrDefault(f =>
            f.IsActive && CourseFeeTypes.IsCertificate(f.FeeType));

        return View("Manage", new GuestManageViewModel
        {
            Token = token,
            OtpToken = otpToken,
            ApplicationNumber = application.ApplicationNumber,
            CourseName = application.Course?.CourseNameArabic ?? application.Course?.CourseName,
            BatchCode = application.Batch?.BatchCode,
            Phone = application.SubmittedPhone ?? string.Empty,
            UniversityName = application.SubmittedUniversityName,
            CollegeName = application.SubmittedCollegeName,
            SpecializationName = application.SubmittedSpecializationName,
            AcademicLevel = application.SubmittedAcademicLevel,
            WantsCertificate = application.Fees.Any(f => f.IsOptional && f.IsSelected &&
                                                          CourseFeeTypes.IsCertificate(f.FeeType)),
            CertificateFeeName = certificateFee?.Name,
            CertificateFeeAmount = certificateFee?.Amount,
            Form = new GuestEditFormModel
            {
                FullNameArabic = application.SubmittedFullNameArabic,
                FullNameEnglish = application.SubmittedFullNameEnglish,
                Email = application.SubmittedEmail,
                Gender = application.SubmittedGender,
                WantsCertificate = application.Fees.Any(f => f.IsOptional && f.IsSelected &&
                                                              CourseFeeTypes.IsCertificate(f.FeeType))
            }
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("guest-application-otp")]
    public async Task<IActionResult> UpdateGuest(string token, string otpToken, GuestEditFormModel form)
    {
        if (form.Gender is not ("Male" or "Female"))
            ModelState.AddModelError(nameof(form.Gender), "اختر الجنس من القائمة.");
        if (!ModelState.IsValid)
            return await RebuildManageAsync(token, otpToken, form, "تحقق من البيانات المدخلة.");

        var access = await _guestApplications.CheckAccessAsync(token, HttpContext.RequestAborted);
        if (access.Status != GuestAccessStatus.Ok || access.Application is null)
            return await Manage(token);

        var read = _guestOtp.ReadToken(otpToken);
        if (read is null || read.Value.Purpose != ApplicationPhoneVerification.PurposeManage)
            return await RebuildManageAsync(token, otpToken, form, "انتهت صلاحية التحقق. أعد إرسال الرمز.");

        var application = access.Application;
        var draft = GuestApplicationService.DraftFrom(application) with
        {
            FullNameArabic = form.FullNameArabic!.Trim(),
            FullNameEnglish = form.FullNameEnglish!.Trim(),
            Email = string.IsNullOrWhiteSpace(form.Email) ? null : form.Email.Trim().ToLowerInvariant(),
            Gender = form.Gender,
            WantsCertificate = form.WantsCertificate
        };

        var result = await _guestApplications.UpdateAsync(
            access, draft, read.Value.VerificationId, ClientAddressResolver.Resolve(HttpContext),
            HttpContext.RequestAborted);

        if (!result.Ok)
            return await RebuildManageAsync(token, otpToken, form, result.Error ?? "تعذر حفظ التعديل.");

        return View("ManageResult", new GuestManageResultViewModel
        {
            Success = true,
            ApplicationNumber = application.ApplicationNumber,
            Message = "تم حفظ تعديلاتك على الطلب. يمكنك العودة للرابط لاحقاً قبل بدء المراجعة."
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("guest-application-otp")]
    public async Task<IActionResult> CancelGuest(string token, string otpToken, string? reason)
    {
        var access = await _guestApplications.CheckAccessAsync(token, HttpContext.RequestAborted);
        if (access.Status != GuestAccessStatus.Ok || access.Application is null)
            return await Manage(token);

        var read = _guestOtp.ReadToken(otpToken);
        if (read is null || read.Value.Purpose != ApplicationPhoneVerification.PurposeManage)
            return await RebuildManageAsync(token, otpToken, new GuestEditFormModel(), "انتهت صلاحية التحقق. أعد إرسال الرمز.");

        var application = access.Application;
        var result = await _guestApplications.CancelAsync(
            access, read.Value.VerificationId, reason, ClientAddressResolver.Resolve(HttpContext),
            HttpContext.RequestAborted);

        if (!result.Ok)
            return await RebuildManageAsync(token, otpToken, new GuestEditFormModel(), result.Error ?? "تعذر إلغاء الطلب.");

        return View("ManageResult", new GuestManageResultViewModel
        {
            Success = true,
            ApplicationNumber = application.ApplicationNumber,
            Message = "تم إلغاء طلبك. يمكنك تقديم طلب جديد في أي وقت."
        });
    }

    private GuestManageVerifyViewModel BuildManageVerify(GuestAccessCheck access, string token) => new()
    {
        Token = token,
        ApplicationNumber = access.Application?.ApplicationNumber,
        CourseName = access.Application?.Course?.CourseNameArabic ?? access.Application?.Course?.CourseName,
        BatchCode = access.Application?.Batch?.BatchCode,
        MaskedPhone = GuestApplicationOtpService.Mask(access.Application?.SubmittedPhone ?? string.Empty)
    };

    private async Task<IActionResult> RebuildManageAsync(
        string token, string otpToken, GuestEditFormModel form, string error)
    {
        var access = await _guestApplications.CheckAccessAsync(token, HttpContext.RequestAborted);
        if (access.Status != GuestAccessStatus.Ok || access.Application is null)
            return await Manage(token);

        var application = access.Application;
        return View("Manage", new GuestManageViewModel
        {
            Token = token,
            OtpToken = otpToken,
            ApplicationNumber = application.ApplicationNumber,
            CourseName = application.Course?.CourseNameArabic ?? application.Course?.CourseName,
            BatchCode = application.Batch?.BatchCode,
            Phone = application.SubmittedPhone ?? string.Empty,
            UniversityName = application.SubmittedUniversityName,
            CollegeName = application.SubmittedCollegeName,
            SpecializationName = application.SubmittedSpecializationName,
            AcademicLevel = application.SubmittedAcademicLevel,
            Form = form,
            Error = error
        });
    }

    /// <summary>
    /// The batch an applicant lands on: the one they picked, or the next open intake of the course.
    /// A full intake still resolves (so the form can offer the waitlist) but a closed one does not.
    /// </summary>
    private async Task<CourseBatch?> ResolveOpenBatchAsync(int courseId, int? batchId)
    {
        if (batchId.HasValue)
        {
            var chosen = await _db.CourseBatches
                .Include(b => b.Fees)
                .FirstOrDefaultAsync(b => b.BatchId == batchId.Value &&
                                          b.CourseId == courseId &&
                                          (b.Status == BatchStatuses.Published || b.Status == BatchStatuses.Open));

            return chosen is { } batch && batch.IsAcceptingApplications ? batch : null;
        }

        var candidates = await _db.CourseBatches
            .Include(b => b.Fees)
            .Where(b => b.CourseId == courseId &&
                        (b.Status == BatchStatuses.Open || b.Status == BatchStatuses.Published))
            .OrderBy(b => b.StartDate ?? DateTime.MaxValue)
            .ThenBy(b => b.BatchId)
            .ToListAsync();

        foreach (var candidate in candidates.Where(c => c.IsAcceptingApplications))
        {
            if (await _capacity.HasCapacityAsync(candidate.BatchId))
                return candidate;
        }

        return candidates.FirstOrDefault(c => c.IsAcceptingApplications);
    }

    private async Task<AcademicSelection?> ValidateAcademicSelectionAsync(PublicRegistrationViewModel model)
    {
        if (!model.UniversityId.HasValue)
            ModelState.AddModelError(nameof(model.UniversityId), "اختر الجامعة من القائمة.");
        if (!model.CollegeId.HasValue)
            ModelState.AddModelError(nameof(model.CollegeId), "اختر الكلية من القائمة.");
        if (!model.AcademicSpecializationId.HasValue)
            ModelState.AddModelError(nameof(model.AcademicSpecializationId), "اختر التخصص من القائمة.");

        var level = model.AcademicLevel?.Trim();
        if (string.IsNullOrEmpty(level))
            ModelState.AddModelError(nameof(model.AcademicLevel), "اختر المستوى الدراسي من القائمة.");

        if (!ModelState.IsValid || !model.UniversityId.HasValue || !model.CollegeId.HasValue || !model.AcademicSpecializationId.HasValue)
            return null;

        var university = await _db.Universities.SingleOrDefaultAsync(u => u.UniversityId == model.UniversityId && u.IsActive);
        if (university == null)
        {
            ModelState.AddModelError(nameof(model.UniversityId), "الجامعة المختارة غير متاحة.");
            return null;
        }

        var college = await _db.Colleges.Include(c => c.University)
            .SingleOrDefaultAsync(c => c.CollegeId == model.CollegeId && c.UniversityId == university.UniversityId && c.IsActive && c.University!.IsActive);
        if (college == null)
        {
            ModelState.AddModelError(nameof(model.CollegeId), "الكلية المختارة لا تنتمي إلى الجامعة أو غير متاحة.");
            return null;
        }

        var specialization = await _db.AcademicSpecializations.Include(s => s.College).ThenInclude(c => c!.University)
            .SingleOrDefaultAsync(s => s.AcademicSpecializationId == model.AcademicSpecializationId && s.CollegeId == college.CollegeId && s.IsActive && s.College!.IsActive && s.College.University!.IsActive);
        if (specialization == null)
        {
            ModelState.AddModelError(nameof(model.AcademicSpecializationId), "التخصص المختار لا ينتمي إلى الكلية أو غير متاح.");
            return null;
        }

        var levelIsValid = await _db.AcademicLevelOptions.AnyAsync(l => l.AcademicSpecializationId == specialization.AcademicSpecializationId && l.LevelName == level && l.IsActive);
        if (!levelIsValid)
        {
            ModelState.AddModelError(nameof(model.AcademicLevel), "المستوى المختار غير متاح لهذا التخصص.");
            return null;
        }

        return new AcademicSelection(university, college, specialization, level!);
    }

    private async Task<IActionResult> ReturnFormAsync(PublicRegistrationViewModel model, Course course)
    {
        model.CourseName = course.CourseNameArabic;
        model.CourseNameEnglish = course.CourseNameEnglish;
        model.CourseNameArabic = course.CourseNameArabic;
        model.IncludeAcademicDetails = course.RequiresAcademicDetails || model.IncludeAcademicDetails;
        var batch = model.BatchId.HasValue
            ? await _db.CourseBatches.AsNoTracking()
                .Include(b => b.Fees)
                .FirstOrDefaultAsync(b => b.BatchId == model.BatchId.Value)
            : null;
        PopulateFeeOptions(model, course, batch);
        await PopulateAcademicDisplayNamesAsync(model);
        await PopulateRegistrationFormAsync(course);
        ViewBag.IsStudentAuthenticated = await CurrentPortalStudentIdAsync() is not null;
        return View(model);
    }

    /// <summary>
    /// Rebuilds the certificate-fee option from the database for display. The submitted amount is
    /// never used: only the opt-in flag is read, and the amount comes from the course definition.
    /// </summary>
    private static void PopulateFeeOptions(PublicRegistrationViewModel model, Course course, CourseBatch? batch)
    {
        model.BasePrice = batch?.FinalPrice ?? 0m;
        model.CertificateFee = batch?.CertificateFee;
    }

    private async Task PopulateRegistrationFormAsync(Course course)
    {
        var country = await _db.PhoneCountries.AsNoTracking()
            .FirstOrDefaultAsync(c => c.CountryCode == DefaultCountryCode && c.IsActive);
        ViewBag.CountryCode = country?.CountryCode ?? DefaultCountryCode;
        ViewBag.MinPhoneLength = country?.MinPhoneLength ?? 9;
        ViewBag.MaxPhoneLength = country?.MaxPhoneLength ?? 9;
        ViewBag.PhonePrefixes = country?.Prefixes ?? string.Empty;
        ViewBag.RequiresAcademicDetails = course.RequiresAcademicDetails;
        ViewBag.TurnstileSiteKey = _turnstile.SiteKey;
    }

    private async Task PopulateAcademicDisplayNamesAsync(PublicRegistrationViewModel model)
    {
        if (model.UniversityId.HasValue)
            model.UniversityName = await _db.Universities.Where(u => u.UniversityId == model.UniversityId).Select(u => u.UniversityName).FirstOrDefaultAsync();
        if (model.CollegeId.HasValue)
            model.CollegeName = await _db.Colleges.Where(c => c.CollegeId == model.CollegeId).Select(c => c.CollegeName).FirstOrDefaultAsync();
        if (model.AcademicSpecializationId.HasValue)
            model.SpecializationName = await _db.AcademicSpecializations.Where(s => s.AcademicSpecializationId == model.AcademicSpecializationId).Select(s => s.SpecializationName).FirstOrDefaultAsync();
    }

    private async Task<int?> CurrentPortalStudentIdAsync()
    {
        var auth = await HttpContext.AuthenticateAsync(StudentAuth.Scheme);
        return auth.Succeeded ? auth.Principal?.StudentId() : null;
    }

    private async Task<Student?> LoadPortalStudentAsync()
    {
        var studentId = await CurrentPortalStudentIdAsync();
        return studentId is null ? null : await _portal.FindStudentAsync(studentId.Value);
    }

    /// <summary>
    /// Copies the signed-in student's identity onto the public form. The phone is converted back to
    /// the local digits the form collects; the stored E.164 value is never sent to the browser.
    /// </summary>
    private static void ApplyPortalStudentPrefill(PublicRegistrationViewModel vm, Student student, Course course)
    {
        vm.FullNameArabic = FirstNonEmpty(student.FullNameArabic, student.FullName, student.FullNameEnglish);
        vm.FullNameEnglish = student.FullNameEnglish;
        vm.Phone = ToLocalPhoneDigits(student.Phone);
        vm.Email = student.Email;
        vm.Gender = student.Gender;
        vm.UniversityId = student.UniversityId;
        vm.CollegeId = student.CollegeId;
        vm.AcademicSpecializationId = student.AcademicSpecializationId;
        vm.AcademicLevel = student.AcademicLevel;

        var hasAcademicValue = student.UniversityId.HasValue || student.CollegeId.HasValue ||
                               student.AcademicSpecializationId.HasValue ||
                               !string.IsNullOrWhiteSpace(student.AcademicLevel);
        vm.IncludeAcademicDetails = course.RequiresAcademicDetails || hasAcademicValue;
    }

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

    private static string ToLocalPhoneDigits(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored)) return string.Empty;

        var value = stored.Trim();
        if (value.StartsWith("+967", StringComparison.Ordinal)) value = value[4..];
        else if (value.StartsWith("00967", StringComparison.Ordinal)) value = value[5..];
        else if (value.StartsWith("967", StringComparison.Ordinal) && value.Length > 9) value = value[3..];

        var digits = new string(value.Where(char.IsDigit).ToArray());
        return digits.TrimStart('0');
    }

    /// <summary>Matches a submitted phone (preferred) or email against an existing identity.</summary>
    private async Task<Student?> FindExistingStudentAsync(string normalizedPhone, string? email)
    {
        var byPhone = await _portal.FindByPhoneAsync(normalizedPhone);
        if (byPhone != null) return byPhone;

        return string.IsNullOrWhiteSpace(email) ? null : await _portal.FindByEmailAsync(email);
    }

    /// <summary>
    /// Warns the real owner of an existing account when an anonymous visitor files a request under
    /// their phone/email. The account is never modified by the public form (SEC-01), and no alert is
    /// sent for a brand-new identity or for the signed-in student's own request.
    /// </summary>
    private async Task SendExistingAccountSecurityAlertAsync(
        Application application, Student? existingStudent, int? portalStudentId, Course course, CourseBatch batch)
    {
        if (existingStudent is null || application.StudentId != existingStudent.StudentId) return;
        if (portalStudentId is int sessionStudentId && sessionStudentId == application.StudentId) return;

        var courseName = FirstNonEmpty(course.CourseNameArabic, course.CourseName, course.CourseNameEnglish) ?? "الدورة";
        var batchLabel = string.IsNullOrWhiteSpace(batch.Name) ? batch.BatchCode : $"{batch.BatchCode} - {batch.Name}";

        var message =
            $"تنبيه أمني: تم استلام طلب التحاق جديد برقم {application.ApplicationNumber} " +
            $"على دورة «{courseName}» في دفعة {batchLabel}. " +
            "إذا لم تكن أنت من أرسل هذا الطلب، فافتح بوابة الطالب لمراجعة طلباتك أو تواصل مع المركز فوراً.";

        var recipient = StudentAuth.DisplayNameOf(existingStudent);

        try
        {
            if (!string.IsNullOrWhiteSpace(existingStudent.Phone))
            {
                await _notifications.SendAsync(recipient, existingStudent.Phone, existingStudent.Email,
                    "ApplicationSecurityAlert", message, "WhatsApp", "Application", application.ApplicationId);
            }

            if (!string.IsNullOrWhiteSpace(existingStudent.Email) && existingStudent.EmailVerifiedAt is not null)
            {
                var email = await _studentMessages.SendTextAsync(existingStudent.Email, message, "Email");
                if (!email.Ok)
                    _logger.LogWarning("Security alert email was not delivered for application {ApplicationId}: {Error}",
                        application.ApplicationId, email.Error);
            }
        }
        catch (Exception ex)
        {
            // The application is already committed; a failed alert must not turn it into an error.
            _logger.LogWarning(ex, "Failed to send application security alert for application {ApplicationId}",
                application.ApplicationId);
        }
    }

    private sealed record AcademicSelection(University University, College College, AcademicSpecialization Specialization, string AcademicLevel);
}
