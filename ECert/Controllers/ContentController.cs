using ECert.Data;
using ECert.Models;
using ECert.Models.ViewModels;
using ECert.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ECert.Controllers;

/// <summary>
/// The single editorial workspace. It owns the content lifecycle, tags and the
/// audit trail for every status change.
/// </summary>
[Authorize]
[Route("Content")]
public class ContentController : Controller
{
    private const long MaxCoverBytes = 5 * 1024 * 1024;
    private static readonly string[] AllowedImageExtensions = { ".jpg", ".jpeg", ".png", ".webp", ".gif" };

    private readonly ECertDbContext _db;
    private readonly IContentQueryService _content;
    private readonly ContentWorkflowService _workflow;
    private readonly ContentTaxonomyService _taxonomy;
    private readonly AuditLogService _audit;
    private readonly IWebHostEnvironment _env;

    public ContentController(
        ECertDbContext db,
        IContentQueryService content,
        ContentWorkflowService workflow,
        ContentTaxonomyService taxonomy,
        AuditLogService audit,
        IWebHostEnvironment env)
    {
        _db = db;
        _content = content;
        _workflow = workflow;
        _taxonomy = taxonomy;
        _audit = audit;
        _env = env;
    }

    private bool CanManage => User.HasPermission(AdminPermissions.ManageContent);
    private bool CanView => CanManage || User.HasPermission(AdminPermissions.ViewContent);
    private string UserName => User.Identity?.Name ?? string.Empty;

    [HttpGet("")]
    public async Task<IActionResult> Index(
        string? search, string? status, bool? isPinned, DateTime? from, DateTime? to,
        int page = 1, int pageSize = PagedResult<ContentItem>.DefaultPageSize,
        CancellationToken ct = default)
    {
        if (!CanView) return Forbid();

        var query = new ContentQuery(Search: search, Status: status, IsPinned: isPinned, From: from, To: to);

        var size = PagedResult<ContentItem>.NormalizePageSize(pageSize);
        var total = await _content.CountAdminItemsAsync(query, ct);
        var totalPages = PagedResult<ContentItem>.TotalPagesFor(total, size);
        var current = PagedResult<ContentItem>.NormalizePage(page);
        if (totalPages > 0 && current > totalPages) current = totalPages;

        var items = await _content.GetAdminItemsAsync(
            query with { Take = size, Skip = (current - 1) * size }, ct);

        ViewBag.Pager = new PagedResult<ContentItem>(items, current, size, total);
        return View(new ContentIndexViewModel
        {
            Items = items,
            Search = search,
            Status = status,
            IsPinned = isPinned,
            From = from,
            To = to,
            CanManage = CanManage
        });
    }

    [HttpGet("Analytics")]
    public async Task<IActionResult> Analytics(CancellationToken ct = default)
    {
        if (!CanView) return Forbid();

        ViewData["Title"] = "تحليلات المحتوى";
        ViewData["PageIcon"] = "bi-bar-chart-line";
        ViewData["PageDesc"] = "القراءات ومعدل القراءة وأكثر المحتوى تفاعلاً";

        return View(await _content.GetAnalyticsAsync(ct));
    }

    [HttpGet("Details/{id:int}")]
    public async Task<IActionResult> Details(int id, CancellationToken ct = default)
    {
        if (!CanView) return Forbid();
        var item = await _content.GetByIdAsync(id, ct);
        if (item is null) return NotFound();
        ViewData["CanManage"] = CanManage;
        return View(item);
    }

    [HttpGet("Create")]
    public async Task<IActionResult> Create(CancellationToken ct = default)
    {
        if (!CanManage) return Forbid();
        var model = new ContentEditViewModel();
        return View(model);
    }

    [HttpPost("Create")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(
        ContentEditViewModel model, IFormFile? cover, string? submitAction, CancellationToken ct = default)
    {
        if (!CanManage) return Forbid();

        if (model.MediaComposer)
        {
            // New composer posts are public and need no editorial metadata from the browser.
            model.IsPinned = false;
            model.Slug = null;
            model.Summary = null;
            model.CoverImageUrl = null;
            model.TagIds.Clear();
            model.NewTags = null;
            model.PublishAt = null;
            model.ExpireAt = null;
        }

        ValidateForm(model);
        var coverError = ValidateCover(cover);
        if (coverError is not null) ModelState.AddModelError(nameof(model.CoverImageUrl), coverError);
        if (!ModelState.IsValid)
        {
            return View(model);
        }

        var item = new ContentItem
        {
            Title = model.Title.Trim(),
            Summary = string.IsNullOrWhiteSpace(model.Summary) ? null : model.Summary.Trim(),
            Body = model.Body,
            BodyMarkup = model.BodyMarkup,
            CoverImageUrl = string.IsNullOrWhiteSpace(model.CoverImageUrl) ? null : model.CoverImageUrl.Trim(),
            Status = ContentStatuses.Draft,
            IsPinned = model.IsPinned,
            PublishAt = model.PublishAt,
            ExpireAt = model.ExpireAt,
            Author = UserName,
            CreatedAt = DateTime.Now
        };

        if (cover is not null && cover.Length > 0)
            item.CoverImageUrl = await SaveCoverAsync(cover);

        item.Slug = await _taxonomy.EnsureUniqueContentSlugAsync(model.Slug, item.Title, null, ct);

        _db.ContentItems.Add(item);
        await _db.SaveChangesAsync();

        await _taxonomy.ApplyTagsAsync(item, model.TagIds, model.NewTags, ct);
        await _audit.LogAsync(UserName, "Create", "ContentItem", item.Id, null, item.Status);

        if (string.Equals(submitAction, "review", StringComparison.Ordinal))
        {
            var result = await _workflow.RequestReviewAsync(item.Id, UserName, ct);
            if (result.Error is not null) TempData["Error"] = result.Error;
            else TempData["Success"] = "تم حفظ المحتوى وإرساله للمراجعة.";
        }
        else
        {
            TempData["Success"] = "تم حفظ المسودة.";
        }

        return RedirectToAction(nameof(Details), new { id = item.Id });
    }

    [HttpGet("Edit/{id:int}")]
    public async Task<IActionResult> Edit(int id, CancellationToken ct = default)
    {
        if (!CanManage) return Forbid();
        var item = await _content.GetByIdAsync(id, ct);
        if (item is null) return NotFound();

        var model = ToEditModel(item);
        return View(model);
    }

    [HttpPost("Edit/{id:int}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(
        int id, ContentEditViewModel model, IFormFile? cover, string? submitAction, CancellationToken ct = default)
    {
        if (!CanManage) return Forbid();
        var item = await _db.ContentItems
            .Include(c => c.Tags).ThenInclude(t => t.ContentTag)
            .FirstOrDefaultAsync(c => c.Id == id, ct);
        if (item is null) return NotFound();

        model.Id = id;
        if (model.MediaComposer)
        {
            model.Status = item.Status;
            model.CoverImageUrl = model.RemoveCover ? null : item.CoverImageUrl;
        }
        ValidateForm(model);
        var coverError = ValidateCover(cover);
        if (coverError is not null) ModelState.AddModelError(nameof(model.CoverImageUrl), coverError);
        if (!ModelState.IsValid)
        {
            return View(model);
        }

        item.Title = model.Title.Trim();
        if (model.BodyMarkup is not null || !string.Equals(item.Body, model.Body, StringComparison.Ordinal))
            item.BodyMarkup = model.BodyMarkup;
        item.Body = model.Body;
        item.UpdatedAt = DateTime.Now;

        if (cover is not null && cover.Length > 0)
            item.CoverImageUrl = await SaveCoverAsync(cover);
        else if (model.MediaComposer && model.RemoveCover)
            item.CoverImageUrl = null;
        else if (!model.MediaComposer)
            item.CoverImageUrl = string.IsNullOrWhiteSpace(model.CoverImageUrl) ? null : model.CoverImageUrl.Trim();

        // The simplified editor preserves legacy tags, summary, and the public permalink.
        if (!model.MediaComposer)
        {
            item.Summary = string.IsNullOrWhiteSpace(model.Summary) ? null : model.Summary.Trim();
            item.IsPinned = model.IsPinned;
            item.PublishAt = model.PublishAt;
            item.ExpireAt = model.ExpireAt;
            item.Slug = await _taxonomy.EnsureUniqueContentSlugAsync(model.Slug, item.Title, item.Id, ct);
            await _taxonomy.ApplyTagsAsync(item, model.TagIds, model.NewTags, ct);
        }

        await _db.SaveChangesAsync();
        await _audit.LogAsync(UserName, "Update", "ContentItem", item.Id, null, item.Title);

        if (string.Equals(submitAction, "review", StringComparison.Ordinal))
        {
            var result = await _workflow.RequestReviewAsync(item.Id, UserName, ct);
            if (result.Error is not null) TempData["Error"] = result.Error;
            else TempData["Success"] = "تم حفظ المحتوى وإرساله للمراجعة.";
        }
        else
        {
            TempData["Success"] = "تم تحديث المحتوى.";
        }

        return RedirectToAction(nameof(Details), new { id = item.Id });
    }

    [HttpPost("SubmitForReview/{id:int}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SubmitForReview(int id, CancellationToken ct = default)
    {
        if (!CanManage) return Forbid();
        var result = await _workflow.SubmitForReviewAsync(id, UserName, ct);
        return FinishWorkflow(result, id, "تم إرسال المحتوى للمراجعة.");
    }

    [HttpPost("Approve/{id:int}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Approve(int id, CancellationToken ct = default)
    {
        if (!CanManage) return Forbid();
        var result = await _workflow.ApproveAsync(id, UserName, ct);
        return FinishWorkflow(result, id, "تم اعتماد المحتوى ونشره.");
    }

    [HttpPost("ReturnToDraft/{id:int}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ReturnToDraft(int id, CancellationToken ct = default)
    {
        if (!CanManage) return Forbid();
        var result = await _workflow.ReturnToDraftAsync(id, UserName, ct);
        return FinishWorkflow(result, id, "أُعيد المحتوى إلى المسودة.");
    }

    [HttpPost("Schedule/{id:int}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Schedule(int id, DateTime? publishAt, CancellationToken ct = default)
    {
        if (!CanManage) return Forbid();
        var result = await _workflow.ScheduleAsync(id, publishAt, UserName, ct);
        return FinishWorkflow(result, id, "تم جدولة المحتوى.");
    }

    [HttpPost("PublishNow/{id:int}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> PublishNow(int id, CancellationToken ct = default)
    {
        if (!CanManage) return Forbid();
        var result = await _workflow.PublishNowAsync(id, UserName, ct);
        return FinishWorkflow(result, id, "تم نشر المحتوى.");
    }

    [HttpPost("Unpublish/{id:int}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Unpublish(int id, CancellationToken ct = default)
    {
        if (!CanManage) return Forbid();
        var result = await _workflow.UnpublishAsync(id, UserName, ct);
        return FinishWorkflow(result, id, "تم إلغاء نشر المحتوى.");
    }

    [HttpPost("Archive/{id:int}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Archive(int id, CancellationToken ct = default)
    {
        if (!CanManage) return Forbid();
        var result = await _workflow.ArchiveAsync(id, UserName, ct);
        return FinishWorkflow(result, id, "تم أرشفة المحتوى.");
    }

    [HttpPost("Restore/{id:int}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Restore(int id, CancellationToken ct = default)
    {
        if (!CanManage) return Forbid();
        var result = await _workflow.RestoreAsync(id, UserName, ct);
        return FinishWorkflow(result, id, "أُعيد المحتوى إلى المسودة.");
    }

    private IActionResult FinishWorkflow(ContentWorkflowResult result, int id, string successMessage)
    {
        if (!result.Found) return NotFound();
        if (result.Error is not null) TempData["Error"] = result.Error;
        else TempData["Success"] = successMessage;
        return RedirectToAction(nameof(Details), new { id });
    }

    private void ValidateForm(ContentEditViewModel model)
    {
        if (!string.IsNullOrEmpty(model.BodyMarkup))
        {
            var formatted = ContentFormatting.Parse(model.BodyMarkup);
            if (formatted is null)
                ModelState.AddModelError(nameof(model.Body), "تعذّر حفظ تنسيق النص. راجع الروابط والتنسيق ثم أعد المحاولة.");
            else
            {
                model.Body = formatted.Text;
                model.BodyMarkup = formatted.Markup;
            }
        }
        if (!model.MediaComposer && model.PublishAt.HasValue && model.ExpireAt.HasValue && model.ExpireAt <= model.PublishAt)
            ModelState.AddModelError(nameof(model.ExpireAt), "تاريخ الانتهاء يجب أن يكون بعد تاريخ النشر.");
    }

    private static ContentEditViewModel ToEditModel(ContentItem item) => new()
    {
        Id = item.Id,
        Title = item.Title,
        Slug = item.Slug,
        Summary = item.Summary,
        Body = item.Body,
        BodyMarkup = item.BodyMarkup,
        CoverImageUrl = item.CoverImageUrl,
        TagIds = item.Tags.Select(t => t.ContentTagId).ToList(),
        IsPinned = item.IsPinned,
        PublishAt = item.PublishAt,
        ExpireAt = item.ExpireAt,
        Status = item.Status
    };

    private static string? ValidateCover(IFormFile? cover)
    {
        if (cover is null || cover.Length == 0) return null;
        if (cover.Length > MaxCoverBytes) return "حجم الصورة يجب ألا يتجاوز 5 ميجابايت.";
        var extension = Path.GetExtension(cover.FileName).ToLowerInvariant();
        return AllowedImageExtensions.Contains(extension) ? null : "صيغة الصورة غير مدعومة.";
    }

    private async Task<string> SaveCoverAsync(IFormFile cover)
    {
        var webRoot = _env.WebRootPath ?? Path.Combine(Directory.GetCurrentDirectory(), "wwwroot");
        var uploadsDir = Path.Combine(webRoot, "uploads", "content");
        Directory.CreateDirectory(uploadsDir);
        var fileName = $"{Guid.NewGuid():N}{Path.GetExtension(cover.FileName).ToLowerInvariant()}";
        var filePath = Path.Combine(uploadsDir, fileName);
        await using var stream = new FileStream(filePath, FileMode.Create);
        await cover.CopyToAsync(stream);
        return $"/uploads/content/{fileName}";
    }
}
