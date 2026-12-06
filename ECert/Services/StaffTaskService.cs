using ECert.Data;
using ECert.Models;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

/// <summary>Result of fanning a new approval task out to the eligible staff.</summary>
public sealed record StaffNotificationOutcome(int RecipientCount, bool SuperAdminFallback);

/// <summary>
/// Staff approval inbox. It is deliberately generic: an approval type only supplies a title, a
/// deep link and a dedupe key, so refunds, expenses and custody can publish tasks here later.
/// </summary>
public class StaffTaskService
{
    /// <summary>
    /// Approval roles that should see the personal inbox. Add a new approval permission here when
    /// another workflow starts publishing tasks, so its approvers see the bell and the "مهامي" page.
    /// </summary>
    public static readonly string[] InboxPermissions =
    {
        AdminPermissions.ViewExemptions,
        AdminPermissions.RequestExemptions,
        AdminPermissions.ApproveExemptions,
        AdminPermissions.ManageExemptionControl,
        AdminPermissions.ApproveRefunds,
        AdminPermissions.ApproveExpenses,
        AdminPermissions.ApproveCustody
    };

    private readonly ECertDbContext _db;
    private readonly CurrencyProvider _currency;

    public StaffTaskService(ECertDbContext db, CurrencyProvider currency)
    {
        _db = db;
        _currency = currency;
    }

    /// <summary>Creates one task per recipient; the dedupe key makes repeated events idempotent.</summary>
    public async Task<StaffTask> CreateAsync(int userId, string type, string title, string? body,
        string? entityType, int? entityId, string? url, string priority, string dedupeKey)
    {
        var existing = await _db.StaffTasks
            .FirstOrDefaultAsync(t => t.UserId == userId && t.DedupeKey == dedupeKey);
        if (existing != null) return existing;

        var task = new StaffTask
        {
            UserId = userId,
            Type = type,
            Title = Truncate(title, 200)!,
            Body = Truncate(body, 1000),
            EntityType = Truncate(entityType, 80),
            EntityId = entityId,
            Url = Truncate(url, 500),
            Priority = priority,
            Status = StaffTaskStatuses.Unread,
            DedupeKey = Truncate(dedupeKey, 160)!,
            CreatedAt = DateTime.Now
        };
        _db.StaffTasks.Add(task);
        await _db.SaveChangesAsync();
        return task;
    }

    /// <summary>
    /// Notifies every active user holding <c>approve-exemptions</c> whose course scope contains the
    /// request's course, excluding the requester. When nobody is eligible, falls back to the
    /// SuperAdmins so a request can never be stranded.
    /// </summary>
    public async Task<StaffNotificationOutcome> NotifyExemptionRequestAsync(
        ExemptionRequest request, int courseId, string studentName, string courseName,
        string? batchCode, int? excludeUserId)
    {
        var recipientIds = await FindEligibleApproverIdsAsync(courseId, excludeUserId);
        var fallback = false;
        if (recipientIds.Count == 0)
        {
            recipientIds = await FindSuperAdminIdsAsync(excludeUserId);
            fallback = recipientIds.Count > 0;
        }

        var body = $"الطالب: {studentName} • الدورة: {courseName}"
            + (string.IsNullOrWhiteSpace(batchCode) ? string.Empty : $" • الدفعة: {batchCode}")
            + $" • المبلغ المطلوب: {request.Amount.ToString("N2")} {_currency.Symbol}";

        foreach (var userId in recipientIds)
        {
            await CreateAsync(userId, StaffTaskTypes.ExemptionRequest,
                "طلب إعفاء جديد بانتظار الاعتماد", body,
                "ExemptionRequest", request.ExemptionRequestId,
                $"/Exemptions/Details/{request.ExemptionRequestId}",
                ContentPriorities.High, $"exemption-request:{request.ExemptionRequestId}");
        }

        return new StaffNotificationOutcome(recipientIds.Count, fallback);
    }

    /// <summary>Notifies the requester of the final decision without exposing internal approval notes.</summary>
    public async Task NotifyExemptionDecisionAsync(ExemptionRequest request, string status)
    {
        if (request.RequestedByUserId is not int requesterId) return;

        var title = status switch
        {
            ExemptionRequestStatuses.Approved => "تم اعتماد طلب الإعفاء",
            ExemptionRequestStatuses.Rejected => "تم رفض طلب الإعفاء",
            ExemptionRequestStatuses.Cancelled => "تم إلغاء طلب الإعفاء",
            _ => "تم تحديث طلب الإعفاء"
        };

        var body = $"طلب إعفاء بمبلغ {request.Amount.ToString("N2")} {_currency.Symbol} — الحالة: {ExemptionRequestStatuses.Label(status)}";

        await CreateAsync(requesterId, StaffTaskTypes.ExemptionDecision, title, body,
            "ExemptionRequest", request.ExemptionRequestId,
            $"/Exemptions/Details/{request.ExemptionRequestId}",
            ContentPriorities.Normal, $"exemption-decision:{request.ExemptionRequestId}:{status}");
    }

    /// <summary>
    /// Closes every open task about an entity once any approver has decided it. The acting
    /// approver's own task is marked <see cref="StaffTaskStatuses.Actioned"/> so the inbox keeps a
    /// record of who handled it; every other approver's task becomes <see cref="StaffTaskStatuses.Resolved"/>.
    /// </summary>
    public async Task ResolveEntityTasksAsync(string entityType, int entityId, int? actingUserId = null)
    {
        var open = await _db.StaffTasks
            .Where(t => t.EntityType == entityType && t.EntityId == entityId &&
                        t.Status != StaffTaskStatuses.Resolved)
            .ToListAsync();
        if (open.Count == 0) return;

        var now = DateTime.Now;
        foreach (var task in open)
        {
            task.Status = actingUserId == task.UserId ? StaffTaskStatuses.Actioned : StaffTaskStatuses.Resolved;
            task.ActionedAt = now;
            if (task.ReadAt == null) task.ReadAt = now;
        }
        await _db.SaveChangesAsync();
    }

    public Task<int> UnreadCountAsync(int userId) =>
        _db.StaffTasks.CountAsync(t => t.UserId == userId && t.Status == StaffTaskStatuses.Unread);

    /// <summary>Marks the current user's open tasks for an entity as read when they open it.</summary>
    public async Task MarkReadAsync(int userId, string entityType, int entityId)
    {
        var open = await _db.StaffTasks
            .Where(t => t.UserId == userId && t.EntityType == entityType && t.EntityId == entityId &&
                        t.Status == StaffTaskStatuses.Unread)
            .ToListAsync();
        if (open.Count == 0) return;

        var now = DateTime.Now;
        foreach (var task in open)
        {
            task.Status = StaffTaskStatuses.Read;
            task.ReadAt = now;
        }
        await _db.SaveChangesAsync();
    }

    /// <summary>
    /// Users who may approve an exemption for <paramref name="courseId"/>. A user with no course or
    /// category assignment is unrestricted (the same rule as <see cref="CourseScope"/>).
    /// </summary>
    public async Task<IReadOnlyList<int>> FindEligibleApproverIdsAsync(int courseId, int? excludeUserId)
    {
        var permissionId = await _db.Permissions
            .Where(p => p.PermissionName == AdminPermissions.ApproveExemptions)
            .Select(p => (int?)p.PermissionId)
            .FirstOrDefaultAsync();
        if (permissionId is null) return Array.Empty<int>();

        var candidateIds = await _db.Users.AsNoTracking()
            .Where(u => u.IsActive &&
                        u.UserRoles.Any(ur => ur.Role != null &&
                                              ur.Role.RolePermissions.Any(rp => rp.PermissionId == permissionId)))
            .Select(u => u.UserId)
            .ToListAsync();

        if (excludeUserId is int excluded)
            candidateIds = candidateIds.Where(id => id != excluded).ToList();
        if (candidateIds.Count == 0) return Array.Empty<int>();

        var direct = await _db.UserCourses.AsNoTracking()
            .Where(uc => candidateIds.Contains(uc.UserId))
            .Select(uc => new { uc.UserId, uc.CourseId })
            .ToListAsync();

        var categories = await _db.UserCategories.AsNoTracking()
            .Where(uc => candidateIds.Contains(uc.UserId))
            .Select(uc => new { uc.UserId, uc.CategoryId })
            .ToListAsync();

        var categoryIds = categories.Select(c => c.CategoryId).Distinct().ToList();
        var categoryCourses = categoryIds.Count == 0
            ? new List<(int CategoryId, int CourseId)>()
            : (await _db.Courses.AsNoTracking()
                .Where(c => categoryIds.Contains(c.CategoryId))
                .Select(c => new { c.CategoryId, c.CourseId })
                .ToListAsync())
              .Select(c => (c.CategoryId, c.CourseId))
              .ToList();

        var eligible = new List<int>();
        foreach (var userId in candidateIds)
        {
            var directCourses = direct.Where(d => d.UserId == userId).Select(d => d.CourseId).ToList();
            var userCategories = categories.Where(c => c.UserId == userId).Select(c => c.CategoryId).ToList();
            var hasAssignment = directCourses.Count > 0 || userCategories.Count > 0;

            if (!hasAssignment ||
                directCourses.Contains(courseId) ||
                categoryCourses.Any(c => userCategories.Contains(c.CategoryId) && c.CourseId == courseId))
            {
                eligible.Add(userId);
            }
        }

        return eligible;
    }

    private static string? Truncate(string? value, int maxLength) =>
        string.IsNullOrEmpty(value) || value.Length <= maxLength ? value : value[..maxLength];

    public async Task<IReadOnlyList<int>> FindSuperAdminIdsAsync(int? excludeUserId)
    {
        var ids = await _db.Users.AsNoTracking()
            .Where(u => u.IsActive &&
                        u.UserRoles.Any(ur => ur.Role != null && ur.Role.RoleName == AdminPrincipalExtensions.SuperAdminRole))
            .Select(u => u.UserId)
            .ToListAsync();

        return excludeUserId is int excluded ? ids.Where(id => id != excluded).ToList() : ids;
    }
}
