using ECert.Data;
using ECert.Models;
using ECert.Models.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

public sealed record SignupStartResult(
    bool Ok,
    string Token,
    string MaskedPhone,
    string? Error,
    int RetryAfterSeconds = 0);

/// <summary>What the verified number maps to. <see cref="Exists"/> means a real account already owns it.</summary>
public enum SignupMode
{
    Create,
    Complete,
    Exists
}

public sealed record SignupVerificationResult(
    bool Ok,
    SignupMode Mode,
    int VerificationId,
    string Phone,
    string MaskedPhone,
    int? StudentId,
    string? Error);

public sealed record SignupDetails(
    string FullNameArabic,
    string FullNameEnglish,
    string? Gender,
    int? UniversityId,
    int? CollegeId,
    int? AcademicSpecializationId,
    string? AcademicLevel,
    string? Email);

public sealed record SignupCompleteResult(
    bool Ok, int? StudentId, int LinkedApplications, int LinkedEnrollments, string? Error);

/// <summary>
/// Self-service account creation. The verified phone is the identity key: an account that already
/// has a password is reported back to its owner, an account that has none is completed in place,
/// and a new number creates a student and adopts every application that was submitted with it.
/// </summary>
public sealed class PortalSignupService
{
    private readonly ECertDbContext _db;
    private readonly GuestApplicationOtpService _otp;
    private readonly StudentPortalService _students;
    private readonly StudentDirectoryService _directory;
    private readonly StudentAuthService _auth;
    private readonly AuditLogService _audit;
    private readonly ILogger<PortalSignupService> _logger;

    public PortalSignupService(
        ECertDbContext db,
        GuestApplicationOtpService otp,
        StudentPortalService students,
        StudentDirectoryService directory,
        StudentAuthService auth,
        AuditLogService audit,
        ILogger<PortalSignupService> logger)
    {
        _db = db;
        _otp = otp;
        _students = students;
        _directory = directory;
        _auth = auth;
        _audit = audit;
        _logger = logger;
    }

    public async Task<SignupStartResult> StartAsync(string? phone, string? clientAddress, CancellationToken ct = default)
    {
        var key = PhoneNumbers.Normalize(phone);
        if (key is null)
            return new SignupStartResult(false, string.Empty, string.Empty,
                "أدخل رقم واتساب صحيحًا، مثل 7xxxxxxxx.");

        var ticket = await _otp.IssueAsync(key, ApplicationPhoneVerification.PurposeSignup, null, clientAddress, ct);
        return ticket.Sent
            ? new SignupStartResult(true, ticket.Token, ticket.MaskedDestination, null)
            : new SignupStartResult(false, string.Empty, ticket.MaskedDestination, ticket.Error,
                RetryAfterSeconds: ticket.RetryAfterSeconds);
    }

    public async Task<SignupVerificationResult> VerifyAsync(string? token, string? code, CancellationToken ct = default)
    {
        var verification = await _otp.VerifyAsync(token, code, ct);
        if (!verification.Ok || verification.VerificationId is null || verification.Destination is null)
            return new SignupVerificationResult(false, SignupMode.Create, 0, string.Empty, string.Empty, null,
                verification.Error ?? "الرمز غير صحيح أو انتهت صلاحيته.");

        if (verification.Purpose != ApplicationPhoneVerification.PurposeSignup)
            return new SignupVerificationResult(false, SignupMode.Create, 0, string.Empty, string.Empty, null,
                "الرمز غير صحيح أو انتهت صلاحيته.");

        var phone = verification.Destination;
        var masked = GuestApplicationOtpService.Mask(phone);
        var student = await _students.FindByPhoneAsync(phone, ct);

        if (student is null)
            return new SignupVerificationResult(true, SignupMode.Create, verification.VerificationId.Value,
                phone, masked, null, null);

        if (!string.IsNullOrWhiteSpace(student.PasswordHash))
            return new SignupVerificationResult(true, SignupMode.Exists, verification.VerificationId.Value,
                phone, masked, student.StudentId, null);

        return new SignupVerificationResult(true, SignupMode.Complete, verification.VerificationId.Value,
            phone, masked, student.StudentId, null);
    }

    public Task<Student?> FindStudentByPhoneAsync(string phone, CancellationToken ct = default) =>
        _students.FindByPhoneAsync(phone, ct);

    public async Task<PortalSignupDetailsViewModel> PrefillAsync(int? studentId, CancellationToken ct = default)
    {
        var model = new PortalSignupDetailsViewModel();
        if (studentId is { } id)
        {
            var student = await _students.FindStudentAsync(id, ct);
            if (student is not null)
            {
                model.FullNameArabic = student.FullNameArabic ?? string.Empty;
                model.FullNameEnglish = student.FullNameEnglish ?? string.Empty;
                model.Gender = student.Gender;
                model.UniversityId = student.UniversityId;
                model.CollegeId = student.CollegeId;
                model.AcademicSpecializationId = student.AcademicSpecializationId;
                model.AcademicLevel = student.AcademicLevel;
                model.Email = student.Email;
            }
        }

        await FillListsAsync(model, ct);
        return model;
    }

    public async Task FillListsAsync(PortalSignupDetailsViewModel model, CancellationToken ct = default)
    {
        model.Universities = await _db.Universities.AsNoTracking()
            .Where(u => u.IsActive)
            .OrderBy(u => u.UniversityName)
            .Select(u => new AcademicOption(u.UniversityId, u.UniversityName))
            .ToListAsync(ct);
        model.Colleges = await _db.Colleges.AsNoTracking()
            .Where(c => c.IsActive)
            .OrderBy(c => c.CollegeName)
            .Select(c => new AcademicOption(c.CollegeId, c.CollegeName, c.UniversityId))
            .ToListAsync(ct);
        model.Specializations = await _db.AcademicSpecializations.AsNoTracking()
            .Where(s => s.IsActive)
            .OrderBy(s => s.SpecializationName)
            .Select(s => new AcademicOption(s.AcademicSpecializationId, s.SpecializationName, s.CollegeId))
            .ToListAsync(ct);
        model.Levels = await _db.AcademicLevelOptions.AsNoTracking()
            .Where(l => l.IsActive)
            .OrderBy(l => l.SortOrder)
            .ThenBy(l => l.LevelName)
            .Select(l => new AcademicOption(l.AcademicLevelOptionId, l.LevelName, l.AcademicSpecializationId))
            .ToListAsync(ct);
    }

    /// <summary>Checks the chosen academic chain belongs together and the level is offered.</summary>
    public async Task<string?> ValidateDetailsAsync(SignupDetails details, CancellationToken ct = default)
    {
        var catalogReady = await _db.Universities.AnyAsync(u => u.IsActive, ct)
            && await _db.Colleges.AnyAsync(c => c.IsActive, ct)
            && await _db.AcademicSpecializations.AnyAsync(s => s.IsActive, ct)
            && await _db.AcademicLevelOptions.AnyAsync(l => l.IsActive, ct);

        var missing = details.UniversityId is null || details.CollegeId is null ||
            details.AcademicSpecializationId is null || string.IsNullOrWhiteSpace(details.AcademicLevel);

        // A centre that never defined a catalog cannot ask the student to pick from it.
        if (missing) return catalogReady
            ? "أكمل بيانات الجامعة: الجامعة والكلية والتخصص والمستوى الدراسي."
            : null;

        var college = await _db.Colleges.AsNoTracking()
            .FirstOrDefaultAsync(c => c.CollegeId == details.CollegeId && c.IsActive, ct);
        if (college is null || college.UniversityId != details.UniversityId)
            return "الكلية المختارة لا تتبع الجامعة المختارة.";

        var specialization = await _db.AcademicSpecializations.AsNoTracking()
            .FirstOrDefaultAsync(s => s.AcademicSpecializationId == details.AcademicSpecializationId && s.IsActive, ct);
        if (specialization is null || specialization.CollegeId != details.CollegeId)
            return "التخصص المختار لا يتبع الكلية المختارة.";

        var level = await _db.AcademicLevelOptions.AsNoTracking()
            .AnyAsync(l => l.IsActive && l.LevelName == details.AcademicLevel, ct);
        return level ? null : "اختر المستوى الدراسي من القائمة.";
    }

    /// <summary>Creates or completes the account, then adopts every record that carries this phone.</summary>
    public async Task<SignupCompleteResult> CompleteAsync(
        int verificationId, string phone, SignupDetails details, string password, CancellationToken ct = default)
    {
        var verification = await _otp.FindVerifiedAsync(
            verificationId, phone, ApplicationPhoneVerification.PurposeSignup, null, ct);
        if (verification is null)
            return new SignupCompleteResult(false, null, 0, 0, "انتهت صلاحية التحقق من الرقم. أعد التسجيل من البداية.");

        var existing = await _students.FindByPhoneAsync(phone, ct);
        if (existing is not null && !string.IsNullOrWhiteSpace(existing.PasswordHash))
            return new SignupCompleteResult(false, existing.StudentId, 0, 0,
                "هذا الرقم لديه حساب بالفعل. سجّل الدخول بكلمة المرور.");

        var student = await _directory.FindOrCreateAsync(new StudentProfile
        {
            FullNameArabic = details.FullNameArabic.Trim(),
            FullNameEnglish = details.FullNameEnglish.Trim(),
            Gender = details.Gender,
            Phone = phone,
            Email = details.Email,
            UniversityId = details.UniversityId,
            CollegeId = details.CollegeId,
            AcademicSpecializationId = details.AcademicSpecializationId,
            AcademicLevel = details.AcademicLevel
        }, ct);

        await SaveProfileAsync(student.StudentId, details, ct);
        await _auth.SetPasswordAsync(student, password, ct);

        var linked = await LinkOwnedRecordsAsync(student, ct);
        await _audit.LogAsync(student.FullNameArabic ?? phone, "StudentSelfSignup", "Student", student.StudentId,
            null, $"phone={phone}; linkedApplications={linked.Applications}; linkedEnrollments={linked.Enrollments}");

        return new SignupCompleteResult(true, student.StudentId, linked.Applications, linked.Enrollments, null);
    }

    /// <summary>
    /// Writes the signup values onto the student. Signup data is authoritative; only a verified email
    /// and an existing password survive, because they belong to an earlier proof of ownership.
    /// </summary>
    public async Task SaveProfileAsync(int studentId, SignupDetails details, CancellationToken ct = default)
    {
        var student = await _db.Students.FirstOrDefaultAsync(s => s.StudentId == studentId, ct);
        if (student is null) return;

        var arabic = details.FullNameArabic.Trim();
        var english = details.FullNameEnglish.Trim();
        student.FullNameArabic = arabic;
        student.FullName = arabic;
        student.FullNameEnglish = english;
        if (!string.IsNullOrWhiteSpace(details.Gender)) student.Gender = details.Gender;

        student.UniversityId = details.UniversityId;
        student.CollegeId = details.CollegeId;
        student.AcademicSpecializationId = details.AcademicSpecializationId;
        student.AcademicLevel = details.AcademicLevel;

        student.UniversityNameSnapshot = await _db.Universities.AsNoTracking()
            .Where(u => u.UniversityId == details.UniversityId).Select(u => u.UniversityName)
            .FirstOrDefaultAsync(ct);
        student.CollegeNameSnapshot = await _db.Colleges.AsNoTracking()
            .Where(c => c.CollegeId == details.CollegeId).Select(c => c.CollegeName)
            .FirstOrDefaultAsync(ct);
        student.SpecializationNameSnapshot = await _db.AcademicSpecializations.AsNoTracking()
            .Where(s => s.AcademicSpecializationId == details.AcademicSpecializationId)
            .Select(s => s.SpecializationName).FirstOrDefaultAsync(ct);

        var email = StudentDirectoryService.NormalizeEmail(details.Email);
        if (email is not null && student.EmailVerifiedAt is null &&
            !string.Equals(student.Email?.Trim().ToLowerInvariant(), email, StringComparison.Ordinal))
        {
            if (await _students.IsEmailAvailableAsync(student.StudentId, email, ct))
            {
                student.Email = email;
                student.EmailVerifiedAt = null;
            }
        }

        student.PhoneVerifiedAt ??= DateTime.Now;
        student.UpdatedAt = DateTime.Now;
        await _db.SaveChangesAsync(ct);
    }

    private async Task<(int Applications, int Enrollments)> LinkOwnedRecordsAsync(
        Student student, CancellationToken ct)
    {
        var now = DateTime.Now;
        var candidates = await _db.Applications
            .Where(a => a.StudentId == null && a.SubmittedPhone != null)
            .Select(a => new { a.ApplicationId, a.SubmittedPhone, a.EnrollmentId })
            .ToListAsync(ct);

        var linkedApplications = 0;
        var linkedEnrollments = 0;

        foreach (var candidate in candidates)
        {
            if (!string.Equals(PhoneNumbers.Normalize(candidate.SubmittedPhone), student.Phone,
                    StringComparison.Ordinal))
                continue;

            var application = await _db.Applications
                .FirstOrDefaultAsync(a => a.ApplicationId == candidate.ApplicationId, ct);
            if (application is null || application.StudentId is not null) continue;

            application.StudentId = student.StudentId;
            application.IdentityStatus = ApplicationIdentityStatuses.Linked;
            application.IdentityResolvedAt = now;
            application.IdentityResolvedBy = "self:signup";
            application.ReusedExistingStudent = true;
            linkedApplications++;

            if (candidate.EnrollmentId is { } registrationId)
            {
                var registration = await _db.Registrations
                    .FirstOrDefaultAsync(r => r.RegistrationId == registrationId, ct);
                if (registration is not null && registration.StudentId is null)
                {
                    registration.StudentId = student.StudentId;
                    linkedEnrollments++;
                }
            }

            await _audit.LogAsync(student.FullNameArabic ?? student.Phone, "IdentityLinkSelf", "Application",
                application.ApplicationId, null, $"studentId={student.StudentId}; source=self:signup");
        }

        if (linkedApplications > 0) await _db.SaveChangesAsync(ct);
        _logger.LogInformation("Signup for student {StudentId} linked {Applications} applications and {Enrollments} enrollments.",
            student.StudentId, linkedApplications, linkedEnrollments);
        return (linkedApplications, linkedEnrollments);
    }
}
