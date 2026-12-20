using System.Security.Cryptography;
using System.Text;
using ECert.Data;
using ECert.Models;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

/// <summary><see cref="Code"/> exists only so the caller can hand it to the sender; it is never serialized.</summary>
public sealed record OtpTicket(bool Sent, string Token, string Channel, string MaskedDestination, string? Error, string? Code = null);

public sealed record OtpVerification(bool Ok, Student? Student, string? Error, string Purpose = StudentOtpChallenge.PurposeLogin);

/// <summary>
/// Issues and verifies the portal's one-time codes. Codes are stored only as an HMAC, consumed on
/// first use and capped by both per-challenge attempts and a per-student send window. Every limit
/// comes from <see cref="Models.OtpPolicy"/> and applies to all delivery channels alike, so a code
/// cannot escape the quota by switching from WhatsApp to email. Identifiers that do not match a
/// student still receive a well-formed "ticket" so the response never reveals whether an account
/// exists.
/// </summary>
public sealed class StudentOtpService
{
    private const string ProtectorPurpose = "ECert.StudentOtp";
    private const string DecoyPrefix = "decoy";

    private readonly ECertDbContext _db;
    private readonly IDataProtector _protector;
    private readonly byte[] _key;
    private readonly NotificationService _notifications;
    private readonly OtpPolicyService _policy;

    public StudentOtpService(ECertDbContext db, IDataProtectionProvider dataProtection, IConfiguration configuration,
        NotificationService notifications, OtpPolicyService policy)
    {
        _db = db;
        _protector = dataProtection.CreateProtector(ProtectorPurpose);
        _notifications = notifications;
        _policy = policy;

        var secret = configuration["CERT_HMAC_SECRET"];
        if (string.IsNullOrWhiteSpace(secret))
        {
            secret = configuration["DATABASE_URL"]
                ?? configuration.GetConnectionString("MySqlConnection")
                ?? "ECert-Student-Otp-Development-Secret";
        }

        _key = SHA256.HashData(Encoding.UTF8.GetBytes(secret));
    }

    public async Task<OtpTicket> IssueAsync(
        Student student,
        string channel,
        string destination,
        string? clientAddress,
        CancellationToken ct = default,
        string purpose = StudentOtpChallenge.PurposeLogin)
    {
        var policy = await _policy.GetAsync(ct);

        // Counted per student rather than per channel: switching from WhatsApp to email must not
        // hand the caller a fresh quota.
        var since = DateTime.Now - TimeSpan.FromMinutes(policy.WindowMinutes);
        var recent = await _db.StudentOtpChallenges.CountAsync(c =>
            c.StudentId == student.StudentId && c.CreatedAt >= since, ct);

        if (recent >= policy.MaxSendsPerWindow)
            return new OtpTicket(false, string.Empty, channel, Mask(destination, channel),
                $"أُرسل عدد كبير من الرموز إلى هذا الحساب مؤخرًا. انتظر {policy.WindowMinutes} دقيقة ثم أعد المحاولة.");

        // Earlier codes for the same channel stop working the moment a new one is requested.
        await _db.StudentOtpChallenges
            .Where(c => c.StudentId == student.StudentId && c.Channel == channel && c.ConsumedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.ConsumedAt, DateTime.Now), ct);

        var code = RandomNumberGenerator.GetInt32(0, (int)Math.Pow(10, policy.CodeLength))
            .ToString($"D{policy.CodeLength}");
        var challenge = new StudentOtpChallenge
        {
            StudentId = student.StudentId,
            Channel = channel,
            Purpose = purpose,
            Destination = destination,
            CodeHash = Hash(code),
            ExpiresAt = DateTime.Now.AddMinutes(policy.TtlMinutes),
            CreatedAt = DateTime.Now,
            ClientAddress = clientAddress
        };

        _db.StudentOtpChallenges.Add(challenge);
        await _db.SaveChangesAsync(ct);

        return new OtpTicket(true, Protect(challenge.StudentOtpChallengeId, channel), channel,
            Mask(destination, channel), null, code);
    }

    /// <summary>A ticket that always fails verification, used when the identifier is unknown.</summary>
    public OtpTicket IssueDecoy(string channel, string maskedDestination) =>
        new(true, _protector.Protect($"{DecoyPrefix}|{channel}|{maskedDestination}|{Guid.NewGuid():N}"),
            channel, maskedDestination, null);

    /// <summary>
    /// Rebuilds a decoy ticket from an earlier decoy so "resend" answers exactly like a live
    /// challenge and never reveals whether the identifier belongs to a real account.
    /// </summary>
    public OtpTicket? RenewDecoy(string? token)
    {
        var payload = Unprotect(token);
        if (payload is null || !payload.StartsWith(DecoyPrefix, StringComparison.Ordinal)) return null;

        var parts = payload.Split('|');
        return parts.Length == 4 ? IssueDecoy(parts[1], parts[2]) : null;
    }

    /// <summary>Reads back who a live ticket belongs to, for "resend" and for the masked hint.</summary>
    public async Task<(Student Student, string Channel, string Destination, string Purpose)?> DescribeAsync(
        string? token, CancellationToken ct = default)
    {
        var payload = Unprotect(token);
        if (payload is null || payload.StartsWith(DecoyPrefix, StringComparison.Ordinal)) return null;

        var parts = payload.Split(':');
        if (parts.Length != 2 || !int.TryParse(parts[0], out var challengeId)) return null;

        var challenge = await _db.StudentOtpChallenges.AsNoTracking()
            .Include(c => c.Student)
            .FirstOrDefaultAsync(c => c.StudentOtpChallengeId == challengeId, ct);

        if (challenge?.Student is null ||
            challenge.ConsumedAt != null ||
            challenge.ExpiresAt <= DateTime.Now ||
            (StudentAccountInvitationService.IsStaffOtp(challenge.Purpose) &&
                !StudentAccountInvitationService.MatchesCurrentContact(challenge.Student, challenge.Channel, challenge.Destination)))
            return null;

        return (challenge.Student, challenge.Channel, challenge.Destination, challenge.Purpose);
    }

    public async Task<OtpVerification> VerifyAsync(string? token, string? code, CancellationToken ct = default)
    {
        var payload = Unprotect(token);
        if (payload is null || payload.StartsWith(DecoyPrefix, StringComparison.Ordinal))
        {
            // Spend a comparable amount of work so a decoy is not obviously faster than a real code.
            Hash(code ?? string.Empty);
            return new OtpVerification(false, null, "الرمز غير صحيح. تأكد من الأرقام الستة في آخر رسالة، أو اطلب رمزًا جديدًا.");
        }

        var parts = payload.Split(':');
        if (parts.Length != 2 || !int.TryParse(parts[0], out var challengeId))
            return new OtpVerification(false, null, "الرمز غير صحيح. تأكد من الأرقام الستة في آخر رسالة، أو اطلب رمزًا جديدًا.");

        var challenge = await _db.StudentOtpChallenges
            .Include(c => c.Student)
            .FirstOrDefaultAsync(c => c.StudentOtpChallengeId == challengeId, ct);

        if (challenge is null || challenge.Student is null)
            return new OtpVerification(false, null, "الرمز غير صحيح. تأكد من الأرقام الستة في آخر رسالة، أو اطلب رمزًا جديدًا.");

        if (!StudentAuthService.IsEligible(challenge.Student))
            return new OtpVerification(false, null, "الحساب غير متاح حاليًا. راجع الإدارة.");

        if (StudentAccountInvitationService.IsStaffOtp(challenge.Purpose) &&
            !StudentAccountInvitationService.MatchesCurrentContact(challenge.Student, challenge.Channel, challenge.Destination))
            return new OtpVerification(false, null, "تغيّرت جهة الاتصال. اطلب رابطاً جديداً.");

        var policy = await _policy.GetAsync(ct);
        var now = DateTime.Now;
        if (challenge.ConsumedAt is not null || challenge.ExpiresAt < now || challenge.Attempts >= policy.MaxAttempts)
            return new OtpVerification(false, null, "انتهت صلاحية هذا الرمز أو استُخدم من قبل. اطلب رمزًا جديدًا.");

        var suppliedHash = Hash((code ?? string.Empty).Trim());
        if (!CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(suppliedHash), Encoding.UTF8.GetBytes(challenge.CodeHash)))
        {
            challenge.Attempts++;
            if (challenge.Attempts >= policy.MaxAttempts) challenge.ConsumedAt = now;
            await _db.SaveChangesAsync(ct);
            return new OtpVerification(false, null, "الرمز غير صحيح. تأكد من الأرقام الستة في آخر رسالة، أو اطلب رمزًا جديدًا.");
        }

        challenge.ConsumedAt = now;
        challenge.Student.MarkChannelVerified(challenge.Channel);
        await _db.SaveChangesAsync(ct);

        await _notifications.ReleaseAwaitingVerificationAsync(challenge.Student.StudentId, ct);
        return new OtpVerification(true, challenge.Student, null, challenge.Purpose);
    }

    public static string Mask(string destination, string channel)
    {
        if (channel == StudentOtpChallenge.EmailChannel)
        {
            var at = destination.IndexOf('@');
            if (at <= 0) return "بريدك الإلكتروني";
            var name = destination[..at];
            var visible = name.Length <= 1 ? name : name[..1];
            return $"{visible}***{destination[at..]}";
        }

        var digits = new string(destination.Where(char.IsDigit).ToArray());
        if (digits.Length < 6) return "رقم واتساب";
        return $"+{digits[..5]}***{digits[^2..]}";
    }

    private string Protect(int challengeId, string channel) =>
        _protector.Protect($"{challengeId}:{channel}");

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
