using System.ComponentModel.DataAnnotations;

namespace ECert.Models.ViewModels;

/// <summary>Editable slice of the student profile: identity names, gender and academic details.</summary>
public class PortalProfileEditViewModel
{
    [StringLength(100, ErrorMessage = "الاسم بالعربية لا يتجاوز 100 حرف")]
    [Display(Name = "الاسم بالعربية")]
    public string FullNameArabic { get; set; } = "";

    [StringLength(100, ErrorMessage = "الاسم بالإنجليزية لا يتجاوز 100 حرف")]
    [Display(Name = "الاسم بالإنجليزية")]
    public string FullNameEnglish { get; set; } = "";

    [Display(Name = "الجنس")]
    public string? Gender { get; set; }

    [Display(Name = "الجامعة")]
    public int? UniversityId { get; set; }

    [Display(Name = "الكلية")]
    public int? CollegeId { get; set; }

    [Display(Name = "التخصص")]
    public int? AcademicSpecializationId { get; set; }

    [StringLength(80, ErrorMessage = "المستوى الدراسي لا يتجاوز 80 حرفًا")]
    [Display(Name = "المستوى الدراسي")]
    public string? AcademicLevel { get; set; }

    /// <summary>True while no valid certificate locks the name, or while a name is still missing.</summary>
    public bool NameEditAllowed { get; set; }

    /// <summary>True when a name change must be queued for admin approval instead of saved.</summary>
    public bool NameEditRequiresApproval { get; set; }

    public bool HasValidCertificate { get; set; }
    public bool HasPendingNameRequest { get; set; }
    public bool HasPendingProfileRequest { get; set; }
    public bool HasPendingPhoneRequest { get; set; }

    public List<AcademicOption> Universities { get; set; } = new();
    public List<AcademicOption> Colleges { get; set; } = new();
    public List<AcademicOption> Specializations { get; set; } = new();
    public List<AcademicOption> Levels { get; set; } = new();
}

/// <summary>A select option; <paramref name="ParentId"/> links a college to a university, etc.</summary>
public record AcademicOption(int Id, string Name, int? ParentId = null);

/// <summary>State of the student's email address and any in-flight verification code.</summary>
public class PortalEmailVerificationViewModel
{
    public bool IsVerified { get; set; }
    public string? PendingEmail { get; set; }
    public string? Token { get; set; }
    public string? MaskedDestination { get; set; }
    public string? ChannelLabel { get; set; }
}

/// <summary>State of a pending WhatsApp number change, either by OTP or by admin approval.</summary>
public class PortalPhoneChangeViewModel
{
    [Required(ErrorMessage = "أدخل رقم الواتساب الجديد")]
    [StringLength(30, ErrorMessage = "رقم الواتساب غير صالح")]
    [Display(Name = "رقم الواتساب الجديد")]
    public string? NewPhone { get; set; }

    public string? Token { get; set; }
    public string? MaskedDestination { get; set; }
    public string? ChannelLabel { get; set; }
    public bool HasPendingAdminRequest { get; set; }
}
