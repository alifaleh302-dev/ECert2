using System.Security.Cryptography;
using System.Text;
using ECert.Data;
using ECert.Models;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

public sealed record StudentPasswordLoginResult(
    bool Ok,
    Student? Student = null,
    string? Error = null,
    bool RequiresPasswordSetup = false);

public sealed record StudentPasswordSetupInfo(int StudentId, string Purpose, string? StaffInvitation = null);

public sealed record StudentRefreshTicket(string Token, DateTime ExpiresAt);

public sealed record StudentRefreshResult(
    bool Ok,
    Student? Student = null,
    string? RefreshToken = null,
    DateTime? RefreshExpiresAt = null,
    string? Error = null);

/// <summary>
/// Owns the portal's password, short-lived password-setup tokens and rotating mobile refresh tokens.
/// Passwords use BCrypt; setup and refresh tokens are never stored in clear.
/// </summary>
public class StudentAuthService
{
    public static readonly TimeSpan PasswordSetupTtl = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan RefreshTokenTtl = TimeSpan.FromDays(60);

    private const string ProtectorPurpose = "ECert.StudentPasswordSetup";

    private readonly ECertDbContext _db;
    private readonly StudentPortalService _students;
    private readonly IDataProtector _protector;
    private readonly StudentAccountInvitationService _invites;

    public StudentAuthService(
        ECertDbContext db,
        StudentPortalService students,
        IDataProtectionProvider dataProtection,
        StudentAccountInvitationService invites)
    {
        _db = db;
        _students = students;
        _invites = invites;
        _protector = dataProtection.CreateProtector(ProtectorPurpose);
    }

    public static bool IsEligible(Student? student) =>
        student is not null &&
        student.MergedIntoStudentId is null &&
        string.Equals(student.Status, StudentStatuses.Active, StringComparison.Ordinal);

    public async Task<Student?> FindByIdAsync(int studentId, CancellationToken ct = default) =>
        await _db.Students.FirstOrDefaultAsync(s => s.StudentId == studentId, ct);

    public async Task<StudentPasswordLoginResult> AuthenticateAsync(
        string? identifier, string? password, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(password))
            return new StudentPasswordLoginResult(false, Error: "أدخل كلمة المرور.");

        var destination = StudentLoginService.Resolve(identifier);
        if (destination is null)
            return new StudentPasswordLoginResult(false, Error: "بيانات الدخول غير صحيحة.");

        var student = destination.Channel == StudentOtpChallenge.EmailChannel
            ? await _students.FindByEmailAsync(destination.Destination, ct)
            : await _students.FindByPhoneAsync(destination.Destination, ct);

        if (!IsEligible(student))
            return new StudentPasswordLoginResult(false, Error: "بيانات الدخول غير صحيحة.");

        if (string.IsNullOrWhiteSpace(student!.PasswordHash))
            return new StudentPasswordLoginResult(
                false,
                student,
                "لم تضبط كلمة المرور بعد. استخدم رمز التحقق مرة واحدة لتفعيل الحساب.",
                RequiresPasswordSetup: true);

        return VerifyPassword(student, password)
            ? new StudentPasswordLoginResult(true, student)
            : new StudentPasswordLoginResult(false, Error: "بيانات الدخول غير صحيحة.");
    }

    public Task RecordInteractiveLoginAsync(int studentId, bool isApp, CancellationToken ct = default)
    {
        var occurred = DateTime.UtcNow;
        var channel = isApp ? "App" : "Web";
        return _db.Students.Where(s => s.StudentId == studentId && s.MergedIntoStudentId == null &&
                s.Status == StudentStatuses.Active &&
                (s.LastSuccessfulLoginUtc == null || s.LastSuccessfulLoginUtc < occurred))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.LastSuccessfulLoginUtc, occurred)
                .SetProperty(x => x.LastSuccessfulLoginChannel, channel), ct);
    }

    public static bool VerifyPassword(Student? student, string? password)
    {
        if (student?.PasswordHash is not { Length: > 0 } hash || string.IsNullOrEmpty(password))
            return false;

        try
        {
            return BCrypt.Net.BCrypt.Verify(password, hash);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Sets or resets the password and invalidates every outstanding refresh token.</summary>
    public async Task SetPasswordAsync(Student student, string password, CancellationToken ct = default)
    {
        student.PasswordHash = BCrypt.Net.BCrypt.HashPassword(password);
        student.PasswordUpdatedAt = DateTime.Now;
        student.UpdatedAt = DateTime.Now;
        await _db.SaveChangesAsync(ct);
        await RevokeAllRefreshTokensAsync(student.StudentId, ct);
    }

    public string CreatePasswordSetupToken(Student student, string purpose, string? staffInvitation = null)
    {
        var expires = DateTimeOffset.UtcNow.Add(PasswordSetupTtl).ToUnixTimeSeconds();
        var payload = $"{student.StudentId}|{purpose}|{expires}|{Guid.NewGuid():N}";
        return _protector.Protect(staffInvitation is null ? payload : $"{payload}|{staffInvitation}");
    }

    public StudentPasswordSetupInfo? ReadPasswordSetupToken(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;

        try
        {
            var parts = _protector.Unprotect(token).Split('|');
            if (parts.Length is not (4 or 5) ||
                !int.TryParse(parts[0], out var studentId) ||
                !long.TryParse(parts[2], out var expires) ||
                DateTimeOffset.UtcNow.ToUnixTimeSeconds() > expires)
                return null;

            return new StudentPasswordSetupInfo(studentId, parts[1], parts.Length == 5 ? parts[4] : null);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    public async Task<Student?> CompletePasswordSetupAsync(
        string? token, string newPassword, CancellationToken ct = default)
    {
        var info = ReadPasswordSetupToken(token);
        if (info is null) return null;

        var student = await FindByIdAsync(info.StudentId, ct);
        if (info.StaffInvitation is not null &&
            (await _invites.ReadVisitorAsync(info.StaffInvitation, ct) is not { } staff ||
             staff.Student.StudentId != info.StudentId || staff.Link.Purpose != info.Purpose)) return null;
        if (!IsEligible(student)) return null;

        // A first-time setup token cannot overwrite a password that another request already set.
        if (info.Purpose == StudentOtpChallenge.PurposeSetup &&
            !string.IsNullOrWhiteSpace(student!.PasswordHash))
            return null;

        await SetPasswordAsync(student!, newPassword, ct);
        return student;
    }

    public async Task<StudentRefreshTicket> IssueRefreshTokenAsync(
        Student student, string? clientAddress, string? userAgent, CancellationToken ct = default)
    {
        var raw = NewToken();
        var expires = DateTime.Now.Add(RefreshTokenTtl);
        _db.StudentRefreshTokens.Add(new StudentRefreshToken
        {
            StudentId = student.StudentId,
            TokenHash = HashToken(raw),
            ExpiresAt = expires,
            CreatedAt = DateTime.Now,
            ClientAddress = Truncate(clientAddress, 60),
            UserAgent = Truncate(userAgent, 300)
        });
        await _db.SaveChangesAsync(ct);
        return new StudentRefreshTicket(raw, expires);
    }

    /// <summary>Rotates a refresh token: the old one is revoked before a new one is issued.</summary>
    public async Task<StudentRefreshResult> RefreshAsync(
        string? refreshToken, string? clientAddress, string? userAgent, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(refreshToken))
            return new StudentRefreshResult(false, Error: "رمز التجديد مطلوب.");

        var hash = HashToken(refreshToken);
        var stored = await _db.StudentRefreshTokens
            .Include(t => t.Student)
            .FirstOrDefaultAsync(t => t.TokenHash == hash, ct);

        if (stored?.Student is null ||
            stored.RevokedAt is not null ||
            stored.ExpiresAt <= DateTime.Now ||
            !IsEligible(stored.Student) ||
            string.IsNullOrWhiteSpace(stored.Student.PasswordHash))
            return new StudentRefreshResult(false, Error: "انتهت صلاحية الجلسة. سجّل الدخول من جديد.");

        stored.RevokedAt = DateTime.Now;
        var fresh = await IssueRefreshTokenAsync(stored.Student, clientAddress, userAgent, ct);
        return new StudentRefreshResult(true, stored.Student, fresh.Token, fresh.ExpiresAt);
    }

    /// <summary>
    /// Resolves the owner even when the presented refresh token was already rotated, so logout can
    /// revoke the whole family instead of leaving a newer token alive on another device.
    /// </summary>
    public async Task<int?> FindStudentIdByRefreshTokenAsync(
        string? refreshToken, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(refreshToken)) return null;
        var hash = HashToken(refreshToken);
        return await _db.StudentRefreshTokens.AsNoTracking()
            .Where(t => t.TokenHash == hash)
            .Select(t => (int?)t.StudentId)
            .FirstOrDefaultAsync(ct);
    }

    public async Task RevokeAllRefreshTokensAsync(int studentId, CancellationToken ct = default) =>
        await _db.StudentRefreshTokens
            .Where(t => t.StudentId == studentId && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, DateTime.Now), ct);

    private static string NewToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .Replace('+', '-').Replace('/', '_').TrimEnd('=');

    private static string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static string? Truncate(string? value, int length) =>
        string.IsNullOrWhiteSpace(value) ? null : value[..Math.Min(value.Length, length)];
}
