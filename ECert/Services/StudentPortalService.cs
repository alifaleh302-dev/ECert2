using System.Security.Cryptography;
using System.Text;
using ECert.Data;
using ECert.Models;
using ECert.Models.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

/// <summary>
/// Reads everything the student portal shows, always scoped to one student id taken from the portal
/// cookie. Both the Razor pages and the JSON API go through here, so the two front ends cannot drift
/// apart and no query can accidentally return another student's records.
/// </summary>
public class StudentPortalService
{
    private readonly ECertDbContext _db;
    private readonly CertificateSecurityService _certificateSecurity;

    // The service is scoped, so these caches live for one request. The layout, the dashboard and the
    // offline snapshot all ask for the same notifications/news, and previously each paid for the
    // full query again.
    private readonly Dictionary<int, List<PortalNotification>> _notificationsCache = new();
    private readonly Dictionary<int, int> _unreadCache = new();
    private readonly Dictionary<int, List<PortalNotice>> _newsCache = new();
    private EnrollmentScope? _scopeCache;
    private int _scopeStudentId;

    public StudentPortalService(ECertDbContext db, CertificateSecurityService certificateSecurity)
    {
        _db = db;
        _certificateSecurity = certificateSecurity;
    }

    public async Task<Student?> FindStudentAsync(int studentId, CancellationToken ct = default) =>
        await _db.Students.AsNoTracking().FirstOrDefaultAsync(s => s.StudentId == studentId, ct);

    public async Task<Student?> FindByEmailAsync(string email, CancellationToken ct = default)
    {
        var key = StudentDirectoryService.NormalizeEmail(email);
        if (string.IsNullOrWhiteSpace(key)) return null;

        // Only a verified, non-merged address may sign in. A merged alias is followed to the
        // survivor, but the survivor must itself own the matching verified email.
        var candidates = await _db.Students
            .Where(s => s.Email != null && s.Email.Trim().ToLower() == key)
            .ToListAsync(ct);

        foreach (var candidate in candidates)
        {
            var resolved = await FollowMergeAsync(candidate, ct);
            if (resolved is null || resolved.MergedIntoStudentId is not null) continue;
            if (resolved.EmailVerifiedAt is null) continue;
            if (resolved.Email is null ||
                !string.Equals(resolved.Email.Trim().ToLowerInvariant(), key, StringComparison.Ordinal))
                continue;
            return resolved;
        }

        return null;
    }

    public async Task<Student?> FindByPhoneAsync(string phone, CancellationToken ct = default)
    {
        var key = PhoneNumbers.Normalize(phone);
        if (key is null) return null;
        var student = await _db.Students.FirstOrDefaultAsync(s => s.Phone == key, ct);
        var resolved = await FollowMergeAsync(student, ct);
        return resolved is { MergedIntoStudentId: null } ? resolved : null;
    }

    /// <summary>Sign-in by a retired phone/email lands on the identity that absorbed it.</summary>
    private async Task<Student?> FollowMergeAsync(Student? student, CancellationToken ct)
    {
        for (var hops = 0; student?.MergedIntoStudentId is { } keeperId && hops < 5; hops++)
            student = await _db.Students.FirstOrDefaultAsync(s => s.StudentId == keeperId, ct);
        return student;
    }

    public async Task<PortalProfile?> GetProfileAsync(int studentId, CancellationToken ct = default)
    {
        var student = await _db.Students.AsNoTracking()
            .Include(s => s.University)
            .Include(s => s.College)
            .Include(s => s.AcademicSpecialization)
            .FirstOrDefaultAsync(s => s.StudentId == studentId, ct);

        return student is null ? null : ToProfile(student);
    }

    public async Task<PortalDashboard?> GetDashboardAsync(int studentId, CancellationToken ct = default)
    {
        var student = await _db.Students.AsNoTracking()
            .Include(s => s.University)
            .Include(s => s.College)
            .Include(s => s.AcademicSpecialization)
            .FirstOrDefaultAsync(s => s.StudentId == studentId, ct);
        if (student is null) return null;

        var enrollments = await LoadEnrollmentsAsync(studentId, ct);
        var courses = enrollments.Select(MapCourse).ToList();
        var payments = await GetPaymentsAsync(studentId, ct);
        var applications = (await GetApplicationsAsync(studentId, ct))
            .OrderBy(a => a.IsTerminal)
            .ThenByDescending(a => a.SubmittedAt)
            .ToList();

        var active = courses.Where(c => c.Status is EnrollmentStatuses.PendingPayment or EnrollmentStatuses.Accepted
            or EnrollmentStatuses.Suspended).ToList();

        var next = active
            .Where(c => c.StartDate is not null && c.StartDate.Value.Date >= DateTime.Today)
            .OrderBy(c => c.StartDate)
            .Select(c => new PortalNextSession(c.CourseName, c.BatchCode, c.StartDate!.Value, c.DeliveryLabel))
            .FirstOrDefault();

        var stats = new PortalStats(
            ActiveCourses: active.Count,
            CompletedCourses: courses.Count(c => c.Status == EnrollmentStatuses.Completed),
            Certificates: courses.Count(c => c.CertificateValid),
            Outstanding: courses.Sum(c => c.Due),
            Paid: courses.Sum(c => c.Paid));

        // The dashboard stays a summary: a few notifications, a few news items and two suggestions.
        // Full lists live in their dedicated pages.
        var notifications = await GetNotificationsAsync(studentId, ct, take: 100);
        var news = await GetNewsAsync(studentId, ct, take: 3);
        var recommendations = await GetRecommendedCoursesAsync(studentId, ct, take: 2);

        return new PortalDashboard(
            ToProfile(student),
            stats,
            courses,
            payments.Take(5).ToList(),
            applications,
            next,
            notifications.Take(3).ToList(),
            notifications.Count(n => !n.IsRead),
            news,
            recommendations);
    }

    public async Task<IReadOnlyList<PortalCourseCard>> GetCoursesAsync(int studentId, CancellationToken ct = default)
    {
        var enrollments = await LoadEnrollmentsAsync(studentId, ct);
        return enrollments.Select(MapCourse).ToList();
    }

    public async Task<PortalEnrollmentDetail?> GetCourseAsync(int studentId, int registrationId, CancellationToken ct = default)
    {
        var enrollment = await EnrollmentQuery(studentId)
            .Include(r => r.Fees)
            .FirstOrDefaultAsync(r => r.RegistrationId == registrationId, ct);
        if (enrollment is null) return null;

        var fees = enrollment.Fees
            .OrderBy(f => f.Name)
            .Select(f => new PortalFeeRow(f.Name, f.Amount, f.IsSelected))
            .ToList();

        var payments = enrollment.Invoice is null
            ? new List<PortalPaymentRow>()
            : await GetPaymentsAsync(studentId, ct, enrollment.Invoice.InvoiceId);

        return new PortalEnrollmentDetail(MapCourse(enrollment), fees, payments);
    }

    public async Task<IReadOnlyList<PortalPaymentRow>> GetPaymentsAsync(
        int studentId, CancellationToken ct = default, int? invoiceId = null)
    {
        var query = _db.Payments.AsNoTracking()
            .Include(p => p.Invoice)
            .Where(p => !p.IsCancelled && p.Invoice != null && p.Invoice.Registration != null &&
                        p.Invoice.Registration.StudentId == studentId);

        if (invoiceId is not null)
            query = query.Where(p => p.InvoiceId == invoiceId);

        var rows = await query.OrderByDescending(p => p.PaymentDate).ThenByDescending(p => p.PaymentId).ToListAsync(ct);
        return rows.Select(p => new PortalPaymentRow(
            p.PaymentId,
            p.Invoice?.InvoiceNumber ?? string.Empty,
            CourseName(p.Invoice?.CourseNameArabic, p.Invoice?.CourseNameEnglish, p.Invoice?.CourseName),
            p.Amount,
            PaymentMethodLabel(p.PaymentMethod),
            p.PaymentDate,
            p.ReferenceNumber)).ToList();
    }

    public async Task<IReadOnlyList<PortalInvoiceRow>> GetInvoicesAsync(int studentId, CancellationToken ct = default)
    {
        var enrollments = await LoadEnrollmentsAsync(studentId, ct);
        return enrollments
            .Where(e => e.Invoice is not null)
            .Select(e =>
            {
                var invoice = e.Invoice!;
                return new PortalInvoiceRow(
                    invoice.InvoiceId,
                    invoice.InvoiceNumber,
                    CourseName(e.Course?.CourseNameArabic, e.Course?.CourseNameEnglish, invoice.CourseName),
                    invoice.TotalAmount,
                    invoice.PaidAmount,
                    invoice.RemainingAmount,
                    invoice.Status,
                    InvoiceStatusLabel(invoice.Status),
                    invoice.DueDate,
                    invoice.Status == "Paid");
            })
            .ToList();
    }

    public async Task<IReadOnlyList<PortalCertificateRow>> GetCertificatesAsync(int studentId, CancellationToken ct = default)
    {
        var certificates = await _db.Certificates.AsNoTracking()
            .Include(c => c.Registration)
            .Where(c => c.Registration != null && c.Registration.StudentId == studentId)
            .OrderByDescending(c => c.IssueDate)
            .ToListAsync(ct);

        return certificates.Select(c => new PortalCertificateRow(
            c.CertificateId,
            c.CertificateNumber,
            CourseName(c.CourseNameArabic ?? c.Registration?.Course?.CourseNameArabic,
                c.CourseNameEnglish ?? c.Registration?.Course?.CourseNameEnglish, c.CourseName),
            c.IssueDate,
            c.Status,
            c.Status == "Valid" ? "سارية" : "ملغاة",
            c.PublicId,
            _certificateSecurity.ComputeSignature(c.PublicId),
            c.Status == "Valid")).ToList();
    }

    public async Task<IReadOnlyList<PortalApplicationRow>> GetApplicationsAsync(int studentId, CancellationToken ct = default)
    {
        var applications = await _db.Applications.AsNoTracking()
            .Include(a => a.Course)
            .Include(a => a.Batch)
            .Where(a => a.StudentId == studentId)
            .OrderByDescending(a => a.SubmittedAt)
            .Take(20)
            .ToListAsync(ct);

        return applications.Select(a => new PortalApplicationRow(
            a.ApplicationId,
            a.ApplicationNumber,
            CourseName(a.Course?.CourseNameArabic, a.Course?.CourseNameEnglish, a.Course?.CourseName),
            a.Batch?.BatchCode,
            a.Stage,
            ApplicationStages.Label(a.Stage),
            a.SubmittedAt,
            ApplicationStages.IsTerminal(a.Stage))).ToList();
    }

    private static readonly HashSet<string> ImportantNotificationTypes = new(StringComparer.Ordinal)
    {
        "ApplicationApproved",
        "ApplicationRejected",
        "ApplicationSecurityAlert",
        "RegistrationAccepted",
        "RegistrationRejected",
        "EnrollmentActivated",
        "PaymentReminder",
        "PaymentReceipt",
        "CertificateIssued",
        "PasswordChanged",
        "EmailChanged",
        "PhoneChanged"
    };

    private static readonly string[] AlertKeywords = { "هام", "عاجل", "مهم", "تنبيه", "إعلان" };

    /// <summary>
    /// Personal notifications addressed to this student. Delivery channels can create several rows
    /// for the same event, so rows are collapsed under a stable key before read state is applied.
    /// </summary>
    public async Task<IReadOnlyList<PortalNotification>> GetNotificationsAsync(
        int studentId, CancellationToken ct = default, int take = 100)
    {
        if (!_notificationsCache.TryGetValue(studentId, out var all))
        {
            all = await BuildNotificationsAsync(studentId, ct);
            _notificationsCache[studentId] = all;
        }

        var limit = Math.Clamp(take, 1, 200);
        return all.Count <= limit ? all : all.Take(limit).ToList();
    }

    private async Task<List<PortalNotification>> BuildNotificationsAsync(
        int studentId, CancellationToken ct)
    {
        var rows = await LoadNotificationRowsAsync(studentId, ct);
        if (rows.Count == 0) return new List<PortalNotification>();

        var readKeys = await LoadReadNotificationKeysAsync(studentId, ct);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var notifications = new List<PortalNotification>();

        foreach (var row in rows)
        {
            var key = NotificationKey(row);
            if (!seen.Add(key)) continue;

            notifications.Add(new PortalNotification(
                row.NotificationId,
                key,
                row.NotificationType,
                NotificationTitle(row.NotificationType),
                StripPortalLinkLine(row.Message),
                NotificationUrl(row.NotificationType),
                row.SentAt ?? row.CreatedAt,
                ImportantNotificationTypes.Contains(row.NotificationType),
                readKeys.Contains(key)));
        }

        // Important items lead so the overview's three-slot preview cannot hide an urgent notice
        // behind newer routine ones; everything else stays newest-first.
        notifications.Sort((a, b) =>
        {
            var byImportance = b.IsImportant.CompareTo(a.IsImportant);
            if (byImportance != 0) return byImportance;
            var byDate = b.PublishedAt.CompareTo(a.PublishedAt);
            return byDate != 0 ? byDate : a.NotificationId.CompareTo(b.NotificationId);
        });

        return notifications;
    }

    public async Task<PortalNotificationsPage> GetNotificationsPageAsync(
        int studentId, CancellationToken ct = default)
    {
        var notifications = await GetNotificationsAsync(studentId, ct, take: 100);
        return new PortalNotificationsPage(notifications, notifications.Count(n => !n.IsRead));
    }

    public async Task<int> GetUnreadNotificationCountAsync(int studentId, CancellationToken ct = default)
    {
        if (!_unreadCache.TryGetValue(studentId, out var count))
        {
            var notifications = await GetNotificationsAsync(studentId, ct, take: 100);
            count = notifications.Count(n => !n.IsRead);
            _unreadCache[studentId] = count;
        }

        return count;
    }

    public async Task<bool> MarkNotificationReadAsync(
        int studentId, string? key, CancellationToken ct = default)
    {
        var normalized = NormalizeNotificationKey(key);
        if (normalized is null) return false;

        var rows = await LoadNotificationRowsAsync(studentId, ct);
        if (!rows.Any(row => string.Equals(NotificationKey(row), normalized, StringComparison.Ordinal)))
            return false;

        if (await _db.StudentNotificationReads.AnyAsync(r =>
                r.StudentId == studentId && r.NotificationKey == normalized, ct))
            return true;

        _db.StudentNotificationReads.Add(new StudentNotificationRead
        {
            StudentId = studentId,
            NotificationKey = normalized,
            ReadAt = DateTime.Now
        });

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // A concurrent tab may have inserted the same marker; the end state is identical.
        }

        InvalidateNotificationCache(studentId);
        return true;
    }

    public async Task<int> MarkAllNotificationsReadAsync(int studentId, CancellationToken ct = default)
    {
        var rows = await LoadNotificationRowsAsync(studentId, ct);
        if (rows.Count == 0) return 0;

        var readKeys = await LoadReadNotificationKeysAsync(studentId, ct);
        var keys = rows
            .Select(NotificationKey)
            .Distinct(StringComparer.Ordinal)
            .Where(key => !readKeys.Contains(key))
            .ToList();

        if (keys.Count == 0) return 0;

        _db.StudentNotificationReads.AddRange(keys.Select(key => new StudentNotificationRead
        {
            StudentId = studentId,
            NotificationKey = key,
            ReadAt = DateTime.Now
        }));

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Duplicate markers from a concurrent request are harmless.
        }

        InvalidateNotificationCache(studentId);
        return keys.Count;
    }

    private void InvalidateNotificationCache(int studentId)
    {
        _notificationsCache.Remove(studentId);
        _unreadCache.Remove(studentId);
    }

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

    private async Task<List<AppNotification>> LoadNotificationRowsAsync(
        int studentId, CancellationToken ct)
    {
        var student = await _db.Students.AsNoTracking()
            .Where(s => s.StudentId == studentId)
            .Select(s => new { s.Phone, s.Email, s.EmailVerifiedAt })
            .FirstOrDefaultAsync(ct);
        if (student is null) return new List<AppNotification>();

        var phoneKey = PhoneNumbers.Normalize(student.Phone);
        var emailKey = student.EmailVerifiedAt is not null
            ? StudentDirectoryService.NormalizeEmail(student.Email)?.Trim().ToLowerInvariant()
            : null;

        if (string.IsNullOrEmpty(phoneKey) && string.IsNullOrEmpty(emailKey))
            return new List<AppNotification>();

        var query = _db.Notifications.AsNoTracking();
        if (!string.IsNullOrEmpty(phoneKey) && !string.IsNullOrEmpty(emailKey))
        {
            var phone = phoneKey;
            var email = emailKey;
            query = query.Where(n => n.PhoneNumber == phone ||
                                     (n.Email != null && n.Email.Trim().ToLower() == email));
        }
        else if (!string.IsNullOrEmpty(phoneKey))
        {
            var phone = phoneKey;
            query = query.Where(n => n.PhoneNumber == phone);
        }
        else
        {
            var email = emailKey!;
            query = query.Where(n => n.Email != null && n.Email.Trim().ToLower() == email);
        }

        return await query
            .OrderByDescending(n => n.SentAt ?? n.CreatedAt)
            .ThenByDescending(n => n.NotificationId)
            .Take(100)
            .ToListAsync(ct);
    }

    private async Task<HashSet<string>> LoadReadNotificationKeysAsync(
        int studentId, CancellationToken ct)
    {
        var keys = await _db.StudentNotificationReads.AsNoTracking()
            .Where(r => r.StudentId == studentId)
            .Select(r => r.NotificationKey)
            .ToListAsync(ct);

        return new HashSet<string>(keys, StringComparer.Ordinal);
    }

    private static string NotificationKey(AppNotification row)
    {
        var type = (row.NotificationType ?? string.Empty).Trim();
        var entity = (row.RelatedEntityType ?? string.Empty).Trim();
        var raw = !string.IsNullOrEmpty(entity) && row.RelatedEntityId.HasValue
            ? $"{type}|{entity}|{row.RelatedEntityId.Value}"
            : $"{type}|{(row.Message ?? string.Empty).Trim()}";

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)))
            .ToLowerInvariant();
    }

    private static string? NormalizeNotificationKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        var trimmed = key.Trim();
        return trimmed.Length == 64 && trimmed.All(Uri.IsHexDigit)
            ? trimmed.ToLowerInvariant()
            : null;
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

    /// <summary>Single payload the portal's service worker can cache for offline use.</summary>
    public async Task<PortalOfflineSnapshot?> GetOfflineSnapshotAsync(int studentId, CancellationToken ct = default)
    {
        var dashboard = await GetDashboardAsync(studentId, ct);
        if (dashboard is null) return null;

        var courses = await GetCoursesAsync(studentId, ct);
        var certificates = await GetCertificatesAsync(studentId, ct);
        var payments = await GetPaymentsAsync(studentId, ct);
        var invoices = await GetInvoicesAsync(studentId, ct);
        var notifications = await GetNotificationsAsync(studentId, ct, take: 100);
        var news = await GetNewsAsync(studentId, ct, take: 100);

        // The snapshot carries the full offline workspace, not just the dashboard summaries.
        return new PortalOfflineSnapshot(
            DateTime.Now,
            dashboard.Profile.StudentId,
            dashboard.Profile.StudentNumber,
            dashboard,
            courses,
            certificates,
            payments,
            invoices,
            notifications,
            notifications.Count(n => !n.IsRead),
            news,
            dashboard.RecommendedCourses);
    }

    /// <summary>True when no other non-merged student already owns this email.</summary>
    public async Task<bool> IsEmailAvailableAsync(int studentId, string email, CancellationToken ct = default)
    {
        var normalized = StudentDirectoryService.NormalizeEmail(email)?.Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(normalized)) return false;

        return !await _db.Students.AnyAsync(s =>
            s.StudentId != studentId &&
            s.Status != StudentStatuses.Merged &&
            s.Email != null && s.Email.Trim().ToLower() == normalized, ct);
    }

    /// <summary>Confirms a verified address after the emailed code is accepted. Returns an error or null.</summary>
    public async Task<string?> ConfirmEmailAsync(int studentId, string email, CancellationToken ct = default)
    {
        var normalized = StudentDirectoryService.NormalizeEmail(email)?.Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(normalized)) return "صيغة البريد الإلكتروني غير صحيحة.";

        var taken = await _db.Students.AnyAsync(s =>
            s.StudentId != studentId &&
            s.Status != StudentStatuses.Merged &&
            s.Email != null && s.Email.Trim().ToLower() == normalized, ct);
        if (taken) return "هذا البريد مستخدم لحساب طالب آخر.";

        var student = await _db.Students.FirstOrDefaultAsync(s => s.StudentId == studentId, ct);
        if (student is null) return "تعذر العثور على الحساب.";

        student.Email = normalized;
        student.EmailVerifiedAt = DateTime.Now;
        student.UpdatedAt = DateTime.Now;
        await _db.SaveChangesAsync(ct);
        return null;
    }

    /// <summary>True when no other non-merged student already owns this phone.</summary>
    public async Task<bool> IsPhoneAvailableAsync(int studentId, string phone, CancellationToken ct = default)
    {
        var normalized = PhoneNumbers.Normalize(phone);
        if (normalized is null) return false;

        return !await _db.Students.AnyAsync(s =>
            s.StudentId != studentId &&
            s.Status != StudentStatuses.Merged &&
            s.Phone == normalized, ct);
    }

    /// <summary>Changes the WhatsApp number used for sign-in. Returns an error message or null.</summary>
    public async Task<string?> UpdatePhoneAsync(int studentId, string phone, CancellationToken ct = default)
    {
        var normalized = PhoneNumbers.Normalize(phone);
        if (normalized is null) return "رقم الهاتف غير صالح.";

        var taken = await _db.Students.AnyAsync(s =>
            s.StudentId != studentId &&
            s.Status != StudentStatuses.Merged &&
            s.Phone == normalized, ct);
        if (taken) return "هذا الرقم مستخدم لحساب طالب آخر.";

        var student = await _db.Students.FirstOrDefaultAsync(s => s.StudentId == studentId, ct);
        if (student is null) return "تعذر العثور على الحساب.";

        student.Phone = normalized;
        student.UpdatedAt = DateTime.Now;
        await _db.SaveChangesAsync(ct);
        return null;
    }

    private IQueryable<Registration> EnrollmentQuery(int studentId) =>
        _db.Registrations.AsNoTracking()
            .Include(r => r.Course)
            .Include(r => r.Batch)
            .Include(r => r.Invoice)
            .Include(r => r.Certificate)
            .Where(r => r.StudentId == studentId && r.Status != EnrollmentStatuses.Archived);

    private async Task<List<Registration>> LoadEnrollmentsAsync(int studentId, CancellationToken ct) =>
        await EnrollmentQuery(studentId)
            .OrderByDescending(r => r.RegistrationDate)
            .ToListAsync(ct);

    private static PortalProfile ToProfile(Student s) => new(
        s.StudentId,
        s.StudentNumber,
        StudentAuth.DisplayNameOf(s),
        s.Email,
        s.Phone,
        s.University?.UniversityName,
        s.College?.CollegeName,
        s.AcademicSpecialization?.SpecializationName,
        s.AcademicLevel,
        s.CreatedAt,
        s.EmailVerifiedAt != null);

    private PortalCourseCard MapCourse(Registration r)
    {
        var invoice = r.Invoice;
        var certificate = r.Certificate;

        return new PortalCourseCard(
            r.RegistrationId,
            r.CourseId,
            CourseName(r.Course?.CourseNameArabic, r.Course?.CourseNameEnglish, r.Course?.CourseName),
            r.Course?.CourseNameEnglish,
            r.Course?.ImageUrl,
            r.Status,
            EnrollmentStatuses.Label(r.Status),
            r.Batch?.BatchCode,
            r.Batch?.StartDate,
            r.Batch?.EndDate,
            r.Batch?.DeliveryModeLabel,
            invoice?.TotalAmount ?? 0,
            invoice?.PaidAmount ?? 0,
            invoice?.RemainingAmount ?? 0,
            invoice?.InvoiceNumber,
            certificate?.CertificateNumber,
            certificate?.PublicId,
            certificate is null ? null : _certificateSecurity.ComputeSignature(certificate.PublicId),
            certificate?.IssueDate,
            certificate?.Status == "Valid");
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

    private static string NotificationTitle(string type) => type switch
    {
        "ApplicationSubmitted" => "تم استلام طلبك",
        "ApplicationApproved" => "تمت الموافقة على طلبك",
        "ApplicationRejected" => "تم رفض طلبك",
        "ApplicationCancelled" => "تم إلغاء طلبك",
        "ApplicationSecurityAlert" => "تنبيه أمني على طلبك",
        "RegistrationAccepted" => "تم قبول تسجيلك",
        "RegistrationRejected" => "تم رفض تسجيلك",
        "EnrollmentTransferred" => "تم نقل تسجيلك",
        "EnrollmentActivated" => "تم تفعيل تسجيلك",
        "PaymentReminder" => "تذكير بالدفع",
        "PaymentReceipt" => "إيصال دفع",
        "CertificateIssued" => "صدرت شهادتك",
        "PasswordChanged" => "تم تغيير كلمة المرور",
        "EmailChanged" => "تم تحديث البريد الإلكتروني",
        "PhoneChanged" => "تم تحديث رقم الواتساب",
        _ => "إشعار من المركز"
    };

    private static string? NotificationUrl(string type) => type switch
    {
        "CertificateIssued" => "/portal/certificates",
        "PaymentReminder" or "PaymentReceipt" => "/portal/payments",
        "RegistrationAccepted" or "RegistrationRejected" or "ApplicationApproved" or
            "EnrollmentTransferred" or "EnrollmentActivated" => "/portal/courses",
        "ApplicationSubmitted" or "ApplicationRejected" or "ApplicationCancelled" or
            "ApplicationSecurityAlert" => "/portal",
        "PasswordChanged" or "EmailChanged" or "PhoneChanged" => "/portal/profile",
        _ => null
    };

    /// <summary>Drops the "بوابة الطالب: …" sign-in link line that is meant for SMS, not the portal UI.</summary>
    private static string StripPortalLinkLine(string? message)
    {
        if (string.IsNullOrWhiteSpace(message)) return message ?? string.Empty;

        var lines = message.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var kept = lines.Where(line =>
            !line.TrimStart().StartsWith("بوابة الطالب:", StringComparison.Ordinal));
        return string.Join("\n", kept).Trim();
    }

    private static string CourseName(string? arabic, string? english, string? fallback) =>
        !string.IsNullOrWhiteSpace(arabic) ? arabic!
        : !string.IsNullOrWhiteSpace(fallback) ? fallback!
        : !string.IsNullOrWhiteSpace(english) ? english!
        : "—";

    public static string PaymentMethodLabel(string? method) => method switch
    {
        "Cash" => "نقدًا",
        "EWallet" => "محفظة إلكترونية",
        "Bank" => "تحويل بنكي",
        _ => method ?? "—"
    };

    public static string InvoiceStatusLabel(string? status) => status switch
    {
        "Paid" => "مدفوعة",
        "PartiallyPaid" => "مدفوعة جزئيًا",
        "Partial" => "مدفوعة جزئيًا",
        "Unpaid" => "غير مدفوعة",
        "Cancelled" => "ملغاة",
        "Refunded" => "مستردة",
        "Exempted" => "معفاة",
        _ => status ?? "—"
    };

    private sealed record EnrollmentScope(
        List<int> CourseIds,
        List<int> CategoryIds,
        List<string> CategoryNames,
        List<string> CourseNames,
        List<int> ApplicationCourseIds);
}

public record PortalFeeRow(string Name, decimal Amount, bool IsSelected);

public record PortalEnrollmentDetail(
    PortalCourseCard Course,
    IReadOnlyList<PortalFeeRow> Fees,
    IReadOnlyList<PortalPaymentRow> Payments);
