using System.Text.Json;
using ECert.Data;
using ECert.Models;
using ECert.Models.ViewModels;
using ECert.Services.Options;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ECert.Services;

public sealed record IdentityMatchSuggestion(
    string Kind,
    int? StudentId,
    int? ApplicationId,
    string? StudentNumber,
    string FullName,
    string? Phone,
    string? Email,
    string Reason,
    bool IsActive = true);

public sealed record IdentityConflict(string Kind, string Message, int? StudentId, int? ApplicationId);

public sealed record IdentityReviewFilter(
    string? Search,
    int? CourseId,
    int? BatchId,
    bool StaleOnly = false,
    int Page = 1,
    int PageSize = PagedResult<Application>.DefaultPageSize,
    string? AccountStatus = null,
    bool? PhoneVerified = null,
    DateTime? SubmittedFrom = null,
    DateTime? SubmittedTo = null,
    string? Sort = null);

public sealed record IdentityReviewQueue(
    PagedResult<Application> Page,
    Dictionary<string, int> Counts,
    List<Course> Courses,
    List<CourseBatch> Batches,
    IReadOnlySet<int>? MatchedApplicationIds = null,
    IReadOnlySet<int>? VerifiedPhoneApplicationIds = null,
    IReadOnlySet<int>? VerifiedAccountApplicationIds = null);

public sealed record IdentityReviewDetails(
    Application Application,
    ApplicationPhoneVerification? PhoneVerification,
    IReadOnlyList<IdentityMatchSuggestion> Suggestions,
    IReadOnlyList<IdentityConflict> Conflicts,
    IReadOnlyList<AuditLog> History,
    IReadOnlyList<Student> StudentSearchResults,
    IReadOnlyList<CourseBatch> TransferBatches,
    bool PhoneExists,
    bool EmailExists);

public sealed record IdentityActionOutcome(bool Ok, string? Error, string? AccessToken = null, int? StudentId = null);

public sealed record DuplicateGroup(string Key, int Count, DateTime? LatestSubmittedAt, string? SampleName);

public sealed record DuplicateReviewModel(
    PagedResult<Application> Unresolved,
    PagedResult<Application> Stale,
    IReadOnlyList<DuplicateGroup> PhoneGroups,
    IReadOnlyList<DuplicateGroup> EmailGroups,
    IReadOnlyList<DuplicateGroup> NameGroups,
    IReadOnlyList<Student> MergedStudents,
    int UnresolvedCount,
    int StaleCount,
    int MergedCount);

/// <summary>
/// Staff-side identity resolution. It proposes matches and conflicts from submitted data only, and
/// every mutation is an explicit staff decision that is audited. Suggestions are never exposed on the
/// public flow, so the guest cannot infer whether an account exists.
/// </summary>
public class ApplicationIdentityService
{
    private const int HistoryLimit = 100;
    private static readonly TimeSpan StaleAfter = TimeSpan.FromDays(3);

    private readonly ECertDbContext _db;
    private readonly AuditLogService _audit;
    private readonly GuestApplicationAccessTokenService _access;
    private readonly BatchCapacityService _capacity;
    private readonly NumberSequenceService _numbers;

    public ApplicationIdentityService(
        ECertDbContext db,
        AuditLogService audit,
        GuestApplicationAccessTokenService access,
        BatchCapacityService capacity,
        NumberSequenceService numbers)
    {
        _db = db;
        _audit = audit;
        _access = access;
        _capacity = capacity;
        _numbers = numbers;
    }

    public async Task<IdentityReviewQueue> GetQueueAsync(
        IdentityReviewFilter filter, IReadOnlyCollection<int>? allowedCourseIds, CancellationToken ct = default)
    {
        var baseQuery = UnresolvedQuery(allowedCourseIds);
        var query = ApplyFilters(baseQuery, filter);

        var ordered = string.Equals(filter.Sort, "newest", StringComparison.OrdinalIgnoreCase)
            ? query.OrderByDescending(a => a.SubmittedAt).ThenByDescending(a => a.ApplicationId)
            : query.OrderBy(a => a.SubmittedAt).ThenBy(a => a.ApplicationId);

        var page = await ordered
            .Include(a => a.Batch)
            .Include(a => a.Course)
            .ToPagedResultAsync(filter.Page, filter.PageSize, ct);

        var now = DateTime.Now;
        var staleCutoff = now - StaleAfter;
        var counts = new Dictionary<string, int>
        {
            ["unresolved"] = await baseQuery.CountAsync(ct),
            ["stale"] = await baseQuery.CountAsync(a => a.SubmittedAt < staleCutoff, ct),
            ["new"] = await NewAccountQuery(baseQuery).CountAsync(ct),
            ["matched"] = await MatchedAccountQuery(baseQuery).CountAsync(ct),
            ["verified"] = await VerifiedAccountQuery(baseQuery).CountAsync(ct),
            ["unverified"] = await UnverifiedAccountQuery(baseQuery).CountAsync(ct),
            ["phoneVerified"] = await VerifiedPhoneQuery(baseQuery).CountAsync(ct)
        };

        var matches = await MatchedApplicationIdsAsync(page.Items, ct);
        var verifiedIds = await VerifiedPhoneApplicationIdsAsync(page.Items, ct);
        var courses = await ScopedCoursesAsync(allowedCourseIds, ct);
        var batches = await ScopedBatchesAsync(allowedCourseIds, ct);
        return new IdentityReviewQueue(
            page, counts, courses, batches, matches.Matched, verifiedIds, matches.VerifiedAccounts);
    }

    public async Task<IReadOnlyList<PosIdentityApplication>> GetPosQueueAsync(
        int limit, IReadOnlyCollection<int>? allowedCourseIds, CancellationToken ct = default)
    {
        var applications = await UnresolvedQuery(allowedCourseIds)
            .Include(a => a.Course)
            .Include(a => a.Batch)
            .OrderByDescending(a => a.SubmittedAt)
            .ThenByDescending(a => a.ApplicationId)
            .Take(Math.Clamp(limit, 1, 20))
            .ToListAsync(ct);

        if (applications.Count == 0) return Array.Empty<PosIdentityApplication>();

        var ids = applications.Select(a => a.ApplicationId).ToList();
        var verifiedIds = await _db.ApplicationPhoneVerifications.AsNoTracking()
            .Where(v => v.ApplicationId != null && ids.Contains(v.ApplicationId.Value) &&
                        v.Purpose == ApplicationPhoneVerification.PurposeSubmit &&
                        v.VerifiedAt != null)
            .Select(v => v.ApplicationId!.Value)
            .Distinct()
            .ToListAsync(ct);
        var verifiedSet = verifiedIds.ToHashSet();

        var result = new List<PosIdentityApplication>(applications.Count);
        foreach (var application in applications)
        {
            var suggestions = await SuggestMatchesAsync(application, allowedCourseIds, ct);
            var conflicts = await ConflictsAsync(application, ct);
            var phone = PhoneNumbers.Normalize(application.SubmittedPhone);
            var email = StudentDirectoryService.NormalizeEmail(application.SubmittedEmail);
            var phoneExists = phone is not null && await _db.Students.AsNoTracking()
                .AnyAsync(s => s.Phone == phone && s.Status != StudentStatuses.Merged, ct);
            var emailExists = email is not null && await _db.Students.AsNoTracking()
                .AnyAsync(s => s.Email != null && s.Email.Trim().ToLower() == email &&
                               s.Status != StudentStatuses.Merged, ct);
            var canCreate = application.StudentId is null && application.EnrollmentId is null &&
                            phone is not null && !phoneExists && (email is null || !emailExists);

            result.Add(new PosIdentityApplication
            {
                ApplicationId = application.ApplicationId,
                Number = application.ApplicationNumber,
                Name = FirstNonEmpty(application.SubmittedFullNameArabic,
                    application.SubmittedFullNameEnglish) ?? "بدون اسم",
                Phone = application.SubmittedPhone,
                Email = application.SubmittedEmail,
                Course = application.Course?.CourseNameArabic ?? application.Course?.CourseName ?? string.Empty,
                Batch = application.Batch?.BatchCode ?? string.Empty,
                Stage = application.Stage,
                StageLabel = ApplicationStages.Label(application.Stage),
                SubmittedAt = application.SubmittedAt,
                PhoneVerified = verifiedSet.Contains(application.ApplicationId),
                CanCreateStudent = canCreate,
                CanDelete = application.EnrollmentId is null &&
                            application.Stage != ApplicationStages.Enrolled,
                Suggestions = suggestions.Select(s => new PosIdentitySuggestion
                {
                    StudentId = s.StudentId ?? 0,
                    StudentNumber = s.StudentNumber ?? string.Empty,
                    Name = s.FullName,
                    Phone = s.Phone,
                    Email = s.Email,
                    Kind = s.Kind,
                    Reason = s.Reason
                }).Where(s => s.StudentId > 0).ToList(),
                Conflicts = conflicts.Select(c => new PosIdentityConflict
                {
                    Kind = c.Kind,
                    Message = c.Message,
                    StudentId = c.StudentId,
                    ApplicationId = c.ApplicationId
                }).ToList()
            });
        }

        return result;
    }

    private IQueryable<Application> ApplyFilters(
        IQueryable<Application> query, IdentityReviewFilter filter)
    {
        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var term = filter.Search.Trim();
            query = query.Where(a =>
                a.ApplicationNumber.Contains(term) ||
                (a.SubmittedFullNameArabic != null && a.SubmittedFullNameArabic.Contains(term)) ||
                (a.SubmittedPhone != null && a.SubmittedPhone.Contains(term)) ||
                (a.SubmittedEmail != null && a.SubmittedEmail.Contains(term)));
        }

        if (filter.CourseId.HasValue) query = query.Where(a => a.CourseId == filter.CourseId.Value);
        if (filter.BatchId.HasValue) query = query.Where(a => a.BatchId == filter.BatchId.Value);
        if (filter.StaleOnly)
        {
            var cutoff = DateTime.Now - StaleAfter;
            query = query.Where(a => a.SubmittedAt < cutoff);
        }

        if (filter.SubmittedFrom is DateTime from)
            query = query.Where(a => a.SubmittedAt >= from.Date);

        if (filter.SubmittedTo is DateTime to)
        {
            var exclusiveTo = to.Date.AddDays(1);
            query = query.Where(a => a.SubmittedAt < exclusiveTo);
        }

        if (string.Equals(filter.AccountStatus, "new", StringComparison.OrdinalIgnoreCase))
            query = NewAccountQuery(query);
        else if (string.Equals(filter.AccountStatus, "matched", StringComparison.OrdinalIgnoreCase))
            query = MatchedAccountQuery(query);
        else if (string.Equals(filter.AccountStatus, "verified", StringComparison.OrdinalIgnoreCase))
            query = VerifiedAccountQuery(query);
        else if (string.Equals(filter.AccountStatus, "unverified", StringComparison.OrdinalIgnoreCase))
            query = UnverifiedAccountQuery(query);

        if (filter.PhoneVerified is bool verified)
            query = verified ? VerifiedPhoneQuery(query) : UnverifiedPhoneQuery(query);

        return query;
    }

    private IQueryable<Application> NewAccountQuery(IQueryable<Application> query) =>
        query.Where(a =>
            !string.IsNullOrEmpty(a.SubmittedPhone) &&
            !_db.Students.Any(s => s.Status != StudentStatuses.Merged && s.Phone == a.SubmittedPhone) &&
            (string.IsNullOrEmpty(a.SubmittedEmail) ||
             !_db.Students.Any(s => s.Status != StudentStatuses.Merged &&
                                    s.Email != null && s.Email.ToLower() == a.SubmittedEmail)));

    private IQueryable<Application> MatchedAccountQuery(IQueryable<Application> query) =>
        query.Where(a =>
            (!string.IsNullOrEmpty(a.SubmittedPhone) &&
             _db.Students.Any(s => s.Status != StudentStatuses.Merged && s.Phone == a.SubmittedPhone)) ||
            (!string.IsNullOrEmpty(a.SubmittedEmail) &&
             _db.Students.Any(s => s.Status != StudentStatuses.Merged &&
                                   s.Email != null && s.Email.ToLower() == a.SubmittedEmail)));

    private IQueryable<Application> VerifiedAccountQuery(IQueryable<Application> query) =>
        query.Where(a =>
            (!string.IsNullOrEmpty(a.SubmittedPhone) &&
             _db.Students.Any(s => s.Status != StudentStatuses.Merged &&
                                   s.Phone == a.SubmittedPhone &&
                                   s.PasswordHash != null && s.PasswordHash != "" &&
                                   (s.EmailVerifiedAt != null || s.PhoneVerifiedAt != null))) ||
            (!string.IsNullOrEmpty(a.SubmittedEmail) &&
             _db.Students.Any(s => s.Status != StudentStatuses.Merged &&
                                   s.Email != null && s.Email.ToLower() == a.SubmittedEmail &&
                                   s.PasswordHash != null && s.PasswordHash != "" &&
                                   (s.EmailVerifiedAt != null || s.PhoneVerifiedAt != null))));

    private IQueryable<Application> UnverifiedAccountQuery(IQueryable<Application> query) =>
        MatchedAccountQuery(query).Where(a => !_db.Students.Any(s =>
            s.Status != StudentStatuses.Merged &&
            ((!string.IsNullOrEmpty(a.SubmittedPhone) && s.Phone == a.SubmittedPhone) ||
             (!string.IsNullOrEmpty(a.SubmittedEmail) && s.Email != null &&
              s.Email.ToLower() == a.SubmittedEmail)) &&
            s.PasswordHash != null && s.PasswordHash != "" &&
            (s.EmailVerifiedAt != null || s.PhoneVerifiedAt != null)));

    private IQueryable<Application> VerifiedPhoneQuery(IQueryable<Application> query) =>
        query.Where(a => _db.ApplicationPhoneVerifications.Any(v =>
            v.ApplicationId == a.ApplicationId &&
            v.Purpose == ApplicationPhoneVerification.PurposeSubmit &&
            v.VerifiedAt != null));

    private IQueryable<Application> UnverifiedPhoneQuery(IQueryable<Application> query) =>
        query.Where(a => !_db.ApplicationPhoneVerifications.Any(v =>
            v.ApplicationId == a.ApplicationId &&
            v.Purpose == ApplicationPhoneVerification.PurposeSubmit &&
            v.VerifiedAt != null));

    private sealed record ApplicationMatchSets(HashSet<int> Matched, HashSet<int> VerifiedAccounts);

    private async Task<ApplicationMatchSets> MatchedApplicationIdsAsync(
        IReadOnlyList<Application> applications, CancellationToken ct)
    {
        var phones = applications
            .Select(a => a.SubmittedPhone)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct()
            .ToList();
        var emails = applications
            .Select(a => a.SubmittedEmail)
            .Where(e => !string.IsNullOrWhiteSpace(e))
            .Distinct()
            .ToList();
        if (phones.Count == 0 && emails.Count == 0)
            return new ApplicationMatchSets(new HashSet<int>(), new HashSet<int>());

        var students = await _db.Students.AsNoTracking()
            .Where(s => s.Status != StudentStatuses.Merged &&
                        (phones.Contains(s.Phone) ||
                         (s.Email != null && emails.Contains(s.Email.ToLower()))))
            .Select(s => new
            {
                s.Phone,
                s.Email,
                s.PasswordHash,
                s.EmailVerifiedAt,
                s.PhoneVerifiedAt
            })
            .ToListAsync(ct);

        var matched = new HashSet<int>();
        var verifiedAccounts = new HashSet<int>();
        foreach (var application in applications)
        {
            var matches = students.Where(s =>
                (!string.IsNullOrWhiteSpace(application.SubmittedPhone) &&
                 s.Phone == application.SubmittedPhone) ||
                (!string.IsNullOrWhiteSpace(application.SubmittedEmail) &&
                 s.Email != null &&
                 string.Equals(s.Email, application.SubmittedEmail,
                     StringComparison.OrdinalIgnoreCase))).ToList();

            if (matches.Count == 0) continue;
            matched.Add(application.ApplicationId);
            if (matches.Any(s => !string.IsNullOrWhiteSpace(s.PasswordHash) &&
                                 (s.EmailVerifiedAt != null || s.PhoneVerifiedAt != null)))
            {
                verifiedAccounts.Add(application.ApplicationId);
            }
        }

        return new ApplicationMatchSets(matched, verifiedAccounts);
    }

    private async Task<HashSet<int>> VerifiedPhoneApplicationIdsAsync(
        IReadOnlyList<Application> applications, CancellationToken ct)
    {
        var ids = applications.Select(a => a.ApplicationId).ToList();
        if (ids.Count == 0) return new HashSet<int>();

        var verified = await _db.ApplicationPhoneVerifications.AsNoTracking()
            .Where(v => v.ApplicationId.HasValue && ids.Contains(v.ApplicationId.Value) &&
                        v.Purpose == ApplicationPhoneVerification.PurposeSubmit &&
                        v.VerifiedAt != null)
            .Select(v => v.ApplicationId!.Value)
            .Distinct()
            .ToListAsync(ct);
        return verified.ToHashSet();
    }

    public async Task<int?> GetNextUnresolvedIdAsync(
        int? afterId, IReadOnlyCollection<int>? allowedCourseIds, CancellationToken ct = default)
    {
        var ids = await UnresolvedQuery(allowedCourseIds)
            .Where(a => a.Stage != ApplicationStages.CorrectionRequested &&
                        a.Stage != ApplicationStages.Cancelled &&
                        a.Stage != ApplicationStages.Rejected &&
                        a.Stage != ApplicationStages.Expired &&
                        a.Stage != ApplicationStages.Withdrawn)
            .OrderBy(a => a.SubmittedAt)
            .ThenBy(a => a.ApplicationId)
            .Select(a => a.ApplicationId)
            .Take(500)
            .ToListAsync(ct);

        if (ids.Count == 0) return null;
        if (afterId is null) return ids[0];

        var index = ids.IndexOf(afterId.Value);
        if (index >= 0)
            return index + 1 < ids.Count ? ids[index + 1] : null;

        return ids.FirstOrDefault(id => id != afterId.Value);
    }

    public async Task<IdentityReviewDetails?> GetDetailsAsync(
        int applicationId, IReadOnlyCollection<int>? allowedCourseIds, string? studentSearch,
        CancellationToken ct = default)
    {
        var application = await _db.Applications.AsNoTracking()
            .Include(a => a.Student)
            .Include(a => a.Batch)
            .Include(a => a.Course)
            .Include(a => a.Fees)
            .Include(a => a.Enrollment)!.ThenInclude(r => r!.Invoice)
            .AsSplitQuery()
            .FirstOrDefaultAsync(a => a.ApplicationId == applicationId, ct);

        if (application is null) return null;
        if (allowedCourseIds is { } allowed && !allowed.Contains(application.CourseId)) return null;

        var verification = await _db.ApplicationPhoneVerifications.AsNoTracking()
            .Where(v => v.ApplicationId == applicationId &&
                        v.Purpose == ApplicationPhoneVerification.PurposeSubmit &&
                        v.VerifiedAt != null)
            .OrderByDescending(v => v.VerifiedAt)
            .ThenByDescending(v => v.ApplicationPhoneVerificationId)
            .FirstOrDefaultAsync(ct);

        var suggestions = await SuggestMatchesAsync(application, allowedCourseIds, ct);
        var conflicts = await ConflictsAsync(application, ct);

        var normalizedPhone = PhoneNumbers.Normalize(application.SubmittedPhone);
        var normalizedEmail = StudentDirectoryService.NormalizeEmail(application.SubmittedEmail);
        var phoneExists = normalizedPhone is not null && await _db.Students.AsNoTracking()
            .AnyAsync(s => s.Phone == normalizedPhone && s.Status != StudentStatuses.Merged, ct);
        var emailExists = normalizedEmail is not null && await _db.Students.AsNoTracking()
            .AnyAsync(s => s.Email != null && s.Email.Trim().ToLower() == normalizedEmail &&
                           s.Status != StudentStatuses.Merged, ct);

        var history = await _db.AuditLogs.AsNoTracking()
            .Where(l => l.EntityType == "Application" && l.EntityId == applicationId)
            .OrderByDescending(l => l.Timestamp)
            .ThenByDescending(l => l.AuditLogId)
            .Take(HistoryLimit)
            .ToListAsync(ct);

        var students = string.IsNullOrWhiteSpace(studentSearch)
            ? new List<Student>()
            : await SearchStudentsAsync(studentSearch, allowedCourseIds, ct);

        var transfers = await _db.CourseBatches.AsNoTracking()
            .Where(b => b.CourseId == application.CourseId &&
                        b.BatchId != application.BatchId &&
                        b.Status != BatchStatuses.Draft &&
                        b.Status != BatchStatuses.Cancelled &&
                        b.Status != BatchStatuses.Completed)
            .OrderBy(b => b.StartDate ?? DateTime.MaxValue)
            .ThenBy(b => b.BatchCode)
            .ToListAsync(ct);

        return new IdentityReviewDetails(application, verification, suggestions, conflicts, history,
            students, transfers, phoneExists, emailExists);
    }

    public async Task<IReadOnlyList<IdentityMatchSuggestion>> SuggestMatchesAsync(
        Application application, IReadOnlyCollection<int>? allowedCourseIds, CancellationToken ct = default)
    {
        var phone = PhoneNumbers.Normalize(application.SubmittedPhone);
        var email = StudentDirectoryService.NormalizeEmail(application.SubmittedEmail);
        var suggestions = new Dictionary<int, (IdentityMatchSuggestion Row, List<string> Reasons)>();

        void Add(Student student, string kind, string reason, int? applicationId = null)
        {
            if (suggestions.TryGetValue(student.StudentId, out var existing))
            {
                if (!existing.Reasons.Contains(reason, StringComparer.Ordinal))
                    existing.Reasons.Add(reason);
                suggestions[student.StudentId] = existing;
                return;
            }

            suggestions[student.StudentId] = (
                new IdentityMatchSuggestion(kind, student.StudentId, applicationId,
                    student.StudentNumber, student.FullName, student.Phone, student.Email, reason,
                    student.Status == StudentStatuses.Active),
                new List<string> { reason });
        }

        var scopedStudents = ScopedStudents(allowedCourseIds);

        if (phone is not null)
        {
            var byPhone = await scopedStudents
                .Where(s => s.Phone == phone && s.Status != StudentStatuses.Merged)
                .Take(10)
                .ToListAsync(ct);
            foreach (var student in byPhone) Add(student, "phone", "رقم الهاتف مطابق");
        }

        if (email is not null)
        {
            var byEmail = await scopedStudents
                .Where(s => s.Email != null && s.Email.Trim().ToLower() == email &&
                            s.Status != StudentStatuses.Merged)
                .Take(10)
                .ToListAsync(ct);
            foreach (var student in byEmail) Add(student, "email", "البريد الإلكتروني مطابق");
        }

        if (phone is not null)
        {
            var priorApplications = await _db.Applications.AsNoTracking()
                .Include(a => a.Student)
                .Where(a => a.ApplicationId != application.ApplicationId &&
                            a.StudentId != null &&
                            a.Student != null &&
                            a.Student.Status != StudentStatuses.Merged &&
                            a.SubmittedPhone == phone &&
                            (allowedCourseIds == null || allowedCourseIds.Contains(a.CourseId)))
                .OrderByDescending(a => a.SubmittedAt)
                .Take(10)
                .ToListAsync(ct);

            foreach (var prior in priorApplications)
            {
                if (prior.Student is { } student)
                    Add(student, "application", "طلب سابق بنفس رقم الهاتف", prior.ApplicationId);
            }

            var priorEnrollments = await _db.Registrations.AsNoTracking()
                .Include(r => r.Student)
                .Where(r => r.Student != null && r.Student.Status != StudentStatuses.Merged &&
                            r.Student.Phone == phone &&
                            (allowedCourseIds == null || allowedCourseIds.Contains(r.CourseId)))
                .OrderByDescending(r => r.RegistrationDate)
                .Take(10)
                .ToListAsync(ct);

            foreach (var enrollment in priorEnrollments)
            {
                if (enrollment.Student is { } student)
                    Add(student, "enrollment", "قيد سابق بنفس رقم الهاتف");
            }
        }

        return suggestions.Values
            .Select(v => v.Row with { Reason = string.Join("، ", v.Reasons) })
            .OrderByDescending(s => s.Kind == "phone" ? 3 : s.Kind == "email" ? 2 : 1)
            .ThenBy(s => s.FullName)
            .ToList();
    }

    public async Task<IReadOnlyList<IdentityConflict>> ConflictsAsync(
        Application application, CancellationToken ct = default)
    {
        var conflicts = new List<IdentityConflict>();
        var phone = PhoneNumbers.Normalize(application.SubmittedPhone);
        var email = StudentDirectoryService.NormalizeEmail(application.SubmittedEmail);
        var openStages = new[]
        {
            ApplicationStages.UnderReview, ApplicationStages.Waitlisted,
            ApplicationStages.Approved, ApplicationStages.Enrolled, ApplicationStages.CorrectionRequested
        };

        var duplicateQuery = _db.Applications.AsNoTracking()
            .Where(a => a.ApplicationId != application.ApplicationId &&
                        a.BatchId == application.BatchId &&
                        openStages.Contains(a.Stage));

        if (phone is not null || email is not null)
        {
            duplicateQuery = duplicateQuery.Where(a =>
                (phone != null && a.SubmittedPhone == phone) ||
                (email != null && a.SubmittedEmail == email));
        }
        else
        {
            duplicateQuery = duplicateQuery.Where(_ => false);
        }

        var duplicates = await duplicateQuery
            .OrderByDescending(a => a.SubmittedAt)
            .Take(10)
            .Select(a => new { a.ApplicationId, a.ApplicationNumber, a.SubmittedFullNameArabic })
            .ToListAsync(ct);

        foreach (var duplicate in duplicates)
        {
            conflicts.Add(new IdentityConflict("duplicate",
                $"يوجد طلب مكرر في نفس الدفعة: {duplicate.ApplicationNumber} ({duplicate.SubmittedFullNameArabic}).",
                null, duplicate.ApplicationId));
        }

        if (phone is not null)
        {
            var activeEnrollments = await _db.Registrations.AsNoTracking()
                .Include(r => r.Student)
                .Where(r => r.BatchId == application.BatchId &&
                            r.Student != null && r.Student.Phone == phone &&
                            (r.Status == EnrollmentStatuses.PendingPayment ||
                             r.Status == EnrollmentStatuses.Accepted ||
                             r.Status == EnrollmentStatuses.Suspended))
                .Take(10)
                .ToListAsync(ct);

            foreach (var enrollment in activeEnrollments)
            {
                conflicts.Add(new IdentityConflict("active-seat",
                    $"الشخص صاحب هذا الرقم لديه قيد نشط في نفس الدفعة ({enrollment.Status}).",
                    enrollment.StudentId, null));
            }

            var linkedStudents = await _db.Students.AsNoTracking()
                .Where(s => s.Phone == phone && s.Status != StudentStatuses.Merged)
                .Select(s => s.StudentId)
                .Take(10)
                .ToListAsync(ct);

            foreach (var studentId in linkedStudents)
            {
                var other = await _db.Applications.AsNoTracking()
                    .Where(a => a.StudentId == studentId &&
                                a.ApplicationId != application.ApplicationId &&
                                a.BatchId == application.BatchId &&
                                openStages.Contains(a.Stage))
                    .Select(a => a.ApplicationNumber)
                    .FirstOrDefaultAsync(ct);
                if (other is not null)
                {
                    conflicts.Add(new IdentityConflict("student-application",
                        $"الطالب المرشح لديه طلب قائم في نفس الدفعة: {other}.", studentId, null));
                }
            }
        }

        if (phone is not null && email is not null)
        {
            var phoneStudent = await _db.Students.AsNoTracking()
                .Where(s => s.Phone == phone && s.Status != StudentStatuses.Merged)
                .Select(s => s.StudentId)
                .FirstOrDefaultAsync(ct);
            var emailStudent = await _db.Students.AsNoTracking()
                .Where(s => s.Email != null && s.Email.Trim().ToLower() == email &&
                            s.Status != StudentStatuses.Merged)
                .Select(s => s.StudentId)
                .FirstOrDefaultAsync(ct);

            if (phoneStudent != 0 && emailStudent != 0 && phoneStudent != emailStudent)
            {
                conflicts.Add(new IdentityConflict("split-identity",
                    "رقم الهاتف والبريد الإلكتروني يعودان إلى هويتين مختلفتين.", null, null));
            }
        }

        return conflicts;
    }

    public async Task<IdentityActionOutcome> ConfirmPhoneAsync(
        int applicationId, string by, IReadOnlyCollection<int>? allowedCourseIds,
        CancellationToken ct = default)
    {
        var application = await _db.Applications
            .Include(a => a.Enrollment)
            .FirstOrDefaultAsync(a => a.ApplicationId == applicationId, ct);
        if (application is null) return new IdentityActionOutcome(false, "الطلب غير موجود.");
        if (allowedCourseIds is { } allowed && !allowed.Contains(application.CourseId))
            return new IdentityActionOutcome(false, "ليس لديك صلاحية على دورة هذا الطلب.");
        if (application.StudentId is not null || application.EnrollmentId is not null)
            return new IdentityActionOutcome(false, "تم حل هوية هذا الطلب مسبقاً.");
        if (string.IsNullOrWhiteSpace(application.SubmittedPhone))
            return new IdentityActionOutcome(false, "لا يوجد رقم هاتف في الطلب.");

        if (await FindSubmitVerificationAsync(applicationId, ct) is not null)
            return new IdentityActionOutcome(true, null);

        var now = DateTime.Now;
        RecordStaffVerification(application, now);
        await _db.SaveChangesAsync(ct);
        await _audit.LogAsync(by, "IdentityPhoneVerify", "Application", application.ApplicationId,
            null, "Staff confirmed phone ownership");
        return new IdentityActionOutcome(true, null);
    }

    public async Task<IdentityActionOutcome> LinkToStudentAsync(
        int applicationId, int studentId, string by, string? note, bool phoneVerified,
        IReadOnlyCollection<int>? allowedCourseIds, CancellationToken ct = default)
    {
        var application = await _db.Applications
            .Include(a => a.Enrollment)
            .FirstOrDefaultAsync(a => a.ApplicationId == applicationId, ct);
        if (application is null) return new IdentityActionOutcome(false, "الطلب غير موجود.");
        if (allowedCourseIds is { } allowed && !allowed.Contains(application.CourseId))
            return new IdentityActionOutcome(false, "ليس لديك صلاحية على دورة هذا الطلب.");
        if (application.EnrollmentId is not null)
            return new IdentityActionOutcome(false, "لا يمكن تغيير هوية طلب تحوّل إلى قيد.");

        var student = await _db.Students.FirstOrDefaultAsync(s => s.StudentId == studentId, ct);
        if (student is null) return new IdentityActionOutcome(false, "الطالب غير موجود.");
        if (student.Status == StudentStatuses.Merged || student.MergedIntoStudentId is not null)
            return new IdentityActionOutcome(false, "لا يمكن الربط بهوية مدموجة.");

        if (student.Status != StudentStatuses.Active)
            return new IdentityActionOutcome(false, "لا يمكن الربط إلا بطالب معتمد.");

        var submittedPhone = PhoneNumbers.Normalize(application.SubmittedPhone);
        var submittedEmail = StudentDirectoryService.NormalizeEmail(application.SubmittedEmail);
        var phoneMatches = submittedPhone is not null &&
                           string.Equals(student.Phone, submittedPhone, StringComparison.Ordinal);
        var emailMatches = submittedEmail is not null && student.Email is not null &&
                           string.Equals(student.Email.Trim().ToLowerInvariant(), submittedEmail,
                               StringComparison.Ordinal);
        if (!phoneMatches && !emailMatches)
            return new IdentityActionOutcome(false,
                "لا يمكن الربط إلا إذا تطابق رقم الهاتف أو البريد الإلكتروني مع الطالب.");

        if (allowedCourseIds is { } scoped && !await StudentTouchesCoursesAsync(studentId, scoped, ct))
            return new IdentityActionOutcome(false, "الطالب خارج نطاق دوراتك.");

        if (await _db.Registrations.AnyAsync(r => r.StudentId == studentId &&
                r.BatchId == application.BatchId &&
                (r.Status == EnrollmentStatuses.PendingPayment ||
                 r.Status == EnrollmentStatuses.Accepted ||
                 r.Status == EnrollmentStatuses.Suspended), ct))
            return new IdentityActionOutcome(false, "الطالب لديه قيد نشط في نفس الدفعة.");

        if (await _db.Applications.AnyAsync(a => a.ApplicationId != applicationId &&
                a.StudentId == studentId && a.BatchId == application.BatchId &&
                (a.Stage == ApplicationStages.UnderReview ||
                 a.Stage == ApplicationStages.Waitlisted || a.Stage == ApplicationStages.Approved ||
                 a.Stage == ApplicationStages.Enrolled || a.Stage == ApplicationStages.CorrectionRequested), ct))
            return new IdentityActionOutcome(false, "الطالب لديه طلب قائم بالفعل في نفس الدفعة.");

        var verification = await FindSubmitVerificationAsync(applicationId, ct);
        if (verification is null && !phoneVerified)
            return new IdentityActionOutcome(false,
                "أكد أنك تحققت من رقم الهاتف مع المتقدم قبل ربط الطلب.");

        var verifiedAt = verification?.VerifiedAt;
        if (verifiedAt is null)
        {
            verifiedAt = DateTime.Now;
            RecordStaffVerification(application, verifiedAt.Value);
        }

        if (student.PhoneVerifiedAt is null)
            student.PhoneVerifiedAt = verifiedAt;

        var previous = application.StudentId;
        application.StudentId = studentId;
        application.Student = student;
        application.IdentityStatus = ApplicationIdentityStatuses.Linked;
        application.IdentityResolvedAt = DateTime.Now;
        application.IdentityResolvedBy = by;
        application.IdentityResolutionNote = TrimNote(note);
        await _db.SaveChangesAsync(ct);

        if (verification is null)
            await _audit.LogAsync(by, "IdentityPhoneVerify", "Application", application.ApplicationId,
                null, "Staff confirmed phone ownership before linking");
        await _audit.LogAsync(by, "IdentityLink", "Application", application.ApplicationId,
            previous?.ToString() ?? "unresolved", $"{student.StudentNumber} ({student.FullName})");
        await _access.RevokeForApplicationAsync(application.ApplicationId, "identity resolved", ct);

        return new IdentityActionOutcome(true, null, StudentId: student.StudentId);
    }

    public async Task<IdentityActionOutcome> CreateStudentAsync(
        int applicationId, string by, string? note, bool phoneVerified,
        IReadOnlyCollection<int>? allowedCourseIds, CancellationToken ct = default)
    {
        var application = await _db.Applications
            .Include(a => a.Enrollment)
            .FirstOrDefaultAsync(a => a.ApplicationId == applicationId, ct);
        if (application is null) return new IdentityActionOutcome(false, "الطلب غير موجود.");
        if (allowedCourseIds is { } allowed && !allowed.Contains(application.CourseId))
            return new IdentityActionOutcome(false, "ليس لديك صلاحية على دورة هذا الطلب.");
        if (application.EnrollmentId is not null)
            return new IdentityActionOutcome(false, "لا يمكن تغيير هوية طلب تحوّل إلى قيد.");
        if (application.StudentId is not null)
            return new IdentityActionOutcome(false, "الطلب مرتبط بهوية بالفعل.");

        var phone = PhoneNumbers.Normalize(application.SubmittedPhone);
        if (phone is null) return new IdentityActionOutcome(false, "لا يوجد رقم هاتف صالح في الطلب.");

        if (await _db.Students.AnyAsync(s => s.Phone == phone && s.Status != StudentStatuses.Merged, ct))
            return new IdentityActionOutcome(false,
                "رقم الهاتف مسجل لطالب موجود. استخدم «ربط بطالب» بدل إنشاء هوية مكررة.");

        var email = StudentDirectoryService.NormalizeEmail(application.SubmittedEmail);
        if (email is not null &&
            await _db.Students.AnyAsync(s => s.Email != null && s.Email.Trim().ToLower() == email &&
                                             s.Status != StudentStatuses.Merged, ct))
            return new IdentityActionOutcome(false,
                "البريد الإلكتروني مسجل لطالب موجود. راجع الهوية قبل إنشاء سجل جديد.");

        var verification = await FindSubmitVerificationAsync(applicationId, ct);
        if (verification is null && !phoneVerified)
            return new IdentityActionOutcome(false,
                "أكد أنك تحققت من رقم الهاتف مع المتقدم قبل إنشاء حساب الطالب.");

        var verifiedAt = verification?.VerifiedAt;
        if (verifiedAt is null)
        {
            verifiedAt = DateTime.Now;
            RecordStaffVerification(application, verifiedAt.Value);
        }

        var name = FirstNonEmpty(application.SubmittedFullNameArabic, application.SubmittedFullNameEnglish)
                   ?? "طالب بدون اسم";

        var student = await CreateStudentRowAsync(application, phone, email, verifiedAt.Value, name, ct);

        application.StudentId = student.StudentId;
        application.Student = student;
        application.IdentityStatus = ApplicationIdentityStatuses.Created;
        application.IdentityResolvedAt = DateTime.Now;
        application.IdentityResolvedBy = by;
        application.IdentityResolutionNote = TrimNote(note);
        await _db.SaveChangesAsync(ct);

        if (verification is null)
            await _audit.LogAsync(by, "IdentityPhoneVerify", "Application", application.ApplicationId,
                null, "Staff confirmed phone ownership before creating a student");
        await _audit.LogAsync(by, "IdentityCreateStudent", "Application", application.ApplicationId,
            "unresolved", $"{student.StudentNumber} ({student.FullName})");
        await _audit.LogAsync(by, "Create", "Student", student.StudentId, null,
            $"Created from application {application.ApplicationNumber}");
        await _access.RevokeForApplicationAsync(application.ApplicationId, "identity resolved", ct);

        return new IdentityActionOutcome(true, null, StudentId: student.StudentId);
    }

    /// <summary>
    /// Self-service activation: the applicant proved control of the application's phone with a
    /// WhatsApp code, so the student row is created without staff. Nothing is linked automatically
    /// when the phone already belongs to another student — that application stays in the review queue.
    /// </summary>
    public async Task<IdentityActionOutcome> ActivateFromVerifiedPhoneAsync(
        int applicationId, int verificationId, CancellationToken ct = default)
    {
        var application = await _db.Applications
            .Include(a => a.Enrollment)
            .FirstOrDefaultAsync(a => a.ApplicationId == applicationId, ct);
        if (application is null) return new IdentityActionOutcome(false, "الطلب غير موجود.");
        if (application.EnrollmentId is not null)
            return new IdentityActionOutcome(false, "تحوّل هذا الطلب إلى قيد، راجع الإدارة.");
        if (application.StudentId is not null)
            return new IdentityActionOutcome(false, "تم تفعيل حساب هذا الطلب بالفعل.");

        var phone = PhoneNumbers.Normalize(application.SubmittedPhone);
        if (phone is null) return new IdentityActionOutcome(false, "لا يوجد رقم هاتف صالح في الطلب.");

        var verification = await _db.ApplicationPhoneVerifications.AsNoTracking()
            .FirstOrDefaultAsync(v => v.ApplicationPhoneVerificationId == verificationId, ct);
        if (verification is null ||
            verification.ApplicationId != applicationId ||
            verification.Purpose != ApplicationPhoneVerification.PurposeActivate ||
            !verification.IsVerifiedFor(phone, DateTime.Now))
            return new IdentityActionOutcome(false, "انتهت صلاحية التحقق من رقم الهاتف. أعد إرسال الرمز.");

        if (await _db.Students.AnyAsync(s => s.Phone == phone && s.Status != StudentStatuses.Merged, ct))
            return new IdentityActionOutcome(false, "هذا الرقم مرتبط بحساب طالب قائم.");

        // Another student's email is never claimed here; the applicant can add his own later.
        var email = StudentDirectoryService.NormalizeEmail(application.SubmittedEmail);
        if (email is not null &&
            await _db.Students.AnyAsync(s => s.Email != null && s.Email.Trim().ToLower() == email &&
                                             s.Status != StudentStatuses.Merged, ct))
            email = null;

        var verifiedAt = verification.VerifiedAt ?? DateTime.Now;
        var name = FirstNonEmpty(application.SubmittedFullNameArabic, application.SubmittedFullNameEnglish)
                   ?? "طالب بدون اسم";
        var student = await CreateStudentRowAsync(application, phone, email, verifiedAt, name, ct);

        application.StudentId = student.StudentId;
        application.Student = student;
        application.IdentityStatus = ApplicationIdentityStatuses.Created;
        application.IdentityResolvedAt = DateTime.Now;
        application.IdentityResolvedBy = "self:phone-otp";
        application.IdentityResolutionNote = "تحقق ذاتي من رقم الواتساب";
        await _db.SaveChangesAsync(ct);

        await _audit.LogAsync("self", "IdentityActivate", "Application", application.ApplicationId,
            "unresolved", $"{student.StudentNumber} ({student.FullName})");
        await _audit.LogAsync("self", "Create", "Student", student.StudentId, null,
            $"Created by self phone verification from application {application.ApplicationNumber}");
        await _access.RevokeForApplicationAsync(application.ApplicationId, "identity activated by applicant", ct);

        return new IdentityActionOutcome(true, null, StudentId: student.StudentId);
    }

    private async Task<Student> CreateStudentRowAsync(Application application, string phone, string? email,
        DateTime verifiedAt, string name, CancellationToken ct)
    {
        var student = new Student
        {
            StudentNumber = await _numbers.NextStudentNumberAsync(ct),
            FullName = name,
            FullNameArabic = application.SubmittedFullNameArabic,
            FullNameEnglish = application.SubmittedFullNameEnglish,
            Gender = application.SubmittedGender,
            Phone = phone,
            Email = email,
            PhoneVerifiedAt = verifiedAt,
            UniversityNameSnapshot = application.SubmittedUniversityName,
            CollegeNameSnapshot = application.SubmittedCollegeName,
            SpecializationNameSnapshot = application.SubmittedSpecializationName,
            AcademicLevel = application.SubmittedAcademicLevel,
            Status = StudentStatuses.Active,
            CreatedAt = DateTime.Now
        };

        _db.Students.Add(student);
        await _db.SaveChangesAsync(ct);
        return student;
    }

    public async Task<IdentityActionOutcome> SoftDeleteAsync(
        int applicationId, string by, string? reason,
        IReadOnlyCollection<int>? allowedCourseIds, CancellationToken ct = default)
    {
        var application = await _db.Applications
            .IgnoreQueryFilters()
            .Include(a => a.Enrollment)
            .FirstOrDefaultAsync(a => a.ApplicationId == applicationId, ct);
        if (application is null) return new IdentityActionOutcome(false, "الطلب غير موجود.");
        if (allowedCourseIds is { } allowed && !allowed.Contains(application.CourseId))
            return new IdentityActionOutcome(false, "ليس لديك صلاحية على دورة هذا الطلب.");
        if (application.DeletedAt is not null)
            return new IdentityActionOutcome(false, "الطلب موجود في المهملات بالفعل.");
        if (application.EnrollmentId is not null || application.Stage == ApplicationStages.Enrolled)
            return new IdentityActionOutcome(false,
                "لا يمكن حذف طلب مرتبط بقيد. استخدم الإلغاء أو الانسحاب أولاً.");

        application.DeletedAt = DateTime.Now;
        application.DeletedBy = by;
        application.DeleteReason = TrimNote(reason);
        await _db.SaveChangesAsync(ct);
        await _access.RevokeForApplicationAsync(applicationId, "application deleted", ct);
        await _audit.LogAsync(by, "Delete", "Application", applicationId,
            "active", $"نُقل إلى المهملات. السبب: {application.DeleteReason ?? "-"}");
        return new IdentityActionOutcome(true, null);
    }

    public async Task<IdentityActionOutcome> RestoreAsync(
        int applicationId, string by, CancellationToken ct = default)
    {
        var application = await _db.Applications
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(a => a.ApplicationId == applicationId, ct);
        if (application is null) return new IdentityActionOutcome(false, "الطلب غير موجود.");
        if (application.DeletedAt is null)
            return new IdentityActionOutcome(false, "الطلب ليس في المهملات.");

        application.DeletedAt = null;
        application.DeletedBy = null;
        application.DeleteReason = null;
        await _db.SaveChangesAsync(ct);
        await _audit.LogAsync(by, "Restore", "Application", applicationId,
            "trash", "أُعيد الطلب من المهملات.");
        return new IdentityActionOutcome(true, null);
    }

    private void RecordStaffVerification(Application application, DateTime verifiedAt)
    {
        _db.ApplicationPhoneVerifications.Add(new ApplicationPhoneVerification
        {
            ApplicationId = application.ApplicationId,
            Purpose = ApplicationPhoneVerification.PurposeSubmit,
            Channel = ApplicationPhoneVerification.ChannelStaff,
            Destination = PhoneNumbers.Normalize(application.SubmittedPhone) ?? application.SubmittedPhone ?? string.Empty,
            CodeHash = "STAFF-CONFIRMED",
            ExpiresAt = verifiedAt,
            ConsumedAt = verifiedAt,
            VerifiedAt = verifiedAt,
            CreatedAt = verifiedAt
        });
    }

    private Task<ApplicationPhoneVerification?> FindSubmitVerificationAsync(
        int applicationId, CancellationToken ct) =>
        _db.ApplicationPhoneVerifications.AsNoTracking()
            .Where(v => v.ApplicationId == applicationId &&
                        v.Purpose == ApplicationPhoneVerification.PurposeSubmit &&
                        v.VerifiedAt != null)
            .OrderByDescending(v => v.VerifiedAt)
            .FirstOrDefaultAsync(ct)!;

    public async Task<IdentityActionOutcome> TransferApplicationAsync(
        int applicationId, int targetBatchId, string by, IReadOnlyCollection<int>? allowedCourseIds,
        CancellationToken ct = default)
    {
        var application = await _db.Applications
            .Include(a => a.Student)
            .FirstOrDefaultAsync(a => a.ApplicationId == applicationId, ct);
        if (application is null) return new IdentityActionOutcome(false, "الطلب غير موجود.");
        if (allowedCourseIds is { } allowed && !allowed.Contains(application.CourseId))
            return new IdentityActionOutcome(false, "ليس لديك صلاحية على دورة هذا الطلب.");
        if (application.EnrollmentId is not null || application.Stage is ApplicationStages.Enrolled)
            return new IdentityActionOutcome(false, "استخدم نقل القيد لطلب تحوّل إلى قيد.");

        var target = await _db.CourseBatches.AsNoTracking()
            .FirstOrDefaultAsync(b => b.BatchId == targetBatchId, ct);
        if (target is null) return new IdentityActionOutcome(false, "الدفعة الهدف غير موجودة.");
        if (target.CourseId != application.CourseId)
            return new IdentityActionOutcome(false, "لا يمكن النقل بين دورتين مختلفتين.");
        if (target.BatchId == application.BatchId)
            return new IdentityActionOutcome(false, "الطلب في هذه الدفعة بالفعل.");
        if (target.Status is BatchStatuses.Draft or BatchStatuses.Cancelled or BatchStatuses.Completed)
            return new IdentityActionOutcome(false, "الدفعة الهدف لا تستقبل طلبات.");
        if (!await _capacity.HasCapacityAsync(targetBatchId, ct))
            return new IdentityActionOutcome(false, "الدفعة الهدف ممتلئة؛ اختر دفعة أخرى أو أبقِ الطلب في قائمة الانتظار.");

        if (application.StudentId is int studentId)
        {
            if (await _db.Registrations.AnyAsync(r => r.StudentId == studentId && r.BatchId == targetBatchId &&
                    (r.Status == EnrollmentStatuses.PendingPayment ||
                     r.Status == EnrollmentStatuses.Accepted ||
                     r.Status == EnrollmentStatuses.Suspended), ct))
                return new IdentityActionOutcome(false, "الطالب لديه قيد نشط في الدفعة الهدف.");

            if (await _db.Applications.AnyAsync(a => a.ApplicationId != applicationId &&
                    a.StudentId == studentId && a.BatchId == targetBatchId &&
                    (a.Stage == ApplicationStages.UnderReview ||
                     a.Stage == ApplicationStages.Waitlisted || a.Stage == ApplicationStages.Approved ||
                     a.Stage == ApplicationStages.Enrolled || a.Stage == ApplicationStages.CorrectionRequested), ct))
                return new IdentityActionOutcome(false, "الطالب لديه طلب قائم في الدفعة الهدف.");
        }

        var previous = application.BatchId;
        application.BatchId = targetBatchId;
        application.Batch = null;
        application.SeatHeldUntil = null;
        await _db.SaveChangesAsync(ct);

        await _audit.LogAsync(by, "TransferApplication", "Application", application.ApplicationId,
            $"Batch {previous}", $"Batch {target.BatchCode}");
        return new IdentityActionOutcome(true, null);
    }

    public async Task<DuplicateReviewModel> GetDuplicatesAsync(
        IReadOnlyCollection<int>? allowedCourseIds, int page = 1, int pageSize = 25,
        CancellationToken ct = default)
    {
        var cutoff = DateTime.Now - StaleAfter;
        var unresolvedQuery = UnresolvedQuery(allowedCourseIds);
        var staleQuery = unresolvedQuery.Where(a => a.SubmittedAt < cutoff);

        var unresolvedPage = await unresolvedQuery
            .Include(a => a.Batch)
            .Include(a => a.Course)
            .OrderBy(a => a.SubmittedAt)
            .ToPagedResultAsync(page, pageSize, ct);

        var stalePage = await staleQuery
            .Include(a => a.Batch)
            .Include(a => a.Course)
            .OrderBy(a => a.SubmittedAt)
            .ToPagedResultAsync(1, 10, ct);

        var phoneGroups = await DuplicateGroupsAsync(
            unresolvedQuery.Where(a => a.SubmittedPhone != null), a => a.SubmittedPhone!, ct);
        var emailGroups = await DuplicateGroupsAsync(
            unresolvedQuery.Where(a => a.SubmittedEmail != null), a => a.SubmittedEmail!, ct);
        var nameGroups = await DuplicateNameGroupsAsync(unresolvedQuery, ct);

        var merged = await ScopedStudents(allowedCourseIds)
            .Where(s => s.Status == StudentStatuses.Merged || s.MergedIntoStudentId != null)
            .OrderByDescending(s => s.MergedAt)
            .Take(25)
            .ToListAsync(ct);

        return new DuplicateReviewModel(
            unresolvedPage, stalePage, phoneGroups, emailGroups, nameGroups, merged,
            await unresolvedQuery.CountAsync(ct),
            await staleQuery.CountAsync(ct),
            await _db.Students.CountAsync(s => s.Status == StudentStatuses.Merged || s.MergedIntoStudentId != null, ct));
    }

    private static async Task<List<DuplicateGroup>> DuplicateGroupsAsync(
        IQueryable<Application> query, System.Linq.Expressions.Expression<Func<Application, string>> key,
        CancellationToken ct)
    {
        var groups = await query
            .GroupBy(key)
            .Select(g => new
            {
                Key = g.Key,
                Count = g.Count(),
                Latest = g.Max(a => (DateTime?)a.SubmittedAt),
                Sample = g.Max(a => a.SubmittedFullNameArabic)
            })
            .OrderByDescending(g => g.Count)
            .Take(25)
            .ToListAsync(ct);

        return groups
            .Where(g => g.Count > 1)
            .Select(g => new DuplicateGroup(g.Key, g.Count, g.Latest, g.Sample))
            .ToList();
    }

    private static async Task<List<DuplicateGroup>> DuplicateNameGroupsAsync(
        IQueryable<Application> query, CancellationToken ct)
    {
        var groups = await query
            .Where(a => a.SubmittedFullNameArabic != null && a.SubmittedFullNameArabic != "")
            .GroupBy(a => new { a.BatchId, Name = a.SubmittedFullNameArabic!.Trim() })
            .Select(g => new
            {
                Key = g.Key.Name,
                Count = g.Count(),
                Latest = g.Max(a => (DateTime?)a.SubmittedAt),
                Sample = g.Max(a => a.SubmittedFullNameArabic)
            })
            .OrderByDescending(g => g.Count)
            .Take(25)
            .ToListAsync(ct);

        return groups
            .Where(g => g.Count > 1)
            .Select(g => new DuplicateGroup(g.Key, g.Count, g.Latest, g.Sample))
            .ToList();
    }

    private IQueryable<Application> UnresolvedQuery(IReadOnlyCollection<int>? allowedCourseIds)
    {
        var query = _db.Applications.AsNoTracking()
            .Where(a => a.StudentId == null ||
                        a.IdentityStatus == ApplicationIdentityStatuses.Unresolved);

        if (allowedCourseIds is { } allowed)
            query = query.Where(a => allowed.Contains(a.CourseId));

        return query;
    }

    private async Task<List<Student>> SearchStudentsAsync(
        string search, IReadOnlyCollection<int>? allowedCourseIds, CancellationToken ct)
    {
        var term = search.Trim();
        if (term.Length < 2) return new List<Student>();

        var query = _db.Students.AsNoTracking()
            .Where(s => s.Status != StudentStatuses.Merged)
            .Where(s => s.FullName.Contains(term) ||
                        s.StudentNumber.Contains(term) ||
                        s.Phone.Contains(term) ||
                        (s.Email != null && s.Email.Contains(term)));

        if (allowedCourseIds is { } allowed)
            query = query.Where(s =>
                s.Enrollments.Any(r => allowed.Contains(r.CourseId)) ||
                s.Applications.Any(a => allowed.Contains(a.CourseId)));

        return await query.OrderBy(s => s.FullName).Take(25).ToListAsync(ct);
    }

    private async Task<List<Course>> ScopedCoursesAsync(
        IReadOnlyCollection<int>? allowedCourseIds, CancellationToken ct)
    {
        var query = _db.Courses.AsNoTracking();
        if (allowedCourseIds is { } allowed) query = query.Where(c => allowed.Contains(c.CourseId));
        return await query.OrderBy(c => c.CourseNameArabic).ToListAsync(ct);
    }

    private async Task<List<CourseBatch>> ScopedBatchesAsync(
        IReadOnlyCollection<int>? allowedCourseIds, CancellationToken ct)
    {
        var query = _db.CourseBatches.AsNoTracking();
        if (allowedCourseIds is { } allowed) query = query.Where(b => allowed.Contains(b.CourseId));
        return await query.OrderByDescending(b => b.StartDate ?? b.CreatedAt).Take(200).ToListAsync(ct);
    }

    private IQueryable<Student> ScopedStudents(IReadOnlyCollection<int>? allowedCourseIds)
    {
        var query = _db.Students.AsNoTracking();
        if (allowedCourseIds is { } allowed)
            query = query.Where(s =>
                s.Enrollments.Any(r => allowed.Contains(r.CourseId)) ||
                s.Applications.Any(a => allowed.Contains(a.CourseId)));
        return query;
    }

    private async Task<bool> StudentTouchesCoursesAsync(
        int studentId, IReadOnlyCollection<int> allowed, CancellationToken ct) =>
        await _db.Students.AnyAsync(s => s.StudentId == studentId &&
            (s.Enrollments.Any(r => allowed.Contains(r.CourseId)) ||
             s.Applications.Any(a => allowed.Contains(a.CourseId))), ct);

    private static string? TrimNote(string? note) =>
        string.IsNullOrWhiteSpace(note) ? null : note.Trim();

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
}
