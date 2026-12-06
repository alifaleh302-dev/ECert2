using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace ECert.Models;

public class Course
{
    [Key]
    public int CourseId { get; set; }

    [StringLength(200)]
    [Display(Name = "اسم الدورة القديم")]
    public string CourseName { get; set; } = string.Empty;

    [Required(ErrorMessage = "اسم الدورة بالإنجليزية مطلوب")]
    [StringLength(200)]
    [Display(Name = "اسم الدورة بالإنجليزية")]
    public string? CourseNameEnglish { get; set; }

    [Required(ErrorMessage = "اسم الدورة بالعربية مطلوب")]
    [StringLength(200)]
    [Display(Name = "اسم الدورة بالعربية")]
    public string? CourseNameArabic { get; set; }

    [Display(Name = "الصورة")]
    public string? ImageUrl { get; set; }

    [Display(Name = "الوصف المختصر")]
    public string? ShortDescription { get; set; }

    [Display(Name = "الوصف الكامل")]
    public string? FullDescription { get; set; }

    [Display(Name = "أهداف الدورة")]
    public string? Objectives { get; set; }

    [Display(Name = "محتوى الدورة")]
    public string? Content { get; set; }

    [Required(ErrorMessage = "الفئة مطلوبة")]
    public int CategoryId { get; set; }
    public Category? Category { get; set; }

    [Required(ErrorMessage = "المدرب الرئيسي مطلوب")]
    public int InstructorId { get; set; }
    public Instructor? Instructor { get; set; }

    [Display(Name = "السعر")]
    [Range(0, double.MaxValue, ErrorMessage = "السعر يجب أن يكون موجباً")]
    public decimal Price { get; set; }

    [Display(Name = "نوع الخصم")]
    public string? DiscountType { get; set; }

    [Display(Name = "قيمة الخصم")]
    [Range(0, double.MaxValue, ErrorMessage = "قيمة الخصم يجب أن تكون موجبة")]
    public decimal DiscountValue { get; set; } = 0;

    public decimal FinalPrice => DiscountType switch
    {
        "Percentage" => Price - (Price * DiscountValue / 100),
        "Fixed" => Math.Max(0, Price - DiscountValue),
        _ => Price
    };

    [Display(Name = "قالب الشهادة")]
    public int? CertificateDesignId { get; set; }
    public CertificateDesign? CertificateDesign { get; set; }

    /// <summary>Name of the legacy single partner organisation; superseded by <see cref="Partners"/>.</summary>
    [StringLength(150)]
    [Display(Name = "الجهة الشريكة")]
    public string? PartnerName { get; set; }

    /// <summary>Legacy single partner logo; superseded by <see cref="Partners"/>.</summary>
    [StringLength(400)]
    [Display(Name = "شعار الجهة الشريكة")]
    public string? PartnerLogoUrl { get; set; }

    [Display(Name = "حالة الدورة")]
    [StringLength(40)]
    public string Status { get; set; } = CourseStatuses.Draft;

    /// <summary>Soft delete keeps history (batches, invoices, certificates) while hiding the course.</summary>
    public bool IsDeleted { get; set; }

    [Display(Name = "تاريخ الحذف")]
    public DateTime? DeletedAt { get; set; }

    public bool IsFeatured { get; set; } = false;

    [Display(Name = "دورة جامعية")]
    public bool RequiresAcademicDetails { get; set; } = false;

    public DateTime CreatedAt { get; set; } = DateTime.Now;

    public ICollection<Registration> Registrations { get; set; } = new List<Registration>();
    public ICollection<CourseInstructor> CourseInstructors { get; set; } = new List<CourseInstructor>();

    /// <summary>The intakes (batches) of this course, each with its own dates, seats and roster.</summary>
    public ICollection<CourseBatch> Batches { get; set; } = new List<CourseBatch>();

    [NotMapped]
    public bool IsPubliclyVisible => !IsDeleted && CourseStatuses.IsPubliclyVisible(Status);

    /// <summary>Batches that are visible in the catalogue and currently accepting applications.</summary>
    [NotMapped]
    public IReadOnlyList<CourseBatch> AcceptingBatches => Batches
        .Where(b => b.IsAcceptingApplications)
        .OrderBy(b => b.StartDate ?? DateTime.MaxValue)
        .ThenBy(b => b.BatchId)
        .ToList();

    [NotMapped]
    public bool HasAcceptingBatch => AcceptingBatches.Count > 0;

    [NotMapped]
    public CourseBatch? SingleAcceptingBatch => AcceptingBatches.Count == 1 ? AcceptingBatches[0] : null;

    /// <summary>The next batch the catalogue can show, preferring one that is accepting applications.</summary>
    [NotMapped]
    public CourseBatch? NextBatch => AcceptingBatches.FirstOrDefault()
        ?? Batches.Where(b => b.StartDate.HasValue &&
                              b.Status != BatchStatuses.Cancelled &&
                              b.Status != BatchStatuses.Completed)
            .OrderBy(b => b.StartDate)
            .ThenBy(b => b.BatchId)
            .FirstOrDefault();

    /// <summary>The date the catalogue should show; null when the course has no scheduled batch.</summary>
    [NotMapped]
    public DateTime? NextBatchStartDate => NextBatch?.StartDate;

    [NotMapped]
    public string DurationText => NextBatch?.DurationText ?? "يحدد لاحقاً";

    [NotMapped]
    public string? NextBatchLocation => NextBatch?.Location;

    /// <summary>Supporting organisations credited on this course's certificates, each with a logo and signature.</summary>
    public ICollection<CoursePartner> Partners { get; set; } = new List<CoursePartner>();

    /// <summary>The optional certificate fee, when the course defines one.</summary>
    public ICollection<CourseFee> Fees { get; set; } = new List<CourseFee>();

    [NotMapped]
    public List<int> SelectedInstructorIds { get; set; } = new();

    /// <summary>Form binding for the partner rows (name + uploaded artwork), in display order.</summary>
    [NotMapped]
    public List<CoursePartnerFormRow> PartnerRows { get; set; } = new();

    /// <summary>Certificate fee amount bound by the course form; zero means no fee.</summary>
    [NotMapped]
    [Range(0, 999999999, ErrorMessage = "مبلغ رسوم الشهادة يجب أن يكون موجباً.")]
    public decimal CertificateFeeAmount { get; set; }

    /// <summary>Optional display name for the certificate fee; defaults to "رسوم الشهادة".</summary>
    [NotMapped]
    [StringLength(150, ErrorMessage = "اسم الرسم يتجاوز 150 حرفاً.")]
    public string? CertificateFeeName { get; set; }

    /// <summary>Optional note shown to applicants next to the certificate fee.</summary>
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

    /// <summary>True when the base price is zero, regardless of the optional certificate fee.</summary>
    [NotMapped]
    public bool IsFree => FinalPrice <= 0;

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

            if (assigned.Count > 0)
                return assigned;

            return Instructor == null ? Array.Empty<Instructor>() : new[] { Instructor };
        }
    }

    [NotMapped]
    public Instructor? PrimaryInstructor => AssignedInstructors.FirstOrDefault();

    [NotMapped]
    public string InstructorNamesDisplay => string.Join("، ", AssignedInstructors.Select(i => i.FullName));
}
