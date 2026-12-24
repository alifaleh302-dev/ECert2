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

    /// <summary>
    /// Codes a guest may request for one application purpose (submit, edit, activate) inside
    /// <see cref="GuestWindowMinutes"/>. Guest codes have no account yet, so they are throttled by
    /// destination and client address instead of by student.
    /// </summary>
    [Range(1, 50, ErrorMessage = "عدد إرسالات رموز الطلبات يجب أن يكون بين 1 و50.")]
    [Display(Name = "أقصى إرسال لرموز الطلبات في النافذة")]
    public int GuestMaxSendsPerWindow { get; set; } = 5;

    /// <summary>Length of the window the guest per-purpose quota is counted over.</summary>
    [Range(1, 1440, ErrorMessage = "طول نافذة رموز الطلبات يجب أن يكون بين دقيقة و1440 دقيقة.")]
    [Display(Name = "طول نافذة رموز الطلبات (دقائق)")]
    public int GuestWindowMinutes { get; set; } = 15;

    /// <summary>
    /// Ceiling for one phone across every guest purpose, so a number cannot be flooded by opening
    /// several applications or sessions.
    /// </summary>
    [Range(1, 100, ErrorMessage = "سقف رموز الطلبات لكل رقم في الساعة يجب أن يكون بين 1 و100.")]
    [Display(Name = "أقصى رموز طلبات لكل رقم في الساعة")]
    public int GuestMaxSendsPerHour { get; set; } = 3;

    /// <summary>
    /// Ceiling for one client address across all guest numbers, so a single source cannot spread
    /// sends over many destinations. Applies inside the service because the ASP.NET request limiter
    /// is fixed at startup. Zero disables it: behind a shared proxy every visitor resolves to the
    /// proxy address, and a low value would then throttle the whole site.
    /// </summary>
    [Range(0, 1000, ErrorMessage = "سقف رموز الطلبات من عنوان واحد في الساعة يجب أن يكون بين 0 و1000.")]
    [Display(Name = "أقصى رموز طلبات من عنوان واحد في الساعة (0 = غير مفعّل)")]
    public int GuestMaxSendsPerHourPerIp { get; set; }

    /// <summary>Emergency switch: when off, no guest application code is issued at all.</summary>
    [Display(Name = "إرسال رموز الطلبات مفعّل")]
    public bool GuestOtpSendingEnabled { get; set; } = true;

    public DateTime UpdatedAt { get; set; } = DateTime.Now;

    [StringLength(150)]
    public string? UpdatedBy { get; set; }
}
