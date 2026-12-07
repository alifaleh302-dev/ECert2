using System.ComponentModel.DataAnnotations;

namespace ECert.Models;

/// <summary>
/// An application to join one batch. This is the intake record: it holds the stage, the decision,
/// the seat hold and the waitlist position. Only when it reaches <see cref="ApplicationStages.Approved"/>
/// does it create a <see cref="Registration"/> (the enrollment) that owns the invoice and the
/// certificate.
/// </summary>
public class Application
{
    [Key]
    public int ApplicationId { get; set; }

    [Required]
    [StringLength(40)]
    [Display(Name = "رقم الطلب")]
    public string ApplicationNumber { get; set; } = string.Empty;

    /// <summary>
    /// The resolved identity. Guest applications stay null until staff links an existing student or
    /// creates one, so the public form never manufactures a placeholder student row.
    /// </summary>
    public int? StudentId { get; set; }
    public Student? Student { get; set; }

    /// <summary>Whether <see cref="StudentId"/> is resolved, and how it was resolved.</summary>
    [StringLength(20)]
    public string IdentityStatus { get; set; } = ApplicationIdentityStatuses.Linked;

    public DateTime? IdentityResolvedAt { get; set; }

    [StringLength(100)]
    public string? IdentityResolvedBy { get; set; }

    [StringLength(500)]
    public string? IdentityResolutionNote { get; set; }

    /// <summary>Last time the guest edited the submitted snapshot through the secure link.</summary>
    public DateTime? SubmittedDataUpdatedAt { get; set; }

    public bool IsIdentityUnresolved =>
        StudentId is null || IdentityStatus == ApplicationIdentityStatuses.Unresolved;

    [Required]
    public int BatchId { get; set; }
    public CourseBatch? Batch { get; set; }

    /// <summary>Denormalized for course-scoped permissions and reporting.</summary>
    [Required]
    public int CourseId { get; set; }
    public Course? Course { get; set; }

    [StringLength(30)]
    [Display(Name = "مرحلة الطلب")]
    public string Stage { get; set; } = ApplicationStages.UnderReview;

    [StringLength(20)]
    [Display(Name = "مصدر الطلب")]
    public string Source { get; set; } = ApplicationSources.Public;

    /// <summary>
    /// Applicant-entered values captured at submission. These are a historical snapshot and never
    /// replace the live <see cref="Student"/> identity data.
    /// </summary>
    [StringLength(100)]
    public string? SubmittedFullNameArabic { get; set; }

    [StringLength(100)]
    public string? SubmittedFullNameEnglish { get; set; }

    [StringLength(30)]
    public string? SubmittedPhone { get; set; }

    [StringLength(150)]
    public string? SubmittedEmail { get; set; }

    [StringLength(20)]
    public string? SubmittedGender { get; set; }

    [StringLength(160)]
    public string? SubmittedUniversityName { get; set; }

    [StringLength(160)]
    public string? SubmittedCollegeName { get; set; }

    [StringLength(160)]
    public string? SubmittedSpecializationName { get; set; }

    [StringLength(80)]
    public string? SubmittedAcademicLevel { get; set; }

    /// <summary>True when the applicant was matched to an existing student rather than a new record.</summary>
    public bool ReusedExistingStudent { get; set; }

    public DateTime SubmittedAt { get; set; } = DateTime.Now;

    public DateTime? DecisionAt { get; set; }

    [StringLength(100)]
    public string? DecidedBy { get; set; }

    /// <summary>Seat reservation deadline for an approved application that is not yet paid.</summary>
    public DateTime? SeatHeldUntil { get; set; }

    public DateTime? WaitlistedAt { get; set; }

    [StringLength(500)]
    [Display(Name = "ملاحظات القرار")]
    public string? DecisionNote { get; set; }

    [StringLength(500)]
    [Display(Name = "سبب الرفض")]
    public string? RejectionReason { get; set; }

    public DateTime? WithdrawnAt { get; set; }

    /// <summary>The enrollment created on approval; null until the applicant is admitted.</summary>
    public int? EnrollmentId { get; set; }
    public Registration? Enrollment { get; set; }

    /// <summary>Fee choices captured at application time, copied to the enrollment on admission.</summary>
    public ICollection<ApplicationFee> Fees { get; set; } = new List<ApplicationFee>();

    public DateTime CreatedAt { get; set; } = DateTime.Now;

    /// <summary>Soft-delete marker. Deleted rows are hidden from every operational query and shown only in the SuperAdmin trash.</summary>
    public DateTime? DeletedAt { get; set; }

    [StringLength(100)]
    public string? DeletedBy { get; set; }

    [StringLength(500)]
    public string? DeleteReason { get; set; }

    public bool IsTerminal => ApplicationStages.IsTerminal(Stage);
}
