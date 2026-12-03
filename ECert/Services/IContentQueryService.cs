using ECert.Models;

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
    int Skip = 0);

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

    /// <summary>Published items a specific student may see, including category/course/batch targeting.</summary>
    Task<IReadOnlyList<ContentItem>> GetPortalFeedAsync(int studentId, int take = 30, CancellationToken ct = default);

    Task<ContentItem?> GetByIdAsync(int id, CancellationToken ct = default);

    Task<ContentItem?> GetBySlugAsync(string slug, CancellationToken ct = default);
}
