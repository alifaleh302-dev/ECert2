using ECert.Data;
using ECert.Models;
using ECert.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ECert.Controllers;

/// <summary>
/// The enrollments register: admitted students per batch. Withdrawal, transfer and batch completion
/// all go through <see cref="EnrollmentWorkflowService"/>, which keeps the seat counters honest.
/// </summary>
[Authorize]
public class EnrollmentsController : Controller
{
    private readonly ECertDbContext _db;
    private readonly EnrollmentWorkflowService _workflow;

    public EnrollmentsController(ECertDbContext db, EnrollmentWorkflowService workflow)
    {
        _db = db;
        _workflow = workflow;
    }

    private bool HasPermission(string permission) =>
        User.HasClaim(c => c.Type == "Permission" && c.Value == permission);

    private bool CanView => User.HasAnyPermission(
        AdminPermissions.ManageRegistrations, AdminPermissions.ViewRegistrations);

    private bool CanManage => HasPermission(AdminPermissions.ManageRegistrations);

    public async Task<IActionResult> Index(string? status, int? batchId, int? courseId, string? search)
    {
        if (!CanView) return Forbid();

        var query = _db.Registrations
            .Include(r => r.Student)
            .Include(r => r.Course)
            .Include(r => r.Batch)
            .Include(r => r.Invoice)
            .AsQueryable();

        if (User.AllowedCourseIds() is { } allowed)
            query = query.Where(r => allowed.Contains(r.CourseId));

        if (!string.IsNullOrWhiteSpace(status))
            query = query.Where(r => r.Status == status);

        if (batchId.HasValue)
            query = query.Where(r => r.BatchId == batchId.Value);

        if (courseId.HasValue)
            query = query.Where(r => r.CourseId == courseId.Value);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(r =>
                r.FullName.Contains(term) ||
                r.Phone.Contains(term) ||
                (r.Student != null && r.Student.StudentNumber.Contains(term)));
        }

        var enrollments = await query
            .OrderByDescending(r => r.RegistrationDate)
            .Take(500)
            .ToListAsync();

        ViewBag.Status = status;
        ViewBag.BatchId = batchId;
        ViewBag.CourseId = courseId;
        ViewBag.Search = search;
        ViewBag.CanManage = CanManage;
        ViewBag.Batches = await BatchPickerAsync();
        ViewBag.Courses = await CoursePickerAsync();
        return View(enrollments);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Withdraw(int id, string? reason, string? returnUrl)
    {
        if (!CanManage) return Forbid();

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

        return Redirect(!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl) ? returnUrl : Url.Action(nameof(Index))!);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Transfer(int id, int targetBatchId, string? returnUrl)
    {
        if (!CanManage) return Forbid();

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

        return Redirect(!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl) ? returnUrl : Url.Action(nameof(Index))!);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CompleteBatch(int batchId, string? returnUrl)
    {
        if (!CanManage) return Forbid();

        var batch = await _db.CourseBatches.FirstOrDefaultAsync(b => b.BatchId == batchId);
        if (batch == null) return NotFound();
        if (!User.CanAccessCourse(batch.CourseId)) return Forbid();

        var completed = await _workflow.CompleteBatchAsync(batchId, User.Identity?.Name ?? "admin");
        TempData["Success"] = $"تم إغلاق الدفعة وإتمام {completed} قيداً.";
        return Redirect(!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl) ? returnUrl : Url.Action("Details", "BatchesManage", new { id = batchId })!);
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
