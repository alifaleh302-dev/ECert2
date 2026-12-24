using ECert.Data;
using ECert.Models;
using ECert.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ECert.Controllers;

/// <summary>
/// One inbox for everything waiting on a financial decision (الاعتمادات). It only lists: the decision
/// itself is taken on the owning page, which keeps its own guards. Each queue appears only for the
/// matching <c>approve-*</c> permission and follows the caller's course scope (custody handovers
/// belong to employees, not courses).
/// </summary>
[Authorize]
public class ApprovalsController : Controller
{
    public sealed record Item(string Title, string Detail, decimal Amount, DateTime Date,
        string Controller, string Action, int? Id, int? DecideId = null);

    public sealed record Queue(string Label, IReadOnlyList<Item> Items);

    private readonly ECertDbContext _db;

    public ApprovalsController(ECertDbContext db) => _db = db;

    public async Task<IActionResult> Index()
    {
        if (!User.CanAccessSection("Approvals")) return Forbid();

        bool May(string permission) => User.IsSuperAdmin() || User.HasPermission(permission);
        var queues = new List<Queue>();

        if (May(AdminPermissions.ApproveExpenses))
        {
            var rows = await _db.Expenses.AsNoTracking().InScope(User)
                .Where(e => e.Status == ExpenseStatus.PendingApproval)
                .Include(e => e.Batch).OrderBy(e => e.SubmittedAt).ToListAsync();
            queues.Add(new Queue("المصروفات", rows.Select(e => new Item(e.Description,
                $"{(e.Batch == null ? "مصروف عام" : "دفعة " + e.Batch.BatchCode)} — {e.SubmittedBy}",
                e.Amount, e.SubmittedAt, "Expenses", "Index", null, e.ExpenseId)).ToList()));
        }

        if (May(AdminPermissions.ApproveRefunds))
        {
            var rows = await _db.Refunds.AsNoTracking().InScope(User)
                .Where(r => r.Status == RefundStatus.PendingApproval)
                .Include(r => r.Invoice).OrderBy(r => r.CreatedAt).ToListAsync();
            queues.Add(new Queue("الاستردادات", rows.Select(r => new Item(r.Invoice?.TraineeName ?? "—",
                r.Reason, r.Amount, r.CreatedAt, "Refunds", "Index", null)).ToList()));
        }

        if (May(AdminPermissions.ApproveExemptions))
        {
            var rows = await _db.ExemptionRequests.AsNoTracking().InScope(User)
                .Where(r => r.Status == ExemptionRequestStatuses.Pending)
                .Include(r => r.Invoice).OrderBy(r => r.RequestedAt).ToListAsync();
            queues.Add(new Queue("الإعفاءات", rows.Select(r => new Item(r.Invoice?.TraineeName ?? "—",
                r.Reason, r.Amount, r.RequestedAt, "Exemptions", "Details", r.ExemptionRequestId)).ToList()));
        }

        if (May(AdminPermissions.ApproveCustody))
        {
            var rows = await _db.CustodyHandovers.AsNoTracking()
                .Where(h => h.Status == CustodyHandoverStatus.Pending)
                .OrderBy(h => h.RequestedAt).ToListAsync();
            queues.Add(new Queue("توريد العهد", rows.Select(h => new Item(h.RequestedBy,
                h.Note ?? "طلب توريد للصندوق", h.Amount, h.RequestedAt, "Custody", "Index", null, h.CustodyHandoverId)).ToList()));
        }

        return View(queues);
    }
}
