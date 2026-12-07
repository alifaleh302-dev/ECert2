using System.ComponentModel.DataAnnotations;

namespace ECert.Models;

/// <summary>
/// One application-scoped message. The row is the durable log the employee timeline reads: it keeps
/// the exact body, the masked recipient, the sender, the template, the delivery status and the error,
/// independently of the delivery channel row (<see cref="AppNotification"/>) that the WhatsApp worker
/// updates. Linking the application to a student never rewrites or removes these rows.
/// </summary>
public class ApplicationMessage
{
    [Key]
    public int MessageId { get; set; }

    [Required]
    public int ApplicationId { get; set; }
    public Application? Application { get; set; }

    /// <summary>Set when the application already resolved to a student; kept for audit after linking.</summary>
    public int? StudentId { get; set; }
    public Student? Student { get; set; }

    /// <summary>The delivery row the WhatsApp worker updates; null for email and failed validations.</summary>
    public int? NotificationId { get; set; }
    public AppNotification? Notification { get; set; }

    [Required]
    [StringLength(20)]
    public string Channel { get; set; } = ApplicationMessageChannels.WhatsApp;

    /// <summary>Full destination used for delivery and retry. Never rendered to the browser.</summary>
    [Required]
    [StringLength(160)]
    public string Recipient { get; set; } = string.Empty;

    /// <summary>Masked destination shown to staff, e.g. +9677***99 or a***@example.com.</summary>
    [Required]
    [StringLength(80)]
    public string MaskedRecipient { get; set; } = string.Empty;

    [Required]
    [StringLength(ApplicationMessagingRules.MaxBodyLength)]
    public string Body { get; set; } = string.Empty;

    [StringLength(40)]
    public string? TemplateKey { get; set; }

    [Required]
    [StringLength(30)]
    public string Status { get; set; } = ApplicationMessageStatuses.Queued;

    [StringLength(500)]
    public string? ErrorMessage { get; set; }

    [Required]
    [StringLength(100)]
    public string CreatedBy { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; } = DateTime.Now;

    public DateTime? SentAt { get; set; }

    public DateTime? UpdatedAt { get; set; }

    public int RetryCount { get; set; }

    public bool CanRetry => Status == ApplicationMessageStatuses.Failed;
}

/// <summary>
/// Proof that one contact channel of an application was verified. A guest application has no verified
/// student account, so its OTP flow records the proof here. Staff messages may only use a channel with
/// a matching row (or a verified student contact on the same destination).
/// </summary>
public class ApplicationContactVerification
{
    [Key]
    public int ApplicationContactVerificationId { get; set; }

    [Required]
    public int ApplicationId { get; set; }
    public Application? Application { get; set; }

    [Required]
    [StringLength(20)]
    public string Channel { get; set; } = ApplicationMessageChannels.WhatsApp;

    /// <summary>Normalized destination that was proven: +country phone or lower-case email.</summary>
    [Required]
    [StringLength(160)]
    public string Destination { get; set; } = string.Empty;

    [Required]
    [StringLength(30)]
    public string Method { get; set; } = ApplicationContactVerificationMethods.Otp;

    [StringLength(100)]
    public string? VerifiedBy { get; set; }

    public DateTime VerifiedAt { get; set; } = DateTime.Now;
}

public static class ApplicationMessageChannels
{
    public const string WhatsApp = "WhatsApp";
    public const string Email = "Email";

    public static readonly IReadOnlyList<string> Supported = new[] { WhatsApp, Email };

    public static bool IsSupported(string? channel) =>
        Supported.Contains(channel ?? string.Empty, StringComparer.OrdinalIgnoreCase);

    public static string Normalize(string? channel) =>
        string.Equals(channel, Email, StringComparison.OrdinalIgnoreCase) ? Email : WhatsApp;

    public static string Label(string? channel) => channel switch
    {
        _ when string.Equals(channel, Email, StringComparison.OrdinalIgnoreCase) => "البريد الإلكتروني",
        _ when string.Equals(channel, WhatsApp, StringComparison.OrdinalIgnoreCase) => "واتساب",
        _ => "قناة غير مدعومة"
    };
}

public static class ApplicationMessageStatuses
{
    public const string Queued = "Queued";
    public const string Sent = "Sent";
    public const string Failed = "Failed";
    public const string NotConfigured = "NotConfigured";

    public static string Label(string? status) => status switch
    {
        Sent => "تم الإرسال",
        Queued => "قيد الإرسال",
        Failed => "فشل الإرسال",
        NotConfigured => "القناة غير مفعّلة",
        _ => status ?? "—"
    };

    public static string Tone(string? status) => status switch
    {
        Sent => "success",
        Queued => "info",
        Failed => "danger",
        NotConfigured => "secondary",
        _ => "secondary"
    };
}

public static class ApplicationContactVerificationMethods
{
    public const string Otp = "OTP";
    public const string Staff = "Staff";
}

public static class ApplicationMessagingRules
{
    public const int MaxBodyLength = 2000;
    public const int MaxMessagesPerMinutePerActor = 10;
}

/// <summary>One editable message template offered in the employee composer.</summary>
public sealed record ApplicationMessageTemplate(string Key, string Label, string Body);

/// <summary>
/// The canned bodies offered with a decision. Placeholders are filled server-side so the employee can
/// still edit the final text before sending.
/// </summary>
public static class ApplicationMessageTemplates
{
    public const string Approval = "approval";
    public const string Rejection = "rejection";
    public const string Waitlist = "waitlist";
    public const string Cancel = "cancel";
    public const string Correction = "correction";
    public const string PaymentReminder = "payment-reminder";
    public const string Custom = "custom";

    public static readonly IReadOnlyList<ApplicationMessageTemplate> All = new[]
    {
        new ApplicationMessageTemplate(Approval, "قبول الطلب",
            "تم قبول طلبك رقم {{number}} مبدئياً. يرجى متابعة تعليمات الدفع لإتمام التسجيل."),
        new ApplicationMessageTemplate(Rejection, "رفض الطلب",
            "نأسف لإبلاغك بأن طلبك رقم {{number}} لم يُقبل.{{reason}}"),
        new ApplicationMessageTemplate(Waitlist, "قائمة الانتظار",
            "تم وضع طلبك رقم {{number}} في قائمة الانتظار. سنبلغك عند توفر مقعد."),
        new ApplicationMessageTemplate(Cancel, "إلغاء الطلب",
            "تم إلغاء طلبك رقم {{number}}.{{reason}}"),
        new ApplicationMessageTemplate(Correction, "طلب تصحيح بيانات",
            "نرجو منك تصحيح بيانات طلبك رقم {{number}} والتواصل مع إدارة المركز."),
        new ApplicationMessageTemplate(PaymentReminder, "تذكير بالدفع",
            "نرجو تسوية رسوم طلبك رقم {{number}} لاستكمال التسجيل."),
        new ApplicationMessageTemplate(Custom, "رسالة مخصصة", string.Empty)
    };

    public static ApplicationMessageTemplate? Find(string? key) =>
        All.FirstOrDefault(t => string.Equals(t.Key, key, StringComparison.OrdinalIgnoreCase));

    public static string Render(string? key, Application application, string? reason = null)
    {
        var template = Find(key);
        if (template is null || string.IsNullOrEmpty(template.Body)) return string.Empty;

        return template.Body
            .Replace("{{number}}", application.ApplicationNumber, StringComparison.Ordinal)
            .Replace("{{reason}}", string.IsNullOrWhiteSpace(reason) ? string.Empty : $" السبب: {reason.Trim()}",
                StringComparison.Ordinal);
    }
}
