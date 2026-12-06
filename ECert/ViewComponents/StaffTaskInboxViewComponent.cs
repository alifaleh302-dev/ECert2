using System.Security.Claims;
using ECert.Data;
using ECert.Models;
using ECert.Models.ViewModels;
using ECert.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ECert.ViewComponents;

/// <summary>Bell shown in the admin top bar. It renders nothing for users without an approval role.</summary>
public class StaffTaskInboxViewComponent : ViewComponent
{
    private readonly ECertDbContext _db;

    public StaffTaskInboxViewComponent(ECertDbContext db) => _db = db;

    public async Task<IViewComponentResult> InvokeAsync()
    {
        if (User is not ClaimsPrincipal principal || principal.Identity?.IsAuthenticated != true)
            return Content(string.Empty);
        if (!principal.HasAnyPermission(StaffTaskService.InboxPermissions)) return Content(string.Empty);

        var userId = int.TryParse(principal.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : (int?)null;
        if (userId is null) return Content(string.Empty);

        var unread = await _db.StaffTasks.AsNoTracking()
            .CountAsync(t => t.UserId == userId && t.Status == StaffTaskStatuses.Unread);
        var latest = await _db.StaffTasks.AsNoTracking()
            .Where(t => t.UserId == userId &&
                        (t.Status == StaffTaskStatuses.Unread || t.Status == StaffTaskStatuses.Read))
            .OrderByDescending(t => t.CreatedAt).ThenByDescending(t => t.StaffTaskId)
            .Take(5)
            .ToListAsync();

        return View(new StaffTaskInboxViewModel(unread, latest));
    }
}
