using System.Text.RegularExpressions;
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
    private readonly AuditLogService _audit;
    private readonly IWebHostEnvironment _env;

    public ContentController(ECertDbContext db, IContentQueryService content, AuditLogService audit, IWebHostEnvironment env)
    {
        _db = db;
        _content = content;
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

        item.Slug = await EnsureUniqueContentSlugAsync(model.Slug, item.Title, null, ct);

        _db.ContentItems.Add(item);
        await _db.SaveChangesAsync();

        await ApplyTaxonomyAsync(item, model.CategoryId, model.TagIds, model.NewTags, ct);
        await _audit.LogAsync(UserName, "Create", "ContentItem", item.Id, null, item.Status);

        if (string.Equals(submitAction, "review", StringComparison.Ordinal))
        {
            var error = await TrySetStatusAsync(item, ContentStatuses.InReview, ct);
            if (error is not null) TempData["Error"] = error;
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
        await ValidateFormAsync(model, ct);
        var coverError = ValidateCover(cover);
        if (coverError is not null) ModelState.AddModelError(nameof(model.CoverImageUrl), coverError);
        if (!ModelState.IsValid)
        {
            await FillOptionsAsync(model, ct);
            return View(model);
        }

        item.Type = model.Type;
        item.Title = model.Title.Trim();
        item.Summary = string.IsNullOrWhiteSpace(model.Summary) ? null : model.Summary.Trim();
        item.Body = model.Body;
        item.Priority = model.Priority;
        item.IsPinned = model.IsPinned;
        item.AudienceType = model.AudienceType;
        item.AudienceId = ResolveAudienceId(model);
        item.PublishAt = model.PublishAt;
        item.ExpireAt = model.ExpireAt;
        item.UpdatedAt = DateTime.Now;

        if (cover is not null && cover.Length > 0)
            item.CoverImageUrl = await SaveCoverAsync(cover);
        else
            item.CoverImageUrl = string.IsNullOrWhiteSpace(model.CoverImageUrl) ? null : model.CoverImageUrl.Trim();

        item.Slug = await EnsureUniqueContentSlugAsync(model.Slug, item.Title, item.Id, ct);

        await ApplyTaxonomyAsync(item, model.CategoryId, model.TagIds, model.NewTags, ct);
        await _db.SaveChangesAsync();
        await _audit.LogAsync(UserName, "Update", "ContentItem", item.Id, null, item.Title);

        if (string.Equals(submitAction, "review", StringComparison.Ordinal))
        {
            var error = await TrySetStatusAsync(item, ContentStatuses.InReview, ct);
            if (error is not null) TempData["Error"] = error;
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
    public Task<IActionResult> SubmitForReview(int id, CancellationToken ct = default) =>
        RunTransitionAsync(id, ContentStatuses.InReview, "تم إرسال المحتوى للمراجعة.", ct,
            requiredFrom: ContentStatuses.Draft);

    [HttpPost("Approve/{id:int}")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> Approve(int id, CancellationToken ct = default) =>
        RunTransitionAsync(id, ContentStatuses.Published, "تم اعتماد المحتوى ونشره.", ct,
            requiredFrom: ContentStatuses.InReview);

    [HttpPost("ReturnToDraft/{id:int}")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> ReturnToDraft(int id, CancellationToken ct = default) =>
        RunTransitionAsync(id, ContentStatuses.Draft, "أُعيد المحتوى إلى المسودة.", ct,
            requiredFrom: ContentStatuses.InReview);

    [HttpPost("Schedule/{id:int}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Schedule(int id, DateTime? publishAt, CancellationToken ct = default)
    {
        if (!CanManage) return Forbid();
        var item = await _db.ContentItems.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (item is null) return NotFound();

        if (publishAt.HasValue) item.PublishAt = publishAt;
        var error = await TrySetStatusAsync(item, ContentStatuses.Scheduled, ct);
        if (error is not null) TempData["Error"] = error;
        else TempData["Success"] = "تم جدولة المحتوى.";
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost("PublishNow/{id:int}")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> PublishNow(int id, CancellationToken ct = default) =>
        RunTransitionAsync(id, ContentStatuses.Published, "تم نشر المحتوى.", ct);

    [HttpPost("Unpublish/{id:int}")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> Unpublish(int id, CancellationToken ct = default) =>
        RunTransitionAsync(id, ContentStatuses.Draft, "تم إلغاء نشر المحتوى.", ct,
            requiredFrom: ContentStatuses.Published, alternateFrom: ContentStatuses.Scheduled);

    [HttpPost("Archive/{id:int}")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> Archive(int id, CancellationToken ct = default) =>
        RunTransitionAsync(id, ContentStatuses.Archived, "تم أرشفة المحتوى.", ct);

    [HttpPost("Restore/{id:int}")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> Restore(int id, CancellationToken ct = default) =>
        RunTransitionAsync(id, ContentStatuses.Draft, "أُعيد المحتوى إلى المسودة.", ct,
            requiredFrom: ContentStatuses.Archived, alternateFrom: ContentStatuses.Expired);

    [HttpGet("Categories")]
    public async Task<IActionResult> Categories(CancellationToken ct = default)
    {
        if (!CanView) return Forbid();
        var categories = await _db.ContentCategories.AsNoTracking()
            .OrderBy(c => c.SortOrder).ThenBy(c => c.Name).ToListAsync(ct);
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

        var slug = NormalizeSlug(model.Slug);
        if (string.IsNullOrEmpty(slug)) slug = NormalizeSlug(model.Name);
        if (string.IsNullOrEmpty(slug)) slug = $"category-{Guid.NewGuid():N}"[..18];
        if (await _db.ContentCategories.AnyAsync(c => c.Slug == slug, ct))
        {
            ModelState.AddModelError(nameof(model.Slug), "الرابط المختصر مستخدم بالفعل.");
            return View("CategoryForm", model);
        }

        var category = new ContentCategory
        {
            Name = model.Name.Trim(),
            Slug = slug,
            SortOrder = model.SortOrder,
            IsActive = model.IsActive
        };
        _db.ContentCategories.Add(category);
        await _db.SaveChangesAsync();
        await EnsureCategoryTagAsync(category.Id, ct);
        await _audit.LogAsync(UserName, "Create", "ContentCategory", category.Id, null, category.Name);
        TempData["Success"] = "تم إنشاء الفئة.";
        return RedirectToAction(nameof(Categories));
    }

    [HttpGet("Categories/Edit/{id:int}")]
    public async Task<IActionResult> EditCategory(int id, CancellationToken ct = default)
    {
        if (!CanManage) return Forbid();
        var category = await _db.ContentCategories.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct);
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
        var category = await _db.ContentCategories.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (category is null) return NotFound();
        if (!ModelState.IsValid) return View("CategoryForm", model);

        var slug = NormalizeSlug(model.Slug);
        if (string.IsNullOrEmpty(slug)) slug = NormalizeSlug(model.Name);
        if (string.IsNullOrEmpty(slug)) slug = $"category-{Guid.NewGuid():N}"[..18];
        if (await _db.ContentCategories.AnyAsync(c => c.Slug == slug && c.Id != id, ct))
        {
            ModelState.AddModelError(nameof(model.Slug), "الرابط المختصر مستخدم بالفعل.");
            return View("CategoryForm", model);
        }

        category.Name = model.Name.Trim();
        category.Slug = slug;
        category.SortOrder = model.SortOrder;
        category.IsActive = model.IsActive;
        await _db.SaveChangesAsync();

        var tag = await _db.ContentTags.FirstOrDefaultAsync(
            t => t.Slug == ContentCategoryTags.Slug(id), ct);
        if (tag is not null)
        {
            tag.Name = ContentCategoryTags.Name(category.Name);
            await _db.SaveChangesAsync();
        }

        await _audit.LogAsync(UserName, "Update", "ContentCategory", category.Id, null, category.Name);
        TempData["Success"] = "تم تحديث الفئة.";
        return RedirectToAction(nameof(Categories));
    }

    [HttpPost("Categories/Delete/{id:int}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteCategory(int id, CancellationToken ct = default)
    {
        if (!CanManage) return Forbid();
        var category = await _db.ContentCategories.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (category is null) return NotFound();

        var tag = await _db.ContentTags.FirstOrDefaultAsync(t => t.Slug == ContentCategoryTags.Slug(id), ct);
        if (tag is not null && await _db.ContentItemTags.AnyAsync(t => t.ContentTagId == tag.Id, ct))
        {
            TempData["Error"] = "لا يمكن حذف فئة مرتبطة بمحتوى. أزل الفئة عن المحتوى أولاً.";
            return RedirectToAction(nameof(Categories));
        }

        if (tag is not null) _db.ContentTags.Remove(tag);
        _db.ContentCategories.Remove(category);
        await _db.SaveChangesAsync();
        await _audit.LogAsync(UserName, "Delete", "ContentCategory", id, category.Name, null);
        TempData["Success"] = "تم حذف الفئة.";
        return RedirectToAction(nameof(Categories));
    }

    private async Task<IActionResult> RunTransitionAsync(
        int id, string target, string successMessage, CancellationToken ct,
        string? requiredFrom = null, string? alternateFrom = null)
    {
        if (!CanManage) return Forbid();
        var item = await _db.ContentItems.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (item is null) return NotFound();

        if (requiredFrom is not null &&
            item.Status != requiredFrom &&
            (alternateFrom is null || item.Status != alternateFrom))
        {
            TempData["Error"] =
                $"هذا الإجراء متاح فقط من الحالة «{ContentStatuses.Label(requiredFrom)}»" +
                (alternateFrom is null ? "." : $" أو «{ContentStatuses.Label(alternateFrom)}».");
            return RedirectToAction(nameof(Details), new { id });
        }

        var error = await TrySetStatusAsync(item, target, ct);
        if (error is not null) TempData["Error"] = error;
        else TempData["Success"] = successMessage;
        return RedirectToAction(nameof(Details), new { id });
    }

    private async Task<string?> TrySetStatusAsync(ContentItem item, string target, CancellationToken ct)
    {
        if (!ContentStatuses.CanTransition(item.Status, target))
            return $"لا يمكن الانتقال من «{ContentStatuses.Label(item.Status)}» إلى «{ContentStatuses.Label(target)}».";

        if (target == ContentStatuses.Published)
        {
            var publishError = await ValidatePublishAsync(item, ct);
            if (publishError is not null) return publishError;
            if (item.Status == ContentStatuses.Scheduled &&
                item.PublishAt.HasValue && item.PublishAt.Value > DateTime.Now)
                return "لا يمكن نشر عنصر مجدول قبل موعد النشر المحدد.";
            item.PublishAt = DateTime.Now;
            item.PublishedBy = UserName;
        }
        else if (target == ContentStatuses.Scheduled)
        {
            if (item.PublishAt is null || item.PublishAt <= DateTime.Now)
                return "حدد موعد نشر مستقبلي قبل الجدولة.";
            var publishError = await ValidatePublishAsync(item, ct);
            if (publishError is not null) return publishError;
        }
        else if (target == ContentStatuses.Draft &&
                 item.Status is ContentStatuses.Published or ContentStatuses.Scheduled)
        {
            item.PublishAt = null;
            item.PublishedBy = null;
        }

        var oldStatus = item.Status;
        item.Status = target;
        item.UpdatedAt = DateTime.Now;
        await _db.SaveChangesAsync();
        await _audit.LogAsync(UserName, "ContentStatusChange", "ContentItem", item.Id, oldStatus, target);
        return null;
    }

    private async Task<string?> ValidatePublishAsync(ContentItem item, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(item.Title))
            return "العنوان مطلوب قبل النشر.";
        if (string.IsNullOrWhiteSpace(item.Body))
            return "نص المحتوى مطلوب قبل النشر.";
        if (!ContentTypes.Values.Contains(item.Type))
            return "نوع المحتوى غير صالح.";
        if (!ContentAudienceTypes.Values.Contains(item.AudienceType))
            return "نوع الجمهور غير صالح.";
        if (item.ExpireAt.HasValue && item.ExpireAt.Value <= DateTime.Now)
            return "لا يمكن نشر محتوى انتهت صلاحيته.";

        if (!ContentAudienceTypes.IsTargeted(item.AudienceType))
        {
            item.AudienceId = null;
            return null;
        }

        if (item.AudienceId is not int audienceId)
            return "اختر جهة الاستهداف قبل النشر.";

        var exists = item.AudienceType switch
        {
            ContentAudienceTypes.Category => await _db.ContentCategories.AnyAsync(c => c.Id == audienceId, ct),
            ContentAudienceTypes.Course => await _db.Courses.AnyAsync(c => c.CourseId == audienceId, ct),
            ContentAudienceTypes.Batch => await _db.CourseBatches.AnyAsync(b => b.BatchId == audienceId, ct),
            _ => false
        };
        return exists ? null : "جهة الاستهداف المحددة غير موجودة.";
    }

    private async Task ValidateFormAsync(ContentEditViewModel model, CancellationToken ct)
    {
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

    private async Task ApplyTaxonomyAsync(
        ContentItem item, int? categoryId, IReadOnlyCollection<int> selectedTagIds,
        string? newTags, CancellationToken ct)
    {
        var links = await _db.ContentItemTags
            .Where(t => t.ContentItemId == item.Id)
            .Include(t => t.ContentTag)
            .ToListAsync(ct);

        var categoryLinks = links.Where(l => ContentCategoryTags.IsCategoryTag(l.ContentTag)).ToList();
        var tagLinks = links.Where(l => !ContentCategoryTags.IsCategoryTag(l.ContentTag)).ToList();

        foreach (var link in categoryLinks) _db.ContentItemTags.Remove(link);
        if (categoryId is int cid)
        {
            var categoryTag = await EnsureCategoryTagAsync(cid, ct);
            if (categoryTag is not null)
                _db.ContentItemTags.Add(new ContentItemTag { ContentItemId = item.Id, ContentTagId = categoryTag.Id });
        }

        var finalTagIds = new HashSet<int>(selectedTagIds);
        foreach (var name in ParseNewTags(newTags))
        {
            var tag = await FindOrCreateTagAsync(name, ct);
            if (tag is not null) finalTagIds.Add(tag.Id);
        }

        var reservedIds = await _db.ContentTags.AsNoTracking()
            .Where(t => t.Slug != null && t.Slug.StartsWith(ContentCategoryTags.SlugPrefix))
            .Select(t => t.Id)
            .ToListAsync(ct);
        finalTagIds.ExceptWith(reservedIds);

        var currentTagIds = tagLinks.Select(l => l.ContentTagId).ToHashSet();
        foreach (var link in tagLinks.Where(l => !finalTagIds.Contains(l.ContentTagId)))
            _db.ContentItemTags.Remove(link);
        foreach (var tagId in finalTagIds.Where(id => !currentTagIds.Contains(id)))
            _db.ContentItemTags.Add(new ContentItemTag { ContentItemId = item.Id, ContentTagId = tagId });

        await _db.SaveChangesAsync();
    }

    private async Task<ContentTag?> EnsureCategoryTagAsync(int categoryId, CancellationToken ct)
    {
        var category = await _db.ContentCategories.AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == categoryId, ct);
        if (category is null) return null;

        var slug = ContentCategoryTags.Slug(categoryId);
        var tag = await _db.ContentTags.FirstOrDefaultAsync(t => t.Slug == slug, ct);
        if (tag is null)
        {
            tag = new ContentTag { Name = ContentCategoryTags.Name(category.Name), Slug = slug };
            _db.ContentTags.Add(tag);
            await _db.SaveChangesAsync();
        }
        else if (tag.Name != ContentCategoryTags.Name(category.Name))
        {
            tag.Name = ContentCategoryTags.Name(category.Name);
            await _db.SaveChangesAsync();
        }

        return tag;
    }

    private async Task<ContentTag?> FindOrCreateTagAsync(string name, CancellationToken ct)
    {
        var trimmed = name.Trim();
        if (trimmed.Length == 0) return null;
        if (trimmed.Length > 120) trimmed = trimmed[..120];

        var existing = await _db.ContentTags.FirstOrDefaultAsync(t => t.Name == trimmed, ct);
        if (existing is not null) return existing;

        var slug = NormalizeSlug(trimmed);
        if (string.IsNullOrEmpty(slug) || slug.StartsWith(ContentCategoryTags.SlugPrefix))
            slug = $"tag-{Guid.NewGuid():N}"[..12];
        slug = await EnsureUniqueTagSlugAsync(slug, null, ct);

        var tag = new ContentTag { Name = trimmed, Slug = slug };
        _db.ContentTags.Add(tag);
        await _db.SaveChangesAsync();
        return tag;
    }

    private async Task<string> EnsureUniqueContentSlugAsync(
        string? desired, string title, int? excludeId, CancellationToken ct)
    {
        var baseSlug = NormalizeSlug(desired);
        if (string.IsNullOrEmpty(baseSlug)) baseSlug = NormalizeSlug(title);
        if (string.IsNullOrEmpty(baseSlug)) baseSlug = $"content-{Guid.NewGuid():N}"[..16];

        var slug = baseSlug;
        var suffix = 2;
        while (await _db.ContentItems.AnyAsync(
                   c => c.Slug == slug && (!excludeId.HasValue || c.Id != excludeId.Value), ct))
            slug = $"{baseSlug}-{suffix++}";
        return slug;
    }

    private async Task<string> EnsureUniqueTagSlugAsync(string desired, int? excludeId, CancellationToken ct)
    {
        var baseSlug = NormalizeSlug(desired);
        if (string.IsNullOrEmpty(baseSlug)) baseSlug = $"tag-{Guid.NewGuid():N}"[..12];

        var slug = baseSlug;
        var suffix = 2;
        while (await _db.ContentTags.AnyAsync(
                   t => t.Slug == slug && (!excludeId.HasValue || t.Id != excludeId.Value), ct))
            slug = $"{baseSlug}-{suffix++}";
        return slug;
    }

    private static string NormalizeSlug(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var lower = value.Trim().ToLowerInvariant();
        var chars = lower.Select(ch =>
        {
            if ((ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9')) return ch;
            if (ch == '-' || ch == '_' || char.IsWhiteSpace(ch)) return '-';
            return '\0';
        });
        var slug = new string(chars.Where(ch => ch != '\0').ToArray());
        slug = Regex.Replace(slug, "-{2,}", "-").Trim('-');
        return slug;
    }

    private static IEnumerable<string> ParseNewTags(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? Array.Empty<string>()
            : value.Split(new[] { ',', '،', ';', '\n', '\r' },
                    StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase);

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
