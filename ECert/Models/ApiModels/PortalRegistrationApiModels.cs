namespace ECert.Models.ApiModels;

/// <summary>
/// Mobile registration form. Identity values already stored on the student are read-only; the
/// <c>Needs*</c> flags tell the client which missing fields it must collect before submitting.
/// </summary>
public sealed class PortalRegistrationFormDto
{
    public int CourseId { get; init; }
    public string CourseName { get; init; } = string.Empty;
    public string? CourseNameEnglish { get; init; }
    public bool RequiresAcademicDetails { get; init; }
    public decimal BasePrice { get; init; }
    public PortalRegistrationFeeDto? CertificateFee { get; init; }
    public IReadOnlyList<PortalRegistrationBatchDto> Batches { get; init; } = [];
    public int? SelectedBatchId { get; init; }
    public bool WaitlistOnly { get; init; }
    public bool WantsCertificate { get; init; }
    public string? HeardFrom { get; init; }
    public bool AcceptTerms { get; init; }
    public string StudentNumber { get; init; } = string.Empty;
    public string? FullNameArabic { get; init; }
    public string? FullNameEnglish { get; init; }
    public string? Gender { get; init; }
    public string Phone { get; init; } = string.Empty;
    public string? Email { get; init; }
    public bool EmailVerified { get; init; }
    public string? UniversityName { get; init; }
    public string? CollegeName { get; init; }
    public string? SpecializationName { get; init; }
    public string? AcademicLevel { get; init; }
    public bool NeedsArabicName { get; init; }
    public bool NeedsEnglishName { get; init; }
    public bool NeedsGender { get; init; }
    public bool NeedsAcademicCompletion { get; init; }
    public bool NeedsUniversitySelection { get; init; }
    public bool NeedsCollegeSelection { get; init; }
    public bool NeedsSpecializationSelection { get; init; }
    public bool NeedsLevelSelection { get; init; }
    public int? UniversityId { get; init; }
    public int? CollegeId { get; init; }
    public int? AcademicSpecializationId { get; init; }
    public IReadOnlyList<PortalAcademicOptionDto> Universities { get; init; } = [];
    public IReadOnlyList<PortalAcademicOptionDto> Colleges { get; init; } = [];
    public IReadOnlyList<PortalAcademicOptionDto> Specializations { get; init; } = [];
    public IReadOnlyList<PortalAcademicOptionDto> Levels { get; init; } = [];
    public string GenderLabel { get; init; } = string.Empty;
    public string EmailStateLabel { get; init; } = string.Empty;
    public decimal CertificateAmount { get; init; }
    public decimal TotalWithCertificate { get; init; }
}

public sealed record PortalRegistrationFeeDto(
    string Name,
    decimal Amount,
    string? Description);

public sealed record PortalRegistrationBatchDto(
    int BatchId,
    string BatchCode,
    string? Name,
    DateTime? StartDate,
    DateTime? EndDate,
    int? SeatsRemaining,
    bool WaitlistOnly,
    decimal Price);

public sealed record PortalAcademicOptionDto(
    int Id,
    string Name,
    int? ParentId);

/// <summary>Only the non-identity part of an application; identity comes from the bearer session.</summary>
public sealed class PortalRegistrationApiRequest
{
    public int CourseId { get; set; }
    public int? BatchId { get; set; }
    public bool WantsCertificate { get; set; }
    public string? HeardFrom { get; set; }
    public bool AcceptTerms { get; set; }
    public string? FullNameArabic { get; set; }
    public string? FullNameEnglish { get; set; }
    public string? Gender { get; set; }
    public int? UniversityId { get; set; }
    public int? CollegeId { get; set; }
    public int? AcademicSpecializationId { get; set; }
    public string? AcademicLevel { get; set; }
}

public sealed record PortalApplicationReceiptDto(
    int ApplicationId,
    string ApplicationNumber,
    string CourseName,
    string? BatchCode,
    string Stage,
    string StageLabel,
    bool Waitlisted);
