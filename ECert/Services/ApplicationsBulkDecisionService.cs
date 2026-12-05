using ECert.Data;
using ECert.Models;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

public enum BulkDecisionStatus
{
    NoSelection,
    InvalidAction,
    NoneEligible,
    Completed
}

/// <summary>Counts and outcome of a bulk approve/reject request.</summary>
public sealed record BulkDecisionResult(
    BulkDecisionStatus Status,
    string ActionKey,
    int Changed,
    int Skipped,
    int Full,
    int Failed);

/// <summary>
/// Applies approve/reject to a selection of applications. Only stages that still accept a decision
/// are touched, so a stale selection cannot reopen or overwrite a decided row. Each decision runs
/// through <see cref="EnrollmentWorkflowService"/>, and one audit entry records the batch.
/// </summary>
public class ApplicationsBulkDecisionService
{
    private readonly ECertDbContext _db;
    private readonly EnrollmentWorkflowService _workflow;
    private readonly AuditLogService _audit;

    public ApplicationsBulkDecisionService(
        ECertDbContext db, EnrollmentWorkflowService workflow, AuditLogService audit)
    {
        _db = db;
        _workflow = workflow;
        _audit = audit;
    }

    public async Task<BulkDecisionResult> DecideAsync(
        IReadOnlyCollection<int> ids,
        string? action,
        string? note,
        string processedBy,
        IReadOnlyCollection<int>? allowedCourseIds,
        CancellationToken ct = default)
    {
        var selectedIds = ids.Where(id => id > 0).Distinct().ToList();
        if (selectedIds.Count == 0)
            return new BulkDecisionResult(BulkDecisionStatus.NoSelection, string.Empty, 0, 0, 0, 0);

        var actionKey = action?.Trim().ToLowerInvariant();
        if (actionKey is not ("approve" or "reject"))
            return new BulkDecisionResult(BulkDecisionStatus.InvalidAction, actionKey ?? string.Empty, 0, 0, 0, 0);

        var query = _db.Applications
            .Include(a => a.Batch)
            .Include(a => a.Course)
            .Where(a => selectedIds.Contains(a.ApplicationId));

        if (allowedCourseIds is { } allowed)
            query = query.Where(a => allowed.Contains(a.CourseId));

        var selected = await query.ToListAsync(ct);

        var eligible = selected
            .Where(a => a.Stage is ApplicationStages.Submitted
                or ApplicationStages.UnderReview
                or ApplicationStages.Waitlisted)
            .ToList();
        var skipped = selectedIds.Count - eligible.Count;

        if (eligible.Count == 0)
            return new BulkDecisionResult(BulkDecisionStatus.NoneEligible, actionKey, 0, skipped, 0, 0);

        var changed = 0;
        var full = 0;
        var failed = 0;
        var reason = string.IsNullOrWhiteSpace(note) ? "تم الرفض ضمن إجراء جماعي" : note.Trim();

        foreach (var application in eligible)
        {
            try
            {
                if (actionKey == "approve")
                {
                    var result = await _workflow.ApproveAsync(application.ApplicationId, processedBy, ct);
                    if (result.Stage == ApplicationStages.Waitlisted)
                    {
                        full++;
                        continue;
                    }
                }
                else
                {
                    await _workflow.RejectAsync(application.ApplicationId, processedBy, reason, ct);
                }

                changed++;
            }
            catch (InvalidOperationException)
            {
                failed++;
            }
        }

        await _audit.LogAsync(processedBy, "BulkAction", "Application", null, null,
            $"Action: {actionKey}; Changed: {changed}; Skipped: {skipped}; Full: {full}; Failed: {failed}");

        return new BulkDecisionResult(
            BulkDecisionStatus.Completed, actionKey, changed, skipped, full, failed);
    }
}
