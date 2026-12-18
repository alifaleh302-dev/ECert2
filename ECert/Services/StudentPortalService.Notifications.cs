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
    private static readonly string[] PreferenceChannels =
    {
        NotificationChannels.WhatsApp,
        NotificationChannels.Email,
        NotificationChannels.Push
    };

    private readonly Dictionary<int, List<PortalNotification>> _notificationsCache = new();
    private readonly Dictionary<int, int> _unreadCache = new();

    /// <summary>
    /// Personal notifications addressed to this student. In-app inbox rows lead; legacy
    /// <see cref="AppNotification"/> rows fill in older events. Delivery channels can create several
    /// rows for the same event, so rows are collapsed under a stable key before read state is applied.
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
        var inAppRows = await _db.InAppNotifications.AsNoTracking()
            .Where(n => n.StudentId == studentId && n.ShowInPortal)
            .OrderByDescending(n => n.CreatedAt)
            .ThenByDescending(n => n.Id)
            .Take(100)
            .ToListAsync(ct);

        var readKeys = await LoadReadNotificationKeysAsync(studentId, ct);
        var inAppGroups = inAppRows
            .Select(row => NotificationGroupKey(
                row.NotificationType, row.RelatedEntityType, row.RelatedEntityId, row.Body))
            .ToHashSet(StringComparer.Ordinal);

        var entries = new List<(PortalNotification Notification, int Source)>();

        foreach (var row in inAppRows)
        {
            entries.Add((new PortalNotification(
                row.Id,
                InAppKey(row.Id),
                row.NotificationType,
                row.Title,
                row.Body,
                row.Url,
                row.CreatedAt,
                NotificationTypes.IsImportant(row.NotificationType) ||
                    ContentPriorities.Weight(row.Priority) >= ContentPriorities.Weight(ContentPriorities.High),
                row.ReadAt is not null), 0));
        }

        var legacyRows = await LoadNotificationRowsAsync(studentId, ct);
        foreach (var row in legacyRows)
        {
            var group = NotificationGroupKey(
                row.NotificationType, row.RelatedEntityType, row.RelatedEntityId,
                StripPortalLinkLine(row.Message));
            if (inAppGroups.Contains(group)) continue;

            var key = NotificationKey(row);
            entries.Add((new PortalNotification(
                row.NotificationId,
                key,
                row.NotificationType,
                NotificationTypes.Title(row.NotificationType),
                StripPortalLinkLine(row.Message),
                NotificationTypes.Url(row.NotificationType),
                row.SentAt ?? row.CreatedAt,
                NotificationTypes.IsImportant(row.NotificationType),
                readKeys.Contains(key)), 1));
        }

        // Important items lead; in-app rows win ties against legacy rows; the newest comes next.
        entries.Sort((a, b) =>
        {
            var byImportance = b.Notification.IsImportant.CompareTo(a.Notification.IsImportant);
            if (byImportance != 0) return byImportance;
            var bySource = a.Source.CompareTo(b.Source);
            if (bySource != 0) return bySource;
            var byDate = b.Notification.PublishedAt.CompareTo(a.Notification.PublishedAt);
            return byDate != 0 ? byDate : a.Notification.NotificationId.CompareTo(b.Notification.NotificationId);
        });

        return entries.Select(entry => entry.Notification).ToList();
    }

    public Task<PortalNotificationsPage> GetNotificationsPageAsync(
        int studentId, CancellationToken ct = default) =>
        GetNotificationsPageAsync(studentId, filter: null, ct);

    public async Task<PortalNotificationsPage> GetNotificationsPageAsync(
        int studentId, string? filter, CancellationToken ct = default)
    {
        var all = await GetNotificationsAsync(studentId, ct, take: 100);
        var unreadCount = all.Count(n => !n.IsRead);

        IReadOnlyList<PortalNotification> visible = filter switch
        {
            "unread" => all.Where(n => !n.IsRead).ToList(),
            "important" => all.Where(n => n.IsImportant).ToList(),
            _ => all
        };

        return new PortalNotificationsPage(visible, unreadCount);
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
        if (TryParseInAppKey(key, out var inAppId))
        {
            var inApp = await _db.InAppNotifications
                .FirstOrDefaultAsync(n => n.Id == inAppId && n.StudentId == studentId && n.ShowInPortal, ct);
            if (inApp is null) return false;

            if (inApp.ReadAt is null)
            {
                inApp.ReadAt = DateTime.Now;
                await _db.SaveChangesAsync(ct);
            }

            InvalidateNotificationCache(studentId);
            return true;
        }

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
        var now = DateTime.Now;
        var inAppCount = await _db.InAppNotifications
            .Where(n => n.StudentId == studentId && n.ShowInPortal && n.ReadAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAt, now), ct);

        var rows = await LoadNotificationRowsAsync(studentId, ct);
        if (rows.Count > 0)
        {
            var readKeys = await LoadReadNotificationKeysAsync(studentId, ct);
            var keys = rows
                .Select(NotificationKey)
                .Distinct(StringComparer.Ordinal)
                .Where(key => !readKeys.Contains(key))
                .ToList();

            if (keys.Count > 0)
            {
                _db.StudentNotificationReads.AddRange(keys.Select(key => new StudentNotificationRead
                {
                    StudentId = studentId,
                    NotificationKey = key,
                    ReadAt = now
                }));

                try
                {
                    await _db.SaveChangesAsync(ct);
                }
                catch (DbUpdateException)
                {
                    // Duplicate markers from a concurrent request are harmless.
                }
            }
        }

        InvalidateNotificationCache(studentId);
        return inAppCount;
    }

    /// <summary>
    /// The preference matrix shown on the portal notifications page. Security-critical types are
    /// always on and marked locked; an absent row means enabled.
    /// </summary>
    public async Task<IReadOnlyList<PortalNotificationPreferenceRow>> GetNotificationPreferencesAsync(
        int studentId, CancellationToken ct = default)
    {
        var rows = await _db.NotificationPreferences.AsNoTracking()
            .Where(p => p.StudentId == studentId)
            .ToListAsync(ct);

        var byKey = rows.ToDictionary(
            p => (p.NotificationType, p.Channel),
            p => p.IsEnabled,
            new PreferenceKeyComparer());

        var result = new List<PortalNotificationPreferenceRow>();
        foreach (var type in NotificationTypes.Catalog)
        {
            foreach (var channel in PreferenceChannels)
            {
                var enabled = type.SecurityCritical ||
                    (byKey.TryGetValue((type.Type, channel), out var saved) ? saved : true);

                result.Add(new PortalNotificationPreferenceRow(
                    type.Type, type.Label, channel, enabled, type.SecurityCritical));
            }
        }

        return result;
    }

    /// <summary>Persists the preference matrix. Locked security types are forced on server-side.</summary>
    public async Task SaveNotificationPreferencesAsync(
        int studentId, IEnumerable<string>? enabledKeys, CancellationToken ct = default)
    {
        var enabled = new HashSet<string>(
            enabledKeys ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);

        var existing = await _db.NotificationPreferences
            .Where(p => p.StudentId == studentId)
            .ToListAsync(ct);

        var byKey = existing.ToDictionary(
            p => (p.NotificationType, p.Channel),
            p => p,
            new PreferenceKeyComparer());

        foreach (var type in NotificationTypes.Catalog)
        {
            foreach (var channel in PreferenceChannels)
            {
                var key = $"{type.Type}|{channel}";
                var isEnabled = type.SecurityCritical || enabled.Contains(key);

                if (byKey.TryGetValue((type.Type, channel), out var row))
                {
                    row.IsEnabled = isEnabled;
                }
                else
                {
                    _db.NotificationPreferences.Add(new NotificationPreference
                    {
                        StudentId = studentId,
                        NotificationType = type.Type,
                        Channel = channel,
                        IsEnabled = isEnabled
                    });
                }
            }
        }

        await _db.SaveChangesAsync(ct);
        InvalidateNotificationCache(studentId);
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

        var query = _db.Notifications.AsNoTracking().Where(n => n.ShowInPortal);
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

    private static string InAppKey(int id) => $"inapp:{id}";

    private static bool TryParseInAppKey(string? key, out int id)
    {
        id = 0;
        if (string.IsNullOrWhiteSpace(key)) return false;
        var trimmed = key.Trim();
        return trimmed.StartsWith("inapp:", StringComparison.OrdinalIgnoreCase) &&
               int.TryParse(trimmed["inapp:".Length..], out id) && id > 0;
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

    private static string NotificationGroupKey(
        string? type, string? entityType, int? entityId, string? message)
    {
        var notificationType = (type ?? string.Empty).Trim();
        var entity = (entityType ?? string.Empty).Trim();
        return !string.IsNullOrEmpty(entity) && entityId.HasValue
            ? $"{notificationType}|{entity}|{entityId.Value}"
            : $"{notificationType}|{(message ?? string.Empty).Trim()}";
    }

    private static string? NormalizeNotificationKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        var trimmed = key.Trim();
        return trimmed.Length == 64 && trimmed.All(Uri.IsHexDigit)
            ? trimmed.ToLowerInvariant()
            : null;
    }

    /// <summary>Drops the "بوابة الطالب: …" sign-in link line that is meant for SMS, not the portal UI.</summary>
    private static string StripPortalLinkLine(string? message) =>
        NotificationTemplateRenderer.StripPortalLinkLine(message);

    private sealed class PreferenceKeyComparer : IEqualityComparer<(string Type, string Channel)>
    {
        public bool Equals((string Type, string Channel) x, (string Type, string Channel) y) =>
            string.Equals(x.Type, y.Type, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(x.Channel, y.Channel, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string Type, string Channel) obj) => HashCode.Combine(
            obj.Type.ToUpperInvariant(),
            obj.Channel.ToUpperInvariant());
    }
}
