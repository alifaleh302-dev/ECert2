using ECert.Data;
using ECert.Models;
using ECert.Services;
using ECert.Services.Options;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ECert.Controllers;

public class HomeController : Controller
{
    private readonly ECertDbContext _db;
    private readonly IOptions<PublicBaseUrlOptions> _publicBaseUrl;

    public HomeController(ECertDbContext db, IOptions<PublicBaseUrlOptions> publicBaseUrl)
    {
        _db = db;
        _publicBaseUrl = publicBaseUrl;
    }

    [OutputCache(PolicyName = "public-page", Duration = 300, Tags = new[] { "public-home" })]
    public async Task<IActionResult> Index()
    {
        ViewData["CanonicalBaseUrl"] = StructuredData.ResolveBaseUrl(
            _publicBaseUrl.Value.PublicBaseUrl, Request.Scheme, Request.Host.ToString());

        // CMS Data
        ViewBag.Slides = await _db.HeroSlides.Where(s => s.IsActive).OrderBy(s => s.SortOrder).ToListAsync();
        ViewBag.AnimatedTexts = await _db.HeroAnimatedTexts.Where(t => t.IsActive).OrderBy(t => t.SortOrder).Select(t => t.Text).ToListAsync();
        ViewBag.Sections = await _db.HomepageSections.Where(s => s.IsVisible).OrderBy(s => s.SortOrder).ToListAsync();
        ViewBag.StatCards = await _db.StatCards.Where(s => s.IsActive).OrderBy(s => s.SortOrder).ToListAsync();
        ViewBag.SocialLinks = await _db.SocialLinks.Where(s => s.IsActive).OrderBy(s => s.SortOrder).ToListAsync();
        ViewBag.ContactInfo = await _db.ContactInfos.FirstOrDefaultAsync();
        ViewBag.Theme = await _db.ThemeSettings.FirstOrDefaultAsync() ?? new ThemeSetting();
        ViewBag.SiteSettings = await _db.SiteSettings.ToListAsync();

        // Categories with course counts
        // Keep this as a public model type. Razor enumerates ViewBag values dynamically;
        // anonymous projections make their properties inaccessible at runtime.
        ViewBag.Categories = await _db.Categories
            .Where(c => c.IsActive)
            .Include(c => c.Courses.Where(x => x.Status == CourseStatuses.Published && !x.IsDeleted))
            .ToListAsync();

        // Latest courses
        ViewBag.LatestCourses = await _db.Courses
            .Include(c => c.Category)
            .Include(c => c.Batches).ThenInclude(b => b.CourseInstructors).ThenInclude(ci => ci.Instructor)
            .Include(c => c.Batches).ThenInclude(b => b.Fees)
            .Where(c => c.Status == CourseStatuses.Published && !c.IsDeleted)
            .OrderByDescending(c => c.CreatedAt).Take(6).ToListAsync();

        // Latest news
        ViewBag.LatestNews = await _db.Posts
            .Where(p => p.Status == "Published" && p.PostType == "News")
            .OrderByDescending(p => p.PublishedAt).Take(3).ToListAsync();

        // Instructors
        ViewBag.Instructors = await _db.Instructors
            .Where(i => i.IsActive)
            .Take(4).ToListAsync();

        // Dynamic Statistics
        ViewBag.StatsCourses = await _db.Courses.CountAsync(c => c.Status != "Archived" && c.Status != "Draft");
        ViewBag.StatsInstructors = await _db.Instructors.CountAsync(i => i.IsActive);
        ViewBag.StatsTrainees = await _db.Registrations.CountAsync();
        ViewBag.StatsCertificates = await _db.Certificates.CountAsync();

        return View();
    }

    public IActionResult About() => View();
    public IActionResult Contact() => View();
    public IActionResult AccessDenied() => View("AccessDenied");

    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public IActionResult Error() => View();
}
