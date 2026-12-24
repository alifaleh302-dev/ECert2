using System.Security.Claims;
using ECert.Data;
using ECert.Models;
using ECert.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ECert.Controllers;

/// <summary>
/// The finance home (المالية ← اليوم): find a student and collect, plus the few things that need the
/// signed-in employee today. Read-only; each action is carried out and guarded by its own page.
/// </summary>
[Authorize]
public class MoneyController : Controller
{
    public sealed record Model(
        string? Query,
        IReadOnlyList<Invoice> Matches,
        IReadOnlyList<Payment> TodayPayments,
        decimal? TodayTotal,
        decimal? MyCustody,
        int PendingApprovals);

    private readonly ECertDbContext _db;
    private readonly FinancialLedgerService _ledger;

    public MoneyController(ECertDbContext db, FinancialLedgerService ledger)
    {
        _db = db;
        _ledger = ledger;
    }

    public async Task<IActionResult> Index(string? q)
    {
        if (!User.CanAccessSection("Money")) return Forbid();

        bool May(params string[] permissions) => User.IsSuperAdmin() || User.HasAnyPermission(permissions);
        var seesInvoices = May(AdminPermissions.ViewInvoices, AdminPermissions.ManageFinance,
            AdminPermissions.ViewPayments, AdminPermissions.ManagePayments, AdminPermissions.ViewReceivables);
        var seesPayments = May(AdminPermissions.ViewPayments, AdminPermissions.ManagePayments);

        var matches = new List<Invoice>();
        var term = q?.Trim();
        if (seesInvoices && !string.IsNullOrEmpty(term))
        {
            matches = await _db.Invoices.AsNoTracking().InScope(User)
                .Where(i => i.Status != "Cancelled" && (i.InvoiceNumber.Contains(term)
                    || i.TraineeName.Contains(term)
                    || (i.TraineeNameArabic != null && i.TraineeNameArabic.Contains(term))
                    || (i.TraineePhone != null && i.TraineePhone.Contains(term))))
                .Include(i => i.Registration).ThenInclude(r => r!.Batch)
                .OrderByDescending(i => i.TotalAmount - i.PaidAmount).ThenByDescending(i => i.InvoiceId)
                .Take(20)
                .ToListAsync();
        }

        var todayPayments = new List<Payment>();
        decimal? todayTotal = null;
        if (seesPayments)
        {
            var today = DateTime.Today;
            var tomorrow = today.AddDays(1);
            var query = _db.Payments.AsNoTracking().InScope(User)
                .Where(p => !p.IsCancelled && p.PaymentDate >= today && p.PaymentDate < tomorrow);
            todayTotal = await query.SumAsync(p => (decimal?)p.Amount) ?? 0m;
            todayPayments = await query.Include(p => p.Invoice)
                .OrderByDescending(p => p.PaymentDate).Take(8).ToListAsync();
        }

        decimal? custody = null;
        if (May(AdminPermissions.ViewCustody)
            && int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var userId))
            custody = await _ledger.GetCustodyBalanceAsync(userId);

        var pending = 0;
        if (May(AdminPermissions.ApproveExpenses))
            pending += await _db.Expenses.InScope(User).CountAsync(e => e.Status == ExpenseStatus.PendingApproval);
        if (May(AdminPermissions.ApproveRefunds))
            pending += await _db.Refunds.InScope(User).CountAsync(r => r.Status == RefundStatus.PendingApproval);
        if (May(AdminPermissions.ApproveExemptions))
            pending += await _db.ExemptionRequests.InScope(User).CountAsync(r => r.Status == ExemptionRequestStatuses.Pending);
        if (May(AdminPermissions.ApproveCustody))
            pending += await _db.CustodyHandovers.CountAsync(h => h.Status == CustodyHandoverStatus.Pending);

        return View(new Model(term, matches, todayPayments, todayTotal, custody, pending));
    }
}

/// <summary>Directory of every finance ledger and report (المالية ← السجلات).</summary>
[Authorize]
public class MoneyRecordsController : Controller
{
    public IActionResult Index() => User.CanAccessSection("MoneyRecords") ? View() : Forbid();
}
