using ECert.Models;
using ECert.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ECert.Controllers;

/// <summary>
/// Compatibility shim for the retired «الأخبار» tab. News is now one content type inside the unified
/// content workspace.
/// </summary>
[Authorize]
public class NewsManageController : Controller
{
    private bool HasLegacyAccess =>
        User.IsSuperAdmin() ||
        User.HasAnyPermission(
            AdminPermissions.ManageNews,
            AdminPermissions.ManageContent,
            AdminPermissions.ViewContent);

    public IActionResult Index()
    {
        if (!HasLegacyAccess) return Forbid();
        return Redirect("/Content" + Request.QueryString.Value);
    }

    [HttpGet]
    public IActionResult Create()
    {
        if (!HasLegacyAccess) return Forbid();
        return Redirect("/Content/Create");
    }

    [HttpGet]
    public IActionResult Edit(int id)
    {
        if (!HasLegacyAccess) return Forbid();
        return Redirect($"/Content/Edit/{id}");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult Create(Post post) => RedirectToContent();

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult Edit(Post post) => RedirectToContent();

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult Publish(int id) => RedirectToContent();

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult Unpublish(int id) => RedirectToContent();

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult Delete(int id) => RedirectToContent();

    private IActionResult RedirectToContent()
    {
        if (!HasLegacyAccess) return Forbid();
        return Redirect("/Content");
    }
}
