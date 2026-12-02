using System.ComponentModel.DataAnnotations;

namespace ECert.Models;

/// <summary>
/// A short-lived one-time code that signs a student into the portal. Only the hash is stored, the
/// code is delivered over WhatsApp or email, and it is consumed on first successful use. Rows are
/// kept (rather than deleted) so repeated requests and attempts can be audited and throttled.
/// </summary>
public class StudentOtpChallenge
{
    public const string EmailChannel = "Email";
    public const string WhatsAppChannel = "WhatsApp";

    public const string PurposeLogin = "Login";
    public const string PurposeSetup = "Setup";
    public const string PurposeReset = "Reset";
    public const string PurposeChange = "Change";
    public const string PurposeEmailVerify = "EmailVerify";
    public const string PurposePhoneChange = "PhoneChange";

    [Key]
    public int StudentOtpChallengeId { get; set; }

    public int? StudentId { get; set; }
    public Student? Student { get; set; }

    [Required]
    [StringLength(20)]
    public string Channel { get; set; } = EmailChannel;

    /// <summary>What the verified code authorizes: login, first-time setup, reset or profile change.</summary>
    [Required]
    [StringLength(20)]
    public string Purpose { get; set; } = PurposeLogin;

    /// <summary>The address the code was sent to, normalized (lower-case email or +country phone).</summary>
    [Required]
    [StringLength(160)]
    public string Destination { get; set; } = string.Empty;

    [Required]
    [StringLength(128)]
    public string CodeHash { get; set; } = string.Empty;

    public DateTime ExpiresAt { get; set; }

    public int Attempts { get; set; }

    public DateTime? ConsumedAt { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.Now;

    /// <summary>Coarse client address used only to throttle repeated requests.</summary>
    [StringLength(60)]
    public string? ClientAddress { get; set; }
}
