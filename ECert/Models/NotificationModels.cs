using System.ComponentModel.DataAnnotations;

namespace ECert.Models;

/// <summary>Reusable message body for a notification type, channel and language.</summary>
public class NotificationTemplate
{
    [Key]
    public int Id { get; set; }

    [Required]
    [StringLength(120)]
    public string Key { get; set; } = string.Empty;

    [Required]
    [StringLength(20)]
    public string Channel { get; set; } = "SMS";

    [StringLength(200)]
    public string? Subject { get; set; }

    public string Body { get; set; } = string.Empty;

    [StringLength(10)]
    public string Language { get; set; } = "ar";

    public bool IsActive { get; set; } = true;

    public DateTime CreatedAt { get; set; } = DateTime.Now;

    public DateTime? UpdatedAt { get; set; }
}

/// <summary>Delivery channels understood by the notification centre.</summary>
public static class NotificationChannels
{
    public const string Sms = "SMS";
    public const string WhatsApp = "WhatsApp";
    public const string Email = "Email";
    public const string InApp = "InApp";
    public const string Push = "Push";

    public static readonly IReadOnlyList<string> Values = new[] { Sms, WhatsApp, Email, InApp, Push };

    /// <summary>Channels delivered outside the portal and therefore governed by preferences.</summary>
    public static readonly IReadOnlyList<string> External = new[] { Sms, WhatsApp, Email };

    /// <summary>Channels a student can mute per notification type.</summary>
    public static readonly IReadOnlyList<string> PreferenceChannels = new[] { Sms, WhatsApp, Email, Push };

    public static bool IsExternal(string? channel) =>
        External.Contains(channel ?? string.Empty, StringComparer.OrdinalIgnoreCase);
}

/// <summary>One notification type with the policy that decides whether it may be muted.</summary>
public sealed record NotificationTypeDefinition(
    string Type,
    string Label,
    bool SecurityCritical,
    bool Transactional);

/// <summary>
/// Notification type catalog, priority policy and the portal title/link mapping. Security-critical
/// types can never be muted; transactional types default to enabled; optional types can be turned off.
/// </summary>
public static class NotificationTypes
{
    public const string ApplicationSubmitted = "ApplicationSubmitted";
    public const string ApplicationApproved = "ApplicationApproved";
    public const string ApplicationRejected = "ApplicationRejected";
    public const string ApplicationCancelled = "ApplicationCancelled";
    public const string ApplicationSecurityAlert = "ApplicationSecurityAlert";
    public const string RegistrationAccepted = "RegistrationAccepted";
    public const string RegistrationRejected = "RegistrationRejected";
    public const string EnrollmentTransferred = "EnrollmentTransferred";
    public const string EnrollmentActivated = "EnrollmentActivated";
    public const string PaymentReminder = "PaymentReminder";
    public const string PaymentReceipt = "PaymentReceipt";
    public const string RefundIssued = "RefundIssued";
    public const string CertificateIssued = "CertificateIssued";
    public const string PasswordChanged = "PasswordChanged";
    public const string EmailChanged = "EmailChanged";
    public const string PhoneChanged = "PhoneChanged";
    public const string CourseAnnouncement = "CourseAnnouncement";
    public const string CenterAnnouncement = "CenterAnnouncement";
    public const string MarketingOffer = "MarketingOffer";

    public static readonly IReadOnlyList<NotificationTypeDefinition> Catalog = new[]
    {
        new NotificationTypeDefinition(ApplicationSubmitted, "استلام طلب الالتحاق", false, true),
        new NotificationTypeDefinition(ApplicationApproved, "قبول طلب الالتحاق", false, true),
        new NotificationTypeDefinition(ApplicationRejected, "رفض طلب الالتحاق", false, true),
        new NotificationTypeDefinition(ApplicationCancelled, "إلغاء طلب الالتحاق", false, true),
        new NotificationTypeDefinition(ApplicationSecurityAlert, "تنبيه أمني على الطلب", true, true),
        new NotificationTypeDefinition(RegistrationAccepted, "قبول التسجيل", false, true),
        new NotificationTypeDefinition(RegistrationRejected, "رفض التسجيل", false, true),
        new NotificationTypeDefinition(EnrollmentTransferred, "نقل القيد", false, true),
        new NotificationTypeDefinition(EnrollmentActivated, "تفعيل القيد", false, true),
        new NotificationTypeDefinition(PaymentReminder, "تذكير بالدفع", false, true),
        new NotificationTypeDefinition(PaymentReceipt, "إيصال دفع", false, true),
        new NotificationTypeDefinition(RefundIssued, "استرداد رسوم", false, true),
        new NotificationTypeDefinition(CertificateIssued, "إصدار شهادة", false, true),
        new NotificationTypeDefinition(PasswordChanged, "تغيير كلمة المرور", true, true),
        new NotificationTypeDefinition(EmailChanged, "تغيير البريد الإلكتروني", true, true),
        new NotificationTypeDefinition(PhoneChanged, "تغيير رقم الواتساب", true, true),
        new NotificationTypeDefinition(CourseAnnouncement, "إعلان عن دورة", false, false),
        new NotificationTypeDefinition(CenterAnnouncement, "إعلان عام", false, false),
        new NotificationTypeDefinition(MarketingOffer, "عرض تسويقي", false, false)
    };

    private static readonly Dictionary<string, NotificationTypeDefinition> CatalogByType =
        Catalog.ToDictionary(item => item.Type, StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> ImportantTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ApplicationApproved,
        ApplicationRejected,
        ApplicationSecurityAlert,
        RegistrationAccepted,
        RegistrationRejected,
        EnrollmentActivated,
        PaymentReminder,
        PaymentReceipt,
        CertificateIssued,
        PasswordChanged,
        EmailChanged,
        PhoneChanged
    };

    /// <summary>Types whose delivery can never be disabled, even by an explicit preference row.</summary>
    public static bool IsSecurityCritical(string? type) =>
        !string.IsNullOrWhiteSpace(type) &&
        CatalogByType.TryGetValue(type, out var definition) && definition.SecurityCritical;

    public static bool IsTransactional(string? type) =>
        !string.IsNullOrWhiteSpace(type) &&
        CatalogByType.TryGetValue(type, out var definition) && definition.Transactional;

    public static bool IsImportant(string? type) =>
        !string.IsNullOrWhiteSpace(type) &&
        (IsSecurityCritical(type) || ImportantTypes.Contains(type));

    public static string Priority(string? type) =>
        IsSecurityCritical(type) ? ContentPriorities.Urgent
        : IsImportant(type) ? ContentPriorities.High
        : ContentPriorities.Normal;

    public static string Label(string? type) =>
        !string.IsNullOrWhiteSpace(type) && CatalogByType.TryGetValue(type, out var definition)
            ? definition.Label
            : type ?? "إشعار";

    public static string Title(string? type) => type switch
    {
        ApplicationSubmitted => "تم استلام طلبك",
        ApplicationApproved => "تمت الموافقة على طلبك",
        ApplicationRejected => "تم رفض طلبك",
        ApplicationCancelled => "تم إلغاء طلبك",
        ApplicationSecurityAlert => "تنبيه أمني على طلبك",
        RegistrationAccepted => "تم قبول تسجيلك",
        RegistrationRejected => "تم رفض تسجيلك",
        EnrollmentTransferred => "تم نقل تسجيلك",
        EnrollmentActivated => "تم تفعيل تسجيلك",
        PaymentReminder => "تذكير بالدفع",
        PaymentReceipt => "إيصال دفع",
        RefundIssued => "استرداد رسوم",
        CertificateIssued => "صدرت شهادتك",
        PasswordChanged => "تم تغيير كلمة المرور",
        EmailChanged => "تم تحديث البريد الإلكتروني",
        PhoneChanged => "تم تحديث رقم الواتساب",
        CourseAnnouncement => "إعلان عن دورة",
        CenterAnnouncement => "إعلان من المركز",
        MarketingOffer => "عرض جديد",
        _ => "إشعار من المركز"
    };

    public static string? Url(string? type) => type switch
    {
        CertificateIssued => "/portal/certificates",
        PaymentReminder or PaymentReceipt => "/portal/payments",
        RefundIssued => "/portal/payments",
        RegistrationAccepted or RegistrationRejected or ApplicationApproved or
            EnrollmentTransferred or EnrollmentActivated => "/portal/courses",
        ApplicationSubmitted or ApplicationRejected or ApplicationCancelled or
            ApplicationSecurityAlert => "/portal",
        PasswordChanged or EmailChanged or PhoneChanged => "/portal/profile",
        CourseAnnouncement => "/portal/events",
        CenterAnnouncement or MarketingOffer => "/portal/events",
        _ => null
    };
}

/// <summary>A center-wide setting for an automatic event and supported delivery channel.</summary>
public sealed class NotificationRoutingRule
{
    [StringLength(80)]
    public string EventKey { get; set; } = string.Empty;

    [StringLength(20)]
    public string Channel { get; set; } = string.Empty;

    public bool IsEnabled { get; set; } = true;
}

/// <summary>Whether a student wants a notification type on a delivery channel.</summary>
public class NotificationPreference
{
    public int StudentId { get; set; }

    [StringLength(80)]
    public string NotificationType { get; set; } = string.Empty;

    [StringLength(20)]
    public string Channel { get; set; } = "SMS";

    public bool IsEnabled { get; set; } = true;
}

/// <summary>
/// In-app inbox row for a student. Delivery channels still write to <see cref="AppNotification"/>;
/// this table is the portal inbox that carries read state on the row itself.
/// </summary>
public class InAppNotification
{
    [Key]
    public int Id { get; set; }

    public int StudentId { get; set; }

    [StringLength(80)]
    public string NotificationType { get; set; } = string.Empty;

    [Required]
    [StringLength(200)]
    public string Title { get; set; } = string.Empty;

    public string Body { get; set; } = string.Empty;

    [StringLength(500)]
    public string? Url { get; set; }

    [StringLength(20)]
    public string Priority { get; set; } = ContentPriorities.Normal;

    /// <summary>Stable event key; when present it prevents duplicate inbox rows per student.</summary>
    [StringLength(128)]
    public string? DedupeKey { get; set; }

    [StringLength(80)]
    public string? RelatedEntityType { get; set; }

    public int? RelatedEntityId { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.Now;

    public DateTime? ReadAt { get; set; }

    /// <summary>False for a push deduplication row when the portal channel is disabled.</summary>
    public bool ShowInPortal { get; set; } = true;

    /// <summary>Set once a push was attempted so a multi-channel event cannot notify twice.</summary>
    public DateTime? PushSentAt { get; set; }
}
