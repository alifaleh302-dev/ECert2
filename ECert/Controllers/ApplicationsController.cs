using ECert.Data;
using ECert.Models;
using ECert.Models.ViewModels;
using ECert.Services;
using ECert.Services.Excel;
using ECert.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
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

    public ApplicationsController(
        ECertDbContext db,
        EnrollmentWorkflowService workflow,
        ApplicationsQueryService query,
        ApplicationsImportService import,
        ApplicationsExportService export,
        ApplicationsBulkDecisionService bulk)
    {
        _db = db;
        _workflow = workflow;
        _query = query;
        _import = import;
        _export = export;
        _bulk = bulk;
    }

    private bool HasPermission(string permission) =>
        User.HasClaim(c => c.Type == "Permission" && c.Value == permission);

    private bool CanView => User.HasAnyPermission(
        AdminPermissions.ManageApplications, AdminPermissions.ViewApplications,
        AdminPermissions.ManageRegistrations, AdminPermissions.ViewRegistrations);

    private bool CanManage => HasPermission(AdminPermissions.ManageApplications);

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
        return View(model.Application);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Approve(int id, string? returnUrl)
    {
        if (!CanManage) return Forbid();

        var application = await _db.Applications.FirstOrDefaultAsync(a => a.ApplicationId == id);
        if (application == null) return NotFound();
        if (!User.CanAccessCourse(application.CourseId)) return Forbid();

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
        }

        return Redirect(SafeReturnUrl(returnUrl) ?? Url.Action(nameof(Details), new { id })!);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> StartReview(int id, string? returnUrl)
    {
        if (!CanManage) return Forbid();

        var application = await _db.Applications.FirstOrDefaultAsync(a => a.ApplicationId == id);
        if (application == null) return NotFound();
        if (!User.CanAccessCourse(application.CourseId)) return Forbid();

        try
        {
            await _workflow.StartReviewAsync(id, User.Identity?.Name ?? "admin");
            TempData["Success"] = "تم نقل الطلب إلى قيد المراجعة.";
        }
        catch (InvalidOperationException ex)
        {
            TempData["Error"] = ex.Message;
        }

        return Redirect(SafeReturnUrl(returnUrl) ?? Url.Action(nameof(Details), new { id })!);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Cancel(int id, string? reason, string? returnUrl)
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
        }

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
    public async Task<IActionResult> Waitlist(int id, string? returnUrl)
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
        }

        return Redirect(SafeReturnUrl(returnUrl) ?? Url.Action(nameof(Details), new { id })!);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Reject(int id, string reason, string? returnUrl)
    {
        if (!CanManage) return Forbid();

        if (string.IsNullOrWhiteSpace(reason))
        {
            TempData["Error"] = "سبب الرفض مطلوب.";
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
        }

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

    [HttpGet]
    public async Task<IActionResult> Create(int? courseId, string? returnUrl)
    {
        if (!CanManage) return Forbid();

        var model = new TraineeFormViewModel
        {
            CourseId = courseId,
            ReturnUrl = SafeReturnUrl(returnUrl)
        };
        await BuildTraineeFormAsync(model);
        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(TraineeFormViewModel model)
    {
        if (!CanManage) return Forbid();

        model.ReturnUrl = SafeReturnUrl(model.ReturnUrl);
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
    }

    private static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private sealed record AcademicChain(University University, College College,
        AcademicSpecialization Specialization, string Level);
}
