using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.AspNetCore.Mvc.ModelBinding;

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

    /// <summary>
    /// Automatic, globally sequenced code in <c>YYYY-NNN</c> form. Assigned once at creation and
    /// never edited; legacy codes such as <c>B-2026-001</c> remain valid.
    /// </summary>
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

    /// <summary>Base price for this intake. Pricing belongs to the delivery, not the catalogue entry.</summary>
    [Display(Name = "السعر")]
    [Range(0, 999999999, ErrorMessage = "السعر يجب أن يكون موجباً")]
    public decimal Price { get; set; }

    [Display(Name = "نوع الخصم")]
    [StringLength(20)]
    public string? DiscountType { get; set; }

    [Display(Name = "قيمة الخصم")]
    [Range(0, 999999999, ErrorMessage = "قيمة الخصم يجب أن تكون موجبة")]
    public decimal DiscountValue { get; set; }

    /// <summary>Compatibility alias for older callers; the value is stored in <see cref="Price"/>.</summary>
    [NotMapped]
    public decimal? PriceOverride
    {
        get => Price == 0 ? null : Price;
        set => Price = value ?? 0m;
    }

    [StringLength(20)]
    [Display(Name = "حالة الدفعة")]
    public string Status { get; set; } = BatchStatuses.Draft;

    /// <summary>Explicit public registration window while a batch remains in progress.</summary>
    [BindNever]
    public bool RegistrationOpenDuringStudy { get; set; }

    [Display(Name = "تاريخ الإغلاق")]
    public DateTime? CompletedAt { get; set; }

    [StringLength(150)]
    [Display(Name = "أغلقها")]
    public string? CompletedBy { get; set; }

    /// <summary>How long an admitted applicant keeps the seat before it is released tothe waitlist.</summary>
    [Display(Name = "مهلة حجز المقعد (ساعات)")]
    [Range(1, 720)]
    public int SeatHoldHours { get; set; } = 72;

    [StringLength(20)]
    [Display(Name = "سياسة الدفع")]
    public string PaymentPolicy { get; set; } = PaymentPolicies.AnyPayment;

    /// <summary>
    /// The total exemption ceiling for the whole batch (not per student). A null or zero value
    /// closes new exemption requests until an authorised user sets a positive ceiling.
    /// </summary>
    [Display(Name = "سقف الإعفاء للدفعة")]
    [Range(0, 999999999, ErrorMessage = "سقف الإعفاء يجب أن يكون موجباً")]
    public decimal? ExemptionCapAmount { get; set; }

    [StringLength(150)]
    [Display(Name = "آخر من عدّل سقف الإعفاء")]
    public string? ExemptionCapUpdatedBy { get; set; }

    [Display(Name = "تاريخ آخر تعديل لسقف الإعفاء")]
    public DateTime? ExemptionCapUpdatedAt { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.Now;

    public ICollection<Registration> Enrollments { get; set; } = new List<Registration>();
    public ICollection<Application> Applications { get; set; } = new List<Application>();
    public ICollection<CourseInstructor> CourseInstructors { get; set; } = new List<CourseInstructor>();
    public ICollection<CourseFee> Fees { get; set; } = new List<CourseFee>();

    [NotMapped]
    public decimal FinalPrice => DiscountType switch
    {
        "Percentage" => Price - (Price * DiscountValue / 100),
        "Fixed" => Math.Max(0, Price - DiscountValue),
        _ => Price
    };

    [NotMapped]
    public decimal EffectivePrice => FinalPrice;

    /// <summary>True when the base price is zero, regardless of the optional certificate fee.</summary>
    [NotMapped]
    public bool IsFree => FinalPrice <= 0;

    [NotMapped]
    public List<int> SelectedInstructorIds { get; set; } = new();

    [NotMapped]
    [Range(0, 999999999, ErrorMessage = "مبلغ رسوم الشهادة يجب أن يكون موجباً.")]
    public decimal CertificateFeeAmount { get; set; }

    [NotMapped]
    [StringLength(150, ErrorMessage = "اسم الرسم يتجاوز 150 حرفاً.")]
    public string? CertificateFeeName { get; set; }

    [NotMapped]
    [StringLength(500, ErrorMessage = "وصف رسوم الشهادة يتجاوز 500 حرف.")]
    public string? CertificateFeeDescription { get; set; }

    [NotMapped]
    public CourseFee? CertificateFee => Fees
        .Where(f => f.IsActive && CourseFeeTypes.IsCertificate(f.FeeType))
        .OrderBy(f => f.CourseFeeId)
        .FirstOrDefault();

    [NotMapped]
    public bool HasCertificateFee => CertificateFee != null;

    [NotMapped]
    public IReadOnlyList<Instructor> AssignedInstructors
    {
        get
        {
            var assigned = CourseInstructors
                .Where(ci => ci.Instructor != null)
                .OrderBy(ci => ci.SortOrder)
                .ThenBy(ci => ci.CourseInstructorId)
                .Select(ci => ci.Instructor!)
                .GroupBy(i => i.InstructorId)
                .Select(g => g.First())
                .ToList();

            return assigned;
        }
    }

    [NotMapped]
    public Instructor? PrimaryInstructor => AssignedInstructors.FirstOrDefault();

    [NotMapped]
    public string InstructorNamesDisplay => string.Join("، ", AssignedInstructors.Select(i => i.FullName));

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
    public bool IsAcceptingApplications => Status == BatchStatuses.Open ||
        (Status == BatchStatuses.InProgress && RegistrationOpenDuringStudy);

    [NotMapped]
    public bool IsPubliclyListed => Status == BatchStatuses.Published || IsAcceptingApplications;

    [NotMapped]
    public string DurationText => CourseDurationFormatter.Format(StartDate, EndDate);

    [NotMapped]
    public string StatusLabel => BatchStatuses.Label(Status);

    [NotMapped]
    public string DeliveryModeLabel => DeliveryModes.Label(DeliveryMode);
}
