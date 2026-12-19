using ECert.Models;
using ECert.Models.ViewModels;

namespace ECert.Services;

/// <summary>Values needed to put one event in a student's in-app inbox.</summary>
public sealed record InAppNotificationRequest(
    int StudentId,
    string NotificationType,
    string Title,
    string Body,
    string? Url = null,
    string Priority = ContentPriorities.Normal,
    string? DedupeKey = null,
    string? RelatedEntityType = null,
    int? RelatedEntityId = null,
    bool ShowInPortal = true);

/// <summary>
/// The student's in-app inbox. Delivery channels keep writing to <see cref="AppNotification"/>; this
/// contract owns the portal inbox and its read state.
/// </summary>
public interface INotificationInboxService
{
    Task<IReadOnlyList<InAppNotification>> GetInboxAsync(
        int studentId, int take = 100, CancellationToken ct = default);

    Task<int> GetUnreadCountAsync(int studentId, CancellationToken ct = default);

    Task<bool> MarkReadAsync(int studentId, int notificationId, CancellationToken ct = default);

    Task<int> MarkAllReadAsync(int studentId, CancellationToken ct = default);

    /// <summary>
    /// Creates an inbox row, or returns the existing one when <see cref="InAppNotificationRequest.DedupeKey"/>
    /// already exists for the student.
    /// </summary>
    Task<InAppNotification> EnqueueAsync(InAppNotificationRequest request, CancellationToken ct = default);

    /// <summary>
    /// Whether an external channel may be used for this type. Security-critical types always return
    /// true; an absent preference row means enabled.
    /// </summary>
    Task<bool> IsChannelEnabledAsync(
        int studentId, string notificationType, string channel, CancellationToken ct = default);

    Task<IReadOnlyList<NotificationPreference>> GetPreferencesAsync(
        int studentId, CancellationToken ct = default);

    /// <summary>Upserts preference rows, forcing security-critical types on.</summary>
    Task SavePreferencesAsync(
        int studentId, IEnumerable<NotificationPreference> preferences, CancellationToken ct = default);

    /// <summary>
    /// In-app read rate, delivery outcomes by channel and the most frequent notification types.
    /// Aggregated in SQL and capped so the admin tab stays cheap.
    /// </summary>
    Task<NotificationEngagementSnapshot> GetEngagementAsync(CancellationToken ct = default);
}
