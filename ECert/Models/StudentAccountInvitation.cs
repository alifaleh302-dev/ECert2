using System.ComponentModel.DataAnnotations;

namespace ECert.Models;

/// <summary>One delivery attempt per student and staff confirmation, with no message or contact retained.</summary>
public sealed class StudentAccountInvitation
{
    public Guid Id { get; set; }
    public Guid ReviewId { get; set; }
    public int StudentId { get; set; }
    public Student Student { get; set; } = null!;
    [MaxLength(20)] public string Purpose { get; set; } = string.Empty;
    [MaxLength(20)] public string Delivery { get; set; } = "Pending";
    public DateTime RequestedAtUtc { get; set; }
}
