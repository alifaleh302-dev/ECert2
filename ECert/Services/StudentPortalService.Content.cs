using ECert.Models;
using ECert.Models.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

/// <summary>
/// News, events, recommendations and content ranking for the student portal. Kept in its own partial
/// so the content and notification modules can evolve without editing the same file.
/// </summary>
public partial class StudentPortalService
{
    private readonly Dictionary<int, List<PortalNotice>> _newsCache = new();
    private EnrollmentScope? _scopeCache;
    private int _scopeStudentId;

    /// <summary>The content read model; the portal never applies its own visibility or ranking rules.</summary>
    private IContentQueryService ContentQuery => new ContentQueryService(_db);

    /// <summary>Public posts ordered by pin, publication date, and stable id.</summary>
    public async Task<IReadOnlyList<PortalNotice>> GetNewsAsync(
        int studentId, CancellationToken ct = default, int take = 30)
    {
        if (!_newsCache.TryGetValue(studentId, out var all))
        {
            all = await BuildNewsAsync(studentId, ct);
            _newsCache[studentId] = all;
        }

        var limit = Math.Clamp(take, 1, 100);
        return all.Count <= limit ? all : all.Take(limit).ToList();
    }

    private async Task<List<PortalNotice>> BuildNewsAsync(int studentId, CancellationToken ct)
    {
        var feed = await ContentQuery.GetPublicAsync(take: 100, ct: ct);
        var contentIds = feed.Where(item => item.Id > 0).Select(item => item.Id).ToList();
        var readIds = await ContentQuery.GetReadContentIdsAsync(studentId, contentIds, ct);
        return feed.Select(item => ToPortalNotice(item, readIds.Contains(item.Id))).ToList();
    }

    private static PortalNotice ToPortalNotice(ContentItem item, bool isRead)
    {
        var url = item.LegacyPostId is int legacyPostId
            ? $"/Posts/Details/{legacyPostId}"
            : !string.IsNullOrWhiteSpace(item.Slug)
                ? $"/Posts/Details/{item.Slug}"
                : $"/Posts/Details/{item.Id}";

        return new PortalNotice(
            item.LegacyPostId is int id ? $"p:{id}" : $"c:{item.Id}",
            "news",
            "خبر",
            item.Title,
            item.Summary ?? item.Body ?? string.Empty,
            url,
            item.PublishAt ?? item.CreatedAt,
            item.IsPinned,
            isRead,
            item.Id);
    }

    public async Task<PortalEventsPage> GetEventsAsync(int studentId, CancellationToken ct = default)
    {
        var scope = await LoadEnrollmentScopeAsync(studentId, ct);
        var news = await GetNewsAsync(studentId, ct, take: 40);
        var courses = await GetRecommendedCoursesAsync(studentId, ct, take: 12);
        var feed = await GetPersonalizedFeedAsync(studentId, ct, take: 20);
        return new PortalEventsPage(news, courses, scope.CategoryIds.Count > 0, feed);
    }

    /// <summary>Public posts, operational notifications, and courses relevant to the student.</summary>
    public async Task<IReadOnlyList<PortalFeedCard>> GetPersonalizedFeedAsync(
        int studentId, CancellationToken ct = default, int take = 12)
    {
        var scope = await LoadEnrollmentScopeAsync(studentId, ct);

        var content = await ContentQuery.GetPublicAsync(take: 60, ct: ct);
        var contentIds = content.Where(item => item.Id > 0).Select(item => item.Id).ToList();
        var readIds = await ContentQuery.GetReadContentIdsAsync(studentId, contentIds, ct);

        var notifications = await GetNotificationsAsync(studentId, ct, take: 50);
        var courses = await GetRecommendedCoursesAsync(studentId, ct, take: 6);

        var cards = new List<PortalFeedCard>();

        foreach (var item in content)
        {
            var url = item.Id > 0
                ? $"/portal/content/{item.Id}"
                : item.LegacyPostId is int legacyPostId
                    ? $"/Posts/Details/{legacyPostId}"
                    : !string.IsNullOrWhiteSpace(item.Slug) ? $"/Posts/Details/{item.Slug}" : null;

            cards.Add(new PortalFeedCard(
                item.LegacyPostId is int legacyId ? $"p:{legacyId}" : $"c:{item.Id}",
                "news",
                "خبر",
                item.Title,
                item.Summary ?? item.Body,
                url,
                item.PublishAt ?? item.CreatedAt,
                item.IsPinned,
                item.Id > 0 && readIds.Contains(item.Id),
                0,
                null,
                null,
                false,
                false));
        }

        foreach (var notification in notifications.Where(n => !n.IsRead).Take(10))
        {
            var isAlert = NotificationTypes.IsSecurityCritical(notification.Type) ||
                          notification.Type is NotificationTypes.PaymentReminder or NotificationTypes.PaymentReceipt;
            cards.Add(new PortalFeedCard(
                $"n:{notification.Key}",
                "notification",
                "إشعار",
                notification.Title,
                notification.Message,
                notification.Url ?? "/portal/notifications",
                notification.PublishedAt,
                notification.IsImportant,
                false,
                ContentPriorities.Weight(NotificationTypes.Priority(notification.Type)) * 10,
                null,
                NotificationReason(notification.Type),
                true,
                isAlert));
        }

        foreach (var course in courses)
        {
            var interestMatch = course.CategoryId is int id && scope.CategoryIds.Contains(id);
            cards.Add(new PortalFeedCard(
                $"course:{course.CourseId}",
                "course",
                "دورة",
                course.CourseName,
                course.ShortDescription,
                $"/portal/registration?courseId={course.CourseId}",
                course.StartDate ?? DateTime.Now,
                false,
                false,
                10,
                course.CategoryName,
                course.Reason,
                interestMatch,
                false));
        }

        return cards
            .OrderByDescending(card => card.IsPriorityAlert)
            .ThenByDescending(card => card.InterestMatch)
            .ThenByDescending(card => card.Priority)
            .ThenByDescending(card => card.Kind == "news" && card.IsImportant)
            .ThenByDescending(card => card.PublishedAt)
            .ThenBy(card => card.Id, StringComparer.Ordinal)
            .Take(Math.Clamp(take, 1, 50))
            .ToList();
    }

    private static string NotificationReason(string type) =>
        NotificationTypes.IsSecurityCritical(type)
            ? "تنبيه أمني يحتاج انتباهك"
            : type is NotificationTypes.PaymentReminder or NotificationTypes.PaymentReceipt
                ? "تنبيه دفع يحتاج انتباهك"
                : "إشعار جديد بانتظارك";

    /// <summary>
    /// Courses from the categories the student already studies, excluding what they are enrolled in.
    /// Falls back to the newest catalogue entries when the student has no enrollment history.
    /// </summary>
    public async Task<IReadOnlyList<PortalRecommendedCourse>> GetRecommendedCoursesAsync(
        int studentId, CancellationToken ct = default, int take = 6)
    {
        var scope = await LoadEnrollmentScopeAsync(studentId, ct);

        // Cap the candidate set in the database and load only live batches. Previously every course
        // (with all of its batches) was pulled into memory before ranking.
        var candidates = await _db.Courses.AsNoTracking()
            .Include(c => c.Category)
            .Include(c => c.Batches.Where(b =>
                b.Status == BatchStatuses.Published || b.Status == BatchStatuses.Open ||
                (b.Status == BatchStatuses.InProgress && b.RegistrationOpenDuringStudy)))
            .Where(c => c.Status == CourseStatuses.Published && !c.IsDeleted &&
                        !scope.CourseIds.Contains(c.CourseId) &&
                        !scope.ApplicationCourseIds.Contains(c.CourseId))
            .OrderByDescending(c => c.CreatedAt)
            .ThenBy(c => c.CourseId)
            .Take(200)
            .ToListAsync(ct);

        // A course with no published/open batch cannot be enrolled into, so it is not a suggestion.
        var viable = candidates.Where(c => BestBatch(c) is not null).ToList();
        if (viable.Count == 0) return Array.Empty<PortalRecommendedCourse>();

        IEnumerable<Course> ordered;
        if (scope.CategoryIds.Count > 0)
        {
            var categoryIds = scope.CategoryIds;
            ordered = viable
                .OrderByDescending(c => categoryIds.Contains(c.CategoryId))
                .ThenByDescending(c => c.HasAcceptingBatch)
                .ThenBy(c => BestBatchStart(c) ?? DateTime.MaxValue)
                .ThenBy(c => CourseName(c.CourseNameArabic, c.CourseNameEnglish, c.CourseName),
                    StringComparer.OrdinalIgnoreCase);
        }
        else
        {
            ordered = viable
                .OrderByDescending(c => c.CreatedAt)
                .ThenBy(c => c.CourseId);
        }

        return ordered.Take(Math.Clamp(take, 1, 24))
            .Select(c => ToRecommendedCourse(c, scope))
            .ToList();
    }

    private async Task<EnrollmentScope> LoadEnrollmentScopeAsync(int studentId, CancellationToken ct)
    {
        if (_scopeCache is not null && _scopeStudentId == studentId) return _scopeCache;

        var rows = await _db.Registrations.AsNoTracking()
            .Where(r => r.StudentId == studentId && r.Status != EnrollmentStatuses.Archived)
            .Select(r => new
            {
                r.CourseId,
                CategoryId = r.Course != null ? (int?)r.Course.CategoryId : null
            })
            .ToListAsync(ct);

        // Courses with a live (non-terminal) application should not be suggested back to the student.
        var applicationCourseIds = await _db.Applications.AsNoTracking()
            .Where(a => a.StudentId == studentId &&
                        a.Stage != ApplicationStages.Rejected &&
                        a.Stage != ApplicationStages.Withdrawn &&
                        a.Stage != ApplicationStages.Expired &&
                        a.Stage != ApplicationStages.Cancelled)
            .Select(a => a.CourseId)
            .Distinct()
            .ToListAsync(ct);

        var courseIds = rows.Select(r => r.CourseId).Distinct().ToList();
        var categoryIds = rows.Where(r => r.CategoryId.HasValue)
            .Select(r => r.CategoryId!.Value).Distinct().ToList();

        var scope = new EnrollmentScope(courseIds, categoryIds, applicationCourseIds);
        _scopeCache = scope;
        _scopeStudentId = studentId;
        return scope;
    }

    private static CourseBatch? BestBatch(Course course) =>
        course.Batches
            .Where(b => b.IsPubliclyListed)
            .OrderBy(b => b.StartDate ?? DateTime.MaxValue)
            .ThenBy(b => b.BatchId)
            .FirstOrDefault();

    private static DateTime? BestBatchStart(Course course) => BestBatch(course)?.StartDate;

    private static PortalRecommendedCourse ToRecommendedCourse(Course course, EnrollmentScope scope)
    {
        var batch = BestBatch(course);
        return new PortalRecommendedCourse(
            course.CourseId,
            CourseName(course.CourseNameArabic, course.CourseNameEnglish, course.CourseName),
            course.ImageUrl,
            course.Category?.CategoryName,
            course.ShortDescription,
            batch?.FinalPrice ?? 0m,
            batch?.StartDate,
            batch?.BatchCode,
            batch?.DeliveryModeLabel,
            RecommendationReason(course, scope),
            course.CategoryId);
    }

    private static string RecommendationReason(Course course, EnrollmentScope scope)
    {
        var categoryName = course.Category?.CategoryName;
        if (!string.IsNullOrWhiteSpace(categoryName) && scope.CategoryIds.Contains(course.CategoryId))
            return $"لأنك مهتم بفئة {categoryName}";
        if (!string.IsNullOrWhiteSpace(categoryName))
            return $"دورة جديدة في تخصص {categoryName}";
        return "دورة جديدة في تخصصك";
    }

    private sealed record EnrollmentScope(
        List<int> CourseIds,
        List<int> CategoryIds,
        List<int> ApplicationCourseIds);
}
