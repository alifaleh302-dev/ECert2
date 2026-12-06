using System.Security.Claims;
using ECert.Data;
using ECert.Models;
using ECert.Models.ViewModels;
using ECert.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ECert.Controllers;

/// <summary>
/// The signed-in staff member's own approval inbox. It is generic: rows point at any approval
/// entity through <see cref="StaffTask.EntityType"/> and <see cref="StaffTask.Url"/>, so refunds,
/// expenses and custody can use the same screen later.
/// </summary>
[Authorize]
public class StaffTasksController : Controller
{
    private readonly ECertDbContext _db;
    private readonly StaffTaskService _staff;

    public StaffTasksController(ECertDbContext db, StaffTaskService staff)
    {
        _db = db;
        _staff = staff;
    }

    private int? CurrentUserId =>
        int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : null;

    public async Task<IActionResult> Index(
        string? status, int page = 1, int pageSize = PagedResult<StaffTask>.DefaultPageSize)
    {
        if (!User.HasAnyPermission(StaffTaskService.InboxPermissions)) return Forbid();
        if (CurrentUserId is not int userId) return Forbid();

        var selected = status is "Unread" or "Read" or "Actioned" or "Resolved" or "All"
            ? status
            : "Open";

        var baseQuery = _db.StaffTasks.AsNoTracking().Where(t => t.UserId == userId);
        var counts = new Dictionary<string, int>
        {
            ["Unread"] = await baseQuery.CountAsync(t => t.Status == StaffTaskStatuses.Unread),
            ["Read"] = await baseQuery.CountAsync(t => t.Status == StaffTaskStatuses.Read),
            ["Actioned"] = await baseQuery.CountAsync(t => t.Status == StaffTaskStatuses.Actioned),
            ["Resolved"] = await baseQuery.CountAsync(t => t.Status == StaffTaskStatuses.Resolved)
        };

        IQueryable<StaffTask> query = selected switch
        {
            "Unread" => baseQuery.Where(t => t.Status == StaffTaskStatuses.Unread),
            "Read" => baseQuery.Where(t => t.Status == StaffTaskStatuses.Read),
            "Actioned" => baseQuery.Where(t => t.Status == StaffTaskStatuses.Actioned),
            "Resolved" => baseQuery.Where(t => t.Status == StaffTaskStatuses.Resolved),
            "All" => baseQuery,
            _ => baseQuery.Where(t => t.Status == StaffTaskStatuses.Unread ||
                                      t.Status == StaffTaskStatuses.Read)
        };

        var tasks = await query
            .OrderByDescending(t => t.CreatedAt).ThenByDescending(t => t.StaffTaskId)
            .ToPagedResultAsync(page, pageSize);

        ViewBag.Tasks = tasks;
        ViewBag.Status = selected;
        ViewBag.Counts = counts;
        return View();
    }

    public async Task<IActionResult> Open(int id)
    {
        if (!User.HasAnyPermission(StaffTaskService.InboxPermissions)) return Forbid();
        if (CurrentUserId is not int userId) return Forbid();

        var task = await _db.StaffTasks.AsNoTracking()
            .FirstOrDefaultAsync(t => t.StaffTaskId == id && t.UserId == userId);
        if (task == null) return NotFound();

        await _staff.MarkReadAsync(userId, task.EntityType ?? string.Empty, task.EntityId ?? 0);

        if (!string.IsNullOrWhiteSpace(task.Url) && Url.IsLocalUrl(task.Url))
            return Redirect(task.Url);
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MarkRead(int id)
    {
        if (!User.HasAnyPermission(StaffTaskService.InboxPermissions)) return Forbid();
        if (CurrentUserId is not int userId) return Forbid();

        var task = await _db.StaffTasks.FirstOrDefaultAsync(t => t.StaffTaskId == id && t.UserId == userId);
        if (task == null) return NotFound();

        if (task.Status == StaffTaskStatuses.Unread)
        {
            task.Status = StaffTaskStatuses.Read;
            task.ReadAt = DateTime.Now;
            await _db.SaveChangesAsync();
        }
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MarkAllRead()
    {
        if (!User.HasAnyPermission(StaffTaskService.InboxPermissions)) return Forbid();
        if (CurrentUserId is not int userId) return Forbid();

        var open = await _db.StaffTasks
            .Where(t => t.UserId == userId && t.Status == StaffTaskStatuses.Unread)
            .ToListAsync();
        var now = DateTime.Now;
        foreach (var task in open)
        {
            task.Status = StaffTaskStatuses.Read;
            task.ReadAt = now;
        }
        if (open.Count > 0) await _db.SaveChangesAsync();

        TempData["Success"] = "تم تعليم كل المهام كمقروءة.";
        return RedirectToAction(nameof(Index));
    }
}
