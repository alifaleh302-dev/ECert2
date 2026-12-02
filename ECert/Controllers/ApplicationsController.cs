using ECert.Data;
using ECert.Models;
using ECert.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ECert.Controllers;

/// <summary>The admissions inbox: review applications, decide them, and track the seat hold.</summary>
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

    private bool CanView => User.HasAnyPermission(AdminPermissions.ManageApplications, AdminPermissions.ViewApplications);
    private bool CanManage => HasPermission(AdminPermissions.ManageApplications);

    public async Task<IActionResult> Index(string? stage, int? batchId, int? courseId, string? search)
    {
        if (!CanView) return Forbid();

        var query = _db.Applications
            .Include(a => a.Student)
            .Include(a => a.Batch)
            .Include(a => a.Course)
            .AsQueryable();

        var allowed = User.AllowedCourseIds();
        if (allowed != null)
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

        var applications = await query
            .OrderByDescending(a => a.SubmittedAt)
            .Take(500)
            .ToListAsync();

        ViewBag.Stage = stage;
        ViewBag.BatchId = batchId;
        ViewBag.CourseId = courseId;
        ViewBag.Search = search;
        ViewBag.CanManage = CanManage;
        ViewBag.Batches = await BatchPickerAsync();
        ViewBag.Courses = await CoursePickerAsync();
        ViewBag.Counts = await CountsAsync(allowed);
        return View(applications);
    }

    public async Task<IActionResult> Details(int id)
    {
        if (!CanView) return Forbid();

        var application = await _db.Applications
            .Include(a => a.Student)
            .Include(a => a.Batch)
            .Include(a => a.Course)
            .Include(a => a.Fees)
            .Include(a => a.Enrollment)!.ThenInclude(r => r!.Invoice)
            .FirstOrDefaultAsync(a => a.ApplicationId == id);

        if (application == null) return NotFound();
        if (!User.CanAccessCourse(application.CourseId)) return Forbid();

        ViewBag.CanManage = CanManage;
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

        return Redirect(!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl) ? returnUrl : Url.Action(nameof(Details), new { id })!);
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

        return Redirect(!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl) ? returnUrl : Url.Action(nameof(Details), new { id })!);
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

        return Redirect(!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl) ? returnUrl : Url.Action(nameof(Details), new { id })!);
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

        return Redirect(!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl) ? returnUrl : Url.Action(nameof(Details), new { id })!);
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

        return Redirect(!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl) ? returnUrl : Url.Action(nameof(Details), new { id })!);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Reject(int id, string reason, string? returnUrl)
    {
        if (!CanManage) return Forbid();

        if (string.IsNullOrWhiteSpace(reason))
        {
            TempData["Error"] = "سبب الرفض مطلوب.";
            return Redirect(!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl) ? returnUrl : Url.Action(nameof(Details), new { id })!);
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

        return Redirect(!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl) ? returnUrl : Url.Action(nameof(Details), new { id })!);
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
        var query = _db.CourseBatches.Include(b => b.Course).AsQueryable();
        if (User.AllowedCourseIds() is { } allowed)
            query = query.Where(b => allowed.Contains(b.CourseId));

        return await query.OrderByDescending(b => b.StartDate ?? b.CreatedAt).Take(200).ToListAsync();
    }

    private async Task<List<Course>> CoursePickerAsync()
    {
        var query = _db.Courses.AsQueryable();
        if (User.AllowedCourseIds() is { } allowed)
            query = query.Where(c => allowed.Contains(c.CourseId));

        return await query.OrderBy(c => c.CourseNameArabic).ToListAsync();
    }
}
