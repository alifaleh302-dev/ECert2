using ECert.Data;
using ECert.Models;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

/// <summary>Filter inputs for the issued-certificates list, taken straight from the query string.</summary>
public sealed record CertificateIndexFilter(
    string? Search,
    int? CourseId,
    DateTime? IssueFrom,
    DateTime? IssueTo);

/// <summary>Filter inputs for the issue-certificates screen.</summary>
public sealed record CertificateIssueFilter(
    int? CourseId,
    int? BatchId,
    DateTime? RegistrationFrom,
    DateTime? RegistrationTo);

/// <summary>Everything the certificate list view renders: the matching rows and the course picker.</summary>
public sealed record CertificateIndexReadModel(
    List<Course> Courses,
    List<Certificate> Certificates);

/// <summary>Everything the issue screen renders: completed courses and the eligible registrations.</summary>
public sealed record CertificateIssueReadModel(
    List<Course> Courses,
    List<CourseBatch> Batches,
    List<Registration> EligibleRegistrations);

/// <summary>
/// Read side of the certificate screens. Owns the list filters and the certificate/registration
/// projections used by the issue and export paths. Callers pass the allowed course ids explicitly
/// so the service never touches the request principal.
/// </summary>
public class CertificateQueryService
{
    private readonly ECertDbContext _db;
    private readonly CertificateEligibilityService _eligibility;

    public CertificateQueryService(ECertDbContext db, CertificateEligibilityService eligibility)
    {
        _db = db;
        _eligibility = eligibility;
    }

    public async Task<CertificateIndexReadModel> GetIndexAsync(
        CertificateIndexFilter filter,
        IReadOnlyCollection<int>? allowedCourseIds,
        CancellationToken ct = default)
    {
        var certificates = await ApplyFilters(
                InScope(
                    _db.Certificates
                        .AsNoTracking()
                        .Include(c => c.Registration)
                        .ThenInclude(r => r!.Course),
                    allowedCourseIds),
                filter)
            .OrderByDescending(c => c.IssueDate)
            .ThenByDescending(c => c.CertificateId)
            .ToListAsync(ct);

        var courses = await InScope(_db.Courses.AsNoTracking(), allowedCourseIds)
            .OrderBy(c => c.CourseNameArabic)
            .ToListAsync(ct);

        return new CertificateIndexReadModel(courses, certificates);
    }

    public async Task<CertificateIssueReadModel> GetIssueAsync(
        CertificateIssueFilter filter,
        IReadOnlyCollection<int>? allowedCourseIds,
        CancellationToken ct = default)
    {
        var query = InScope(
                _db.Registrations
                    .AsNoTracking()
                    .Include(r => r.Course)
                    .Include(r => r.Batch)
                    .Include(r => r.Invoice).ThenInclude(i => i!.Items),
                allowedCourseIds)
            .Where(r => r.Status == EnrollmentStatuses.Completed
                        && !r.CertificateIssued
                        && r.Batch != null
                        && r.Batch.Status == BatchStatuses.Completed);

        if (filter.CourseId.HasValue)
            query = query.Where(r => r.CourseId == filter.CourseId.Value);
        if (filter.BatchId.HasValue)
            query = query.Where(r => r.BatchId == filter.BatchId.Value);

        if (filter.RegistrationFrom.HasValue)
        {
            var start = filter.RegistrationFrom.Value.Date;
            query = query.Where(r => r.RegistrationDate >= start);
        }

        if (filter.RegistrationTo.HasValue)
        {
            var end = filter.RegistrationTo.Value.Date.AddDays(1);
            query = query.Where(r => r.RegistrationDate < end);
        }

        var registrations = await query
            .OrderByDescending(r => r.RegistrationDate)
            .ThenBy(r => r.FullName)
            .ToListAsync(ct);

        var eligible = await FilterEligibleForIssueAsync(registrations, ct);

        var courses = await InScope(_db.Courses.AsNoTracking(), allowedCourseIds)
            .Where(c => c.Batches.Any(b => b.Status == BatchStatuses.Completed))
            .OrderBy(c => c.CourseNameArabic)
            .ToListAsync(ct);

        var batchesQuery = _db.CourseBatches.AsNoTracking()
            .Where(b => b.Status == BatchStatuses.Completed);
        if (allowedCourseIds is { Count: > 0 })
            batchesQuery = batchesQuery.Where(b => allowedCourseIds.Contains(b.CourseId));
        if (filter.CourseId.HasValue)
            batchesQuery = batchesQuery.Where(b => b.CourseId == filter.CourseId.Value);
        var batches = await batchesQuery
            .OrderByDescending(b => b.StartDate ?? b.CreatedAt)
            .ThenByDescending(b => b.BatchId)
            .ToListAsync(ct);

        return new CertificateIssueReadModel(courses, batches, eligible);
    }

    /// <summary>
    /// Loads the selected registrations for a bulk issue, keeping tracking because the caller
    /// marks <see cref="Registration.CertificateIssued"/> and saves them.
    /// </summary>
    public async Task<List<Registration>> GetIssueCandidatesAsync(
        IReadOnlyCollection<int> registrationIds,
        IReadOnlyCollection<int>? allowedCourseIds,
        CancellationToken ct = default)
    {
        var ids = registrationIds.ToList();
        if (ids.Count == 0) return new List<Registration>();

        return await InScope(
                _db.Registrations
                    .Include(r => r.Course)
                    .Include(r => r.Batch)
                    .Include(r => r.Invoice).ThenInclude(i => i!.Items),
                allowedCourseIds)
            .Where(r => ids.Contains(r.RegistrationId)
                        && r.Status == EnrollmentStatuses.Completed
                        && !r.CertificateIssued
                        && r.Batch != null
                        && r.Batch.Status == BatchStatuses.Completed)
            .OrderBy(r => r.RegistrationId)
            .ToListAsync(ct);
    }

    public async Task<List<Registration>> FilterEligibleForIssueAsync(
        IReadOnlyCollection<Registration> registrations,
        CancellationToken ct = default)
    {
        var (eligible, _) = await EvaluateEligibilityAsync(registrations, ct);
        return eligible;
    }

    public async Task<(List<Registration> Eligible, int BlockedCount)> EvaluateEligibilityAsync(
        IReadOnlyCollection<Registration> registrations,
        CancellationToken ct = default)
    {
        var list = registrations as IList<Registration> ?? registrations.ToList();
        if (list.Count == 0) return (new List<Registration>(), 0);

        var feeBatches = await _eligibility.BatchIdsWithCertificateFeeAsync(
            list.Where(r => r.BatchId.HasValue).Select(r => r.BatchId!.Value).Distinct().ToList());

        var registrationIds = list.Select(r => r.RegistrationId).ToList();
        var pendingRefunds = await _db.Refunds.AsNoTracking()
            .Where(r => registrationIds.Contains(r.RegistrationId) &&
                        r.Status == RefundStatus.PendingApproval)
            .Select(r => r.RegistrationId)
            .Distinct()
            .ToListAsync(ct);
        var pendingRefundSet = pendingRefunds.ToHashSet();

        var blockedCount = list.Count(r =>
            !_eligibility.Evaluate(r, r.BatchId.HasValue && feeBatches.Contains(r.BatchId.Value),
                pendingRefundSet.Contains(r.RegistrationId)).Eligible);
        var eligible = list
            .Where(r => _eligibility.Evaluate(r, r.BatchId.HasValue && feeBatches.Contains(r.BatchId.Value),
                pendingRefundSet.Contains(r.RegistrationId)).Eligible)
            .ToList();

        return (eligible, blockedCount);
    }

    /// <summary>Selected certificates for export; partners are only loaded for PDF rendering.</summary>
    public async Task<List<Certificate>> GetSelectedForExportAsync(
        IReadOnlyCollection<int> certificateIds,
        IReadOnlyCollection<int>? allowedCourseIds,
        bool includePartners,
        bool orderByCertificateId,
        CancellationToken ct = default)
    {
        var ids = certificateIds.ToList();
        if (ids.Count == 0) return new List<Certificate>();

        var query = BuildExportQuery(includePartners, allowedCourseIds)
            .Where(c => ids.Contains(c.CertificateId))
            .OrderByDescending(c => c.IssueDate);

        if (orderByCertificateId)
            query = query.ThenByDescending(c => c.CertificateId);

        return await query.ToListAsync(ct);
    }

    /// <summary>Certificates matching the list filters for export, bounded by <paramref name="take"/>.</summary>
    public async Task<List<Certificate>> GetFilteredForExportAsync(
        CertificateIndexFilter filter,
        IReadOnlyCollection<int>? allowedCourseIds,
        bool includePartners,
        int? take,
        CancellationToken ct = default)
    {
        IQueryable<Certificate> query = ApplyFilters(
                BuildExportQuery(includePartners, allowedCourseIds), filter)
            .OrderByDescending(c => c.IssueDate)
            .ThenByDescending(c => c.CertificateId);

        if (take.HasValue)
            query = query.Take(take.Value);

        return await query.ToListAsync(ct);
    }

    private IQueryable<Certificate> BuildExportQuery(
        bool includePartners,
        IReadOnlyCollection<int>? allowedCourseIds)
    {
        IQueryable<Certificate> query = _db.Certificates.AsNoTracking();
        query = includePartners
            ? query.Include(c => c.Registration)
                .ThenInclude(r => r!.Course)
                .ThenInclude(c => c!.Partners)
            : query.Include(c => c.Registration)
                .ThenInclude(r => r!.Course);

        return InScope(query, allowedCourseIds);
    }

    private static IQueryable<Certificate> ApplyFilters(
        IQueryable<Certificate> query,
        CertificateIndexFilter filter)
    {
        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var trimmedSearch = filter.Search.Trim();
            query = query.Where(c =>
                c.TraineeName.Contains(trimmedSearch) ||
                (c.CourseNameEnglish != null && c.CourseNameEnglish.Contains(trimmedSearch)) ||
                (c.CourseNameArabic != null && c.CourseNameArabic.Contains(trimmedSearch)) ||
                c.CourseName.Contains(trimmedSearch) ||
                c.CertificateNumber.Contains(trimmedSearch) ||
                c.PublicId.Contains(trimmedSearch));
        }

        if (filter.CourseId.HasValue)
            query = query.Where(c => c.Registration != null && c.Registration.CourseId == filter.CourseId.Value);

        if (filter.IssueFrom.HasValue)
        {
            var start = filter.IssueFrom.Value.Date;
            query = query.Where(c => c.IssueDate >= start);
        }

        if (filter.IssueTo.HasValue)
        {
            var end = filter.IssueTo.Value.Date.AddDays(1);
            query = query.Where(c => c.IssueDate < end);
        }

        return query;
    }

    private static IQueryable<Certificate> InScope(
        IQueryable<Certificate> query,
        IReadOnlyCollection<int>? allowedCourseIds)
    {
        if (allowedCourseIds is not { } allowed) return query;

        var ids = allowed.ToList();
        return query.Where(c => c.Registration != null && ids.Contains(c.Registration.CourseId));
    }

    private static IQueryable<Course> InScope(
        IQueryable<Course> query,
        IReadOnlyCollection<int>? allowedCourseIds)
    {
        if (allowedCourseIds is not { } allowed) return query;

        var ids = allowed.ToList();
        return query.Where(c => ids.Contains(c.CourseId));
    }

    private static IQueryable<Registration> InScope(
        IQueryable<Registration> query,
        IReadOnlyCollection<int>? allowedCourseIds)
    {
        if (allowedCourseIds is not { } allowed) return query;

        var ids = allowed.ToList();
        return query.Where(r => ids.Contains(r.CourseId));
    }
}
