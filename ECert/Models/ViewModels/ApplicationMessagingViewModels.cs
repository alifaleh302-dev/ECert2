namespace ECert.Models.ViewModels;

/// <summary>One row of the application message timeline.</summary>
public sealed record ApplicationMessageTimelineItem(
    int MessageId,
    DateTime CreatedAt,
    string CreatedBy,
    string Channel,
    string MaskedRecipient,
    string Status,
    string Body,
    string? ErrorMessage,
    int RetryCount,
    bool CanRetry);

/// <summary>Channel availability and masked destination for the composer.</summary>
public sealed record ApplicationMessageChannelOption(
    string Channel,
    string Label,
    string? MaskedRecipient,
    bool Available,
    string? Reason);

/// <summary>Prefix keeps the ids unique when the composer is rendered inside several decision forms.</summary>
public sealed record ApplicationMessageComposerModel(string Prefix, bool WithToggle, bool Compact = false);
