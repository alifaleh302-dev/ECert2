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

    public async Task<IActionResult> Index(
        string? search, int? courseId, int? batchId, bool staleOnly = false,
        int page = 1, int pageSize = PagedResult<Application>.DefaultPageSize)
    {
        if (!CanView) return Forbid();

        var model = await _identity.GetQueueAsync(
            new IdentityReviewFilter(search, courseId, batchId, staleOnly, page, pageSize),
            User.AllowedCourseIds());

        ViewBag.Search = search;
        ViewBag.CourseId = courseId;
        ViewBag.BatchId = batchId;
        ViewBag.StaleOnly = staleOnly;
        ViewBag.CanManage = CanManageApplication;
        ViewBag.CanManageStudents = CanManageStudents;
        return View(model);
    }

    public async Task<IActionResult> Details(int id, string? studentSearch)
    {
        if (!CanView) return Forbid();

        var model = await _identity.GetDetailsAsync(id, User.AllowedCourseIds(), studentSearch);
        if (model is null) return NotFound();

        ViewBag.CanManage = CanManageApplication;
        ViewBag.CanManageStudents = CanManageStudents;
        ViewBag.StudentSearch = studentSearch;
        return View(model);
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
        return Redirect(SafeReturnUrl(returnUrl) ?? Url.Action(nameof(Details), new { id })!);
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
        return Redirect(SafeReturnUrl(returnUrl) ?? Url.Action(nameof(Details), new { id })!);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RequestCorrection(int id, string note, string? returnUrl)
    {
        if (!CanManageApplication) return Forbid();
        if (string.IsNullOrWhiteSpace(note))
        {
            TempData["Error"] = "اكتب ملاحظة توضح التصحيح المطلوب.";
            return Redirect(SafeReturnUrl(returnUrl) ?? Url.Action(nameof(Details), new { id })!);
        }

        var result = await _identity.RequestCorrectionAsync(
            id, note, User.Identity?.Name ?? "admin", User.AllowedCourseIds());
        if (result.Ok)
        {
            TempData["Success"] = "تم إرسال طلب التصحيح، ورابط التعديل الجديد ظاهر أدناه.";
            TempData["CorrectionLink"] = result.AccessToken is null
                ? null
                : Url.Action("Manage", "Registration", new { token = result.AccessToken });
        }
        else
        {
            TempData["Error"] = result.Error;
        }

        return Redirect(SafeReturnUrl(returnUrl) ?? Url.Action(nameof(Details), new { id })!);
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

        return Redirect(SafeReturnUrl(returnUrl) ?? Url.Action(nameof(Details), new { id })!);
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
        return Redirect(SafeReturnUrl(returnUrl) ?? Url.Action(nameof(Details), new { id })!);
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
