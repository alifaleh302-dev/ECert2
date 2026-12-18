using ECert.Models;
using Microsoft.Extensions.Logging.Abstractions;

namespace ECert.Services;

public sealed record AutomaticNotificationChannel(string Key, string Label, string Icon, bool EnabledByDefault = false, bool UsesSubject = true);

public sealed record AutomaticNotificationDelivery(Student Student, string EventKey, string Subject, string Body,
    string? RelatedEntityType, int? RelatedEntityId);

/// <summary>
/// A future student delivery provider supplies its own definition, recipient eligibility and sender.
/// The sender must check channel-specific address verification and own provider retry/deduplication.
/// </summary>
public interface IAutomaticNotificationSender
{
    AutomaticNotificationChannel Definition { get; }
    bool IsConfigured { get; }
    bool SupportsEvent(string eventKey) => true;
    bool CanSendTo(Student student);
    Task SendAsync(AutomaticNotificationDelivery delivery, CancellationToken ct);
}

/// <summary>Single channel registry used for policy, readiness, labels and rendering the settings UI.</summary>
public sealed class AutomaticNotificationChannelCatalog
{
    private static readonly AutomaticNotificationChannel[] Native =
    [
        new(NotificationChannels.InApp, "داخل حساب الطالب", "bi-inbox", true),
        new(NotificationChannels.WhatsApp, "واتساب", "bi-whatsapp", EnabledByDefault: true, UsesSubject: false),
        new(NotificationChannels.Push, "تنبيه على الهاتف", "bi-phone", true)
    ];

    private readonly WhatsAppSettingsService _whatsApp;
    private readonly IPushNotificationSender _push;
    private readonly ILogger<AutomaticNotificationChannelCatalog> _logger;
    private readonly IReadOnlyDictionary<string, IAutomaticNotificationSender> _additional;
    private readonly IReadOnlyList<AutomaticNotificationChannel> _channels;

    public AutomaticNotificationChannelCatalog(WhatsAppSettingsService whatsApp, IPushNotificationSender push,
        IEnumerable<IAutomaticNotificationSender> additional, ILogger<AutomaticNotificationChannelCatalog>? logger = null)
    {
        _whatsApp = whatsApp;
        _push = push;
        _logger = logger ?? NullLogger<AutomaticNotificationChannelCatalog>.Instance;
        _additional = additional.ToDictionary(sender => sender.Definition.Key, StringComparer.OrdinalIgnoreCase);
        if (_additional.Keys.Any(key => Native.Any(c => string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase))))
            throw new InvalidOperationException("A notification sender cannot replace a native channel.");
        _channels = Native.Concat(_additional.Values.Select(sender => sender.Definition with { EnabledByDefault = false })).ToArray();
    }

    public IReadOnlyList<AutomaticNotificationChannel> ForEvent(AutomaticNotificationEvent item) =>
        item.StudentEvent ? _channels.Where(channel => !_additional.TryGetValue(channel.Key, out var sender) ||
            sender.SupportsEvent(item.Key)).ToArray() : _channels.Where(channel => channel.Key == NotificationChannels.WhatsApp).ToArray();

    public AutomaticNotificationChannel? Find(AutomaticNotificationEvent? item, string? key) =>
        item is null ? null : ForEvent(item).FirstOrDefault(channel => string.Equals(channel.Key, key, StringComparison.OrdinalIgnoreCase));

    public async Task<IReadOnlyDictionary<string, bool>> GetReadinessAsync(CancellationToken ct)
    {
        var readiness = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
        {
            [NotificationChannels.InApp] = true,
            [NotificationChannels.WhatsApp] = (await _whatsApp.ResolveAsync(ct)).CanSend,
            [NotificationChannels.Push] = _push.IsConfigured
        };
        foreach (var sender in _additional.Values) readiness[sender.Definition.Key] = sender.IsConfigured;
        return readiness;
    }

    public async Task SendAdditionalAsync(AutomaticNotificationDelivery delivery, ISet<string> blocked,
        INotificationInboxService preferences, CancellationToken ct)
    {
        foreach (var sender in _additional.Values)
        {
            var key = sender.Definition.Key;
            if (blocked.Contains(key) || !sender.IsConfigured || !sender.SupportsEvent(delivery.EventKey)) continue;
            try
            {
                if (sender.CanSendTo(delivery.Student) &&
                    await preferences.IsChannelEnabledAsync(delivery.Student.StudentId, delivery.EventKey, key, ct))
                    await sender.SendAsync(delivery, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "The {Channel} sender could not deliver automatic event {EventKey}.", key, delivery.EventKey);
            }
        }
    }
}
