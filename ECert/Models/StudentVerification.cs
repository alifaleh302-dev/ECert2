namespace ECert.Models;

/// <summary>An account is verified when either contact channel has been proven.</summary>
public static class StudentVerification
{
    public static bool IsVerified(this Student student) =>
        student.EmailVerifiedAt is not null || student.PhoneVerifiedAt is not null;

    public static void MarkChannelVerified(this Student student, string channel)
    {
        var now = DateTime.Now;
        if (string.Equals(channel, StudentOtpChallenge.WhatsAppChannel, StringComparison.OrdinalIgnoreCase))
            student.PhoneVerifiedAt ??= now;
        else if (string.Equals(channel, StudentOtpChallenge.EmailChannel, StringComparison.OrdinalIgnoreCase))
            student.EmailVerifiedAt ??= now;
    }
}
