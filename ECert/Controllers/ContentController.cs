using ECert.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ECert.Controllers;

/// <summary>Entry point for the editorial content workspace. The full editor arrives with the content module.</summary>
[Authorize]
public class ContentController : Controller
{
    public IActionResult Index()
    {
        if (!User.CanAccessSection("Content")) return Forbid();

        ViewData["Title"] = "المحتوى";
        ViewData["PageIcon"] = "bi-collection";
        ViewData["PageDesc"] = "إدارة الأخبار والإعلانات والتنبيهات والمقالات والفعاليات";
        return View();
    }
}
