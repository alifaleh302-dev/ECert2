using ECert.Data;
using ECert.Models;
using ECert.Models.ViewModels;
using ECert.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ECert.Controllers;

/// <summary>
/// Finance per batch (مالية الدفعات): what each intake collected, refunded and spent, and what is
/// left of it (مدخرات الدفعة = المحصّل − المسترد − المصروفات المعتمدة). Read-only and derived from the
/// ledgers at query time. Batches follow the caller's course scope, and every figure and list is
/// shown only to a role that may already see it elsewhere.
/// </summary>
[Authorize]
public class BatchFinanceController : Controller
{
    private readonly ECertDbContext _db;

    public BatchFinanceController(ECertDbContext db) => _db = db;

    public async Task<IActionResult> Index(string? search, int page = 1, int pageSize = 25)
    {
        if (!User.CanAccessSection("BatchFinance")) return Forbid();

        var query = _db.CourseBatches.AsNoTracking().InScope(User);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(b => b.BatchCode.Contains(term) || (b.Name != null && b.Name.Contains(term))
                || b.Course!.CourseName.Contains(term));
        }

        var batches = await query.Include(b => b.Course)
            .OrderByDescending(b => b.BatchId)
            .ToPagedResultAsync(query, page, pageSize);

        ViewBag.Batches = batches;
        ViewBag.Totals = await TotalsAsync(batches.Items.Select(b => b.BatchId).ToList());
        ViewBag.Search = search;
        SetVisibility();
        return View();
    }

    public async Task<IActionResult> Details(int id)
    {
        if (!User.CanAccessSection("BatchFinance")) return Forbid();

        var batch = await _db.CourseBatches.AsNoTracking().Include(b => b.Course)
            .FirstOrDefaultAsync(b => b.BatchId == id);
        if (batch == null) return NotFound();
        if (!User.CanAccessCourse(batch.CourseId)) return Forbid();

        SetVisibility();
        ViewBag.Totals = (await TotalsAsync(new List<int> { id }))[id];

        ViewBag.Invoices = (bool)ViewBag.ShowInvoices
            ? await _db.Invoices.AsNoTracking()
                .Where(i => i.Status != "Cancelled" && i.Registration != null && i.Registration.BatchId == id)
                .OrderBy(i => i.TraineeName).ToListAsync()
            : new List<Invoice>();
        ViewBag.Refunds = (bool)ViewBag.ShowRefunds
            ? await _db.Refunds.AsNoTracking().Include(r => r.Invoice)
                .Where(r => r.Invoice!.Registration!.BatchId == id)
                .OrderByDescending(r => r.RefundDate).ToListAsync()
            : new List<Refund>();
        ViewBag.Exemptions = (bool)ViewBag.ShowExemptions
            ? await _db.ExemptionRequests.AsNoTracking().Include(r => r.Invoice)
                .Where(r => r.Registration!.BatchId == id)
                .OrderByDescending(r => r.RequestedAt).ToListAsync()
            : new List<ExemptionRequest>();
        ViewBag.Expenses = (bool)ViewBag.ShowExpenses
            ? await _db.Expenses.AsNoTracking().Include(e => e.Category)
                .Where(e => e.BatchId == id)
                .OrderByDescending(e => e.ExpenseDate).ThenByDescending(e => e.ExpenseId).ToListAsync()
            : new List<Expense>();

        return View(batch);
    }

    private void SetVisibility()
    {
        var dashboard = User.HasPermission(AdminPermissions.ViewFinanceDashboard);
        var invoices = User.HasAnyPermission(AdminPermissions.ViewInvoices, AdminPermissions.ManageFinance,
            AdminPermissions.ViewPayments, AdminPermissions.ManagePayments, AdminPermissions.ViewReceivables);
        var expenses = User.HasAnyPermission(AdminPermissions.ViewExpenses, AdminPermissions.ManageExpenses,
            AdminPermissions.ApproveExpenses);
        var all = User.IsSuperAdmin();

        ViewBag.ShowInvoices = all || invoices;
        ViewBag.ShowExpenses = all || expenses;
        ViewBag.ShowRefunds = all || User.HasAnyPermission(AdminPermissions.ManageRefunds, AdminPermissions.ApproveRefunds);
        ViewBag.ShowExemptions = all || User.HasAnyPermission(AdminPermissions.ViewExemptions, AdminPermissions.ApproveExemptions);
        ViewBag.ShowRevenueTotals = all || invoices || dashboard;
        ViewBag.ShowExpenseTotals = all || expenses || dashboard;
        ViewBag.CanAddExpense = all || User.HasPermission(AdminPermissions.ManageExpenses);
    }

    private async Task<Dictionary<int, BatchTotals>> TotalsAsync(List<int> ids)
    {
        var collected = await _db.Payments
            .Where(p => !p.IsCancelled && p.Invoice!.Registration!.BatchId != null
                && ids.Contains(p.Invoice.Registration.BatchId.Value))
            .GroupBy(p => p.Invoice!.Registration!.BatchId!.Value)
            .Select(g => new { g.Key, Total = g.Sum(p => p.Amount) })
            .ToDictionaryAsync(x => x.Key, x => x.Total);
        var refunded = await _db.Refunds
            .Where(r => r.Status == RefundStatus.Approved && r.Invoice!.Registration!.BatchId != null
                && ids.Contains(r.Invoice.Registration.BatchId.Value))
            .GroupBy(r => r.Invoice!.Registration!.BatchId!.Value)
            .Select(g => new { g.Key, Total = g.Sum(r => r.Amount) })
            .ToDictionaryAsync(x => x.Key, x => x.Total);
        var spent = await _db.Expenses
            .Where(e => e.Status == ExpenseStatus.Approved && e.BatchId != null && ids.Contains(e.BatchId.Value))
            .GroupBy(e => e.BatchId!.Value)
            .Select(g => new { g.Key, Total = g.Sum(e => e.Amount) })
            .ToDictionaryAsync(x => x.Key, x => x.Total);
        var pending = await _db.Expenses
            .Where(e => e.Status == ExpenseStatus.PendingApproval && e.BatchId != null && ids.Contains(e.BatchId.Value))
            .GroupBy(e => e.BatchId!.Value)
            .Select(g => new { g.Key, Total = g.Sum(e => e.Amount) })
            .ToDictionaryAsync(x => x.Key, x => x.Total);
        var outstanding = (await _db.Invoices
                .Where(i => i.Status != "Cancelled" && i.Registration!.BatchId != null
                    && ids.Contains(i.Registration.BatchId.Value))
                .Select(i => new { BatchId = i.Registration!.BatchId!.Value, i.TotalAmount, i.PaidAmount })
                .ToListAsync())
            .GroupBy(i => i.BatchId)
            .ToDictionary(g => g.Key, g => g.Sum(i => Math.Max(0m, i.TotalAmount - i.PaidAmount)));

        return ids.ToDictionary(id => id, id => new BatchTotals(collected.GetValueOrDefault(id),
            refunded.GetValueOrDefault(id), spent.GetValueOrDefault(id), outstanding.GetValueOrDefault(id), pending.GetValueOrDefault(id)));
    }
}
