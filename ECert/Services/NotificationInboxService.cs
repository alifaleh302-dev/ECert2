using ECert.Data;
using ECert.Models;
using ECert.Models.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

/// <summary>EF-backed implementation of the per-student in-app inbox and notification preferences.</summary>
public sealed class NotificationInboxService : INotificationInboxService
{
    private readonly ECertDbContext _db;

    public NotificationInboxService(ECertDbContext db) => _db = db;

    public async Task<IReadOnlyList<InAppNotification>> GetInboxAsync(
        int studentId, int take = 100, CancellationToken ct = default)
    {
        return await _db.InAppNotifications.AsNoTracking()
            .Where(n => n.StudentId == studentId && n.ShowInPortal)
            .OrderByDescending(n => n.CreatedAt)
            .ThenByDescending(n => n.Id)
            .Take(Math.Clamp(take, 1, 200))
            .ToListAsync(ct);
    }

    public Task<int> GetUnreadCountAsync(int studentId, CancellationToken ct = default) =>
        _db.InAppNotifications.CountAsync(n => n.StudentId == studentId && n.ShowInPortal && n.ReadAt == null, ct);

    public async Task<bool> MarkReadAsync(
        int studentId, int notificationId, CancellationToken ct = default)
    {
        var notification = await _db.InAppNotifications
            .FirstOrDefaultAsync(n => n.Id == notificationId && n.StudentId == studentId && n.ShowInPortal, ct);
        if (notification is null) return false;

        if (notification.ReadAt is null)
        {
            notification.ReadAt = DateTime.Now;
            await _db.SaveChangesAsync(ct);
        }

        return true;
    }

    public Task<int> MarkAllReadAsync(int studentId, CancellationToken ct = default)
    {
        var now = DateTime.Now;
        return _db.InAppNotifications
            .Where(n => n.StudentId == studentId && n.ShowInPortal && n.ReadAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAt, now), ct);
    }

    public async Task<InAppNotification> EnqueueAsync(
        InAppNotificationRequest request, CancellationToken ct = default)
    {
        var dedupeKey = string.IsNullOrWhiteSpace(request.DedupeKey)
            ? null
            : request.DedupeKey.Trim();

        if (dedupeKey is not null)
        {
            var existing = await _db.InAppNotifications
                .FirstOrDefaultAsync(n => n.StudentId == request.StudentId && n.DedupeKey == dedupeKey, ct);
            if (existing is not null) return existing;
        }

        var notification = new InAppNotification
        {
            StudentId = request.StudentId,
            NotificationType = request.NotificationType,
            Title = request.Title,
            Body = request.Body,
            Url = request.Url,
            Priority = request.Priority,
            DedupeKey = dedupeKey,
            RelatedEntityType = request.RelatedEntityType,
            ShowInPortal = request.ShowInPortal,
            RelatedEntityId = request.RelatedEntityId,
            CreatedAt = DateTime.Now
        };

        _db.InAppNotifications.Add(notification);
        try
        {
            await _db.SaveChangesAsync(ct);
            return notification;
        }
        catch (DbUpdateException) when (dedupeKey is not null)
        {
            // Two tabs can enqueue the same event at once; the unique index keeps one row and the
            // loser returns the winner instead of surfacing a duplicate-key error.
            _db.Entry(notification).State = EntityState.Detached;
            var existing = await _db.InAppNotifications.AsNoTracking()
                .FirstOrDefaultAsync(n => n.StudentId == request.StudentId && n.DedupeKey == dedupeKey, ct);
            if (existing is not null) return existing;
            throw;
        }
    }

    public async Task<bool> IsChannelEnabledAsync(
        int studentId, string notificationType, string channel, CancellationToken ct = default)
    {
        if (NotificationTypes.IsSecurityCritical(notificationType)) return true;

        var type = (notificationType ?? string.Empty).Trim();
        var normalizedChannel = (channel ?? string.Empty).Trim();
        if (type.Length == 0 || normalizedChannel.Length == 0) return true;

        var preference = await _db.NotificationPreferences.AsNoTracking()
            .FirstOrDefaultAsync(p => p.StudentId == studentId &&
                                      p.NotificationType == type &&
                                      p.Channel == normalizedChannel, ct);

        return preference?.IsEnabled ?? true;
    }

    public async Task<IReadOnlyList<NotificationPreference>> GetPreferencesAsync(
        int studentId, CancellationToken ct = default) =>
        await _db.NotificationPreferences.AsNoTracking()
            .Where(p => p.StudentId == studentId)
            .OrderBy(p => p.NotificationType)
            .ThenBy(p => p.Channel)
            .ToListAsync(ct);

    public async Task SavePreferencesAsync(
        int studentId, IEnumerable<NotificationPreference> preferences, CancellationToken ct = default)
    {
        var existing = await _db.NotificationPreferences
            .Where(p => p.StudentId == studentId)
            .ToListAsync(ct);

        var byKey = existing.ToDictionary(
            p => (p.NotificationType, p.Channel),
            p => p,
            new PreferenceKeyComparer());

        foreach (var update in preferences)
        {
            var type = (update.NotificationType ?? string.Empty).Trim();
            var channel = (update.Channel ?? string.Empty).Trim();
            if (type.Length == 0 ||
                !NotificationChannels.PreferenceChannels.Contains(channel, StringComparer.OrdinalIgnoreCase))
                continue;

            var enabled = NotificationTypes.IsSecurityCritical(type) || update.IsEnabled;

            if (byKey.TryGetValue((type, channel), out var row))
            {
                row.IsEnabled = enabled;
            }
            else
            {
                var created = new NotificationPreference
                {
                    StudentId = studentId,
                    NotificationType = type,
                    Channel = channel,
                    IsEnabled = enabled
                };
                _db.NotificationPreferences.Add(created);
                byKey[(type, channel)] = created;
            }
        }

        await _db.SaveChangesAsync(ct);
    }

    public async Task<NotificationEngagementSnapshot> GetEngagementAsync(CancellationToken ct = default)
    {
        var inAppTotal = await _db.InAppNotifications.AsNoTracking().CountAsync(n => n.ShowInPortal, ct);
        var inAppRead = await _db.InAppNotifications.AsNoTracking().CountAsync(n => n.ShowInPortal && n.ReadAt != null, ct);
        var readRate = inAppTotal == 0
            ? 0m
            : Math.Round(inAppRead / (decimal)inAppTotal, 4);

        var statusRows = await _db.Notifications.AsNoTracking()
            .GroupBy(n => new { n.Channel, n.Status })
            .Select(g => new { g.Key.Channel, g.Key.Status, Count = g.Count() })
            .ToListAsync(ct);

        var channels = statusRows
            .GroupBy(r => r.Channel)
            .Select(group =>
            {
                var sent = group.Where(r => IsSentStatus(r.Status)).Sum(r => r.Count);
                var failed = group.Where(r => r.Status == "Failed").Sum(r => r.Count);
                var queued = group.Where(r => r.Status is "Queued" or "Pending").Sum(r => r.Count);
                var total = group.Sum(r => r.Count);
                return new NotificationChannelStat(
                    group.Key,
                    ChannelLabel(group.Key),
                    total,
                    sent,
                    failed,
                    queued,
                    Math.Max(0, total - sent - failed - queued));
            })
            .OrderByDescending(c => c.Total)
            .ThenBy(c => c.Channel, StringComparer.Ordinal)
            .ToList();

        var typeRows = await _db.InAppNotifications.AsNoTracking().Where(n => n.ShowInPortal)
            .GroupBy(n => n.NotificationType)
            .Select(g => new { Type = g.Key, Count = g.Count() })
            .OrderByDescending(r => r.Count)
            .ThenBy(r => r.Type)
            .Take(10)
            .ToListAsync(ct);

        var topTypes = typeRows
            .Select(r => new NotificationTypeStat(r.Type, NotificationTypes.Label(r.Type), r.Count))
            .ToList();

        return new NotificationEngagementSnapshot(
            inAppTotal,
            inAppRead,
            Math.Max(0, inAppTotal - inAppRead),
            readRate,
            channels,
            topTypes);
    }

    private static bool IsSentStatus(string? status) =>
        status is "Sent" or "Delivered";

    private static string ChannelLabel(string? channel) => channel switch
    {
        NotificationChannels.Sms => "الرسائل النصية (غير مفعّلة)",
        NotificationChannels.WhatsApp => "واتساب",
        NotificationChannels.Email => "البريد الإلكتروني",
        NotificationChannels.InApp => "داخل البوابة",
        NotificationChannels.Push => "إشعار التطبيق",
        _ => channel ?? "قناة أخرى"
    };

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
