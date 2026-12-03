using ECert.Data;
using ECert.Models;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

/// <summary>
/// EF-backed implementation of <see cref="IContentQueryService"/>. Portal scoping is resolved from
/// the student's live registrations, so a targeted item only reaches students it actually concerns.
/// Legacy posts that have not been mirrored yet are still readable, which keeps old links and the
/// portal feed working while <c>Posts</c> remains in place.
/// </summary>
public sealed class ContentQueryService : IContentQueryService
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
