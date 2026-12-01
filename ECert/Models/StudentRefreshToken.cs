using System.ComponentModel.DataAnnotations;

namespace ECert.Models;

/// <summary>
/// A rotating, hashed mobile refresh credential. Only the SHA-256 hash is stored; the clear token is
/// returned once to the client and replaced on every successful refresh.
/// </summary>
public class StudentRefreshToken
{
    [Key]
    public int StudentRefreshTokenId { get; set; }

    public int StudentId { get; set; }
    public Student? Student { get; set; }

    [Required]
    [StringLength(64)]
    public string TokenHash { get; set; } = string.Empty;

    public DateTime ExpiresAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime? RevokedAt { get; set; }

    [StringLength(60)]
    public string? ClientAddress { get; set; }

    [StringLength(300)]
    public string? UserAgent { get; set; }
}
