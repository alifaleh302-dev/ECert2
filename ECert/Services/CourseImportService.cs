using ECert.Data;
using ECert.Models;
using ECert.Services.Excel;
using ECert.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

public enum CourseImportPreviewStatus
{
    Ok,
    InvalidFile,
    InvalidWorkbook
}

/// <summary>Outcome of preparing an import preview; the model is always returned for re-rendering.</summary>
public sealed record CourseImportPreviewResult(
    CourseImportPageViewModel Model,
    CourseImportPreviewStatus Status,
    string? ErrorMessage = null);

public enum CourseImportConfirmStatus
{
    Completed,
    CannotCommit,
    DuplicateNames,
    Failed
}

/// <summary>Outcome of committing a preview. <see cref="Imported"/> is set only on success.</summary>
public sealed record CourseImportConfirmResult(CourseImportConfirmStatus Status, int Imported = 0);

/// <summary>
/// Owns the course Excel intake flow: the import template, the validated preview token, and the
/// all-or-nothing commit. The controller only binds the upload, adds model errors and sets TempData.
/// </summary>
public class CourseImportService
{
    private const string PreviewCategory = "ecert-course-imports";

    private readonly ECertDbContext _db;
    private readonly AuditLogService _audit;
    private readonly NumberSequenceService _numbers;

    public CourseImportService(ECertDbContext db, AuditLogService audit, NumberSequenceService numbers)
    {
        _db = db;
        _audit = audit;
        _numbers = numbers;
    }

    public ExportFile BuildImportTemplate()
    {
        using var export = new ExcelExport("الدورات",
            "اسم الدورة (عربي)", "اسم الدورة (إنجليزي)", "الفئة", "المدربون", "السعر",
            "نوع الخصم", "قيمة الخصم", "الحالة",
            "مميزة", "تتطلب بيانات أكاديمية", "الوصف المختصر", "الوصف الكامل", "الأهداف", "المحتوى");

        export.WriteSampleRow(
            "مثال: القيادة الإدارية الفعالة", "Effective Administrative Leadership",
            "اسم الفئة كما يظهر في النظام",
            "اسم المدرب كما يظهر في النظام، وبين كل اسم وآخر فاصلة",
            1200, "Percentage", 10, "مسودة", "لا", "لا",
            "وصف مختصر للدورة", "وصف كامل للدورة", "أهداف الدورة", "محتوى الدورة");

        export
            .ColumnWidth(1, 34).ColumnWidth(2, 34).ColumnWidth(4, 42)
            .ColumnWidth(11, 34).ColumnWidth(12, 34).ColumnWidth(13, 34).ColumnWidth(14, 40);

        var (content, fileName) = export.BuildFile("courses-import-template");
        return new ExportFile(content, fileName);
    }

    public async Task<CourseImportPreviewResult> PreparePreviewAsync(
        CourseUpload? file, CancellationToken ct = default)
    {
        var model = new CourseImportPageViewModel();
        if (ExcelImport.ValidateUpload(file?.FileName, file?.Length ?? 0) is { } uploadError)
            return new CourseImportPreviewResult(model, CourseImportPreviewStatus.InvalidFile, uploadError);

        try
        {
            await using var stream = file!.OpenReadStream();
            var preview = await BuildPreviewAsync(stream, ct);
            preview.CreatedAtUtc = DateTime.UtcNow;
            preview.Token = ExcelPreviewStore.Save(PreviewCategory, preview);
            model.Preview = preview;
            return new CourseImportPreviewResult(model, CourseImportPreviewStatus.Ok);
        }
        catch (ExcelImportException ex)
        {
            return new CourseImportPreviewResult(model, CourseImportPreviewStatus.InvalidWorkbook, ex.Message);
        }
    }

    public CourseImportPreview? TakePreview(string? token) =>
        ExcelPreviewStore.Take<CourseImportPreview>(PreviewCategory, token);

    public async Task<CourseImportConfirmResult> ConfirmAsync(
        CourseImportPreview preview, string userName, CancellationToken ct = default)
    {
        if (ExcelPreviewStore.IsExpired(preview.CreatedAtUtc) || preview.InvalidRows > 0 || preview.ValidRows == 0)
            return new CourseImportConfirmResult(CourseImportConfirmStatus.CannotCommit);

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        try
        {
            var names = preview.Rows.Select(r => Normalize(r.CourseName)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var createdCourses = new List<(Course course, CourseImportRow row)>();
            var existingNames = (await _db.Courses.Select(c => c.CourseName).ToListAsync(ct))
                .Select(Normalize).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (names.Any(existingNames.Contains))
                return new CourseImportConfirmResult(CourseImportConfirmStatus.DuplicateNames);

            foreach (var row in preview.Rows)
            {
                var course = new Course
                {
                    CourseName = row.CourseName,
                    CourseNameEnglish = row.CourseNameEnglish ?? row.CourseName,
                    CourseNameArabic = row.CourseNameArabic ?? row.CourseName,
                    CategoryId = row.CategoryId!.Value,
                    Status = row.Status,
                    IsFeatured = row.IsFeatured,
                    RequiresAcademicDetails = row.RequiresAcademicDetails,
                    ShortDescription = row.ShortDescription,
                    FullDescription = row.FullDescription,
                    Objectives = row.Objectives,
                    Content = row.Content,
                    CreatedAt = DateTime.Now
                };
                _db.Courses.Add(course);
                createdCourses.Add((course, row));
            }

            await _db.SaveChangesAsync(ct);
            foreach (var item in createdCourses)
            {
                var batch = new CourseBatch
                {
                    CourseId = item.course.CourseId,
                    BatchCode = await _numbers.NextBatchCodeAsync(ct),
                    Name = "الدفعة الأولى",
                    Price = item.row.Price,
                    DiscountType = item.row.DiscountType,
                    DiscountValue = item.row.DiscountValue,
                    Status = item.row.Status == CourseStatuses.Published
                        ? BatchStatuses.Published
                        : BatchStatuses.Draft,
                    DeliveryMode = DeliveryModes.InPerson,
                    SeatHoldHours = 72,
                    PaymentPolicy = PaymentPolicies.AnyPayment,
                    CreatedAt = DateTime.Now
                };
                _db.CourseBatches.Add(batch);
                await _db.SaveChangesAsync(ct);
                await CourseInstructorSync.SyncAsync(_db, batch.BatchId, item.row.InstructorIds, ct);
            }
            await transaction.CommitAsync(ct);
            await _audit.LogAsync(userName, "BulkCreate", "Course", null, null,
                $"Imported {preview.ValidRows} courses");
            return new CourseImportConfirmResult(CourseImportConfirmStatus.Completed, preview.ValidRows);
        }
        catch
        {
            await transaction.RollbackAsync(ct);
            return new CourseImportConfirmResult(CourseImportConfirmStatus.Failed);
        }
    }

    private async Task<CourseImportPreview> BuildPreviewAsync(Stream stream, CancellationToken ct)
    {
        using var import = ExcelImport.Open(stream, ExcelColumns.CourseAliases);
        var missing = import.MissingColumns(
            [ExcelColumns.CourseName, ExcelColumns.Category, ExcelColumns.Instructors, ExcelColumns.Price]);
        if (missing.Count > 0)
            throw new ExcelImportException($"أعمدة مفقودة في الملف: {string.Join("، ", missing.Select(DisplayColumn))}");

        var preview = new CourseImportPreview();

        // Active names are matched case-insensitively. Duplicate names are tolerated by keeping the
        // first row, so one accidental duplicate cannot break the whole import.
        var categories = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var category in await _db.Categories.Where(c => c.IsActive).ToListAsync(ct))
            categories.TryAdd(Normalize(category.CategoryName), category.CategoryId);

        var instructors = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var instructor in await _db.Instructors.Where(i => i.IsActive).ToListAsync(ct))
            instructors.TryAdd(Normalize(instructor.FullName), instructor.InstructorId);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var rowNumber = ExcelImport.FirstDataRow; rowNumber <= import.LastRow; rowNumber++)
        {
            var row = new CourseImportRow { RowNumber = rowNumber };
            row.CourseNameArabic = import.OptionalText(rowNumber, ExcelColumns.CourseName);
            row.CourseNameEnglish = import.OptionalText(rowNumber, ExcelColumns.CourseNameEnglish);
            row.CourseName = row.CourseNameArabic ?? row.CourseNameEnglish ?? string.Empty;
            row.Category = import.Text(rowNumber, ExcelColumns.Category);
            row.Instructors = import.Text(rowNumber, ExcelColumns.Instructors);
            row.ShortDescription = import.OptionalText(rowNumber, ExcelColumns.ShortDescription);
            row.FullDescription = import.OptionalText(rowNumber, ExcelColumns.FullDescription);
            row.Objectives = import.OptionalText(rowNumber, ExcelColumns.Objectives);
            row.Content = import.OptionalText(rowNumber, ExcelColumns.Content);
            row.Location = import.OptionalText(rowNumber, ExcelColumns.Location);
            row.Status = ExcelLabels.ParseCourseStatus(import.OptionalText(rowNumber, ExcelColumns.Status));
            row.DiscountType = ExcelLabels.ParseDiscountType(import.OptionalText(rowNumber, ExcelColumns.DiscountType));
            row.IsFeatured = import.Flag(rowNumber, ExcelColumns.IsFeatured);
            row.RequiresAcademicDetails = import.Flag(rowNumber, ExcelColumns.RequiresAcademicDetails);
            row.Price = import.Decimal(rowNumber, ExcelColumns.Price, "السعر", row.Errors);
            row.DiscountValue = import.Decimal(rowNumber, ExcelColumns.DiscountValue, "قيمة الخصم", row.Errors);
            row.StartDate = import.Date(rowNumber, ExcelColumns.StartDate, "تاريخ البداية", row.Errors);
            row.EndDate = import.Date(rowNumber, ExcelColumns.EndDate, "تاريخ النهاية", row.Errors);

            if (string.IsNullOrWhiteSpace(row.CourseName)) row.Errors.Add("اسم الدورة مطلوب.");
            else if (row.CourseName.Length > 200) row.Errors.Add("اسم الدورة يتجاوز 200 حرف.");
            if (string.IsNullOrWhiteSpace(import.Text(rowNumber, ExcelColumns.Price))) row.Errors.Add("السعر مطلوب.");

            if (!categories.TryGetValue(Normalize(row.Category), out var categoryId))
                row.Errors.Add("الفئة غير موجودة أو غير نشطة.");
            else
                row.CategoryId = categoryId;

            var instructorNames = SplitInstructorNames(row.Instructors).ToList();
            if (instructorNames.Count == 0)
            {
                row.Errors.Add("يجب تحديد مدرب واحد على الأقل.");
            }
            else
            {
                foreach (var instructorName in instructorNames)
                {
                    if (!instructors.TryGetValue(Normalize(instructorName), out var instructorId))
                    {
                        row.Errors.Add($"المدرب غير موجود أو غير نشط: {instructorName}");
                        continue;
                    }
                    if (!row.InstructorIds.Contains(instructorId))
                        row.InstructorIds.Add(instructorId);
                }
            }

            if (!string.IsNullOrWhiteSpace(row.CourseName) && !seen.Add(Normalize(row.CourseName)))
                row.Errors.Add("اسم الدورة مكرر داخل الملف.");
            if (row.Price < 0) row.Errors.Add("السعر لا يمكن أن يكون سالباً.");
            if (row.DiscountValue < 0) row.Errors.Add("الخصم لا يمكن أن يكون سالباً.");
            if (row.DiscountType is not (null or "" or "Percentage" or "Fixed"))
                row.Errors.Add("نوع الخصم يجب أن يكون نسبة مئوية أو مبلغاً ثابتاً.");
            if (row.DiscountType == "Percentage" && row.DiscountValue > 100)
                row.Errors.Add("الخصم النسبي لا يمكن أن يتجاوز 100%.");
            if (row.StartDate.HasValue && row.EndDate.HasValue && row.EndDate < row.StartDate)
                row.Errors.Add("تاريخ النهاية قبل تاريخ البداية.");
            if (!ExcelLabels.IsKnownCourseStatus(row.Status))
                row.Errors.Add("حالة الدورة غير معروفة.");

            preview.Rows.Add(row);
        }

        preview.TotalRows = preview.Rows.Count;
        preview.ValidRows = preview.Rows.Count(r => r.IsValid);
        preview.InvalidRows = preview.TotalRows - preview.ValidRows;
        return preview;
    }

    private static string DisplayColumn(string key) => key switch
    {
        ExcelColumns.CourseName => "اسم الدورة",
        ExcelColumns.Category => "الفئة",
        ExcelColumns.Instructors => "المدربون",
        ExcelColumns.Price => "السعر",
        _ => key
    };

    private static string Normalize(string? value) => (value ?? string.Empty).Trim().ToUpperInvariant();

    private static IEnumerable<string> SplitInstructorNames(string? raw)
        => (raw ?? string.Empty)
            .Split(new[] { ',', '،', ';', '\n', '\r' },
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.OrdinalIgnoreCase);
}
