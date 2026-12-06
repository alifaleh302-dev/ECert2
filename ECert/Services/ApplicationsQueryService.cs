using ECert.Data;
using ECert.Models;
using ECert.Models.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

/// <summary>Filter and paging inputs for the admissions list, taken straight from the query string.</summary>
public sealed record ApplicationFilter(
    string? Stage,
    int? BatchId,
    int? CourseId,
    string? Search,
    int Page = 1,
    int PageSize = PagedResult<Application>.DefaultPageSize);

/// <summary>Everything the index view renders: one page of rows, the pickers and the stage counters.</summary>
public sealed record ApplicationsIndexReadModel(
    PagedResult<Application> Page,
    List<CourseBatch> Batches,
    List<Course> Courses,
    Dictionary<string, int> Counts);

/// <summary>The application with its student, batch, course, fees, enrollment and invoice loaded.</summary>
public sealed record ApplicationDetailsReadModel(
    Application Application,
    List<CourseBatch> TransferBatches);

/// <summary>
/// Read side of the admissions workspace. Owns the list filters, paging, pickers and stage totals,
/// and loads the detail row with every relation the view reads. Callers pass the allowed course ids
/// explicitly so the service never touches the request principal.
/// </summary>
public class ApplicationsQueryService
{
    private readonly ECertDbContext _db;

    public ApplicationsQueryService(ECertDbContext db) => _db = db;

    public async Task<ApplicationsIndexReadModel> GetIndexAsync(
        ApplicationFilter filter,
        IReadOnlyCollection<int>? allowedCourseIds,
        CancellationToken ct = default)
    {
        var filtered = ApplicationFiltering.Apply(
            _db.Applications.AsNoTracking(), filter, allowedCourseIds);

        var page = await filtered
            .Include(a => a.Student)
            .Include(a => a.Batch)
            .Include(a => a.Course)
            .Include(a => a.Enrollment)!.ThenInclude(r => r!.Invoice)
            .AsSplitQuery()
            .OrderByDescending(a => a.SubmittedAt)
            .ThenByDescending(a => a.ApplicationId)
            .ToPagedResultAsync(filtered, filter.Page, filter.PageSize, ct);

        return new ApplicationsIndexReadModel(
            page,
            await BatchPickerAsync(allowedCourseIds, ct),
            await CoursePickerAsync(allowedCourseIds, ct),
            await StageCountsAsync(allowedCourseIds, ct));
    }

    public async Task<ApplicationDetailsReadModel?> GetDetailsAsync(int id, CancellationToken ct = default)
    {
        var application = await _db.Applications
            .AsNoTracking()
            .Include(a => a.Student)
            .Include(a => a.Batch)
            .Include(a => a.Course)
            .Include(a => a.Fees)
            .Include(a => a.Enrollment)!.ThenInclude(r => r!.Invoice)
            .AsSplitQuery()
            .FirstOrDefaultAsync(a => a.ApplicationId == id, ct);

        if (application == null) return null;

        var transferBatches = application.BatchId > 0
            ? await TransferBatchPickerAsync(application.CourseId, application.BatchId, ct)
            : new List<CourseBatch>();

        return new ApplicationDetailsReadModel(application, transferBatches);
    }

    private async Task<Dictionary<string, int>> StageCountsAsync(
        IReadOnlyCollection<int>? allowedCourseIds, CancellationToken ct)
    {
        var query = _db.Applications.AsQueryable();
        if (allowedCourseIds is { } allowed)
            query = query.Where(a => allowed.Contains(a.CourseId));

        var counts = await query
            .GroupBy(a => a.Stage)
            .Select(g => new { Stage = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Stage, x => x.Count, ct);

        foreach (var stage in new[]
                 {
                     ApplicationStages.Submitted, ApplicationStages.UnderReview, ApplicationStages.Waitlisted,
                     ApplicationStages.CorrectionRequested, ApplicationStages.Approved, ApplicationStages.Enrolled,
                     ApplicationStages.Rejected, ApplicationStages.Withdrawn, ApplicationStages.Expired,
                     ApplicationStages.Cancelled
                 })
            counts.TryAdd(stage, 0);

        return counts;
    }

    private async Task<List<CourseBatch>> BatchPickerAsync(
        IReadOnlyCollection<int>? allowedCourseIds, CancellationToken ct)
    {
        var query = _db.CourseBatches.AsNoTracking().Include(b => b.Course).AsQueryable();
        if (allowedCourseIds is { } allowed)
            query = query.Where(b => allowed.Contains(b.CourseId));

        return await query
            .OrderByDescending(b => b.StartDate ?? b.CreatedAt)
            .Take(200)
            .ToListAsync(ct);
    }

    private async Task<List<Course>> CoursePickerAsync(
        IReadOnlyCollection<int>? allowedCourseIds, CancellationToken ct)
    {
        var query = _db.Courses.AsNoTracking().AsQueryable();
        if (allowedCourseIds is { } allowed)
            query = query.Where(c => allowed.Contains(c.CourseId));

        return await query.OrderBy(c => c.CourseNameArabic).ToListAsync(ct);
    }

    private async Task<List<CourseBatch>> TransferBatchPickerAsync(
        int courseId, int currentBatchId, CancellationToken ct) =>
        await _db.CourseBatches
            .AsNoTracking()
            .Where(b => b.CourseId == courseId &&
                        b.BatchId != currentBatchId &&
                        b.Status != BatchStatuses.Draft &&
                        b.Status != BatchStatuses.Cancelled &&
                        b.Status != BatchStatuses.Completed)
            .OrderBy(b => b.StartDate ?? DateTime.MaxValue)
            .ThenBy(b => b.BatchCode)
            .ToListAsync(ct);
}

/// <summary>Shared filter translation so the list and the export always agree on the result set.</summary>
internal static class ApplicationFiltering
{
    public static IQueryable<Application> Apply(
        IQueryable<Application> query,
        ApplicationFilter filter,
        IReadOnlyCollection<int>? allowedCourseIds)
    {
        if (allowedCourseIds is { } allowed)
            query = query.Where(a => allowed.Contains(a.CourseId));

        if (!string.IsNullOrWhiteSpace(filter.Stage))
            query = query.Where(a => a.Stage == filter.Stage);

        if (filter.BatchId.HasValue)
            query = query.Where(a => a.BatchId == filter.BatchId.Value);

        if (filter.CourseId.HasValue)
            query = query.Where(a => a.CourseId == filter.CourseId.Value);

        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var term = filter.Search.Trim();
            query = query.Where(a =>
                a.ApplicationNumber.Contains(term) ||
                (a.Student != null && (a.Student.FullName.Contains(term) || a.Student.Phone.Contains(term))));
        }

        return query;
    }
}
