using System.Security.Cryptography;
using System.Text;
using ECert.Models;
using ECert.Models.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

/// <summary>
/// Notification aggregation and read state for the student portal. Kept in its own partial so the
/// content and notification modules can evolve without editing the same file.
/// </summary>
public partial class StudentPortalService
{
    private readonly Dictionary<int, List<PortalNotification>> _notificationsCache = new();
    private readonly Dictionary<int, int> _unreadCache = new();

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
}
