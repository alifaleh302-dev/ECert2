using System.ComponentModel.DataAnnotations;

namespace ECert.Models;

/// <summary>Reusable message body for a notification type, channel and language.</summary>
public class NotificationTemplate
{
    [Key]
    public int Id { get; set; }

    [Required]
    [StringLength(120)]
    public string Key { get; set; } = string.Empty;

    [Required]
    [StringLength(20)]
    public string Channel { get; set; } = "SMS";

    [StringLength(200)]
    public string? Subject { get; set; }

    public string Body { get; set; } = string.Empty;

    [StringLength(10)]
    public string Language { get; set; } = "ar";

    public bool IsActive { get; set; } = true;

    public DateTime CreatedAt { get; set; } = DateTime.Now;

    public DateTime? UpdatedAt { get; set; }
}

/// <summary>Whether a student wants a notification type on a delivery channel.</summary>
public class NotificationPreference
{
    public int StudentId { get; set; }

    [StringLength(80)]
    public string NotificationType { get; set; } = string.Empty;

    [StringLength(20)]
    public string Channel { get; set; } = "SMS";

    public bool IsEnabled { get; set; } = true;
}

/// <summary>
/// In-app inbox row for a student. Delivery channels still write to <see cref="AppNotification"/>;
/// this table is the portal inbox that carries read state on the row itself.
/// </summary>
public class InAppNotification
{
    [Key]
    public int Id { get; set; }

    public int StudentId { get; set; }

    [StringLength(80)]
    public string NotificationType { get; set; } = string.Empty;

    [Required]
    [StringLength(200)]
    public string Title { get; set; } = string.Empty;

    public string Body { get; set; } = string.Empty;

    [StringLength(500)]
    public string? Url { get; set; }

    [StringLength(20)]
    public string Priority { get; set; } = ContentPriorities.Normal;

    /// <summary>Stable event key; when present it prevents duplicate inbox rows per student.</summary>
    [StringLength(128)]
    public string? DedupeKey { get; set; }

    [StringLength(80)]
    public string? RelatedEntityType { get; set; }

    public int? RelatedEntityId { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.Now;

    public DateTime? ReadAt { get; set; }
}
