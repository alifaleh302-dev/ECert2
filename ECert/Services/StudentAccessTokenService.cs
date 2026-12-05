using System.Security.Cryptography;
using ECert.Models;
using Microsoft.AspNetCore.DataProtection;

namespace ECert.Services;

public sealed record StudentAccessTokenIssue(string Token, DateTimeOffset ExpiresAt);

/// <summary>
/// Issues and validates the mobile client's short-lived, stateless access token. The payload is
/// encrypted with Data Protection (keys persist in MySQL), so it cannot be read or forged by the
/// client. A password change, a status change or a merge invalidates the token because the stored
/// password stamp stops matching.
/// </summary>
public class StudentAccessTokenService
{
    public static readonly TimeSpan AccessTokenTtl = TimeSpan.FromMinutes(30);

    private const string ProtectorPurpose = "ECert.StudentAccessToken";
    private const int PartCount = 4;

    private readonly IDataProtector _protector;

    public StudentAccessTokenService(IDataProtectionProvider dataProtection)
        => _protector = dataProtection.CreateProtector(ProtectorPurpose);

    public StudentAccessTokenIssue Create(Student student)
    {
        var expiresAt = DateTimeOffset.UtcNow.Add(AccessTokenTtl);
        var payload = string.Join('|',
            student.StudentId.ToString(),
            StudentAuth.PasswordStamp(student),
            expiresAt.ToUnixTimeSeconds().ToString(),
            Guid.NewGuid().ToString("N"));

        return new StudentAccessTokenIssue(_protector.Protect(payload), expiresAt);
    }

    /// <summary>Decrypts and validates a token, returning its ticket or null when it is unusable.</summary>
    public StudentAccessTokenTicket? Read(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;

        try
        {
            var parts = _protector.Unprotect(token).Split('|');
            if (parts.Length != PartCount ||
                !int.TryParse(parts[0], out var studentId) ||
                !long.TryParse(parts[2], out var expires))
                return null;

            var expiresAt = DateTimeOffset.FromUnixTimeSeconds(expires);
            if (DateTimeOffset.UtcNow > expiresAt) return null;

            return new StudentAccessTokenTicket(studentId, parts[1], expiresAt);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return null;
        }
    }
}

public sealed record StudentAccessTokenTicket(int StudentId, string PasswordStamp, DateTimeOffset ExpiresAt);
