using System.ComponentModel.DataAnnotations;

namespace ECert.Models;

/// <summary>
/// A mobile installation that can receive Firebase Cloud Messaging pushes for one student.
/// The token is unique per app installation; signing in with another account moves it.
/// </summary>
public class StudentPushDevice
{
    [Key]
    public int Id { get; set; }

    public int StudentId { get; set; }

    [Required]
    [StringLength(512)]
    public string Token { get; set; } = string.Empty;

    [Required]
    [StringLength(20)]
    public string Platform { get; set; } = "android";

    [StringLength(120)]
    public string? DeviceName { get; set; }

    [StringLength(40)]
    public string? AppVersion { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.Now;

    public DateTime LastSeenAt { get; set; } = DateTime.Now;

    public bool IsActive { get; set; } = true;
}
