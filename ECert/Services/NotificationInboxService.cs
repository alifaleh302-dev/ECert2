using ECert.Data;
using ECert.Models;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

/// <summary>EF-backed implementation of the per-student in-app inbox.</summary>
public sealed class NotificationInboxService : INotificationInboxService
{
    private readonly ECertDbContext _db;

    public NotificationInboxService(ECertDbContext db) => _db = db;

    public async Task<IReadOnlyList<InAppNotification>> GetInboxAsync(
        int studentId, int take = 100, CancellationToken ct = default)
    {
        return await _db.InAppNotifications.AsNoTracking()
            .Where(n => n.StudentId == studentId)
            .OrderByDescending(n => n.CreatedAt)
            .ThenByDescending(n => n.Id)
            .Take(Math.Clamp(take, 1, 200))
            .ToListAsync(ct);
    }

    public Task<int> GetUnreadCountAsync(int studentId, CancellationToken ct = default) =>
        _db.InAppNotifications.CountAsync(n => n.StudentId == studentId && n.ReadAt == null, ct);

    public async Task<bool> MarkReadAsync(
        int studentId, int notificationId, CancellationToken ct = default)
    {
        var notification = await _db.InAppNotifications
            .FirstOrDefaultAsync(n => n.Id == notificationId && n.StudentId == studentId, ct);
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
            .Where(n => n.StudentId == studentId && n.ReadAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAt, now), ct);
    }

    public async Task<InAppNotification> EnqueueAsync(
        InAppNotificationRequest request, CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(request.DedupeKey))
        {
            var key = request.DedupeKey.Trim();
            var existing = await _db.InAppNotifications
                .FirstOrDefaultAsync(n => n.StudentId == request.StudentId && n.DedupeKey == key, ct);
            if (existing is not null) return existing;

            var notification = new InAppNotification
            {
                StudentId = request.StudentId,
                NotificationType = request.NotificationType,
                Title = request.Title,
                Body = request.Body,
                Url = request.Url,
                Priority = request.Priority,
                DedupeKey = key,
                RelatedEntityType = request.RelatedEntityType,
                RelatedEntityId = request.RelatedEntityId,
                CreatedAt = DateTime.Now
            };

            _db.InAppNotifications.Add(notification);
            await _db.SaveChangesAsync(ct);
            return notification;
        }

        var row = new InAppNotification
        {
            StudentId = request.StudentId,
            NotificationType = request.NotificationType,
            Title = request.Title,
            Body = request.Body,
            Url = request.Url,
            Priority = request.Priority,
            RelatedEntityType = request.RelatedEntityType,
            RelatedEntityId = request.RelatedEntityId,
            CreatedAt = DateTime.Now
        };

        _db.InAppNotifications.Add(row);
        await _db.SaveChangesAsync(ct);
        return row;
    }
}
