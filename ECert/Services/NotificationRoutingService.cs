using ECert.Data;
using ECert.Models;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

public sealed record AutomaticNotificationEvent(string Key, string Name, string Group, IReadOnlyList<string> Channels);

/// <summary>Center-wide switches for actual automatic senders, separate from student preferences.</summary>
public sealed class NotificationRoutingService(ECertDbContext db, WhatsAppSettingsService whatsApp)
{
    public const string GuestApplicationSubmitted = "GuestApplicationSubmitted";
    public const string StoppedStatus = "Suppressed";
    private static readonly string[] StudentChannels = { NotificationChannels.InApp, NotificationChannels.WhatsApp, NotificationChannels.Push };

    public static IReadOnlyList<AutomaticNotificationEvent> Events { get; } =
    [
        new(NotificationTypes.ApplicationSubmitted, "استلام طلب الالتحاق", "الطلبات والتسجيل", StudentChannels),
        new(GuestApplicationSubmitted, "استلام طلب زائر موثّق", "الطلبات والتسجيل", [NotificationChannels.WhatsApp]),
        new(NotificationTypes.ApplicationApproved, "قبول طلب الالتحاق", "الطلبات والتسجيل", StudentChannels),
        new(NotificationTypes.ApplicationRejected, "رفض طلب الالتحاق", "الطلبات والتسجيل", StudentChannels),
        new(NotificationTypes.ApplicationCancelled, "إلغاء طلب الالتحاق", "الطلبات والتسجيل", StudentChannels),
        new(NotificationTypes.EnrollmentTransferred, "نقل القيد", "الطلبات والتسجيل", StudentChannels),
        new(NotificationTypes.EnrollmentActivated, "تفعيل القيد", "الطلبات والتسجيل", StudentChannels),
        new(NotificationTypes.PaymentReceipt, "إيصال دفع", "المالية والشهادات", StudentChannels),
        new(NotificationTypes.CertificateIssued, "إصدار شهادة", "المالية والشهادات", StudentChannels)
    ];

    public static AutomaticNotificationEvent? Find(string? key) =>
        Events.FirstOrDefault(e => string.Equals(e.Key, key, StringComparison.OrdinalIgnoreCase));

    public static string? CanonicalChannel(AutomaticNotificationEvent? item, string? channel) =>
        item?.Channels.FirstOrDefault(value => string.Equals(value, channel, StringComparison.OrdinalIgnoreCase));

    public async Task<HashSet<string>> DisabledChannelsAsync(string? key, CancellationToken ct = default)
    {
        var item = Find(key);
        if (item is null) return new(StringComparer.OrdinalIgnoreCase);
        var overrides = await db.NotificationRoutingRules.AsNoTracking()
            .Where(r => r.EventKey == item.Key).ToDictionaryAsync(r => r.Channel, r => r.IsEnabled, ct);
        var useDefault = await DefaultEnabledAsync(item.Key, ct);
        return new(item.Channels.Where(c => !(overrides.TryGetValue(c, out var enabled) ? enabled : useDefault)),
            StringComparer.OrdinalIgnoreCase);
    }

    public Task<bool> DefaultEnabledAsync(string eventKey, CancellationToken ct = default) => eventKey switch
    {
        // Older installations gated these entire events from WhatsApp settings. Preserve that
        // default until a channel is explicitly configured in the notification workspace.
        NotificationTypes.PaymentReceipt => whatsApp.IsEventEnabledAsync(WhatsAppEvent.PaymentReceipt, ct),
        NotificationTypes.CertificateIssued => whatsApp.IsEventEnabledAsync(WhatsAppEvent.CertificateIssued, ct),
        _ => Task.FromResult(true)
    };

    public async Task<bool> IsEnabledAsync(string? key, string? channel, CancellationToken ct = default)
    {
        var item = Find(key);
        var canonical = CanonicalChannel(item, channel);
        if (item is null || canonical is null) return true;
        var over = await db.NotificationRoutingRules.AsNoTracking()
            .Where(r => r.EventKey == item.Key && r.Channel == canonical)
            .Select(r => (bool?)r.IsEnabled).SingleOrDefaultAsync(ct);
        return over ?? await DefaultEnabledAsync(item.Key, ct);
    }

    public async Task<bool> HasAnyEnabledChannelAsync(string key, CancellationToken ct = default)
    {
        var item = Find(key);
        return item is null || (await DisabledChannelsAsync(key, ct)).Count < item.Channels.Count;
    }

    public Task SetEnabledAsync(AutomaticNotificationEvent item, string channel, bool enabled, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO `NotificationRoutingRules` (`EventKey`, `Channel`, `IsEnabled`)
            VALUES ({item.Key}, {channel}, {enabled})
            ON DUPLICATE KEY UPDATE `IsEnabled` = {enabled};
            """, ct);

    public static string Label(string channel) => channel switch
    {
        NotificationChannels.InApp => "صندوق الطالب",
        NotificationChannels.WhatsApp => "واتساب",
        NotificationChannels.Push => "إشعار التطبيق",
        _ => channel
    };
}
