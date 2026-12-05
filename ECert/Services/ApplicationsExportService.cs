using ECert.Data;
using ECert.Models;
using ECert.Services.Excel;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

/// <summary>A finished spreadsheet ready to be streamed by the controller.</summary>
public sealed record ExportFile(byte[] Content, string FileName);

/// <summary>
/// Builds the admissions workbook and the import template. The same filter helper as the list is
/// used, so exporting always reflects exactly what the caller can see.
/// </summary>
public class ApplicationsExportService
{
    private readonly ECertDbContext _db;

    public ApplicationsExportService(ECertDbContext db) => _db = db;

    public async Task<ExportFile> ExportAsync(
        ApplicationFilter filter,
        IReadOnlyCollection<int>? allowedCourseIds,
        CancellationToken ct = default)
    {
        var query = ApplicationFiltering.Apply(
            _db.Applications
                .AsNoTracking()
                .Include(a => a.Student)
                .Include(a => a.Batch)
                .Include(a => a.Course)
                .Include(a => a.Enrollment)!.ThenInclude(r => r!.Invoice)
                .AsSplitQuery(),
            filter,
            allowedCourseIds);

        var list = await query
            .OrderByDescending(a => a.SubmittedAt)
            .ThenByDescending(a => a.ApplicationId)
            .ToListAsync(ct);

        using var export = new ExcelExport("طلبات الالتحاق",
            "رقم الطلب", "الاسم", "الهاتف", "الدورة", "الدفعة", "المرحلة", "المصدر",
            "تاريخ التقديم", "القيد", "حالة القيد", "الفاتورة");

        foreach (var application in list)
        {
            export.WriteRow(
                application.ApplicationNumber,
                application.Student?.FullName ?? application.SubmittedFullNameArabic,
                application.Student?.Phone ?? application.SubmittedPhone,
                application.Course?.CourseNameArabic,
                application.Batch?.BatchCode,
                ApplicationStages.Label(application.Stage),
                ApplicationSources.Label(application.Source),
                application.SubmittedAt.ToString("yyyy-MM-dd HH:mm"),
                application.Enrollment?.RequestNumber,
                application.Enrollment is null ? null : EnrollmentStatuses.Label(application.Enrollment.Status),
                application.Enrollment?.Invoice?.InvoiceNumber);
        }

        var (content, fileName) = export.BuildFile("applications");
        return new ExportFile(content, fileName);
    }

    /// <summary>
    /// The import template for a course. Returns null only when the course exists but is outside the
    /// caller's scope; a missing course still yields the generic template, as before.
    /// </summary>
    public async Task<ExportFile?> BuildImportTemplateAsync(
        int? courseId,
        IReadOnlyCollection<int>? allowedCourseIds,
        CancellationToken ct = default)
    {
        var course = courseId.HasValue
            ? await _db.Courses.AsNoTracking().FirstOrDefaultAsync(c => c.CourseId == courseId.Value, ct)
            : null;

        if (course != null && allowedCourseIds is { } allowed && !allowed.Contains(course.CourseId))
            return null;

        var requiresAcademic = course?.RequiresAcademicDetails == true;

        var headers = new List<string>
        {
            "الاسم بالعربية", "الاسم بالإنجليزية", "الجنس", "الهاتف", "الدولة", "البريد الإلكتروني", "كيف سمعت عنا"
        };
        if (requiresAcademic)
            headers.AddRange(["الجامعة", "الكلية", "التخصص", "المستوى الدراسي"]);

        using var export = new ExcelExport("طلبات الالتحاق", [.. headers]);
        export.WriteSampleRow(
            "محمد أحمد", "Mohammed Ahmed", "ذكر", "0551234567", "السعودية",
            "m.ahmed@example.com", "تسجيل حضوري");

        if (requiresAcademic)
            export.WriteSampleRow("", "", "", "", "", "", "",
                "اسم الجامعة كما هو في النظام", "اسم الكلية كما هو في النظام",
                "اسم التخصص كما هو في النظام", "المستوى الدراسي كما هو في النظام");

        var (content, fileName) = export.BuildFile(
            "applications-import-template", course is null ? null : $"course-{course.CourseId}");
        return new ExportFile(content, fileName);
    }
}
