using ECert.Data;
using ECert.Models;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

public sealed record StudentMergeResult(
    int KeeperStudentId,
    int MergedStudentId,
    int MovedEnrollments,
    int MovedApplications);

public sealed record StudentMergePreview(
    int DuplicateStudentId,
    int KeeperStudentId,
    int Enrollments,
    int Applications,
    int OpenApplications,
    IReadOnlyList<string> Blockers)
{
    public bool CanMerge => Blockers.Count == 0;
}

/// <summary>
/// Merges a duplicate student identity into the one that should survive. Enrollments and
/// applications move to the keeper, missing profile fields are filled from the duplicate, and the
/// old row becomes a read-only alias so sign-in and future applications resolve to the keeper.
/// </summary>
public class StudentMergeService
{
    private readonly ECertDbContext _db;
    private readonly AuditLogService _audit;

    public StudentMergeService(ECertDbContext db, AuditLogService audit)
    {
        _db = db;
        _audit = audit;
    }

    /// <summary>
    /// Describes what a merge would move and whether it is safe, without changing anything. The
    /// merge itself repeats every check, so a stale preview can never authorize an unsafe merge.
    /// </summary>
    public async Task<StudentMergePreview> PreviewAsync(int duplicateId, int keeperId,
        CancellationToken ct = default)
    {
        var duplicate = await _db.Students.AsNoTracking().FirstOrDefaultAsync(s => s.StudentId == duplicateId, ct);
        var keeper = await _db.Students.AsNoTracking().FirstOrDefaultAsync(s => s.StudentId == keeperId, ct);

        var blockers = new List<string>();
        if (duplicate is null) blockers.Add("الطالب المكرر غير موجود.");
        if (keeper is null) blockers.Add("الطالب الأساسي غير موجود.");
        if (duplicateId == keeperId) blockers.Add("اختر طالباً مختلفاً للدمج.");

        var enrollments = await _db.Registrations.CountAsync(r => r.StudentId == duplicateId, ct);
        var applications = await _db.Applications.CountAsync(a => a.StudentId == duplicateId, ct);
        var openApplications = await _db.Applications.CountAsync(a => a.StudentId == duplicateId &&
            (a.Stage == ApplicationStages.Submitted || a.Stage == ApplicationStages.UnderReview ||
             a.Stage == ApplicationStages.Waitlisted || a.Stage == ApplicationStages.Approved ||
             a.Stage == ApplicationStages.Enrolled || a.Stage == ApplicationStages.CorrectionRequested), ct);

        if (duplicate is not null && (duplicate.Status == StudentStatuses.Merged || duplicate.MergedIntoStudentId != null))
            blockers.Add("هذا الطالب مدموج بالفعل.");
        if (keeper is not null && (keeper.Status == StudentStatuses.Merged || keeper.MergedIntoStudentId != null))
            blockers.Add("لا يمكن الدمج في هوية مدموجة.");

        if (blockers.Count == 0)
        {
            try
            {
                await EnsureNoConflictsAsync(duplicateId, keeperId, ct);
            }
            catch (InvalidOperationException ex)
            {
                blockers.Add(ex.Message);
            }
        }

        return new StudentMergePreview(duplicateId, keeperId, enrollments, applications, openApplications, blockers);
    }

    public async Task<StudentMergeResult> MergeAsync(int duplicateId, int keeperId, string by,
        CancellationToken ct = default)
    {
        if (duplicateId == keeperId)
            throw new InvalidOperationException("اختر طالباً مختلفاً للدمج.");

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);

        var students = await _db.Students
            .Where(s => s.StudentId == duplicateId || s.StudentId == keeperId)
            .ToListAsync(ct);

        var duplicate = students.FirstOrDefault(s => s.StudentId == duplicateId)
            ?? throw new InvalidOperationException("الطالب المكرر غير موجود.");
        var keeper = students.FirstOrDefault(s => s.StudentId == keeperId)
            ?? throw new InvalidOperationException("الطالب الأساسي غير موجود.");

        if (duplicate.Status == StudentStatuses.Merged || duplicate.MergedIntoStudentId != null)
            throw new InvalidOperationException("هذا الطالب مدموج بالفعل.");
        if (keeper.Status == StudentStatuses.Merged || keeper.MergedIntoStudentId != null)
            throw new InvalidOperationException("لا يمكن الدمج في هوية مدموجة.");

        await EnsureNoConflictsAsync(duplicateId, keeperId, ct);

        var movedEnrollments = await _db.Registrations
            .Where(r => r.StudentId == duplicateId)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.StudentId, keeperId), ct);

        var movedApplications = await _db.Applications
            .Where(a => a.StudentId == duplicateId)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.StudentId, keeperId), ct);

        // Codes and refresh tokens already issued to the duplicate must not open a session for the
        // retired identity.
        await _db.StudentOtpChallenges
            .Where(c => c.StudentId == duplicateId && c.ConsumedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.ConsumedAt, DateTime.Now), ct);

        await _db.StudentRefreshTokens
            .Where(t => t.StudentId == duplicateId && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, DateTime.Now), ct);

        // Free the retired row's unique email key before the keeper takes it over; a single
        // SaveChanges could otherwise update the keeper first and trip the unique index.
        var duplicateEmail = duplicate.Email;
        var duplicateEmailVerifiedAt = duplicate.EmailVerifiedAt;
        var duplicatePhone = duplicate.Phone;
        var duplicatePhoneVerifiedAt = duplicate.PhoneVerifiedAt;
        duplicate.Email = null;
        duplicate.EmailVerifiedAt = null;
        await _db.SaveChangesAsync(ct);

        MergeProfile(keeper, duplicate, duplicateEmail, duplicateEmailVerifiedAt,
            duplicatePhone, duplicatePhoneVerifiedAt);

        if (keeper.UserId == null && duplicate.UserId != null)
            keeper.UserId = duplicate.UserId;
        duplicate.UserId = null;

        duplicate.Status = StudentStatuses.Merged;
        duplicate.MergedIntoStudentId = keeperId;
        duplicate.MergedAt = DateTime.Now;
        duplicate.UpdatedAt = DateTime.Now;
        // Free the phone so a future applicant with the same number resolves to the keeper instead of
        // this retired alias. "MERGED-<id>" fits StringLength(30) and stays unique.
        duplicate.Phone = $"MERGED-{duplicate.StudentId}";
        duplicate.Notes = AppendNote(duplicate.Notes,
            $"دُمج هذا الملف في {keeper.StudentNumber} ({keeper.FullName}) بتاريخ {DateTime.Now:yyyy-MM-dd HH:mm}.");

        await _db.SaveChangesAsync(ct);

        await _audit.LogAsync(by, "Merge", "Student", keeperId,
            $"{duplicate.StudentNumber} ({duplicate.FullName})",
            $"Enrollments: {movedEnrollments}; applications: {movedApplications}");

        await transaction.CommitAsync(ct);

        return new StudentMergeResult(keeperId, duplicateId, movedEnrollments, movedApplications);
    }

    private async Task EnsureNoConflictsAsync(int duplicateId, int keeperId, CancellationToken ct)
    {
        var duplicateApplications = await _db.Applications
            .Where(a => a.StudentId == duplicateId &&
                        (a.Stage == ApplicationStages.Submitted ||
                         a.Stage == ApplicationStages.UnderReview ||
                         a.Stage == ApplicationStages.Waitlisted ||
                         a.Stage == ApplicationStages.Approved ||
                         a.Stage == ApplicationStages.Enrolled ||
                         a.Stage == ApplicationStages.CorrectionRequested))
            .Select(a => a.BatchId)
            .ToListAsync(ct);

        var keeperApplications = await _db.Applications
            .Where(a => a.StudentId == keeperId &&
                        (a.Stage == ApplicationStages.Submitted ||
                         a.Stage == ApplicationStages.UnderReview ||
                         a.Stage == ApplicationStages.Waitlisted ||
                         a.Stage == ApplicationStages.Approved ||
                         a.Stage == ApplicationStages.Enrolled ||
                         a.Stage == ApplicationStages.CorrectionRequested))
            .Select(a => a.BatchId)
            .ToListAsync(ct);

        var sharedApplicationBatch = duplicateApplications.Intersect(keeperApplications).FirstOrDefault();
        if (sharedApplicationBatch > 0)
            throw new InvalidOperationException(
                "يوجد طلب نشط لكلا الهويتين في الدفعة نفسها. أنهِ أحدهما قبل الدمج.");

        var duplicateSeats = await _db.Registrations
            .Where(r => r.StudentId == duplicateId && r.BatchId != null &&
                        (r.Status == EnrollmentStatuses.PendingPayment ||
                         r.Status == EnrollmentStatuses.Accepted ||
                         r.Status == EnrollmentStatuses.Suspended))
            .Select(r => r.BatchId!.Value)
            .ToListAsync(ct);

        var keeperSeats = await _db.Registrations
            .Where(r => r.StudentId == keeperId && r.BatchId != null &&
                        (r.Status == EnrollmentStatuses.PendingPayment ||
                         r.Status == EnrollmentStatuses.Accepted ||
                         r.Status == EnrollmentStatuses.Suspended))
            .Select(r => r.BatchId!.Value)
            .ToListAsync(ct);

        if (duplicateSeats.Intersect(keeperSeats).Any())
            throw new InvalidOperationException(
                "يوجد قيد نشط لكلا الهويتين في الدفعة نفسها. انقل أو اسحب أحد القيدين قبل الدمج.");
    }

    private static void MergeProfile(Student keeper, Student duplicate,
        string? duplicateEmail, DateTime? duplicateEmailVerifiedAt,
        string? duplicatePhone, DateTime? duplicatePhoneVerifiedAt)
    {
        keeper.FullNameArabic ??= duplicate.FullNameArabic;
        keeper.FullNameEnglish ??= duplicate.FullNameEnglish;
        keeper.Gender ??= duplicate.Gender;

        keeper.Email = StudentDirectoryService.NormalizeEmail(keeper.Email);
        if (string.IsNullOrWhiteSpace(keeper.Email) &&
            duplicateEmailVerifiedAt != null &&
            !string.IsNullOrWhiteSpace(duplicateEmail))
        {
            keeper.Email = StudentDirectoryService.NormalizeEmail(duplicateEmail);
            keeper.EmailVerifiedAt = duplicateEmailVerifiedAt;
        }

        if (keeper.PhoneVerifiedAt is null &&
            duplicatePhoneVerifiedAt != null &&
            !string.IsNullOrWhiteSpace(duplicatePhone) &&
            string.Equals(keeper.Phone, duplicatePhone, StringComparison.Ordinal))
        {
            keeper.PhoneVerifiedAt = duplicatePhoneVerifiedAt;
        }

        keeper.HeardFrom ??= duplicate.HeardFrom;
        keeper.UniversityId ??= duplicate.UniversityId;
        keeper.CollegeId ??= duplicate.CollegeId;
        keeper.AcademicSpecializationId ??= duplicate.AcademicSpecializationId;
        keeper.AcademicLevel ??= duplicate.AcademicLevel;
        keeper.UniversityNameSnapshot ??= duplicate.UniversityNameSnapshot;
        keeper.CollegeNameSnapshot ??= duplicate.CollegeNameSnapshot;
        keeper.SpecializationNameSnapshot ??= duplicate.SpecializationNameSnapshot;

        // A first-time password on the duplicate follows the merged identity; a credential on a
        // retired record is always cleared when the keeper already has one.
        if (string.IsNullOrWhiteSpace(keeper.PasswordHash) &&
            !string.IsNullOrWhiteSpace(duplicate.PasswordHash))
        {
            keeper.PasswordHash = duplicate.PasswordHash;
            keeper.PasswordUpdatedAt = duplicate.PasswordUpdatedAt;
        }

        duplicate.PasswordHash = null;
        duplicate.PasswordUpdatedAt = null;
        keeper.UpdatedAt = DateTime.Now;
    }

    private static string AppendNote(string? existing, string note) =>
        string.IsNullOrWhiteSpace(existing) ? note : $"{existing}\n{note}";
}
