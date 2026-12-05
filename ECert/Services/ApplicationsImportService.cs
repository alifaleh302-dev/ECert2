using ECert.Data;
using ECert.Models;
using ECert.Services.Excel;
using ECert.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

public enum ImportPreviewStatus
{
    Ok,
    CourseRequired,
    CourseForbidden,
    CourseMissing,
    BatchRequired,
    BatchInvalid,
    BatchClosed,
    InvalidStatus,
    InvalidFile,
    InvalidWorkbook
}

/// <summary>
/// Outcome of preparing an import preview. The populated model is always returned so the controller
/// can re-render the form; <see cref="ErrorMessage"/> is set when a field-level error must be shown.
/// </summary>
public sealed record ImportPreviewResult(
    RegistrationImportPageViewModel Model,
    ImportPreviewStatus Status,
    string? ErrorField = null,
    string? ErrorMessage = null)
{
    public bool Succeeded => Status == ImportPreviewStatus.Ok;
}

public enum ImportConfirmStatus
{
    Completed,
    CannotCommit,
    CourseMissing,
    CourseForbidden,
    BatchMissing
}

/// <summary>Counts from a committed import; the controller turns them into the user-facing summary.</summary>
public sealed record ImportConfirmResult(
    ImportConfirmStatus Status,
    int CourseId,
    int BatchId,
    int Created = 0,
    int Approved = 0,
    int Waitlisted = 0,
    int Failed = 0);

/// <summary>
/// Owns the Excel intake flow: it fills the import form, validates the upload and each row
/// (including duplicate detection), stores the preview token, and commits the approved rows through
/// the enrollment workflow. The controller only binds the form, adds model errors, sets TempData and
/// chooses the redirect.
/// </summary>
public class ApplicationsImportService
{
    private const string PreviewCategory = "ecert-application-imports";

    private readonly ECertDbContext _db;
    private readonly EnrollmentWorkflowService _workflow;
    private readonly AuditLogService _audit;

    public ApplicationsImportService(
        ECertDbContext db, EnrollmentWorkflowService workflow, AuditLogService audit)
    {
        _db = db;
        _workflow = workflow;
        _audit = audit;
    }

    public async Task<RegistrationImportPageViewModel> PopulatePageAsync(
        RegistrationImportPageViewModel model,
        IReadOnlyCollection<int>? allowedCourseIds,
        CancellationToken ct = default)
    {
        var courseQuery = _db.Courses
            .AsNoTracking()
            .Where(c => c.Status != "Archived");
        if (allowedCourseIds is { } allowed)
            courseQuery = courseQuery.Where(c => allowed.Contains(c.CourseId));

        model.Courses = await courseQuery
            .OrderBy(c => c.CourseNameArabic ?? c.CourseName)
            .Select(c => new RegistrationImportCourseOption
            {
                CourseId = c.CourseId,
                CourseName = (c.CourseNameArabic ?? c.CourseName) +
                             (c.CourseNameEnglish != null ? $" / {c.CourseNameEnglish}" : string.Empty),
                RequiresAcademicDetails = c.RequiresAcademicDetails
            })
            .ToListAsync(ct);

        if (model.CourseId.HasValue)
            model.CourseRequiresAcademicDetails = model.Courses
                .FirstOrDefault(c => c.CourseId == model.CourseId.Value)?.RequiresAcademicDetails == true;

        var courseIds = model.Courses.Select(c => c.CourseId).ToList();
        model.Batches = await _db.CourseBatches
            .AsNoTracking()
            .Where(b => courseIds.Contains(b.CourseId) &&
                        (model.CourseId == null || b.CourseId == model.CourseId.Value) &&
                        b.Status != BatchStatuses.Draft &&
                        b.Status != BatchStatuses.Cancelled &&
                        b.Status != BatchStatuses.Completed)
            .OrderBy(b => b.StartDate ?? DateTime.MaxValue)
            .ThenBy(b => b.BatchCode)
            .ToListAsync(ct);

        return model;
    }

    public async Task<ImportPreviewResult> PreparePreviewAsync(
        RegistrationImportPageViewModel model,
        IReadOnlyCollection<int>? allowedCourseIds,
        CancellationToken ct = default)
    {
        await PopulatePageAsync(model, allowedCourseIds, ct);

        if (!model.CourseId.HasValue)
            return Fail(model, ImportPreviewStatus.CourseRequired, nameof(model.CourseId), "اختر الدورة أولاً.");

        if (allowedCourseIds is { } allowed && !allowed.Contains(model.CourseId.Value))
            return Fail(model, ImportPreviewStatus.CourseForbidden, nameof(model.CourseId),
                "لا تملك صلاحية إدارة هذه الدورة.");

        var course = await _db.Courses.AsNoTracking()
            .FirstOrDefaultAsync(c => c.CourseId == model.CourseId.Value, ct);
        if (course == null)
            return Fail(model, ImportPreviewStatus.CourseMissing, nameof(model.CourseId),
                "الدورة المحددة غير موجودة.");

        if (!model.BatchId.HasValue)
            return Fail(model, ImportPreviewStatus.BatchRequired, nameof(model.BatchId), "اختر الدفعة المستهدفة.");

        var batch = await _db.CourseBatches.AsNoTracking()
            .FirstOrDefaultAsync(b => b.BatchId == model.BatchId.Value, ct);
        if (batch == null || batch.CourseId != course.CourseId)
            return Fail(model, ImportPreviewStatus.BatchInvalid, nameof(model.BatchId),
                "الدفعة المختارة لا تنتمي إلى الدورة.");

        if (batch.Status is BatchStatuses.Draft or BatchStatuses.Cancelled or BatchStatuses.Completed)
            return Fail(model, ImportPreviewStatus.BatchClosed, nameof(model.BatchId),
                "لا يمكن الاستيراد إلى دفعة مسودة أو ملغاة أو منتهية.");

        if (model.ImportStatus is not ("Pending" or "Accepted"))
            return Fail(model, ImportPreviewStatus.InvalidStatus, nameof(model.ImportStatus),
                "اختر حالة صالحة بعد الاستيراد.");

        if (ExcelImport.ValidateUpload(model.File) is { } uploadError)
            return Fail(model, ImportPreviewStatus.InvalidFile, nameof(model.File), uploadError);

        try
        {
            await using var stream = model.File!.OpenReadStream();
            var preview = await BuildPreviewAsync(stream, course, batch, model.ImportStatus, ct);
            preview.CreatedAtUtc = DateTime.UtcNow;
            preview.Token = ExcelPreviewStore.Save(PreviewCategory, preview);
            model.Preview = preview;
            return new ImportPreviewResult(model, ImportPreviewStatus.Ok);
        }
        catch (ExcelImportException ex)
        {
            return Fail(model, ImportPreviewStatus.InvalidWorkbook, nameof(model.File), ex.Message);
        }
    }

    public async Task<RegistrationImportPreview> BuildPreviewAsync(
        Stream stream,
        Course course,
        CourseBatch batch,
        string importStatus,
        CancellationToken ct = default)
    {
        var preview = new RegistrationImportPreview
        {
            CourseId = course.CourseId,
            CourseName = course.CourseNameArabic ?? course.CourseName,
            BatchId = batch.BatchId,
            BatchCode = batch.BatchCode,
            ImportStatus = importStatus,
            CourseRequiresAcademicDetails = course.RequiresAcademicDetails
        };

        using var import = ExcelImport.Open(stream, ExcelColumns.RegistrationAliases);
        var missing = import.MissingColumns(
            [ExcelColumns.FullNameArabic, ExcelColumns.FullNameEnglish, ExcelColumns.Gender, ExcelColumns.Phone]);
        if (missing.Count > 0)
            throw new ExcelImportException(
                $"أعمدة مفقودة في الملف: {string.Join("، ", missing.Select(DisplayRegistrationColumn))}");

        var countries = await _db.PhoneCountries.AsNoTracking().Where(c => c.IsActive).ToListAsync(ct);
        var countryByName = countries.ToDictionary(c => NormalizeLookup(c.CountryName), c => c);
        var countryByCode = countries.ToDictionary(c => NormalizeLookup(c.CountryCode), c => c);

        var universities = await _db.Universities.AsNoTracking().Where(u => u.IsActive).ToListAsync(ct);
        var colleges = await _db.Colleges.AsNoTracking().Where(c => c.IsActive).ToListAsync(ct);
        var specializations = await _db.AcademicSpecializations.AsNoTracking().Where(s => s.IsActive).ToListAsync(ct);
        var levelOptions = await _db.AcademicLevelOptions.AsNoTracking().Where(l => l.IsActive).ToListAsync(ct);

        var seenPhones = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var rowNumber = ExcelImport.FirstDataRow; rowNumber <= import.LastRow; rowNumber++)
        {
            var row = new RegistrationImportRow { RowNumber = rowNumber };
            row.FullNameArabic = import.Text(rowNumber, ExcelColumns.FullNameArabic);
            row.FullNameEnglish = import.Text(rowNumber, ExcelColumns.FullNameEnglish);
            row.Gender = ExcelLabels.ParseGender(import.OptionalText(rowNumber, ExcelColumns.Gender));
            row.Phone = import.Text(rowNumber, ExcelColumns.Phone);
            row.Country = import.OptionalText(rowNumber, ExcelColumns.Country);
            row.Email = import.OptionalText(rowNumber, ExcelColumns.Email);
            row.HeardFrom = import.OptionalText(rowNumber, ExcelColumns.HeardFrom);
            row.University = import.OptionalText(rowNumber, ExcelColumns.University);
            row.College = import.OptionalText(rowNumber, ExcelColumns.College);
            row.Specialization = import.OptionalText(rowNumber, ExcelColumns.Specialization);
            row.AcademicLevel = import.OptionalText(rowNumber, ExcelColumns.AcademicLevel);

            if (string.IsNullOrWhiteSpace(row.FullNameArabic)) row.Errors.Add("الاسم بالعربية مطلوب.");
            if (string.IsNullOrWhiteSpace(row.FullNameEnglish)) row.Errors.Add("الاسم بالإنجليزية مطلوب.");
            if (row.FullNameArabic.Length > 100) row.Errors.Add("الاسم بالعربية يتجاوز 100 حرف.");
            if (row.FullNameEnglish.Length > 100) row.Errors.Add("الاسم بالإنجليزية يتجاوز 100 حرف.");
            if (row.Gender is not ("Male" or "Female")) row.Errors.Add("الجنس يجب أن يكون ذكر أو أنثى.");

            var phoneResult = NormalizeImportedPhone(row.Phone, row.Country, countryByName, countryByCode);
            if (!phoneResult.IsValid)
            {
                row.Errors.Add(phoneResult.ErrorMessage!);
            }
            else
            {
                row.NormalizedPhone = phoneResult.NormalizedPhone;
                if (!seenPhones.Add(row.NormalizedPhone!))
                    row.Errors.Add("رقم الهاتف مكرر داخل الملف لنفس الدورة");
            }

            if (!string.IsNullOrWhiteSpace(row.Email) && !row.Email.Contains('@'))
                row.Errors.Add("البريد الإلكتروني غير صحيح");

            var requiresAcademic = course.RequiresAcademicDetails
                || !string.IsNullOrWhiteSpace(row.University)
                || !string.IsNullOrWhiteSpace(row.College)
                || !string.IsNullOrWhiteSpace(row.Specialization)
                || !string.IsNullOrWhiteSpace(row.AcademicLevel);

            if (requiresAcademic)
                ApplyAcademicValidation(row, universities, colleges, specializations, levelOptions);

            if (!string.IsNullOrWhiteSpace(row.NormalizedPhone))
            {
                var duplicateApplication = await _db.Applications.AsNoTracking().AnyAsync(a =>
                    a.BatchId == batch.BatchId &&
                    a.SubmittedPhone == row.NormalizedPhone &&
                    a.Stage != ApplicationStages.Rejected &&
                    a.Stage != ApplicationStages.Withdrawn &&
                    a.Stage != ApplicationStages.Expired &&
                    a.Stage != ApplicationStages.Cancelled, ct);
                if (duplicateApplication)
                    row.Errors.Add("يوجد طلب قائم بهذا الرقم لهذه الدفعة بالفعل");
            }

            preview.Rows.Add(row);
        }

        preview.TotalRows = preview.Rows.Count;
        preview.ValidRows = preview.Rows.Count(r => r.IsValid);
        preview.InvalidRows = preview.TotalRows - preview.ValidRows;
        return preview;
    }

    public RegistrationImportPreview? TakePreview(string? token) =>
        ExcelPreviewStore.Take<RegistrationImportPreview>(PreviewCategory, token);

    public async Task<ImportConfirmResult> ConfirmAsync(
        RegistrationImportPreview preview,
        string processedBy,
        IReadOnlyCollection<int>? allowedCourseIds,
        CancellationToken ct = default)
    {
        if (ExcelPreviewStore.IsExpired(preview.CreatedAtUtc) || preview.InvalidRows > 0 || preview.ValidRows == 0)
            return new ImportConfirmResult(ImportConfirmStatus.CannotCommit, preview.CourseId, preview.BatchId);

        var course = await _db.Courses.AsNoTracking()
            .FirstOrDefaultAsync(c => c.CourseId == preview.CourseId, ct);
        if (course == null)
            return new ImportConfirmResult(ImportConfirmStatus.CourseMissing, preview.CourseId, preview.BatchId);

        if (allowedCourseIds is { } allowed && !allowed.Contains(course.CourseId))
            return new ImportConfirmResult(ImportConfirmStatus.CourseForbidden, preview.CourseId, preview.BatchId);

        var batch = await _db.CourseBatches.AsNoTracking()
            .FirstOrDefaultAsync(b => b.BatchId == preview.BatchId, ct);
        if (batch == null || batch.CourseId != course.CourseId)
            return new ImportConfirmResult(ImportConfirmStatus.BatchMissing, preview.CourseId, preview.BatchId);

        var created = 0;
        var approved = 0;
        var waitlisted = 0;
        var failed = 0;

        foreach (var row in preview.Rows)
        {
            var profile = new StudentProfile
            {
                FullNameArabic = row.FullNameArabic,
                FullNameEnglish = row.FullNameEnglish,
                Gender = row.Gender,
                Phone = row.NormalizedPhone!,
                Email = string.IsNullOrWhiteSpace(row.Email) ? null : row.Email.Trim(),
                HeardFrom = string.IsNullOrWhiteSpace(row.HeardFrom) ? "استيراد Excel" : row.HeardFrom.Trim(),
                UniversityId = row.UniversityId,
                CollegeId = row.CollegeId,
                AcademicSpecializationId = row.AcademicSpecializationId,
                AcademicLevel = string.IsNullOrWhiteSpace(row.AcademicLevel) ? null : row.AcademicLevel.Trim(),
                UniversityNameSnapshot = string.IsNullOrWhiteSpace(row.University) ? null : row.University.Trim(),
                CollegeNameSnapshot = string.IsNullOrWhiteSpace(row.College) ? null : row.College.Trim(),
                SpecializationNameSnapshot = string.IsNullOrWhiteSpace(row.Specialization) ? null : row.Specialization.Trim()
            };

            try
            {
                var application = await _workflow.SubmitAsync(new ApplicationSubmission
                {
                    BatchId = batch.BatchId,
                    Profile = profile,
                    Source = ApplicationSources.Import,
                    CreatedBy = processedBy,
                    BypassRegistrationWindow = true
                }, ct);
                created++;

                if (preview.ImportStatus == "Accepted")
                {
                    var result = await _workflow.ApproveAsync(application.ApplicationId, processedBy, ct);
                    if (result.Stage == ApplicationStages.Waitlisted)
                        waitlisted++;
                    else
                        approved++;
                }
            }
            catch (InvalidOperationException)
            {
                failed++;
            }
        }

        await _audit.LogAsync(processedBy, "BulkCreate", "Application", null, null,
            $"Imported {created} applications into batch {preview.BatchId} with status {preview.ImportStatus}; " +
            $"approved {approved}; waitlisted {waitlisted}; failed {failed}");

        return new ImportConfirmResult(
            ImportConfirmStatus.Completed, preview.CourseId, preview.BatchId, created, approved, waitlisted, failed);
    }

    private static ImportPreviewResult Fail(
        RegistrationImportPageViewModel model, ImportPreviewStatus status, string field, string message) =>
        new(model, status, field, message);

    private static void ApplyAcademicValidation(
        RegistrationImportRow row,
        List<University> universities,
        List<College> colleges,
        List<AcademicSpecialization> specializations,
        List<AcademicLevelOption> levelOptions)
    {
        if (string.IsNullOrWhiteSpace(row.University)) row.Errors.Add("اسم الجامعة مطلوب لهذه الدورة");
        if (string.IsNullOrWhiteSpace(row.College)) row.Errors.Add("اسم الكلية مطلوب لهذه الدورة");
        if (string.IsNullOrWhiteSpace(row.Specialization)) row.Errors.Add("اسم التخصص مطلوب لهذه الدورة");
        if (string.IsNullOrWhiteSpace(row.AcademicLevel)) row.Errors.Add("المستوى الدراسي مطلوب لهذه الدورة");

        var university = universities.FirstOrDefault(
            u => NormalizeLookup(u.UniversityName) == NormalizeLookup(row.University));
        if (university == null)
        {
            row.Errors.Add("الجامعة غير موجودة أو غير نشطة");
            return;
        }

        row.UniversityId = university.UniversityId;
        var college = colleges.FirstOrDefault(
            c => c.UniversityId == university.UniversityId &&
                 NormalizeLookup(c.CollegeName) == NormalizeLookup(row.College));
        if (college == null)
        {
            row.Errors.Add("الكلية غير موجودة أو لا تنتمي إلى الجامعة المحددة");
            return;
        }

        row.CollegeId = college.CollegeId;
        var specialization = specializations.FirstOrDefault(
            s => s.CollegeId == college.CollegeId &&
                 NormalizeLookup(s.SpecializationName) == NormalizeLookup(row.Specialization));
        if (specialization == null)
        {
            row.Errors.Add("التخصص غير موجود أو لا ينتمي إلى الكلية المحددة");
            return;
        }

        row.AcademicSpecializationId = specialization.AcademicSpecializationId;
        var levelMatch = levelOptions.Any(l =>
            l.AcademicSpecializationId == specialization.AcademicSpecializationId &&
            NormalizeLookup(l.LevelName) == NormalizeLookup(row.AcademicLevel));
        if (!levelMatch)
            row.Errors.Add("المستوى الدراسي غير متاح لهذا التخصص");
    }

    private static string DisplayRegistrationColumn(string key) => key switch
    {
        ExcelColumns.FullNameArabic => "الاسم بالعربية",
        ExcelColumns.FullNameEnglish => "الاسم بالإنجليزية",
        ExcelColumns.Gender => "الجنس",
        ExcelColumns.Phone => "الهاتف",
        _ => key
    };

    private static string NormalizeLookup(string? value)
        => (value ?? string.Empty).Trim().ToUpperInvariant();

    private static (bool IsValid, string? NormalizedPhone, string? ErrorMessage) NormalizeImportedPhone(
        string rawPhone,
        string? rawCountry,
        IReadOnlyDictionary<string, PhoneCountry> countryByName,
        IReadOnlyDictionary<string, PhoneCountry> countryByCode)
    {
        if (string.IsNullOrWhiteSpace(rawPhone))
            return (false, null, "رقم الهاتف مطلوب");

        var phone = rawPhone.Trim().Replace(" ", string.Empty).Replace("-", string.Empty);
        PhoneCountry? country = null;
        if (!string.IsNullOrWhiteSpace(rawCountry))
        {
            var key = NormalizeLookup(rawCountry);
            if (!countryByName.TryGetValue(key, out country) && !countryByCode.TryGetValue(key, out country))
                return (false, null, "الدولة/مفتاح الدولة غير موجود في الإعدادات");
        }

        if (phone.StartsWith('+'))
        {
            if (phone.Count(ch => ch == '+') > 1 || !phone[1..].All(char.IsDigit))
                return (false, null, "رقم الهاتف الدولي غير صالح");
            if (country != null && !phone.StartsWith(country.CountryCode, StringComparison.OrdinalIgnoreCase))
                return (false, null, "رقم الهاتف لا يطابق مفتاح الدولة المحدد");
            return (true, phone, null);
        }

        if (country == null)
            return (false, null, "أدخل الدولة أو استخدم رقم هاتف يبدأ بـ +");

        if (phone.StartsWith('0'))
            phone = phone[1..];
        if (!phone.All(char.IsDigit))
            return (false, null, "رقم الهاتف يجب أن يحتوي على أرقام فقط");
        if (phone.Length < country.MinPhoneLength || phone.Length > country.MaxPhoneLength)
            return (false, null,
                $"رقم الهاتف يجب أن يكون بين {country.MinPhoneLength} و {country.MaxPhoneLength} أرقام");

        if (!string.IsNullOrWhiteSpace(country.Prefixes))
        {
            var prefixes = country.Prefixes.Split(',',
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (prefixes.Length > 0 && !prefixes.Any(phone.StartsWith))
                return (false, null, $"رقم الهاتف يجب أن يبدأ بأحد البادئات: {string.Join(", ", prefixes)}");
        }

        return (true, $"{country.CountryCode}{phone}", null);
    }
}
