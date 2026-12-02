using ECert.Data;
using ECert.Models;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

/// <summary>
/// The student's current relationship to one batch, read from both sides of the workflow: an
/// application that is still being processed and an enrollment that already exists. The public
/// registration screens and the submission guard must use this single answer so the UI and the
/// server never disagree about whether a second application is allowed.
/// </summary>
public sealed record ActiveBatchEnrollment(
    int BatchId,
    int? ApplicationId,
    string? ApplicationNumber,
    string? ApplicationStage,
    int? RegistrationId,
    string? RequestNumber,
    string? RegistrationStatus)
{
    private static readonly HashSet<string> ActiveApplicationStages = new(StringComparer.Ordinal)
    {
        ApplicationStages.Submitted,
        ApplicationStages.UnderReview,
        ApplicationStages.Waitlisted,
        ApplicationStages.Approved,
        ApplicationStages.Enrolled
    };

    private static readonly HashSet<string> InactiveRegistrationStatuses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Cancelled",
        "Withdrawn",
        "Rejected",
        "Archived"
    };

    public bool HasApplication => ApplicationId is not null;

    public bool HasRegistration => RegistrationId is not null;

    public bool IsRegistered => HasRegistration || ApplicationStage == ApplicationStages.Enrolled;

    public string StatusLabel => IsRegistered
        ? "مسجّل بالفعل في هذه الدفعة"
        : ApplicationStage switch
        {
            ApplicationStages.Approved => "طلبك مقبول — بانتظار إتمام الإجراءات",
            ApplicationStages.Waitlisted => "طلبك في قائمة الانتظار",
            ApplicationStages.UnderReview => "طلبك قيد المراجعة",
            ApplicationStages.Submitted => "طلبك قيد المراجعة",
            _ => "لديك طلب/تسجيل قائم"
        };

    public string ButtonLabel => IsRegistered
        ? "مسجّل بالفعل في هذه الدفعة"
        : $"{StatusLabel} — متابعة في البوابة";

    public string ReferenceNumber => RegistrationId is not null
        ? RequestNumber ?? string.Empty
        : ApplicationNumber ?? string.Empty;

    public string FollowUpMessage => IsRegistered
        ? $"لديك تسجيل قائم في هذه الدفعة برقم {ReferenceNumber}. تابع من بوابة الطالب: /portal"
        : $"لديك طلب قائم في هذه الدفعة برقم {ReferenceNumber} (الحالة: {ApplicationStages.Label(ApplicationStage)}). تابع من بوابة الطالب: /portal";

    public static bool IsActiveApplication(string? stage) => stage is not null && ActiveApplicationStages.Contains(stage);

    public static bool IsActiveRegistration(string? status) =>
        !string.IsNullOrWhiteSpace(status) && !InactiveRegistrationStatuses.Contains(status);
}

/// <summary>Reads active applications and current enrollments for the public course screens.</summary>
public class StudentEnrollmentStatusService
{
    private readonly ECertDbContext _db;

    public StudentEnrollmentStatusService(ECertDbContext db) => _db = db;

    public async Task<ActiveBatchEnrollment?> FindActiveAsync(int studentId, int batchId,
        CancellationToken ct = default)
    {
        var map = await FindActiveForBatchesAsync(studentId, new[] { batchId }, ct);
        return map.GetValueOrDefault(batchId);
    }

    public async Task<IReadOnlyDictionary<int, ActiveBatchEnrollment>> FindActiveForBatchesAsync(
        int studentId, IReadOnlyCollection<int> batchIds, CancellationToken ct = default)
    {
        if (batchIds.Count == 0)
            return new Dictionary<int, ActiveBatchEnrollment>();

        var ids = batchIds.Distinct().ToList();

        var applications = await _db.Applications.AsNoTracking()
            .Where(a => a.StudentId == studentId && ids.Contains(a.BatchId))
            .Where(a => a.Stage == ApplicationStages.Submitted ||
                        a.Stage == ApplicationStages.UnderReview ||
                        a.Stage == ApplicationStages.Waitlisted ||
                        a.Stage == ApplicationStages.Approved ||
                        a.Stage == ApplicationStages.Enrolled)
            .OrderByDescending(a => a.SubmittedAt)
            .ThenByDescending(a => a.ApplicationId)
            .ToListAsync(ct);

        var registrations = await _db.Registrations.AsNoTracking()
            .Where(r => r.StudentId == studentId && r.BatchId != null && ids.Contains(r.BatchId.Value))
            .Where(r => r.Status != "Cancelled" &&
                        r.Status != "Withdrawn" &&
                        r.Status != "Rejected" &&
                        r.Status != "Archived")
            .OrderByDescending(r => r.RegistrationDate)
            .ThenByDescending(r => r.RegistrationId)
            .ToListAsync(ct);

        var byBatch = new Dictionary<int, ActiveBatchEnrollment>();
        foreach (var application in applications)
        {
            if (byBatch.ContainsKey(application.BatchId)) continue;
            byBatch[application.BatchId] = new ActiveBatchEnrollment(
                application.BatchId,
                application.ApplicationId,
                application.ApplicationNumber,
                application.Stage,
                null,
                null,
                null);
        }

        foreach (var registration in registrations)
        {
            var batchId = registration.BatchId!.Value;
            var existing = byBatch.GetValueOrDefault(batchId);
            byBatch[batchId] = new ActiveBatchEnrollment(
                batchId,
                existing?.ApplicationId,
                existing?.ApplicationNumber,
                existing?.ApplicationStage,
                registration.RegistrationId,
                registration.RequestNumber,
                registration.Status);
        }

        return byBatch;
    }
}
