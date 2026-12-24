using System.ComponentModel.DataAnnotations;
using ECert.Services;

namespace ECert.Models.ViewModels;

/// <summary>Step 1: which channel proves ownership. Only WhatsApp is wired today.</summary>
public class PortalSignupPhoneViewModel
{
    [Required(ErrorMessage = "أدخل رقم الواتساب")]
    [StringLength(30)]
    [Display(Name = "رقم الواتساب")]
    public string Phone { get; set; } = string.Empty;

    public string Channel { get; set; } = "WhatsApp";

    public string? Error { get; set; }

    /// <summary>Seconds left before the send quota frees up; drives the countdown on the page.</summary>
    public int RetryAfterSeconds { get; set; }
}

/// <summary>Step 2: the six-digit code sent to the number.</summary>
public class PortalSignupVerifyViewModel
{
    public string Token { get; set; } = string.Empty;

    public string MaskedPhone { get; set; } = string.Empty;

    [Required(ErrorMessage = "أدخل رمز التحقق")]
    [StringLength(6, MinimumLength = 6, ErrorMessage = "الرمز مكوّن من 6 أرقام")]
    [Display(Name = "رمز التحقق")]
    public string Code { get; set; } = string.Empty;

    public string? Error { get; set; }
}

/// <summary>Shown when the verified number already belongs to an account with a password.</summary>
public class PortalSignupExistsViewModel
{
    public string MaskedPhone { get; set; } = string.Empty;
}

/// <summary>The identity fields a self-registering student supplies, in one step.</summary>
public class PortalSignupDetailsViewModel
{
    public string Token { get; set; } = string.Empty;

    [Required(ErrorMessage = "الاسم بالعربية مطلوب")]
    [StringLength(100, ErrorMessage = "الاسم بالعربية لا يتجاوز 100 حرف")]
    [Display(Name = "الاسم بالعربية")]
    public string FullNameArabic { get; set; } = string.Empty;

    [Required(ErrorMessage = "الاسم بالإنجليزية مطلوب")]
    [StringLength(100, ErrorMessage = "الاسم بالإنجليزية لا يتجاوز 100 حرف")]
    [Display(Name = "الاسم بالإنجليزية")]
    public string FullNameEnglish { get; set; } = string.Empty;

    [Display(Name = "الجنس")]
    public string? Gender { get; set; }

    // Required only when the centre defined a catalog; ValidateDetailsAsync owns that rule.
    [Display(Name = "الجامعة")]
    public int? UniversityId { get; set; }

    [Display(Name = "الكلية")]
    public int? CollegeId { get; set; }

    [Display(Name = "التخصص")]
    public int? AcademicSpecializationId { get; set; }

    [Display(Name = "المستوى الدراسي")]
    public string? AcademicLevel { get; set; }

    [EmailAddress(ErrorMessage = "أدخل بريدًا إلكترونيًا صحيحًا")]
    [StringLength(150)]
    [Display(Name = "البريد الإلكتروني (اختياري)")]
    public string? Email { get; set; }

    public string? Error { get; set; }

    public List<AcademicOption> Universities { get; set; } = new();
    public List<AcademicOption> Colleges { get; set; } = new();
    public List<AcademicOption> Specializations { get; set; } = new();
    public List<AcademicOption> Levels { get; set; } = new();
}

/// <summary>Step 4: the password that completes the account.</summary>
public class PortalSignupPasswordViewModel
{
    public string Token { get; set; } = string.Empty;

    [Required(ErrorMessage = "كلمة المرور مطلوبة")]
    [StrongPassword]
    [StringLength(128)]
    [Display(Name = "كلمة المرور")]
    public string NewPassword { get; set; } = string.Empty;

    [Required(ErrorMessage = "تأكيد كلمة المرور مطلوب")]
    [Compare(nameof(NewPassword), ErrorMessage = "كلمتا المرور غير متطابقتين")]
    [Display(Name = "تأكيد كلمة المرور")]
    public string ConfirmPassword { get; set; } = string.Empty;

    public string? Error { get; set; }
}
