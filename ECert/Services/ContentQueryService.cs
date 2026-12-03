using ECert.Data;
using ECert.Models;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

/// <summary>
/// EF-backed implementation of <see cref="IContentQueryService"/>. Portal scoping is resolved from
/// the student's live registrations, so a targeted item only reaches students it actually concerns.
/// </summary>
public sealed class ContentQueryService : IContentQueryService
{
    private readonly ECertDbContext _db;

    public ContentQueryService(ECertDbContext db) => _db = db;

    public async Task<IReadOnlyList<ContentItem>> GetAdminItemsAsync(ContentQuery query, CancellationToken ct = default)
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

        var take = Math.Clamp(query.Take, 1, 500);
        var skip = Math.Max(query.Skip, 0);

        return await items
            .OrderByDescending(c => c.IsPinned)
            .ThenByDescending(c => c.UpdatedAt ?? c.CreatedAt)
            .ThenByDescending(c => c.Id)
            .Skip(skip)
            .Take(take)
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<ContentItem>> GetPublishedAsync(int take = 30, CancellationToken ct = default)
    {
        var now = DateTime.Now;
        return await _db.ContentItems.AsNoTracking()
            .Where(c => c.Status == ContentStatuses.Published &&
                        c.AudienceType == ContentAudienceTypes.All &&
                        (c.PublishAt == null || c.PublishAt <= now) &&
                        (c.ExpireAt == null || c.ExpireAt >= now))
            .OrderByDescending(c => c.IsPinned)
            .ThenByDescending(c => c.PublishAt ?? c.CreatedAt)
            .ThenByDescending(c => c.Id)
            .Take(Math.Clamp(take, 1, 200))
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<ContentItem>> GetPortalFeedAsync(
        int studentId, int take = 30, CancellationToken ct = default)
    {
        var scope = await LoadScopeAsync(studentId, ct);
        var now = DateTime.Now;

        var courseIds = scope.CourseIds;
        var categoryIds = scope.CategoryIds;
        var batchIds = scope.BatchIds;

        return await _db.ContentItems.AsNoTracking()
            .Where(c => c.Status == ContentStatuses.Published &&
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
            .Take(Math.Clamp(take, 1, 200))
            .ToListAsync(ct);
    }

    public Task<ContentItem?> GetByIdAsync(int id, CancellationToken ct = default) =>
        _db.ContentItems.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct);

    public Task<ContentItem?> GetBySlugAsync(string slug, CancellationToken ct = default)
    {
        var normalized = slug.Trim();
        return _db.ContentItems.AsNoTracking()
            .FirstOrDefaultAsync(c => c.Slug == normalized, ct);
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

    private sealed record PortalScope(List<int> CourseIds, List<int> CategoryIds, List<int> BatchIds);
}
