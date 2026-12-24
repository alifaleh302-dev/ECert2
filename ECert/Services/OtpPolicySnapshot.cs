namespace ECert.Services;

/// <summary>
/// A process-wide snapshot of the one-time-code policy so the portal views, the API response and
/// the OTP service can render the code length, the validity window and the resend delay without a
/// database round trip. <see cref="OtpPolicyService"/> refreshes it whenever the row is read or
/// saved, so a change made in <c>/OtpSettings</c> applies from the next request.
/// </summary>
public static class OtpPolicySnapshot
{
    private static int _codeLength = 6;
    private static int _ttlMinutes = 5;
    private static int _maxAttempts = 5;
    private static int _maxSendsPerWindow = 5;
    private static int _windowMinutes = 15;
    private static int _resendCooldownSeconds = 60;
    private static int _guestMaxSendsPerWindow = 5;
    private static int _guestWindowMinutes = 15;
    private static int _guestMaxSendsPerHour = 3;
    private static int _guestMaxSendsPerHourPerIp;
    private static int _guestOtpSendingEnabled = 1;

    public static int CodeLength => Volatile.Read(ref _codeLength);
    public static int TtlMinutes => Volatile.Read(ref _ttlMinutes);
    public static int MaxAttempts => Volatile.Read(ref _maxAttempts);
    public static int MaxSendsPerWindow => Volatile.Read(ref _maxSendsPerWindow);
    public static int WindowMinutes => Volatile.Read(ref _windowMinutes);
    public static int ResendCooldownSeconds => Volatile.Read(ref _resendCooldownSeconds);
    public static int GuestMaxSendsPerWindow => Volatile.Read(ref _guestMaxSendsPerWindow);
    public static int GuestWindowMinutes => Volatile.Read(ref _guestWindowMinutes);
    public static int GuestMaxSendsPerHour => Volatile.Read(ref _guestMaxSendsPerHour);
    public static int GuestMaxSendsPerHourPerIp => Volatile.Read(ref _guestMaxSendsPerHourPerIp);
    public static bool GuestOtpSendingEnabled => Volatile.Read(ref _guestOtpSendingEnabled) == 1;

    public static TimeSpan Ttl => TimeSpan.FromMinutes(TtlMinutes);
    public static TimeSpan Window => TimeSpan.FromMinutes(WindowMinutes);
    public static TimeSpan GuestWindow => TimeSpan.FromMinutes(GuestWindowMinutes);

    public static void Update(Models.OtpPolicy policy) =>
        Update(policy.CodeLength, policy.TtlMinutes, policy.MaxAttempts,
            policy.MaxSendsPerWindow, policy.WindowMinutes, policy.ResendCooldownSeconds,
            policy.GuestMaxSendsPerWindow, policy.GuestWindowMinutes, policy.GuestMaxSendsPerHour,
            policy.GuestMaxSendsPerHourPerIp, policy.GuestOtpSendingEnabled);

    public static void Update(int codeLength, int ttlMinutes, int maxAttempts,
        int maxSendsPerWindow, int windowMinutes, int resendCooldownSeconds,
        int guestMaxSendsPerWindow = 5, int guestWindowMinutes = 15, int guestMaxSendsPerHour = 3,
        int guestMaxSendsPerHourPerIp = 0, bool guestOtpSendingEnabled = true)
    {
        Volatile.Write(ref _codeLength, Math.Clamp(codeLength, 4, 8));
        Volatile.Write(ref _ttlMinutes, Math.Clamp(ttlMinutes, 1, 60));
        Volatile.Write(ref _maxAttempts, Math.Clamp(maxAttempts, 1, 20));
        Volatile.Write(ref _maxSendsPerWindow, Math.Clamp(maxSendsPerWindow, 1, 50));
        Volatile.Write(ref _windowMinutes, Math.Clamp(windowMinutes, 1, 1440));
        Volatile.Write(ref _resendCooldownSeconds, Math.Clamp(resendCooldownSeconds, 15, 600));
        Volatile.Write(ref _guestMaxSendsPerWindow, Math.Clamp(guestMaxSendsPerWindow, 1, 50));
        Volatile.Write(ref _guestWindowMinutes, Math.Clamp(guestWindowMinutes, 1, 1440));
        Volatile.Write(ref _guestMaxSendsPerHour, Math.Clamp(guestMaxSendsPerHour, 1, 100));
        Volatile.Write(ref _guestMaxSendsPerHourPerIp, Math.Clamp(guestMaxSendsPerHourPerIp, 0, 1000));
        Volatile.Write(ref _guestOtpSendingEnabled, guestOtpSendingEnabled ? 1 : 0);
    }
}
