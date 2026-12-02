using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace ECert.Models;

/// <summary>
/// A single delivery of a course: the cohort, its dates, its classroom (or online room), its seat
/// cap and its registration window. The course stays a catalogue entry; every intake is a batch,
/// so a repeated course no longer needs a duplicated course row.
/// </summary>
public class CourseBatch
{
    [Key]
    public int BatchId { get; set; }

    [Required]
    public int CourseId { get; set; }
    public Course? Course { get; set; }

    /// <summary>Short code unique within the course, e.g. WEB-2026-01.</summary>
    [Required]
    [StringLength(40)]
    [Display(Name = "رمز الدفعة")]
    public string BatchCode { get; set; } = string.Empty;

    [StringLength(120)]
    [Display(Name = "اسم الدفعة")]
    public string? Name { get; set; }

    [Display(Name = "تاريخ البداية")]
    [DataType(DataType.Date)]
    public DateTime? StartDate { get; set; }

    [Display(Name = "تاريخ النهاية")]
    [DataType(DataType.Date)]
    public DateTime? EndDate { get; set; }

    [StringLength(200)]
    [Display(Name = "الجدول")]
    public string? Schedule { get; set; }

    [StringLength(20)]
    [Display(Name = "نمط التدريب")]
    public string DeliveryMode { get; set; } = DeliveryModes.InPerson;

    [StringLength(200)]
    [Display(Name = "المكان")]
    public string? Location { get; set; }

    [Display(Name = "السعة")]
    [Range(0, 100000)]
    public int Capacity { get; set; }

    /// <summary>Overrides the course price for this intake; null keeps the course price.</summary>
    [Display(Name = "سعر خاص بالدفعة")]
    [Range(0, 999999999)]
    public decimal? PriceOverride { get; set; }

    [Display(Name = "فتح التسجيل من")]
    [DataType(DataType.Date)]
    public DateTime? RegistrationOpenFrom { get; set; }

    [Display(Name = "إغلاق التسجيل في")]
    [DataType(DataType.Date)]
    public DateTime? RegistrationOpenTo { get; set; }

    [StringLength(20)]
    [Display(Name = "حالة الدفعة")]
    public string Status { get; set; } = BatchStatuses.Draft;

    /// <summary>How long an admitted applicant keeps the seat before it is released tothe waitlist.</summary>
    [Display(Name = "مهلة حجز المقعد (ساعات)")]
    [Range(1, 720)]
    public int SeatHoldHours { get; set; } = 72;

    [StringLength(20)]
    [Display(Name = "سياسة الدفع")]
    public string PaymentPolicy { get; set; } = PaymentPolicies.AnyPayment;

    public DateTime CreatedAt { get; set; } = DateTime.Now;

    public ICollection<Registration> Enrollments { get; set; } = new List<Registration>();
    public ICollection<Application> Applications { get; set; } = new List<Application>();

    /// <summary>Effective price shown to applicants: the batch override, else the course price.</summary>
    [NotMapped]
    public decimal EffectivePrice => PriceOverride ?? Course?.FinalPrice ?? 0m;

    [NotMapped]
    public int OccupiedSeats { get; set; }

    [NotMapped]
    public int WaitlistedCount { get; set; }

    [NotMapped]
    public int RemainingSeats => Math.Max(0, Capacity - OccupiedSeats);

    [NotMapped]
    public bool IsFull => Capacity > 0 && OccupiedSeats >= Capacity;

    /// <summary>
    /// True while applicants may apply. <c>Published</c> only makes the batch visible in the
    /// catalogue; an administrator must open it before it accepts applications.
    /// </summary>
    [NotMapped]
    public bool IsAcceptingApplications
    {
        get
        {
            if (Status != BatchStatuses.Open) return false;
            var today = DateTime.Today;
            if (RegistrationOpenFrom.HasValue && today < RegistrationOpenFrom.Value.Date) return false;
            if (RegistrationOpenTo.HasValue && today > RegistrationOpenTo.Value.Date) return false;
            return true;
        }
    }

    [NotMapped]
    public string StatusLabel => BatchStatuses.Label(Status);

    [NotMapped]
    public string DeliveryModeLabel => DeliveryModes.Label(DeliveryMode);
}
