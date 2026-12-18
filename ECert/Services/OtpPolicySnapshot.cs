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

    public static int CodeLength => Volatile.Read(ref _codeLength);
    public static int TtlMinutes => Volatile.Read(ref _ttlMinutes);
    public static int MaxAttempts => Volatile.Read(ref _maxAttempts);
    public static int MaxSendsPerWindow => Volatile.Read(ref _maxSendsPerWindow);
    public static int WindowMinutes => Volatile.Read(ref _windowMinutes);
    public static int ResendCooldownSeconds => Volatile.Read(ref _resendCooldownSeconds);

    public static TimeSpan Ttl => TimeSpan.FromMinutes(TtlMinutes);
    public static TimeSpan Window => TimeSpan.FromMinutes(WindowMinutes);

    public static void Update(Models.OtpPolicy policy) =>
        Update(policy.CodeLength, policy.TtlMinutes, policy.MaxAttempts,
            policy.MaxSendsPerWindow, policy.WindowMinutes, policy.ResendCooldownSeconds);

    public static void Update(int codeLength, int ttlMinutes, int maxAttempts,
        int maxSendsPerWindow, int windowMinutes, int resendCooldownSeconds)
    {
        Volatile.Write(ref _codeLength, Math.Clamp(codeLength, 4, 8));
        Volatile.Write(ref _ttlMinutes, Math.Clamp(ttlMinutes, 1, 60));
        Volatile.Write(ref _maxAttempts, Math.Clamp(maxAttempts, 1, 20));
        Volatile.Write(ref _maxSendsPerWindow, Math.Clamp(maxSendsPerWindow, 1, 50));
        Volatile.Write(ref _windowMinutes, Math.Clamp(windowMinutes, 1, 1440));
        Volatile.Write(ref _resendCooldownSeconds, Math.Clamp(resendCooldownSeconds, 15, 600));
    }
}
