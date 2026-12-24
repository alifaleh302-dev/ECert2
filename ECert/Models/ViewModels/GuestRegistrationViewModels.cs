using System.ComponentModel.DataAnnotations;
using ECert.Services;

namespace ECert.Models.ViewModels;

/// <summary>The review step: everything the guest entered, read back from the protected draft.</summary>
public class GuestReviewViewModel
{
    public string DraftToken { get; set; } = string.Empty;
    public GuestApplicationDraft Draft { get; set; } = null!;
    public string? CourseName { get; set; }
    public string? CourseNameEnglish { get; set; }
    public string? BatchCode { get; set; }
    public string? BatchName { get; set; }
    public DateTime? BatchStartDate { get; set; }
    public decimal BasePrice { get; set; }
    public string? CertificateFeeName { get; set; }
    public decimal? CertificateFeeAmount { get; set; }
    public string? Error { get; set; }
}

/// <summary>Success page for a guest application, including the secure edit/cancel link.</summary>
public class GuestSuccessViewModel
{
    public string ApplicationNumber { get; set; } = string.Empty;
    public string Stage { get; set; } = string.Empty;
    public string? FullNameArabic { get; set; }
    public string? CourseName { get; set; }
    public string? BatchCode { get; set; }
    public string Phone { get; set; } = string.Empty;
    public string ManageUrl { get; set; } = string.Empty;
    public string ActivateUrl { get; set; } = string.Empty;
    public bool Waitlisted { get; set; }
}

/// <summary>Portal account activation for a guest application: the applicant proves his phone by code.</summary>
public class PortalActivationViewModel
{
    public string Token { get; set; } = string.Empty;
    public string MaskedPhone { get; set; } = string.Empty;
    public string? ApplicationNumber { get; set; }
    public string? CourseName { get; set; }
    public string? BatchCode { get; set; }
    public string? OtpToken { get; set; }
    public string? Error { get; set; }
    public string? Notice { get; set; }
    public bool AccountExists { get; set; }
}

/// <summary>The guest must re-verify the phone before the details/cancel page is shown.</summary>
public class GuestManageVerifyViewModel
{
    public string Token { get; set; } = string.Empty;
    public string? OtpToken { get; set; }
    public string MaskedPhone { get; set; } = string.Empty;
    public string? ApplicationNumber { get; set; }
    public string? CourseName { get; set; }
    public string? BatchCode { get; set; }
    public string? Error { get; set; }
}

/// <summary>The read-only application summary shown after phone re-verification.</summary>
public class GuestManageViewModel
{
    public string Token { get; set; } = string.Empty;
    public string OtpToken { get; set; } = string.Empty;
    public string ApplicationNumber { get; set; } = string.Empty;
    public string? CourseName { get; set; }
    public string? BatchCode { get; set; }
    public string FullNameArabic { get; set; } = string.Empty;
    public string? FullNameEnglish { get; set; }
    public string? Email { get; set; }
    public string Phone { get; set; } = string.Empty;
    public string? Gender { get; set; }
    public string? UniversityName { get; set; }
    public string? CollegeName { get; set; }
    public string? SpecializationName { get; set; }
    public string? AcademicLevel { get; set; }
    public bool WantsCertificate { get; set; }
    public string? CertificateFeeName { get; set; }
    public decimal? CertificateFeeAmount { get; set; }
    public string? Error { get; set; }
    public string? Success { get; set; }
}

/// <summary>Explains why the link no longer works, without revealing internal identity data.</summary>
public class GuestManageUnavailableViewModel
{
    public string Message { get; set; } = string.Empty;
    public bool ReviewStarted { get; set; }
}

/// <summary>Result page after a guest cancellation.</summary>
public class GuestManageResultViewModel
{
    public string Message { get; set; } = string.Empty;
    public bool Success { get; set; }
    public string? ApplicationNumber { get; set; }
}
