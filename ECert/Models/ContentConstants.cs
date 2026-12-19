namespace ECert.Models;

/// <summary>Editorial lifecycle of a <see cref="ContentItem"/>.</summary>
public static class ContentStatuses
{
    public const string Draft = "Draft";
    public const string Published = "Published";

    public static readonly IReadOnlyList<string> Values = new[] { Draft, Published };

    // Be conservative while an older database is being upgraded: only Published is public.
    public static bool IsVisible(string? status) => status == Published;

    public static string Label(string? status) => IsVisible(status) ? "منشور" : "مسودة";

    public static string BadgeClass(string? status) => IsVisible(status)
        ? "bg-success-subtle text-success-emphasis"
        : "bg-secondary-subtle text-secondary-emphasis";

    public static bool CanTransition(string? from, string? to) => IsVisible(from)
        ? to == Draft
        : to == Published;

    /// <summary>True when the item should be visible on the public site or portal at <paramref name="now"/>.</summary>
    public static bool IsLive(string? status, DateTime? publishAt, DateTime? expireAt, DateTime now) =>
        IsVisible(status) && (publishAt is null || publishAt <= now) && (expireAt is null || expireAt >= now);
}

/// <summary>Editorial weight of a content item or an in-app notification.</summary>
public static class ContentPriorities
{
    public const string Normal = "Normal";
    public const string High = "High";
    public const string Urgent = "Urgent";

    public static readonly IReadOnlyList<string> Values = new[]
    {
        Normal, High, Urgent
    };

    public static int Weight(string? priority) => priority switch
    {
        Urgent => 3,
        High => 2,
        _ => 1
    };

    public static string Label(string? priority) => priority switch
    {
        Urgent => "عاجل",
        High => "مرتفع",
        Normal => "عادي",
        _ => priority ?? "عادي"
    };

    public static string BadgeClass(string? priority) => priority switch
    {
        Urgent => "bg-danger-subtle text-danger-emphasis",
        High => "bg-warning-subtle text-warning-emphasis",
        _ => "bg-light text-muted border"
    };
}
