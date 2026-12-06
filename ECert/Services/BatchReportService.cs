using System.Security.Claims;
using ECert.Data;
using ECert.Models;
using ECert.Models.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

/// <summary>
/// Read-only reporting over the batch (intake) data: a filterable list of batches with live seat
/// counters and a per-batch drill-down covering the application funnel, the enrollment-status
/// distribution, the invoice totals and the roster. Every query is no-tracking and confined to the
/// caller's course scope, and the list counters are loaded in grouped queries rather than per row.
/// </summary>
public class BatchReportService
{
    private readonly ECertDbContext _db;

    public BatchReportService(ECertDbContext db) => _db = db;

    private static readonly string[] FunnelOrder =
    {
        ApplicationStages.Draft,
        ApplicationStages.Submitted,
        ApplicationStages.CorrectionRequested,
        ApplicationStages.UnderReview,
        ApplicationStages.Approved,
        ApplicationStages.Rejected,
        ApplicationStages.Waitlisted,
        ApplicationStages.Enrolled,
        ApplicationStages.Cancelled
    };

    private static readonly string[] RegistrationStatusOrder =
    {
        EnrollmentStatuses.PendingPayment,
        EnrollmentStatuses.Accepted,
        EnrollmentStatuses.Suspended,
        EnrollmentStatuses.Completed,
        EnrollmentStatuses.Withdrawn,
        EnrollmentStatuses.Cancelled,
        EnrollmentStatuses.Rejected,
        EnrollmentStatuses.Archived
    };

    /// <summary>The courses the caller may filter by, already confined to their course scope.</summary>
    public async Task<List<Course>> GetCoursesAsync(ClaimsPrincipal user, CancellationToken ct = default)
    {
        var query = _db.Courses.AsNoTracking().AsQueryable();
        if (user.AllowedCourseIds() is { } allowed)
            query = query.Where(c => allowed.Contains(c.CourseId));

        return await query.OrderBy(c => c.CourseNameArabic).ToListAsync(ct);
    }

    /// <summary>The filtered batch list with occupied seats, waitlist size and application totals.</summary>
    public async Task<List<BatchReportRowViewModel>> GetListAsync(
        ClaimsPrincipal user, BatchReportFilter filter, CancellationToken ct = default)
    {
        var query = _db.CourseBatches.AsNoTracking().Include(b => b.Course).AsQueryable();

        if (user.AllowedCourseIds() is { } allowed)
            query = query.Where(b => allowed.Contains(b.CourseId));

        if (filter.CourseId.HasValue)
            query = query.Where(b => b.CourseId == filter.CourseId.Value);

        if (!string.IsNullOrWhiteSpace(filter.Status))
            query = query.Where(b => b.Status == filter.Status);

        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var term = filter.Search.Trim();
            query = query.Where(b =>
                b.BatchCode.Contains(term) ||
                (b.Name != null && b.Name.Contains(term)) ||
                (b.Course != null && b.Course.CourseNameArabic != null && b.Course.CourseNameArabic.Contains(term)));
        }

        var batches = await query
            .OrderByDescending(b => b.StartDate ?? b.CreatedAt)
            .ToListAsync(ct);

        if (batches.Count == 0) return new List<BatchReportRowViewModel>();

        var ids = batches.Select(b => b.BatchId).ToList();

        var occupied = await _db.Registrations.AsNoTracking()
            .Where(r => r.BatchId != null && ids.Contains(r.BatchId.Value) &&
                        (r.Status == EnrollmentStatuses.PendingPayment ||
                         r.Status == EnrollmentStatuses.Accepted ||
                         r.Status == EnrollmentStatuses.Suspended))
            .GroupBy(r => r.BatchId!.Value)
            .Select(g => new { BatchId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.BatchId, x => x.Count, ct);

        var waiting = await _db.Applications.AsNoTracking()
            .Where(a => ids.Contains(a.BatchId) && a.Stage == ApplicationStages.Waitlisted)
            .GroupBy(a => a.BatchId)
            .Select(g => new { BatchId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.BatchId, x => x.Count, ct);

        var applications = await _db.Applications.AsNoTracking()
            .Where(a => ids.Contains(a.BatchId))
            .GroupBy(a => a.BatchId)
            .Select(g => new { BatchId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.BatchId, x => x.Count, ct);

        return batches.Select(b => new BatchReportRowViewModel
        {
            BatchId = b.BatchId,
            CourseId = b.CourseId,
            CourseName = b.Course?.CourseNameArabic ?? b.Course?.CourseNameEnglish ?? b.Course?.CourseName ?? "—",
            BatchCode = b.BatchCode,
            BatchName = b.Name,
            Status = b.Status,
            StartDate = b.StartDate,
            Capacity = b.Capacity,
            Occupied = occupied.GetValueOrDefault(b.BatchId),
            Waitlisted = waiting.GetValueOrDefault(b.BatchId),
            ApplicationsCount = applications.GetValueOrDefault(b.BatchId)
        }).ToList();
    }

    /// <summary>
    /// The per-batch report. Returns NotFound for a missing batch and Forbidden when the batch's
    /// course is outside the caller's scope, so the controller can map each to the right status.
    /// </summary>
    public async Task<BatchReportDetailResult> GetDetailAsync(
        ClaimsPrincipal user, int batchId, CancellationToken ct = default)
    {
        var batch = await _db.CourseBatches.AsNoTracking()
            .Include(b => b.Course)
            .FirstOrDefaultAsync(b => b.BatchId == batchId, ct);

        if (batch == null) return BatchReportDetailResult.NotFound();
        if (!user.CanAccessCourse(batch.CourseId)) return BatchReportDetailResult.Forbidden();

        var registrations = await _db.Registrations.AsNoTracking()
            .Where(r => r.BatchId == batchId)
            .Include(r => r.Invoice)
            .OrderBy(r => r.FullName)
            .ToListAsync(ct);

        var stageCounts = await _db.Applications.AsNoTracking()
            .Where(a => a.BatchId == batchId)
            .GroupBy(a => a.Stage)
            .Select(g => new { Stage = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Stage ?? string.Empty, x => x.Count, ct);

        var occupied = registrations.Count(r => EnrollmentStatuses.OccupiesSeat(r.Status));
        var waitlisted = stageCounts.GetValueOrDefault(ApplicationStages.Waitlisted);

        var invoices = registrations
            .Where(r => r.Invoice != null)
            .Select(r => r.Invoice!)
            .ToList();
        var activeInvoices = invoices.Where(i => i.Status != "Cancelled").ToList();

        var finance = new BatchFinanceViewModel
        {
            InvoiceCount = invoices.Count,
            TotalInvoiced = activeInvoices.Sum(i => i.TotalAmount),
            Paid = activeInvoices.Sum(i => i.PaidAmount),
            Remaining = activeInvoices.Sum(i => Math.Max(0m, i.TotalAmount - i.PaidAmount)),
            CancelledInvoiceCount = invoices.Count(i => i.Status == "Cancelled"),
            PaidInvoiceCount = invoices.Count(i => i.Status == "Paid")
        };

        var students = registrations.Select(r =>
        {
            var invoice = r.Invoice;
            return new BatchStudentRowViewModel
            {
                RegistrationId = r.RegistrationId,
                Name = string.IsNullOrWhiteSpace(r.FullName) ? "—" : r.FullName,
                Phone = r.Phone,
                RegistrationStatus = r.Status,
                RegistrationStatusLabel = EnrollmentStatuses.Label(r.Status),
                InvoiceNumber = invoice?.InvoiceNumber,
                InvoiceStatus = invoice?.Status,
                InvoiceStatusLabel = invoice == null ? "—" : InvoiceStatusLabel(invoice.Status),
                Paid = invoice?.PaidAmount ?? 0m,
                Remaining = invoice == null ? 0m : Math.Max(0m, invoice.TotalAmount - invoice.PaidAmount)
            };
        }).ToList();

        var detail = new BatchReportDetailViewModel
        {
            BatchId = batch.BatchId,
            CourseId = batch.CourseId,
            CourseName = batch.Course?.CourseNameArabic ?? batch.Course?.CourseNameEnglish ?? batch.Course?.CourseName ?? "—",
            BatchCode = batch.BatchCode,
            BatchName = batch.Name,
            Status = batch.Status,
            StartDate = batch.StartDate,
            EndDate = batch.EndDate,
            Capacity = batch.Capacity,
            Occupied = occupied,
            Waitlisted = waitlisted,
            OccupancyPercent = batch.Capacity > 0
                ? Math.Round(occupied * 100m / batch.Capacity, 1)
                : 0m,
            Stages = BuildStageFunnel(stageCounts),
            RegistrationStatuses = BuildRegistrationDistribution(registrations),
            Finance = finance,
            Students = students
        };

        return BatchReportDetailResult.Ok(detail);
    }

    private static List<BatchStageCountViewModel> BuildStageFunnel(IReadOnlyDictionary<string, int> counts)
    {
        var result = FunnelOrder
            .Select(stage => new BatchStageCountViewModel
            {
                Stage = stage,
                Label = ApplicationStages.Label(stage),
                Count = counts.GetValueOrDefault(stage)
            })
            .ToList();

        var extras = new[] { ApplicationStages.Withdrawn, ApplicationStages.Expired };
        foreach (var stage in extras)
        {
            var count = counts.GetValueOrDefault(stage);
            if (count > 0)
                result.Add(new BatchStageCountViewModel { Stage = stage, Label = ApplicationStages.Label(stage), Count = count });
        }

        var known = FunnelOrder.Concat(extras).ToHashSet(StringComparer.Ordinal);
        foreach (var pair in counts.Where(p => !known.Contains(p.Key) && p.Value > 0))
            result.Add(new BatchStageCountViewModel { Stage = pair.Key, Label = ApplicationStages.Label(pair.Key), Count = pair.Value });

        return result;
    }

    private static List<BatchRegistrationStatusCountViewModel> BuildRegistrationDistribution(
        IReadOnlyCollection<Registration> registrations)
    {
        var counts = registrations
            .GroupBy(r => r.Status ?? string.Empty)
            .ToDictionary(g => g.Key, g => g.Count());

        var result = RegistrationStatusOrder
            .Select(status => new BatchRegistrationStatusCountViewModel
            {
                Status = status,
                Label = EnrollmentStatuses.Label(status),
                Count = counts.GetValueOrDefault(status)
            })
            .Where(row => row.Count > 0)
            .ToList();

        var known = RegistrationStatusOrder.ToHashSet(StringComparer.Ordinal);
        foreach (var pair in counts.Where(p => !known.Contains(p.Key) && p.Value > 0))
            result.Add(new BatchRegistrationStatusCountViewModel { Status = pair.Key, Label = EnrollmentStatuses.Label(pair.Key), Count = pair.Value });

        return result;
    }

    private static string InvoiceStatusLabel(string? status) => status switch
    {
        "Paid" => "مدفوعة",
        "PartiallyPaid" => "مدفوعة جزئياً",
        "Unpaid" => "غير مدفوعة",
        "Cancelled" => "ملغاة",
        "Refunded" => "مستردة",
        "Exempted" => "معفاة",
        _ => status ?? "—"
    };
}

public enum BatchReportLookupStatus
{
    Ok,
    NotFound,
    Forbidden
}

/// <summary>The outcome of a batch lookup so the controller can answer NotFound/Forbid correctly.</summary>
public sealed record BatchReportDetailResult(BatchReportLookupStatus Status, BatchReportDetailViewModel? Detail)
{
    public static BatchReportDetailResult Ok(BatchReportDetailViewModel detail) =>
        new(BatchReportLookupStatus.Ok, detail);

    public static BatchReportDetailResult NotFound() =>
        new(BatchReportLookupStatus.NotFound, null);

    public static BatchReportDetailResult Forbidden() =>
        new(BatchReportLookupStatus.Forbidden, null);
}
