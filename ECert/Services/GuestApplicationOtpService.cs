using System.Security.Cryptography;
using System.Text;
using ECert.Data;
using ECert.Models;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

/// <summary>The outcome of issuing a guest verification code. <see cref="Code"/> is for the sender only.</summary>
public sealed record GuestOtpTicket(
    bool Sent,
    string Token,
    string MaskedDestination,
    string? Error,
    string? Code = null,
    int RetryAfterSeconds = 0);

/// <summary>The outcome of checking a guest verification code.</summary>
public sealed record GuestOtpVerification(
    bool Ok,
    int? VerificationId,
    string? Destination,
    string? Purpose,
    string? Error);

/// <summary>
/// Application-scoped phone verification. It deliberately does not touch <see cref="StudentOtpChallenge"/>
/// or any student row: a guest application has no identity until staff resolves it. Codes are six
/// digits, valid for five minutes, HMAC-only and consumed on first use. The send caps come from the
/// operator-editable <see cref="OtpPolicy"/> (per purpose, per phone per hour, optionally per address)
/// so abuse can be throttled from <c>/OtpSettings</c> without a redeploy.
/// </summary>
public sealed class GuestApplicationOtpService
{
    private const string ProtectorPurpose = "ECert.GuestApplicationOtp";

    private readonly ECertDbContext _db;
    private readonly IDataProtector _protector;
    private readonly byte[] _key;
    private readonly IStudentMessageSender _messages;

    public GuestApplicationOtpService(
        ECertDbContext db,
        IDataProtectionProvider dataProtection,
        IConfiguration configuration,
        IStudentMessageSender messages)
    {
        _db = db;
        _protector = dataProtection.CreateProtector(ProtectorPurpose);
        _messages = messages;

        var secret = configuration["CERT_HMAC_SECRET"];
        if (string.IsNullOrWhiteSpace(secret))
        {
            secret = configuration["DATABASE_URL"]
                ?? configuration.GetConnectionString("MySqlConnection")
                ?? "ECert-Guest-Otp-Development-Secret";
        }

        _key = SHA256.HashData(Encoding.UTF8.GetBytes(secret));
    }

    public async Task<GuestOtpTicket> IssueAsync(
        string phone,
        string purpose,
        int? applicationId,
        string? clientAddress,
        CancellationToken ct = default)
    {
        var now = DateTime.Now;
        if (!OtpPolicySnapshot.GuestOtpSendingEnabled)
            return new GuestOtpTicket(false, string.Empty, Mask(phone),
                "إرسال رموز التحقق متوقف مؤقتًا. تواصل مع المركز.");

        var hourAgo = now - TimeSpan.FromHours(1);
        var lastHour = await _db.ApplicationPhoneVerifications
            .Where(v => v.Destination == phone && v.CreatedAt >= hourAgo)
            .Select(v => v.CreatedAt)
            .ToListAsync(ct);

        if (lastHour.Count >= OtpPolicySnapshot.GuestMaxSendsPerHour)
        {
            // The oldest send in the window decides when a slot frees up again.
            var retry = SecondsUntil(lastHour.Min() + TimeSpan.FromHours(1) - now);
            return new GuestOtpTicket(false, string.Empty, Mask(phone),
                $"أُرسل عدد كبير من الرموز إلى هذا الرقم. أعد المحاولة بعد {WaitLabel(retry)}.",
                null, retry);
        }

        if (OtpPolicySnapshot.GuestMaxSendsPerHourPerIp > 0 && !string.IsNullOrWhiteSpace(clientAddress))
        {
            var fromAddress = await _db.ApplicationPhoneVerifications
                .Where(v => v.ClientAddress == clientAddress && v.CreatedAt >= hourAgo)
                .Select(v => v.CreatedAt)
                .ToListAsync(ct);

            if (fromAddress.Count >= OtpPolicySnapshot.GuestMaxSendsPerHourPerIp)
            {
                var retry = SecondsUntil(fromAddress.Min() + TimeSpan.FromHours(1) - now);
                return new GuestOtpTicket(false, string.Empty, Mask(phone),
                    $"أُرسل عدد كبير من الرموز من هذا الاتصال. أعد المحاولة بعد {WaitLabel(retry)}.",
                    null, retry);
            }
        }

        var since = now - OtpPolicySnapshot.GuestWindow;
        var recent = await _db.ApplicationPhoneVerifications
            .Where(v => v.Destination == phone && v.Purpose == purpose && v.CreatedAt >= since)
            .Select(v => v.CreatedAt)
            .ToListAsync(ct);

        if (recent.Count >= OtpPolicySnapshot.GuestMaxSendsPerWindow)
        {
            var retry = SecondsUntil(recent.Min() + OtpPolicySnapshot.GuestWindow - now);
            return new GuestOtpTicket(false, string.Empty, Mask(phone),
                $"تم إرسال عدة رموز مؤخرًا. أعد المحاولة بعد {WaitLabel(retry)}.", null, retry);
        }

        await _db.ApplicationPhoneVerifications
            .Where(v => v.Destination == phone && v.Purpose == purpose && v.ConsumedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(v => v.ConsumedAt, now), ct);

        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        var verification = new ApplicationPhoneVerification
        {
            ApplicationId = applicationId,
            Purpose = purpose,
            Channel = ApplicationPhoneVerification.ChannelWhatsApp,
            Destination = phone,
            CodeHash = Hash(code),
            ExpiresAt = now.Add(ApplicationPhoneVerification.Ttl),
            CreatedAt = now,
            ClientAddress = clientAddress
        };

        _db.ApplicationPhoneVerifications.Add(verification);
        await _db.SaveChangesAsync(ct);

        var delivery = await _messages.SendWhatsAppCodeAsync(phone, code, ct);
        if (!delivery.Ok)
        {
            // A code nobody received must not consume the caller's hourly quota.
            _db.ApplicationPhoneVerifications.Remove(verification);
            await _db.SaveChangesAsync(ct);
            return new GuestOtpTicket(false, string.Empty, Mask(phone),
                "تعذر إرسال رمز التحقق. تحقق من رقم الواتساب وأعد المحاولة.");
        }

        return new GuestOtpTicket(true, Protect(verification.ApplicationPhoneVerificationId, purpose),
            Mask(phone), null, code);
    }

    public async Task<GuestOtpVerification> VerifyAsync(string? token, string? code, CancellationToken ct = default)
    {
        var payload = Unprotect(token);
        if (payload is null)
            return new GuestOtpVerification(false, null, null, null, "الرمز غير صحيح أو انتهت صلاحيته.");

        var parts = payload.Split(':');
        if (parts.Length != 2 || !int.TryParse(parts[0], out var verificationId))
            return new GuestOtpVerification(false, null, null, null, "الرمز غير صحيح أو انتهت صلاحيته.");

        var verification = await _db.ApplicationPhoneVerifications
            .FirstOrDefaultAsync(v => v.ApplicationPhoneVerificationId == verificationId, ct);

        if (verification is null)
            return new GuestOtpVerification(false, null, null, null, "الرمز غير صحيح أو انتهت صلاحيته.");

        var now = DateTime.Now;
        if (verification.ConsumedAt is not null ||
            verification.ExpiresAt < now ||
            verification.Attempts >= ApplicationPhoneVerification.MaxAttempts)
        {
            return new GuestOtpVerification(false, null, null, null, "انتهت صلاحية الرمز. اطلب رمزًا جديدًا.");
        }

        var suppliedHash = Hash((code ?? string.Empty).Trim());
        if (!CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(suppliedHash), Encoding.UTF8.GetBytes(verification.CodeHash)))
        {
            verification.Attempts++;
            if (verification.Attempts >= ApplicationPhoneVerification.MaxAttempts)
                verification.ConsumedAt = now;
            await _db.SaveChangesAsync(ct);
            return new GuestOtpVerification(false, null, null, null, "الرمز غير صحيح أو انتهت صلاحيته.");
        }

        verification.ConsumedAt = now;
        verification.VerifiedAt = now;
        await _db.SaveChangesAsync(ct);

        return new GuestOtpVerification(true, verification.ApplicationPhoneVerificationId,
            verification.Destination, verification.Purpose, null);
    }

    /// <summary>
    /// Confirms a verification row authorizes this exact action: same phone, same purpose, verified
    /// recently, and not already attached to a different application.
    /// </summary>
    public async Task<ApplicationPhoneVerification?> FindVerifiedAsync(
        int verificationId,
        string destination,
        string purpose,
        int? applicationId,
        CancellationToken ct = default)
    {
        var now = DateTime.Now;
        var verification = await _db.ApplicationPhoneVerifications
            .FirstOrDefaultAsync(v => v.ApplicationPhoneVerificationId == verificationId, ct);

        if (verification is null ||
            verification.Purpose != purpose ||
            verification.ApplicationId != applicationId ||
            !verification.IsVerifiedFor(destination, now))
            return null;

        return verification;
    }

    public async Task AttachToApplicationAsync(int verificationId, int applicationId, CancellationToken ct = default)
    {
        var verification = await _db.ApplicationPhoneVerifications
            .FirstOrDefaultAsync(v => v.ApplicationPhoneVerificationId == verificationId, ct);
        if (verification is null) return;

        verification.ApplicationId = applicationId;
        await _db.SaveChangesAsync(ct);
    }

    private static int SecondsUntil(TimeSpan remaining) =>
        Math.Max(1, (int)Math.Ceiling(remaining.TotalSeconds));

    private static string WaitLabel(int seconds) => seconds switch
    {
        < 60 => $"{seconds} ثانية",
        < 120 => "دقيقة واحدة",
        _ => $"{Math.Ceiling(seconds / 60d):0} دقائق"
    };

    public static string Mask(string destination)
    {
        var digits = new string(destination.Where(char.IsDigit).ToArray());
        if (digits.Length < 6) return "رقم واتساب";
        return $"+{digits[..5]}***{digits[^2..]}";
    }

    /// <summary>Reads the verification id and purpose back out of a protected ticket.</summary>
    public (int VerificationId, string Purpose)? ReadToken(string? token)
    {
        var payload = Unprotect(token);
        if (payload is null) return null;

        var parts = payload.Split(':');
        if (parts.Length != 2 || !int.TryParse(parts[0], out var verificationId)) return null;
        return (verificationId, parts[1]);
    }

    private string Protect(int verificationId, string purpose) =>
        _protector.Protect($"{verificationId}:{purpose}");

    private string? Unprotect(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        try
        {
            return _protector.Unprotect(token);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    private string Hash(string code) =>
        Convert.ToHexString(HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(code)));
}
