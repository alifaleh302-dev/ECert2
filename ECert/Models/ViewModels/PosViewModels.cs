using ECert.Models;

namespace ECert.Models.ViewModels;

public sealed class PosViewModel
{
    public string? Search { get; init; }
    public string Filter { get; init; } = "open";
    public IReadOnlyList<Invoice> Invoices { get; init; } = Array.Empty<Invoice>();
    public int UnresolvedCount { get; init; }
    public int OpenCount { get; init; }
    public int PartialCount { get; init; }
    public int TodayCount { get; init; }
    public decimal TodayCollected { get; init; }
    public bool CanRegister { get; init; }
    public bool CanPay { get; init; }
    public bool RegisterMode { get; init; }
    public PosInitialStudent? InitialStudent { get; init; }
    public int? InitialCourseId { get; init; }
    public int? InitialBatchId { get; init; }
    public bool CanResolveIdentity { get; init; }
    public bool CanManageStudents { get; init; }
    public IReadOnlyList<PosCourseOption> RegistrationCourses { get; init; } = Array.Empty<PosCourseOption>();
    public PosAcademicCatalog AcademicCatalog { get; init; } = new();
    public IReadOnlyList<PosIdentityApplication> IdentityApplications { get; init; } = Array.Empty<PosIdentityApplication>();
}

public sealed class PosIdentityApplication
{
    public int ApplicationId { get; init; }
    public string Number { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string? Phone { get; init; }
    public string? Email { get; init; }
    public string Course { get; init; } = string.Empty;
    public string Batch { get; init; } = string.Empty;
    public string Stage { get; init; } = string.Empty;
    public string StageLabel { get; init; } = string.Empty;
    public DateTime SubmittedAt { get; init; }
    public bool PhoneVerified { get; init; }
    public bool CanCreateStudent { get; init; }
    public bool CanDelete { get; init; }
    public IReadOnlyList<PosIdentitySuggestion> Suggestions { get; init; } = Array.Empty<PosIdentitySuggestion>();
    public IReadOnlyList<PosIdentityConflict> Conflicts { get; init; } = Array.Empty<PosIdentityConflict>();
}

public sealed class PosIdentitySuggestion
{
    public int StudentId { get; init; }
    public string StudentNumber { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string? Phone { get; init; }
    public string? Email { get; init; }
    public string Kind { get; init; } = string.Empty;
    public string Reason { get; init; } = string.Empty;
}

public sealed class PosIdentityConflict
{
    public string Kind { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
    public int? StudentId { get; init; }
    public int? ApplicationId { get; init; }
}

public sealed class PosCourseOption
{
    public int CourseId { get; init; }
    public string Name { get; init; } = string.Empty;
    public string? Meta { get; init; }
    public decimal Price { get; init; }
    public decimal CertificateFee { get; init; }
    public string? CertificateFeeName { get; init; }
    public bool RequiresAcademicDetails { get; init; }
    public IReadOnlyList<PosBatchOption> Batches { get; init; } = Array.Empty<PosBatchOption>();
}

public sealed class PosBatchOption
{
    public int BatchId { get; init; }
    public string Code { get; init; } = string.Empty;
    public string? Name { get; init; }
    /// <summary>Remaining seats for a capped batch; null when there is no cap.</summary>
    public int? Seats { get; init; }
    public decimal Price { get; init; }
    public decimal CertificateFee { get; init; }
    public string? CertificateFeeName { get; init; }
    public string? Duration { get; init; }
    public string? StartDate { get; init; }
    public bool IsFull { get; init; }
}

public sealed class PosInitialStudent
{
    public int Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public string? EnglishName { get; init; }
    public string Phone { get; init; } = string.Empty;
    public string? Gender { get; init; }
    public string? Email { get; init; }
    public string StudentNumber { get; init; } = string.Empty;
    public int? UniversityId { get; init; }
    public int? CollegeId { get; init; }
    public int? AcademicSpecializationId { get; init; }
    public string? AcademicLevel { get; init; }
    public int Courses { get; init; }
    public string Initials { get; init; } = string.Empty;
    public IReadOnlyList<int> EnrolledCourseIds { get; init; } = Array.Empty<int>();
}

public sealed class PosRegistrationRequest
{
    public int? StudentId { get; set; }
    public string? FullNameArabic { get; set; }
    public string? FullNameEnglish { get; set; }
    public string? Phone { get; set; }
    public string? Gender { get; set; }
    public string? Email { get; set; }
    public int BatchId { get; set; }
    public bool CertificateFeeSelected { get; set; }
    public int? UniversityId { get; set; }
    public int? CollegeId { get; set; }
    public int? AcademicSpecializationId { get; set; }
    public int? AcademicLevelOptionId { get; set; }
}

public sealed class PosAcademicCatalog
{
    public IReadOnlyList<PosUniversityOption> Universities { get; init; } = Array.Empty<PosUniversityOption>();
    public IReadOnlyList<PosCollegeOption> Colleges { get; init; } = Array.Empty<PosCollegeOption>();
    public IReadOnlyList<PosSpecializationOption> Specializations { get; init; } = Array.Empty<PosSpecializationOption>();
    public IReadOnlyList<PosLevelOption> Levels { get; init; } = Array.Empty<PosLevelOption>();
}

public sealed class PosUniversityOption
{
    public int UniversityId { get; init; }
    public string Name { get; init; } = string.Empty;
}

public sealed class PosCollegeOption
{
    public int CollegeId { get; init; }
    public int UniversityId { get; init; }
    public string Name { get; init; } = string.Empty;
}

public sealed class PosSpecializationOption
{
    public int AcademicSpecializationId { get; init; }
    public int CollegeId { get; init; }
    public string Name { get; init; } = string.Empty;
}

public sealed class PosLevelOption
{
    public int AcademicLevelOptionId { get; init; }
    public int AcademicSpecializationId { get; init; }
    public string Name { get; init; } = string.Empty;
}
