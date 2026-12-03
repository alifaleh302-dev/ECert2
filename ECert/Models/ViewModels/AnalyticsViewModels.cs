namespace ECert.Models.ViewModels;

/// <summary>One row in a content analytics breakdown (by type, category or audience).</summary>
public sealed record ContentAnalyticsBreakdown(
    string Key,
    string Label,
    int Count,
    int Reads,
    int ReadItems);

/// <summary>One entry in the top-read content list, capped by the service.</summary>
public sealed record ContentAnalyticsTopItem(
    int ContentItemId,
    string Title,
    string Type,
    string TypeLabel,
    int ReadCount);

/// <summary>Aggregated content engagement for the admin analytics tab. No new tables are needed.</summary>
public sealed record ContentAnalyticsSnapshot(
    int TotalPublished,
    int TotalReads,
    int ItemsRead,
    int UnreadCount,
    decimal ReadRate,
    IReadOnlyList<ContentAnalyticsTopItem> TopContent,
    IReadOnlyList<ContentAnalyticsBreakdown> ByType,
    IReadOnlyList<ContentAnalyticsBreakdown> ByCategory,
    IReadOnlyList<ContentAnalyticsBreakdown> ByAudience)
{
    public int ReadPercent => TotalPublished <= 0
        ? 0
        : (int)Math.Round(ReadRate * 100, MidpointRounding.AwayFromZero);
}

/// <summary>Delivery outcome counts for one external channel.</summary>
public sealed record NotificationChannelStat(
    string Channel,
    string Label,
    int Total,
    int Sent,
    int Failed,
    int Queued,
    int Other)
{
    public decimal SuccessRate
    {
        get
        {
            var attempted = Sent + Failed;
            return attempted <= 0 ? 0m : Math.Round(Sent / (decimal)attempted, 4);
        }
    }

    public int SuccessPercent => (int)Math.Round(SuccessRate * 100, MidpointRounding.AwayFromZero);
}

/// <summary>How often a notification type appears in the portal inbox.</summary>
public sealed record NotificationTypeStat(string Type, string Label, int Count);

/// <summary>In-app read state plus external delivery outcomes for the notification workspace.</summary>
public sealed record NotificationEngagementSnapshot(
    int InAppTotal,
    int InAppRead,
    int InAppUnread,
    decimal InAppReadRate,
    IReadOnlyList<NotificationChannelStat> Channels,
    IReadOnlyList<NotificationTypeStat> TopTypes)
{
    public int InAppReadPercent => InAppTotal <= 0
        ? 0
        : (int)Math.Round(InAppReadRate * 100, MidpointRounding.AwayFromZero);
}
