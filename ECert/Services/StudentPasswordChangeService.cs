using ECert.Models;
using ECert.Models.ViewModels;

namespace ECert.Services;

public enum PasswordChangeStatus
{
    Ok,
    ValidationFailed,
    SendFailed,
    NotFound
}

public sealed record PasswordOtpResult(
    PasswordChangeStatus Status,
    string? Token = null,
    string? MaskedDestination = null,
    string? Channel = null,
    string? Error = null);

public sealed record PasswordChangeResult(
    PasswordChangeStatus Status,
    Student? Student = null,
    string? Field = null,
    string? Error = null)
{
    public static PasswordChangeResult Missing() => new(PasswordChangeStatus.NotFound);
    public static PasswordChangeResult Invalid(string field, string? error) =>
        new(PasswordChangeStatus.ValidationFailed, Field: field, Error: error);
}

/// <summary>
/// The profile security section's password flow. The controller still reissues the portal cookie
/// after a successful change, because only it has the HTTP context.
/// </summary>
public class StudentPasswordChangeService
{
    private readonly StudentAuthService _auth;
    private readonly StudentLoginService _login;
    private readonly AuditLogService _audit;
    private readonly StudentSecurityNotificationService _security;

    public StudentPasswordChangeService(
        StudentAuthService auth,
        StudentLoginService login,
        AuditLogService audit,
        StudentSecurityNotificationService security)
    {
        _auth = auth;
        _login = login;
        _audit = audit;
        _security = security;
    }

    public async Task<PasswordOtpResult> RequestOtpAsync(
        int studentId, string? clientIp, CancellationToken ct = default)
    {
        var student = await _auth.FindByIdAsync(studentId, ct);
        if (student is null) return new PasswordOtpResult(PasswordChangeStatus.NotFound);

        // An unverified address is applicant-supplied and must not receive security codes.
        var channel = string.IsNullOrWhiteSpace(student.Email) || student.EmailVerifiedAt is null
            ? StudentOtpChallenge.WhatsAppChannel
            : StudentOtpChallenge.EmailChannel;
        var destination = channel == StudentOtpChallenge.EmailChannel
            ? student.Email!.Trim().ToLowerInvariant()
            : student.Phone;

        var request = await _login.RequestForStudentAsync(
            student, channel, destination, StudentOtpChallenge.PurposeChange, clientIp, ct);

        if (!request.Ok || request.Token is null)
            return new PasswordOtpResult(PasswordChangeStatus.SendFailed,
                Error: request.Error ?? "تعذر إرسال الرمز الآن.");

        return new PasswordOtpResult(PasswordChangeStatus.Ok,
            request.Token, request.MaskedDestination, channel);
    }

    public async Task<PasswordChangeResult> ChangeAsync(
        int studentId,
        string? token,
        string? code,
        string? currentPassword,
        string? newPassword,
        bool modelStateValid,
        CancellationToken ct = default)
    {
        var student = await _auth.FindByIdAsync(studentId, ct);
        if (student is null) return PasswordChangeResult.Missing();

        if (string.IsNullOrWhiteSpace(token))
            return PasswordChangeResult.Invalid(string.Empty,
                "اطلب رمز التحقق أولًا قبل تغيير كلمة المرور.");

        if (!modelStateValid)
            return new PasswordChangeResult(PasswordChangeStatus.ValidationFailed);

        var verification = await _login.VerifyAsync(token, code, ct);
        if (!verification.Ok ||
            verification.Student is null ||
            verification.Student.StudentId != studentId ||
            verification.Purpose != StudentOtpChallenge.PurposeChange)
        {
            return PasswordChangeResult.Invalid(string.Empty,
                verification.Error ?? "رمز التحقق غير صالح لتغيير كلمة المرور.");
        }

        if (!StudentAuthService.VerifyPassword(student, currentPassword))
            return PasswordChangeResult.Invalid(nameof(PortalPasswordChangeViewModel.CurrentPassword),
                "كلمة المرور الحالية غير صحيحة.");

        await _auth.SetPasswordAsync(student, newPassword!, ct);
        await _audit.LogAsync($"student:{studentId}", "ChangePassword", "Student", studentId);
        await _security.NotifyAsync(student, "PasswordChanged", "تم تغيير كلمة المرور لحسابك.", ct);

        return new PasswordChangeResult(PasswordChangeStatus.Ok, student);
    }
}
