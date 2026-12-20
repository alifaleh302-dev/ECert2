using System.ComponentModel.DataAnnotations;

namespace ECert.Models;

/// <summary>
/// The person, independent of any course. One row per human, matched by normalized phone (email as
/// a fallback), so a second registration reuses the record instead of duplicating it. Enrollments,
/// applications and the optional portal login all hang off this identity.
/// </summary>
public class Student
{
    [Key]
    public int StudentId { get; set; }

    /// <summary>Stable identifier printed on invoices, certificates and the portal, e.g. STU-2026-00042.</summary>
    [Required]
    [StringLength(30)]
    [Display(Name = "رقم الطالب")]
    public string StudentNumber { get; set; } = string.Empty;

    [Required]
    [StringLength(100)]
    [Display(Name = "الاسم الكامل")]
    public string FullName { get; set; } = string.Empty;

    [StringLength(100)]
    [Display(Name = "الاسم بالعربية")]
    public string? FullNameArabic { get; set; }

    [StringLength(100)]
    [Display(Name = "الاسم بالإنجليزية")]
    public string? FullNameEnglish { get; set; }

    [StringLength(20)]
    [Display(Name = "الجنس")]
    public string? Gender { get; set; }

    /// <summary>Normalized to country code + digits (e.g. +967771234567); the identity key.</summary>
    [Required]
    [StringLength(30)]
    [Display(Name = "رقم الهاتف")]
    public string Phone { get; set; } = string.Empty;

    [StringLength(150)]
    [Display(Name = "البريد الإلكتروني")]
    public string? Email { get; set; }

    /// <summary>
    /// When set, the email has been verified and is the only email usable for portal login, recovery
    /// and identity linking. A blank value marks applicant-supplied data that nobody has confirmed.
    /// </summary>
    public DateTime? EmailVerifiedAt { get; set; }

    /// <summary>Set after a successful WhatsApp OTP, or manually by staff. Contact verification
    /// alone is not enough: a verified account also needs <see cref="PasswordHash"/>.</summary>
    public DateTime? PhoneVerifiedAt { get; set; }

    [Display(Name = "الجامعة")]
    public int? UniversityId { get; set; }
    public University? University { get; set; }

    [Display(Name = "الكلية")]
    public int? CollegeId { get; set; }
    public College? College { get; set; }

    [Display(Name = "التخصص")]
    public int? AcademicSpecializationId { get; set; }
    public AcademicSpecialization? AcademicSpecialization { get; set; }

    [StringLength(80)]
    [Display(Name = "المستوى الدراسي")]
    public string? AcademicLevel { get; set; }

    [StringLength(160)]
    public string? UniversityNameSnapshot { get; set; }

    [StringLength(160)]
    public string? CollegeNameSnapshot { get; set; }

    [StringLength(160)]
    public string? SpecializationNameSnapshot { get; set; }

    [StringLength(20)]
    [Display(Name = "حالة الطالب")]
    public string Status { get; set; } = StudentStatuses.Active;

    /// <summary>BCrypt hash of the portal password; null means the student must set one after OTP.</summary>
    [StringLength(255)]
    public string? PasswordHash { get; set; }

    /// <summary>Last password set/reset; also invalidates older portal cookies and refresh tokens.</summary>
    public DateTime? PasswordUpdatedAt { get; set; }

    public DateTime? LastSuccessfulLoginUtc { get; set; }

    [MaxLength(12)]
    public string? LastSuccessfulLoginChannel { get; set; }

    /// <summary>Portal login for this student; null until an account is created or claimed.</summary>
    public int? UserId { get; set; }
    public User? User { get; set; }

    /// <summary>When set, this row was merged into another identity and must not be used again.</summary>
    public int? MergedIntoStudentId { get; set; }
    public Student? MergedInto { get; set; }

    public DateTime? MergedAt { get; set; }

    [StringLength(500)]
    [Display(Name = "ملاحظات")]
    public string? Notes { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.Now;

    public DateTime? UpdatedAt { get; set; }

    public ICollection<Registration> Enrollments { get; set; } = new List<Registration>();

    public ICollection<Application> Applications { get; set; } = new List<Application>();

    public ICollection<StudentRefreshToken> RefreshTokens { get; set; } = new List<StudentRefreshToken>();
}
