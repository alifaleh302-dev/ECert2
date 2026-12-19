using ECert.Models;
using ECert.Models.ViewModels;

namespace ECert.Services;

/// <summary>Filter for the admin content workspace. All fields are optional.</summary>
public sealed record ContentQuery(
    string? Search = null,
    string? Type = null,
    string? Status = null,
    string? AudienceType = null,
    int? AudienceId = null,
    bool? IsPinned = null,
    int Take = 200,
    int Skip = 0,
    int? CategoryId = null,
    DateTime? From = null,
    DateTime? To = null);

/// <summary>
/// Read side of the content module. The admin workspace, the public site and the student portal all
/// query through this contract so their visibility rules cannot drift apart.
/// </summary>
public interface IContentQueryService
{
    /// <summary>Admin listing with filters; every status is returned.</summary>
    Task<IReadOnlyList<ContentItem>> GetAdminItemsAsync(ContentQuery query, CancellationToken ct = default);

    /// <summary>Published, unexpired items addressed to the general public.</summary>
    Task<IReadOnlyList<ContentItem>> GetPublishedAsync(int take = 30, CancellationToken ct = default);

    /// <summary>Published, unexpired public items with optional type and search filters.</summary>
    Task<IReadOnlyList<ContentItem>> GetPublicAsync(
        string? type = null, string? search = null, int take = 30, CancellationToken ct = default);

    /// <summary>Published items a specific student may see, including category/course/batch targeting.</summary>
    Task<IReadOnlyList<ContentItem>> GetPortalFeedAsync(int studentId, int take = 30, CancellationToken ct = default);

    Task<ContentItem?> GetByIdAsync(int id, CancellationToken ct = default);

    Task<ContentItem?> GetBySlugAsync(string slug, CancellationToken ct = default);

    /// <summary>Resolves an old <c>/Posts/Details/{id}</c> link through <see cref="ContentItem.LegacyPostId"/>.</summary>
    Task<ContentItem?> GetByLegacyPostIdAsync(int legacyPostId, CancellationToken ct = default);

    /// <summary>True when the item is live and its audience includes the student.</summary>
    Task<bool> IsVisibleToStudentAsync(int studentId, ContentItem item, CancellationToken ct = default);

    /// <summary>Content ids the student has already read, optionally limited to a candidate set.</summary>
    Task<IReadOnlySet<int>> GetReadContentIdsAsync(
        int studentId, IReadOnlyCollection<int>? contentItemIds = null, CancellationToken ct = default);

    /// <summary>Marks an item read for a student. Idempotent; returns false only for an unknown item.</summary>
    Task<bool> MarkReadAsync(int studentId, int contentItemId, CancellationToken ct = default);

    /// <summary>Number of distinct students who read an item.</summary>
    Task<int> GetReadCountAsync(int contentItemId, CancellationToken ct = default);

    /// <summary>Editorial overview with current drafts, live posts and recent student reads.</summary>
    Task<ContentOverviewSnapshot> GetOverviewAsync(CancellationToken ct = default);

    /// <summary>Aggregated content engagement, computed with capped SQL aggregates (no new tables).</summary>
    Task<ContentAnalyticsSnapshot> GetAnalyticsAsync(CancellationToken ct = default);
}
