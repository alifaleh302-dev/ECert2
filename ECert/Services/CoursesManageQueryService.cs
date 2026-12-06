using System.Security.Claims;
using ECert.Data;
using ECert.Models;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

/// <summary>The picker lists the course create/edit forms render.</summary>
public sealed record CourseFormOptions(
    List<Category> Categories,
    List<Instructor> Instructors,
    List<CertificateDesign> CertificateDesigns);

/// <summary>A course loaded with everything the edit form needs, plus its picker options.</summary>
public sealed record CourseEditReadModel(Course Course, CourseFormOptions Options);

/// <summary>
/// Read side of the course admin screens: the searchable index and the create/edit form data.
/// </summary>
public class CoursesManageQueryService
{
    private readonly ECertDbContext _db;

    public CoursesManageQueryService(ECertDbContext db) => _db = db;

    public async Task<List<Course>> GetIndexAsync(string? search, ClaimsPrincipal? user = null,
        CancellationToken ct = default)
    {
        var query = IncludeCourseInstructors(
            _db.Courses.Where(c => !c.IsDeleted).Include(c => c.Category).Include(c => c.Registrations).Include(c => c.Batches));
        if (user is not null)
            query = query.InScope(user);

        if (!string.IsNullOrEmpty(search))
        {
            query = query.Where(c =>
                (c.CourseNameArabic != null && c.CourseNameArabic.Contains(search)) ||
                (c.CourseNameEnglish != null && c.CourseNameEnglish.Contains(search)) ||
                c.CourseName.Contains(search));
        }

        return await query.OrderByDescending(c => c.CreatedAt).ToListAsync(ct);
    }

    public async Task<CourseFormOptions> GetFormOptionsAsync(CancellationToken ct = default)
    {
        var categories = await _db.Categories.Where(c => c.IsActive).ToListAsync(ct);
        var instructors = await _db.Instructors.Where(i => i.IsActive).ToListAsync(ct);
        var certificateDesigns = await _db.CertificateDesigns
            .OrderByDescending(d => d.IsPublished)
            .ThenBy(d => d.Name)
            .ToListAsync(ct);

        return new CourseFormOptions(categories, instructors, certificateDesigns);
    }

    public async Task<CourseEditReadModel?> GetEditAsync(int id, ClaimsPrincipal? user = null,
        CancellationToken ct = default)
    {
        IQueryable<Course> query = _db.Courses
            .Include(c => c.Instructor)
            .Include(c => c.CourseInstructors).ThenInclude(ci => ci.Instructor)
            .Include(c => c.Partners)
            .Include(c => c.Fees)
            .Where(c => c.CourseId == id && !c.IsDeleted);
        if (user is not null)
            query = query.InScope(user);
        var course = await query.FirstOrDefaultAsync(ct);
        if (course == null) return null;

        course.SelectedInstructorIds = course.CourseInstructors
            .OrderBy(ci => ci.SortOrder)
            .ThenBy(ci => ci.CourseInstructorId)
            .Select(ci => ci.InstructorId)
            .Distinct()
            .ToList();
        if (course.SelectedInstructorIds.Count == 0 && course.InstructorId > 0)
            course.SelectedInstructorIds.Add(course.InstructorId);
        course.PartnerRows = course.Partners
            .OrderBy(p => p.SortOrder)
            .ThenBy(p => p.CoursePartnerId)
            .Select(p => new CoursePartnerFormRow { Name = p.Name })
            .ToList();
        course.CertificateFeeAmount = course.CertificateFee?.Amount ?? 0;
        course.CertificateFeeName = course.CertificateFee?.Name;
        course.CertificateFeeDescription = course.CertificateFee?.Description;

        return new CourseEditReadModel(course, await GetFormOptionsAsync(ct));
    }

    private static IQueryable<Course> IncludeCourseInstructors(IQueryable<Course> query)
        => query.Include(c => c.Instructor)
            .Include(c => c.CourseInstructors)
            .ThenInclude(ci => ci.Instructor);
}
