using System.ComponentModel.DataAnnotations;

namespace ECert.Models.ViewModels;

/// <summary>
/// The small, non-identity part of a portal application: which intake, the optional certificate,
/// how the student heard about us, and the consent checkbox. Identity fields are only present when
/// the stored profile is missing a value the course requires.
/// </summary>
public class PortalRegistrationSubmitModel
{
    public int CourseId { get; set; }

    [Display(Name = "الدفعة")]
    public int? BatchId { get; set; }

    [Display(Name = "أرغب في الحصول على شهادة")]
    public bool WantsCertificate { get; set; }

    [StringLength(80, ErrorMessage = "كيف عرفت عنا لا يتجاوز 80 حرفًا")]
    [Display(Name = "كيف عرفت عنا؟")]
    public string? HeardFrom { get; set; }

    [Display(Name = "أوافق على شروط التسجيل")]
    public bool AcceptTerms { get; set; }

    [StringLength(100, ErrorMessage = "الاسم بالعربية لا يتجاوز 100 حرف")]
    public string? FullNameArabic { get; set; }

    [StringLength(100, ErrorMessage = "الاسم بالإنجليزية لا يتجاوز 100 حرف")]
    public string? FullNameEnglish { get; set; }

    public string? Gender { get; set; }

    public int? UniversityId { get; set; }
    public int? CollegeId { get; set; }
    public int? AcademicSpecializationId { get; set; }

    [StringLength(80, ErrorMessage = "المستوى الدراسي لا يتجاوز 80 حرفًا")]
    public string? AcademicLevel { get; set; }

    /// <summary><c>Review</c> renders the confirmation page; <c>Submit</c> creates the application.</summary>
    public string? Step { get; set; }

    /// <summary>Set only by the review page's explicit confirm button.</summary>
    public bool Confirmed { get; set; }
}

/// <summary>An open intake offered on the portal registration form.</summary>
public record PortalRegistrationBatchOption(
    int BatchId,
    string BatchCode,
    string? Name,
    DateTime? StartDate,
    DateTime? EndDate,
    int? SeatsRemaining,
    bool WaitlistOnly,
    decimal Price);

/// <summary>Everything the portal registration form and review page render.</summary>
public class PortalRegistrationViewModel
{
    public int CourseId { get; set; }
    public string CourseName { get; set; } = string.Empty;
    public string? CourseNameEnglish { get; set; }
    public bool RequiresAcademicDetails { get; set; }

    public decimal BasePrice { get; set; }
    public CourseFee? CertificateFee { get; set; }
    public bool HasCertificateFee => CertificateFee is not null;

    public IReadOnlyList<PortalRegistrationBatchOption> Batches { get; set; } =
        Array.Empty<PortalRegistrationBatchOption>();

    public int? SelectedBatchId { get; set; }
    public bool WaitlistOnly { get; set; }
    public bool WantsCertificate { get; set; }
    public string? HeardFrom { get; set; }
    public bool AcceptTerms { get; set; }

    public string StudentNumber { get; set; } = string.Empty;
    public string? FullNameArabic { get; set; }
    public string? FullNameEnglish { get; set; }
    public string? Gender { get; set; }
    public string Phone { get; set; } = string.Empty;
    public string? Email { get; set; }
    public bool EmailVerified { get; set; }

    public string? UniversityName { get; set; }
    public string? CollegeName { get; set; }
    public string? SpecializationName { get; set; }
    public string? AcademicLevel { get; set; }

    public bool NeedsArabicName { get; set; }
    public bool NeedsEnglishName { get; set; }
    public bool NeedsGender { get; set; }
    public bool NeedsAcademicCompletion { get; set; }
    public bool NeedsUniversitySelection { get; set; }
    public bool NeedsCollegeSelection { get; set; }
    public bool NeedsSpecializationSelection { get; set; }
    public bool NeedsLevelSelection { get; set; }

    public bool HasMissingIdentityFields =>
        NeedsArabicName || NeedsEnglishName || NeedsGender || NeedsAcademicCompletion;

    public int? UniversityId { get; set; }
    public int? CollegeId { get; set; }
    public int? AcademicSpecializationId { get; set; }

    public List<AcademicOption> Universities { get; set; } = new();
    public List<AcademicOption> Colleges { get; set; } = new();
    public List<AcademicOption> Specializations { get; set; } = new();
    public List<AcademicOption> Levels { get; set; } = new();

    /// <summary>True when this payload is rendered by the read-only confirmation page.</summary>
    public bool IsReview { get; set; }

    public string GenderLabel => Gender switch
    {
        "Male" => "ذكر",
        "Female" => "أنثى",
        _ => "غير محدد"
    };

    public string EmailStateLabel => string.IsNullOrWhiteSpace(Email)
        ? "غير مضاف"
        : EmailVerified ? "موثّق" : "غير موثّق";

    public decimal CertificateAmount => CertificateFee?.Amount ?? 0m;

    public decimal TotalWithCertificate => BasePrice + CertificateAmount;
}

/// <summary>The portal-owned success page shown after a request is recorded.</summary>
public class PortalRegistrationSuccessViewModel
{
    public int ApplicationId { get; set; }
    public string ApplicationNumber { get; set; } = string.Empty;
    public string CourseName { get; set; } = string.Empty;
    public string? BatchCode { get; set; }
    public string Stage { get; set; } = string.Empty;
    public string StageLabel { get; set; } = string.Empty;
    public bool Waitlisted => Stage == ApplicationStages.Waitlisted;
}

/// <summary>Result of validating a portal registration post before it is committed.</summary>
public sealed class PortalRegistrationPreparation
{
    public bool NotFound { get; init; }
    public Course? Course { get; init; }
    public Student? Student { get; init; }
    public CourseBatch? Batch { get; init; }
    public bool CertificateSelected { get; init; }
    public IReadOnlyList<PortalRegistrationError> Errors { get; init; } = Array.Empty<PortalRegistrationError>();
}

public sealed record PortalRegistrationError(string Field, string Message);
