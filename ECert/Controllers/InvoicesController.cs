using ECert.Data;
using ECert.Models;
using ECert.Models.ViewModels;
using ECert.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ECert.Controllers;

[Authorize]
public class InvoicesController : Controller
{
    private readonly ECertDbContext _db;
    private readonly AuditLogService _audit;
    private readonly FinancialLedgerService _ledger;
    private readonly RegistrationInvoiceService _invoiceService;
    private readonly RegistrationFeeService _feeService;
    public InvoicesController(ECertDbContext db, AuditLogService audit, FinancialLedgerService ledger,
        RegistrationInvoiceService invoiceService, RegistrationFeeService feeService)
    {
        _db = db;
        _audit = audit;
        _ledger = ledger;
        _invoiceService = invoiceService;
        _feeService = feeService;
    }

    private bool HasPermission(string perm) => User.HasClaim(c => c.Type == "Permission" && c.Value == perm);

    /// <summary>An invoice is reachable only when its registration's course is inside the scope.</summary>
    private bool CanAccess(Invoice invoice) =>
        invoice.Registration != null && User.CanAccessCourse(invoice.Registration.CourseId);

    public async Task<IActionResult> Index(string? status, string? search)
    {
        // The section is opened by the read-only view-invoices permission or the finance umbrella.
        if (!User.CanAccessSection("Invoices")) return Forbid();
        var query = _db.Invoices.Include(i => i.Payments).Include(i => i.Registration).InScope(User).AsQueryable();
        if (!string.IsNullOrEmpty(status)) query = query.Where(i => i.Status == status);
        if (!string.IsNullOrEmpty(search))
        {
            query = query.Where(i => i.InvoiceNumber.Contains(search) || i.TraineeName.Contains(search) || (i.TraineeNameArabic != null && i.TraineeNameArabic.Contains(search)) || (i.TraineeNameEnglish != null && i.TraineeNameEnglish.Contains(search)) || i.TraineePhone.Contains(search) || i.CourseName.Contains(search) || (i.CourseNameArabic != null && i.CourseNameArabic.Contains(search)) || (i.CourseNameEnglish != null && i.CourseNameEnglish.Contains(search)));
        }
        ViewBag.Invoices = await query.OrderByDescending(i => i.CreatedAt).ToListAsync();
        ViewBag.Status = status;
        ViewBag.Search = search;
        return View();
    }

    [HttpGet]
    public async Task<IActionResult> Create(int registrationId)
    {
        if (!HasPermission("manage-finance")) return Forbid();
        var reg = await _db.Registrations.Include(r => r.Course).Include(r => r.Invoice).FirstOrDefaultAsync(r => r.RegistrationId == registrationId);
        if (reg == null) return NotFound();
        if (!User.CanAccessCourseOf(reg)) return Forbid();
        if (reg.Status != "Accepted") { TempData["Error"] = "لا يمكن إنشاء فاتورة إلا لتسجيل مقبول."; return RedirectToAction("Index"); }
        if (reg.Invoice != null) { TempData["Error"] = $"توجد فاتورة بالفعل لهذا التسجيل: {reg.Invoice.InvoiceNumber}"; return RedirectToAction("Index"); }

        ViewBag.Registration = reg;
        return View();
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(int registrationId, DateTime? dueDate)
    {
        if (!HasPermission("manage-finance")) return Forbid();
        var reg = await _db.Registrations.Include(r => r.Course).FirstOrDefaultAsync(r => r.RegistrationId == registrationId);
        if (reg == null) return NotFound();
        if (!User.CanAccessCourseOf(reg)) return Forbid();

        if (reg.Status != "Accepted")
        {
            TempData["Error"] = "لا يمكن إنشاء فاتورة إلا لتسجيل مقبول.";
            return RedirectToAction("Index");
        }

        var invoice = await _invoiceService.EnsureForAcceptedAsync(reg, User.Identity?.Name ?? "System");
        invoice.DueDate = dueDate;
        await _db.SaveChangesAsync();

        await _audit.LogAsync(User.Identity?.Name ?? "", "Create", "Invoice", invoice.InvoiceId, null, $"Invoice: {invoice.InvoiceNumber}, Amount: {invoice.TotalAmount}");

        TempData["Success"] = $"تم إنشاء/تأكيد الفاتورة {invoice.InvoiceNumber} بنجاح.";
        return RedirectToAction("Index");
    }

    public async Task<IActionResult> Details(int id)
    {
        // Same gate as the listing: the finance umbrella also opens an invoice's detail page.
        if (!User.CanAccessSection("Invoices")) return Forbid();
        var invoice = await _db.Invoices
            .Include(i => i.Payments)
            .Include(i => i.Items)
            .Include(i => i.Registration).ThenInclude(r => r!.Course)
            .Include(i => i.Registration).ThenInclude(r => r!.Batch).ThenInclude(b => b!.Fees)
            .Include(i => i.Registration).ThenInclude(r => r!.Fees)
            .FirstOrDefaultAsync(i => i.InvoiceId == id);
        if (invoice == null) return NotFound();
        if (!CanAccess(invoice)) return Forbid();

        var registration = invoice.Registration;
        var application = invoice.RegistrationId > 0
            ? await _db.Applications.AsNoTracking()
                .FirstOrDefaultAsync(a => a.EnrollmentId == invoice.RegistrationId)
            : null;

        var certificateFee = registration?.Batch?.CertificateFee;
        var certificateActive = registration != null &&
            (registration.Fees.Any(f => f.IsSelected &&
                    string.Equals(f.FeeType, CourseFeeTypes.Certificate, StringComparison.OrdinalIgnoreCase)) ||
             invoice.Items.Any(i =>
                    string.Equals(i.FeeType, CourseFeeTypes.Certificate, StringComparison.OrdinalIgnoreCase)));

        ViewBag.LinkedApplicationId = application?.ApplicationId;
        ViewBag.StudentId = registration?.StudentId;
        ViewBag.CanManageFees = User.HasAnyPermission(AdminPermissions.ManageFinance, AdminPermissions.ManageRegistrations);
        ViewBag.CertificateFee = certificateFee;
        ViewBag.CertificateActive = certificateActive;
        ViewBag.RegistrationStatus = registration?.Status;
        return View(invoice);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ApplyExemption(ApplyExemptionViewModel model)
    {
        if (!User.HasAnyPermission(AdminPermissions.ManageFinance, AdminPermissions.ManageRegistrations)) return Forbid();

        var registration = await _db.Registrations
            .Include(r => r.Course)
            .Include(r => r.Invoice)
            .FirstOrDefaultAsync(r => r.RegistrationId == model.RegistrationId);
        if (registration == null) return NotFound();
        if (!User.CanAccessCourseOf(registration)) return Forbid();

        var invoiceId = registration.Invoice?.InvoiceId;
        if (registration.Status is not (EnrollmentStatuses.PendingPayment or EnrollmentStatuses.Accepted))
        {
            TempData["Error"] = "يمكن تطبيق الإعفاء على القيود النشطة أو بانتظار الدفع فقط.";
            return invoiceId.HasValue ? RedirectToAction(nameof(Details), new { id = invoiceId }) : RedirectToAction(nameof(Index));
        }

        if (!ModelState.IsValid)
        {
            TempData["Error"] = string.Join(" ", ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage));
            return invoiceId.HasValue ? RedirectToAction(nameof(Details), new { id = invoiceId }) : RedirectToAction(nameof(Index));
        }

        try
        {
            await _invoiceService.ApplyExemptionAsync(registration, model.ExemptionAmount, model.Reason,
                User.Identity?.Name ?? "System");
            await _db.SaveChangesAsync();

            _ledger.AddAudit(User.Identity?.Name ?? "System", FinancialActionTypes.Exemption, registration.ExemptionAmount,
                referenceType: "Registration", referenceId: registration.RegistrationId,
                details: $"إعفاء على القيد {registration.RequestNumber} — السبب: {registration.ExemptionReason ?? "-"}");
            await _db.SaveChangesAsync();

            await _audit.LogAsync(User.Identity?.Name ?? "", "ApplyExemption", "Invoice", invoiceId, null,
                $"Exemption: {registration.ExemptionAmount}; Reason: {registration.ExemptionReason ?? "-"}");
            TempData["Success"] = registration.ExemptionAmount > 0
                ? $"تم تطبيق إعفاء بقيمة {registration.ExemptionAmount:N2} وتحديث رصيد الفاتورة."
                : "تم إلغاء الإعفاء وإعادة الرسوم إلى قيمتها الأصلية.";
        }
        catch (InvalidOperationException ex)
        {
            TempData["Error"] = ex.Message;
        }

        return invoiceId.HasValue ? RedirectToAction(nameof(Details), new { id = invoiceId }) : RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ActivateCertificateFee(int registrationId)
    {
        if (!User.HasAnyPermission(AdminPermissions.ManageFinance, AdminPermissions.ManageRegistrations)) return Forbid();

        var registration = await _db.Registrations
            .Include(r => r.Batch).ThenInclude(b => b!.Fees)
            .Include(r => r.Invoice)
            .FirstOrDefaultAsync(r => r.RegistrationId == registrationId);
        if (registration == null) return NotFound();
        if (!User.CanAccessCourseOf(registration)) return Forbid();

        var result = await _feeService.ActivateCertificateFeeAsync(registration, User.Identity?.Name ?? "System");
        TempData[result.Success ? "Success" : "Error"] = result.Message;
        return registration.Invoice != null
            ? RedirectToAction(nameof(Details), new { id = registration.Invoice.InvoiceId })
            : RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CancelCertificateFee(int registrationId)
    {
        if (!User.HasAnyPermission(AdminPermissions.ManageFinance, AdminPermissions.ManageRegistrations)) return Forbid();

        var registration = await _db.Registrations
            .Include(r => r.Batch).ThenInclude(b => b!.Fees)
            .Include(r => r.Invoice)
            .FirstOrDefaultAsync(r => r.RegistrationId == registrationId);
        if (registration == null) return NotFound();
        if (!User.CanAccessCourseOf(registration)) return Forbid();

        var result = await _feeService.CancelCertificateFeeAsync(registration, User.Identity?.Name ?? "System");
        TempData[result.Success ? "Success" : "Error"] = result.Message;
        return registration.Invoice != null
            ? RedirectToAction(nameof(Details), new { id = registration.Invoice.InvoiceId })
            : RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Cancel(int id)
    {
        if (!HasPermission("manage-finance")) return Forbid();
        var invoice = await _db.Invoices.Include(i => i.Registration).Include(i => i.Payments).FirstOrDefaultAsync(i => i.InvoiceId == id);
        if (invoice == null) return NotFound();
        if (!CanAccess(invoice)) return Forbid();

        // Cancelling an invoice that still carries money would silently strand those payments,
        // so the operator must first delete the payments (which recomputes the balance).
        if (invoice.Payments.Any(p => !p.IsCancelled))
        {
            TempData["Error"] = "لا يمكن إلغاء فاتورة تحتوي على دفعات نشطة. احذف الدفعات أولاً.";
            return RedirectToAction("Details", new { id });
        }

        invoice.Status = "Cancelled";
        invoice.CancelledBy = User.Identity?.Name ?? "System";
        invoice.CancelledAt = DateTime.Now;

        // Every receipt issued against this invoice is void with it: clearing the public ids makes
        // their QR codes and /r/{id} links stop resolving, so a cancelled invoice's vouchers can never
        // verify as genuine money received.
        _ledger.VoidInvoiceReceipts(invoice.Payments);

        await _db.SaveChangesAsync();
        await _audit.LogAsync(User.Identity?.Name ?? "", "Cancel", "Invoice", id);
        TempData["Success"] = "تم إلغاء الفاتورة وإبطال سنداتها.";
        return RedirectToAction("Index");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Restore(int id)
    {
        if (!HasPermission("manage-finance")) return Forbid();
        var invoice = await _db.Invoices.Include(i => i.Registration).FirstOrDefaultAsync(i => i.InvoiceId == id);
        if (invoice == null) return NotFound();
        if (!CanAccess(invoice)) return Forbid();
        // Restore to appropriate status based on paid amount
        if (invoice.PaidAmount >= invoice.TotalAmount)
            invoice.Status = "Paid";
        else if (invoice.PaidAmount > 0)
            invoice.Status = "PartiallyPaid";
        else
            invoice.Status = "Unpaid";
        invoice.RestoredBy = User.Identity?.Name ?? "System";
        invoice.RestoredAt = DateTime.Now;
        await _db.SaveChangesAsync();
        await _audit.LogAsync(User.Identity?.Name ?? "", "Restore", "Invoice", id);
        TempData["Success"] = "تم استعادة الفاتورة.";
        return RedirectToAction("Index");
    }
}
