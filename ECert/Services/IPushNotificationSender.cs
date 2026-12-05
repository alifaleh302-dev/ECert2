namespace ECert.Services;

/// <summary>Delivers one inbox event to the student's registered mobile installations.</summary>
public interface IPushNotificationSender
{
    /// <summary>False when Firebase credentials are absent; callers then leave the event unmarked.</summary>
    bool IsConfigured { get; }

    Task SendAsync(
        int studentId,
        string title,
        string body,
        string? url,
        string notificationType,
        string priority,
        CancellationToken ct = default);
}
