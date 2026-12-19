using System.ComponentModel.DataAnnotations;

namespace ECert.Models;

/// <summary>
/// A generic staff inbox row. It is intentionally independent of any one approval type so refunds,
/// expenses and custody can adopt it later without a new table. The row carries the deep link, the
/// entity it points at and a stable dedupe key per recipient.
/// </summary>
public class StaffTask
{
    [Key]
    public int StaffTaskId { get; set; }

    [Required]
    public int UserId { get; set; }
    public User? User { get; set; }

    /// <summary>Task kind, e.g. <see cref="StaffTaskTypes.ExemptionRequest"/>.</summary>
    [Required]
    [StringLength(60)]
    public string Type { get; set; } = string.Empty;

    [Required]
    [StringLength(200)]
    public string Title { get; set; } = string.Empty;

    [StringLength(1000)]
    public string? Body { get; set; }

    [StringLength(80)]
    public string? EntityType { get; set; }

    public int? EntityId { get; set; }

    /// <summary>Deep link the staff member opens to act on the task.</summary>
    [StringLength(500)]
    public string? Url { get; set; }

    [StringLength(20)]
    public string Priority { get; set; } = ContentPriorities.Normal;

    [Required]
    [StringLength(20)]
    public string Status { get; set; } = StaffTaskStatuses.Unread;

    /// <summary>Stable per-recipient event key; the unique index makes task creation idempotent.</summary>
    [Required]
    [StringLength(160)]
    public string DedupeKey { get; set; } = string.Empty;

    [Display(Name = "تاريخ الإنشاء")]
    public DateTime CreatedAt { get; set; } = DateTime.Now;

    [Display(Name = "تاريخ القراءة")]
    public DateTime? ReadAt { get; set; }

    [Display(Name = "تاريخ المعالجة")]
    public DateTime? ActionedAt { get; set; }
}

public static class StaffTaskStatuses
{
    public const string Unread = "Unread";
    public const string Read = "Read";
    public const string Actioned = "Actioned";
    public const string Resolved = "Resolved";

    public static readonly IReadOnlyList<string> Values = new[] { Unread, Read, Actioned, Resolved };

    public static string Label(string? status) => status switch
    {
        Unread => "غير مقروء",
        Read => "مقروء",
        Actioned => "تمت المعالجة",
        Resolved => "مغلق",
        _ => status ?? "—"
    };

    public static bool IsOpen(string? status) => status is Unread or Read;
}

public static class StaffTaskTypes
{
    public const string ExemptionRequest = "ExemptionRequest";
    public const string ExemptionDecision = "ExemptionDecision";
    public const string RefundRequest = "RefundRequest";
    public const string RefundCertificateReview = "RefundCertificateReview";
    public const string RefundExpired = "RefundExpired";

    public static string Label(string? type) => type switch
    {
        ExemptionRequest => "طلب إعفاء",
        ExemptionDecision => "قرار إعفاء",
        RefundRequest => "طلب استرداد بانتظار الاعتماد",
        RefundCertificateReview => "مراجعة شهادة بعد استرداد",
        RefundExpired => "انتهاء مهلة استرداد",
        _ => type ?? "—"
    };
}
