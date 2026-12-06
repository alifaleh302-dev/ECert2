using System.Security.Cryptography;
using System.Text.Json;
using ECert.Data;
using ECert.Models;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

/// <summary>The immutable set of values a guest submitted; protected between the form and review steps.</summary>
public sealed record GuestApplicationDraft(
    int CourseId,
    int BatchId,
    string FullNameArabic,
    string FullNameEnglish,
    string? Gender,
    string Phone,
    string? Email,
    int? UniversityId,
    int? CollegeId,
    int? AcademicSpecializationId,
    string? AcademicLevel,
    string? UniversityName,
    string? CollegeName,
    string? SpecializationName,
    bool WantsCertificate,
    bool IncludeAcademicDetails);

public enum GuestAccessStatus
{
    Ok,
    Invalid,
    Expired,
    ReviewStarted,
    NotEditable
}

public sealed record GuestAccessCheck(
    GuestAccessStatus Status,
    GuestApplicationAccessToken? Token,
    Application? Application)
{
    public static GuestAccessCheck Invalid => new(GuestAccessStatus.Invalid, null, null);
}

public sealed record GuestSubmitResult(Application? Application, string? AccessToken, string? Error);

public sealed record GuestMutationResult(bool Ok, string? Error);

/// <summary>
/// The guest admission flow. It validates the protected draft and creates an application whose
/// identity is explicitly unresolved: no student row is created or linked and the response never
/// reveals whether an account exists. Phone verification is optional here; staff verify identity
/// during review, and the manage flow still requires a fresh code before edits or cancellation.
/// </summary>
public class GuestApplicationService
{
    private const string DraftProtectorPurpose = "ECert.GuestApplicationDraft";

    private readonly ECertDbContext _db;
    private readonly BatchCapacityService _capacity;
    private readonly NumberSequenceService _numbers;
    private readonly AuditLogService _audit;
    private readonly GuestApplicationAccessTokenService _access;
    private readonly GuestApplicationOtpService _otp;
    private readonly EnrollmentWorkflowService _workflow;
    private readonly IStudentMessageSender _messages;
    private readonly IDataProtector _draftProtector;
    private readonly ILogger<GuestApplicationService> _logger;

    public GuestApplicationService(
        ECertDbContext db,
        BatchCapacityService capacity,
        NumberSequenceService numbers,
        AuditLogService audit,
        GuestApplicationAccessTokenService access,
        GuestApplicationOtpService otp,
        EnrollmentWorkflowService workflow,
        IStudentMessageSender messages,
        IDataProtectionProvider dataProtection,
        ILogger<GuestApplicationService> logger)
    {
        _db = db;
        _capacity = capacity;
        _numbers = numbers;
        _audit = audit;
        _access = access;
        _otp = otp;
        _workflow = workflow;
        _messages = messages;
        _draftProtector = dataProtection.CreateProtector(DraftProtectorPurpose);
        _logger = logger;
    }

    public string ProtectDraft(GuestApplicationDraft draft) =>
        _draftProtector.Protect(JsonSerializer.Serialize(draft));

    public GuestApplicationDraft? UnprotectDraft(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        try
        {
            return JsonSerializer.Deserialize<GuestApplicationDraft>(_draftProtector.Unprotect(token));
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException)
        {
            return null;
        }
    }

    public async Task<GuestSubmitResult> SubmitAsync(
        GuestApplicationDraft draft, int? verificationId, string? ip, CancellationToken ct = default)
    {
        ApplicationPhoneVerification? verification = null;
        if (verificationId.HasValue)
        {
            verification = await _otp.FindVerifiedAsync(
                verificationId.Value, draft.Phone, ApplicationPhoneVerification.PurposeSubmit, null, ct);
            if (verification is null)
                return new GuestSubmitResult(null, null, "انتهت صلاحية التحقق من رقم الهاتف. أعد إرسال الرمز.");
        }

        var batch = await _db.CourseBatches
            .Include(b => b.Course)
            .Include(b => b.Fees)
            .FirstOrDefaultAsync(b => b.BatchId == draft.BatchId, ct);
        if (batch?.Course is null || batch.Course.IsDeleted ||
            batch.Course.Status != CourseStatuses.Published)
            return new GuestSubmitResult(null, null, "الدورة غير متاحة للتسجيل حالياً.");
        if (!batch.IsAcceptingApplications)
            return new GuestSubmitResult(null, null, "التسجيل غير متاح لهذه الدفعة حالياً.");

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);

        var hasSeat = await _capacity.HasCapacityAsync(batch.BatchId, ct);
        var now = DateTime.Now;

        var application = new Application
        {
            ApplicationNumber = await _numbers.NextApplicationNumberAsync(ct),
            StudentId = null,
            IdentityStatus = ApplicationIdentityStatuses.Unresolved,
            BatchId = batch.BatchId,
            Batch = batch,
            CourseId = batch.CourseId,
            Course = batch.Course,
            Stage = hasSeat ? ApplicationStages.Submitted : ApplicationStages.Waitlisted,
            Source = ApplicationSources.Public,
            SubmittedAt = now,
            CreatedAt = now,
            WaitlistedAt = hasSeat ? null : now,
            SubmittedFullNameArabic = draft.FullNameArabic.Trim(),
            SubmittedFullNameEnglish = draft.FullNameEnglish.Trim(),
            SubmittedPhone = PhoneNumbers.Normalize(draft.Phone) ?? draft.Phone,
            SubmittedEmail = StudentDirectoryService.NormalizeEmail(draft.Email),
            SubmittedGender = draft.Gender?.Trim(),
            SubmittedUniversityName = draft.UniversityName?.Trim(),
            SubmittedCollegeName = draft.CollegeName?.Trim(),
            SubmittedSpecializationName = draft.SpecializationName?.Trim(),
            SubmittedAcademicLevel = draft.AcademicLevel?.Trim(),
            ReusedExistingStudent = false
        };

        AddFees(application, batch, draft.WantsCertificate, now);

        _db.Applications.Add(application);
        await _db.SaveChangesAsync(ct);

        if (verification is not null)
        {
            verification.ApplicationId = application.ApplicationId;
            await _db.SaveChangesAsync(ct);
        }

        var rawToken = await _access.IssueAsync(application.ApplicationId, ct);

        await _audit.LogAsync("guest", "GuestSubmit", "Application", application.ApplicationId, null,
            $"Identity unresolved; batch {batch.BatchCode}; phone {(verification is null ? "unverified" : "verified")} {now:yyyy-MM-dd HH:mm}", ip);

        await transaction.CommitAsync(ct);

        if (verification is not null)
        {
            await TryNotifyAsync(application, batch,
                $"تم استلام طلبك {application.ApplicationNumber} للدفعة {batch.BatchCode}. " +
                "طلبك قيد المراجعة، وسيتم التحقق من هويتك قبل القبول.", ct);
        }

        return new GuestSubmitResult(application, rawToken, null);
    }

    public async Task<GuestAccessCheck> CheckAccessAsync(string? rawToken, CancellationToken ct = default)
    {
        var token = await _access.FindAnyAsync(rawToken, ct);
        if (token is null) return GuestAccessCheck.Invalid;

        var now = DateTime.Now;
        if (!token.IsActive(now)) return new GuestAccessCheck(GuestAccessStatus.Expired, token, token.Application);

        var application = token.Application;
        if (application is null) return GuestAccessCheck.Invalid;

        if (application.Stage is ApplicationStages.Submitted or ApplicationStages.CorrectionRequested
            or ApplicationStages.Waitlisted)
            return new GuestAccessCheck(GuestAccessStatus.Ok, token, application);

        return application.Stage is ApplicationStages.UnderReview or ApplicationStages.Approved
            or ApplicationStages.Enrolled or ApplicationStages.Rejected or ApplicationStages.Withdrawn
            or ApplicationStages.Expired or ApplicationStages.Cancelled
            ? new GuestAccessCheck(GuestAccessStatus.ReviewStarted, token, application)
            : new GuestAccessCheck(GuestAccessStatus.NotEditable, token, application);
    }

    public async Task<GuestMutationResult> UpdateAsync(
        GuestAccessCheck access, GuestApplicationDraft draft, int verificationId, string? ip,
        CancellationToken ct = default)
    {
        if (access.Status != GuestAccessStatus.Ok || access.Application is null)
            return new GuestMutationResult(false, "لم يعد بالإمكان تعديل الطلب.");

        var application = access.Application;
        var verification = await _otp.FindVerifiedAsync(
            verificationId, application.SubmittedPhone ?? string.Empty,
            ApplicationPhoneVerification.PurposeManage, application.ApplicationId, ct);
        if (verification is null)
            return new GuestMutationResult(false, "انتهت صلاحية التحقق من رقم الهاتف. أعد إرسال الرمز.");

        if (!string.Equals(PhoneNumbers.Normalize(draft.Phone), application.SubmittedPhone, StringComparison.Ordinal))
            return new GuestMutationResult(false, "لا يمكن تغيير رقم الهاتف من رابط التعديل. ألغِ الطلب وقدّم طلباً جديداً إن لزم.");

        var oldValues = Snapshot(application);

        application.SubmittedFullNameArabic = draft.FullNameArabic.Trim();
        application.SubmittedFullNameEnglish = draft.FullNameEnglish.Trim();
        application.SubmittedEmail = StudentDirectoryService.NormalizeEmail(draft.Email);
        application.SubmittedGender = draft.Gender?.Trim();
        application.SubmittedUniversityName = draft.UniversityName?.Trim();
        application.SubmittedCollegeName = draft.CollegeName?.Trim();
        application.SubmittedSpecializationName = draft.SpecializationName?.Trim();
        application.SubmittedAcademicLevel = draft.AcademicLevel?.Trim();
        application.SubmittedDataUpdatedAt = DateTime.Now;

        if (application.Stage == ApplicationStages.CorrectionRequested)
            application.Stage = ApplicationStages.Submitted;

        await ApplyCertificateChoiceAsync(application, draft.WantsCertificate, ct);
        await _db.SaveChangesAsync(ct);

        await _audit.LogAsync("guest", "GuestEdit", "Application", application.ApplicationId,
            oldValues, Snapshot(application), ip);
        await _access.TouchAsync(access.Token!, ct);

        return new GuestMutationResult(true, null);
    }

    public async Task<GuestMutationResult> CancelAsync(
        GuestAccessCheck access, int verificationId, string? reason, string? ip,
        CancellationToken ct = default)
    {
        if (access.Status != GuestAccessStatus.Ok || access.Application is null)
            return new GuestMutationResult(false, "لم يعد بالإمكان إلغاء الطلب.");

        var application = access.Application;
        var verification = await _otp.FindVerifiedAsync(
            verificationId, application.SubmittedPhone ?? string.Empty,
            ApplicationPhoneVerification.PurposeManage, application.ApplicationId, ct);
        if (verification is null)
            return new GuestMutationResult(false, "انتهت صلاحية التحقق من رقم الهاتف. أعد إرسال الرمز.");

        try
        {
            await _workflow.CancelAsync(application.ApplicationId, "guest", reason?.Trim(), ct);
        }
        catch (InvalidOperationException ex)
        {
            return new GuestMutationResult(false, ex.Message);
        }

        await _access.RevokeForApplicationAsync(application.ApplicationId, "guest cancelled", ct);
        await _audit.LogAsync("guest", "GuestCancel", "Application", application.ApplicationId,
            null, $"Reason: {reason ?? "-"}", ip);

        return new GuestMutationResult(true, null);
    }

    /// <summary>Maps an application's submitted snapshot back to the draft used by the review/edit form.</summary>
    public static GuestApplicationDraft DraftFrom(Application application) =>
        new(
            application.CourseId,
            application.BatchId,
            application.SubmittedFullNameArabic ?? string.Empty,
            application.SubmittedFullNameEnglish ?? string.Empty,
            application.SubmittedGender,
            application.SubmittedPhone ?? string.Empty,
            application.SubmittedEmail,
            null,
            null,
            null,
            application.SubmittedAcademicLevel,
            application.SubmittedUniversityName,
            application.SubmittedCollegeName,
            application.SubmittedSpecializationName,
            application.Fees.Any(f => f.IsOptional && f.IsSelected &&
                                      CourseFeeTypes.IsCertificate(f.FeeType)),
            !string.IsNullOrWhiteSpace(application.SubmittedUniversityName) ||
            !string.IsNullOrWhiteSpace(application.SubmittedCollegeName) ||
            !string.IsNullOrWhiteSpace(application.SubmittedSpecializationName) ||
            !string.IsNullOrWhiteSpace(application.SubmittedAcademicLevel));

    private static void AddFees(Application application, CourseBatch batch, bool certificateSelected, DateTime now)
    {
        foreach (var fee in batch.Fees.Where(f => f.IsActive))
        {
            application.Fees.Add(new ApplicationFee
            {
                CourseFeeId = fee.CourseFeeId,
                Name = fee.Name,
                FeeType = fee.FeeType,
                Description = fee.Description,
                Amount = fee.Amount,
                IsOptional = fee.IsOptional,
                IsSelected = !fee.IsOptional ||
                             (CourseFeeTypes.IsCertificate(fee.FeeType) && certificateSelected),
                CreatedAt = now
            });
        }
    }

    private async Task ApplyCertificateChoiceAsync(Application application, bool certificateSelected, CancellationToken ct)
    {
        var fees = await _db.ApplicationFees
            .Where(f => f.ApplicationId == application.ApplicationId && f.IsOptional)
            .ToListAsync(ct);

        foreach (var fee in fees)
        {
            if (CourseFeeTypes.IsCertificate(fee.FeeType))
                fee.IsSelected = certificateSelected;
        }
    }

    private async Task TryNotifyAsync(Application application, CourseBatch batch, string message, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(application.SubmittedPhone)) return;
        try
        {
            await _messages.SendTextAsync(application.SubmittedPhone, message, "WhatsApp", ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Guest confirmation message failed for application {ApplicationId}",
                application.ApplicationId);
        }
    }

    private static string Snapshot(Application application) =>
        JsonSerializer.Serialize(new
        {
            application.SubmittedFullNameArabic,
            application.SubmittedFullNameEnglish,
            application.SubmittedPhone,
            application.SubmittedEmail,
            application.SubmittedGender,
            application.SubmittedUniversityName,
            application.SubmittedCollegeName,
            application.SubmittedSpecializationName,
            application.SubmittedAcademicLevel,
            application.Stage
        });
}
