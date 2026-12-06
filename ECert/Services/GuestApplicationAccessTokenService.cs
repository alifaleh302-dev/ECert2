using System.Security.Cryptography;
using System.Text;
using ECert.Data;
using ECert.Models;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

/// <summary>
/// Issues and validates the hashed link a guest uses to review, edit or cancel an application.
/// The raw token exists only in the link handed back to the guest; the database stores SHA-256.
/// </summary>
public class GuestApplicationAccessTokenService
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);

    private readonly ECertDbContext _db;

    public GuestApplicationAccessTokenService(ECertDbContext db) => _db = db;

    public async Task<string> IssueAsync(int applicationId, CancellationToken ct = default)
    {
        var now = DateTime.Now;
        var raw = Base64Url(RandomNumberGenerator.GetBytes(32));

        _db.GuestApplicationAccessTokens.Add(new GuestApplicationAccessToken
        {
            ApplicationId = applicationId,
            TokenHash = Hash(raw),
            CreatedAt = now,
            ExpiresAt = now.Add(Lifetime)
        });
        await _db.SaveChangesAsync(ct);
        return raw;
    }

    /// <summary>Returns the active token row with its application, or null when the link is not valid.</summary>
    public Task<GuestApplicationAccessToken?> FindActiveAsync(string? rawToken, CancellationToken ct = default)
    {
        var hash = HashOrNull(rawToken);
        if (hash is null) return Task.FromResult<GuestApplicationAccessToken?>(null);

        var now = DateTime.Now;
        return _db.GuestApplicationAccessTokens
            .Include(t => t.Application)!.ThenInclude(a => a!.Course)
            .Include(t => t.Application)!.ThenInclude(a => a!.Batch)
            .FirstOrDefaultAsync(t => t.TokenHash == hash && t.RevokedAt == null && t.ExpiresAt > now, ct);
    }

    /// <summary>Returns the token row even when revoked or expired, so callers can explain why.</summary>
    public Task<GuestApplicationAccessToken?> FindAnyAsync(string? rawToken, CancellationToken ct = default)
    {
        var hash = HashOrNull(rawToken);
        if (hash is null) return Task.FromResult<GuestApplicationAccessToken?>(null);

        return _db.GuestApplicationAccessTokens
            .Include(t => t.Application)!.ThenInclude(a => a!.Course)
            .Include(t => t.Application)!.ThenInclude(a => a!.Batch)
            .FirstOrDefaultAsync(t => t.TokenHash == hash, ct);
    }

    public async Task RevokeForApplicationAsync(int applicationId, string reason, CancellationToken ct = default)
    {
        await _db.GuestApplicationAccessTokens
            .Where(t => t.ApplicationId == applicationId && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s
                .SetProperty(t => t.RevokedAt, DateTime.Now)
                .SetProperty(t => t.RevokedReason, reason), ct);
    }

    public async Task TouchAsync(GuestApplicationAccessToken token, CancellationToken ct = default)
    {
        token.LastUsedAt = DateTime.Now;
        token.UseCount++;
        await _db.SaveChangesAsync(ct);
    }

    public static string? HashOrNull(string? rawToken) =>
        string.IsNullOrWhiteSpace(rawToken) ? null : Hash(rawToken);

    private static string Hash(string rawToken) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawToken)));

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
