using System.Text;
using ECert.Data;
using ECert.Models;
using ECert.Models.ViewModels;
using ECert.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ECert.Controllers;

/// <summary>
/// Staff queue for applications whose identity is not resolved. It shows the submitted snapshot,
/// phone verification, internal match suggestions, conflicts and audit history, and exposes the
/// explicit resolution actions. Nothing here is reachable from the guest flow.
/// </summary>
[Authorize]
public class IdentityReviewController : Controller
{
    private readonly ApplicationIdentityService _identity;
    private readonly EnrollmentWorkflowService _workflow;
    private readonly GuestApplicationAccessTokenService _access;
    private readonly StudentMergeService _merge;
    private readonly ECertDbContext _db;

    public IdentityReviewController(
        ApplicationIdentityService identity,
        EnrollmentWorkflowService workflow,
        GuestApplicationAccessTokenService access,
        StudentMergeService merge,
        ECertDbContext db)
    {
        _identity = identity;
        _workflow = workflow;
        _access = access;
        _merge = merge;
        _db = db;
    }

    private bool HasPermission(string permission) =>
        User.HasClaim(c => c.Type == "Permission" && c.Value == permission);

    private bool CanView => User.HasAnyPermission(
        AdminPermissions.ManageApplications, AdminPermissions.ViewApplications,
        AdminPermissions.ManageStudents, AdminPermissions.ViewStudents);

    private bool CanManageApplication => HasPermission(AdminPermissions.ManageApplications);
    private bool CanManageStudents => HasPermission(AdminPermissions.ManageStudents);

    private string? SafeReturnUrl(string? returnUrl) =>
        !string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl) ? returnUrl : null;

    [HttpGet]
    [ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
    public async Task<IActionResult> Index(
        string? search, int? courseId, int? batchId, bool staleOnly = false,
        int page = 1, int pageSize = PagedResult<Application>.DefaultPageSize,
        string? accountStatus = null, bool? phoneVerified = null,
        DateTime? submittedFrom = null, DateTime? submittedTo = null, string? sort = null,
        int? reviewId = null, bool reviewInline = false, bool quickReview = false,
        string? returnUrl = null, CancellationToken cancellationToken = default)
    {
        if (!CanView) return Forbid();

        if (reviewId is int id)
        {
            var review = await _identity.GetDetailsAsync(id, User.AllowedCourseIds(), null, cancellationToken);
            if (review is null) return NotFound();
            ViewBag.InitialReview = review;
            ViewBag.ReviewInline = reviewInline;
            ViewBag.QuickReview = quickReview;
            ViewBag.QuickReturnUrl = quickReview ? SafeReturnUrl(returnUrl) : null;
            var listQuery = QueryString.Create(Request.Query.Where(pair =>
                !new[] { "reviewId", "reviewInline", "quickReview", "returnUrl" }.Contains(pair.Key, StringComparer.OrdinalIgnoreCase)));
            ViewBag.ReviewListUrl = Request.PathBase + Request.Path + listQuery;
        }

        accountStatus = accountStatus is "new" or "matched" or "verified" or "unverified"
            ? accountStatus
            : null;

        if (submittedFrom.HasValue && submittedTo.HasValue &&
            submittedFrom.Value > submittedTo.Value)
        {
            (submittedFrom, submittedTo) = (submittedTo, submittedFrom);
        }

        sort = string.Equals(sort, "newest", StringComparison.OrdinalIgnoreCase)
            ? "newest"
            : "oldest";

        var model = await _identity.GetQueueAsync(
            new IdentityReviewFilter(search, courseId, batchId, staleOnly, page, pageSize,
                accountStatus, phoneVerified, submittedFrom, submittedTo, sort),
            User.AllowedCourseIds());

        ViewBag.Search = search;
        ViewBag.CourseId = courseId;
        ViewBag.BatchId = batchId;
        ViewBag.StaleOnly = staleOnly;
        ViewBag.AccountStatus = accountStatus;
        ViewBag.PhoneVerified = phoneVerified;
        ViewBag.SubmittedFrom = submittedFrom;
        ViewBag.SubmittedTo = submittedTo;
        ViewBag.Sort = sort;
        ViewBag.CanManage = CanManageApplication;
        ViewBag.CanManageStudents = CanManageStudents;
        ViewBag.IsSuperAdmin = User.IsSuperAdmin();
        return View(model);
    }

    // Preserve old bookmarks, but do not render a separate details surface.
    [HttpGet]
    public IActionResult Details(int id) => CanView
        ? RedirectToAction(nameof(Index), new { reviewId = id })
        : Forbid();

    [HttpGet]
    [ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
    public async Task<IActionResult> QueueReview(int id, CancellationToken cancellationToken)
    {
        if (!CanView) return Forbid();

        var model = await _identity.GetDetailsAsync(id, User.AllowedCourseIds(), null, cancellationToken);
        if (model is null) return NotFound();

        ViewBag.CanManage = CanManageApplication;
        ViewBag.CanManageStudents = CanManageStudents;
        return PartialView("_QueueReview", model);
    }

    [HttpGet]
    public async Task<IActionResult> Quick(int? afterId, string? returnUrl = null)
    {
        if (!CanView) return Forbid();

        var nextId = await _identity.GetNextUnresolvedIdAsync(afterId, User.AllowedCourseIds());
        if (nextId is null)
        {
            TempData["Success"] = "لا توجد طلبات هوية غير محلولة الآن.";
            return Redirect(SafeReturnUrl(returnUrl) ?? Url.Action(nameof(Index))!);
        }

        return RedirectToAction(nameof(Index), new { reviewId = nextId.Value, quickReview = true, returnUrl = SafeReturnUrl(returnUrl) });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ConfirmPhone(int id, string? returnUrl)
    {
        if (!CanManageApplication) return Forbid();

        var result = await _identity.ConfirmPhoneAsync(
            id, User.Identity?.Name ?? "admin", User.AllowedCourseIds());
        TempData[result.Ok ? "Success" : "Error"] = result.Ok
            ? "تم تسجيل التحقق من رقم الهاتف."
            : result.Error;
        return Redirect(SafeReturnUrl(returnUrl) ?? Url.Action(nameof(Index), new { reviewId = id })!);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Link(
        int id, int studentId, string? note, bool phoneVerified, string? returnUrl)
    {
        if (!CanManageApplication) return Forbid();

        var result = await _identity.LinkToStudentAsync(
            id, studentId, User.Identity?.Name ?? "admin", note, phoneVerified,
            User.AllowedCourseIds());
        TempData[result.Ok ? "Success" : "Error"] = result.Ok
            ? "تم ربط الطلب بالطالب المختار."
            : result.Error;
        return Redirect(SafeReturnUrl(returnUrl) ?? Url.Action(nameof(Index), new { reviewId = id })!);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateStudent(
        int id, string? note, bool phoneVerified, string? returnUrl)
    {
        if (!CanManageStudents) return Forbid();

        var result = await _identity.CreateStudentAsync(
            id, User.Identity?.Name ?? "admin", note, phoneVerified, User.AllowedCourseIds());
        TempData[result.Ok ? "Success" : "Error"] = result.Ok
            ? "أُنشئ طالب جديد من بيانات الطلب ورُبط به."
            : result.Error;
        return Redirect(SafeReturnUrl(returnUrl) ?? Url.Action(nameof(Index), new { reviewId = id })!);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(int id, string? reason, string? returnUrl)
    {
        if (!CanManageApplication) return Forbid();

        var result = await _identity.SoftDeleteAsync(
            id, User.Identity?.Name ?? "admin", reason, User.AllowedCourseIds());
        TempData[result.Ok ? "Success" : "Error"] = result.Ok
            ? "نُقل الطلب إلى المهملات."
            : result.Error;
        return Redirect(SafeReturnUrl(returnUrl) ?? Url.Action(nameof(Index))!);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> BulkDelete(int[] ids, string? reason, string? returnUrl)
    {
        if (!CanManageApplication) return Forbid();

        var selected = (ids ?? Array.Empty<int>()).Where(id => id > 0).Distinct().Take(100).ToArray();
        if (selected.Length == 0)
        {
            TempData["Error"] = "اختر طلباً واحداً على الأقل للحذف.";
            return Redirect(SafeReturnUrl(returnUrl) ?? Url.Action(nameof(Index))!);
        }

        reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        if (reason is null)
        {
            TempData["Error"] = "أدخل سبب الحذف الجماعي ليبقى الأثر واضحاً في سجل التدقيق.";
            return Redirect(SafeReturnUrl(returnUrl) ?? Url.Action(nameof(Index))!);
        }
        if (reason.Length > 500) reason = reason[..500];

        var deleted = 0;
        var skipped = 0;
        var actor = User.Identity?.Name ?? "admin";
        foreach (var id in selected)
        {
            var result = await _identity.SoftDeleteAsync(
                id, actor, reason, User.AllowedCourseIds());
            if (result.Ok) deleted++;
            else skipped++;
        }

        TempData[deleted > 0 ? "Success" : "Error"] =
            $"نُقل {deleted} طلب/طلبات إلى المهملات" +
            (skipped > 0 ? $"، وتُخطي {skipped} لعدم الأهلية." : ".");
        return Redirect(SafeReturnUrl(returnUrl) ?? Url.Action(nameof(Index))!);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> BulkCreateStudents(
        int[] ids, string? note, bool phoneVerified = false, string? returnUrl = null)
    {
        if (!CanManageStudents) return Forbid();

        var selected = (ids ?? Array.Empty<int>()).Where(id => id > 0).Distinct().Take(100).ToArray();
        if (selected.Length == 0)
        {
            TempData["Error"] = "اختر طلباً واحداً على الأقل لإنشاء الطلاب.";
            return Redirect(SafeReturnUrl(returnUrl) ?? Url.Action(nameof(Index))!);
        }

        if (!phoneVerified)
        {
            TempData["Error"] = "يجب تأكيد التحقق من أرقام الهواتف قبل الإنشاء الجماعي.";
            return Redirect(SafeReturnUrl(returnUrl) ?? Url.Action(nameof(Index))!);
        }

        note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (note is { Length: > 500 }) note = note[..500];

        var created = 0;
        var skipped = 0;
        var actor = User.Identity?.Name ?? "admin";
        foreach (var id in selected)
        {
            var result = await _identity.CreateStudentAsync(
                id, actor, note, phoneVerified, User.AllowedCourseIds());
            if (result.Ok) created++;
            else skipped++;
        }

        TempData[created > 0 ? "Success" : "Error"] =
            $"أُنشئ {created} طالب/طلاب ورُبطوا بطلباتهم" +
            (skipped > 0 ? $"، وتُخطي {skipped}: إما له مطابقة موجودة أو هاتفه غير موثّق." : ".");
        return Redirect(SafeReturnUrl(returnUrl) ?? Url.Action(nameof(Index))!);
    }

    public async Task<IActionResult> Trash(
        string? search, int page = 1, int pageSize = PagedResult<Application>.DefaultPageSize)
    {
        if (!User.IsSuperAdmin()) return Forbid();

        var query = _db.Applications.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.DeletedAt != null);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(a =>
                a.ApplicationNumber.Contains(term) ||
                (a.SubmittedFullNameArabic != null && a.SubmittedFullNameArabic.Contains(term)) ||
                (a.SubmittedPhone != null && a.SubmittedPhone.Contains(term)) ||
                (a.SubmittedEmail != null && a.SubmittedEmail.Contains(term)));
        }

        var pageModel = await query
            .Include(a => a.Course)
            .Include(a => a.Batch)
            .OrderByDescending(a => a.DeletedAt)
            .ThenByDescending(a => a.ApplicationId)
            .ToPagedResultAsync(page, pageSize);

        ViewBag.Search = search;
        return View(pageModel);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Restore(int id, string? returnUrl)
    {
        if (!User.IsSuperAdmin()) return Forbid();

        var result = await _identity.RestoreAsync(id, User.Identity?.Name ?? "admin");
        TempData[result.Ok ? "Success" : "Error"] = result.Ok
            ? "أُعيد الطلب من المهملات."
            : result.Error;
        return Redirect(SafeReturnUrl(returnUrl) ?? Url.Action(nameof(Trash))!);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ExportSelected(int[] ids)
    {
        if (!CanView) return Forbid();

        var selectedIds = (ids ?? Array.Empty<int>()).Where(id => id > 0).Distinct().Take(500).ToArray();
        if (selectedIds.Length == 0)
        {
            TempData["Error"] = "اختر طلباً واحداً على الأقل للتصدير.";
            return RedirectToAction(nameof(Index));
        }

        var query = _db.Applications.AsNoTracking()
            .Include(a => a.Course)
            .Include(a => a.Batch)
            .Where(a => selectedIds.Contains(a.ApplicationId));

        if (User.AllowedCourseIds() is { } allowed)
            query = query.Where(a => allowed.Contains(a.CourseId));

        var applications = await query
            .OrderBy(a => a.SubmittedAt)
            .ThenBy(a => a.ApplicationId)
            .ToListAsync();

        var csv = new StringBuilder();
        csv.AppendLine("ApplicationNumber,NameArabic,NameEnglish,Phone,Email,Gender,University,College,Specialization,Level,Course,Batch,SubmittedAt,Stage,IdentityStatus");
        foreach (var application in applications)
        {
            csv.AppendLine(string.Join(",", new[]
            {
                Csv(application.ApplicationNumber),
                Csv(application.SubmittedFullNameArabic),
                Csv(application.SubmittedFullNameEnglish),
                Csv(application.SubmittedPhone),
                Csv(application.SubmittedEmail),
                Csv(application.SubmittedGender),
                Csv(application.SubmittedUniversityName),
                Csv(application.SubmittedCollegeName),
                Csv(application.SubmittedSpecializationName),
                Csv(application.SubmittedAcademicLevel),
                Csv(application.Course?.CourseNameArabic ?? application.Course?.CourseName),
                Csv(application.Batch?.BatchCode),
                Csv(application.SubmittedAt.ToString("yyyy-MM-dd HH:mm")),
                Csv(ApplicationStages.Label(application.Stage)),
                Csv(ApplicationIdentityStatuses.Label(application.IdentityStatus))
            }));
        }

        var bytes = Encoding.UTF8.GetPreamble()
            .Concat(Encoding.UTF8.GetBytes(csv.ToString()))
            .ToArray();
        return File(bytes, "text/csv; charset=utf-8",
            $"guest-applications-{DateTime.Now:yyyyMMdd-HHmm}.csv");
    }

    private static string Csv(string? value)
    {
        var text = value ?? string.Empty;
        if (text.Length > 0 && "=+-@".Contains(text[0]))
            text = "'" + text;
        return "\"" + text.Replace("\"", "\"\"") + "\"";
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Cancel(int id, string? reason, string? returnUrl)
    {
        if (!CanManageApplication) return Forbid();

        var application = await _db.Applications.AsNoTracking()
            .FirstOrDefaultAsync(a => a.ApplicationId == id);
        if (application is null) return NotFound();
        if (!User.CanAccessCourse(application.CourseId)) return Forbid();

        try
        {
            await _workflow.CancelAsync(id, User.Identity?.Name ?? "admin", reason?.Trim());
            await _access.RevokeForApplicationAsync(id, "staff cancelled");
            TempData["Success"] = "تم إلغاء الطلب.";
        }
        catch (InvalidOperationException ex)
        {
            TempData["Error"] = ex.Message;
        }

        return Redirect(SafeReturnUrl(returnUrl) ?? Url.Action(nameof(Index), new { reviewId = id })!);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Transfer(int id, int targetBatchId, string? returnUrl)
    {
        if (!CanManageApplication) return Forbid();

        var result = await _identity.TransferApplicationAsync(
            id, targetBatchId, User.Identity?.Name ?? "admin", User.AllowedCourseIds());
        TempData[result.Ok ? "Success" : "Error"] = result.Ok
            ? "تم نقل الطلب إلى الدفعة الهدف."
            : result.Error;
        return Redirect(SafeReturnUrl(returnUrl) ?? Url.Action(nameof(Index), new { reviewId = id })!);
    }

    public async Task<IActionResult> Duplicates(int page = 1, int pageSize = PagedResult<Application>.DefaultPageSize)
    {
        if (!CanView) return Forbid();

        var model = await _identity.GetDuplicatesAsync(User.AllowedCourseIds(), page, pageSize);
        ViewBag.CanManageStudents = CanManageStudents;
        return View(model);
    }

    [HttpGet]
    public async Task<IActionResult> MergePreview(int duplicateId, int keeperId)
    {
        if (!CanManageStudents) return Forbid();
        if (!await StudentInScopeAsync(duplicateId) || !await StudentInScopeAsync(keeperId)) return Forbid();

        var preview = await _merge.PreviewAsync(duplicateId, keeperId);
        var names = await _db.Students.AsNoTracking()
            .Where(s => s.StudentId == duplicateId || s.StudentId == keeperId)
            .Select(s => new { s.StudentId, s.FullName })
            .ToListAsync();
        ViewBag.DuplicateName = names.FirstOrDefault(n => n.StudentId == duplicateId)?.FullName ?? duplicateId.ToString();
        ViewBag.KeeperName = names.FirstOrDefault(n => n.StudentId == keeperId)?.FullName ?? keeperId.ToString();
        return View(preview);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Merge(int duplicateId, int keeperId)
    {
        if (!CanManageStudents) return Forbid();
        if (!await StudentInScopeAsync(duplicateId) || !await StudentInScopeAsync(keeperId)) return Forbid();

        try
        {
            var result = await _merge.MergeAsync(duplicateId, keeperId, User.Identity?.Name ?? "admin");
            TempData["Success"] =
                $"تم الدمج: نُقل {result.MovedEnrollments} قيد و{result.MovedApplications} طلب إلى الهوية الأساسية.";
        }
        catch (InvalidOperationException ex)
        {
            TempData["Error"] = ex.Message;
        }

        return RedirectToAction(nameof(Duplicates));
    }

    private async Task<bool> StudentInScopeAsync(int studentId)
    {
        if (User.AllowedCourseIds() is not { } allowed) return true;

        return await _db.Students.AsNoTracking().AnyAsync(s => s.StudentId == studentId &&
            (s.Enrollments.Any(r => allowed.Contains(r.CourseId)) ||
             s.Applications.Any(a => allowed.Contains(a.CourseId))));
    }
}
