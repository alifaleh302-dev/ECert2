using System.ComponentModel.DataAnnotations;
using ECert.Services;

namespace ECert.Models.ViewModels;

public class PortalLoginViewModel
{
    [Required(ErrorMessage = "أدخل رقم الواتساب أو البريد الإلكتروني")]
    [Display(Name = "رقم الواتساب أو البريد الإلكتروني")]
    public string Identifier { get; set; } = string.Empty;

    [Display(Name = "كلمة المرور")]
    public string? Password { get; set; }

    public string? ReturnUrl { get; set; }
}

public class PortalOtpRequestViewModel
{
    [Required(ErrorMessage = "أدخل رقم الواتساب أو البريد الإلكتروني")]
    [Display(Name = "رقم الواتساب أو البريد الإلكتروني")]
    public string Identifier { get; set; } = string.Empty;

    public string? ReturnUrl { get; set; }
}

public class PortalSetPasswordViewModel
{
    [Required]
    public string Token { get; set; } = string.Empty;

    [Required(ErrorMessage = "كلمة المرور الجديدة مطلوبة")]
    [StrongPassword]
    [StringLength(128)]
    [Display(Name = "كلمة المرور الجديدة")]
    public string NewPassword { get; set; } = string.Empty;

    [Required(ErrorMessage = "تأكيد كلمة المرور مطلوب")]
    [Compare(nameof(NewPassword), ErrorMessage = "كلمتا المرور غير متطابقتين")]
    [Display(Name = "تأكيد كلمة المرور")]
    public string ConfirmPassword { get; set; } = string.Empty;

    public string? ReturnUrl { get; set; }
}

public class PortalPasswordChangeViewModel
{
    public string? Token { get; set; }

    [Required(ErrorMessage = "أدخل رمز التحقق")]
    [StringLength(6, MinimumLength = 6, ErrorMessage = "الرمز مكوّن من 6 أرقام")]
    [Display(Name = "رمز التحقق")]
    public string? Code { get; set; }

    [Required(ErrorMessage = "كلمة المرور الحالية مطلوبة")]
    [Display(Name = "كلمة المرور الحالية")]
    public string CurrentPassword { get; set; } = string.Empty;

    [Required(ErrorMessage = "كلمة المرور الجديدة مطلوبة")]
    [StrongPassword]
    [StringLength(128)]
    [Display(Name = "كلمة المرور الجديدة")]
    public string NewPassword { get; set; } = string.Empty;

    [Required(ErrorMessage = "تأكيد كلمة المرور مطلوب")]
    [Compare(nameof(NewPassword), ErrorMessage = "كلمتا المرور غير متطابقتين")]
    [Display(Name = "تأكيد كلمة المرور")]
    public string ConfirmPassword { get; set; } = string.Empty;
}

public class PortalPasswordOtpViewModel
{
    public string? Token { get; set; }
    public string? MaskedDestination { get; set; }
    public string? ChannelLabel { get; set; }
}

public class PortalVerifyViewModel
{
    public string Token { get; set; } = string.Empty;

    // Cosmetic hints echoed back from TempData; clients may omit them.
    public string? MaskedDestination { get; set; }
    public string? ChannelLabel { get; set; }
    public string? Error { get; set; }
    public string? Notice { get; set; }

    [Required(ErrorMessage = "أدخل رمز التحقق")]
    public string? Code { get; set; }

    // Filled from OtpPolicy so the page shows the operator's real limits; never trusted on post.
    public int CodeLength { get; set; } = 6;
    public int TtlMinutes { get; set; } = 5;
    public int ResendCooldownSeconds { get; set; } = 60;
}

public class PortalEmailViewModel
{
    [Required(ErrorMessage = "البريد الإلكتروني مطلوب")]
    [EmailAddress(ErrorMessage = "صيغة البريد الإلكتروني غير صحيحة")]
    [StringLength(150)]
    [Display(Name = "البريد الإلكتروني")]
    public string Email { get; set; } = string.Empty;
}

public record PortalProfile(
    int StudentId,
    string StudentNumber,
    string FullName,
    string? Email,
    string Phone,
    string? University,
    string? College,
    string? Specialization,
    string? AcademicLevel,
    DateTime JoinedAt,
    bool EmailVerified);

public record PortalStats(
    int ActiveCourses,
    int CompletedCourses,
    int Certificates,
    decimal Outstanding,
    decimal Paid);

public record PortalCourseCard(
    int RegistrationId,
    int CourseId,
    string CourseName,
    string? CourseNameEnglish,
    string? ImageUrl,
    string Status,
    string StatusLabel,
    string? BatchCode,
    DateTime? StartDate,
    DateTime? EndDate,
    string? DeliveryLabel,
    decimal Total,
    decimal Paid,
    decimal Due,
    decimal Exemption,
    string? InvoiceNumber,
    string? CertificateNumber,
    string? CertificatePublicId,
    string? CertificateSignature,
    DateTime? CertificateIssueDate,
    bool CertificateValid,
    string? CertificateBlockReason);

public record PortalPaymentRow(
    int PaymentId,
    string InvoiceNumber,
    string CourseName,
    decimal Amount,
    string Method,
    DateTime Date,
    string? Reference);

public record PortalRefundRow(
    int RefundId,
    string InvoiceNumber,
    string CourseName,
    decimal Amount,
    string Status,
    string StatusLabel,
    DateTime RefundDate);

public record PortalInvoiceRow(
    int InvoiceId,
    string InvoiceNumber,
    string CourseName,
    decimal Total,
    decimal OriginalAmount,
    decimal Paid,
    decimal Due,
    string Status,
    string StatusLabel,
    DateTime? DueDate,
    bool IsPaid);

public record PortalCertificateRow(
    int CertificateId,
    string CertificateNumber,
    string CourseName,
    DateTime IssueDate,
    string Status,
    string StatusLabel,
    string PublicId,
    string Signature,
    bool IsValid);

public record PortalApplicationRow(
    int ApplicationId,
    string ApplicationNumber,
    string CourseName,
    string? BatchCode,
    string Stage,
    string StageLabel,
    DateTime SubmittedAt,
    bool IsTerminal);

public record PortalNextSession(string CourseName, string? BatchCode, DateTime StartDate, string? DeliveryLabel);

/// <summary>A published news item or announcement surfaced to the student, already prioritised.</summary>
public record PortalNotice(
    string Id,
    string Kind,
    string KindLabel,
    string Title,
    string Body,
    string? Url,
    DateTime PublishedAt,
    bool IsImportant,
    int Priority,
    string? CategoryName,
    bool IsRead = false,
    int ContentItemId = 0);

/// <summary>A personal notification addressed to the signed-in student.</summary>
public record PortalNotification(
    int NotificationId,
    string Key,
    string Type,
    string Title,
    string Message,
    string? Url,
    DateTime PublishedAt,
    bool IsImportant,
    bool IsRead);

public record PortalNotificationsPage(
    IReadOnlyList<PortalNotification> Notifications,
    int UnreadCount);

public record PortalEventsPage(
    IReadOnlyList<PortalNotice> News,
    IReadOnlyList<PortalRecommendedCourse> NewCourses,
    bool HasCategoryHistory = false,
    IReadOnlyList<PortalFeedCard>? PersonalizedFeed = null);

public record PortalRecommendedCourse(
    int CourseId,
    string CourseName,
    string? ImageUrl,
    string? CategoryName,
    string? ShortDescription,
    decimal Price,
    DateTime? StartDate,
    string? BatchCode,
    string? DeliveryLabel,
    string? Reason = null,
    int? CategoryId = null);

/// <summary>
/// One card in the «مخصص لك» feed. The ranking inputs are exposed so the order is testable:
/// alert bucket, then audience match (course &gt; category &gt; batch &gt; all), then interest,
/// then priority, then recency.
/// </summary>
public record PortalFeedCard(
    string Id,
    string Kind,
    string KindLabel,
    string Title,
    string? Summary,
    string? Url,
    DateTime PublishedAt,
    bool IsImportant,
    bool IsRead,
    int Priority,
    string? CategoryName,
    string? Reason,
    string AudienceType,
    int AudienceRank,
    bool InterestMatch,
    bool IsPriorityAlert);

public record PortalDashboard(
    PortalProfile Profile,
    PortalStats Stats,
    IReadOnlyList<PortalCourseCard> Courses,
    IReadOnlyList<PortalPaymentRow> RecentPayments,
    IReadOnlyList<PortalApplicationRow> Applications,
    PortalNextSession? NextSession,
    IReadOnlyList<PortalNotification> Notifications,
    int UnreadNotifications,
    IReadOnlyList<PortalNotice> News,
    IReadOnlyList<PortalRecommendedCourse> RecommendedCourses);

/// <summary>Everything the portal shows, bundled so the client can persist one snapshot offline.</summary>
public record PortalOfflineSnapshot(
    DateTime GeneratedAt,
    int StudentId,
    string StudentNumber,
    PortalDashboard Dashboard,
    IReadOnlyList<PortalCourseCard> Courses,
    IReadOnlyList<PortalCertificateRow> Certificates,
    IReadOnlyList<PortalPaymentRow> Payments,
    IReadOnlyList<PortalInvoiceRow> Invoices,
    IReadOnlyList<PortalNotification> Notifications,
    int UnreadNotifications,
    IReadOnlyList<PortalNotice> News,
    IReadOnlyList<PortalRecommendedCourse> Recommendations);
