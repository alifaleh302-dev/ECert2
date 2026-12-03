namespace ECert.Models.ViewModels;

/// <summary>One toggle in the portal preference matrix.</summary>
public sealed record PortalNotificationPreferenceRow(
    string Type,
    string Label,
    string Channel,
    bool IsEnabled,
    bool IsLocked);

/// <summary>Template list with its active filters, for the admin workspace.</summary>
public sealed class NotificationTemplateListViewModel
{
    public string? Key { get; init; }
    public string? Channel { get; init; }
    public string? Language { get; init; }
    public bool? IsActive { get; init; }
    public IReadOnlyList<NotificationTemplate> Templates { get; init; } = Array.Empty<NotificationTemplate>();
}

/// <summary>Rendered template preview with the sample variables used to render it.</summary>
public sealed class NotificationTemplatePreviewViewModel
{
    public required NotificationTemplate Template { get; init; }
    public string RenderedSubject { get; init; } = string.Empty;
    public string RenderedBody { get; init; } = string.Empty;
    public string StudentName { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
    public string? EntityType { get; init; }
    public int? EntityId { get; init; }
}

/// <summary>A delivery-log row with PII already masked.</summary>
public sealed record NotificationDeliveryRow(
    int NotificationId,
    string Recipient,
    string Contact,
    string NotificationType,
    string Channel,
    string Status,
    int RetryCount,
    DateTime CreatedAt,
    DateTime? SentAt,
    string? ErrorMessage,
    bool CanRetry);

/// <summary>Filtered, paged delivery log.</summary>
public sealed class NotificationDeliveryLogViewModel
{
    public string? Status { get; init; }
    public string? Channel { get; init; }
    public string? Type { get; init; }
    public DateTime? From { get; init; }
    public DateTime? To { get; init; }
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 50;
    public int TotalCount { get; init; }
    public IReadOnlyList<NotificationDeliveryRow> Rows { get; init; } = Array.Empty<NotificationDeliveryRow>();
    public int TotalPages => PageSize <= 0 ? 1 : Math.Max(1, (int)Math.Ceiling(TotalCount / (double)PageSize));
}

/// <summary>Dashboard counters for the notification workspace.</summary>
public sealed class NotificationAdminIndexViewModel
{
    public int TemplateCount { get; init; }
    public int ActiveTemplateCount { get; init; }
    public int FailedDeliveryCount { get; init; }
    public int QueuedDeliveryCount { get; init; }
    public int InAppNotificationCount { get; init; }
}
