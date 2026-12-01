using ECert.Data;
using ECert.Models;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

/// <summary>
/// Single source of truth for batch occupancy. A seat is taken by an enrollment that is held
/// (pending payment) or confirmed, so the public counter, the approval decision and the waitlist
/// promotion all read the same number.
/// </summary>
public class BatchCapacityService
{
    private readonly ECertDbContext _db;

    public BatchCapacityService(ECertDbContext db) => _db = db;

    public Task<int> OccupiedSeatsAsync(int batchId, CancellationToken ct = default) =>
        _db.Registrations.CountAsync(r =>
            r.BatchId == batchId &&
            (r.Status == EnrollmentStatuses.PendingPayment ||
             r.Status == EnrollmentStatuses.Accepted ||
             r.Status == EnrollmentStatuses.Suspended), ct);

    public Task<int> WaitlistCountAsync(int batchId, CancellationToken ct = default) =>
        _db.Applications.CountAsync(a =>
            a.BatchId == batchId && a.Stage == ApplicationStages.Waitlisted, ct);

    /// <summary>True when a seat is available; a capacity of zero means unlimited.</summary>
    public async Task<bool> HasCapacityAsync(int batchId, CancellationToken ct = default)
    {
        var capacity = await _db.CourseBatches
            .Where(b => b.BatchId == batchId)
            .Select(b => (int?)b.Capacity)
            .FirstOrDefaultAsync(ct);

        if (capacity is null || capacity <= 0) return true;

        return await OccupiedSeatsAsync(batchId, ct) < capacity.Value;
    }

    /// <summary>Fills the display-only counters on already-loaded batches in two queries.</summary>
    public async Task LoadCountersAsync(IReadOnlyCollection<CourseBatch> batches, CancellationToken ct = default)
    {
        if (batches.Count == 0) return;

        // Keep a List<int> so EF sees Enumerable.Contains rather than the span overload .NET 10
        // binds for arrays, which it cannot translate.
        var ids = batches.Select(b => b.BatchId).ToList();

        var occupied = await _db.Registrations
            .Where(r => r.BatchId != null && ids.Contains(r.BatchId.Value) &&
                        (r.Status == EnrollmentStatuses.PendingPayment ||
                         r.Status == EnrollmentStatuses.Accepted ||
                         r.Status == EnrollmentStatuses.Suspended))
            .GroupBy(r => r.BatchId!.Value)
            .Select(g => new { BatchId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.BatchId, x => x.Count, ct);

        var waiting = await _db.Applications
            .Where(a => ids.Contains(a.BatchId) && a.Stage == ApplicationStages.Waitlisted)
            .GroupBy(a => a.BatchId)
            .Select(g => new { BatchId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.BatchId, x => x.Count, ct);

        foreach (var batch in batches)
        {
            batch.OccupiedSeats = occupied.GetValueOrDefault(batch.BatchId);
            batch.WaitlistedCount = waiting.GetValueOrDefault(batch.BatchId);
        }
    }
}
