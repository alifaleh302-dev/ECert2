using System.Net.Mail;
using ECert.Models;

namespace ECert.Services;

public sealed record LoginCodeRequest(
    bool Ok,
    string? Token = null,
    string? MaskedDestination = null,
    string Channel = StudentOtpChallenge.WhatsAppChannel,
    string? Error = null,
    string Purpose = StudentOtpChallenge.PurposeLogin);

public sealed record LoginDestination(string Channel, string Destination);

/// <summary>
/// The shared front half of every OTP entry point (login, first-time setup, reset and profile
/// change): turns an identifier into a student, decides the channel, issues the code and hands it
/// to the sender. Unknown or inactive identifiers get a decoy ticket so the response stays neutral.
/// </summary>
public class StudentLoginService
{
    private readonly StudentPortalService _students;
    private readonly StudentOtpService _otp;
    private readonly IStudentMessageSender _sender;

    public StudentLoginService(StudentPortalService students, StudentOtpService otp, IStudentMessageSender sender)
    {
        _students = students;
        _otp = otp;
        _sender = sender;
    }

    public Task<LoginCodeRequest> RequestAsync(
        string? identifier, string? clientAddress, CancellationToken ct = default) =>
        RequestAsync(identifier, clientAddress, StudentOtpChallenge.PurposeLogin, ct);

    public async Task<LoginCodeRequest> RequestAsync(
        string? identifier,
        string? clientAddress,
        string purpose,
        CancellationToken ct = default)
    {
        var destination = Resolve(identifier);
        if (destination is null)
            return new LoginCodeRequest(false, Error: "أدخل رقم واتساب صحيحًا أو بريدًا إلكترونيًا صحيحًا.");

        var student = destination.Channel == StudentOtpChallenge.EmailChannel
            ? await _students.FindByEmailAsync(destination.Destination, ct)
            : await _students.FindByPhoneAsync(destination.Destination, ct);

        if (!IsEligible(student))
        {
            var decoy = _otp.IssueDecoy(destination.Channel,
                StudentOtpService.Mask(destination.Destination, destination.Channel));
            return new LoginCodeRequest(true, decoy.Token, decoy.MaskedDestination, destination.Channel, Purpose: purpose);
        }

        // A normal login becomes first-time setup when no password exists; an explicit setup request
        // for an account that already has one falls back to a normal login.
        var hasPassword = !string.IsNullOrWhiteSpace(student!.PasswordHash);
        var effectivePurpose = purpose switch
        {
            StudentOtpChallenge.PurposeLogin when !hasPassword => StudentOtpChallenge.PurposeSetup,
            StudentOtpChallenge.PurposeSetup when hasPassword => StudentOtpChallenge.PurposeLogin,
            _ => purpose
        };

        return await SendToStudentAsync(
            student!, destination.Channel, destination.Destination, effectivePurpose, clientAddress, ct);
    }

    /// <summary>Used by the profile page where the student is already authenticated.</summary>
    public async Task<LoginCodeRequest> RequestForStudentAsync(
        Student student,
        string channel,
        string destination,
        string purpose,
        string? clientAddress,
        CancellationToken ct = default)
    {
        if (!IsEligible(student))
            return new LoginCodeRequest(false, Error: "الحساب غير متاح حاليًا.");

        return await SendToStudentAsync(student, channel, destination, purpose, clientAddress, ct);
    }

    private async Task<LoginCodeRequest> SendToStudentAsync(
        Student student,
        string channel,
        string destination,
        string purpose,
        string? clientAddress,
        CancellationToken ct)
    {
        var ticket = await _otp.IssueAsync(student, channel, destination, clientAddress, ct, purpose);
        if (!ticket.Sent)
            return new LoginCodeRequest(false, Error: ticket.Error, Purpose: purpose);

        var delivery = channel == StudentOtpChallenge.EmailChannel
            ? purpose == StudentOtpChallenge.PurposeEmailVerify
                ? await _sender.SendEmailVerificationCodeAsync(destination, ticket.Code!, ct)
                : await _sender.SendEmailCodeAsync(destination, ticket.Code!, ct)
            : await _sender.SendWhatsAppCodeAsync(destination, ticket.Code!, ct);

        if (!delivery.Ok)
            return new LoginCodeRequest(false, Error: delivery.Error ?? "تعذر إرسال الرمز الآن.", Purpose: purpose);

        return new LoginCodeRequest(true, ticket.Token, ticket.MaskedDestination, channel, Purpose: purpose);
    }

    public async Task<LoginCodeRequest> ResendAsync(string? token, string? clientAddress, CancellationToken ct = default)
    {
        var known = await _otp.DescribeAsync(token, ct);
        if (known is null)
        {
            // A decoy ticket resends neutrally: the caller cannot tell it apart from a real account.
            var decoy = _otp.RenewDecoy(token);
            return decoy is null
                ? new LoginCodeRequest(false, Error: "انتهت صلاحية الجلسة. ابدأ تسجيل الدخول من جديد.")
                : new LoginCodeRequest(true, decoy.Token, decoy.MaskedDestination, decoy.Channel);
        }

        return await SendToStudentAsync(
            known.Value.Student, known.Value.Channel, known.Value.Destination,
            known.Value.Purpose, clientAddress, ct);
    }

    public Task<OtpVerification> VerifyAsync(string? token, string? code, CancellationToken ct = default) =>
        _otp.VerifyAsync(token, code, ct);

    public static LoginDestination? Resolve(string? identifier)
    {
        var value = identifier?.Trim();
        if (string.IsNullOrWhiteSpace(value)) return null;

        if (value.Contains('@'))
        {
            try
            {
                var address = new MailAddress(value);
                if (address.Address != value) return null;
                return new LoginDestination(StudentOtpChallenge.EmailChannel, value.ToLowerInvariant());
            }
            catch (FormatException)
            {
                return null;
            }
        }

        var phone = PhoneNumbers.Normalize(value);
        return phone is null
            ? null
            : new LoginDestination(StudentOtpChallenge.WhatsAppChannel, phone);
    }

    private static bool IsEligible(Student? student) =>
        student is not null &&
        student.MergedIntoStudentId is null &&
        string.Equals(student.Status, StudentStatuses.Active, StringComparison.Ordinal);
}
