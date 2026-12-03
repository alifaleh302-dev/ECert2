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

    /// <summary>
    /// Published content addressed to the student, already ranked by the shared content service:
    /// pinned, then priority, then audience match, then recency.
    /// </summary>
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
        var feed = await ContentQuery.GetPortalFeedAsync(studentId, take: 100, ct: ct);
        var contentIds = feed.Where(item => item.Id > 0).Select(item => item.Id).ToList();
        var readIds = await ContentQuery.GetReadContentIdsAsync(studentId, contentIds, ct);
        return feed.Select(item => ToPortalNotice(item, readIds.Contains(item.Id))).ToList();
    }

    private static PortalNotice ToPortalNotice(ContentItem item, bool isRead)
    {
        var weight = ContentPriorities.Weight(item.Priority);
        var url = item.LegacyPostId is int legacyPostId
            ? $"/Posts/Details/{legacyPostId}"
            : !string.IsNullOrWhiteSpace(item.Slug)
                ? $"/Posts/Details/{item.Slug}"
                : $"/Posts/Details/{item.Id}";

        return new PortalNotice(
            item.LegacyPostId is int id ? $"p:{id}" : $"c:{item.Id}",
            ContentTypes.PortalKind(item.Type),
            ContentTypes.Label(item.Type),
            item.Title,
            item.Summary ?? item.Body ?? string.Empty,
            url,
            item.PublishAt ?? item.CreatedAt,
            item.IsPinned || weight >= 2,
            weight * 10,
            item.AudienceLabel ?? ContentAudienceTypes.Label(item.AudienceType),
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

    /// <summary>
    /// The «مخصص لك» feed. Candidates are targeted content, important/unread notifications and
    /// recommended courses that are not already enrolled or under a live application. The order is
    /// explicit: alert bucket, audience match (course &gt; category &gt; batch &gt; all), interest
    /// match (enrolled categories and recent reads), priority, then recency.
    /// </summary>
    public async Task<IReadOnlyList<PortalFeedCard>> GetPersonalizedFeedAsync(
        int studentId, CancellationToken ct = default, int take = 12)
    {
        var scope = await LoadEnrollmentScopeAsync(studentId, ct);
        var interest = await LoadInterestScopeAsync(studentId, scope, ct);

        var content = await ContentQuery.GetPortalFeedAsync(studentId, take: 60, ct: ct);
        var contentIds = content.Where(item => item.Id > 0).Select(item => item.Id).ToList();
        var readIds = await ContentQuery.GetReadContentIdsAsync(studentId, contentIds, ct);

        var notifications = await GetNotificationsAsync(studentId, ct, take: 50);
        var courses = await GetRecommendedCoursesAsync(studentId, ct, take: 6);

        var cards = new List<PortalFeedCard>();

        foreach (var item in content)
        {
            var weight = ContentPriorities.Weight(item.Priority);
            var audienceRank = item.AudienceType switch
            {
                ContentAudienceTypes.Course => 3,
                ContentAudienceTypes.Category => 2,
                ContentAudienceTypes.Batch => 1,
                _ => 0
            };
            var interestMatch = interest.MatchesContent(item);
            var isAlert = item.IsPinned || (item.Type == ContentTypes.Alert && weight >= 2);
            var url = item.Id > 0
                ? $"/portal/content/{item.Id}"
                : item.LegacyPostId is int legacyPostId
                    ? $"/Posts/Details/{legacyPostId}"
                    : !string.IsNullOrWhiteSpace(item.Slug) ? $"/Posts/Details/{item.Slug}" : null;

            cards.Add(new PortalFeedCard(
                item.LegacyPostId is int legacyId ? $"p:{legacyId}" : $"c:{item.Id}",
                ContentTypes.PortalKind(item.Type),
                ContentTypes.Label(item.Type),
                item.Title,
                item.Summary ?? item.Body,
                url,
                item.PublishAt ?? item.CreatedAt,
                isAlert,
                item.Id > 0 && readIds.Contains(item.Id),
                weight * 10,
                item.CategoryName,
                ContentReason(item, interestMatch),
                item.AudienceType,
                audienceRank,
                interestMatch,
                isAlert));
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
                "Notification",
                0,
                true,
                isAlert));
        }

        foreach (var course in courses)
        {
            var interestMatch = interest.MatchesCourse(course.CategoryId);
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
                "Course",
                0,
                interestMatch,
                false));
        }

        return cards
            .OrderByDescending(card => card.IsPriorityAlert)
            .ThenByDescending(card => card.AudienceRank)
            .ThenByDescending(card => card.InterestMatch)
            .ThenByDescending(card => card.Priority)
            .ThenByDescending(card => card.PublishedAt)
            .ThenBy(card => card.Id, StringComparer.Ordinal)
            .Take(Math.Clamp(take, 1, 50))
            .ToList();
    }

    private static string ContentReason(ContentItem item, bool interestMatch) => item.AudienceType switch
    {
        ContentAudienceTypes.Course => $"محتوى مخصص لـ{item.AudienceLabel}",
        ContentAudienceTypes.Category => $"لأنك مهتم بـ{item.AudienceLabel}",
        ContentAudienceTypes.Batch => $"محتوى مخصص لـ{item.AudienceLabel}",
        _ when item.IsPinned => "مثبت من المركز",
        _ when interestMatch => "مقترح بناءً على اهتماماتك",
        _ => "إعلان عام من المركز"
    };

    private static string NotificationReason(string type) =>
        NotificationTypes.IsSecurityCritical(type)
            ? "تنبيه أمني يحتاج انتباهك"
            : type is NotificationTypes.PaymentReminder or NotificationTypes.PaymentReceipt
                ? "تنبيه دفع يحتاج انتباهك"
                : "إشعار جديد بانتظارك";

    private async Task<InterestScope> LoadInterestScopeAsync(
        int studentId, EnrollmentScope scope, CancellationToken ct)
    {
        var courseCategoryIds = new HashSet<int>(scope.CategoryIds);
        var courseCategoryNames = courseCategoryIds.Count == 0
            ? new HashSet<string>(StringComparer.Ordinal)
            : (await _db.Categories.AsNoTracking()
                .Where(c => courseCategoryIds.Contains(c.CategoryId))
                .Select(c => c.CategoryName)
                .ToListAsync(ct))
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .ToHashSet(StringComparer.Ordinal);

        var readContentCategoryIds = new HashSet<int>();
        var recentReadIds = await _db.ContentReads.AsNoTracking()
            .Where(r => r.StudentId == studentId)
            .OrderByDescending(r => r.ReadAt)
            .Select(r => r.ContentItemId)
            .Take(50)
            .ToListAsync(ct);

        if (recentReadIds.Count > 0)
        {
            var slugs = await _db.ContentItemTags.AsNoTracking()
                .Where(t => recentReadIds.Contains(t.ContentItemId) &&
                            t.ContentTag != null && t.ContentTag.Slug != null &&
                            t.ContentTag.Slug.StartsWith(ContentCategoryTags.SlugPrefix))
                .Select(t => t.ContentTag!.Slug)
                .ToListAsync(ct);

            foreach (var slug in slugs)
            {
                var categoryId = ContentCategoryTags.CategoryId(slug);
                if (categoryId.HasValue) readContentCategoryIds.Add(categoryId.Value);
            }
        }

        return new InterestScope(courseCategoryIds, courseCategoryNames, readContentCategoryIds);
    }

    private sealed record InterestScope(
        HashSet<int> CourseCategoryIds,
        HashSet<string> CourseCategoryNames,
        HashSet<int> ReadContentCategoryIds)
    {
        /// <summary>A content item matches when its editorial category matches an enrolled course
        /// category by name, or when it belongs to a category the student recently read.</summary>
        public bool MatchesContent(ContentItem item) =>
            (item.CategoryId is int id && ReadContentCategoryIds.Contains(id)) ||
            (!string.IsNullOrWhiteSpace(item.CategoryName) && CourseCategoryNames.Contains(item.CategoryName));

        public bool MatchesCourse(int? categoryId) =>
            categoryId is int id && CourseCategoryIds.Contains(id);
    }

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
                b.Status == BatchStatuses.Published || b.Status == BatchStatuses.Open))
            .Where(c => c.Status != CourseStatuses.Draft && c.Status != CourseStatuses.Archived &&
                        c.Status != CourseStatuses.Completed &&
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
                .ThenByDescending(c => c.Status == CourseStatuses.OpenForRegistration)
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

    private static CourseBatch? BestBatch(Course course)
    {
        var today = DateTime.Today;
        return course.Batches
            .Where(b => (b.Status == BatchStatuses.Published || b.Status == BatchStatuses.Open) &&
                        (!b.RegistrationOpenTo.HasValue || b.RegistrationOpenTo.Value.Date >= today))
            .OrderBy(b => b.StartDate ?? DateTime.MaxValue)
            .ThenBy(b => b.BatchId)
            .FirstOrDefault();
    }

    private static DateTime? BestBatchStart(Course course) =>
        BestBatch(course)?.StartDate ?? course.StartDate;

    private static PortalRecommendedCourse ToRecommendedCourse(Course course, EnrollmentScope scope)
    {
        var batch = BestBatch(course);
        return new PortalRecommendedCourse(
            course.CourseId,
            CourseName(course.CourseNameArabic, course.CourseNameEnglish, course.CourseName),
            course.ImageUrl,
            course.Category?.CategoryName,
            course.ShortDescription,
            course.FinalPrice,
            batch?.StartDate ?? course.StartDate,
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
