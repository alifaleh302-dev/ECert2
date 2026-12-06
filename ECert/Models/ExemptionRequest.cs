using System.ComponentModel.DataAnnotations;

namespace ECert.Models;

/// <summary>
/// A request to exempt part of an invoice. Nothing is applied to the invoice or the registration
/// while the request is pending: only an approver holding <c>approve-exemptions</c> turns it into a
/// real exemption. A request is therefore both the approval workflow row and the cap reservation.
/// </summary>
public class ExemptionRequest
{
    [Key]
    public int ExemptionRequestId { get; set; }

    /// <summary>Opaque handle reserved for external or public references; admin routes use the scoped key.</summary>
    [Required]
    [StringLength(64)]
    public string PublicId { get; set; } = Guid.NewGuid().ToString("N");

    [Required]
    public int RegistrationId { get; set; }
    public Registration? Registration { get; set; }

    /// <summary>
    /// Null only for a legacy exemption backfilled from a registration that never had an invoice.
    /// Every request created through the workflow has an invoice.
    /// </summary>
    public int? InvoiceId { get; set; }
    public Invoice? Invoice { get; set; }

    public int? BatchId { get; set; }
    public CourseBatch? Batch { get; set; }

    [Display(Name = "مبلغ الإعفاء")]
    [Range(0.01, double.MaxValue, ErrorMessage = "مبلغ الإعفاء يجب أن يكون أكبر من صفر")]
    public decimal Amount { get; set; }

    [Required]
    [StringLength(500)]
    [Display(Name = "سبب الإعفاء")]
    public string Reason { get; set; } = string.Empty;

    [Required]
    [StringLength(40)]
    [Display(Name = "الحالة")]
    public string Status { get; set; } = ExemptionRequestStatuses.Pending;

    [Required]
    [StringLength(150)]
    [Display(Name = "مقدّم الطلب")]
    public string RequestedBy { get; set; } = string.Empty;

    public int? RequestedByUserId { get; set; }

    [Display(Name = "تاريخ الطلب")]
    public DateTime RequestedAt { get; set; } = DateTime.Now;

    [StringLength(150)]
    [Display(Name = "اعتمده / رفضه")]
    public string? ReviewedBy { get; set; }

    public int? ReviewedByUserId { get; set; }

    [Display(Name = "تاريخ المراجعة")]
    public DateTime? ReviewedAt { get; set; }

    [StringLength(500)]
    [Display(Name = "ملاحظة القرار")]
    public string? DecisionNote { get; set; }

    [Display(Name = "تاريخ التطبيق")]
    public DateTime? AppliedAt { get; set; }

    /// <summary>Marks a row backfilled from a pre-workflow registration exemption.</summary>
    [StringLength(40)]
    public string? LegacySource { get; set; }
}

public static class ExemptionRequestStatuses
{
    public const string Pending = "Pending";     // بانتظار الاعتماد — يحجز من السقف
    public const string Approved = "Approved";   // معتمد — مطبّق ويحتسب من السقف
    public const string Rejected = "Rejected";   // مرفوض — لا يحرك الفاتورة
    public const string Cancelled = "Cancelled"; // ملغى بواسطة مقدّم الطلب
    public const string Expired = "Expired";     // انتهت صلاحية الطلب قبل القرار

    public static readonly IReadOnlyList<string> Values = new[] { Pending, Approved, Rejected, Cancelled, Expired };

    public static string Label(string? status) => status switch
    {
        Pending => "بانتظار الاعتماد",
        Approved => "معتمد",
        Rejected => "مرفوض",
        Cancelled => "ملغى",
        Expired => "منتهي",
        _ => status ?? "—"
    };

    public static bool IsOpen(string? status) => status == Pending;
}
