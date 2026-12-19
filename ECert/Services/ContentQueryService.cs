using ECert.Data;
using ECert.Models;
using ECert.Models.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

/// <summary>
/// EF-backed implementation of <see cref="IContentQueryService"/>. Portal scoping is resolved from
/// the student's live registrations, so a targeted item only reaches students it actually concerns.
/// Legacy posts that have not been mirrored yet are still readable, which keeps old links and the
/// portal feed working while <c>Posts</c> remains in place.
/// </summary>
public sealed partial class ContentQueryService : IContentQueryService
{
    private readonly ECertDbContext _db;

    public ContentQueryService(ECertDbContext db) => _db = db;

    public async Task<IReadOnlyList<ContentItem>> GetAdminItemsAsync(ContentQuery query, CancellationToken ct = default)
    {
        var items = _db.ContentItems.AsNoTracking()
            .Include(c => c.Tags).ThenInclude(t => t.ContentTag)
            .AsQueryable();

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

        var take = Math.Clamp(query.Take, 1, 500);
        var skip = Math.Max(query.Skip, 0);

        var list = await items
            .OrderByDescending(c => c.IsPinned)
            .ThenByDescending(c => c.UpdatedAt ?? c.CreatedAt)
            .ThenByDescending(c => c.Id)
            .Skip(skip)
            .Take(take)
            .ToListAsync(ct);

        await DecorateAsync(list, ct);
        return list;
    }

    public Task<IReadOnlyList<ContentItem>> GetPublishedAsync(int take = 30, CancellationToken ct = default) =>
        GetPublicAsync(null, null, take, ct);

    public async Task<IReadOnlyList<ContentItem>> GetPublicAsync(
        string? type = null, string? search = null, int take = 30, CancellationToken ct = default)
    {
        var now = DateTime.Now;
        var limit = Math.Clamp(take, 1, 200);

        var query = _db.ContentItems.AsNoTracking()
            .Include(c => c.Tags).ThenInclude(t => t.ContentTag)
            .Where(c => c.AudienceType == ContentAudienceTypes.All &&
                        (c.Status == ContentStatuses.Published ||
                         (c.Status == ContentStatuses.Scheduled && c.PublishAt != null)) &&
                        (c.PublishAt == null || c.PublishAt <= now) &&
                        (c.ExpireAt == null || c.ExpireAt >= now));

        if (!string.IsNullOrWhiteSpace(type))
            query = query.Where(c => c.Type == type);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(c => c.Title.Contains(term) ||
                                     (c.Summary != null && c.Summary.Contains(term)) ||
                                     (c.Body != null && c.Body.Contains(term)));
        }

        var items = await query
            .OrderByDescending(c => c.IsPinned)
            .ThenByDescending(c => c.PublishAt ?? c.CreatedAt)
            .ThenByDescending(c => c.Id)
            .Take(limit)
            .ToListAsync(ct);

        var posts = await LoadUnmirroredPostsAsync(now, type, search, limit, ct);
        var merged = items.Concat(posts)
            .OrderByDescending(c => c.IsPinned)
            .ThenByDescending(c => ContentPriorities.Weight(c.Priority))
            .ThenByDescending(c => c.PublishAt ?? c.CreatedAt)
            .ThenByDescending(StableId)
            .Take(limit)
            .ToList();

        await DecorateAsync(merged, ct);
        return merged;
    }

    public async Task<IReadOnlyList<ContentItem>> GetPortalFeedAsync(
        int studentId, int take = 30, CancellationToken ct = default)
    {
        var scope = await LoadScopeAsync(studentId, ct);
        var now = DateTime.Now;
        var limit = Math.Clamp(take, 1, 200);

        var courseIds = scope.CourseIds;
        var categoryIds = scope.CategoryIds;
        var batchIds = scope.BatchIds;

        var items = await _db.ContentItems.AsNoTracking()
            .Include(c => c.Tags).ThenInclude(t => t.ContentTag)
            .Where(c => (c.Status == ContentStatuses.Published ||
                         (c.Status == ContentStatuses.Scheduled && c.PublishAt != null)) &&
                        (c.PublishAt == null || c.PublishAt <= now) &&
                        (c.ExpireAt == null || c.ExpireAt >= now) &&
                        (c.AudienceType == ContentAudienceTypes.All ||
                         c.AudienceType == ContentAudienceTypes.Students ||
                         (c.AudienceType == ContentAudienceTypes.Category &&
                          c.AudienceId != null && categoryIds.Contains(c.AudienceId.Value)) ||
                         (c.AudienceType == ContentAudienceTypes.Course &&
                          c.AudienceId != null && courseIds.Contains(c.AudienceId.Value)) ||
                         (c.AudienceType == ContentAudienceTypes.Batch &&
                          c.AudienceId != null && batchIds.Contains(c.AudienceId.Value))))
            .OrderByDescending(c => c.IsPinned)
            .ThenByDescending(c => c.Priority == ContentPriorities.Urgent ? 3
                : c.Priority == ContentPriorities.High ? 2 : 1)
            .ThenByDescending(c => c.PublishAt ?? c.CreatedAt)
            .ThenByDescending(c => c.Id)
            .Take(limit)
            .ToListAsync(ct);

        var posts = await LoadUnmirroredPostsAsync(now, null, null, limit, ct);

        var merged = items.Concat(posts)
            .OrderByDescending(c => c.IsPinned)
            .ThenByDescending(c => ContentPriorities.Weight(c.Priority))
            .ThenBy(c => ContentAudienceTypes.IsTargeted(c.AudienceType) ? 0 : 1)
            .ThenByDescending(c => c.PublishAt ?? c.CreatedAt)
            .ThenByDescending(StableId)
            .Take(limit)
            .ToList();

        await DecorateAsync(merged, ct);
        return merged;
    }

    public async Task<ContentItem?> GetByIdAsync(int id, CancellationToken ct = default)
    {
        var item = await _db.ContentItems.AsNoTracking()
            .Include(c => c.Tags).ThenInclude(t => t.ContentTag)
            .FirstOrDefaultAsync(c => c.Id == id, ct);
        if (item is not null) await DecorateAsync(new[] { item }, ct);
        return item;
    }

    public async Task<ContentItem?> GetBySlugAsync(string slug, CancellationToken ct = default)
    {
        var normalized = slug.Trim();
        var item = await _db.ContentItems.AsNoTracking()
            .Include(c => c.Tags).ThenInclude(t => t.ContentTag)
            .FirstOrDefaultAsync(c => c.Slug == normalized, ct);
        if (item is not null) await DecorateAsync(new[] { item }, ct);
        return item;
    }

    public async Task<ContentItem?> GetByLegacyPostIdAsync(int legacyPostId, CancellationToken ct = default)
    {
        var item = await _db.ContentItems.AsNoTracking()
            .Include(c => c.Tags).ThenInclude(t => t.ContentTag)
            .FirstOrDefaultAsync(c => c.LegacyPostId == legacyPostId, ct);
        if (item is not null)
        {
            await DecorateAsync(new[] { item }, ct);
            return item;
        }

        var post = await _db.Posts.AsNoTracking().FirstOrDefaultAsync(p => p.PostId == legacyPostId, ct);
        return post is null ? null : FromLegacyPost(post);
    }

    public async Task<bool> IsVisibleToStudentAsync(
        int studentId, ContentItem item, CancellationToken ct = default)
    {
        if (!ContentStatuses.IsLive(item.Status, item.PublishAt, item.ExpireAt, DateTime.Now))
            return false;

        if (!ContentAudienceTypes.IsTargeted(item.AudienceType))
            return true;

        if (item.AudienceId is not int audienceId) return false;

        var scope = await LoadScopeAsync(studentId, ct);
        return item.AudienceType switch
        {
            ContentAudienceTypes.Category => scope.CategoryIds.Contains(audienceId),
            ContentAudienceTypes.Course => scope.CourseIds.Contains(audienceId),
            ContentAudienceTypes.Batch => scope.BatchIds.Contains(audienceId),
            _ => false
        };
    }

    public async Task<IReadOnlySet<int>> GetReadContentIdsAsync(
        int studentId, IReadOnlyCollection<int>? contentItemIds = null, CancellationToken ct = default)
    {
        if (contentItemIds is { Count: 0 }) return new HashSet<int>();

        var query = _db.ContentReads.AsNoTracking().Where(r => r.StudentId == studentId);
        if (contentItemIds is not null)
        {
            var ids = contentItemIds.ToList();
            query = query.Where(r => ids.Contains(r.ContentItemId));
        }

        var read = await query.Select(r => r.ContentItemId).Distinct().ToListAsync(ct);
        return new HashSet<int>(read);
    }

    public async Task<bool> MarkReadAsync(int studentId, int contentItemId, CancellationToken ct = default)
    {
        if (contentItemId <= 0 || studentId <= 0) return false;

        var known = await _db.ContentItems.AsNoTracking().AnyAsync(c => c.Id == contentItemId, ct) &&
                    await _db.Students.AsNoTracking().AnyAsync(s => s.StudentId == studentId, ct);
        if (!known) return false;

        if (await _db.ContentReads.AsNoTracking().AnyAsync(
                r => r.StudentId == studentId && r.ContentItemId == contentItemId, ct))
            return true;

        var read = new ContentRead
        {
            StudentId = studentId,
            ContentItemId = contentItemId,
            ReadAt = DateTime.Now
        };
        _db.ContentReads.Add(read);

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // A concurrent tab inserted the same marker; the unique key keeps one row.
            _db.Entry(read).State = EntityState.Detached;
        }

        return true;
    }

    public Task<int> GetReadCountAsync(int contentItemId, CancellationToken ct = default) =>
        _db.ContentReads.AsNoTracking().CountAsync(r => r.ContentItemId == contentItemId, ct);

    public async Task<ContentAnalyticsSnapshot> GetAnalyticsAsync(CancellationToken ct = default)
    {
        var now = DateTime.Now;
        var published = _db.ContentItems.AsNoTracking().Where(c =>
            (c.Status == ContentStatuses.Published ||
             (c.Status == ContentStatuses.Scheduled && c.PublishAt != null)) &&
            (c.PublishAt == null || c.PublishAt <= now) &&
            (c.ExpireAt == null || c.ExpireAt >= now));

        var totalPublished = await published.CountAsync(ct);
        var publishedIds = await published.Select(c => c.Id).ToListAsync(ct);

        var readCounts = publishedIds.Count == 0
            ? new List<ReadCountRow>()
            : (await _db.ContentReads.AsNoTracking()
                .Where(r => publishedIds.Contains(r.ContentItemId))
                .GroupBy(r => r.ContentItemId)
                .Select(g => new ReadCountRow(g.Key, g.Count()))
                .ToListAsync(ct));

        var totalReads = readCounts.Sum(r => r.Count);
        var itemsRead = readCounts.Count;
        var readRate = totalPublished == 0
            ? 0m
            : Math.Round(itemsRead / (decimal)totalPublished, 4);

        var topContent = await BuildTopContentAsync(readCounts, ct);
        var byType = await BuildTypeBreakdownAsync(published, readCounts, ct);
        var byAudience = await BuildAudienceBreakdownAsync(published, readCounts, ct);
        var byCategory = await BuildCategoryBreakdownAsync(publishedIds, readCounts, ct);

        return new ContentAnalyticsSnapshot(
            totalPublished,
            totalReads,
            itemsRead,
            Math.Max(0, totalPublished - itemsRead),
            readRate,
            topContent,
            byType,
            byCategory,
            byAudience);
    }

    private async Task<IReadOnlyList<ContentAnalyticsTopItem>> BuildTopContentAsync(
        List<ReadCountRow> readCounts, CancellationToken ct)
    {
        var top = readCounts
            .OrderByDescending(r => r.Count)
            .ThenBy(r => r.ContentItemId)
            .Take(10)
            .ToList();
        if (top.Count == 0) return Array.Empty<ContentAnalyticsTopItem>();

        var ids = top.Select(r => r.ContentItemId).ToList();
        var items = await _db.ContentItems.AsNoTracking()
            .Where(c => ids.Contains(c.Id))
            .Select(c => new { c.Id, c.Title, c.Type })
            .ToListAsync(ct);
        var byId = items.ToDictionary(i => i.Id);

        return top
            .Where(r => byId.ContainsKey(r.ContentItemId))
            .Select(r =>
            {
                var item = byId[r.ContentItemId];
                return new ContentAnalyticsTopItem(
                    item.Id, item.Title, item.Type, ContentTypes.Label(item.Type), r.Count);
            })
            .ToList();
    }

    private async Task<IReadOnlyList<ContentAnalyticsBreakdown>> BuildTypeBreakdownAsync(
        IQueryable<ContentItem> published, List<ReadCountRow> readCounts, CancellationToken ct)
    {
        var counts = await published.GroupBy(c => c.Type)
            .Select(g => new CountRow(g.Key, g.Count()))
            .ToListAsync(ct);
        var meta = await LoadReadMetaAsync(readCounts, ct);
        var readByType = AggregateReads(readCounts, meta, m => m.Type);

        return counts
            .Select(c => new ContentAnalyticsBreakdown(
                c.Key,
                ContentTypes.Label(c.Key),
                c.Count,
                readByType.GetValueOrDefault(c.Key).Reads,
                readByType.GetValueOrDefault(c.Key).Items))
            .OrderByDescending(r => r.Count)
            .ThenBy(r => r.Key, StringComparer.Ordinal)
            .ToList();
    }

    private async Task<IReadOnlyList<ContentAnalyticsBreakdown>> BuildAudienceBreakdownAsync(
        IQueryable<ContentItem> published, List<ReadCountRow> readCounts, CancellationToken ct)
    {
        var counts = await published.GroupBy(c => c.AudienceType)
            .Select(g => new CountRow(g.Key, g.Count()))
            .ToListAsync(ct);
        var meta = await LoadReadMetaAsync(readCounts, ct);
        var readByAudience = AggregateReads(readCounts, meta, m => m.AudienceType);

        return counts
            .Select(c => new ContentAnalyticsBreakdown(
                c.Key,
                ContentAudienceTypes.Label(c.Key),
                c.Count,
                readByAudience.GetValueOrDefault(c.Key).Reads,
                readByAudience.GetValueOrDefault(c.Key).Items))
            .OrderByDescending(r => r.Count)
            .ThenBy(r => r.Key, StringComparer.Ordinal)
            .ToList();
    }

    private async Task<IReadOnlyList<ContentAnalyticsBreakdown>> BuildCategoryBreakdownAsync(
        List<int> publishedIds, List<ReadCountRow> readCounts, CancellationToken ct)
    {
        var categoryTags = await _db.ContentTags.AsNoTracking()
            .Where(t => t.Slug != null && t.Slug.StartsWith(ContentCategoryTags.SlugPrefix))
            .Select(t => new { t.Id, t.Slug })
            .ToListAsync(ct);
        if (categoryTags.Count == 0) return Array.Empty<ContentAnalyticsBreakdown>();

        var tagToCategory = new Dictionary<int, int>();
        foreach (var tag in categoryTags)
        {
            var categoryId = ContentCategoryTags.CategoryId(tag.Slug);
            if (categoryId.HasValue) tagToCategory[tag.Id] = categoryId.Value;
        }
        if (tagToCategory.Count == 0) return Array.Empty<ContentAnalyticsBreakdown>();

        var names = await _db.ContentCategories.AsNoTracking()
            .Select(c => new { c.Id, c.Name })
            .ToDictionaryAsync(c => c.Id, c => c.Name, ct);

        var tagIds = tagToCategory.Keys.ToList();
        var links = publishedIds.Count == 0
            ? new List<CategoryLinkRow>()
            : await _db.ContentItemTags.AsNoTracking()
                .Where(t => tagIds.Contains(t.ContentTagId) && publishedIds.Contains(t.ContentItemId))
                .Select(t => new CategoryLinkRow(t.ContentItemId, t.ContentTagId))
                .ToListAsync(ct);

        var readByItem = readCounts.ToDictionary(r => r.ContentItemId, r => r.Count);
        var categories = new Dictionary<int, (int Count, int Reads, HashSet<int> Items)>();
        var categorizedItems = new HashSet<int>();

        foreach (var link in links)
        {
            if (!tagToCategory.TryGetValue(link.ContentTagId, out var categoryId)) continue;
            categorizedItems.Add(link.ContentItemId);

            var entry = categories.TryGetValue(categoryId, out var current)
                ? current
                : (Count: 0, Reads: 0, Items: new HashSet<int>());
            entry.Count++;
            if (readByItem.TryGetValue(link.ContentItemId, out var reads))
            {
                entry.Reads += reads;
                entry.Items.Add(link.ContentItemId);
            }
            categories[categoryId] = entry;
        }

        var rows = categories
            .Select(pair => new ContentAnalyticsBreakdown(
                pair.Key.ToString(),
                names.TryGetValue(pair.Key, out var name) ? name : $"فئة #{pair.Key}",
                pair.Value.Count,
                pair.Value.Reads,
                pair.Value.Items.Count))
            .OrderByDescending(r => r.Count)
            .ThenBy(r => r.Label, StringComparer.CurrentCulture)
            .Take(20)
            .ToList();

        var uncategorizedCount = Math.Max(0, publishedIds.Count - categorizedItems.Count);
        if (uncategorizedCount > 0)
        {
            var uncategorizedReads = readCounts
                .Where(r => !categorizedItems.Contains(r.ContentItemId))
                .ToList();
            rows.Add(new ContentAnalyticsBreakdown(
                "none",
                "بدون فئة",
                uncategorizedCount,
                uncategorizedReads.Sum(r => r.Count),
                uncategorizedReads.Count));
        }

        return rows;
    }

    private async Task<Dictionary<int, ReadMetaRow>> LoadReadMetaAsync(
        List<ReadCountRow> readCounts, CancellationToken ct)
    {
        if (readCounts.Count == 0) return new Dictionary<int, ReadMetaRow>();
        var ids = readCounts.Select(r => r.ContentItemId).ToList();
        var meta = await _db.ContentItems.AsNoTracking()
            .Where(c => ids.Contains(c.Id))
            .Select(c => new ReadMetaRow(c.Id, c.Type, c.AudienceType))
            .ToListAsync(ct);
        return meta.ToDictionary(m => m.Id);
    }

    private static Dictionary<string, (int Reads, int Items)> AggregateReads(
        List<ReadCountRow> readCounts,
        Dictionary<int, ReadMetaRow> meta,
        Func<ReadMetaRow, string> keySelector)
    {
        var result = new Dictionary<string, (int Reads, int Items)>(StringComparer.Ordinal);
        foreach (var read in readCounts)
        {
            if (!meta.TryGetValue(read.ContentItemId, out var row)) continue;
            var key = keySelector(row);
            var current = result.TryGetValue(key, out var value) ? value : (0, 0);
            result[key] = (current.Item1 + read.Count, current.Item2 + 1);
        }
        return result;
    }

    private sealed record ReadCountRow(int ContentItemId, int Count);
    private sealed record CountRow(string Key, int Count);
    private sealed record ReadMetaRow(int Id, string Type, string AudienceType);
    private sealed record CategoryLinkRow(int ContentItemId, int ContentTagId);

    private async Task<List<ContentItem>> LoadUnmirroredPostsAsync(
        DateTime now, string? type, string? search, int limit, CancellationToken ct)
    {
        var mirrored = _db.ContentItems.Where(c => c.LegacyPostId != null)
            .Select(c => c.LegacyPostId!.Value);

        var query = _db.Posts.AsNoTracking()
            .Where(p => p.Status == "Published" &&
                        (p.PostType == "News" || p.PostType == "Post") &&
                        (p.PublishedAt == null || p.PublishedAt <= now) &&
                        !mirrored.Contains(p.PostId));

        if (!string.IsNullOrWhiteSpace(type))
        {
            query = type switch
            {
                ContentTypes.News => query.Where(p => p.PostType == "News"),
                ContentTypes.Announcement => query.Where(p => p.PostType != "News"),
                _ => query.Where(p => false)
            };
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(p => p.Title.Contains(term) || p.Content.Contains(term));
        }

        var posts = await query
            .OrderByDescending(p => p.PublishedAt ?? p.CreatedAt)
            .ThenByDescending(p => p.PostId)
            .Take(limit)
            .ToListAsync(ct);

        return posts.Select(FromLegacyPost).ToList();
    }

    private async Task<PortalScope> LoadScopeAsync(int studentId, CancellationToken ct)
    {
        var rows = await _db.Registrations.AsNoTracking()
            .Where(r => r.StudentId == studentId && r.Status != EnrollmentStatuses.Archived)
            .Select(r => new
            {
                r.CourseId,
                r.BatchId,
                CategoryId = r.Course != null ? (int?)r.Course.CategoryId : null
            })
            .ToListAsync(ct);

        return new PortalScope(
            rows.Select(r => r.CourseId).Distinct().ToList(),
            rows.Where(r => r.CategoryId.HasValue).Select(r => r.CategoryId!.Value).Distinct().ToList(),
            rows.Where(r => r.BatchId.HasValue).Select(r => r.BatchId!.Value).Distinct().ToList());
    }

    private async Task DecorateAsync(IReadOnlyList<ContentItem> items, CancellationToken ct)
    {
        if (items.Count == 0) return;

        var categories = await _db.ContentCategories.AsNoTracking()
            .Select(c => new { c.Id, c.Name })
            .ToDictionaryAsync(c => c.Id, c => c.Name, ct);

        var courseIds = items
            .Where(c => c.AudienceType == ContentAudienceTypes.Course && c.AudienceId != null)
            .Select(c => c.AudienceId!.Value).Distinct().ToList();
        var courses = courseIds.Count == 0
            ? new Dictionary<int, string>()
            : await _db.Courses.AsNoTracking()
                .Where(c => courseIds.Contains(c.CourseId))
                .Select(c => new { c.CourseId, c.CourseNameArabic })
                .ToDictionaryAsync(c => c.CourseId, c => c.CourseNameArabic ?? $"دورة #{c.CourseId}", ct);

        var batchIds = items
            .Where(c => c.AudienceType == ContentAudienceTypes.Batch && c.AudienceId != null)
            .Select(c => c.AudienceId!.Value).Distinct().ToList();
        var batches = batchIds.Count == 0
            ? new Dictionary<int, string>()
            : await _db.CourseBatches.AsNoTracking()
                .Where(b => batchIds.Contains(b.BatchId))
                .Select(b => new { b.BatchId, b.BatchCode })
                .ToDictionaryAsync(b => b.BatchId, b => b.BatchCode ?? $"دفعة #{b.BatchId}", ct);

        foreach (var item in items)
        {
            var categoryTag = item.Tags
                .Select(t => t.ContentTag)
                .FirstOrDefault(ContentCategoryTags.IsCategoryTag);
            item.CategoryId = ContentCategoryTags.CategoryId(categoryTag?.Slug);
            item.CategoryName = item.CategoryId is int id && categories.TryGetValue(id, out var name)
                ? name
                : categoryTag?.Name;

            item.AudienceLabel = item.AudienceType switch
            {
                ContentAudienceTypes.Category => item.AudienceId is int cid && categories.TryGetValue(cid, out var cn)
                    ? $"فئة: {cn}" : "فئة",
                ContentAudienceTypes.Course => item.AudienceId is int coid && courses.TryGetValue(coid, out var con)
                    ? $"دورة: {con}" : "دورة",
                ContentAudienceTypes.Batch => item.AudienceId is int bid && batches.TryGetValue(bid, out var bn)
                    ? $"دفعة: {bn}" : "دفعة",
                ContentAudienceTypes.Students => "جميع الطلاب",
                _ => "عام"
            };
        }
    }

    private static int StableId(ContentItem item) => item.Id > 0 ? item.Id : item.LegacyPostId ?? 0;

    private static ContentItem FromLegacyPost(Post post) => new()
    {
        Type = post.PostType == "News" ? ContentTypes.News : ContentTypes.Announcement,
        Title = post.Title,
        Summary = post.Content.Length > 300 ? post.Content[..300] : post.Content,
        Body = post.Content,
        CoverImageUrl = post.ImageUrl,
        Status = ContentStatuses.Published,
        PublishAt = post.PublishedAt ?? post.CreatedAt,
        Priority = ContentPriorities.Normal,
        AudienceType = ContentAudienceTypes.All,
        Author = post.Author,
        CreatedAt = post.CreatedAt,
        UpdatedAt = post.UpdatedAt,
        LegacyPostId = post.PostId,
        AudienceLabel = "عام"
    };

    private sealed record PortalScope(List<int> CourseIds, List<int> CategoryIds, List<int> BatchIds);
}
