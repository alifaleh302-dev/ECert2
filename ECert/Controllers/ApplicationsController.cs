using ECert.Data;
using ECert.Models;
using ECert.Models.ViewModels;
using ECert.Services;
using ECert.Services.Excel;
using ECert.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace ECert.Controllers;

/// <summary>
/// The single admissions workspace: review and decide applications, add a trainee manually, import
/// a batch of applicants, export the filtered list and perform the post-admission enrollment actions.
/// Intake decisions still require the application permissions; the enrollment actions accept the
/// legacy registration permissions so existing roles keep working.
/// </summary>
[Authorize]
public class ApplicationsController : Controller
{
    private readonly ECertDbContext _db;
    private readonly EnrollmentWorkflowService _workflow;
    private readonly ApplicationsQueryService _query;
    private readonly ApplicationsImportService _import;
    private readonly ApplicationsExportService _export;
    private readonly ApplicationsBulkDecisionService _bulk;
    private readonly NotificationService _notifications;
    private readonly ApplicationMessagingService _messaging;
    private readonly ApplicationMessagingPolicy _messagingPolicy;
    private readonly AuditLogService _audit;

    public ApplicationsController(
        ECertDbContext db,
        EnrollmentWorkflowService workflow,
        ApplicationsQueryService query,
        ApplicationsImportService import,
        ApplicationsExportService export,
        ApplicationsBulkDecisionService bulk,
        NotificationService notifications,
        ApplicationMessagingService messaging,
        ApplicationMessagingPolicy messagingPolicy,
        AuditLogService audit)
    {
        _db = db;
        _workflow = workflow;
        _query = query;
        _import = import;
        _export = export;
        _bulk = bulk;
        _notifications = notifications;
        _messaging = messaging;
        _messagingPolicy = messagingPolicy;
        _audit = audit;
    }

    private bool HasPermission(string permission) =>
        User.HasClaim(c => c.Type == "Permission" && c.Value == permission);

    private bool CanView => User.HasAnyPermission(
        AdminPermissions.ManageApplications, AdminPermissions.ViewApplications,
        AdminPermissions.MessageApplicants,
        AdminPermissions.ManageRegistrations, AdminPermissions.ViewRegistrations);

    private bool CanManage => HasPermission(AdminPermissions.ManageApplications);

    private bool CanMessage => User.HasAnyPermission(
        AdminPermissions.MessageApplicants, AdminPermissions.ManageApplications);

    private bool CanManageEnrollments => HasPermission(AdminPermissions.ManageRegistrations);

    private string? SafeReturnUrl(string? returnUrl) =>
        !string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl) ? returnUrl : null;

    private IActionResult ReturnTo(string? returnUrl, string fallbackAction) =>
        SafeReturnUrl(returnUrl) is { } safeUrl
            ? LocalRedirect(safeUrl)
            : RedirectToAction(fallbackAction);

    public async Task<IActionResult> Index(
        string? stage, int? batchId, int? courseId, string? search,
        int page = 1, int pageSize = PagedResult<Application>.DefaultPageSize)
    {
        if (!CanView) return Forbid();

        var model = await _query.GetIndexAsync(
            new ApplicationFilter(stage, batchId, courseId, search, page, pageSize),
            User.AllowedCourseIds());

        ViewBag.Stage = stage;
        ViewBag.BatchId = batchId;
        ViewBag.CourseId = courseId;
        ViewBag.Search = search;
        ViewBag.CanManage = CanManage;
        ViewBag.CanManageEnrollments = CanManageEnrollments;
        ViewBag.Batches = model.Batches;
        ViewBag.Courses = model.Courses;
        ViewBag.Counts = model.Counts;
        return View(model.Page);
    }

    public async Task<IActionResult> Details(int id)
    {
        if (!CanView) return Forbid();

        var model = await _query.GetDetailsAsync(id);
        if (model == null) return NotFound();
        if (!User.CanAccessCourse(model.Application.CourseId)) return Forbid();

        ViewBag.CanManage = CanManage;
        ViewBag.CanManageEnrollments = CanManageEnrollments;
        ViewBag.CanCompleteBatch = CanManageEnrollments &&
            model.Application.Batch?.Status == BatchStatuses.InProgress;
        ViewBag.TransferBatches = model.TransferBatches;
        ViewBag.CanMessage = CanMessage;
        ViewBag.ReturnUrl = Url.Action(nameof(Details), new { id });
        ViewBag.OpenModal = TempData["OpenModal"];
        ViewBag.DecisionReason = TempData["DecisionReason"];
        ViewBag.DecisionMessage = TempData["DecisionMessage"];
        ViewBag.ApplicationId = id;
        ViewBag.MessageChannels = Array.Empty<ApplicationMessageChannelOption>();
        ViewBag.MessageTemplates = Array.Empty<ApplicationMessageTemplate>();
        ViewBag.Messages = Array.Empty<ApplicationMessageTimelineItem>();
        if (CanMessage)
        {
            ViewBag.MessageChannels = await _messagingPolicy.GetChannelOptionsAsync(
                model.Application, model.Application.Student);
            ViewBag.MessageTemplates = ApplicationMessageTemplates.All
                .Select(t => t with { Body = ApplicationMessageTemplates.Render(t.Key, model.Application) })
                .ToList();
            ViewBag.Messages = await _messaging.GetTimelineAsync(id);
            if (TempData["MessageConfirmationId"] is int confirmationId)
                ViewBag.MessageConfirmation = await _messaging.GetMessageAsync(id, confirmationId);
        }
        return View(model.Application);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Approve(int id, string? returnUrl,
        bool sendMessage = false, string? messageChannel = null,
        string? messageTemplate = null, string? messageBody = null,
        bool acknowledgeUnverified = false, CancellationToken ct = default)
    {
        if (!CanManage) return Forbid();

        var application = await _db.Applications
            .Include(a => a.Student)
            .FirstOrDefaultAsync(a => a.ApplicationId == id);
        if (application == null) return NotFound();
        if (!User.CanAccessCourse(application.CourseId)) return Forbid();

        if (application.Student is { } student && !student.HasVerifiedContact() && !acknowledgeUnverified)
        {
            TempData["Error"] = "المتقدم غير موثق. أكّد مراجعة بياناته قبل القبول.";
            TempData["OpenModal"] = "approve";
            TempData["DecisionMessage"] = messageBody;
            return Redirect(SafeReturnUrl(returnUrl) ?? Url.Action(nameof(Details), new { id })!);
        }

        try
        {
            var result = await _workflow.ApproveAsync(id, User.Identity?.Name ?? "admin");
            if (result.Stage == ApplicationStages.Waitlisted)
            {
                TempData["Error"] = "الدفعة ممتلئة؛ لم يُحجز مقعد ولم تُصدر فاتورة، وبقي الطلب في قائمة الانتظار.";
            }
            else
            {
                TempData["Success"] = "تم قبول الطلب وحجز المقعد وإصدار الفاتورة.";
            }
        }
        catch (InvalidOperationException ex)
        {
            TempData["Error"] = ex.Message;
            TempData["OpenModal"] = "approve";
            TempData["DecisionMessage"] = messageBody;
            return Redirect(SafeReturnUrl(returnUrl) ?? Url.Action(nameof(Details), new { id })!);
        }

        await TrySendDecisionMessageAsync(id, sendMessage, messageChannel, messageTemplate, messageBody, ct);
        return Redirect(SafeReturnUrl(returnUrl) ?? Url.Action(nameof(Details), new { id })!);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Cancel(int id, string? reason, string? returnUrl,
        bool sendMessage = false, string? messageChannel = null,
        string? messageTemplate = null, string? messageBody = null, CancellationToken ct = default)
    {
        if (!CanManage) return Forbid();

        var application = await _db.Applications.FirstOrDefaultAsync(a => a.ApplicationId == id);
        if (application == null) return NotFound();
        if (!User.CanAccessCourse(application.CourseId)) return Forbid();

        try
        {
            await _workflow.CancelAsync(id, User.Identity?.Name ?? "admin", reason?.Trim());
            TempData["Success"] = "تم إلغاء الطلب وتحرير المقعد إن كان محجوزاً.";
        }
        catch (InvalidOperationException ex)
        {
            TempData["Error"] = ex.Message;
            TempData["OpenModal"] = "cancel";
            TempData["DecisionReason"] = reason;
            TempData["DecisionMessage"] = messageBody;
            return Redirect(SafeReturnUrl(returnUrl) ?? Url.Action(nameof(Details), new { id })!);
        }

        await TrySendDecisionMessageAsync(id, sendMessage, messageChannel, messageTemplate, messageBody, ct);
        return Redirect(SafeReturnUrl(returnUrl) ?? Url.Action(nameof(Details), new { id })!);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Reopen(int id, string? returnUrl)
    {
        if (!CanManage) return Forbid();

        var application = await _db.Applications.FirstOrDefaultAsync(a => a.ApplicationId == id);
        if (application == null) return NotFound();
        if (!User.CanAccessCourse(application.CourseId)) return Forbid();

        try
        {
            await _workflow.ReopenAsync(id, User.Identity?.Name ?? "admin");
            TempData["Success"] = "أُعيد فتح الطلب للمراجعة.";
        }
        catch (InvalidOperationException ex)
        {
            TempData["Error"] = ex.Message;
        }

        return Redirect(SafeReturnUrl(returnUrl) ?? Url.Action(nameof(Details), new { id })!);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Waitlist(int id, string? returnUrl,
        bool sendMessage = false, string? messageChannel = null,
        string? messageTemplate = null, string? messageBody = null, CancellationToken ct = default)
    {
        if (!CanManage) return Forbid();

        var application = await _db.Applications.FirstOrDefaultAsync(a => a.ApplicationId == id);
        if (application == null) return NotFound();
        if (!User.CanAccessCourse(application.CourseId)) return Forbid();

        try
        {
            await _workflow.WaitlistAsync(id, User.Identity?.Name ?? "admin");
            TempData["Success"] = "تم نقل الطلب إلى قائمة الانتظار.";
        }
        catch (InvalidOperationException ex)
        {
            TempData["Error"] = ex.Message;
            TempData["OpenModal"] = "waitlist";
            TempData["DecisionMessage"] = messageBody;
            return Redirect(SafeReturnUrl(returnUrl) ?? Url.Action(nameof(Details), new { id })!);
        }

        await TrySendDecisionMessageAsync(id, sendMessage, messageChannel, messageTemplate, messageBody, ct);
        return Redirect(SafeReturnUrl(returnUrl) ?? Url.Action(nameof(Details), new { id })!);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Reject(int id, string reason, string? returnUrl,
        bool sendMessage = false, string? messageChannel = null,
        string? messageTemplate = null, string? messageBody = null, CancellationToken ct = default)
    {
        if (!CanManage) return Forbid();

        if (string.IsNullOrWhiteSpace(reason))
        {
            TempData["Error"] = "سبب الرفض مطلوب.";
            TempData["OpenModal"] = "reject";
            TempData["DecisionReason"] = reason;
            TempData["DecisionMessage"] = messageBody;
            return Redirect(SafeReturnUrl(returnUrl) ?? Url.Action(nameof(Details), new { id })!);
        }

        var application = await _db.Applications.FirstOrDefaultAsync(a => a.ApplicationId == id);
        if (application == null) return NotFound();
        if (!User.CanAccessCourse(application.CourseId)) return Forbid();

        try
        {
            await _workflow.RejectAsync(id, User.Identity?.Name ?? "admin", reason.Trim());
            TempData["Success"] = "تم رفض الطلب.";
        }
        catch (InvalidOperationException ex)
        {
            TempData["Error"] = ex.Message;
            TempData["OpenModal"] = "reject";
            TempData["DecisionReason"] = reason;
            TempData["DecisionMessage"] = messageBody;
            return Redirect(SafeReturnUrl(returnUrl) ?? Url.Action(nameof(Details), new { id })!);
        }

        await TrySendDecisionMessageAsync(id, sendMessage, messageChannel, messageTemplate, messageBody, ct);
        return Redirect(SafeReturnUrl(returnUrl) ?? Url.Action(nameof(Details), new { id })!);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> BulkAction(int[] ids, string action, string? note, string? returnUrl)
    {
        if (!CanManage) return Forbid();

        var result = await _bulk.DecideAsync(
            ids ?? Array.Empty<int>(), action, note,
            User.Identity?.Name ?? "System", User.AllowedCourseIds());

        switch (result.Status)
        {
            case BulkDecisionStatus.NoSelection:
                TempData["Error"] = "اختر طلباً واحداً على الأقل قبل تنفيذ الإجراء.";
                return ReturnTo(returnUrl, nameof(Index));
            case BulkDecisionStatus.InvalidAction:
                TempData["Error"] = "الإجراء المطلوب غير صالح.";
                return ReturnTo(returnUrl, nameof(Index));
            case BulkDecisionStatus.NoneEligible:
                TempData["Error"] = "لم يُنفذ أي إجراء؛ الطلبات المحددة تمت معالجتها مسبقاً أو لم تعد مؤهلة.";
                return ReturnTo(returnUrl, nameof(Index));
        }

        var actionLabel = result.ActionKey == "approve" ? "قبول" : "رفض";
        var summary = new List<string> { $"تم {actionLabel} {result.Changed} طلب/طلبات" };
        if (result.Skipped > 0) summary.Add($"وتجاوز {result.Skipped} طلب/طلبات تمت معالجتها مسبقاً");
        if (result.Full > 0) summary.Add($"وترك {result.Full} طلب/طلبات لامتلاء الدفعة");
        if (result.Failed > 0) summary.Add($"وفشل {result.Failed} طلب/طلبات");

        if (result.Changed == 0)
            TempData["Error"] = string.Join("، ", summary) + ".";
        else
            TempData["Success"] = string.Join("، ", summary) + ".";

        return ReturnTo(returnUrl, nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("application-messaging")]
    public async Task<IActionResult> SendMessage(
        int id, string? channel, string? template, string? messageBody, string? returnUrl,
        CancellationToken ct)
    {
        if (!CanMessage) return Forbid();

        var application = await _db.Applications.AsNoTracking()
            .FirstOrDefaultAsync(a => a.ApplicationId == id, ct);
        if (application is null) return NotFound();
        if (!User.CanAccessCourse(application.CourseId)) return Forbid();

        var result = await _messaging.SendAsync(
            id, channel, messageBody, template, User.Identity?.Name ?? "System",
            User.AllowedCourseIds(), ct);
        ApplyMessageResult(result);
        return Redirect(SafeReturnUrl(returnUrl) ?? Url.Action(nameof(Details), new { id })!);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("application-messaging")]
    public async Task<IActionResult> RetryMessage(
        int id, int messageId, string? returnUrl, CancellationToken ct)
    {
        if (!CanMessage) return Forbid();

        var application = await _db.Applications.AsNoTracking()
            .FirstOrDefaultAsync(a => a.ApplicationId == id, ct);
        if (application is null) return NotFound();
        if (!User.CanAccessCourse(application.CourseId)) return Forbid();

        var result = await _messaging.RetryAsync(
            id, messageId, User.Identity?.Name ?? "System", User.AllowedCourseIds(), ct);
        ApplyMessageResult(result);
        return Redirect(SafeReturnUrl(returnUrl) ?? Url.Action(nameof(Details), new { id })!);
    }

    /// <summary>
    /// Sends the optional decision message after the decision transaction committed. A delivery
    /// failure never rolls the decision back: the error is shown and the timeline row can be retried.
    /// </summary>
    private async Task TrySendDecisionMessageAsync(
        int applicationId, bool sendMessage, string? channel, string? template, string? body,
        CancellationToken ct)
    {
        if (!sendMessage) return;

        if (!CanMessage)
        {
            TempData["Error"] = "تم تنفيذ القرار، لكن لا تملك صلاحية مراسلة المتقدمين.";
            return;
        }

        var result = await _messaging.SendAsync(
            applicationId, channel, body, template, User.Identity?.Name ?? "System",
            User.AllowedCourseIds(), ct);
        ApplyMessageResult(result);
    }

    private void ApplyMessageResult(ApplicationMessageSendResult result)
    {
        if (result.MessageId is int messageId)
            TempData["MessageConfirmationId"] = messageId;

        var channelLabel = ApplicationMessageChannels.Label(result.Channel);
        var masked = string.IsNullOrWhiteSpace(result.MaskedRecipient) ? "الوجهة" : result.MaskedRecipient;

        if (result.Accepted)
        {
            var statusLabel = ApplicationMessageStatuses.Label(
                result.Status == ApplicationMessageSendStatus.Sent
                    ? ApplicationMessageStatuses.Sent
                    : ApplicationMessageStatuses.Queued);
            var prior = TempData["Success"] as string;
            TempData["Success"] = (string.IsNullOrWhiteSpace(prior) ? string.Empty : prior + " ") +
                $"أُرسلت الرسالة عبر {channelLabel} إلى {masked} ({statusLabel}).";
        }
        else
        {
            TempData["Error"] = $"لم تُرسل الرسالة عبر {channelLabel}: {result.Error}";
        }
    }

    [HttpGet]
    public async Task<IActionResult> Create(int? courseId, string? returnUrl, int? studentId, string? q, string? mode)
    {
        if (!CanManage) return Forbid();

        var model = new TraineeFormViewModel
        {
            CourseId = courseId,
            ReturnUrl = SafeReturnUrl(returnUrl),
            Mode = mode == "existing" || studentId.HasValue ? "existing" : "new",
            StudentSearch = q
        };

        if (studentId.HasValue)
        {
            await PopulateExistingStudentAsync(model, studentId.Value);
            if (model.StudentId is null) return NotFound();
        }
        else if (model.Mode == "existing" && !string.IsNullOrWhiteSpace(q))
        {
            await SearchStudentsAsync(model, q);
        }

        await BuildTraineeFormAsync(model);
        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(TraineeFormViewModel model)
    {
        if (!CanManage) return Forbid();

        model.ReturnUrl = SafeReturnUrl(model.ReturnUrl);
        model.Mode = model.StudentId.HasValue ? "existing" : "new";
        var course = await FindCourseForTraineeAsync(model);
        if (!await ValidateTraineeAsync(model, course))
        {
            await BuildTraineeFormAsync(model);
            return View(model);
        }

        var batch = await _db.CourseBatches.FirstAsync(b => b.BatchId == model.BatchId!.Value);
        var academic = await ResolveAcademicAsync(model);
        var processedBy = User.Identity?.Name ?? "System";

        var profile = new StudentProfile
        {
            FullNameArabic = model.FullNameArabic!.Trim(),
            FullNameEnglish = model.FullNameEnglish!.Trim(),
            Gender = model.Gender,
            Phone = model.Phone!,
            Email = NullIfBlank(model.Email),
            HeardFrom = NullIfBlank(model.HeardFrom),
            UniversityId = academic?.University.UniversityId,
            CollegeId = academic?.College.CollegeId,
            AcademicSpecializationId = academic?.Specialization.AcademicSpecializationId,
            AcademicLevel = academic?.Level,
            UniversityNameSnapshot = academic?.University.UniversityName,
            CollegeNameSnapshot = academic?.College.CollegeName,
            SpecializationNameSnapshot = academic?.Specialization.SpecializationName
        };

        if (model.StudentId.HasValue)
            return await CreateForExistingStudentAsync(model, batch, profile, processedBy);

        Application application;
        try
        {
            application = await _workflow.SubmitAsync(new ApplicationSubmission
            {
                BatchId = batch.BatchId,
                Profile = profile,
                Source = ApplicationSources.Staff,
                CreatedBy = processedBy,
                BypassRegistrationWindow = true
            });
        }
        catch (InvalidOperationException ex)
        {
            ModelState.AddModelError(string.Empty, ex.Message);
            await BuildTraineeFormAsync(model);
            return View(model);
        }

        if (model.MarkVerified)
            await MarkVerifiedAsync(application.StudentId, profile.Email);

        if (model.AcceptImmediately)
        {
            try
            {
                var result = await _workflow.ApproveAsync(application.ApplicationId, processedBy);
                if (result.Stage == ApplicationStages.Waitlisted)
                {
                    TempData["Error"] = "أُنشئ الطلب لكن الدفعة ممتلئة؛ بقي في قائمة الانتظار دون فاتورة.";
                }
                else
                {
                    TempData["Success"] = $"تمت إضافة المتدرب واعتماده، وأُنشئ القيد والفاتورة للطلب {application.ApplicationNumber}.";
                }
            }
            catch (InvalidOperationException ex)
            {
                TempData["Error"] = $"أُنشئ الطلب {application.ApplicationNumber}، لكن تعذّر اعتماده: {ex.Message}";
            }
        }
        else
        {
            TempData["Success"] = $"تمت إضافة الطلب {application.ApplicationNumber} كطلب التحاق جديد.";
        }

        return RedirectToAction(nameof(Details), new { id = application.ApplicationId });
    }

    private async Task<IActionResult> CreateForExistingStudentAsync(
        TraineeFormViewModel model, CourseBatch batch, StudentProfile profile, string processedBy)
    {
        var student = await _db.Students.FirstOrDefaultAsync(s => s.StudentId == model.StudentId!.Value);
        if (student == null) return NotFound();
        if (student.Status == StudentStatuses.Merged)
        {
            ModelState.AddModelError(string.Empty, "هذا الملف مدموج في هوية أخرى ولا يمكن التسجيل عليه.");
            await BuildTraineeFormAsync(model);
            return View(model);
        }
        if (User.AllowedCourseIds() is { } allowed && !allowed.Contains(batch.CourseId))
            return Forbid();

        var normalizedEmail = StudentDirectoryService.NormalizeEmail(profile.Email);
        if (await _db.Students.AnyAsync(s =>
                s.Phone == profile.Phone && s.StudentId != student.StudentId &&
                s.Status != StudentStatuses.Merged))
        {
            ModelState.AddModelError(nameof(model.Phone), "رقم الهاتف مسجل لطالب آخر.");
        }
        if (normalizedEmail is not null &&
            await _db.Students.AnyAsync(s =>
                s.Email != null && s.Email.Trim().ToLower() == normalizedEmail &&
                s.StudentId != student.StudentId && s.Status != StudentStatuses.Merged))
        {
            ModelState.AddModelError(nameof(model.Email), "البريد الإلكتروني مسجل لطالب آخر.");
        }
        if (!ModelState.IsValid)
        {
            await BuildTraineeFormAsync(model);
            return View(model);
        }

        var activeEnrollment = await _db.Registrations
            .Include(r => r.Batch)
            .Where(r => r.StudentId == student.StudentId && r.CourseId == batch.CourseId &&
                        (r.Status == EnrollmentStatuses.PendingPayment ||
                         r.Status == EnrollmentStatuses.Accepted ||
                         r.Status == EnrollmentStatuses.Suspended))
            .OrderByDescending(r => r.RegistrationDate)
            .FirstOrDefaultAsync();

        if (activeEnrollment?.BatchId == batch.BatchId)
        {
            ModelState.AddModelError(string.Empty,
                "الطالب مسجّل بالفعل في هذه الدفعة. اختر دفعة أخرى للنقل أو راجع قيده الحالي.");
            await BuildTraineeFormAsync(model);
            return View(model);
        }

        var activeApplication = await _db.Applications
            .Where(a => a.StudentId == student.StudentId && a.CourseId == batch.CourseId &&
                        (a.Stage == ApplicationStages.UnderReview ||
                         a.Stage == ApplicationStages.Waitlisted ||
                         a.Stage == ApplicationStages.CorrectionRequested))
            .OrderByDescending(a => a.SubmittedAt)
            .FirstOrDefaultAsync();

        if (activeApplication?.BatchId == batch.BatchId)
        {
            ModelState.AddModelError(string.Empty,
                "لدى الطالب طلب قائم بالفعل في هذه الدفعة.");
            await BuildTraineeFormAsync(model);
            return View(model);
        }

        var oldPhone = student.Phone;
        var oldEmail = StudentDirectoryService.NormalizeEmail(student.Email);
        student.FullName = profile.FullNameArabic;
        student.FullNameArabic = profile.FullNameArabic;
        student.FullNameEnglish = NullIfBlank(profile.FullNameEnglish);
        student.Gender = profile.Gender;
        student.Phone = profile.Phone;
        student.Email = normalizedEmail;
        student.HeardFrom = NullIfBlank(profile.HeardFrom);
        student.UniversityId = profile.UniversityId;
        student.UniversityNameSnapshot = profile.UniversityNameSnapshot;
        student.CollegeId = profile.CollegeId;
        student.CollegeNameSnapshot = profile.CollegeNameSnapshot;
        student.AcademicSpecializationId = profile.AcademicSpecializationId;
        student.SpecializationNameSnapshot = profile.SpecializationNameSnapshot;
        student.AcademicLevel = profile.AcademicLevel;
        if (!string.Equals(oldPhone, profile.Phone, StringComparison.Ordinal))
            student.PhoneVerifiedAt = null;
        if (!string.Equals(oldEmail, normalizedEmail, StringComparison.Ordinal))
            student.EmailVerifiedAt = null;
        student.UpdatedAt = DateTime.Now;
        await _db.SaveChangesAsync();

        if (model.MarkVerified)
            await MarkVerifiedAsync(student.StudentId, profile.Email);

        if (activeEnrollment != null)
        {
            try
            {
                await _workflow.TransferAsync(activeEnrollment.RegistrationId, batch.BatchId, processedBy);
                TempData["Success"] =
                    $"تم نقل الطالب من الدفعة {activeEnrollment.Batch?.BatchCode ?? "-"} إلى {batch.BatchCode} بدلاً من إنشاء قيد جديد.";
                return RedirectToAction(nameof(Index));
            }
            catch (InvalidOperationException ex)
            {
                ModelState.AddModelError(string.Empty, ex.Message);
                await BuildTraineeFormAsync(model);
                return View(model);
            }
        }

        if (activeApplication != null)
        {
            activeApplication.BatchId = batch.BatchId;
            activeApplication.SeatHeldUntil = null;
            await _db.SaveChangesAsync();
            await _audit.LogAsync(processedBy, "TransferApplication", "Application",
                activeApplication.ApplicationId, null, $"Batch {batch.BatchCode}");
            TempData["Success"] = $"تم نقل الطلب {activeApplication.ApplicationNumber} إلى الدفعة {batch.BatchCode}.";
            return RedirectToAction(nameof(Details), new { id = activeApplication.ApplicationId });
        }

        Application application;
        try
        {
            application = await _workflow.SubmitAsync(new ApplicationSubmission
            {
                BatchId = batch.BatchId,
                Profile = profile,
                Source = ApplicationSources.Staff,
                CreatedBy = processedBy,
                BypassRegistrationWindow = true
            });
        }
        catch (InvalidOperationException ex)
        {
            ModelState.AddModelError(string.Empty, ex.Message);
            await BuildTraineeFormAsync(model);
            return View(model);
        }

        if (model.AcceptImmediately)
        {
            try
            {
                var result = await _workflow.ApproveAsync(application.ApplicationId, processedBy);
                TempData["Success"] = result.Stage == ApplicationStages.Waitlisted
                    ? "أُنشئ الطلب لكن الدفعة ممتلئة؛ بقي في قائمة الانتظار دون فاتورة."
                    : $"تم تسجيل الطالب واعتماده، وأُنشئ القيد والفاتورة للطلب {application.ApplicationNumber}.";
            }
            catch (InvalidOperationException ex)
            {
                TempData["Error"] = $"أُنشئ الطلب {application.ApplicationNumber}، لكن تعذّر اعتماده: {ex.Message}";
            }
        }
        else
        {
            TempData["Success"] = $"تمت إضافة الطلب {application.ApplicationNumber} للطالب الموجود.";
        }

        return RedirectToAction(nameof(Details), new { id = application.ApplicationId });
    }

    private async Task PopulateExistingStudentAsync(TraineeFormViewModel model, int studentId)
    {
        var student = await _db.Students.AsNoTracking().FirstOrDefaultAsync(s => s.StudentId == studentId);
        if (student == null || student.Status == StudentStatuses.Merged) return;

        if (User.AllowedCourseIds() is { } allowed && !await StudentTouchesCoursesAsync(studentId, allowed))
            return;

        model.StudentId = student.StudentId;
        model.FullNameArabic = student.FullNameArabic ?? student.FullName;
        model.FullNameEnglish = student.FullNameEnglish;
        model.Gender = student.Gender;
        model.Phone = student.Phone;
        model.Email = student.Email;
        model.HeardFrom = student.HeardFrom;
        model.UniversityId = student.UniversityId;
        model.CollegeId = student.CollegeId;
        model.AcademicSpecializationId = student.AcademicSpecializationId;
        model.AcademicLevel = student.AcademicLevel;

        model.ExistingEnrollments = await _db.Registrations.AsNoTracking()
            .Where(r => r.StudentId == studentId)
            .OrderByDescending(r => r.RegistrationDate)
            .Select(r => new TraineeEnrollmentRow(
                r.RegistrationId,
                r.RequestNumber ?? string.Empty,
                r.Course.CourseNameArabic ?? r.Course.CourseName,
                r.Batch != null ? r.Batch.BatchCode : string.Empty,
                r.Status,
                r.Status == EnrollmentStatuses.PendingPayment ||
                r.Status == EnrollmentStatuses.Accepted ||
                r.Status == EnrollmentStatuses.Suspended))
            .Take(12)
            .ToListAsync();
    }

    private async Task SearchStudentsAsync(TraineeFormViewModel model, string q)
    {
        var term = q.Trim();
        if (term.Length == 0) return;

        var query = _db.Students.AsNoTracking()
            .Where(s => s.Status != StudentStatuses.Merged)
            .Where(s => s.FullName.Contains(term) ||
                        s.StudentNumber.Contains(term) ||
                        s.Phone.Contains(term) ||
                        (s.Email != null && s.Email.Contains(term)));

        if (User.AllowedCourseIds() is { } allowed)
            query = query.Where(s =>
                s.Enrollments.Any(r => allowed.Contains(r.CourseId)) ||
                s.Applications.Any(a => allowed.Contains(a.CourseId)));

        model.StudentResults = await query
            .OrderBy(s => s.FullName)
            .Take(25)
            .Select(s => new StudentSearchRow(
                s.StudentId,
                s.StudentNumber,
                s.FullName,
                s.Phone,
                s.Email,
                s.Enrollments.Count(),
                s.Applications.Count()))
            .ToListAsync();
    }

    private async Task MarkVerifiedAsync(int? studentId, string? email)
    {
        if (studentId is null) return;
        var student = await _db.Students.FirstOrDefaultAsync(s => s.StudentId == studentId);
        if (student == null) return;

        var now = DateTime.Now;
        if (!string.IsNullOrWhiteSpace(student.Phone))
            student.PhoneVerifiedAt ??= now;
        if (!string.IsNullOrWhiteSpace(email))
            student.EmailVerifiedAt ??= now;
        student.UpdatedAt = now;
        await _db.SaveChangesAsync();
        await _notifications.ReleaseAwaitingVerificationAsync(studentId.Value);
    }

    private async Task<bool> StudentTouchesCoursesAsync(int studentId, IReadOnlyCollection<int> allowed) =>
        await _db.Students.AnyAsync(s => s.StudentId == studentId &&
            (s.Enrollments.Any(r => allowed.Contains(r.CourseId)) ||
             s.Applications.Any(a => allowed.Contains(a.CourseId))));

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Withdraw(int id, string? reason, string? returnUrl)
    {
        if (!CanManageEnrollments) return Forbid();

        var enrollment = await _db.Registrations.FirstOrDefaultAsync(r => r.RegistrationId == id);
        if (enrollment == null) return NotFound();
        if (!User.CanAccessCourse(enrollment.CourseId)) return Forbid();

        try
        {
            await _workflow.WithdrawAsync(id, User.Identity?.Name ?? "admin", reason);
            TempData["Success"] = "تم تسجيل الانسحاب وتحرير المقعد.";
        }
        catch (InvalidOperationException ex)
        {
            TempData["Error"] = ex.Message;
        }

        return ReturnTo(returnUrl, nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Transfer(int id, int targetBatchId, string? returnUrl)
    {
        if (!CanManageEnrollments) return Forbid();

        var enrollment = await _db.Registrations.FirstOrDefaultAsync(r => r.RegistrationId == id);
        if (enrollment == null) return NotFound();
        if (!User.CanAccessCourse(enrollment.CourseId)) return Forbid();

        try
        {
            await _workflow.TransferAsync(id, targetBatchId, User.Identity?.Name ?? "admin");
            TempData["Success"] = "تم نقل الطالب إلى الدفعة الجديدة.";
        }
        catch (InvalidOperationException ex)
        {
            TempData["Error"] = ex.Message;
        }

        return ReturnTo(returnUrl, nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CompleteBatch(int batchId, string? returnUrl)
    {
        if (!CanManageEnrollments) return Forbid();

        var batch = await _db.CourseBatches.FirstOrDefaultAsync(b => b.BatchId == batchId);
        if (batch == null) return NotFound();
        if (!User.CanAccessCourse(batch.CourseId)) return Forbid();

        try
        {
            var completed = await _workflow.CompleteBatchAsync(batchId, User.Identity?.Name ?? "admin");
            TempData["Success"] = $"تم إغلاق الدفعة وإتمام {completed} قيداً.";
        }
        catch (InvalidOperationException ex)
        {
            TempData["Error"] = ex.Message;
        }

        return ReturnTo(returnUrl, nameof(Index));
    }

    [HttpGet]
    public async Task<IActionResult> Import()
    {
        if (!CanManage) return Forbid();
        var model = await _import.PopulatePageAsync(
            new RegistrationImportPageViewModel(), User.AllowedCourseIds());
        return View(model);
    }

    [HttpGet]
    public async Task<IActionResult> DownloadImportTemplate(int? courseId)
    {
        if (!CanManage) return Forbid();

        var file = await _export.BuildImportTemplateAsync(courseId, User.AllowedCourseIds());
        if (file is null) return Forbid();
        return File(file.Content, ExcelExport.ContentType, file.FileName);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(10_000_000)]
    public async Task<IActionResult> Import(RegistrationImportPageViewModel model)
    {
        if (!CanManage) return Forbid();

        var result = await _import.PreparePreviewAsync(model, User.AllowedCourseIds());
        if (result.ErrorMessage is not null)
            ModelState.AddModelError(result.ErrorField ?? string.Empty, result.ErrorMessage);

        return View(result.Model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ConfirmImport(string token)
    {
        if (!CanManage) return Forbid();

        var preview = _import.TakePreview(token);
        if (preview is null)
        {
            TempData["Error"] = "انتهت صلاحية المعاينة. ارفع الملف مرة أخرى.";
            return RedirectToAction(nameof(Import));
        }

        var result = await _import.ConfirmAsync(
            preview, User.Identity?.Name ?? "System", User.AllowedCourseIds());

        switch (result.Status)
        {
            case ImportConfirmStatus.CannotCommit:
                TempData["Error"] = "لا يمكن اعتماد الملف. يجب معالجة جميع الأخطاء أولاً.";
                return RedirectToAction(nameof(Import));
            case ImportConfirmStatus.CourseMissing:
                TempData["Error"] = "الدورة المحددة لم تعد موجودة.";
                return RedirectToAction(nameof(Import));
            case ImportConfirmStatus.CourseForbidden:
                TempData["Error"] = "لا تملك صلاحية إدارة هذه الدورة.";
                return RedirectToAction(nameof(Import));
            case ImportConfirmStatus.BatchMissing:
                TempData["Error"] = "الدفعة المحددة لم تعد متاحة.";
                return RedirectToAction(nameof(Import));
        }

        var summary = new List<string> { $"تم استيراد {result.Created} طلب/طلبات" };
        if (result.Approved > 0) summary.Add($"واعتماد {result.Approved}");
        if (result.Waitlisted > 0) summary.Add($"وترك {result.Waitlisted} في قائمة الانتظار لامتلاء الدفعة");
        if (result.Failed > 0) summary.Add($"وفشل {result.Failed} صف/صفوف");

        if (result.Created == 0)
            TempData["Error"] = "فشل الاستيراد، ولم يُحفظ أي طلب.";
        else
            TempData["Success"] = string.Join("، ", summary) + ".";

        return RedirectToAction(nameof(Index), new { courseId = result.CourseId, batchId = result.BatchId });
    }

    [HttpGet]
    public async Task<IActionResult> ExportXlsx(string? stage, int? batchId, int? courseId, string? search)
    {
        if (!CanView) return Forbid();

        var file = await _export.ExportAsync(
            new ApplicationFilter(stage, batchId, courseId, search), User.AllowedCourseIds());

        return File(file.Content, ExcelExport.ContentType, file.FileName);
    }

    private async Task<Course?> FindCourseForTraineeAsync(TraineeFormViewModel model)
    {
        if (!model.CourseId.HasValue)
        {
            ModelState.AddModelError(nameof(model.CourseId), "اختر الدورة.");
            return null;
        }

        var course = await _db.Courses.InScope(User).FirstOrDefaultAsync(c => c.CourseId == model.CourseId.Value);
        if (course == null)
            ModelState.AddModelError(nameof(model.CourseId), "الدورة غير متاحة أو خارج نطاق صلاحياتك.");
        return course;
    }

    private async Task<bool> ValidateTraineeAsync(TraineeFormViewModel model, Course? course)
    {
        if (model.Gender is not ("Male" or "Female"))
            ModelState.AddModelError(nameof(model.Gender), "اختر الجنس من القائمة.");

        var phone = PhoneNumbers.Normalize(model.Phone);
        if (phone == null)
            ModelState.AddModelError(nameof(model.Phone), "أدخل رقم هاتف صحيحاً: أرقام فقط، من 7 إلى 15 رقماً.");
        else
            model.Phone = phone;

        if (!model.BatchId.HasValue)
        {
            ModelState.AddModelError(nameof(model.BatchId), "اختر الدفعة التي سيُسجَّل فيها الطالب.");
        }
        else if (course != null)
        {
            var batch = await _db.CourseBatches.AsNoTracking()
                .FirstOrDefaultAsync(b => b.BatchId == model.BatchId.Value);
            if (batch == null || batch.CourseId != course.CourseId)
                ModelState.AddModelError(nameof(model.BatchId), "الدفعة المختارة لا تنتمي إلى الدورة.");
            else if (batch.Status is BatchStatuses.Draft or BatchStatuses.Cancelled or BatchStatuses.Completed)
                ModelState.AddModelError(nameof(model.BatchId), "لا يمكن التسجيل في دفعة مسودة أو ملغاة أو منتهية.");
        }

        var hasAcademicValue = model.UniversityId.HasValue || model.CollegeId.HasValue ||
                               model.AcademicSpecializationId.HasValue || !string.IsNullOrWhiteSpace(model.AcademicLevel);
        if (course?.RequiresAcademicDetails == true && !hasAcademicValue)
            ModelState.AddModelError(string.Empty, "هذه الدورة تتطلب البيانات الجامعية: الجامعة والكلية والتخصص والمستوى.");
        else if (hasAcademicValue)
            await ResolveAcademicAsync(model);

        return ModelState.IsValid;
    }

    private async Task<AcademicChain?> ResolveAcademicAsync(TraineeFormViewModel model)
    {
        var level = model.AcademicLevel?.Trim();
        var hasAny = model.UniversityId.HasValue || model.CollegeId.HasValue ||
                     model.AcademicSpecializationId.HasValue || !string.IsNullOrWhiteSpace(level);
        if (!hasAny) return null;

        if (!model.UniversityId.HasValue) ModelState.AddModelError(nameof(model.UniversityId), "اختر الجامعة.");
        if (!model.CollegeId.HasValue) ModelState.AddModelError(nameof(model.CollegeId), "اختر الكلية.");
        if (!model.AcademicSpecializationId.HasValue) ModelState.AddModelError(nameof(model.AcademicSpecializationId), "اختر التخصص.");
        if (string.IsNullOrWhiteSpace(level)) ModelState.AddModelError(nameof(model.AcademicLevel), "اختر المستوى الدراسي.");
        if (!model.UniversityId.HasValue || !model.CollegeId.HasValue ||
            !model.AcademicSpecializationId.HasValue || string.IsNullOrWhiteSpace(level))
            return null;

        var university = await _db.Universities.FirstOrDefaultAsync(u => u.UniversityId == model.UniversityId);
        var college = await _db.Colleges.FirstOrDefaultAsync(c => c.CollegeId == model.CollegeId);
        var specialization = await _db.AcademicSpecializations
            .FirstOrDefaultAsync(s => s.AcademicSpecializationId == model.AcademicSpecializationId);

        if (university == null)
        {
            ModelState.AddModelError(nameof(model.UniversityId), "الجامعة المختارة غير موجودة.");
            return null;
        }
        if (college == null || college.UniversityId != university.UniversityId)
        {
            ModelState.AddModelError(nameof(model.CollegeId), "الكلية المختارة لا تنتمي إلى الجامعة.");
            return null;
        }
        if (specialization == null || specialization.CollegeId != college.CollegeId)
        {
            ModelState.AddModelError(nameof(model.AcademicSpecializationId), "التخصص المختار لا ينتمي إلى الكلية.");
            return null;
        }

        var levelExists = await _db.AcademicLevelOptions.AnyAsync(l =>
            l.AcademicSpecializationId == specialization.AcademicSpecializationId && l.LevelName == level);
        if (!levelExists)
        {
            ModelState.AddModelError(nameof(model.AcademicLevel), "المستوى المختار غير متاح لهذا التخصص.");
            return null;
        }

        return new AcademicChain(university, college, specialization, level!);
    }

    private async Task BuildTraineeFormAsync(TraineeFormViewModel model)
    {
        model.Courses = await _db.Courses
            .AsNoTracking()
            .InScope(User)
            .Where(c => c.Status != "Archived")
            .OrderBy(c => c.CourseNameArabic ?? c.CourseName)
            .ToListAsync();
        var courseIds = model.Courses.Select(c => c.CourseId).ToList();
        model.Batches = await _db.CourseBatches
            .AsNoTracking()
            .Where(b => courseIds.Contains(b.CourseId) &&
                        b.Status != BatchStatuses.Draft &&
                        b.Status != BatchStatuses.Cancelled &&
                        b.Status != BatchStatuses.Completed)
            .OrderBy(b => b.StartDate ?? DateTime.MaxValue)
            .ThenBy(b => b.BatchCode)
            .ToListAsync();
        model.Universities = await _db.Universities.AsNoTracking()
            .OrderByDescending(u => u.IsActive).ThenBy(u => u.UniversityName).ToListAsync();
        model.Colleges = await _db.Colleges.AsNoTracking()
            .OrderByDescending(c => c.IsActive).ThenBy(c => c.CollegeName).ToListAsync();
        model.Specializations = await _db.AcademicSpecializations.AsNoTracking()
            .OrderByDescending(s => s.IsActive).ThenBy(s => s.SpecializationName).ToListAsync();
        model.Levels = await _db.AcademicLevelOptions.AsNoTracking()
            .OrderByDescending(l => l.IsActive).ThenBy(l => l.SortOrder).ThenBy(l => l.LevelName).ToListAsync();

        model.CourseRequiresAcademicDetails =
            model.Courses.FirstOrDefault(c => c.CourseId == model.CourseId)?.RequiresAcademicDetails == true;

        if (model.StudentId.HasValue)
        {
            model.ExistingEnrollments = await _db.Registrations.AsNoTracking()
                .Where(r => r.StudentId == model.StudentId.Value)
                .OrderByDescending(r => r.RegistrationDate)
                .Select(r => new TraineeEnrollmentRow(
                    r.RegistrationId,
                    r.RequestNumber ?? string.Empty,
                    r.Course.CourseNameArabic ?? r.Course.CourseName,
                    r.Batch != null ? r.Batch.BatchCode : string.Empty,
                    r.Status,
                    r.Status == EnrollmentStatuses.PendingPayment ||
                    r.Status == EnrollmentStatuses.Accepted ||
                    r.Status == EnrollmentStatuses.Suspended))
                .Take(12)
                .ToListAsync();
        }
    }

    private static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private sealed record AcademicChain(University University, College College,
        AcademicSpecialization Specialization, string Level);
}
