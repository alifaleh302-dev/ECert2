using System.ComponentModel.DataAnnotations;

namespace ECert.Models;

public class AppNotification
{
    [Key]
    public int NotificationId { get; set; }

    [Display(Name = "المستلم")]
    public string Recipient { get; set; } = string.Empty;

    /// <summary>Set when the recipient resolves to a student; keeps queued delivery tied to the identity.</summary>
    public int? StudentId { get; set; }
    public Student? Student { get; set; }

    [Display(Name = "رقم الهاتف")]
    public string? PhoneNumber { get; set; }

    [Display(Name = "البريد الإلكتروني")]
    public string? Email { get; set; }

    [Display(Name = "نوع الإشعار")]
    public string NotificationType { get; set; } = string.Empty;
    // RegistrationAccepted, RegistrationRejected, PaymentReminder, CertificateIssued

    [Display(Name = "الرسالة")]
    public string Message { get; set; } = string.Empty;

    [Display(Name = "القناة")]
    public string Channel { get; set; } = "SMS";
    // SMS, WhatsApp, Email

    [Display(Name = "الحالة")]
    [StringLength(40)]
    public string Status { get; set; } = "Pending";
    // Pending, Queued, Sent, Failed, AwaitingVerification

    /// <summary>Whether this delivery log may fill in a missing legacy portal inbox entry.</summary>
    public bool ShowInPortal { get; set; } = true;

    [Display(Name = "وقت الإرسال")]
    public DateTime? SentAt { get; set; }

    /// <summary>Set once a push was attempted for a queued notification, so release cannot push twice.</summary>
    public DateTime? PushSentAt { get; set; }

    [Display(Name = "عدد المحاولات")]
    public int RetryCount { get; set; } = 0;

    [Display(Name = "رسالة الخطأ")]
    public string? ErrorMessage { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.Now;

    [Display(Name = "العنصر المرتبط")]
    public string? RelatedEntityType { get; set; }

    public int? RelatedEntityId { get; set; }
}
