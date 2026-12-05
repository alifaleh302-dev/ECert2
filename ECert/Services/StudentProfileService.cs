using ECert.Data;
using ECert.Models;
using ECert.Models.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

/// <summary>Values peeked from TempData for the profile sections, supplied by the controller.</summary>
public sealed record PortalProfilePendingState(
    string? EmailPending = null,
    string? EmailToken = null,
    string? EmailMaskedDestination = null,
    string? EmailChannelLabel = null,
    string? PhonePending = null,
    string? PhoneToken = null,
    string? PhoneMaskedDestination = null,
    string? PhoneChannelLabel = null,
    string? PasswordToken = null,
    string? PasswordMaskedDestination = null,
    string? PasswordChannelLabel = null);

/// <summary>Every view model the profile sections need, ready for the controller to place in ViewData.</summary>
public sealed record PortalProfileViewData(
    PortalProfileEditViewModel Edit,
    PortalEmailVerificationViewModel EmailVerification,
    PortalPhoneChangeViewModel PhoneChange,
    PortalEmailViewModel EmailModel,
    PortalPasswordOtpViewModel PasswordOtp,
    PortalPasswordChangeViewModel PasswordModel);

public sealed record ProfileValidationError(string Field, string Message);

public enum ProfileUpdateStatus
{
    Updated,
    ValidationFailed,
    NotFound
}

public sealed record ProfileUpdateResult(
    ProfileUpdateStatus Status,
    bool NameChangeRequested = false,
    IReadOnlyList<ProfileValidationError>? Errors = null)
{
    public static ProfileUpdateResult Missing() => new(ProfileUpdateStatus.NotFound);
    public static ProfileUpdateResult Invalid(IReadOnlyList<ProfileValidationError> errors) =>
        new(ProfileUpdateStatus.ValidationFailed, Errors: errors);
    public static ProfileUpdateResult Updated(bool nameChangeRequested) =>
        new(ProfileUpdateStatus.Updated, nameChangeRequested);
}

/// <summary>
/// Owns the profile section's reads and the update command. The controller only binds the model,
/// renders the returned view models and turns the result into TempData and redirects.
/// </summary>
public class StudentProfileService
{
    private readonly ECertDbContext _db;
    private readonly AuditLogService _audit;

    public StudentProfileService(ECertDbContext db, AuditLogService audit)
    {
        _db = db;
        _audit = audit;
    }

    public async Task<PortalProfileViewData> BuildViewDataAsync(
        Student student,
        PortalProfile profile,
        PortalProfilePendingState pending,
        PortalProfileEditViewModel? edit = null,
        PortalPasswordChangeViewModel? passwordModel = null,
        CancellationToken ct = default)
    {
        var hasValidCertificate = await HasValidCertificateAsync(student.StudentId, ct);
        var pendingKinds = await _db.StudentProfileChangeRequests.AsNoTracking()
            .Where(r => r.StudentId == student.StudentId &&
                        r.Status == StudentProfileChangeRequestStatuses.Pending)
            .Select(r => r.Kind)
            .ToListAsync(ct);

        edit ??= new PortalProfileEditViewModel
        {
            FullNameArabic = student.FullNameArabic ?? student.FullName,
            FullNameEnglish = student.FullNameEnglish ?? string.Empty,
            Gender = student.Gender,
            UniversityId = student.UniversityId,
            CollegeId = student.CollegeId,
            AcademicSpecializationId = student.AcademicSpecializationId,
            AcademicLevel = student.AcademicLevel
        };

        edit.HasValidCertificate = hasValidCertificate;
        edit.HasPendingNameRequest = pendingKinds.Contains(StudentProfileChangeRequestKinds.Name);
        edit.HasPendingPhoneRequest = pendingKinds.Contains(StudentProfileChangeRequestKinds.Phone);
        edit.NameEditAllowed = !hasValidCertificate ||
            string.IsNullOrWhiteSpace(student.FullNameArabic) ||
            string.IsNullOrWhiteSpace(student.FullNameEnglish);
        edit.NameEditRequiresApproval = !edit.NameEditAllowed;

        edit.Universities = await _db.Universities.AsNoTracking()
            .Where(u => u.IsActive)
            .OrderBy(u => u.UniversityName)
            .Select(u => new AcademicOption(u.UniversityId, u.UniversityName))
            .ToListAsync(ct);
        edit.Colleges = await _db.Colleges.AsNoTracking()
            .Where(c => c.IsActive)
            .OrderBy(c => c.CollegeName)
            .Select(c => new AcademicOption(c.CollegeId, c.CollegeName, c.UniversityId))
            .ToListAsync(ct);
        edit.Specializations = await _db.AcademicSpecializations.AsNoTracking()
            .Where(s => s.IsActive)
            .OrderBy(s => s.SpecializationName)
            .Select(s => new AcademicOption(s.AcademicSpecializationId, s.SpecializationName, s.CollegeId))
            .ToListAsync(ct);
        edit.Levels = await _db.AcademicLevelOptions.AsNoTracking()
            .Where(l => l.IsActive)
            .OrderBy(l => l.SortOrder)
            .ThenBy(l => l.LevelName)
            .Select(l => new AcademicOption(
                l.AcademicLevelOptionId, l.LevelName, l.AcademicSpecializationId))
            .ToListAsync(ct);

        return new PortalProfileViewData(
            edit,
            new PortalEmailVerificationViewModel
            {
                IsVerified = profile.EmailVerified,
                PendingEmail = pending.EmailPending,
                Token = pending.EmailToken,
                MaskedDestination = pending.EmailMaskedDestination,
                ChannelLabel = pending.EmailChannelLabel
            },
            new PortalPhoneChangeViewModel
            {
                NewPhone = pending.PhonePending,
                Token = pending.PhoneToken,
                MaskedDestination = pending.PhoneMaskedDestination,
                ChannelLabel = pending.PhoneChannelLabel,
                HasPendingAdminRequest = edit.HasPendingPhoneRequest
            },
            new PortalEmailViewModel { Email = profile.Email ?? string.Empty },
            new PortalPasswordOtpViewModel
            {
                Token = passwordModel?.Token ?? pending.PasswordToken,
                MaskedDestination = pending.PasswordMaskedDestination,
                ChannelLabel = pending.PasswordChannelLabel
            },
            passwordModel ?? new PortalPasswordChangeViewModel());
    }

    public async Task<ProfileUpdateResult> UpdateAsync(
        int studentId,
        PortalProfileEditViewModel model,
        bool modelStateValid,
        string? clientIp,
        CancellationToken ct = default)
    {
        var student = await _db.Students.FirstOrDefaultAsync(s => s.StudentId == studentId, ct);
        if (student is null) return ProfileUpdateResult.Missing();

        var errors = new List<ProfileValidationError>();
        void Add(string field, string message) => errors.Add(new ProfileValidationError(field, message));

        var gender = string.IsNullOrWhiteSpace(model.Gender) ? null : model.Gender.Trim();
        if (gender is not null)
        {
            if (string.Equals(gender, "Male", StringComparison.OrdinalIgnoreCase)) gender = "Male";
            else if (string.Equals(gender, "Female", StringComparison.OrdinalIgnoreCase)) gender = "Female";
            else Add(nameof(PortalProfileEditViewModel.Gender), "القيمة غير صحيحة للجنس.");
        }

        University? university = null;
        College? college = null;
        AcademicSpecialization? specialization = null;
        string? level = null;

        var academicSupplied =
            model.UniversityId.HasValue ||
            model.CollegeId.HasValue ||
            model.AcademicSpecializationId.HasValue ||
            !string.IsNullOrWhiteSpace(model.AcademicLevel);

        if (academicSupplied)
        {
            if (!model.UniversityId.HasValue)
                Add(nameof(PortalProfileEditViewModel.UniversityId), "اختر الجامعة من القائمة.");
            if (!model.CollegeId.HasValue)
                Add(nameof(PortalProfileEditViewModel.CollegeId), "اختر الكلية من القائمة.");
            if (!model.AcademicSpecializationId.HasValue)
                Add(nameof(PortalProfileEditViewModel.AcademicSpecializationId), "اختر التخصص من القائمة.");

            level = model.AcademicLevel?.Trim();
            if (string.IsNullOrWhiteSpace(level))
                Add(nameof(PortalProfileEditViewModel.AcademicLevel), "اختر المستوى الدراسي من القائمة.");

            if (model.UniversityId.HasValue && model.CollegeId.HasValue &&
                model.AcademicSpecializationId.HasValue && !string.IsNullOrWhiteSpace(level))
            {
                university = await _db.Universities
                    .FirstOrDefaultAsync(u => u.UniversityId == model.UniversityId.Value && u.IsActive, ct);
                if (university is null)
                {
                    Add(nameof(PortalProfileEditViewModel.UniversityId), "الجامعة المختارة غير متاحة.");
                }
                else
                {
                    college = await _db.Colleges.FirstOrDefaultAsync(c =>
                        c.CollegeId == model.CollegeId.Value &&
                        c.UniversityId == university.UniversityId &&
                        c.IsActive, ct);
                    if (college is null)
                    {
                        Add(nameof(PortalProfileEditViewModel.CollegeId),
                            "الكلية المختارة لا تنتمي إلى الجامعة أو غير متاحة.");
                    }
                    else
                    {
                        specialization = await _db.AcademicSpecializations.FirstOrDefaultAsync(s =>
                            s.AcademicSpecializationId == model.AcademicSpecializationId.Value &&
                            s.CollegeId == college.CollegeId &&
                            s.IsActive, ct);
                        if (specialization is null)
                        {
                            Add(nameof(PortalProfileEditViewModel.AcademicSpecializationId),
                                "التخصص المختار لا ينتمي إلى الكلية أو غير متاح.");
                        }
                        else
                        {
                            var levelValid = await _db.AcademicLevelOptions.AnyAsync(l =>
                                l.AcademicSpecializationId == specialization.AcademicSpecializationId &&
                                l.LevelName == level &&
                                l.IsActive, ct);
                            if (!levelValid)
                            {
                                Add(nameof(PortalProfileEditViewModel.AcademicLevel),
                                    "المستوى المختار غير متاح لهذا التخصص.");
                            }
                        }
                    }
                }
            }
        }

        var hasValidCertificate = await HasValidCertificateAsync(studentId, ct);
        var namesBlank =
            string.IsNullOrWhiteSpace(student.FullNameArabic) ||
            string.IsNullOrWhiteSpace(student.FullNameEnglish);
        var directNameEdit = !hasValidCertificate || namesBlank;

        var requestedArabic = (model.FullNameArabic ?? string.Empty).Trim();
        var requestedEnglish = (model.FullNameEnglish ?? string.Empty).Trim();
        var currentArabic = (student.FullNameArabic ?? string.Empty).Trim();
        var currentEnglish = (student.FullNameEnglish ?? string.Empty).Trim();
        var namesDiffer =
            !string.Equals(requestedArabic, currentArabic, StringComparison.Ordinal) ||
            !string.Equals(requestedEnglish, currentEnglish, StringComparison.Ordinal);

        var requestNameChange = false;
        if (!directNameEdit && namesDiffer)
        {
            var pendingName = await _db.StudentProfileChangeRequests.AnyAsync(r =>
                r.StudentId == studentId &&
                r.Status == StudentProfileChangeRequestStatuses.Pending &&
                r.Kind == StudentProfileChangeRequestKinds.Name, ct);
            if (pendingName)
                Add(nameof(PortalProfileEditViewModel.FullNameArabic),
                    "لديك طلب تغيير اسم قيد المراجعة بالفعل.");
            else
                requestNameChange = true;
        }

        if (!modelStateValid || errors.Count > 0)
            return ProfileUpdateResult.Invalid(errors);

        var oldSummary = $"الاسم: {student.FullName} | الجنس: {student.Gender ?? "-"}";

        if (academicSupplied)
        {
            student.UniversityId = university!.UniversityId;
            student.UniversityNameSnapshot = university.UniversityName;
            student.CollegeId = college!.CollegeId;
            student.CollegeNameSnapshot = college.CollegeName;
            student.AcademicSpecializationId = specialization!.AcademicSpecializationId;
            student.SpecializationNameSnapshot = specialization.SpecializationName;
            student.AcademicLevel = level;
        }
        if (gender is not null)
            student.Gender = gender;

        if (directNameEdit)
        {
            student.FullNameArabic = NullIfBlank(requestedArabic);
            student.FullNameEnglish = NullIfBlank(requestedEnglish);
            if (!string.IsNullOrWhiteSpace(requestedArabic))
                student.FullName = requestedArabic;
        }
        else if (requestNameChange)
        {
            _db.StudentProfileChangeRequests.Add(new StudentProfileChangeRequest
            {
                StudentId = studentId,
                Kind = StudentProfileChangeRequestKinds.Name,
                RequestedFullNameArabic = NullIfBlank(requestedArabic),
                RequestedFullNameEnglish = NullIfBlank(requestedEnglish),
                Status = StudentProfileChangeRequestStatuses.Pending
            });
        }

        student.UpdatedAt = DateTime.Now;
        await _db.SaveChangesAsync(ct);

        var newSummary = requestNameChange
            ? $"الاسم: {student.FullName} | الجنس: {student.Gender ?? "-"} | طلب تغيير اسم قيد المراجعة"
            : $"الاسم: {student.FullName} | الجنس: {student.Gender ?? "-"}";
        await _audit.LogAsync($"student:{studentId}", "UpdateProfile", "Student", studentId,
            oldSummary, newSummary, clientIp);

        return ProfileUpdateResult.Updated(requestNameChange);
    }

    private Task<bool> HasValidCertificateAsync(int studentId, CancellationToken ct) =>
        _db.Certificates.AsNoTracking().AnyAsync(c =>
            c.Registration != null &&
            c.Registration.StudentId == studentId, ct);

    private static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
