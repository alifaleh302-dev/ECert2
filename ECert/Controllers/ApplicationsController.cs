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
    private readonly ApplicationMessagingService _messaging;
    private readonly ApplicationMessagingPolicy _messagingPolicy;
    private readonly ApplicationWhatsAppReviewService _whatsAppReviews;
    private readonly AuditLogService _audit;

    public ApplicationsController(
        ECertDbContext db,
        EnrollmentWorkflowService workflow,
        ApplicationsQueryService query,
        ApplicationsImportService import,
        ApplicationsExportService export,
        ApplicationsBulkDecisionService bulk,
        ApplicationMessagingService messaging,
        ApplicationMessagingPolicy messagingPolicy,
        ApplicationWhatsAppReviewService whatsAppReviews,
        AuditLogService audit)
    {
        _db = db;
        _workflow = workflow;
        _query = query;
        _import = import;
        _export = export;
        _bulk = bulk;
        _messaging = messaging;
        _messagingPolicy = messagingPolicy;
        _whatsAppReviews = whatsAppReviews;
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
        int page = 1, int pageSize = PagedResult<Application>.DefaultPageSize,
        int? reviewId = null, bool panel = false)
    {
        if (!CanView) return Forbid();

        if (reviewId is int id)
        {
            var review = await _query.GetDetailsAsync(id);
            if (review == null) return NotFound();
            if (!User.CanAccessCourse(review.Application.CourseId)) return Forbid();

            var reviewUrl = Url.Action(nameof(Index), new { stage, batchId, courseId, search, page, pageSize, reviewId });
            await PopulateDetailsAsync(review.Application, review.TransferBatches, reviewUrl, restoreDecision: !panel);
            if (panel)
            {
                Response.Headers.CacheControl = "no-store";
                return PartialView("_ReviewPanel", review.Application);
            }
            ViewBag.ActiveReview = review.Application;
        }
        else if (panel)
        {
            return BadRequest();
        }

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

    // Keep bookmarked URLs working, but never render a separate details page.
    [HttpGet]
    public IActionResult Details(int id) => CanView
        ? RedirectToAction(nameof(Index), new { reviewId = id })
        : Forbid();

    private async Task PopulateDetailsAsync(Application application, List<CourseBatch> transferBatches, string? returnUrl, bool restoreDecision)
    {
        ViewBag.CanManage = CanManage;
        ViewBag.CanManageEnrollments = CanManageEnrollments;
        ViewBag.CanCompleteBatch = CanManageEnrollments && application.Batch?.Status == BatchStatuses.InProgress;
        ViewBag.TransferBatches = transferBatches;
        ViewBag.CanMessage = CanMessage;
        ViewBag.ReturnUrl = returnUrl;
        if (restoreDecision)
        {
            ViewBag.OpenModal = TempData["OpenModal"];
            ViewBag.DecisionReason = TempData["DecisionReason"];
            ViewBag.DecisionMessage = TempData["DecisionMessage"];
        }
        var id = application.ApplicationId;
        ViewBag.ApplicationId = id;
        ViewBag.MessageChannels = Array.Empty<ApplicationMessageChannelOption>();
        ViewBag.Messages = Array.Empty<ApplicationMessageTimelineItem>();
        if (CanMessage)
        {
            var actor = User.Identity?.Name ?? "System";
            ViewBag.MessageChannels = await _messagingPolicy.GetChannelOptionsAsync(application, application.Student);
            ViewBag.WhatsAppTarget = _whatsAppReviews.ManualTarget(application, actor);
            ViewBag.WhatsAppReviews = await _whatsAppReviews.ReviewsAsync(application, actor);
            ViewBag.Messages = await _messaging.GetTimelineAsync(id);
            if (restoreDecision && TempData["MessageConfirmationId"] is int confirmationId)
                ViewBag.MessageConfirmation = await _messaging.GetMessageAsync(id, confirmationId);
        }
    }

    private async Task<IActionResult> DecisionResultAsync(int id, string? returnUrl, CancellationToken ct,
        bool saved = false, string? warning = null)
    {
        if (Request.Headers["X-Application-Decision-Panel"] != "1")
        {
            if (warning is not null && TempData.Peek("Error") is null) TempData["Error"] = warning;
            return Redirect(SafeReturnUrl(returnUrl) ?? Url.Action(nameof(Index), new { reviewId = id })!);
        }

        Response.Headers.CacheControl = "no-store";
        var review = await _query.GetDetailsAsync(id, ct);
        if (review == null) return NotFound();
        if (!User.CanAccessCourse(review.Application.CourseId)) return Forbid();

        if (saved)
        {
            // Only data crosses back to the origin page on success. The review UI closes there.
            TempData.Remove("MessageConfirmationId");
            return Json(new
            {
                applicationId = id,
                stageLabel = ApplicationStages.Label(review.Application.Stage),
                success = TempData["Success"] as string,
                warning,
                error = TempData["Error"] as string
            });
        }

        // A failed decision keeps its confirmation and entered values available for correction.
        var reviewUrl = Url.Action(nameof(Index), new { reviewId = id });
        await PopulateDetailsAsync(review.Application, review.TransferBatches, reviewUrl, restoreDecision: true);
        ViewBag.DecisionPanelError = TempData["Error"] as string;
        return PartialView("_ReviewPanel", review.Application);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Approve(int id, string? returnUrl,
        bool? sendMessage = null, string? messageChannel = null,
        string? messageTemplate = null, string? messageBody = null,
        bool acknowledgeUnverified = false, bool whatsAppAttested = false, string? whatsAppTarget = null,
        CancellationToken ct = default)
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
            return await DecisionResultAsync(id, returnUrl, ct);
        }

        string? warning = null;
        try
        {
            // An explicit choice uses only the optional message, never a second automatic notice.
            var result = await _workflow.ApproveAsync(id, User.Identity?.Name ?? "admin", ct, notifyApplicant: sendMessage is null);
            if (result.Stage == ApplicationStages.Waitlisted)
            {
                warning = "الدفعة ممتلئة؛ لم يُحجز مقعد ولم تُصدر فاتورة، وبقي الطلب في قائمة الانتظار.";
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
            return await DecisionResultAsync(id, returnUrl, ct);
        }

        await TrySendDecisionMessageAsync(id, sendMessage == true, messageChannel, messageTemplate, messageBody, whatsAppAttested, whatsAppTarget, ct);
        return await DecisionResultAsync(id, returnUrl, ct, saved: true, warning: warning);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Cancel(int id, string? reason, string? returnUrl,
        bool? sendMessage = null, string? messageChannel = null,
        string? messageTemplate = null, string? messageBody = null, bool whatsAppAttested = false,
        string? whatsAppTarget = null, CancellationToken ct = default)
    {
        if (!CanManage) return Forbid();

        var application = await _db.Applications.FirstOrDefaultAsync(a => a.ApplicationId == id);
        if (application == null) return NotFound();
        if (!User.CanAccessCourse(application.CourseId)) return Forbid();

        try
        {
            await _workflow.CancelAsync(id, User.Identity?.Name ?? "admin", reason?.Trim(), ct, notifyApplicant: sendMessage is null);
            TempData["Success"] = "تم إلغاء الطلب وتحرير المقعد إن كان محجوزاً.";
        }
        catch (InvalidOperationException ex)
        {
            TempData["Error"] = ex.Message;
            TempData["OpenModal"] = "cancel";
            TempData["DecisionReason"] = reason;
            TempData["DecisionMessage"] = messageBody;
            return await DecisionResultAsync(id, returnUrl, ct);
        }

        await TrySendDecisionMessageAsync(id, sendMessage == true, messageChannel, messageTemplate, messageBody, whatsAppAttested, whatsAppTarget, ct);
        return await DecisionResultAsync(id, returnUrl, ct, saved: true);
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

        return Redirect(SafeReturnUrl(returnUrl) ?? Url.Action(nameof(Index), new { reviewId = id })!);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Waitlist(int id, string? returnUrl,
        bool? sendMessage = null, string? messageChannel = null,
        string? messageTemplate = null, string? messageBody = null, bool whatsAppAttested = false,
        string? whatsAppTarget = null, CancellationToken ct = default)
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
            return await DecisionResultAsync(id, returnUrl, ct);
        }

        await TrySendDecisionMessageAsync(id, sendMessage == true, messageChannel, messageTemplate, messageBody, whatsAppAttested, whatsAppTarget, ct);
        return await DecisionResultAsync(id, returnUrl, ct, saved: true);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Reject(int id, string reason, string? returnUrl,
        bool? sendMessage = null, string? messageChannel = null,
        string? messageTemplate = null, string? messageBody = null, bool whatsAppAttested = false,
        string? whatsAppTarget = null, CancellationToken ct = default)
    {
        if (!CanManage) return Forbid();

        var application = await _db.Applications.FirstOrDefaultAsync(a => a.ApplicationId == id);
        if (application == null) return NotFound();
        if (!User.CanAccessCourse(application.CourseId)) return Forbid();

        if (string.IsNullOrWhiteSpace(reason))
        {
            TempData["Error"] = "سبب الرفض مطلوب.";
            TempData["OpenModal"] = "reject";
            TempData["DecisionReason"] = reason;
            TempData["DecisionMessage"] = messageBody;
            return await DecisionResultAsync(id, returnUrl, ct);
        }

        try
        {
            await _workflow.RejectAsync(id, User.Identity?.Name ?? "admin", reason.Trim(), ct, notifyApplicant: sendMessage is null);
            TempData["Success"] = "تم رفض الطلب.";
        }
        catch (InvalidOperationException ex)
        {
            TempData["Error"] = ex.Message;
            TempData["OpenModal"] = "reject";
            TempData["DecisionReason"] = reason;
            TempData["DecisionMessage"] = messageBody;
            return await DecisionResultAsync(id, returnUrl, ct);
        }

        await TrySendDecisionMessageAsync(id, sendMessage == true, messageChannel, messageTemplate, messageBody, whatsAppAttested, whatsAppTarget, ct);
        return await DecisionResultAsync(id, returnUrl, ct, saved: true);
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
        CancellationToken ct, bool whatsAppAttested = false, string? whatsAppTarget = null)
    {
        if (!CanMessage) return Forbid();

        var application = await _db.Applications.AsNoTracking()
            .FirstOrDefaultAsync(a => a.ApplicationId == id, ct);
        if (application is null) return NotFound();
        if (!User.CanAccessCourse(application.CourseId)) return Forbid();

        var result = await _messaging.SendAsync(
            id, channel, messageBody, template, User.Identity?.Name ?? "System",
            User.AllowedCourseIds(), ct, StaffCheck(whatsAppAttested, whatsAppTarget));
        ApplyMessageResult(result);
        return Redirect(SafeReturnUrl(returnUrl) ?? Url.Action(nameof(Index), new { reviewId = id })!);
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
        return Redirect(SafeReturnUrl(returnUrl) ?? Url.Action(nameof(Index), new { reviewId = id })!);
    }

    /// <summary>
    /// Sends the optional decision message after the decision transaction committed. A delivery
    /// failure never rolls the decision back: the error is shown and the timeline row can be retried.
    /// </summary>
    private async Task TrySendDecisionMessageAsync(
        int applicationId, bool sendMessage, string? channel, string? template, string? body,
        bool whatsAppAttested, string? whatsAppTarget, CancellationToken ct)
    {
        if (!sendMessage) return;

        if (!CanMessage)
        {
            TempData["Error"] = "تم تنفيذ القرار، لكن لا تملك صلاحية مراسلة المتقدمين.";
            return;
        }

        var result = await _messaging.SendAsync(
            applicationId, channel, body, template, User.Identity?.Name ?? "System",
            User.AllowedCourseIds(), ct, StaffCheck(whatsAppAttested, whatsAppTarget));
        ApplyMessageResult(result);
    }

    private static ApplicationWhatsAppCheck? StaffCheck(bool attested, string? token) =>
        attested ? new ApplicationWhatsAppCheck(token ?? string.Empty) : null;

    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("application-messaging")]
    public async Task<IActionResult> ReviewWhatsApp(int id, int messageId, string token, string decision,
        bool attested, CancellationToken ct, string? returnUrl = null)
    {
        if (!CanMessage) return Forbid();
        var app = await _db.Applications.AsNoTracking().Include(a => a.Student)
            .FirstOrDefaultAsync(a => a.ApplicationId == id, ct);
        if (app is null) return NotFound();
        if (!User.CanAccessCourse(app.CourseId)) return Forbid();
        if (decision is not ("send" or "cancel")) return BadRequest();
        var success = await _whatsAppReviews.DecideAsync(app, messageId, User.Identity?.Name ?? "System",
            token, decision == "send", attested, ct);
        if (success)
            TempData["Success"] = decision == "send" ? "تمت إضافة الرسالة إلى قائمة الإرسال." : "أُلغي إرسال الإشعار. لم يتغيّر قرار الطلب.";
        else
            TempData["Error"] = "لم تُرسل الرسالة. راجع الرقم وحالة الطلب وتأكد من أن إشعار واتساب ما زال متاحًا.";
        return Redirect(SafeReturnUrl(returnUrl) ?? Url.Action(nameof(Index), new { reviewId = id })!);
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
    public IActionResult Create(int? courseId, string? returnUrl, int? studentId)
    {
        // Staff intake now lives in the POS till; keep this route as a bookmark redirect.
        return RedirectToAction("Index", "Pos", new
        {
            mode = "register",
            studentId,
            courseId,
            returnUrl = SafeReturnUrl(returnUrl)
        });
    }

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

}
