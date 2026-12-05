using ECert.Data;
using ECert.Services.Excel;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

/// <summary>
/// Builds the courses workbook. Column order matches the import template so an export can be
/// re-imported without editing its header row.
/// </summary>
public class CourseExportService
{
    private readonly ECertDbContext _db;

    public CourseExportService(ECertDbContext db) => _db = db;

    public async Task<ExportFile> ExportAsync(CancellationToken ct = default)
    {
        var courses = await _db.Courses
            .AsNoTracking()
            .Include(c => c.Category)
            .Include(c => c.Instructor)
            .Include(c => c.CourseInstructors).ThenInclude(ci => ci.Instructor)
            .OrderByDescending(c => c.CreatedAt)
            .ToListAsync(ct);

        using var export = new ExcelExport("الدورات",
            "اسم الدورة (عربي)", "اسم الدورة (إنجليزي)", "الفئة", "المدربون", "السعر",
            "نوع الخصم", "قيمة الخصم", "تاريخ البداية", "تاريخ النهاية", "المكان", "الحالة",
            "مميزة", "تتطلب بيانات أكاديمية", "الوصف المختصر", "الوصف الكامل", "الأهداف", "المحتوى");

        foreach (var course in courses)
        {
            export.WriteRow(
                course.CourseNameArabic ?? course.CourseName,
                course.CourseNameEnglish ?? course.CourseName,
                course.Category?.CategoryName,
                course.InstructorNamesDisplay,
                course.Price,
                course.DiscountType,
                course.DiscountValue,
                ExcelLabels.Date(course.StartDate),
                ExcelLabels.Date(course.EndDate),
                course.Location,
                ExcelLabels.CourseStatus(course.Status),
                ExcelLabels.Boolean(course.IsFeatured),
                ExcelLabels.Boolean(course.RequiresAcademicDetails),
                course.ShortDescription,
                course.FullDescription,
                course.Objectives,
                course.Content);
        }

        export
            .ColumnWidth(1, 40).ColumnWidth(2, 34)
            .ColumnWidth(14, 34).ColumnWidth(15, 34).ColumnWidth(16, 34).ColumnWidth(17, 40);

        var (content, fileName) = export.BuildFile("courses");
        return new ExportFile(content, fileName);
    }
}
