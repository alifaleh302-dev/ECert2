using ECert.Data;
using ECert.Models;
using ECert.Models.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

public enum ContentCategoryOutcome
{
    Success,
    Missing,
    DuplicateSlug,
    InUse
}

/// <summary>Outcome of a category write; <see cref="Message"/> carries the user-facing reason.</summary>
public sealed record ContentCategoryResult(
    ContentCategoryOutcome Outcome, string? Message = null, int? CategoryId = null)
{
    public bool Succeeded => Outcome == ContentCategoryOutcome.Success;

    public static ContentCategoryResult Ok(int id) => new(ContentCategoryOutcome.Success, CategoryId: id);
    public static ContentCategoryResult Missing() => new(ContentCategoryOutcome.Missing);
    public static ContentCategoryResult Duplicate(string message) =>
        new(ContentCategoryOutcome.DuplicateSlug, message);
    public static ContentCategoryResult InUse(string message) =>
        new(ContentCategoryOutcome.InUse, message);
}

/// <summary>
/// Category taxonomy writes. A category is mirrored to a reserved content tag so items can be
/// filtered by category without a dedicated column.
/// </summary>
public sealed class ContentCategoryService
{
    private readonly ECertDbContext _db;
    private readonly ContentTaxonomyService _taxonomy;
    private readonly AuditLogService _audit;

    public ContentCategoryService(ECertDbContext db, ContentTaxonomyService taxonomy, AuditLogService audit)
    {
        _db = db;
        _taxonomy = taxonomy;
        _audit = audit;
    }

    public Task<List<ContentCategory>> ListAsync(CancellationToken ct = default) =>
        _db.ContentCategories.AsNoTracking()
            .OrderBy(c => c.SortOrder).ThenBy(c => c.Name).ToListAsync(ct);

    public Task<ContentCategory?> GetAsync(int id, CancellationToken ct = default) =>
        _db.ContentCategories.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct);

    public async Task<ContentCategoryResult> CreateAsync(
        ContentCategoryFormViewModel model, string actor, CancellationToken ct = default)
    {
        var slug = ResolveSlug(model);
        if (await _db.ContentCategories.AnyAsync(c => c.Slug == slug, ct))
            return ContentCategoryResult.Duplicate("الرابط المختصر مستخدم بالفعل.");

        var category = new ContentCategory
        {
            Name = model.Name.Trim(),
            Slug = slug,
            SortOrder = model.SortOrder,
            IsActive = model.IsActive
        };
        _db.ContentCategories.Add(category);
        await _db.SaveChangesAsync();
        await _taxonomy.EnsureCategoryTagAsync(category.Id, ct);
        await _audit.LogAsync(actor, "Create", "ContentCategory", category.Id, null, category.Name);
        return ContentCategoryResult.Ok(category.Id);
    }

    public async Task<ContentCategoryResult> UpdateAsync(
        int id, ContentCategoryFormViewModel model, string actor, CancellationToken ct = default)
    {
        var category = await _db.ContentCategories.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (category is null) return ContentCategoryResult.Missing();

        var slug = ResolveSlug(model);
        if (await _db.ContentCategories.AnyAsync(c => c.Slug == slug && c.Id != id, ct))
            return ContentCategoryResult.Duplicate("الرابط المختصر مستخدم بالفعل.");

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

        await _audit.LogAsync(actor, "Update", "ContentCategory", category.Id, null, category.Name);
        return ContentCategoryResult.Ok(category.Id);
    }

    public async Task<ContentCategoryResult> DeleteAsync(int id, string actor, CancellationToken ct = default)
    {
        var category = await _db.ContentCategories.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (category is null) return ContentCategoryResult.Missing();

        var tag = await _db.ContentTags.FirstOrDefaultAsync(t => t.Slug == ContentCategoryTags.Slug(id), ct);
        if (tag is not null && await _db.ContentItemTags.AnyAsync(t => t.ContentTagId == tag.Id, ct))
            return ContentCategoryResult.InUse("لا يمكن حذف فئة مرتبطة بمحتوى. أزل الفئة عن المحتوى أولاً.");

        if (tag is not null) _db.ContentTags.Remove(tag);
        _db.ContentCategories.Remove(category);
        await _db.SaveChangesAsync();
        await _audit.LogAsync(actor, "Delete", "ContentCategory", id, category.Name, null);
        return ContentCategoryResult.Ok(id);
    }

    private static string ResolveSlug(ContentCategoryFormViewModel model)
    {
        var slug = ContentTaxonomyService.NormalizeSlug(model.Slug);
        if (string.IsNullOrEmpty(slug)) slug = ContentTaxonomyService.NormalizeSlug(model.Name);
        if (string.IsNullOrEmpty(slug)) slug = $"category-{Guid.NewGuid():N}"[..18];
        return slug;
    }
}
