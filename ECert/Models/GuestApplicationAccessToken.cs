using System.ComponentModel.DataAnnotations;

namespace ECert.Models;

/// <summary>
/// The secure, expiring link a guest uses to review, edit or cancel an application. Only the SHA-256
/// hash of the raw token is stored, so a database read cannot be replayed as a working link.
/// </summary>
public class GuestApplicationAccessToken
{
    [Key]
    public int GuestApplicationAccessTokenId { get; set; }

    public int ApplicationId { get; set; }
    public Application? Application { get; set; }

    [Required]
    [StringLength(64)]
    public string TokenHash { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; } = DateTime.Now;

    public DateTime ExpiresAt { get; set; }

    public DateTime? RevokedAt { get; set; }

    [StringLength(120)]
    public string? RevokedReason { get; set; }

    public DateTime? LastUsedAt { get; set; }

    public int UseCount { get; set; }

    public bool IsActive(DateTime now) => RevokedAt is null && ExpiresAt > now;
}
