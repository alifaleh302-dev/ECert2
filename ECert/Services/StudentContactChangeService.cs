using ECert.Data;
using ECert.Models;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

public enum ContactChangeStatus
{
    Ok,
    ValidationFailed,
    SendFailed,
    NotFound
}

/// <summary>
/// Outcome of a contact-change step. <see cref="Field"/> is the view-model property an error belongs
/// to, <see cref="PendingValue"/> is the value the controller must keep until the code is verified.
/// </summary>
public sealed record ContactChangeResult(
    ContactChangeStatus Status,
    string? Field = null,
    string? Error = null,
    string? Token = null,
    string? MaskedDestination = null,
    string? PendingValue = null,
    string? Channel = null)
{
    public static ContactChangeResult Missing() => new(ContactChangeStatus.NotFound);
    public static ContactChangeResult Invalid(string field, string error) =>
        new(ContactChangeStatus.ValidationFailed, Field: field, Error: error);
    public static ContactChangeResult SendFailure(string error) =>
        new(ContactChangeStatus.SendFailed, Error: error);
    public static ContactChangeResult Success(
        string? token = null, string? maskedDestination = null, string? pendingValue = null, string? channel = null) =>
        new(ContactChangeStatus.Ok, Token: token, MaskedDestination: maskedDestination,
            PendingValue: pendingValue, Channel: channel);
}

/// <summary>
/// Orchestrates the email and WhatsApp change flows: normalisation, uniqueness, OTP purpose and
/// destination checks, the persisted change request, audit logging and the security notice.
/// The controller supplies the student id and client address and turns the result into TempData.
/// </summary>
public class StudentContactChangeService
{
    private readonly ECertDbContext _db;
    private readonly StudentPortalService _portal;
    private readonly StudentLoginService _login;
    private readonly StudentOtpService _otp;
    private readonly AuditLogService _audit;
    private readonly StudentSecurityNotificationService _security;

    public StudentContactChangeService(
        ECertDbContext db,
        StudentPortalService portal,
        StudentLoginService login,
        StudentOtpService otp,
        AuditLogService audit,
        StudentSecurityNotificationService security)
    {
        _db = db;
        _portal = portal;
        _login = login;
        _otp = otp;
        _audit = audit;
        _security = security;
    }

    public async Task<ContactChangeResult> RequestEmailOtpAsync(
        int studentId, string? email, string? clientIp, CancellationToken ct = default)
    {
        var student = await _portal.FindStudentAsync(studentId, ct);
        var profile = await _portal.GetProfileAsync(studentId, ct);
        if (student is null || profile is null) return ContactChangeResult.Missing();

        var normalized = StudentDirectoryService.NormalizeEmail(email);
        if (string.IsNullOrWhiteSpace(normalized))
            return ContactChangeResult.Invalid("Email", "صيغة البريد الإلكتروني غير صحيحة.");

        if (!await _portal.IsEmailAvailableAsync(studentId, normalized, ct))
            return ContactChangeResult.Invalid("Email", "هذا البريد مستخدم لحساب طالب آخر.");

        var request = await _login.RequestForStudentAsync(
            student, StudentOtpChallenge.EmailChannel, normalized,
            StudentOtpChallenge.PurposeEmailVerify, clientIp, ct);

        if (!request.Ok || request.Token is null)
            return ContactChangeResult.SendFailure(request.Error ?? "تعذر إرسال الرمز الآن.");

        await _audit.LogAsync($"student:{studentId}", "RequestEmailChange", "Student", studentId,
            profile.Email, normalized, clientIp);

        return ContactChangeResult.Success(request.Token, request.MaskedDestination, normalized,
            StudentOtpChallenge.EmailChannel);
    }

    public async Task<ContactChangeResult> VerifyEmailOtpAsync(
        int studentId, string? token, string? code, string? pendingEmail, string? clientIp,
        CancellationToken ct = default)
    {
        var student = await _portal.FindStudentAsync(studentId, ct);
        var profile = await _portal.GetProfileAsync(studentId, ct);
        if (student is null || profile is null) return ContactChangeResult.Missing();

        if (string.IsNullOrWhiteSpace(pendingEmail))
            return ContactChangeResult.Invalid("Code", "اطلب رمز التحقق للبريد الجديد أولًا.");

        var described = await _otp.DescribeAsync(token, ct);
        if (described is null ||
            described.Value.Student.StudentId != studentId ||
            described.Value.Channel != StudentOtpChallenge.EmailChannel ||
            described.Value.Purpose != StudentOtpChallenge.PurposeEmailVerify ||
            !string.Equals(described.Value.Destination, pendingEmail, StringComparison.Ordinal))
        {
            return ContactChangeResult.Invalid("Code", "رمز التحقق غير صالح أو لا يخص هذا البريد.");
        }

        var verification = await _login.VerifyAsync(token, code, ct);
        if (!verification.Ok ||
            verification.Student is null ||
            verification.Student.StudentId != studentId ||
            verification.Purpose != StudentOtpChallenge.PurposeEmailVerify)
        {
            return ContactChangeResult.Invalid("Code",
                verification.Error ?? "رمز التحقق غير صالح للبريد الجديد.");
        }

        var error = await _portal.ConfirmEmailAsync(studentId, pendingEmail, ct);
        if (error is not null) return ContactChangeResult.Invalid("Code", error);

        await _audit.LogAsync($"student:{studentId}", "ConfirmEmailChange", "Student", studentId,
            profile.Email, pendingEmail, clientIp);
        var confirmed = await _portal.FindStudentAsync(studentId, ct) ?? student;
        await _security.NotifyAsync(confirmed, "EmailChanged",
            $"تم تغيير البريد الإلكتروني لحسابك إلى {pendingEmail}.", ct);

        return ContactChangeResult.Success();
    }

    public async Task<ContactChangeResult> RequestPhoneOtpAsync(
        int studentId, string? newPhone, string? clientIp, CancellationToken ct = default)
    {
        var student = await _portal.FindStudentAsync(studentId, ct);
        if (student is null) return ContactChangeResult.Missing();

        var normalized = PhoneNumbers.Normalize(newPhone);
        if (normalized is null)
            return ContactChangeResult.Invalid("NewPhone", "رقم الواتساب غير صالح.");

        if (!await _portal.IsPhoneAvailableAsync(studentId, normalized, ct))
            return ContactChangeResult.Invalid("NewPhone", "هذا الرقم مستخدم لحساب طالب آخر.");

        // The code goes to the current number, so only its holder can move it to a new one.
        var request = await _login.RequestForStudentAsync(
            student, StudentOtpChallenge.WhatsAppChannel, student.Phone,
            StudentOtpChallenge.PurposePhoneChange, clientIp, ct);

        if (!request.Ok || request.Token is null)
            return ContactChangeResult.SendFailure(request.Error ?? "تعذر إرسال الرمز الآن.");

        await _audit.LogAsync($"student:{studentId}", "RequestPhoneChange", "Student", studentId,
            student.Phone, normalized, clientIp);

        return ContactChangeResult.Success(request.Token, request.MaskedDestination, normalized,
            StudentOtpChallenge.WhatsAppChannel);
    }

    public async Task<ContactChangeResult> VerifyPhoneOtpAsync(
        int studentId, string? token, string? code, string? pendingPhone, string? clientIp,
        CancellationToken ct = default)
    {
        var student = await _portal.FindStudentAsync(studentId, ct);
        if (student is null) return ContactChangeResult.Missing();

        if (string.IsNullOrWhiteSpace(pendingPhone))
            return ContactChangeResult.Invalid("Code", "اطلب رمز التحقق لتغيير الرقم أولًا.");

        var described = await _otp.DescribeAsync(token, ct);
        if (described is null ||
            described.Value.Student.StudentId != studentId ||
            described.Value.Channel != StudentOtpChallenge.WhatsAppChannel ||
            described.Value.Purpose != StudentOtpChallenge.PurposePhoneChange ||
            !string.Equals(described.Value.Destination, student.Phone, StringComparison.Ordinal))
        {
            return ContactChangeResult.Invalid("Code", "رمز التحقق غير صالح أو لا يخص رقمك الحالي.");
        }

        var verification = await _login.VerifyAsync(token, code, ct);
        if (!verification.Ok ||
            verification.Student is null ||
            verification.Student.StudentId != studentId ||
            verification.Purpose != StudentOtpChallenge.PurposePhoneChange)
        {
            return ContactChangeResult.Invalid("Code",
                verification.Error ?? "رمز التحقق غير صالح لتغيير الرقم.");
        }

        var error = await _portal.UpdatePhoneAsync(studentId, pendingPhone, ct);
        if (error is not null) return ContactChangeResult.Invalid("Code", error);

        await _audit.LogAsync($"student:{studentId}", "ConfirmPhoneChange", "Student", studentId,
            student.Phone, pendingPhone, clientIp);
        var confirmed = await _portal.FindStudentAsync(studentId, ct) ?? student;
        await _security.NotifyAsync(confirmed, "PhoneChanged",
            $"تم تغيير رقم الواتساب لحسابك إلى {pendingPhone}.", ct);

        return ContactChangeResult.Success();
    }

    public async Task<ContactChangeResult> RequestPhoneAdminApprovalAsync(
        int studentId, string? newPhone, string? clientIp, CancellationToken ct = default)
    {
        var student = await _portal.FindStudentAsync(studentId, ct);
        if (student is null) return ContactChangeResult.Missing();

        var normalized = PhoneNumbers.Normalize(newPhone);
        if (normalized is null)
            return ContactChangeResult.Invalid("NewPhone", "رقم الواتساب غير صالح.");

        if (!await _portal.IsPhoneAvailableAsync(studentId, normalized, ct))
            return ContactChangeResult.Invalid("NewPhone", "هذا الرقم مستخدم لحساب طالب آخر.");

        var pending = await _db.StudentProfileChangeRequests.AnyAsync(r =>
            r.StudentId == studentId &&
            r.Status == StudentProfileChangeRequestStatuses.Pending &&
            r.Kind == StudentProfileChangeRequestKinds.Phone, ct);
        if (pending)
            return ContactChangeResult.Invalid("NewPhone", "لديك طلب تغيير رقم قيد المراجعة بالفعل.");

        _db.StudentProfileChangeRequests.Add(new StudentProfileChangeRequest
        {
            StudentId = studentId,
            Kind = StudentProfileChangeRequestKinds.Phone,
            RequestedPhone = normalized,
            Status = StudentProfileChangeRequestStatuses.Pending
        });
        await _db.SaveChangesAsync(ct);

        await _audit.LogAsync($"student:{studentId}", "RequestPhoneChangeApproval", "Student", studentId,
            student.Phone, normalized, clientIp);

        return ContactChangeResult.Success();
    }
}
