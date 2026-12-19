using ECert.Data;
using ECert.Models;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

public sealed record AutomaticNotificationEvent(string Key, string Name, string Group, bool StudentEvent = true);

/// <summary>Center-wide switches for actual automatic senders, separate from student preferences.</summary>
public sealed class NotificationRoutingService(ECertDbContext db, WhatsAppSettingsService whatsApp, AutomaticNotificationChannelCatalog catalog)
{
    public const string GuestApplicationSubmitted = "GuestApplicationSubmitted";
    public const string SharedTemplateChannel = "AllChannels";
    public const string TemplateLanguage = "ar";
    public const string StoppedStatus = "Suppressed";

    public static IReadOnlyList<AutomaticNotificationEvent> Events { get; } =
    [
        new(NotificationTypes.ApplicationSubmitted, "استلام طلب الالتحاق", "الطلبات والتسجيل"),
        new(GuestApplicationSubmitted, "استلام طلب زائر موثّق", "الطلبات والتسجيل", StudentEvent: false),
        new(NotificationTypes.ApplicationApproved, "قبول طلب الالتحاق", "الطلبات والتسجيل"),
        new(NotificationTypes.ApplicationRejected, "رفض طلب الالتحاق", "الطلبات والتسجيل"),
        new(NotificationTypes.ApplicationCancelled, "إلغاء طلب الالتحاق", "الطلبات والتسجيل"),
        new(NotificationTypes.EnrollmentTransferred, "نقل القيد", "الطلبات والتسجيل"),
        new(NotificationTypes.EnrollmentActivated, "تفعيل القيد", "الطلبات والتسجيل"),
        new(NotificationTypes.PaymentReceipt, "إيصال دفع", "المالية والشهادات"),
        new(NotificationTypes.CertificateIssued, "إصدار شهادة", "المالية والشهادات")
    ];

    public static AutomaticNotificationEvent? Find(string? key) =>
        Events.FirstOrDefault(e => string.Equals(e.Key, key, StringComparison.OrdinalIgnoreCase));

    public IReadOnlyList<AutomaticNotificationChannel> Channels(AutomaticNotificationEvent item) => catalog.ForEvent(item);

    public string? CanonicalChannel(AutomaticNotificationEvent? item, string? channel) => catalog.Find(item, channel)?.Key;

    public async Task<HashSet<string>> DisabledChannelsAsync(string? key, CancellationToken ct = default)
    {
        var item = Find(key);
        if (item is null) return new(StringComparer.OrdinalIgnoreCase);
        var overrides = await db.NotificationRoutingRules.AsNoTracking()
            .Where(r => r.EventKey == item.Key).ToDictionaryAsync(r => r.Channel, r => r.IsEnabled, ct);
        var useDefault = await DefaultEnabledAsync(item.Key, ct);
        return new(Channels(item).Where(c => !(overrides.TryGetValue(c.Key, out var enabled) ? enabled : useDefault && c.EnabledByDefault))
            .Select(c => c.Key),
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
        // Firebase delivery is part of the Portal policy for routine student events only.
        var policyChannel = string.Equals(channel, NotificationChannels.Push, StringComparison.OrdinalIgnoreCase)
            ? NotificationChannels.InApp : channel;
        var definition = catalog.Find(item, policyChannel);
        if (item is null || definition is null) return true;
        var over = await db.NotificationRoutingRules.AsNoTracking()
            .Where(r => r.EventKey == item.Key && r.Channel == definition.Key)
            .Select(r => (bool?)r.IsEnabled).SingleOrDefaultAsync(ct);
        return over ?? (definition.EnabledByDefault && await DefaultEnabledAsync(item.Key, ct));
    }

    public async Task<bool> HasAnyEnabledChannelAsync(string key, CancellationToken ct = default)
    {
        var item = Find(key);
        return item is null || (await DisabledChannelsAsync(key, ct)).Count < Channels(item).Count;
    }

    public Task SetEnabledAsync(AutomaticNotificationEvent item, string channel, bool enabled, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO `NotificationRoutingRules` (`EventKey`, `Channel`, `IsEnabled`)
            VALUES ({item.Key}, {channel}, {enabled})
            ON DUPLICATE KEY UPDATE `IsEnabled` = {enabled};
            """, ct);

    /// <summary>Keep legacy rows intact. An inactive shared row explicitly restores the built-in text.</summary>
    public static NotificationTemplate? SelectSharedTemplate(AutomaticNotificationEvent item,
        IEnumerable<NotificationTemplate> candidates)
    {
        var rows = candidates.Where(t => string.Equals(t.Key, item.Key, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(t.Language, TemplateLanguage, StringComparison.OrdinalIgnoreCase)).ToArray();
        var shared = rows.FirstOrDefault(t => t.Channel == SharedTemplateChannel);
        if (shared is not null) return shared.IsActive ? shared : null;

        // The pre-existing routine sender used the WhatsApp override as its primary text.
        // If absent, use the exact Arabic inbox or push override for this event, in that order.
        var precedence = new[] { NotificationChannels.WhatsApp, NotificationChannels.InApp, NotificationChannels.Push };
        return precedence.Where(channel => item.StudentEvent || channel == NotificationChannels.WhatsApp)
            .Select(channel => rows.Where(t => t.IsActive && !string.IsNullOrWhiteSpace(t.Body) &&
                    string.Equals(t.Channel, channel, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(t => t.UpdatedAt ?? t.CreatedAt).ThenByDescending(t => t.Id).FirstOrDefault())
            .FirstOrDefault(t => t is not null);
    }

    public async Task<NotificationTemplate?> GetSharedTemplateAsync(AutomaticNotificationEvent item, CancellationToken ct)
    {
        var candidates = await db.NotificationTemplates.AsNoTracking()
            .Where(t => t.Key == item.Key && t.Language == TemplateLanguage).ToListAsync(ct);
        return SelectSharedTemplate(item, candidates);
    }

    public Task SaveSharedTemplateAsync(string key, string? subject, string body, bool active, CancellationToken ct)
    {
        var now = DateTime.Now;
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO `NotificationTemplates` (`Key`, `Channel`, `Language`, `Subject`, `Body`, `IsActive`, `CreatedAt`, `UpdatedAt`)
            VALUES ({key}, {SharedTemplateChannel}, {TemplateLanguage}, {subject}, {body}, {active}, {now}, {now})
            ON DUPLICATE KEY UPDATE `Subject` = IF({active}, {subject}, `Subject`),
                `Body` = IF({active}, {body}, `Body`), `IsActive` = {active}, `UpdatedAt` = {now};
            """, ct);
    }

}
