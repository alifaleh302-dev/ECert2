using ECert.Models;
using ECert.Models.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

public sealed partial class ContentQueryService
{
    public async Task<ContentOverviewSnapshot> GetOverviewAsync(CancellationToken ct = default)
    {
        var now = DateTime.Now;
        var recentReadCutoff = now.AddDays(-7);
        var items = _db.ContentItems.AsNoTracking();
        var published = items.Where(c => c.Status == ContentStatuses.Published &&
            (c.PublishAt == null || c.PublishAt <= now) &&
            (c.ExpireAt == null || c.ExpireAt >= now));

        static IQueryable<ContentOverviewPost> Recent(IQueryable<ContentItem> posts) => posts
            .OrderByDescending(c => c.UpdatedAt ?? c.CreatedAt).ThenByDescending(c => c.Id)
            .Select(c => new ContentOverviewPost(c.Id, c.Title, c.UpdatedAt ?? c.CreatedAt));

        var draft = await Recent(items.Where(c => c.Status == ContentStatuses.Draft)).FirstOrDefaultAsync(ct);
        var latest = await Recent(published).Take(2).ToListAsync(ct);

        // ContentReads stores one first-read marker per student and post. These are not public page views.
        var counts = _db.ContentReads.AsNoTracking()
            .Where(r => r.ReadAt >= recentReadCutoff && r.ReadAt <= now)
            .GroupBy(r => r.ContentItemId)
            .Select(g => new { Id = g.Key, Count = g.Count() });
        var mostRead = await published.Join(counts, c => c.Id, r => r.Id,
                (post, reads) => new { post.Id, post.Title, reads.Count })
            .OrderByDescending(r => r.Count).ThenByDescending(r => r.Id)
            .Take(3)
            .Select(r => new ContentOverviewRead(r.Id, r.Title, r.Count))
            .ToListAsync(ct);

        return new ContentOverviewSnapshot(draft, latest, mostRead);
    }
}
