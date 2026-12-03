namespace ECert.Models;

/// <summary>Kinds of editorial content the centre publishes.</summary>
public static class ContentTypes
{
    public const string News = "News";
    public const string Announcement = "Announcement";
    public const string Alert = "Alert";
    public const string Article = "Article";
    public const string Event = "Event";

    public static readonly IReadOnlyList<string> Values = new[]
    {
        News, Announcement, Alert, Article, Event
    };

    public static string Label(string? type) => type switch
    {
        News => "خبر",
        Announcement => "إعلان",
        Alert => "تنبيه",
        Article => "مقال",
        Event => "فعالية",
        _ => type ?? "محتوى"
    };
}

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
}

/// <summary>Who a content item is addressed to.</summary>
public static class ContentAudienceTypes
{
    public const string All = "All";
    public const string Students = "Students";
    public const string Category = "Category";
    public const string Course = "Course";
    public const string Batch = "Batch";

    public static readonly IReadOnlyList<string> Values = new[]
    {
        All, Students, Category, Course, Batch
    };
}
