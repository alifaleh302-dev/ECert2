using System.ComponentModel.DataAnnotations;

namespace ECert.Models;

/// <summary>
/// Per-student read marker for an in-app notification. Notifications are stored once per delivery
/// channel, so the marker uses a stable key derived from the notification instead of a row id.
/// </summary>
public class StudentNotificationRead
{
    [Key]
    public int StudentNotificationReadId { get; set; }

    public int StudentId { get; set; }

    [StringLength(64)]
    public string NotificationKey { get; set; } = string.Empty;

    public DateTime ReadAt { get; set; } = DateTime.Now;
}
