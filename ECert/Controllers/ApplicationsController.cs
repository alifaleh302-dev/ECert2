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
    private readonly AuditLogService _audit;

    public ApplicationsController(ECertDbContext db, EnrollmentWorkflowService workflow, AuditLogService audit)
    {
        _db = db;
        _workflow = workflow;
        _audit = audit;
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

        var filtered = ApplyFilters(_db.Applications.AsNoTracking(), stage, batchId, courseId, search);
        var applications = await filtered
            .Include(a => a.Student)
            .Include(a => a.Batch)
            .Include(a => a.Course)
            .Include(a => a.Enrollment)!.ThenInclude(r => r!.Invoice)
            .AsSplitQuery()
            .OrderByDescending(a => a.SubmittedAt)
            .ThenByDescending(a => a.ApplicationId)
            .ToPagedResultAsync(filtered, page, pageSize);

        ViewBag.Stage = stage;
        ViewBag.BatchId = batchId;
        ViewBag.CourseId = courseId;
        ViewBag.Search = search;
        ViewBag.CanManage = CanManage;
        ViewBag.CanManageEnrollments = CanManageEnrollments;
        ViewBag.Batches = await BatchPickerAsync();
        ViewBag.Courses = await CoursePickerAsync();
        ViewBag.Counts = await CountsAsync(User.AllowedCourseIds());
        return View(applications);
    }

    public async Task<IActionResult> Details(int id)
    {
        if (!CanView) return Forbid();

        var application = await _db.Applications
            .AsNoTracking()
            .Include(a => a.Student)
            .Include(a => a.Batch)
            .Include(a => a.Course)
            .Include(a => a.Fees)
            .Include(a => a.Enrollment)!.ThenInclude(r => r!.Invoice)
            .AsSplitQuery()
            .FirstOrDefaultAsync(a => a.ApplicationId == id);

        if (application == null) return NotFound();
        if (!User.CanAccessCourse(application.CourseId)) return Forbid();

        ViewBag.CanManage = CanManage;
        ViewBag.CanManageEnrollments = CanManageEnrollments;
        ViewBag.CanCompleteBatch = CanManageEnrollments &&
            application.Batch?.Status == BatchStatuses.InProgress;
        ViewBag.TransferBatches = application.BatchId > 0
            ? await TransferBatchPickerAsync(application.CourseId, application.BatchId)
            : new List<CourseBatch>();
        return View(application);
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

        var selectedIds = (ids ?? Array.Empty<int>()).Where(id => id > 0).Distinct().ToList();
        if (selectedIds.Count == 0)
        {
            TempData["Error"] = "اختر طلباً واحداً على الأقل قبل تنفيذ الإجراء.";
            return ReturnTo(returnUrl, nameof(Index));
        }

        var actionKey = action?.Trim().ToLowerInvariant();
        if (actionKey is not ("approve" or "reject"))
        {
            TempData["Error"] = "الإجراء المطلوب غير صالح.";
            return ReturnTo(returnUrl, nameof(Index));
        }

        var query = _db.Applications
            .Include(a => a.Batch)
            .Include(a => a.Course)
            .Where(a => selectedIds.Contains(a.ApplicationId));

        if (User.AllowedCourseIds() is { } allowed)
            query = query.Where(a => allowed.Contains(a.CourseId));

        var selected = await query.ToListAsync();

        // Bulk decisions are limited to the stages that still accept a decision, so a stale
        // selection can never reopen or overwrite an already decided application.
        var eligible = selected
            .Where(a => a.Stage is ApplicationStages.Submitted or ApplicationStages.UnderReview or ApplicationStages.Waitlisted)
            .ToList();
        var skipped = selectedIds.Count - eligible.Count;

        if (eligible.Count == 0)
        {
            TempData["Error"] = "لم يُنفذ أي إجراء؛ الطلبات المحددة تمت معالجتها مسبقاً أو لم تعد مؤهلة.";
            return ReturnTo(returnUrl, nameof(Index));
        }

        var processedBy = User.Identity?.Name ?? "System";
        var changed = 0;
        var full = 0;
        var failed = 0;
        var reason = string.IsNullOrWhiteSpace(note) ? "تم الرفض ضمن إجراء جماعي" : note.Trim();

        foreach (var application in eligible)
        {
            try
            {
                if (actionKey == "approve")
                {
                    var result = await _workflow.ApproveAsync(application.ApplicationId, processedBy);
                    if (result.Stage == ApplicationStages.Waitlisted)
                    {
                        full++;
                        continue;
                    }
                }
                else
                {
                    await _workflow.RejectAsync(application.ApplicationId, processedBy, reason);
                }

                changed++;
            }
            catch (InvalidOperationException)
            {
                failed++;
            }
        }

        await _audit.LogAsync(processedBy, "BulkAction", "Application", null, null,
            $"Action: {actionKey}; Changed: {changed}; Skipped: {skipped}; Full: {full}; Failed: {failed}");

        var actionLabel = actionKey == "approve" ? "قبول" : "رفض";
        var summary = new List<string> { $"تم {actionLabel} {changed} طلب/طلبات" };
        if (skipped > 0) summary.Add($"وتجاوز {skipped} طلب/طلبات تمت معالجتها مسبقاً");
        if (full > 0) summary.Add($"وترك {full} طلب/طلبات لامتلاء الدفعة");
        if (failed > 0) summary.Add($"وفشل {failed} طلب/طلبات");

        if (changed == 0)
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
        var model = await BuildRegistrationImportPageViewModelAsync(new RegistrationImportPageViewModel());
        return View(model);
    }

    [HttpGet]
    public async Task<IActionResult> DownloadImportTemplate(int? courseId)
    {
        if (!CanManage) return Forbid();

        var course = courseId.HasValue
            ? await _db.Courses.AsNoTracking().FirstOrDefaultAsync(c => c.CourseId == courseId.Value)
            : null;
        if (course != null && !User.CanAccessCourse(course.CourseId)) return Forbid();
        var requiresAcademic = course?.RequiresAcademicDetails == true;

        var headers = new List<string>
        {
            "الاسم بالعربية", "الاسم بالإنجليزية", "الجنس", "الهاتف", "الدولة", "البريد الإلكتروني", "كيف سمعت عنا"
        };
        if (requiresAcademic)
            headers.AddRange(["الجامعة", "الكلية", "التخصص", "المستوى الدراسي"]);

        using var export = new ExcelExport("طلبات الالتحاق", [.. headers]);
        export.WriteSampleRow(
            "محمد أحمد", "Mohammed Ahmed", "ذكر", "0551234567", "السعودية",
            "m.ahmed@example.com", "تسجيل حضوري");

        if (requiresAcademic)
            export.WriteSampleRow("", "", "", "", "", "", "",
                "اسم الجامعة كما هو في النظام", "اسم الكلية كما هو في النظام",
                "اسم التخصص كما هو في النظام", "المستوى الدراسي كما هو في النظام");

        return export.Build("applications-import-template", course is null ? null : $"course-{course.CourseId}");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(10_000_000)]
    public async Task<IActionResult> Import(RegistrationImportPageViewModel model)
    {
        if (!CanManage) return Forbid();
        model = await BuildRegistrationImportPageViewModelAsync(model);

        if (!model.CourseId.HasValue)
        {
            ModelState.AddModelError(nameof(model.CourseId), "اختر الدورة أولاً.");
            return View(model);
        }

        if (!User.CanAccessCourse(model.CourseId.Value))
        {
            ModelState.AddModelError(nameof(model.CourseId), "لا تملك صلاحية إدارة هذه الدورة.");
            return View(model);
        }

        var course = await _db.Courses.AsNoTracking().FirstOrDefaultAsync(c => c.CourseId == model.CourseId.Value);
        if (course == null)
        {
            ModelState.AddModelError(nameof(model.CourseId), "الدورة المحددة غير موجودة.");
            return View(model);
        }

        if (!model.BatchId.HasValue)
        {
            ModelState.AddModelError(nameof(model.BatchId), "اختر الدفعة المستهدفة.");
            return View(model);
        }

        var batch = await _db.CourseBatches.AsNoTracking().FirstOrDefaultAsync(b => b.BatchId == model.BatchId.Value);
        if (batch == null || batch.CourseId != course.CourseId)
        {
            ModelState.AddModelError(nameof(model.BatchId), "الدفعة المختارة لا تنتمي إلى الدورة.");
            return View(model);
        }

        if (batch.Status is BatchStatuses.Draft or BatchStatuses.Cancelled or BatchStatuses.Completed)
        {
            ModelState.AddModelError(nameof(model.BatchId), "لا يمكن الاستيراد إلى دفعة مسودة أو ملغاة أو منتهية.");
            return View(model);
        }

        if (model.ImportStatus is not ("Pending" or "Accepted"))
        {
            ModelState.AddModelError(nameof(model.ImportStatus), "اختر حالة صالحة بعد الاستيراد.");
            return View(model);
        }

        if (ExcelImport.ValidateUpload(model.File) is { } uploadError)
        {
            ModelState.AddModelError(nameof(model.File), uploadError);
            return View(model);
        }

        try
        {
            await using var stream = model.File!.OpenReadStream();
            var preview = await BuildRegistrationImportPreviewAsync(stream, course, batch, model.ImportStatus);
            preview.CreatedAtUtc = DateTime.UtcNow;
            preview.Token = ExcelPreviewStore.Save("ecert-application-imports", preview);
            model.Preview = preview;
            return View(model);
        }
        catch (ExcelImportException ex)
        {
            ModelState.AddModelError(nameof(model.File), ex.Message);
            return View(model);
        }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ConfirmImport(string token)
    {
        if (!CanManage) return Forbid();

        var preview = ExcelPreviewStore.Take<RegistrationImportPreview>("ecert-application-imports", token);
        if (preview is null)
        {
            TempData["Error"] = "انتهت صلاحية المعاينة. ارفع الملف مرة أخرى.";
            return RedirectToAction(nameof(Import));
        }

        if (ExcelPreviewStore.IsExpired(preview.CreatedAtUtc) || preview.InvalidRows > 0 || preview.ValidRows == 0)
        {
            TempData["Error"] = "لا يمكن اعتماد الملف. يجب معالجة جميع الأخطاء أولاً.";
            return RedirectToAction(nameof(Import));
        }

        var course = await _db.Courses.AsNoTracking().FirstOrDefaultAsync(c => c.CourseId == preview.CourseId);
        if (course == null)
        {
            TempData["Error"] = "الدورة المحددة لم تعد موجودة.";
            return RedirectToAction(nameof(Import));
        }
        if (!User.CanAccessCourse(course.CourseId))
        {
            TempData["Error"] = "لا تملك صلاحية إدارة هذه الدورة.";
            return RedirectToAction(nameof(Import));
        }

        var batch = await _db.CourseBatches.AsNoTracking().FirstOrDefaultAsync(b => b.BatchId == preview.BatchId);
        if (batch == null || batch.CourseId != course.CourseId)
        {
            TempData["Error"] = "الدفعة المحددة لم تعد متاحة.";
            return RedirectToAction(nameof(Import));
        }

        var processedBy = User.Identity?.Name ?? "System";
        var created = 0;
        var approved = 0;
        var waitlisted = 0;
        var failed = 0;

        foreach (var row in preview.Rows)
        {
            var profile = new StudentProfile
            {
                FullNameArabic = row.FullNameArabic,
                FullNameEnglish = row.FullNameEnglish,
                Gender = row.Gender,
                Phone = row.NormalizedPhone!,
                Email = string.IsNullOrWhiteSpace(row.Email) ? null : row.Email.Trim(),
                HeardFrom = string.IsNullOrWhiteSpace(row.HeardFrom) ? "استيراد Excel" : row.HeardFrom.Trim(),
                UniversityId = row.UniversityId,
                CollegeId = row.CollegeId,
                AcademicSpecializationId = row.AcademicSpecializationId,
                AcademicLevel = string.IsNullOrWhiteSpace(row.AcademicLevel) ? null : row.AcademicLevel.Trim(),
                UniversityNameSnapshot = string.IsNullOrWhiteSpace(row.University) ? null : row.University.Trim(),
                CollegeNameSnapshot = string.IsNullOrWhiteSpace(row.College) ? null : row.College.Trim(),
                SpecializationNameSnapshot = string.IsNullOrWhiteSpace(row.Specialization) ? null : row.Specialization.Trim()
            };

            try
            {
                var application = await _workflow.SubmitAsync(new ApplicationSubmission
                {
                    BatchId = batch.BatchId,
                    Profile = profile,
                    Source = ApplicationSources.Import,
                    CreatedBy = processedBy,
                    BypassRegistrationWindow = true
                });
                created++;

                if (preview.ImportStatus == "Accepted")
                {
                    var result = await _workflow.ApproveAsync(application.ApplicationId, processedBy);
                    if (result.Stage == ApplicationStages.Waitlisted)
                        waitlisted++;
                    else
                        approved++;
                }
            }
            catch (InvalidOperationException)
            {
                failed++;
            }
        }

        await _audit.LogAsync(processedBy, "BulkCreate", "Application", null, null,
            $"Imported {created} applications into batch {preview.BatchId} with status {preview.ImportStatus}; " +
            $"approved {approved}; waitlisted {waitlisted}; failed {failed}");

        var summary = new List<string> { $"تم استيراد {created} طلب/طلبات" };
        if (approved > 0) summary.Add($"واعتماد {approved}");
        if (waitlisted > 0) summary.Add($"وترك {waitlisted} في قائمة الانتظار لامتلاء الدفعة");
        if (failed > 0) summary.Add($"وفشل {failed} صف/صفوف");

        if (created == 0)
            TempData["Error"] = "فشل الاستيراد، ولم يُحفظ أي طلب.";
        else
            TempData["Success"] = string.Join("، ", summary) + ".";

        return RedirectToAction(nameof(Index), new { courseId = preview.CourseId, batchId = preview.BatchId });
    }

    [HttpGet]
    public async Task<IActionResult> ExportXlsx(string? stage, int? batchId, int? courseId, string? search)
    {
        if (!CanView) return Forbid();

        var query = _db.Applications
            .AsNoTracking()
            .Include(a => a.Student)
            .Include(a => a.Batch)
            .Include(a => a.Course)
            .Include(a => a.Enrollment)!.ThenInclude(r => r!.Invoice)
            .AsSplitQuery()
            .AsQueryable();
        query = ApplyFilters(query, stage, batchId, courseId, search);
        var list = await query.OrderByDescending(a => a.SubmittedAt).ThenByDescending(a => a.ApplicationId).ToListAsync();

        using var export = new ExcelExport("طلبات الالتحاق",
            "رقم الطلب", "الاسم", "الهاتف", "الدورة", "الدفعة", "المرحلة", "المصدر",
            "تاريخ التقديم", "القيد", "حالة القيد", "الفاتورة");

        foreach (var application in list)
        {
            export.WriteRow(
                application.ApplicationNumber,
                application.Student?.FullName ?? application.SubmittedFullNameArabic,
                application.Student?.Phone ?? application.SubmittedPhone,
                application.Course?.CourseNameArabic,
                application.Batch?.BatchCode,
                ApplicationStages.Label(application.Stage),
                ApplicationSources.Label(application.Source),
                application.SubmittedAt.ToString("yyyy-MM-dd HH:mm"),
                application.Enrollment?.RequestNumber,
                application.Enrollment is null ? null : EnrollmentStatuses.Label(application.Enrollment.Status),
                application.Enrollment?.Invoice?.InvoiceNumber);
        }

        return export.Build("applications");
    }

    private IQueryable<Application> ApplyFilters(
        IQueryable<Application> query, string? stage, int? batchId, int? courseId, string? search)
    {
        if (User.AllowedCourseIds() is { } allowed)
            query = query.Where(a => allowed.Contains(a.CourseId));

        if (!string.IsNullOrWhiteSpace(stage))
            query = query.Where(a => a.Stage == stage);

        if (batchId.HasValue)
            query = query.Where(a => a.BatchId == batchId.Value);

        if (courseId.HasValue)
            query = query.Where(a => a.CourseId == courseId.Value);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(a =>
                a.ApplicationNumber.Contains(term) ||
                (a.Student != null && (a.Student.FullName.Contains(term) || a.Student.Phone.Contains(term))));
        }

        return query;
    }

    private async Task<Dictionary<string, int>> CountsAsync(IReadOnlyCollection<int>? allowed)
    {
        var query = _db.Applications.AsQueryable();
        if (allowed != null)
            query = query.Where(a => allowed.Contains(a.CourseId));

        var counts = await query
            .GroupBy(a => a.Stage)
            .Select(g => new { Stage = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Stage, x => x.Count);

        foreach (var stage in new[]
                 {
                     ApplicationStages.Submitted, ApplicationStages.UnderReview, ApplicationStages.Waitlisted,
                     ApplicationStages.Approved, ApplicationStages.Enrolled, ApplicationStages.Rejected,
                     ApplicationStages.Withdrawn, ApplicationStages.Expired, ApplicationStages.Cancelled
                 })
            counts.TryAdd(stage, 0);

        return counts;
    }

    private async Task<List<CourseBatch>> BatchPickerAsync()
    {
        var query = _db.CourseBatches.AsNoTracking().Include(b => b.Course).AsQueryable();
        if (User.AllowedCourseIds() is { } allowed)
            query = query.Where(b => allowed.Contains(b.CourseId));

        return await query.OrderByDescending(b => b.StartDate ?? b.CreatedAt).Take(200).ToListAsync();
    }

    private async Task<List<Course>> CoursePickerAsync()
    {
        var query = _db.Courses.AsNoTracking().AsQueryable();
        if (User.AllowedCourseIds() is { } allowed)
            query = query.Where(c => allowed.Contains(c.CourseId));

        return await query.OrderBy(c => c.CourseNameArabic).ToListAsync();
    }

    private async Task<List<CourseBatch>> TransferBatchPickerAsync(int courseId, int currentBatchId)
    {
        return await _db.CourseBatches
            .AsNoTracking()
            .Where(b => b.CourseId == courseId &&
                        b.BatchId != currentBatchId &&
                        b.Status != BatchStatuses.Draft &&
                        b.Status != BatchStatuses.Cancelled &&
                        b.Status != BatchStatuses.Completed)
            .OrderBy(b => b.StartDate ?? DateTime.MaxValue)
            .ThenBy(b => b.BatchCode)
            .ToListAsync();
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

    private async Task<RegistrationImportPageViewModel> BuildRegistrationImportPageViewModelAsync(RegistrationImportPageViewModel model)
    {
        model.Courses = await _db.Courses
            .AsNoTracking()
            .Where(c => c.Status != "Archived")
            .InScope(User)
            .OrderBy(c => c.CourseNameArabic ?? c.CourseName)
            .Select(c => new RegistrationImportCourseOption
            {
                CourseId = c.CourseId,
                CourseName = (c.CourseNameArabic ?? c.CourseName) + (c.CourseNameEnglish != null ? $" / {c.CourseNameEnglish}" : string.Empty),
                RequiresAcademicDetails = c.RequiresAcademicDetails
            })
            .ToListAsync();

        if (model.CourseId.HasValue)
            model.CourseRequiresAcademicDetails = model.Courses
                .FirstOrDefault(c => c.CourseId == model.CourseId.Value)?.RequiresAcademicDetails == true;

        var courseIds = model.Courses.Select(c => c.CourseId).ToList();
        model.Batches = await _db.CourseBatches
            .AsNoTracking()
            .Where(b => courseIds.Contains(b.CourseId) &&
                        (model.CourseId == null || b.CourseId == model.CourseId.Value) &&
                        b.Status != BatchStatuses.Draft &&
                        b.Status != BatchStatuses.Cancelled &&
                        b.Status != BatchStatuses.Completed)
            .OrderBy(b => b.StartDate ?? DateTime.MaxValue)
            .ThenBy(b => b.BatchCode)
            .ToListAsync();

        return model;
    }

    private async Task<RegistrationImportPreview> BuildRegistrationImportPreviewAsync(
        Stream stream, Course course, CourseBatch batch, string importStatus)
    {
        var preview = new RegistrationImportPreview
        {
            CourseId = course.CourseId,
            CourseName = course.CourseNameArabic ?? course.CourseName,
            BatchId = batch.BatchId,
            BatchCode = batch.BatchCode,
            ImportStatus = importStatus,
            CourseRequiresAcademicDetails = course.RequiresAcademicDetails
        };

        using var import = ExcelImport.Open(stream, ExcelColumns.RegistrationAliases);
        var missing = import.MissingColumns([ExcelColumns.FullNameArabic, ExcelColumns.FullNameEnglish, ExcelColumns.Gender, ExcelColumns.Phone]);
        if (missing.Count > 0)
            throw new ExcelImportException($"أعمدة مفقودة في الملف: {string.Join("، ", missing.Select(DisplayRegistrationColumn))}");

        var countries = await _db.PhoneCountries.AsNoTracking().Where(c => c.IsActive).ToListAsync();
        var countryByName = countries.ToDictionary(c => NormalizeLookup(c.CountryName), c => c);
        var countryByCode = countries.ToDictionary(c => NormalizeLookup(c.CountryCode), c => c);

        var universities = await _db.Universities.AsNoTracking().Where(u => u.IsActive).ToListAsync();
        var colleges = await _db.Colleges.AsNoTracking().Where(c => c.IsActive).ToListAsync();
        var specializations = await _db.AcademicSpecializations.AsNoTracking().Where(s => s.IsActive).ToListAsync();
        var levelOptions = await _db.AcademicLevelOptions.AsNoTracking().Where(l => l.IsActive).ToListAsync();

        var seenPhones = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var rowNumber = ExcelImport.FirstDataRow; rowNumber <= import.LastRow; rowNumber++)
        {
            var row = new RegistrationImportRow { RowNumber = rowNumber };
            row.FullNameArabic = import.Text(rowNumber, ExcelColumns.FullNameArabic);
            row.FullNameEnglish = import.Text(rowNumber, ExcelColumns.FullNameEnglish);
            row.Gender = ExcelLabels.ParseGender(import.OptionalText(rowNumber, ExcelColumns.Gender));
            row.Phone = import.Text(rowNumber, ExcelColumns.Phone);
            row.Country = import.OptionalText(rowNumber, ExcelColumns.Country);
            row.Email = import.OptionalText(rowNumber, ExcelColumns.Email);
            row.HeardFrom = import.OptionalText(rowNumber, ExcelColumns.HeardFrom);
            row.University = import.OptionalText(rowNumber, ExcelColumns.University);
            row.College = import.OptionalText(rowNumber, ExcelColumns.College);
            row.Specialization = import.OptionalText(rowNumber, ExcelColumns.Specialization);
            row.AcademicLevel = import.OptionalText(rowNumber, ExcelColumns.AcademicLevel);

            if (string.IsNullOrWhiteSpace(row.FullNameArabic)) row.Errors.Add("الاسم بالعربية مطلوب.");
            if (string.IsNullOrWhiteSpace(row.FullNameEnglish)) row.Errors.Add("الاسم بالإنجليزية مطلوب.");
            if (row.FullNameArabic.Length > 100) row.Errors.Add("الاسم بالعربية يتجاوز 100 حرف.");
            if (row.FullNameEnglish.Length > 100) row.Errors.Add("الاسم بالإنجليزية يتجاوز 100 حرف.");
            if (row.Gender is not ("Male" or "Female")) row.Errors.Add("الجنس يجب أن يكون ذكر أو أنثى.");

            var phoneResult = NormalizeImportedPhone(row.Phone, row.Country, countryByName, countryByCode);
            if (!phoneResult.IsValid)
            {
                row.Errors.Add(phoneResult.ErrorMessage!);
            }
            else
            {
                row.NormalizedPhone = phoneResult.NormalizedPhone;
                if (!seenPhones.Add(row.NormalizedPhone!))
                    row.Errors.Add("رقم الهاتف مكرر داخل الملف لنفس الدورة");
            }

            if (!string.IsNullOrWhiteSpace(row.Email) && !row.Email.Contains('@'))
                row.Errors.Add("البريد الإلكتروني غير صحيح");

            var requiresAcademic = course.RequiresAcademicDetails
                || !string.IsNullOrWhiteSpace(row.University)
                || !string.IsNullOrWhiteSpace(row.College)
                || !string.IsNullOrWhiteSpace(row.Specialization)
                || !string.IsNullOrWhiteSpace(row.AcademicLevel);

            if (requiresAcademic)
            {
                if (string.IsNullOrWhiteSpace(row.University)) row.Errors.Add("اسم الجامعة مطلوب لهذه الدورة");
                if (string.IsNullOrWhiteSpace(row.College)) row.Errors.Add("اسم الكلية مطلوب لهذه الدورة");
                if (string.IsNullOrWhiteSpace(row.Specialization)) row.Errors.Add("اسم التخصص مطلوب لهذه الدورة");
                if (string.IsNullOrWhiteSpace(row.AcademicLevel)) row.Errors.Add("المستوى الدراسي مطلوب لهذه الدورة");

                var university = universities.FirstOrDefault(u => NormalizeLookup(u.UniversityName) == NormalizeLookup(row.University));
                if (university == null)
                {
                    row.Errors.Add("الجامعة غير موجودة أو غير نشطة");
                }
                else
                {
                    row.UniversityId = university.UniversityId;
                    var college = colleges.FirstOrDefault(c => c.UniversityId == university.UniversityId && NormalizeLookup(c.CollegeName) == NormalizeLookup(row.College));
                    if (college == null)
                    {
                        row.Errors.Add("الكلية غير موجودة أو لا تنتمي إلى الجامعة المحددة");
                    }
                    else
                    {
                        row.CollegeId = college.CollegeId;
                        var specialization = specializations.FirstOrDefault(s => s.CollegeId == college.CollegeId && NormalizeLookup(s.SpecializationName) == NormalizeLookup(row.Specialization));
                        if (specialization == null)
                        {
                            row.Errors.Add("التخصص غير موجود أو لا ينتمي إلى الكلية المحددة");
                        }
                        else
                        {
                            row.AcademicSpecializationId = specialization.AcademicSpecializationId;
                            var levelMatch = levelOptions.Any(l => l.AcademicSpecializationId == specialization.AcademicSpecializationId && NormalizeLookup(l.LevelName) == NormalizeLookup(row.AcademicLevel));
                            if (!levelMatch)
                                row.Errors.Add("المستوى الدراسي غير متاح لهذا التخصص");
                        }
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(row.NormalizedPhone))
            {
                var duplicateApplication = await _db.Applications.AsNoTracking().AnyAsync(a =>
                    a.BatchId == batch.BatchId &&
                    a.SubmittedPhone == row.NormalizedPhone &&
                    a.Stage != ApplicationStages.Rejected &&
                    a.Stage != ApplicationStages.Withdrawn &&
                    a.Stage != ApplicationStages.Expired &&
                    a.Stage != ApplicationStages.Cancelled);
                if (duplicateApplication)
                    row.Errors.Add("يوجد طلب قائم بهذا الرقم لهذه الدفعة بالفعل");
            }

            preview.Rows.Add(row);
        }

        preview.TotalRows = preview.Rows.Count;
        preview.ValidRows = preview.Rows.Count(r => r.IsValid);
        preview.InvalidRows = preview.TotalRows - preview.ValidRows;
        return preview;
    }

    private static string DisplayRegistrationColumn(string key) => key switch
    {
        ExcelColumns.FullNameArabic => "الاسم بالعربية",
        ExcelColumns.FullNameEnglish => "الاسم بالإنجليزية",
        ExcelColumns.Gender => "الجنس",
        ExcelColumns.Phone => "الهاتف",
        _ => key
    };

    private static string NormalizeLookup(string? value)
        => (value ?? string.Empty).Trim().ToUpperInvariant();

    private static (bool IsValid, string? NormalizedPhone, string? ErrorMessage) NormalizeImportedPhone(
        string rawPhone,
        string? rawCountry,
        IReadOnlyDictionary<string, PhoneCountry> countryByName,
        IReadOnlyDictionary<string, PhoneCountry> countryByCode)
    {
        if (string.IsNullOrWhiteSpace(rawPhone))
            return (false, null, "رقم الهاتف مطلوب");

        var phone = rawPhone.Trim().Replace(" ", string.Empty).Replace("-", string.Empty);
        PhoneCountry? country = null;
        if (!string.IsNullOrWhiteSpace(rawCountry))
        {
            var key = NormalizeLookup(rawCountry);
            if (!countryByName.TryGetValue(key, out country) && !countryByCode.TryGetValue(key, out country))
                return (false, null, "الدولة/مفتاح الدولة غير موجود في الإعدادات");
        }

        if (phone.StartsWith('+'))
        {
            if (phone.Count(ch => ch == '+') > 1 || !phone[1..].All(char.IsDigit))
                return (false, null, "رقم الهاتف الدولي غير صالح");
            if (country != null && !phone.StartsWith(country.CountryCode, StringComparison.OrdinalIgnoreCase))
                return (false, null, "رقم الهاتف لا يطابق مفتاح الدولة المحدد");
            return (true, phone, null);
        }

        if (country == null)
            return (false, null, "أدخل الدولة أو استخدم رقم هاتف يبدأ بـ +");

        if (phone.StartsWith('0'))
            phone = phone[1..];
        if (!phone.All(char.IsDigit))
            return (false, null, "رقم الهاتف يجب أن يحتوي على أرقام فقط");
        if (phone.Length < country.MinPhoneLength || phone.Length > country.MaxPhoneLength)
            return (false, null, $"رقم الهاتف يجب أن يكون بين {country.MinPhoneLength} و {country.MaxPhoneLength} أرقام");

        if (!string.IsNullOrWhiteSpace(country.Prefixes))
        {
            var prefixes = country.Prefixes.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (prefixes.Length > 0 && !prefixes.Any(phone.StartsWith))
                return (false, null, $"رقم الهاتف يجب أن يبدأ بأحد البادئات: {string.Join(", ", prefixes)}");
        }

        return (true, $"{country.CountryCode}{phone}", null);
    }

    private static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private sealed record AcademicChain(University University, College College,
        AcademicSpecialization Specialization, string Level);
}
