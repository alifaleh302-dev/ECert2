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
    string Reason);

public sealed record IdentityConflict(string Kind, string Message, int? StudentId, int? ApplicationId);

public sealed record IdentityReviewFilter(
    string? Search,
    int? CourseId,
    int? BatchId,
    bool StaleOnly = false,
    int Page = 1,
    int PageSize = PagedResult<Application>.DefaultPageSize);

public sealed record IdentityReviewQueue(
    PagedResult<Application> Page,
    Dictionary<string, int> Counts,
    List<Course> Courses,
    List<CourseBatch> Batches);

public sealed record IdentityReviewDetails(
    Application Application,
    ApplicationPhoneVerification? PhoneVerification,
    IReadOnlyList<IdentityMatchSuggestion> Suggestions,
    IReadOnlyList<IdentityConflict> Conflicts,
    IReadOnlyList<AuditLog> History,
    IReadOnlyList<Student> StudentSearchResults,
    IReadOnlyList<CourseBatch> TransferBatches);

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
    private readonly GuestApplicationOtpService _otp;
    private readonly BatchCapacityService _capacity;
    private readonly NumberSequenceService _numbers;
    private readonly IStudentMessageSender _messages;
    private readonly IOptions<PublicBaseUrlOptions> _baseUrl;
    private readonly ILogger<ApplicationIdentityService> _logger;

    public ApplicationIdentityService(
        ECertDbContext db,
        AuditLogService audit,
        GuestApplicationAccessTokenService access,
        GuestApplicationOtpService otp,
        BatchCapacityService capacity,
        NumberSequenceService numbers,
        IStudentMessageSender messages,
        IOptions<PublicBaseUrlOptions> baseUrl,
        ILogger<ApplicationIdentityService> logger)
    {
        _db = db;
        _audit = audit;
        _access = access;
        _otp = otp;
        _capacity = capacity;
        _numbers = numbers;
        _messages = messages;
        _baseUrl = baseUrl;
        _logger = logger;
    }

    public async Task<IdentityReviewQueue> GetQueueAsync(
        IdentityReviewFilter filter, IReadOnlyCollection<int>? allowedCourseIds, CancellationToken ct = default)
    {
        var query = UnresolvedQuery(allowedCourseIds);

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

        var page = await query
            .Include(a => a.Batch)
            .Include(a => a.Course)
            .OrderBy(a => a.SubmittedAt)
            .ThenBy(a => a.ApplicationId)
            .ToPagedResultAsync(filter.Page, filter.PageSize, ct);

        var now = DateTime.Now;
        var staleCutoff = now - StaleAfter;
        var baseQuery = UnresolvedQuery(allowedCourseIds);
        var counts = new Dictionary<string, int>
        {
            ["unresolved"] = await baseQuery.CountAsync(ct),
            ["stale"] = await baseQuery.CountAsync(a => a.SubmittedAt < staleCutoff, ct),
            ["submitted"] = await baseQuery.CountAsync(a => a.Stage == ApplicationStages.Submitted, ct),
            ["correction"] = await baseQuery.CountAsync(a => a.Stage == ApplicationStages.CorrectionRequested, ct)
        };

        var courses = await ScopedCoursesAsync(allowedCourseIds, ct);
        var batches = await ScopedBatchesAsync(allowedCourseIds, ct);
        return new IdentityReviewQueue(page, counts, courses, batches);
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
            .Where(v => v.ApplicationId == applicationId && v.Purpose == ApplicationPhoneVerification.PurposeSubmit)
            .OrderByDescending(v => v.VerifiedAt)
            .ThenByDescending(v => v.ApplicationPhoneVerificationId)
            .FirstOrDefaultAsync(ct);

        var suggestions = await SuggestMatchesAsync(application, allowedCourseIds, ct);
        var conflicts = await ConflictsAsync(application, ct);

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
            students, transfers);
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
                    student.StudentNumber, student.FullName, student.Phone, student.Email, reason),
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

        var nameToken = LongestNameToken(application.SubmittedFullNameArabic);
        if (nameToken is not null)
        {
            var byName = await scopedStudents
                .Where(s => s.Status != StudentStatuses.Merged &&
                            ((s.FullNameArabic != null && s.FullNameArabic.Contains(nameToken)) ||
                             s.FullName.Contains(nameToken)))
                .Take(10)
                .ToListAsync(ct);
            foreach (var student in byName) Add(student, "name", "تشابه في الاسم");
        }

        if (phone is not null)
        {
            var priorApplications = await _db.Applications.AsNoTracking()
                .Include(a => a.Student)
                .Where(a => a.ApplicationId != application.ApplicationId &&
                            a.StudentId != null &&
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
                .Where(r => r.Student != null && r.Student.Phone == phone &&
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
            ApplicationStages.Submitted, ApplicationStages.UnderReview, ApplicationStages.Waitlisted,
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
                (a.Stage == ApplicationStages.Submitted || a.Stage == ApplicationStages.UnderReview ||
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

    private void RecordStaffVerification(Application application, DateTime verifiedAt)
    {
        _db.ApplicationPhoneVerifications.Add(new ApplicationPhoneVerification
        {
            ApplicationId = application.ApplicationId,
            Purpose = ApplicationPhoneVerification.PurposeSubmit,
            Channel = ApplicationPhoneVerification.ChannelStaff,
            Destination = PhoneNumbers.Normalize(application.SubmittedPhone) ?? application.SubmittedPhone,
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

    public async Task<IdentityActionOutcome> RequestCorrectionAsync(
        int applicationId, string note, string by, IReadOnlyCollection<int>? allowedCourseIds,
        CancellationToken ct = default)
    {
        var application = await _db.Applications
            .Include(a => a.Batch)
            .FirstOrDefaultAsync(a => a.ApplicationId == applicationId, ct);
        if (application is null) return new IdentityActionOutcome(false, "الطلب غير موجود.");
        if (allowedCourseIds is { } allowed && !allowed.Contains(application.CourseId))
            return new IdentityActionOutcome(false, "ليس لديك صلاحية على دورة هذا الطلب.");
        if (application.EnrollmentId is not null)
            return new IdentityActionOutcome(false, "لا يمكن طلب تصحيح لطلب تحوّل إلى قيد.");

        application.Stage = ApplicationStages.CorrectionRequested;
        application.DecisionNote = TrimNote(note);
        application.DecisionAt = DateTime.Now;
        application.DecidedBy = by;
        await _db.SaveChangesAsync(ct);

        await _access.RevokeForApplicationAsync(application.ApplicationId, "correction requested", ct);
        var token = await _access.IssueAsync(application.ApplicationId, ct);

        await _audit.LogAsync(by, "RequestCorrection", "Application", application.ApplicationId,
            null, TrimNote(note) ?? "-");

        await TrySendCorrectionLinkAsync(application, token, ct);
        return new IdentityActionOutcome(true, null, token);
    }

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
                    (a.Stage == ApplicationStages.Submitted || a.Stage == ApplicationStages.UnderReview ||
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

    private async Task TrySendCorrectionLinkAsync(Application application, string token, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(application.SubmittedPhone)) return;
        var baseUrl = _baseUrl.Value.PublicBaseUrl?.TrimEnd('/') ?? string.Empty;
        var link = $"{baseUrl}/Registration/Manage?token={Uri.EscapeDataString(token)}";
        try
        {
            await _messages.SendTextAsync(application.SubmittedPhone,
                $"تحتاج بيانات طلبك {application.ApplicationNumber} إلى تصحيح. افتح الرابط الآمن: {link}",
                "WhatsApp", ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Correction link message failed for application {ApplicationId}",
                application.ApplicationId);
        }
    }

    private static string? TrimNote(string? note) =>
        string.IsNullOrWhiteSpace(note) ? null : note.Trim();

    private static string? LongestNameToken(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        return name.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .OrderByDescending(t => t.Length)
            .FirstOrDefault(t => t.Length >= 3);
    }

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
}
