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

    private IQueryable<ContentItem> FilterAdminItems(ContentQuery query)
    {
        var items = _db.ContentItems.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            items = items.Where(c => c.Title.Contains(term) ||
                                     (c.Summary != null && c.Summary.Contains(term)) ||
                                     (c.Body != null && c.Body.Contains(term)));
        }
        if (query.Status == ContentStatuses.Published)
            items = items.Where(c => c.Status == ContentStatuses.Published);
        else if (query.Status == ContentStatuses.Draft)
            items = items.Where(c => c.Status != ContentStatuses.Published);
        if (query.IsPinned is not null) items = items.Where(c => c.IsPinned == query.IsPinned);
        if (query.From is DateTime from) items = items.Where(c => c.CreatedAt >= from.Date);
        if (query.To is DateTime to)
        {
            var exclusive = to.Date.AddDays(1);
            items = items.Where(c => c.CreatedAt < exclusive);
        }
        return items;
    }

    public Task<int> CountAdminItemsAsync(ContentQuery query, CancellationToken ct = default) =>
        FilterAdminItems(query).CountAsync(ct);

    public async Task<IReadOnlyList<ContentItem>> GetAdminItemsAsync(ContentQuery query, CancellationToken ct = default) =>
        await FilterAdminItems(query)
            .OrderByDescending(c => c.IsPinned)
            .ThenByDescending(c => c.UpdatedAt ?? c.CreatedAt)
            .ThenByDescending(c => c.Id)
            .Skip(Math.Max(query.Skip, 0))
            .Take(Math.Clamp(query.Take, 1, 500))
            .ToListAsync(ct);

    public Task<IReadOnlyList<ContentItem>> GetPublishedAsync(int take = 30, CancellationToken ct = default) =>
        GetPublicAsync(take: take, ct: ct);

    public async Task<IReadOnlyList<ContentItem>> GetPublicAsync(
        string? search = null, int take = 30, CancellationToken ct = default)
    {
        var now = DateTime.Now;
        var limit = Math.Clamp(take, 1, 200);
        var query = LiveItems(now);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(c => c.Title.Contains(term) ||
                                     (c.Summary != null && c.Summary.Contains(term)) ||
                                     (c.Body != null && c.Body.Contains(term)));
        }
        var items = await query.OrderByDescending(c => c.IsPinned)
            .ThenByDescending(c => c.PublishAt ?? c.CreatedAt)
            .ThenByDescending(c => c.Id)
            .Take(limit).ToListAsync(ct);
        var posts = await LoadUnmirroredPostsAsync(now, search, limit, ct);
        return items.Concat(posts)
            .OrderByDescending(c => c.IsPinned)
            .ThenByDescending(c => c.PublishAt ?? c.CreatedAt)
            .ThenByDescending(StableId)
            .Take(limit).ToList();
    }

    private IQueryable<ContentItem> LiveItems(DateTime now) => _db.ContentItems.AsNoTracking()
        .Where(c => c.Status == ContentStatuses.Published &&
                    (c.PublishAt == null || c.PublishAt <= now) &&
                    (c.ExpireAt == null || c.ExpireAt >= now));

    public Task<ContentItem?> GetByIdAsync(int id, CancellationToken ct = default) =>
        _db.ContentItems.AsNoTracking().Include(c => c.Tags).ThenInclude(t => t.ContentTag)
            .FirstOrDefaultAsync(c => c.Id == id, ct);

    public Task<ContentItem?> GetBySlugAsync(string slug, CancellationToken ct = default) =>
        _db.ContentItems.AsNoTracking().FirstOrDefaultAsync(c => c.Slug == slug.Trim(), ct);

    public async Task<ContentItem?> GetByLegacyPostIdAsync(int legacyPostId, CancellationToken ct = default)
    {
        var item = await _db.ContentItems.AsNoTracking().FirstOrDefaultAsync(c => c.LegacyPostId == legacyPostId, ct);
        if (item is not null) return item;

        // Keep a draft/archived legacy id reserved so it cannot fall through to an unrelated item.
        var post = await _db.Posts.AsNoTracking().FirstOrDefaultAsync(p => p.PostId == legacyPostId, ct);
        return post is null ? null : FromLegacyPost(post);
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
        var published = LiveItems(now);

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
        return new ContentAnalyticsSnapshot(
            totalPublished, totalReads, itemsRead, Math.Max(0, totalPublished - itemsRead), readRate, topContent);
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
            .Select(c => new { c.Id, c.Title })
            .ToListAsync(ct);
        var byId = items.ToDictionary(i => i.Id);

        return top
            .Where(r => byId.ContainsKey(r.ContentItemId))
            .Select(r =>
            {
                var item = byId[r.ContentItemId];
                return new ContentAnalyticsTopItem(
                    item.Id, item.Title, r.Count);
            })
            .ToList();
    }

    private sealed record ReadCountRow(int ContentItemId, int Count);

    private async Task<List<ContentItem>> LoadUnmirroredPostsAsync(
        DateTime now, string? search, int limit, CancellationToken ct)
    {
        var mirrored = _db.ContentItems.Where(c => c.LegacyPostId != null)
            .Select(c => c.LegacyPostId!.Value);

        var query = _db.Posts.AsNoTracking()
            .Where(p => p.Status == "Published" &&
                        (p.PostType == "News" || p.PostType == "Post") &&
                        (p.PublishedAt == null || p.PublishedAt <= now) &&
                        !mirrored.Contains(p.PostId));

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

    private static int StableId(ContentItem item) => item.LegacyPostId ?? item.Id;

    private static ContentItem FromLegacyPost(Post post) => new()
    {
        Title = post.Title,
        Summary = post.Content.Length > 300 ? post.Content[..300] : post.Content,
        Body = post.Content,
        CoverImageUrl = post.ImageUrl,
        Status = post.Status == "Published" ? ContentStatuses.Published : ContentStatuses.Draft,
        PublishAt = post.PublishedAt ?? post.CreatedAt,
        Author = post.Author,
        CreatedAt = post.CreatedAt,
        UpdatedAt = post.UpdatedAt,
        LegacyPostId = post.PostId
    };
}
