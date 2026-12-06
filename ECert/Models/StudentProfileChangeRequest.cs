using System.ComponentModel.DataAnnotations;

namespace ECert.Models;

/// <summary>
/// A staff-reviewed request to change identity data the student cannot edit directly (name or
/// phone). Only an approved request is applied to the <see cref="Student"/>; the row is kept as an
/// audit trail of who asked for what and who decided.
/// </summary>
public class StudentProfileChangeRequest
{
    [Key]
    public int StudentProfileChangeRequestId { get; set; }

    [Required]
    public int StudentId { get; set; }
    public Student? Student { get; set; }

    /// <summary>What the request changes: <see cref="StudentProfileChangeRequestKinds.Name"/> or Phone.</summary>
    [Required]
    [StringLength(20)]
    public string Kind { get; set; } = StudentProfileChangeRequestKinds.Name;

    [StringLength(100)]
    public string? RequestedFullNameArabic { get; set; }

    [StringLength(100)]
    public string? RequestedFullNameEnglish { get; set; }

    [StringLength(30)]
    public string? RequestedPhone { get; set; }

    [StringLength(20)]
    public string? RequestedGender { get; set; }

    public int? RequestedUniversityId { get; set; }

    public int? RequestedCollegeId { get; set; }

    public int? RequestedAcademicSpecializationId { get; set; }

    [StringLength(80)]
    public string? RequestedAcademicLevel { get; set; }

    [StringLength(160)]
    public string? RequestedUniversityName { get; set; }

    [StringLength(160)]
    public string? RequestedCollegeName { get; set; }

    [StringLength(160)]
    public string? RequestedSpecializationName { get; set; }

    [Required]
    [StringLength(20)]
    public string Status { get; set; } = StudentProfileChangeRequestStatuses.Pending;

    public DateTime RequestedAt { get; set; } = DateTime.Now;

    public DateTime? DecidedAt { get; set; }

    [StringLength(100)]
    public string? DecidedBy { get; set; }

    [StringLength(500)]
    public string? DecisionNote { get; set; }
}

public static class StudentProfileChangeRequestKinds
{
    public const string Name = "Name";
    public const string Phone = "Phone";
    public const string Profile = "Profile";
}

public static class StudentProfileChangeRequestStatuses
{
    public const string Pending = "Pending";
    public const string Approved = "Approved";
    public const string Rejected = "Rejected";
}
