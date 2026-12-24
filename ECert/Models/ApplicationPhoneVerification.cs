using System.ComponentModel.DataAnnotations;

namespace ECert.Models;

/// <summary>
/// A one-time code that proves a guest controls the phone number on an application. It is separate
/// from <see cref="StudentOtpChallenge"/> because a guest application has no student yet; the row is
/// attached to the application when it is submitted and reused for secure edit/cancel sessions.
/// </summary>
public class ApplicationPhoneVerification
{
    public const string ChannelWhatsApp = "WhatsApp";
    public const string ChannelStaff = "Staff";

    public const string PurposeSubmit = "Submit";
    public const string PurposeManage = "Manage";

    /// <summary>Proves the applicant owns the phone so his portal account can be created without staff.</summary>
    public const string PurposeActivate = "Activate";

    /// <summary>Proves ownership of the phone before a brand-new portal account is created.</summary>
    public const string PurposeSignup = "Signup";

    public static readonly TimeSpan Ttl = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan VerifiedWindow = TimeSpan.FromMinutes(30);
    public const int MaxAttempts = 5;

    [Key]
    public int ApplicationPhoneVerificationId { get; set; }

    /// <summary>Set once the application exists; null while the guest is still on the form.</summary>
    public int? ApplicationId { get; set; }
    public Application? Application { get; set; }

    [Required]
    [StringLength(20)]
    public string Purpose { get; set; } = PurposeSubmit;

    [Required]
    [StringLength(20)]
    public string Channel { get; set; } = ChannelWhatsApp;

    /// <summary>Normalized E.164 phone the code was sent to.</summary>
    [Required]
    [StringLength(30)]
    public string Destination { get; set; } = string.Empty;

    [Required]
    [StringLength(128)]
    public string CodeHash { get; set; } = string.Empty;

    public DateTime ExpiresAt { get; set; }

    public int Attempts { get; set; }

    /// <summary>Set when the code is spent, either by success or by exhausting attempts.</summary>
    public DateTime? ConsumedAt { get; set; }

    /// <summary>Set only after a successful code check.</summary>
    public DateTime? VerifiedAt { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.Now;

    [StringLength(60)]
    public string? ClientAddress { get; set; }

    public bool IsVerifiedFor(string destination, DateTime now) =>
        VerifiedAt is not null &&
        VerifiedAt >= now - VerifiedWindow &&
        string.Equals(Destination, destination, StringComparison.Ordinal);
}
