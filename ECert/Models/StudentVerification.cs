namespace ECert.Models;

/// <summary>
/// Contact verification proves ownership of an email or WhatsApp number. Account verification is
/// stronger: it also requires a portal password, so a staff-created student without a password is
/// never presented as a verified account.
/// </summary>
public static class StudentVerification
{
    public static bool HasVerifiedContact(this Student student) =>
        student.EmailVerifiedAt is not null || student.PhoneVerifiedAt is not null;

    public static bool HasPassword(this Student student) =>
        !string.IsNullOrWhiteSpace(student.PasswordHash);

    public static bool IsVerified(this Student student) =>
        student.HasPassword() && student.HasVerifiedContact();

    public static void MarkChannelVerified(this Student student, string channel)
    {
        var now = DateTime.Now;
        if (string.Equals(channel, StudentOtpChallenge.WhatsAppChannel, StringComparison.OrdinalIgnoreCase))
            student.PhoneVerifiedAt ??= now;
        else if (string.Equals(channel, StudentOtpChallenge.EmailChannel, StringComparison.OrdinalIgnoreCase))
            student.EmailVerifiedAt ??= now;
    }
}
