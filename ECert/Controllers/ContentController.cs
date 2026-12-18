using ECert.Data;
using ECert.Models;
using ECert.Models.ViewModels;
using ECert.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ECert.Controllers;

/// <summary>
/// The single editorial workspace. It owns the content lifecycle, the category/tag taxonomy and the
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
    private readonly ContentCategoryService _categories;
    private readonly ContentTaxonomyService _taxonomy;
    private readonly AuditLogService _audit;
    private readonly IWebHostEnvironment _env;

    public ContentController(
        ECertDbContext db,
        IContentQueryService content,
        ContentWorkflowService workflow,
        ContentCategoryService categories,
        ContentTaxonomyService taxonomy,
        AuditLogService audit,
        IWebHostEnvironment env)
    {
        _db = db;
        _content = content;
        _workflow = workflow;
        _categories = categories;
        _taxonomy = taxonomy;
        _audit = audit;
        _env = env;
    }

    private bool CanManage => User.HasPermission(AdminPermissions.ManageContent);
    private bool CanView => CanManage || User.HasPermission(AdminPermissions.ViewContent);
    private string UserName => User.Identity?.Name ?? string.Empty;

    [HttpGet("")]
    public async Task<IActionResult> Index(
        string? search, string? type, string? status, string? audienceType,
        int? categoryId, bool? isPinned, DateTime? from, DateTime? to,
        int page = 1, int pageSize = PagedResult<ContentItem>.DefaultPageSize,
        CancellationToken ct = default)
    {
        if (!CanView) return Forbid();

        var query = new ContentQuery(
            Search: search, Type: type, Status: status, AudienceType: audienceType,
            CategoryId: categoryId, IsPinned: isPinned, From: from, To: to);

        var size = PagedResult<ContentItem>.NormalizePageSize(pageSize);
        var total = await CountAdminItemsAsync(query, ct);
        var totalPages = PagedResult<ContentItem>.TotalPagesFor(total, size);
        var current = PagedResult<ContentItem>.NormalizePage(page);
        if (totalPages > 0 && current > totalPages) current = totalPages;

        var items = await _content.GetAdminItemsAsync(
            query with { Take = size, Skip = (current - 1) * size }, ct);
        var categories = await _db.ContentCategories.AsNoTracking()
            .OrderBy(c => c.SortOrder).ThenBy(c => c.Name).ToListAsync(ct);

        ViewBag.Pager = new PagedResult<ContentItem>(items, current, size, total);
        return View(new ContentIndexViewModel
        {
            Items = items,
            Categories = categories,
            Search = search,
            Type = type,
            Status = status,
            AudienceType = audienceType,
            CategoryId = categoryId,
            IsPinned = isPinned,
            From = from,
            To = to,
            CanManage = CanManage
        });
    }

    /// <summary>
    /// Mirrors <see cref="IContentQueryService.GetAdminItemsAsync"/>'s filters to count the result
    /// set; the read-side contract exposes no count yet.
    /// </summary>
    private async Task<int> CountAdminItemsAsync(ContentQuery query, CancellationToken ct)
    {
        var items = _db.ContentItems.AsNoTracking().AsQueryable();

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            items = items.Where(c => c.Title.Contains(term) ||
                                     (c.Summary != null && c.Summary.Contains(term)) ||
                                     (c.Body != null && c.Body.Contains(term)));
        }

        if (!string.IsNullOrWhiteSpace(query.Type))
            items = items.Where(c => c.Type == query.Type);

        if (!string.IsNullOrWhiteSpace(query.Status))
            items = items.Where(c => c.Status == query.Status);

        if (!string.IsNullOrWhiteSpace(query.AudienceType))
            items = items.Where(c => c.AudienceType == query.AudienceType);

        if (query.AudienceId is not null)
            items = items.Where(c => c.AudienceId == query.AudienceId);

        if (query.IsPinned is not null)
            items = items.Where(c => c.IsPinned == query.IsPinned);

        if (query.CategoryId is int categoryId)
        {
            var categorySlug = ContentCategoryTags.Slug(categoryId);
            items = items.Where(c => c.Tags.Any(t => t.ContentTag != null && t.ContentTag.Slug == categorySlug));
        }

        if (query.From is DateTime from)
            items = items.Where(c => c.CreatedAt >= from.Date);

        if (query.To is DateTime to)
        {
            var exclusive = to.Date.AddDays(1);
            items = items.Where(c => c.CreatedAt < exclusive);
        }

        return await items.CountAsync(ct);
    }

    [HttpGet("Analytics")]
    public async Task<IActionResult> Analytics(CancellationToken ct = default)
    {
        if (!CanView) return Forbid();

        ViewData["Title"] = "تحليلات المحتوى";
        ViewData["PageIcon"] = "bi-bar-chart-line";
        ViewData["PageDesc"] = "القراءات ومعدل القراءة وأكثر المحتوى تفاعلاً وتوزّع الجمهور";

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
        await FillOptionsAsync(model, ct);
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
            model.Type = ContentTypes.Announcement;
            model.AudienceType = ContentAudienceTypes.All;
            model.Priority = ContentPriorities.Normal;
            model.IsPinned = false;
            model.Slug = null;
            model.Summary = null;
            model.CoverImageUrl = null;
            model.CategoryId = null;
            model.TagIds.Clear();
            model.NewTags = null;
            model.PublishAt = null;
            model.ExpireAt = null;
        }

        await ValidateFormAsync(model, ct);
        var coverError = ValidateCover(cover);
        if (coverError is not null) ModelState.AddModelError(nameof(model.CoverImageUrl), coverError);
        if (!ModelState.IsValid)
        {
            await FillOptionsAsync(model, ct);
            return View(model);
        }

        var item = new ContentItem
        {
            Type = model.Type,
            Title = model.Title.Trim(),
            Summary = string.IsNullOrWhiteSpace(model.Summary) ? null : model.Summary.Trim(),
            Body = model.Body,
            BodyMarkup = model.BodyMarkup,
            CoverImageUrl = string.IsNullOrWhiteSpace(model.CoverImageUrl) ? null : model.CoverImageUrl.Trim(),
            Status = ContentStatuses.Draft,
            Priority = model.Priority,
            IsPinned = model.IsPinned,
            AudienceType = model.AudienceType,
            AudienceId = ResolveAudienceId(model),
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

        await _taxonomy.ApplyTaxonomyAsync(item, model.CategoryId, model.TagIds, model.NewTags, ct);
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
        await FillOptionsAsync(model, ct);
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
            model.AudienceType = item.AudienceType;
            model.CoverImageUrl = model.RemoveCover ? null : item.CoverImageUrl;
        }
        await ValidateFormAsync(model, ct);
        var coverError = ValidateCover(cover);
        if (coverError is not null) ModelState.AddModelError(nameof(model.CoverImageUrl), coverError);
        if (!ModelState.IsValid)
        {
            await FillOptionsAsync(model, ct);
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

        // The simplified editor cannot change legacy metadata, audience or public permalink.
        if (!model.MediaComposer)
        {
            item.Type = model.Type;
            item.Summary = string.IsNullOrWhiteSpace(model.Summary) ? null : model.Summary.Trim();
            item.Priority = model.Priority;
            item.IsPinned = model.IsPinned;
            item.AudienceType = model.AudienceType;
            item.AudienceId = ResolveAudienceId(model);
            item.PublishAt = model.PublishAt;
            item.ExpireAt = model.ExpireAt;
            item.Slug = await _taxonomy.EnsureUniqueContentSlugAsync(model.Slug, item.Title, item.Id, ct);
            await _taxonomy.ApplyTaxonomyAsync(item, model.CategoryId, model.TagIds, model.NewTags, ct);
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

    [HttpGet("Categories")]
    public async Task<IActionResult> Categories(CancellationToken ct = default)
    {
        if (!CanView) return Forbid();
        var categories = await _categories.ListAsync(ct);
        return View(new ContentCategoriesViewModel { Categories = categories, CanManage = CanManage });
    }

    [HttpGet("Categories/Create")]
    public IActionResult CreateCategory()
    {
        if (!CanManage) return Forbid();
        return View("CategoryForm", new ContentCategoryFormViewModel());
    }

    [HttpPost("Categories/Create")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateCategory(ContentCategoryFormViewModel model, CancellationToken ct = default)
    {
        if (!CanManage) return Forbid();
        if (!ModelState.IsValid) return View("CategoryForm", model);

        var result = await _categories.CreateAsync(model, UserName, ct);
        if (result.Outcome == ContentCategoryOutcome.DuplicateSlug)
        {
            ModelState.AddModelError(nameof(model.Slug), result.Message!);
            return View("CategoryForm", model);
        }

        TempData["Success"] = "تم إنشاء الفئة.";
        return RedirectToAction(nameof(Categories));
    }

    [HttpGet("Categories/Edit/{id:int}")]
    public async Task<IActionResult> EditCategory(int id, CancellationToken ct = default)
    {
        if (!CanManage) return Forbid();
        var category = await _categories.GetAsync(id, ct);
        if (category is null) return NotFound();
        return View("CategoryForm", new ContentCategoryFormViewModel
        {
            Id = category.Id,
            Name = category.Name,
            Slug = category.Slug,
            SortOrder = category.SortOrder,
            IsActive = category.IsActive
        });
    }

    [HttpPost("Categories/Edit/{id:int}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> EditCategory(
        int id, ContentCategoryFormViewModel model, CancellationToken ct = default)
    {
        if (!CanManage) return Forbid();
        var category = await _categories.GetAsync(id, ct);
        if (category is null) return NotFound();
        if (!ModelState.IsValid) return View("CategoryForm", model);

        var result = await _categories.UpdateAsync(id, model, UserName, ct);
        if (result.Outcome == ContentCategoryOutcome.Missing) return NotFound();
        if (result.Outcome == ContentCategoryOutcome.DuplicateSlug)
        {
            ModelState.AddModelError(nameof(model.Slug), result.Message!);
            return View("CategoryForm", model);
        }

        TempData["Success"] = "تم تحديث الفئة.";
        return RedirectToAction(nameof(Categories));
    }

    [HttpPost("Categories/Delete/{id:int}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteCategory(int id, CancellationToken ct = default)
    {
        if (!CanManage) return Forbid();
        var result = await _categories.DeleteAsync(id, UserName, ct);
        if (result.Outcome == ContentCategoryOutcome.Missing) return NotFound();
        if (result.Outcome == ContentCategoryOutcome.InUse)
        {
            TempData["Error"] = result.Message;
            return RedirectToAction(nameof(Categories));
        }

        TempData["Success"] = "تم حذف الفئة.";
        return RedirectToAction(nameof(Categories));
    }

    private async Task ValidateFormAsync(ContentEditViewModel model, CancellationToken ct)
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
        if (model.MediaComposer) return;

        if (!ContentTypes.Values.Contains(model.Type))
            ModelState.AddModelError(nameof(model.Type), "نوع المحتوى غير صالح.");
        if (!ContentPriorities.Values.Contains(model.Priority))
            ModelState.AddModelError(nameof(model.Priority), "الأولوية غير صالحة.");
        if (!ContentAudienceTypes.Values.Contains(model.AudienceType))
            ModelState.AddModelError(nameof(model.AudienceType), "نوع الجمهور غير صالح.");

        if (model.PublishAt.HasValue && model.ExpireAt.HasValue && model.ExpireAt <= model.PublishAt)
            ModelState.AddModelError(nameof(model.ExpireAt), "تاريخ الانتهاء يجب أن يكون بعد تاريخ النشر.");

        if (model.CategoryId is int categoryId &&
            !await _db.ContentCategories.AnyAsync(c => c.Id == categoryId, ct))
            ModelState.AddModelError(nameof(model.CategoryId), "الفئة المحددة غير موجودة.");

        if (ContentAudienceTypes.IsTargeted(model.AudienceType) && ResolveAudienceId(model) is int audienceId)
        {
            var exists = model.AudienceType switch
            {
                ContentAudienceTypes.Category => await _db.ContentCategories.AnyAsync(c => c.Id == audienceId, ct),
                ContentAudienceTypes.Course => await _db.Courses.AnyAsync(c => c.CourseId == audienceId, ct),
                ContentAudienceTypes.Batch => await _db.CourseBatches.AnyAsync(b => b.BatchId == audienceId, ct),
                _ => false
            };
            if (!exists) ModelState.AddModelError(nameof(model.AudienceType), "جهة الاستهداف المحددة غير موجودة.");
        }
    }

    private async Task FillOptionsAsync(ContentEditViewModel model, CancellationToken ct)
    {
        model.CategoryOptions = await _db.ContentCategories.AsNoTracking()
            .OrderBy(c => c.SortOrder).ThenBy(c => c.Name)
            .Select(c => new LookupOption(c.Id, c.Name))
            .ToListAsync(ct);

        model.TagOptions = await _db.ContentTags.AsNoTracking()
            .Where(t => t.Slug == null || !t.Slug.StartsWith(ContentCategoryTags.SlugPrefix))
            .OrderBy(t => t.Name)
            .Select(t => new LookupOption(t.Id, t.Name))
            .ToListAsync(ct);

        model.CourseOptions = await _db.Courses.AsNoTracking()
            .OrderBy(c => c.CourseNameArabic)
            .ThenBy(c => c.CourseId)
            .Select(c => new LookupOption(
                c.CourseId,
                c.CourseNameArabic != null ? c.CourseNameArabic :
                c.CourseName != null ? c.CourseName : $"دورة #{c.CourseId}"))
            .ToListAsync(ct);

        model.BatchOptions = await _db.CourseBatches.AsNoTracking()
            .OrderByDescending(b => b.BatchId)
            .Select(b => new LookupOption(
                b.BatchId,
                b.BatchCode + (b.Course != null && b.Course.CourseNameArabic != null
                    ? " — " + b.Course.CourseNameArabic : string.Empty)))
            .ToListAsync(ct);
    }

    private ContentEditViewModel ToEditModel(ContentItem item)
    {
        var categoryLink = item.Tags.FirstOrDefault(t => ContentCategoryTags.IsCategoryTag(t.ContentTag));
        var model = new ContentEditViewModel
        {
            Id = item.Id,
            Type = item.Type,
            Title = item.Title,
            Slug = item.Slug,
            Summary = item.Summary,
            Body = item.Body,
            BodyMarkup = item.BodyMarkup,
            CoverImageUrl = item.CoverImageUrl,
            CategoryId = ContentCategoryTags.CategoryId(categoryLink?.ContentTag?.Slug) ?? item.CategoryId,
            TagIds = item.Tags
                .Where(t => !ContentCategoryTags.IsCategoryTag(t.ContentTag))
                .Select(t => t.ContentTagId)
                .ToList(),
            AudienceType = item.AudienceType,
            Priority = item.Priority,
            IsPinned = item.IsPinned,
            PublishAt = item.PublishAt,
            ExpireAt = item.ExpireAt,
            Status = item.Status
        };

        switch (item.AudienceType)
        {
            case ContentAudienceTypes.Category:
                model.AudienceCategoryId = item.AudienceId;
                break;
            case ContentAudienceTypes.Course:
                model.AudienceCourseId = item.AudienceId;
                break;
            case ContentAudienceTypes.Batch:
                model.AudienceBatchId = item.AudienceId;
                break;
        }

        return model;
    }

    private static int? ResolveAudienceId(ContentEditViewModel model) => model.AudienceType switch
    {
        ContentAudienceTypes.Category => model.AudienceCategoryId,
        ContentAudienceTypes.Course => model.AudienceCourseId,
        ContentAudienceTypes.Batch => model.AudienceBatchId,
        _ => null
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
