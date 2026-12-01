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

    [Required]
    public int StudentId { get; set; }
    public Student? Student { get; set; }

    [Required]
    public int BatchId { get; set; }
    public CourseBatch? Batch { get; set; }

    /// <summary>Denormalized for course-scoped permissions and reporting.</summary>
    [Required]
    public int CourseId { get; set; }
    public Course? Course { get; set; }

    [StringLength(30)]
    [Display(Name = "مرحلة الطلب")]
    public string Stage { get; set; } = ApplicationStages.Submitted;

    [StringLength(20)]
    [Display(Name = "مصدر الطلب")]
    public string Source { get; set; } = ApplicationSources.Public;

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

    public bool IsTerminal => ApplicationStages.IsTerminal(Stage);
}
