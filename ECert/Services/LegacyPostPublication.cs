using ECert.Data;
using ECert.Models;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

internal static class LegacyPostPublication
{
    /// <summary>The old public clients are still supported, but a nonpublic editorial mirror wins.</summary>
    public static IQueryable<Post> PublicLegacyPosts(this ECertDbContext db, DateTime now) =>
        db.Posts.AsNoTracking().Where(p => p.Status == "Published" &&
            (p.PublishedAt == null || p.PublishedAt <= now) &&
            !db.ContentItems.Any(c => c.LegacyPostId == p.PostId &&
                ((c.Status != ContentStatuses.Published && c.Status != ContentStatuses.Scheduled) ||
                 (c.Status == ContentStatuses.Scheduled && c.PublishAt == null) ||
                 (c.PublishAt != null && c.PublishAt > now) ||
                 (c.ExpireAt != null && c.ExpireAt < now))));
}
