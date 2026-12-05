using ECert.Data;
using ECert.Models;
using ECert.Services;
using ECert.Services.Options;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ECert.Controllers;

public class PublicCoursesController : Controller
{
    private readonly ECertDbContext _db;
    private readonly BatchCapacityService _capacity;
    private readonly StudentEnrollmentStatusService _enrollmentStatus;
    private readonly IOptions<PublicBaseUrlOptions> _publicBaseUrl;

    public PublicCoursesController(ECertDbContext db, BatchCapacityService capacity,
        StudentEnrollmentStatusService enrollmentStatus, IOptions<PublicBaseUrlOptions> publicBaseUrl)
    {
        _db = db;
        _capacity = capacity;
        _enrollmentStatus = enrollmentStatus;
        _publicBaseUrl = publicBaseUrl;
    }

    [OutputCache(
        PolicyName = "public-page",
        Duration = 300,
        Tags = new[] { "public-courses" },
        VaryByQueryKeys = new[] { "categoryId", "search" })]
    public async Task<IActionResult> Index(int? categoryId, string? search)
    {
        ViewData["CanonicalBaseUrl"] = ResolveBaseUrl();
        ViewBag.Categories = await _db.Categories
            .Where(c => c.IsActive)
            .Include(c => c.Courses.Where(co => co.Status != CourseStatuses.Draft &&
                                                co.Status != CourseStatuses.Archived))
            .ToListAsync();

        ViewBag.CurrentCategoryId = categoryId;
        ViewBag.Search = search;

        var query = _db.Courses
            .Include(c => c.Instructor)
            .Include(c => c.CourseInstructors).ThenInclude(ci => ci.Instructor)
            .Include(c => c.Category)
            .Include(c => c.Batches)
            .Where(c => c.Status != CourseStatuses.Draft && c.Status != CourseStatuses.Archived);

        if (categoryId.HasValue)
            query = query.Where(c => c.CategoryId == categoryId.Value);
        if (!string.IsNullOrWhiteSpace(search))
            query = query.Where(c => (c.CourseNameEnglish != null && c.CourseNameEnglish.Contains(search)) || (c.CourseNameArabic != null && c.CourseNameArabic.Contains(search)) || c.CourseName.Contains(search));

        var courses = await query.OrderByDescending(c => c.CreatedAt).ToListAsync();
        ViewBag.Courses = courses;
        ViewBag.StudentBatchStates = await LoadStudentStatesAsync(courses.SelectMany(c => c.Batches));

        return View();
    }

    [OutputCache(PolicyName = "public-page", Duration = 300, Tags = new[] { "public-courses" })]
    public async Task<IActionResult> Details(int id)
    {
        ViewData["CanonicalBaseUrl"] = ResolveBaseUrl();
        var course = await _db.Courses.Include(c => c.Instructor).Include(c => c.CourseInstructors).ThenInclude(ci => ci.Instructor).Include(c => c.Category).Include(c => c.Fees)
            .Include(c => c.Batches)
            .FirstOrDefaultAsync(c => c.CourseId == id);
        if (course == null || !course.IsPubliclyVisible) return NotFound();

        var publicBatches = course.Batches
            .Where(b => b.Status == BatchStatuses.Open || b.Status == BatchStatuses.Published)
            .OrderBy(b => b.StartDate ?? DateTime.MaxValue)
            .ThenBy(b => b.BatchId)
            .ToList();
        await _capacity.LoadCountersAsync(publicBatches);
        ViewBag.Batches = publicBatches;
        ViewBag.StudentBatchStates = await LoadStudentStatesAsync(publicBatches);

        ViewData["OgImage"] = course.ImageUrl;
        ViewData["OgDescription"] = course.ShortDescription;
        return View(course);
    }

    private async Task<IReadOnlyDictionary<int, ActiveBatchEnrollment>> LoadStudentStatesAsync(
        IEnumerable<CourseBatch> batches)
    {
        var studentId = await CurrentStudentIdAsync();
        if (studentId is null)
            return new Dictionary<int, ActiveBatchEnrollment>();

        var batchIds = batches.Select(b => b.BatchId).Distinct().ToList();
        return await _enrollmentStatus.FindActiveForBatchesAsync(studentId.Value, batchIds);
    }

    private async Task<int?> CurrentStudentIdAsync()
    {
        var auth = await HttpContext.AuthenticateAsync(StudentAuth.Scheme);
        return auth.Succeeded ? auth.Principal?.StudentId() : null;
    }

    private string ResolveBaseUrl() =>
        StructuredData.ResolveBaseUrl(_publicBaseUrl.Value.PublicBaseUrl,
            Request.Scheme, Request.Host.ToString());
}
