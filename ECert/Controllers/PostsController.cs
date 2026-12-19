using ECert.Models;
using ECert.Models.ViewModels;
using ECert.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OutputCaching;

namespace ECert.Controllers;

/// <summary>
/// Public reading surface for published editorial content. The same <see cref="IContentQueryService"/>
/// that feeds the admin workspace decides what is visible here.
/// </summary>
public class PostsController : Controller
{
    private readonly IContentQueryService _content;

    public PostsController(IContentQueryService content) => _content = content;

    [OutputCache(
        PolicyName = "public-page",
        Duration = 300,
        Tags = new[] { "public-posts" },
        VaryByQueryKeys = new[] { "search" })]
    public async Task<IActionResult> Index(string? search, CancellationToken ct = default)
    {
        var items = await _content.GetPublicAsync(search, take: 100, ct: ct);
        return View(new PublicContentListViewModel
        {
            Items = items,
            Search = search
        });
    }

    [OutputCache(PolicyName = "public-page", Duration = 300, Tags = new[] { "public-posts" })]
    public async Task<IActionResult> Details(string id, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(id)) return NotFound();

        ContentItem? item;
        if (int.TryParse(id, out var numericId))
        {
            // Old links carry the legacy PostId. New content uses a slug, so an integer is first
            // resolved through LegacyPostId and only then as a content id.
            item = await _content.GetByLegacyPostIdAsync(numericId, ct);
            if (item is null) item = await _content.GetByIdAsync(numericId, ct);
        }
        else
        {
            item = await _content.GetBySlugAsync(id, ct);
        }

        if (item is null) return NotFound();

        if (!ContentStatuses.IsLive(item.Status, item.PublishAt, item.ExpireAt, DateTime.Now))
            return NotFound();

        return View(item);
    }
}
