using ECert.Data;
using ECert.Models;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

public enum CertificateEligibilityCode
{
    Eligible,
    AlreadyIssued,
    RegistrationNotAccepted,
    BatchNotCompleted,
    CertificateFeeNotSelected,
    InvoiceMissing,
    InvoiceCancelled,
    CertificateFeeUnpaid,
    PendingRefund
}

public sealed record CertificateEligibilityResult(CertificateEligibilityCode Code, string? Message)
{
    public bool Eligible => Code == CertificateEligibilityCode.Eligible;

    public static readonly CertificateEligibilityResult EligibleResult = new(CertificateEligibilityCode.Eligible, null);

    public static CertificateEligibilityResult Blocked(CertificateEligibilityCode code) => code switch
    {
        CertificateEligibilityCode.AlreadyIssued => new(code, "صدرت الشهادة مسبقاً."),
        CertificateEligibilityCode.RegistrationNotAccepted => new(code, "التسجيل غير مكتمل."),
        CertificateEligibilityCode.BatchNotCompleted => new(code, "الدفعة لم تُغلق بعد."),
        CertificateEligibilityCode.CertificateFeeNotSelected => new(code, "لم تُفعّل رسوم الشهادة لهذا المتدرب."),
        CertificateEligibilityCode.InvoiceMissing => new(code, "لا توجد فاتورة لهذا التسجيل."),
        CertificateEligibilityCode.InvoiceCancelled => new(code, "فاتورة التسجيل ملغاة."),
        CertificateEligibilityCode.CertificateFeeUnpaid => new(code, "الفاتورة غير مسددة بالكامل."),
        CertificateEligibilityCode.PendingRefund => new(code, "يوجد طلب استرداد معلّق لهذا التسجيل."),
        _ => EligibleResult
    };
}

/// <summary>
/// The single gate for certificate issuance. The enrollment must be completed, its batch must be
/// closed, no refund may be pending, and the invoice must be fully settled. When the course defines
/// a certificate fee, the invoice must also contain the fee line.
/// </summary>
public class CertificateEligibilityService
{
    private readonly ECertDbContext _db;

    public CertificateEligibilityService(ECertDbContext db) => _db = db;

    public async Task<CertificateEligibilityResult> EvaluateAsync(Registration registration)
    {
        if (registration.Course == null)
            registration.Course = await _db.Courses.FirstOrDefaultAsync(c => c.CourseId == registration.CourseId);
        if (registration.Batch == null && registration.BatchId.HasValue)
            registration.Batch = await _db.CourseBatches.FirstOrDefaultAsync(b => b.BatchId == registration.BatchId.Value);

        var hasCertificateFee = registration.BatchId.HasValue && await _db.CourseFees.AnyAsync(f =>
            f.BatchId == registration.BatchId.Value &&
            f.FeeType == CourseFeeTypes.Certificate &&
            f.IsActive);

        if (registration.Invoice == null)
            registration.Invoice = await _db.Invoices
                .Include(i => i.Items)
                .FirstOrDefaultAsync(i => i.RegistrationId == registration.RegistrationId);

        var hasPendingRefund = await _db.Refunds.AnyAsync(r =>
            r.RegistrationId == registration.RegistrationId &&
            r.Status == RefundStatus.PendingApproval);

        return Evaluate(registration, hasCertificateFee, hasPendingRefund);
    }

    /// <summary>In-memory evaluation for callers that already loaded Course and Invoice.Items.</summary>
    public CertificateEligibilityResult Evaluate(Registration registration, bool courseHasCertificateFee,
        bool hasPendingRefund = false)
    {
        if (registration.CertificateIssued)
            return CertificateEligibilityResult.Blocked(CertificateEligibilityCode.AlreadyIssued);

        if (!string.Equals(registration.Status, EnrollmentStatuses.Completed, StringComparison.OrdinalIgnoreCase))
            return CertificateEligibilityResult.Blocked(CertificateEligibilityCode.RegistrationNotAccepted);

        if (registration.Batch == null ||
            !string.Equals(registration.Batch.Status, BatchStatuses.Completed, StringComparison.OrdinalIgnoreCase))
            return CertificateEligibilityResult.Blocked(CertificateEligibilityCode.BatchNotCompleted);

        if (hasPendingRefund)
            return CertificateEligibilityResult.Blocked(CertificateEligibilityCode.PendingRefund);

        var invoice = registration.Invoice;
        if (invoice == null)
        {
            // A free course without a certificate fee needs no invoice at all.
            if (!courseHasCertificateFee && (registration.Batch?.FinalPrice ?? 0m) <= 0)
                return CertificateEligibilityResult.EligibleResult;

            return CertificateEligibilityResult.Blocked(CertificateEligibilityCode.InvoiceMissing);
        }

        if (string.Equals(invoice.Status, "Cancelled", StringComparison.OrdinalIgnoreCase))
            return CertificateEligibilityResult.Blocked(CertificateEligibilityCode.InvoiceCancelled);

        if (courseHasCertificateFee)
        {
            var certificateItem = invoice.Items.FirstOrDefault(i =>
                string.Equals(i.FeeType, CourseFeeTypes.Certificate, StringComparison.OrdinalIgnoreCase));
            if (certificateItem == null)
                return CertificateEligibilityResult.Blocked(CertificateEligibilityCode.CertificateFeeNotSelected);
        }

        if (invoice.TotalAmount > 0 && invoice.PaidAmount < invoice.TotalAmount)
            return CertificateEligibilityResult.Blocked(CertificateEligibilityCode.CertificateFeeUnpaid);

        return CertificateEligibilityResult.EligibleResult;
    }

    /// <summary>The batch ids (from the given set) that define an active certificate fee.</summary>
    public async Task<HashSet<int>> BatchIdsWithCertificateFeeAsync(IReadOnlyCollection<int> batchIds)
    {
        if (batchIds.Count == 0) return new HashSet<int>();

        var idsToCheck = batchIds.ToList();
        var ids = await _db.CourseFees
            .Where(f => idsToCheck.Contains(f.BatchId) &&
                        f.FeeType == CourseFeeTypes.Certificate &&
                        f.IsActive)
            .Select(f => f.BatchId)
            .Distinct()
            .ToListAsync();

        return ids.ToHashSet();
    }
}
