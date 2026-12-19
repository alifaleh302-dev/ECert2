using System.Text.RegularExpressions;
using ECert.Data;
using ECert.Models;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

/// <summary>Public slug generation and free-form tag management.</summary>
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

    public async Task ApplyTagsAsync(
        ContentItem item, IReadOnlyCollection<int> selectedTagIds,
        string? newTags, CancellationToken ct = default)
    {
        var links = await _db.ContentItemTags
            .Where(t => t.ContentItemId == item.Id)
            .ToListAsync(ct);

        var finalTagIds = new HashSet<int>(selectedTagIds);
        foreach (var name in ParseNewTags(newTags))
        {
            var tag = await FindOrCreateTagAsync(name, ct);
            if (tag is not null) finalTagIds.Add(tag.Id);
        }

        var currentTagIds = links.Select(l => l.ContentTagId).ToHashSet();
        foreach (var link in links.Where(l => !finalTagIds.Contains(l.ContentTagId)))
            _db.ContentItemTags.Remove(link);
        foreach (var tagId in finalTagIds.Where(id => !currentTagIds.Contains(id)))
            _db.ContentItemTags.Add(new ContentItemTag { ContentItemId = item.Id, ContentTagId = tagId });

        await _db.SaveChangesAsync();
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
        if (string.IsNullOrEmpty(slug))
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
