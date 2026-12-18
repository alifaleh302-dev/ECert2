using System.ComponentModel.DataAnnotations;

namespace ECert.Models;

/// <summary>
/// The single row (Id = 1) of operator-editable one-time-code policy for the student portal. One
/// policy governs every delivery channel — WhatsApp and email alike — so a code cannot escape the
/// limits by switching channel. <see cref="Services.StudentOtpService"/> reads these values at
/// runtime, which lets an IT administrator retune them from <c>/OtpSettings</c> without a redeploy.
/// </summary>
public class OtpPolicy
{
    public const int SingletonId = 1;

    [Key]
    public int OtpPolicyId { get; set; } = SingletonId;

    /// <summary>Number of digits in an issued code.</summary>
    [Range(4, 8, ErrorMessage = "طول الرمز يجب أن يكون بين 4 و8 أرقام.")]
    [Display(Name = "طول الرمز (أرقام)")]
    public int CodeLength { get; set; } = 6;

    /// <summary>How long an issued code stays usable.</summary>
    [Range(1, 60, ErrorMessage = "صلاحية الرمز يجب أن تكون بين دقيقة و60 دقيقة.")]
    [Display(Name = "صلاحية الرمز (دقائق)")]
    public int TtlMinutes { get; set; } = 5;

    /// <summary>Wrong codes accepted before the challenge is burnt.</summary>
    [Range(1, 20, ErrorMessage = "عدد المحاولات يجب أن يكون بين 1 و20.")]
    [Display(Name = "أقصى محاولات للرمز الواحد")]
    public int MaxAttempts { get; set; } = 5;

    /// <summary>Codes a single student may request inside the window, across all channels.</summary>
    [Range(1, 50, ErrorMessage = "عدد الإرسالات يجب أن يكون بين 1 و50.")]
    [Display(Name = "أقصى عدد إرسالات في النافذة")]
    public int MaxSendsPerWindow { get; set; } = 5;

    /// <summary>Length of the rolling send window that the quota is counted over.</summary>
    [Range(1, 1440, ErrorMessage = "طول النافذة يجب أن يكون بين دقيقة و1440 دقيقة.")]
    [Display(Name = "طول نافذة الإرسال (دقائق)")]
    public int WindowMinutes { get; set; } = 15;

    /// <summary>Wait imposed on the student before the resend button becomes usable.</summary>
    [Range(15, 600, ErrorMessage = "مدة الانتظار قبل إعادة الإرسال يجب أن تكون بين 15 و600 ثانية.")]
    [Display(Name = "الانتظار قبل إعادة الإرسال (ثوانٍ)")]
    public int ResendCooldownSeconds { get; set; } = 60;

    public DateTime UpdatedAt { get; set; } = DateTime.Now;

    [StringLength(150)]
    public string? UpdatedBy { get; set; }
}
