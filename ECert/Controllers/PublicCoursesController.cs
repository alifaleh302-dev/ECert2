using ECert.Data;
using ECert.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ECert.Controllers;

public class PublicCoursesController : Controller
{
    private readonly ECertDbContext _db;
    private readonly ECert.Services.BatchCapacityService _capacity;

    public PublicCoursesController(ECertDbContext db, ECert.Services.BatchCapacityService capacity)
    {
        _db = db;
        _capacity = capacity;
    }

    public async Task<IActionResult> Index(int? categoryId, string? search)
    {
        ViewBag.Categories = await _db.Categories
            .Where(c => c.IsActive)
            .Include(c => c.Courses.Where(co => co.Status == "OpenForRegistration" || co.Status == "Published" || co.Status == "InProgress" || co.Status == "Completed"))
            .ToListAsync();

        ViewBag.CurrentCategoryId = categoryId;
        ViewBag.Search = search;

        var query = _db.Courses.Include(c => c.Instructor).Include(c => c.CourseInstructors).ThenInclude(ci => ci.Instructor).Include(c => c.Category)
            .Where(c => c.Status == "OpenForRegistration" || c.Status == "Published" || c.Status == "InProgress" || c.Status == "Completed");

        if (categoryId.HasValue)
            query = query.Where(c => c.CategoryId == categoryId.Value);
        if (!string.IsNullOrWhiteSpace(search))
            query = query.Where(c => (c.CourseNameEnglish != null && c.CourseNameEnglish.Contains(search)) || (c.CourseNameArabic != null && c.CourseNameArabic.Contains(search)) || c.CourseName.Contains(search));

        ViewBag.Courses = await query.OrderByDescending(c => c.CreatedAt).ToListAsync();

        return View();
    }

    public async Task<IActionResult> Details(int id)
    {
        var course = await _db.Courses.Include(c => c.Instructor).Include(c => c.CourseInstructors).ThenInclude(ci => ci.Instructor).Include(c => c.Category).Include(c => c.Fees)
            .Include(c => c.Batches)
            .FirstOrDefaultAsync(c => c.CourseId == id);
        if (course == null || course.Status == "Draft" || course.Status == "Archived") return NotFound();

        var publicBatches = course.Batches
            .Where(b => b.Status == BatchStatuses.Open || b.Status == BatchStatuses.Published)
            .OrderBy(b => b.StartDate ?? DateTime.MaxValue)
            .ToList();
        await _capacity.LoadCountersAsync(publicBatches);
        ViewBag.Batches = publicBatches;

        ViewData["OgImage"] = course.ImageUrl;
        ViewData["OgDescription"] = course.ShortDescription;
        return View(course);
    }
}
