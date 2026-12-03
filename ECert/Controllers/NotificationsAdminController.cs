using ECert.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ECert.Controllers;

/// <summary>Entry point for notification templates, preferences and delivery. The full editor arrives with the notification module.</summary>
[Authorize]
public class NotificationsAdminController : Controller
{
    public IActionResult Index()
    {
        if (!User.CanAccessSection("Notifications")) return Forbid();

        ViewData["Title"] = "الإشعارات";
        ViewData["PageIcon"] = "bi-bell";
        ViewData["PageDesc"] = "قوالب الإشعارات وتفضيلات الطلاب وقنوات التسليم وصندوق الوارد";
        return View();
    }
}
