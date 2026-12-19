namespace ECert.Models;

/// <summary>Editorial lifecycle of a <see cref="ContentItem"/>.</summary>
public static class ContentStatuses
{
    public const string Draft = "Draft";
    public const string InReview = "InReview";
    public const string Scheduled = "Scheduled";
    public const string Published = "Published";
    public const string Expired = "Expired";
    public const string Archived = "Archived";

    public static readonly IReadOnlyList<string> Values = new[]
    {
        Draft, InReview, Scheduled, Published, Expired, Archived
    };

    public static bool IsVisible(string? status) => status is Published or Scheduled;

    public static string Label(string? status) => status switch
    {
        Draft => "مسودة",
        InReview => "قيد المراجعة",
        Scheduled => "مجدول",
        Published => "منشور",
        Expired => "منتهي",
        Archived => "مؤرشف",
        _ => status ?? "—"
    };

    public static string BadgeClass(string? status) => status switch
    {
        Draft => "bg-secondary-subtle text-secondary-emphasis",
        InReview => "bg-warning-subtle text-warning-emphasis",
        Scheduled => "bg-info-subtle text-info-emphasis",
        Published => "bg-success-subtle text-success-emphasis",
        Expired => "bg-dark-subtle text-dark-emphasis",
        Archived => "bg-light text-muted border",
        _ => "bg-secondary-subtle text-secondary-emphasis"
    };

    /// <summary>Editorial transitions. Publishing a scheduled item before its time is guarded by the action.</summary>
    public static bool CanTransition(string? from, string? to) => (from, to) switch
    {
        (Draft, InReview) => true,
        (Draft, Scheduled) => true,
        (Draft, Published) => true,
        (Draft, Archived) => true,
        (InReview, Draft) => true,
        (InReview, Scheduled) => true,
        (InReview, Published) => true,
        (InReview, Archived) => true,
        (Scheduled, Draft) => true,
        (Scheduled, Published) => true,
        (Scheduled, Archived) => true,
        (Published, Draft) => true,
        (Published, Archived) => true,
        (Expired, Draft) => true,
        (Expired, Archived) => true,
        (Archived, Draft) => true,
        _ => false
    };

    /// <summary>True when the item should be visible on the public site or portal at <paramref name="now"/>.</summary>
    public static bool IsLive(string? status, DateTime? publishAt, DateTime? expireAt, DateTime now)
    {
        if (status == Archived || status == Draft || status == InReview) return false;
        if (status != Published && status != Scheduled) return false;
        if (status == Scheduled && !publishAt.HasValue) return false;
        if (publishAt.HasValue && publishAt.Value > now) return false;
        if (expireAt.HasValue && expireAt.Value < now) return false;
        return true;
    }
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
