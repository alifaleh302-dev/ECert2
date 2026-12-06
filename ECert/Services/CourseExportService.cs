using System.Security.Claims;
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

    public async Task<ExportFile> ExportAsync(ClaimsPrincipal? user = null, CancellationToken ct = default)
    {
        var query = _db.Courses
            .AsNoTracking()
            .Include(c => c.Category)
            .Include(c => c.Batches).ThenInclude(b => b.CourseInstructors).ThenInclude(ci => ci.Instructor)
            .Where(c => !c.IsDeleted);
        if (user is not null)
            query = query.InScope(user);
        var courses = await query.OrderByDescending(c => c.CreatedAt).ToListAsync(ct);

        using var export = new ExcelExport("الدورات",
            "اسم الدورة (عربي)", "اسم الدورة (إنجليزي)", "الفئة", "المدربون", "السعر",
            "نوع الخصم", "قيمة الخصم", "الحالة",
            "مميزة", "تتطلب بيانات أكاديمية", "الوصف المختصر", "الوصف الكامل", "الأهداف", "المحتوى");

        foreach (var course in courses)
        {
            export.WriteRow(
                course.CourseNameArabic ?? course.CourseName,
                course.CourseNameEnglish ?? course.CourseName,
                course.Category?.CategoryName,
                course.InstructorNamesDisplay,
                course.NextBatch?.Price ?? 0m,
                course.NextBatch?.DiscountType,
                course.NextBatch?.DiscountValue ?? 0m,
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
            .ColumnWidth(11, 34).ColumnWidth(12, 34).ColumnWidth(13, 34).ColumnWidth(14, 40);

        var (content, fileName) = export.BuildFile("courses");
        return new ExportFile(content, fileName);
    }
}
