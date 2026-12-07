using ECert.Data;
using ECert.Models;
using ECert.Models.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

/// <summary>Resolved, verified destination for one channel.</summary>
public sealed record ApplicationMessageRecipient(
    string Channel,
    string Destination,
    string Masked,
    string DisplayName);

/// <summary>
/// The guest-versus-verified policy for application messaging, kept in one place so the guest
/// registration branch can call it without duplicating rules. A guest application is any application
/// whose linked student is not verified; only an OTP-proven contact (or a verified student contact on
/// the exact same destination) may receive an employee message. Automatic notifications are suppressed
/// for guests and remain unchanged for verified students.
/// </summary>
public class ApplicationMessagingPolicy
{
    private readonly ECertDbContext _db;

    public ApplicationMessagingPolicy(ECertDbContext db) => _db = db;

    /// <summary>Verified students keep the existing automatic notification and portal inbox behaviour.</summary>
    public bool ShouldSendAutomaticNotifications(Student? student) =>
        student is { MergedIntoStudentId: null } && student.HasVerifiedContact();

    public bool IsGuest(Student? student) => !ShouldSendAutomaticNotifications(student);

    /// <summary>Resolves the application contact first, then the linked student, and proves the channel.</summary>
    public async Task<ApplicationMessageRecipient?> ResolveVerifiedRecipientAsync(
        Application application,
        Student? student,
        string channel,
        CancellationToken ct = default)
    {
        var normalizedChannel = ApplicationMessageChannels.Normalize(channel);
        var destination = normalizedChannel == ApplicationMessageChannels.Email
            ? StudentDirectoryService.NormalizeEmail(application.SubmittedEmail)
              ?? StudentDirectoryService.NormalizeEmail(student?.Email)
            : PhoneNumbers.Normalize(application.SubmittedPhone)
              ?? PhoneNumbers.Normalize(student?.Phone);

        if (string.IsNullOrWhiteSpace(destination)) return null;
        if (!await IsVerifiedAsync(application.ApplicationId, student, normalizedChannel, destination, ct))
            return null;

        return new ApplicationMessageRecipient(
            normalizedChannel,
            destination,
            StudentOtpService.Mask(destination, normalizedChannel),
            ResolveDisplayName(application, student));
    }

    public async Task<bool> IsVerifiedAsync(
        int applicationId,
        Student? student,
        string channel,
        string destination,
        CancellationToken ct = default)
    {
        var normalizedChannel = ApplicationMessageChannels.Normalize(channel);
        var normalizedDestination = NormalizeDestination(normalizedChannel, destination);
        if (normalizedDestination is null) return false;

        var proof = await _db.ApplicationContactVerifications.AsNoTracking()
            .Where(v => v.ApplicationId == applicationId && v.Channel == normalizedChannel)
            .OrderByDescending(v => v.VerifiedAt)
            .FirstOrDefaultAsync(ct);

        if (proof is not null && DestinationsMatch(normalizedChannel, proof.Destination, normalizedDestination))
            return true;

        if (student is null) return false;

        if (normalizedChannel == ApplicationMessageChannels.WhatsApp)
        {
            return student.PhoneVerifiedAt is not null &&
                   DestinationsMatch(normalizedChannel,
                       PhoneNumbers.Key(student.Phone), normalizedDestination);
        }

        return student.EmailVerifiedAt is not null &&
               DestinationsMatch(normalizedChannel,
                   StudentDirectoryService.NormalizeEmail(student.Email) ?? string.Empty,
                   normalizedDestination);
    }

    public async Task<IReadOnlyList<ApplicationMessageChannelOption>> GetChannelOptionsAsync(
        Application application,
        Student? student,
        CancellationToken ct = default)
    {
        var options = new List<ApplicationMessageChannelOption>();
        foreach (var channel in ApplicationMessageChannels.Supported)
        {
            var recipient = await ResolveVerifiedRecipientAsync(application, student, channel, ct);
            options.Add(recipient is null
                ? new ApplicationMessageChannelOption(channel, ApplicationMessageChannels.Label(channel),
                    null, false, UnavailableReason(application, student, channel))
                : new ApplicationMessageChannelOption(channel, ApplicationMessageChannels.Label(channel),
                    recipient.Masked, true, null));
        }

        return options;
    }

    /// <summary>
    /// Records an OTP (or staff) proof for one application contact. The guest registration branch calls
    /// this after its OTP succeeds; staff can use it for a verified override through the same service.
    /// </summary>
    public async Task MarkContactVerifiedAsync(
        int applicationId,
        string channel,
        string destination,
        string method,
        string? verifiedBy,
        CancellationToken ct = default)
    {
        var normalizedChannel = ApplicationMessageChannels.Normalize(channel);
        var normalizedDestination = NormalizeDestination(normalizedChannel, destination)
            ?? throw new InvalidOperationException("وجهة التحقق غير صالحة.");

        var existing = await _db.ApplicationContactVerifications
            .FirstOrDefaultAsync(v => v.ApplicationId == applicationId && v.Channel == normalizedChannel, ct);

        if (existing is null)
        {
            _db.ApplicationContactVerifications.Add(new ApplicationContactVerification
            {
                ApplicationId = applicationId,
                Channel = normalizedChannel,
                Destination = normalizedDestination,
                Method = method,
                VerifiedBy = verifiedBy,
                VerifiedAt = DateTime.Now
            });
        }
        else
        {
            existing.Destination = normalizedDestination;
            existing.Method = method;
            existing.VerifiedBy = verifiedBy;
            existing.VerifiedAt = DateTime.Now;
        }

        await _db.SaveChangesAsync(ct);
    }

    private static string UnavailableReason(Application application, Student? student, string channel)
    {
        var hasDestination = channel == ApplicationMessageChannels.Email
            ? !string.IsNullOrWhiteSpace(application.SubmittedEmail) || !string.IsNullOrWhiteSpace(student?.Email)
            : !string.IsNullOrWhiteSpace(application.SubmittedPhone) || !string.IsNullOrWhiteSpace(student?.Phone);

        return hasDestination
            ? "لم تُوثَّق هذه القناة بعد؛ يلزم تأكيد الرمز قبل الإرسال."
            : "لا توجد وجهة مسجّلة لهذه القناة.";
    }

    private static string ResolveDisplayName(Application application, Student? student)
    {
        var name = application.SubmittedFullNameArabic ?? student?.FullNameArabic ?? student?.FullName;
        return string.IsNullOrWhiteSpace(name) ? application.ApplicationNumber : name.Trim();
    }

    private static string? NormalizeDestination(string channel, string? destination)
    {
        if (string.IsNullOrWhiteSpace(destination)) return null;
        return channel == ApplicationMessageChannels.Email
            ? StudentDirectoryService.NormalizeEmail(destination)
            : PhoneNumbers.Normalize(destination);
    }

    private static bool DestinationsMatch(string channel, string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right)) return false;

        if (channel == ApplicationMessageChannels.Email)
            return string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);

        return string.Equals(PhoneNumbers.Key(left), PhoneNumbers.Key(right), StringComparison.Ordinal);
    }
}
