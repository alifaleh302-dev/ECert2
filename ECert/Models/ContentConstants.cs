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

    public static string Icon(string? type) => type switch
    {
        News => "bi-newspaper",
        Announcement => "bi-megaphone",
        Alert => "bi-exclamation-triangle",
        Article => "bi-file-text",
        Event => "bi-calendar-event",
        _ => "bi-collection"
    };

    public static string PortalKind(string? type) => type switch
    {
        News => "news",
        Announcement => "announcement",
        Alert => "alert",
        Article => "article",
        Event => "event",
        _ => "announcement"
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

    public static string Label(string? audience) => audience switch
    {
        All => "عام",
        Students => "جميع الطلاب",
        Category => "فئة",
        Course => "دورة",
        Batch => "دفعة",
        _ => audience ?? "عام"
    };

    public static bool IsTargeted(string? audience) =>
        audience is Category or Course or Batch;
}

/// <summary>
/// Editorial categories are linked to content through a reserved tag, because the content table has
/// no category column. The prefix keeps these rows out of the normal tag picker.
/// </summary>
public static class ContentCategoryTags
{
    public const string SlugPrefix = "content-category-";

    public static string Slug(int categoryId) => $"{SlugPrefix}{categoryId}";

    public static string Name(string categoryName) => $"فئة: {categoryName}";

    public static int? CategoryId(string? slug)
    {
        if (string.IsNullOrWhiteSpace(slug) || !slug.StartsWith(SlugPrefix, StringComparison.Ordinal))
            return null;
        return int.TryParse(slug[SlugPrefix.Length..], out var id) ? id : null;
    }

    public static bool IsCategoryTag(ContentTag? tag) =>
        tag?.Slug is { } slug && slug.StartsWith(SlugPrefix, StringComparison.Ordinal);
}
