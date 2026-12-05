using System.Text.RegularExpressions;
using ECert.Data;
using ECert.Models;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

/// <summary>
/// Slug generation and the tag/category link management shared by the item editor and the category
/// editor. Categories are stored as reserved tags, so both editors must agree on that format.
/// </summary>
public sealed class ContentTaxonomyService
{
    private readonly ECertDbContext _db;

    public ContentTaxonomyService(ECertDbContext db) => _db = db;

    public async Task<string> EnsureUniqueContentSlugAsync(
        string? desired, string title, int? excludeId, CancellationToken ct = default)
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

    public async Task ApplyTaxonomyAsync(
        ContentItem item, int? categoryId, IReadOnlyCollection<int> selectedTagIds,
        string? newTags, CancellationToken ct = default)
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

    public async Task<ContentTag?> EnsureCategoryTagAsync(int categoryId, CancellationToken ct = default)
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

    public static string NormalizeSlug(string? value)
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

    private static IEnumerable<string> ParseNewTags(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? Array.Empty<string>()
            : value.Split(new[] { ',', '،', ';', '\n', '\r' },
                    StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase);
}
