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

    private static readonly string[] AlertKeywords = { "هام", "عاجل", "مهم", "تنبيه", "إعلان" };

    /// <summary>
    /// Published news and announcements, ranked by the categories and course names the student is
    /// already enrolled in, then by editorial importance.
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
        var scope = await LoadEnrollmentScopeAsync(studentId, ct);
        var now = DateTime.Now;
        var posts = await _db.Posts.AsNoTracking()
            .Where(p => p.Status == "Published" &&
                        (p.PostType == "News" || p.PostType == "Post") &&
                        (p.PublishedAt == null || p.PublishedAt <= now))
            .OrderByDescending(p => p.PublishedAt ?? p.CreatedAt)
            .ThenByDescending(p => p.PostId)
            .Take(120)
            .Select(p => new { p.PostId, p.Title, p.Content, p.PostType, p.PublishedAt, p.CreatedAt })
            .ToListAsync(ct);

        var news = new List<PortalNotice>();
        foreach (var post in posts)
        {
            var haystack = $"{post.Title}\n{post.Content}";
            var score = 10;
            string? matchedCategory = null;

            foreach (var category in scope.CategoryNames)
            {
                if (category.Length > 0 && haystack.Contains(category, StringComparison.OrdinalIgnoreCase))
                {
                    score += 40;
                    matchedCategory = category;
                    break;
                }
            }

            if (scope.CourseNames.Any(name => name.Length > 0 &&
                    haystack.Contains(name, StringComparison.OrdinalIgnoreCase)))
                score += 30;

            var keywordMatch = AlertKeywords.Any(keyword =>
                haystack.Contains(keyword, StringComparison.Ordinal));

            if (keywordMatch) score += 20;

            var isNews = post.PostType == "News";
            news.Add(new PortalNotice(
                $"p:{post.PostId}",
                isNews ? "news" : "announcement",
                isNews ? "خبر" : "إعلان",
                post.Title,
                post.Content,
                $"/Posts/Details/{post.PostId}",
                post.PublishedAt ?? post.CreatedAt,
                // A single category mention is a relevance signal, not editorial importance.
                keywordMatch || score >= 70,
                score,
                matchedCategory));
        }

        return news
            .OrderByDescending(n => n.Priority)
            .ThenByDescending(n => n.PublishedAt)
            .ThenBy(n => n.Id, StringComparer.Ordinal)
            .Take(100)
            .ToList();
    }

    public async Task<PortalEventsPage> GetEventsAsync(int studentId, CancellationToken ct = default)
    {
        var scope = await LoadEnrollmentScopeAsync(studentId, ct);
        var news = await GetNewsAsync(studentId, ct, take: 40);
        var courses = await GetRecommendedCoursesAsync(studentId, ct, take: 12);
        return new PortalEventsPage(news, courses, scope.CategoryIds.Count > 0);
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
                CourseNameArabic = r.Course != null ? r.Course.CourseNameArabic : null,
                CourseNameLegacy = r.Course != null ? r.Course.CourseName : null,
                CategoryId = r.Course != null ? (int?)r.Course.CategoryId : null,
                CategoryName = r.Course != null && r.Course.Category != null
                    ? r.Course.Category.CategoryName
                    : null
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
        var categoryNames = rows.Where(r => !string.IsNullOrWhiteSpace(r.CategoryName))
            .Select(r => r.CategoryName!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var courseNames = rows
            .Select(r => CourseName(r.CourseNameArabic, null, r.CourseNameLegacy))
            .Where(name => name != "—" && !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        var scope = new EnrollmentScope(courseIds, categoryIds, categoryNames, courseNames, applicationCourseIds);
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
            RecommendationReason(course, scope));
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
        List<string> CategoryNames,
        List<string> CourseNames,
        List<int> ApplicationCourseIds);
}
