using System.Security.Claims;
using ECert.Data;
using ECert.Models;
using ECert.Models.ViewModels;
using ECert.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace ECert.Controllers;

/// <summary>
/// Exemption request queue and decision screen. Every action re-checks both the permission and the
/// course scope on the server; the queue itself is scoped so a user never sees another course.
/// </summary>
[Authorize]
public class ExemptionsController : Controller
{
    private static readonly string[] ReadPermissions =
    {
        AdminPermissions.ViewExemptions,
        AdminPermissions.RequestExemptions,
        AdminPermissions.ApproveExemptions,
        AdminPermissions.ManageExemptionControl
    };

    private readonly ECertDbContext _db;
    private readonly ExemptionService _exemptions;
    private readonly StaffTaskService _staff;

    public ExemptionsController(ECertDbContext db, ExemptionService exemptions, StaffTaskService staff)
    {
        _db = db;
        _exemptions = exemptions;
        _staff = staff;
    }

    private int? CurrentUserId =>
        int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : null;

    private bool CanReadAll => User.HasAnyPermission(AdminPermissions.ViewExemptions,
        AdminPermissions.ApproveExemptions, AdminPermissions.ManageExemptionControl);
    private bool CanRead => CanReadAll || User.HasPermission(AdminPermissions.RequestExemptions);

    public async Task<IActionResult> Index(
        string? status, int page = 1, int pageSize = PagedResult<ExemptionRequest>.DefaultPageSize)
    {
        if (!CanRead) return Forbid();

        var selected = status is "Approved" or "Rejected" or "Cancelled" ? status : ExemptionRequestStatuses.Pending;
        IQueryable<ExemptionRequest> baseQuery = _db.ExemptionRequests.AsNoTracking().InScope(User);
        if (!CanReadAll)
        {
            if (CurrentUserId is not int ownUserId) return Forbid();
            baseQuery = baseQuery.Where(r => r.RequestedByUserId == ownUserId);
        }

        var counts = await baseQuery
            .GroupBy(r => r.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Status, x => x.Count);

        IQueryable<ExemptionRequest> statusQuery = selected == ExemptionRequestStatuses.Cancelled
            ? baseQuery.Where(r => r.Status == ExemptionRequestStatuses.Cancelled ||
                                   r.Status == ExemptionRequestStatuses.Expired)
            : baseQuery.Where(r => r.Status == selected);

        var requests = await statusQuery
            .Include(r => r.Registration).ThenInclude(r => r!.Course)
            .Include(r => r.Registration).ThenInclude(r => r!.Batch)
            .Include(r => r.Invoice)
            .OrderByDescending(r => r.RequestedAt).ThenByDescending(r => r.ExemptionRequestId)
            .ToPagedResultAsync(page, pageSize);

        var batchIds = requests.Items
            .Where(r => r.BatchId != null)
            .Select(r => r.BatchId!.Value)
            .Distinct()
            .ToList();

        var canViewCap = User.HasAnyPermission(AdminPermissions.ViewExemptions,
            AdminPermissions.ApproveExemptions, AdminPermissions.ManageExemptionControl);
        ViewBag.Requests = requests;
        ViewBag.Status = selected;
        ViewBag.Counts = new Dictionary<string, int>
        {
            [ExemptionRequestStatuses.Pending] = counts.GetValueOrDefault(ExemptionRequestStatuses.Pending),
            [ExemptionRequestStatuses.Approved] = counts.GetValueOrDefault(ExemptionRequestStatuses.Approved),
            [ExemptionRequestStatuses.Rejected] = counts.GetValueOrDefault(ExemptionRequestStatuses.Rejected),
            [ExemptionRequestStatuses.Cancelled] = counts.GetValueOrDefault(ExemptionRequestStatuses.Cancelled) +
                                                    counts.GetValueOrDefault(ExemptionRequestStatuses.Expired)
        };
        ViewBag.Usages = canViewCap ? await _exemptions.GetUsagesAsync(batchIds) : null;
        ViewBag.CanApprove = User.HasPermission(AdminPermissions.ApproveExemptions);
        ViewBag.CanViewCap = canViewCap;
        return View();
    }

    public async Task<IActionResult> Details(int id)
    {
        if (!CanRead) return Forbid();

        var request = await _db.ExemptionRequests.AsNoTracking()
            .Include(r => r.Registration).ThenInclude(r => r!.Course)
            .Include(r => r.Registration).ThenInclude(r => r!.Batch)
            .Include(r => r.Registration).ThenInclude(r => r!.Student)
            .Include(r => r.Invoice)
            .FirstOrDefaultAsync(r => r.ExemptionRequestId == id);

        if (request?.Registration == null) return NotFound();
        if (!User.CanAccessCourse(request.Registration.CourseId)) return Forbid();
        if (!CanReadAll && request.RequestedByUserId != CurrentUserId) return Forbid();

        if (CurrentUserId is int userId)
            await _staff.MarkReadAsync(userId, "ExemptionRequest", id);

        var canViewCap = User.HasAnyPermission(AdminPermissions.ViewExemptions,
            AdminPermissions.ApproveExemptions, AdminPermissions.ManageExemptionControl);
        ViewBag.CanApprove = User.HasPermission(AdminPermissions.ApproveExemptions);
        ViewBag.CanViewCap = canViewCap;
        ViewBag.CanCancel = User.HasPermission(AdminPermissions.RequestExemptions) &&
                            CurrentUserId != null && request.RequestedByUserId == CurrentUserId &&
                            request.Status == ExemptionRequestStatuses.Pending;
        ViewBag.CurrentUserId = CurrentUserId;
        ViewBag.CanViewInvoice = User.CanAccessSection("Invoices");
        ViewBag.Usage = canViewCap && request.BatchId is int batchId
            ? await _exemptions.GetUsageAsync(batchId)
            : null;
        ViewBag.History = await _db.AuditLogs.AsNoTracking()
            .Where(a => a.EntityType == "ExemptionRequest" && a.EntityId == id)
            .OrderBy(a => a.Timestamp).ThenBy(a => a.AuditLogId)
            .ToListAsync();

        return View(request);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("exemption-request")]
    public async Task<IActionResult> Approve(int id, string? note)
    {
        if (!User.HasPermission(AdminPermissions.ApproveExemptions)) return Forbid();

        var result = await _exemptions.ApproveAsync(User, id, note);
        TempData[result.Success ? "Success" : "Error"] = result.Message;
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("exemption-request")]
    public async Task<IActionResult> Reject(int id, string? note)
    {
        if (!User.HasPermission(AdminPermissions.ApproveExemptions)) return Forbid();

        var result = await _exemptions.RejectAsync(User, id, note);
        TempData[result.Success ? "Success" : "Error"] = result.Message;
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("exemption-request")]
    public async Task<IActionResult> Cancel(int id)
    {
        if (!User.HasPermission(AdminPermissions.RequestExemptions)) return Forbid();

        var result = await _exemptions.CancelAsync(User, id);
        TempData[result.Success ? "Success" : "Error"] = result.Message;
        return RedirectToAction(nameof(Details), new { id });
    }
}
