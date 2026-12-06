using ECert.Data;
using ECert.Models;
using ECert.Models.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

/// <summary>
/// The authenticated registration flow that lives inside <c>/portal</c>. It reuses the public
/// admission workflow but never trusts identity values from the browser: names, phone, email,
/// gender and academic data are read from the <see cref="Student"/> record. Only blank fields that
/// the course requires are accepted, and those are written back to the same identity before the
/// application is submitted.
/// </summary>
public class StudentPortalRegistrationService
{
    private readonly ECertDbContext _db;
    private readonly EnrollmentWorkflowService _workflow;
    private readonly BatchCapacityService _capacity;

    public StudentPortalRegistrationService(
        ECertDbContext db,
        EnrollmentWorkflowService workflow,
        BatchCapacityService capacity)
    {
        _db = db;
        _workflow = workflow;
        _capacity = capacity;
    }

    public async Task<PortalRegistrationViewModel?> BuildFormAsync(
        int studentId,
        int courseId,
        PortalRegistrationSubmitModel? input = null,
        CancellationToken ct = default)
    {
        var course = await _db.Courses.AsNoTracking()
            .FirstOrDefaultAsync(c => c.CourseId == courseId, ct);
        if (course is null || !course.IsPubliclyVisible) return null;

        var student = await LoadStudentAsync(studentId, tracking: false, ct);
        if (student is null) return null;

        var batches = await LoadOpenBatchesAsync(course, ct);
        var selectedBatch = SelectBatchForDisplay(batches, input?.BatchId);
        var certificateFee = selectedBatch is null
            ? null
            : await _db.CourseFees.AsNoTracking()
                .Where(f => f.BatchId == selectedBatch.BatchId &&
                            f.FeeType == CourseFeeTypes.Certificate &&
                            f.IsActive)
                .OrderBy(f => f.CourseFeeId)
                .FirstOrDefaultAsync(ct);

        var storedArabicName = FirstNonEmpty(student.FullNameArabic, student.FullName);
        var needsArabicName = string.IsNullOrWhiteSpace(storedArabicName);
        var needsEnglishName = string.IsNullOrWhiteSpace(student.FullNameEnglish);
        var needsGender = string.IsNullOrWhiteSpace(student.Gender);
        var needsAcademic = course.RequiresAcademicDetails && HasMissingAcademic(student);

        var vm = new PortalRegistrationViewModel
        {
            CourseId = course.CourseId,
            CourseName = FirstNonEmpty(course.CourseNameArabic, course.CourseName, course.CourseNameEnglish) ?? string.Empty,
            CourseNameEnglish = course.CourseNameEnglish,
            RequiresAcademicDetails = course.RequiresAcademicDetails,
            BasePrice = selectedBatch?.Price ?? 0m,
            CertificateFee = certificateFee,
            Batches = batches,
            SelectedBatchId = selectedBatch?.BatchId,
            WaitlistOnly = selectedBatch?.WaitlistOnly ?? false,
            WantsCertificate = input?.WantsCertificate ?? false,
            HeardFrom = input?.HeardFrom,
            AcceptTerms = input?.AcceptTerms ?? false,
            StudentNumber = student.StudentNumber,
            Phone = student.Phone,
            Email = student.Email,
            EmailVerified = student.EmailVerifiedAt is not null,
            NeedsArabicName = needsArabicName,
            NeedsEnglishName = needsEnglishName,
            NeedsGender = needsGender,
            NeedsAcademicCompletion = needsAcademic,
            NeedsUniversitySelection = needsAcademic && student.UniversityId is null,
            NeedsCollegeSelection = needsAcademic && student.CollegeId is null,
            NeedsSpecializationSelection = needsAcademic && student.AcademicSpecializationId is null,
            NeedsLevelSelection = needsAcademic && string.IsNullOrWhiteSpace(student.AcademicLevel),
            FullNameArabic = needsArabicName ? NullIfBlank(input?.FullNameArabic) : storedArabicName,
            FullNameEnglish = needsEnglishName ? NullIfBlank(input?.FullNameEnglish) : student.FullNameEnglish,
            Gender = needsGender ? NormalizeGender(input?.Gender) : student.Gender,
            UniversityId = student.UniversityId ?? (needsAcademic ? input?.UniversityId : null),
            CollegeId = student.CollegeId ?? (needsAcademic ? input?.CollegeId : null),
            AcademicSpecializationId = student.AcademicSpecializationId ??
                                       (needsAcademic ? input?.AcademicSpecializationId : null),
            AcademicLevel = FirstNonEmpty(student.AcademicLevel, needsAcademic ? input?.AcademicLevel : null)
        };

        vm.UniversityName = student.University?.UniversityName;
        vm.CollegeName = student.College?.CollegeName;
        vm.SpecializationName = student.AcademicSpecialization?.SpecializationName;

        if (needsAcademic)
            await PopulateAcademicOptionsAsync(vm, ct);

        return vm;
    }

    public async Task<PortalRegistrationPreparation> PrepareAsync(
        int studentId,
        int courseId,
        PortalRegistrationSubmitModel input,
        CancellationToken ct = default)
    {
        var errors = new List<PortalRegistrationError>();

        var course = await _db.Courses
            .FirstOrDefaultAsync(c => c.CourseId == courseId, ct);
        if (course is null || !course.IsPubliclyVisible)
            return new PortalRegistrationPreparation { NotFound = true };

        var student = await LoadStudentAsync(studentId, tracking: true, ct);
        if (student is null) return new PortalRegistrationPreparation { NotFound = true };

        if (!input.AcceptTerms)
            errors.Add(new(nameof(input.AcceptTerms), "يجب الموافقة على شروط التسجيل قبل إرسال الطلب."));

        var batch = await ResolveSelectedBatchAsync(course, input.BatchId, ct);
        if (batch is null)
            errors.Add(new(nameof(input.BatchId), "اختر دفعة مفتوحة للتسجيل."));

        var storedArabicName = FirstNonEmpty(student.FullNameArabic, student.FullName);
        if (string.IsNullOrWhiteSpace(storedArabicName))
        {
            var value = NullIfBlank(input.FullNameArabic);
            if (value is null)
                errors.Add(new(nameof(input.FullNameArabic), "الاسم بالعربية مطلوب."));
            else if (value.Length > 100)
                errors.Add(new(nameof(input.FullNameArabic), "الاسم بالعربية لا يتجاوز 100 حرف."));
        }

        if (string.IsNullOrWhiteSpace(student.FullNameEnglish))
        {
            var value = NullIfBlank(input.FullNameEnglish);
            if (value is null)
                errors.Add(new(nameof(input.FullNameEnglish), "الاسم بالإنجليزية مطلوب."));
            else if (value.Length > 100)
                errors.Add(new(nameof(input.FullNameEnglish), "الاسم بالإنجليزية لا يتجاوز 100 حرف."));
        }

        if (string.IsNullOrWhiteSpace(student.Gender) && NormalizeGender(input.Gender) is null)
            errors.Add(new(nameof(input.Gender), "اختر الجنس من القائمة."));

        if (!string.IsNullOrWhiteSpace(input.HeardFrom) && input.HeardFrom.Trim().Length > 80)
            errors.Add(new(nameof(input.HeardFrom), "كيف عرفت عنا لا يتجاوز 80 حرفًا."));

        AcademicSelection? academic = null;
        if (course.RequiresAcademicDetails && HasMissingAcademic(student))
            academic = await ValidateAcademicAsync(student, input, errors, ct);

        if (errors.Count > 0)
            return new PortalRegistrationPreparation
            {
                Course = course,
                Student = student,
                Batch = batch,
                Errors = errors
            };

        if (string.IsNullOrWhiteSpace(storedArabicName))
        {
            var value = NullIfBlank(input.FullNameArabic)!;
            student.FullNameArabic = value;
            student.FullName = value;
        }

        if (string.IsNullOrWhiteSpace(student.FullNameEnglish))
            student.FullNameEnglish = NullIfBlank(input.FullNameEnglish);

        if (string.IsNullOrWhiteSpace(student.Gender))
            student.Gender = NormalizeGender(input.Gender);

        if (academic is not null)
        {
            student.UniversityId ??= academic.University.UniversityId;
            student.UniversityNameSnapshot ??= academic.University.UniversityName;
            student.CollegeId ??= academic.College.CollegeId;
            student.CollegeNameSnapshot ??= academic.College.CollegeName;
            student.AcademicSpecializationId ??= academic.Specialization.AcademicSpecializationId;
            student.SpecializationNameSnapshot ??= academic.Specialization.SpecializationName;
            if (string.IsNullOrWhiteSpace(student.AcademicLevel))
                student.AcademicLevel = academic.AcademicLevel;
        }
        else
        {
            student.UniversityNameSnapshot ??= student.University?.UniversityName;
            student.CollegeNameSnapshot ??= student.College?.CollegeName;
            student.SpecializationNameSnapshot ??= student.AcademicSpecialization?.SpecializationName;
        }

        if (string.IsNullOrWhiteSpace(student.HeardFrom) && !string.IsNullOrWhiteSpace(input.HeardFrom))
            student.HeardFrom = input.HeardFrom.Trim();

        return new PortalRegistrationPreparation
        {
            Course = course,
            Student = student,
            Batch = batch,
            CertificateSelected = input.WantsCertificate && batch?.CertificateFee is not null
        };
    }

    public async Task<Application> CommitAsync(
        PortalRegistrationPreparation preparation,
        int studentId,
        CancellationToken ct = default)
    {
        var student = preparation.Student!;
        student.UpdatedAt = DateTime.Now;
        await _db.SaveChangesAsync(ct);

        var profile = new StudentProfile
        {
            FullNameArabic = FirstNonEmpty(student.FullNameArabic, student.FullName) ?? string.Empty,
            FullNameEnglish = student.FullNameEnglish ?? string.Empty,
            Gender = student.Gender,
            Phone = student.Phone,
            Email = student.Email,
            HeardFrom = student.HeardFrom,
            UniversityId = student.UniversityId,
            CollegeId = student.CollegeId,
            AcademicSpecializationId = student.AcademicSpecializationId,
            AcademicLevel = student.AcademicLevel,
            UniversityNameSnapshot = FirstNonEmpty(student.UniversityNameSnapshot, student.University?.UniversityName),
            CollegeNameSnapshot = FirstNonEmpty(student.CollegeNameSnapshot, student.College?.CollegeName),
            SpecializationNameSnapshot = FirstNonEmpty(student.SpecializationNameSnapshot,
                student.AcademicSpecialization?.SpecializationName)
        };

        return await _workflow.SubmitAsync(new ApplicationSubmission
        {
            BatchId = preparation.Batch!.BatchId,
            Source = ApplicationSources.Public,
            CertificateFeeSelected = preparation.CertificateSelected,
            CreatedBy = $"student:{studentId}",
            Profile = profile
        }, ct);
    }

    public async Task<PortalRegistrationSuccessViewModel?> GetSuccessAsync(
        int studentId,
        int applicationId,
        CancellationToken ct = default)
    {
        var application = await _db.Applications.AsNoTracking()
            .Include(a => a.Course)
            .Include(a => a.Batch)
            .FirstOrDefaultAsync(a => a.ApplicationId == applicationId && a.StudentId == studentId, ct);
        if (application is null) return null;

        return new PortalRegistrationSuccessViewModel
        {
            ApplicationId = application.ApplicationId,
            ApplicationNumber = application.ApplicationNumber,
            CourseName = FirstNonEmpty(application.Course?.CourseNameArabic,
                application.Course?.CourseName, application.Course?.CourseNameEnglish) ?? string.Empty,
            BatchCode = application.Batch?.BatchCode,
            Stage = application.Stage,
            StageLabel = ApplicationStages.Label(application.Stage)
        };
    }

    private async Task<Student?> LoadStudentAsync(int studentId, bool tracking, CancellationToken ct)
    {
        IQueryable<Student> query = _db.Students
            .Include(s => s.University)
            .Include(s => s.College)
            .Include(s => s.AcademicSpecialization);

        if (!tracking) query = query.AsNoTracking();

        return await query.FirstOrDefaultAsync(s => s.StudentId == studentId, ct);
    }

    private async Task<List<PortalRegistrationBatchOption>> LoadOpenBatchesAsync(
        Course course, CancellationToken ct)
    {
        if (!course.IsPubliclyVisible) return new List<PortalRegistrationBatchOption>();

        var batches = await _db.CourseBatches.AsNoTracking()
            .Include(b => b.Fees)
            .Where(b => b.CourseId == course.CourseId && b.Status == BatchStatuses.Open)
            .OrderBy(b => b.StartDate ?? DateTime.MaxValue)
            .ThenBy(b => b.BatchId)
            .ToListAsync(ct);

        batches = batches.Where(b => b.IsAcceptingApplications).ToList();
        await _capacity.LoadCountersAsync(batches, ct);

        return batches.Select(b => new PortalRegistrationBatchOption(
            b.BatchId,
            b.BatchCode,
            b.Name,
            b.StartDate,
            b.EndDate,
            b.Capacity > 0 ? Math.Max(0, b.Capacity - b.OccupiedSeats) : null,
            b.Capacity > 0 && b.OccupiedSeats >= b.Capacity,
            b.FinalPrice)).ToList();
    }

    private static PortalRegistrationBatchOption? SelectBatchForDisplay(
        IReadOnlyList<PortalRegistrationBatchOption> batches, int? requestedBatchId)
    {
        if (batches.Count == 0) return null;

        if (requestedBatchId.HasValue)
        {
            var requested = batches.FirstOrDefault(b => b.BatchId == requestedBatchId.Value);
            if (requested is not null) return requested;
        }

        if (batches.Count == 1) return batches[0];

        return batches.FirstOrDefault(b => !b.WaitlistOnly);
    }

    private async Task<CourseBatch?> ResolveSelectedBatchAsync(
        Course course, int? batchId, CancellationToken ct)
    {
        if (!course.IsPubliclyVisible) return null;

        var batches = await _db.CourseBatches.AsNoTracking()
            .Include(b => b.Fees)
            .Where(b => b.CourseId == course.CourseId && b.Status == BatchStatuses.Open)
            .OrderBy(b => b.StartDate ?? DateTime.MaxValue)
            .ThenBy(b => b.BatchId)
            .ToListAsync(ct);

        var open = batches.Where(b => b.IsAcceptingApplications).ToList();
        if (open.Count == 0) return null;

        if (batchId.HasValue)
            return open.FirstOrDefault(b => b.BatchId == batchId.Value);

        return open.Count == 1 ? open[0] : null;
    }

    private async Task<AcademicSelection?> ValidateAcademicAsync(
        Student student,
        PortalRegistrationSubmitModel input,
        List<PortalRegistrationError> errors,
        CancellationToken ct)
    {
        var universityId = student.UniversityId ?? input.UniversityId;
        var collegeId = student.CollegeId ?? input.CollegeId;
        var specializationId = student.AcademicSpecializationId ?? input.AcademicSpecializationId;
        var level = FirstNonEmpty(student.AcademicLevel, input.AcademicLevel)?.Trim();

        if (universityId is null)
            errors.Add(new(nameof(input.UniversityId), "اختر الجامعة من القائمة."));
        if (collegeId is null)
            errors.Add(new(nameof(input.CollegeId), "اختر الكلية من القائمة."));
        if (specializationId is null)
            errors.Add(new(nameof(input.AcademicSpecializationId), "اختر التخصص من القائمة."));
        if (string.IsNullOrWhiteSpace(level))
            errors.Add(new(nameof(input.AcademicLevel), "اختر المستوى الدراسي من القائمة."));

        if (errors.Any(e => e.Field is nameof(input.UniversityId) or nameof(input.CollegeId)
                or nameof(input.AcademicSpecializationId) or nameof(input.AcademicLevel)))
            return null;

        var university = await _db.Universities
            .SingleOrDefaultAsync(u => u.UniversityId == universityId && u.IsActive, ct);
        if (university is null)
        {
            errors.Add(new(nameof(input.UniversityId), "الجامعة المختارة غير متاحة."));
            return null;
        }

        var college = await _db.Colleges
            .SingleOrDefaultAsync(c => c.CollegeId == collegeId &&
                                       c.UniversityId == university.UniversityId &&
                                       c.IsActive, ct);
        if (college is null)
        {
            errors.Add(new(nameof(input.CollegeId), "الكلية المختارة لا تنتمي إلى الجامعة أو غير متاحة."));
            return null;
        }

        var specialization = await _db.AcademicSpecializations
            .SingleOrDefaultAsync(s => s.AcademicSpecializationId == specializationId &&
                                       s.CollegeId == college.CollegeId &&
                                       s.IsActive, ct);
        if (specialization is null)
        {
            errors.Add(new(nameof(input.AcademicSpecializationId),
                "التخصص المختار لا ينتمي إلى الكلية أو غير متاح."));
            return null;
        }

        var levelIsValid = await _db.AcademicLevelOptions.AnyAsync(l =>
            l.AcademicSpecializationId == specialization.AcademicSpecializationId &&
            l.LevelName == level &&
            l.IsActive, ct);
        if (!levelIsValid)
        {
            errors.Add(new(nameof(input.AcademicLevel), "المستوى المختار غير متاح لهذا التخصص."));
            return null;
        }

        return new AcademicSelection(university, college, specialization, level!);
    }

    private async Task PopulateAcademicOptionsAsync(PortalRegistrationViewModel vm, CancellationToken ct)
    {
        vm.Universities = await _db.Universities.AsNoTracking()
            .Where(u => u.IsActive)
            .OrderBy(u => u.UniversityName)
            .Select(u => new AcademicOption(u.UniversityId, u.UniversityName))
            .ToListAsync(ct);

        vm.Colleges = await _db.Colleges.AsNoTracking()
            .Where(c => c.IsActive && (vm.UniversityId == null || c.UniversityId == vm.UniversityId))
            .OrderBy(c => c.CollegeName)
            .Select(c => new AcademicOption(c.CollegeId, c.CollegeName, c.UniversityId))
            .ToListAsync(ct);

        vm.Specializations = await _db.AcademicSpecializations.AsNoTracking()
            .Where(s => s.IsActive && (vm.CollegeId == null || s.CollegeId == vm.CollegeId))
            .OrderBy(s => s.SpecializationName)
            .Select(s => new AcademicOption(s.AcademicSpecializationId, s.SpecializationName, s.CollegeId))
            .ToListAsync(ct);

        vm.Levels = await _db.AcademicLevelOptions.AsNoTracking()
            .Where(l => l.IsActive && (vm.AcademicSpecializationId == null ||
                                       l.AcademicSpecializationId == vm.AcademicSpecializationId))
            .OrderBy(l => l.SortOrder)
            .ThenBy(l => l.LevelName)
            .Select(l => new AcademicOption(l.AcademicLevelOptionId, l.LevelName, l.AcademicSpecializationId))
            .ToListAsync(ct);

        vm.UniversityName ??= vm.Universities.FirstOrDefault(u => u.Id == vm.UniversityId)?.Name;
        vm.CollegeName ??= vm.Colleges.FirstOrDefault(c => c.Id == vm.CollegeId)?.Name;
        vm.SpecializationName ??= vm.Specializations.FirstOrDefault(s => s.Id == vm.AcademicSpecializationId)?.Name;
    }

    private static bool HasMissingAcademic(Student student) =>
        student.UniversityId is null ||
        student.CollegeId is null ||
        student.AcademicSpecializationId is null ||
        string.IsNullOrWhiteSpace(student.AcademicLevel);

    private static string? NormalizeGender(string? value) =>
        value?.Trim().ToLowerInvariant() switch
        {
            "male" => "Male",
            "female" => "Female",
            _ => null
        };

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();

    private static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private sealed record AcademicSelection(
        University University,
        College College,
        AcademicSpecialization Specialization,
        string AcademicLevel);
}
