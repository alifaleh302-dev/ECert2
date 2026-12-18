using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace ECert.Models;

/// <summary>
/// A single editorial item: news, announcement, alert, article or event. The legacy <see cref="Post"/>
/// rows are mirrored here once, keyed by <see cref="LegacyPostId"/>, while <c>Posts</c> stays intact
/// until the content module fully takes over.
/// </summary>
public class ContentItem
{
    [Key]
    public int Id { get; set; }

    [StringLength(40)]
    public string Type { get; set; } = ContentTypes.Announcement;

    [Required]
    [StringLength(300)]
    public string Title { get; set; } = string.Empty;

    [StringLength(200)]
    public string? Slug { get; set; }

    [StringLength(1000)]
    public string? Summary { get; set; }

    public string? Body { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public string? BodyMarkup { get; set; }

    [StringLength(500)]
    public string? CoverImageUrl { get; set; }

    [StringLength(40)]
    public string Status { get; set; } = ContentStatuses.Draft;

    public DateTime? PublishAt { get; set; }

    public DateTime? ExpireAt { get; set; }

    [StringLength(20)]
    public string Priority { get; set; } = ContentPriorities.Normal;

    public bool IsPinned { get; set; }

    [StringLength(30)]
    public string AudienceType { get; set; } = ContentAudienceTypes.All;

    public int? AudienceId { get; set; }

    [StringLength(120)]
    public string? Author { get; set; }

    [StringLength(120)]
    public string? Reviewer { get; set; }

    [StringLength(120)]
    public string? PublishedBy { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.Now;

    public DateTime? UpdatedAt { get; set; }

    /// <summary>Stable link to the legacy <see cref="Post"/> row, so the backfill is idempotent.</summary>
    public int? LegacyPostId { get; set; }

    public List<ContentItemTag> Tags { get; set; } = new();

    /// <summary>Editorial category resolved from the reserved category tag; never persisted as a column.</summary>
    [NotMapped]
    public int? CategoryId { get; set; }

    [NotMapped]
    public string? CategoryName { get; set; }

    /// <summary>Human-readable audience target (general, a category, a course or a batch).</summary>
    [NotMapped]
    public string? AudienceLabel { get; set; }
}

/// <summary>Administrator-managed grouping for editorial content.</summary>
public class ContentCategory
{
    [Key]
    public int Id { get; set; }

    [Required]
    [StringLength(120)]
    public string Name { get; set; } = string.Empty;

    [StringLength(200)]
    public string? Slug { get; set; }

    public int SortOrder { get; set; }

    public bool IsActive { get; set; } = true;
}

/// <summary>Free-form label attachable to many content items.</summary>
public class ContentTag
{
    [Key]
    public int Id { get; set; }

    [Required]
    [StringLength(120)]
    public string Name { get; set; } = string.Empty;

    [StringLength(200)]
    public string? Slug { get; set; }
}

/// <summary>Many-to-many join between content items and tags.</summary>
public class ContentItemTag
{
    public int ContentItemId { get; set; }
    public int ContentTagId { get; set; }

    public ContentItem? ContentItem { get; set; }
    public ContentTag? ContentTag { get; set; }
}

/// <summary>Per-student read marker for structured content.</summary>
public class ContentRead
{
    public int StudentId { get; set; }
    public int ContentItemId { get; set; }
    public DateTime ReadAt { get; set; } = DateTime.Now;
}
