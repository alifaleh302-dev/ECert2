using ECert.Data;
using ECert.Models;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

public enum StudentAccountChangeStatus
{
    Disabled,
    Enabled,
    AlreadyDisabled,
    AlreadyEnabled,
    NotFound,
    Merged
}

public sealed record StudentAccountChangeResult(StudentAccountChangeStatus Status, Student? Student = null);

/// <summary>
/// Owns the staff-controlled active/inactive switch for a student account. Disabling revokes every
/// credential the portal and mobile app can use, not only the status flag that login checks.
/// </summary>
public class StudentAccountService
{
    private readonly ECertDbContext _db;
    private readonly AuditLogService _audit;

    public StudentAccountService(ECertDbContext db, AuditLogService audit)
    {
        _db = db;
        _audit = audit;
    }

    public async Task<StudentAccountChangeResult> DisableAsync(
        int studentId, string changedBy, string? reason = null, CancellationToken ct = default)
    {
        var student = await _db.Students.FirstOrDefaultAsync(s => s.StudentId == studentId, ct);
        if (student is null) return new(StudentAccountChangeStatus.NotFound);
        if (student.Status == StudentStatuses.Merged || student.MergedIntoStudentId is not null)
            return new(StudentAccountChangeStatus.Merged, student);
        if (student.Status == StudentStatuses.Inactive)
            return new(StudentAccountChangeStatus.AlreadyDisabled, student);

        var previousStatus = student.Status;
        var now = DateTime.Now;
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        student.Status = StudentStatuses.Inactive;
        student.UpdatedAt = now;
        await _db.SaveChangesAsync(ct);

        await _db.StudentRefreshTokens
            .Where(t => t.StudentId == studentId && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);
        await _db.StudentPushDevices
            .Where(d => d.StudentId == studentId)
            .ExecuteDeleteAsync(ct);
        await _db.StudentOtpChallenges
            .Where(c => c.StudentId == studentId && c.ConsumedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.ConsumedAt, now), ct);

        var detail = string.IsNullOrWhiteSpace(reason) ? null : $"Reason: {reason.Trim()}";
        await _audit.LogAsync(changedBy, "DisableStudentAccount", "Student", studentId,
            $"Status: {previousStatus}", detail is null ? "Status: Inactive" : $"Status: Inactive; {detail}");
        await transaction.CommitAsync(ct);

        return new(StudentAccountChangeStatus.Disabled, student);
    }

    public async Task<StudentAccountChangeResult> EnableAsync(
        int studentId, string changedBy, CancellationToken ct = default)
    {
        var student = await _db.Students.FirstOrDefaultAsync(s => s.StudentId == studentId, ct);
        if (student is null) return new(StudentAccountChangeStatus.NotFound);
        if (student.Status == StudentStatuses.Merged || student.MergedIntoStudentId is not null)
            return new(StudentAccountChangeStatus.Merged, student);
        if (student.Status == StudentStatuses.Active)
            return new(StudentAccountChangeStatus.AlreadyEnabled, student);

        var previousStatus = student.Status;
        student.Status = StudentStatuses.Active;
        student.UpdatedAt = DateTime.Now;
        await _db.SaveChangesAsync(ct);

        await _audit.LogAsync(changedBy, "EnableStudentAccount", "Student", studentId,
            $"Status: {previousStatus}", "Status: Active");

        return new(StudentAccountChangeStatus.Enabled, student);
    }
}
