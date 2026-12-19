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
public partial class StudentPortalService
{
    public const string PendingRefundCertificateReason =
        "يوجد طلب استرداد قيد المراجعة؛ تُصدر الشهادة بعد اعتماده أو إلغائه.";

    private readonly ECertDbContext _db;
    private readonly CertificateSecurityService _certificateSecurity;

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
            var resolved = await StudentMergeChain.FollowAsync(_db, candidate, ct);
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
        var resolved = await StudentMergeChain.FollowAsync(_db, student, ct);
        return resolved is { MergedIntoStudentId: null } ? resolved : null;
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
        var pendingRefundRegistrations = await PendingRefundRegistrationIdsAsync(studentId, ct);
        var courses = enrollments
            .Select(r => MapCourse(r, pendingRefundRegistrations.Contains(r.RegistrationId)))
            .ToList();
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
        var pendingRefundRegistrations = await PendingRefundRegistrationIdsAsync(studentId, ct);
        return enrollments
            .Select(r => MapCourse(r, pendingRefundRegistrations.Contains(r.RegistrationId)))
            .ToList();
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

        var pendingRefundRegistrations = await PendingRefundRegistrationIdsAsync(studentId, ct);
        return new PortalEnrollmentDetail(
            MapCourse(enrollment, pendingRefundRegistrations.Contains(enrollment.RegistrationId)),
            fees,
            payments);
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

    /// <summary>
    /// The student's refunds, newest first. Cancelled requests are deleted outright, so only the
    /// approved, still-pending and expired rows are shown.
    /// </summary>
    public async Task<IReadOnlyList<PortalRefundRow>> GetRefundsAsync(int studentId, CancellationToken ct = default)
    {
        var rows = await _db.Refunds.AsNoTracking()
            .Include(r => r.Invoice)
            .Where(r => r.Invoice != null && r.Invoice.Registration != null &&
                        r.Invoice.Registration.StudentId == studentId &&
                        (r.Status == RefundStatus.Approved || r.Status == RefundStatus.PendingApproval ||
                         r.Status == RefundStatus.Expired))
            .OrderByDescending(r => r.RefundDate).ThenByDescending(r => r.RefundId)
            .ToListAsync(ct);

        return rows.Select(r => new PortalRefundRow(
            r.RefundId,
            r.Invoice?.InvoiceNumber ?? string.Empty,
            CourseName(r.Invoice?.CourseNameArabic, r.Invoice?.CourseNameEnglish, r.Invoice?.CourseName),
            r.Amount,
            r.Status,
            RefundStatusLabel(r.Status),
            r.RefundDate)).ToList();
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
                    invoice.OriginalAmount,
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

    /// <summary>
    /// The reason a certificate is currently held back, or null when no pending refund applies.
    /// A pending refund blocks issuance until it is approved or withdrawn.
    /// </summary>
    public async Task<string?> GetCertificateBlockReasonAsync(int studentId, CancellationToken ct = default)
    {
        var pending = await PendingRefundRegistrationIdsAsync(studentId, ct);
        return pending.Count > 0 ? PendingRefundCertificateReason : null;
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

        if (!string.Equals(student.Phone, normalized, StringComparison.Ordinal))
            student.PhoneVerifiedAt = null;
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

    private PortalCourseCard MapCourse(Registration r, bool hasPendingRefund = false)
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
            r.ExemptionAmount,
            invoice?.InvoiceNumber,
            certificate?.CertificateNumber,
            certificate?.PublicId,
            certificate is null ? null : _certificateSecurity.ComputeSignature(certificate.PublicId),
            certificate?.IssueDate,
            certificate?.Status == "Valid",
            hasPendingRefund ? PendingRefundCertificateReason : null);
    }

    private async Task<HashSet<int>> PendingRefundRegistrationIdsAsync(int studentId, CancellationToken ct) =>
        (await _db.Refunds.AsNoTracking()
            .Where(r => r.Status == RefundStatus.PendingApproval &&
                        r.Invoice != null && r.Invoice.Registration != null &&
                        r.Invoice.Registration.StudentId == studentId)
            .Select(r => r.RegistrationId)
            .Distinct()
            .ToListAsync(ct)).ToHashSet();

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

    public static string RefundStatusLabel(string? status) => status switch
    {
        RefundStatus.PendingApproval => "قيد المراجعة",
        _ => RefundStatus.Label(status)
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

}

public record PortalFeeRow(string Name, decimal Amount, bool IsSelected);

public record PortalEnrollmentDetail(
    PortalCourseCard Course,
    IReadOnlyList<PortalFeeRow> Fees,
    IReadOnlyList<PortalPaymentRow> Payments);
