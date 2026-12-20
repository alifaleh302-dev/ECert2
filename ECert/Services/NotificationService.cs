using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using ECert.Data;
using ECert.Models;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

/// <summary>
/// Renders a notification template's placeholders. Unknown placeholders are left untouched so a
/// typo is visible in the admin preview instead of silently disappearing from the message.
/// </summary>
public static class NotificationTemplateRenderer
{
    private static readonly Regex Placeholder = new(
        @"\{\{\s*(?<name>[\p{L}\p{N}_]+)\s*\}\}",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static string Render(string? template, IReadOnlyDictionary<string, string?> variables)
    {
        if (string.IsNullOrEmpty(template)) return string.Empty;

        return Placeholder.Replace(template, match =>
        {
            var name = match.Groups["name"].Value;
            return variables.TryGetValue(name, out var value) && value is not null
                ? value
                : match.Value;
        });
    }

    /// <summary>Drops the "بوابة الطالب: …" sign-in line that belongs in SMS, not the portal inbox.</summary>
    public static string StripPortalLinkLine(string? message)
    {
        if (string.IsNullOrWhiteSpace(message)) return message ?? string.Empty;

        var lines = message.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var kept = lines.Where(line =>
            !line.TrimStart().StartsWith("بوابة الطالب:", StringComparison.Ordinal));
        return string.Join("\n", kept).Trim();
    }
}

/// <summary>
/// Records every user-facing notification and dispatches it. The in-app inbox row is written first,
/// so the student keeps the message even when an external channel fails. Templates are rendered when
/// an active template exists; otherwise the caller's message is used. There is no SMS gateway: a
/// non-WhatsApp row is recorded as NotConfigured instead of a simulated Sent. WhatsApp rows are
/// queued and delivered by <see cref="WhatsAppBackgroundService"/>, which writes the real outcome
/// back to the same row.
/// </summary>
public class NotificationService
{
    private const string WhatsAppChannel = NotificationChannels.WhatsApp;
    private const string AwaitingVerificationStatus = "AwaitingVerification";
    private const string PortalLoginPath = "/portal/login";
    private const string TemplateLanguage = "ar";
    private const int DedupeKeyMaxLength = 128;

    private static readonly HashSet<string> PortalLinkNotificationTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        NotificationTypes.ApplicationSubmitted,
        NotificationTypes.ApplicationApproved,
        NotificationTypes.RegistrationAccepted,
        NotificationTypes.PaymentReceipt,
        NotificationTypes.CertificateIssued
    };

    private readonly ECertDbContext _db;
    private readonly IWhatsAppQueue _queue;
    private readonly WhatsAppSettingsService _whatsAppSettings;
    private readonly IConfiguration _configuration;
    private readonly INotificationInboxService _inbox;
    private readonly IPushNotificationSender _push;
    private readonly NotificationRoutingService _routing;
    private readonly AutomaticNotificationChannelCatalog _catalog;

    public NotificationService(ECertDbContext db, IWhatsAppQueue queue,
        WhatsAppSettingsService whatsAppSettings, IConfiguration configuration,
        INotificationInboxService inbox, IPushNotificationSender push, NotificationRoutingService? routing = null,
        AutomaticNotificationChannelCatalog? catalog = null)
    {
        _db = db;
        _queue = queue;
        _whatsAppSettings = whatsAppSettings;
        _configuration = configuration;
        _inbox = inbox;
        _push = push;
        _catalog = catalog ?? new AutomaticNotificationChannelCatalog(whatsAppSettings, []);
        _routing = routing ?? new NotificationRoutingService(db, whatsAppSettings, _catalog);
    }

    public Task<bool> HasAnyEnabledChannelAsync(string type, CancellationToken ct = default) =>
        _routing.HasAnyEnabledChannelAsync(type, ct);

    public async Task SendAsync(
        string recipient,
        string phone,
        string? email,
        string type,
        string message,
        string channel = NotificationChannels.Sms,
        string? entityType = null,
        int? entityId = null,
        int? studentId = null,
        CancellationToken ct = default,
        bool bypassVerification = false,
        bool suppressExternalWhatsApp = false)
    {
        channel = await ResolveChannelAsync(channel);
        var student = await ResolveStudentAsync(studentId, phone, email, ct);
        var isVerified = student is null || student.HasVerifiedContact() || bypassVerification;

        var managedEvent = NotificationRoutingService.Find(type);
        var managed = managedEvent is not null;
        var blocked = await _routing.DisabledChannelsAsync(type, ct);
        var showInPortal = !blocked.Contains(NotificationChannels.InApp);
        var allowExternal = !blocked.Contains(channel) && !(suppressExternalWhatsApp && IsWhatsApp(channel));
        var external = await RenderEventAsync(recipient, message, type, channel, entityType, entityId, student, ct);
        var allowPush = student is not null && showInPortal && _push.IsConfigured &&
            await _inbox.IsChannelEnabledAsync(student.StudentId, type, NotificationChannels.Push, ct);
        if (student is not null && (showInPortal || (allowPush && (isVerified || managed))))
        {
            var inApp = managed ? external : await RenderEventAsync(recipient, message, type, NotificationChannels.InApp,
                entityType, entityId, student, ct, external.Subject, external.Body);
            var inbox = await GetEventInboxAsync(student.StudentId, type, inApp, managed ? NotificationTemplateRenderer.StripPortalLinkLine(inApp.Body) : message, entityType, entityId, showInPortal, ct);
            if (allowPush && isVerified)
            {
                var push = managed ? external : await RenderEventAsync(recipient, message, type, NotificationChannels.Push,
                    entityType, entityId, student, ct, inApp.Subject, inApp.Body);
                await TryPushAsync(inbox, push, ct);
            }
        }

        if (managedEvent is { StudentEvent: true } && student is not null && isVerified)
            await _catalog.SendAdditionalAsync(new AutomaticNotificationDelivery(student, type, external.Subject,
                external.Body, entityType, entityId), blocked, _inbox, ct);

        if (student is not null)
            allowExternal = allowExternal && await _inbox.IsChannelEnabledAsync(student.StudentId, type, channel, ct);

        // An unverified student can still receive push after verification even if WhatsApp is off.
        if (!allowExternal && !isVerified && allowPush && student is not null)
        {
            _db.Notifications.Add(new AppNotification
            {
                Recipient = recipient, StudentId = student.StudentId, NotificationType = type,
                Message = managed ? external.Body : message, Channel = NotificationChannels.Push, Status = AwaitingVerificationStatus,
                ShowInPortal = false, RelatedEntityType = entityType, RelatedEntityId = entityId
            });
            await _db.SaveChangesAsync(ct);
        }
        if (!allowExternal) return;

        var externalMessage = WithPortalLink(type, external.Body);

        var notification = new AppNotification
        {
            Recipient = recipient,
            StudentId = student?.StudentId,
            ShowInPortal = showInPortal,
            PhoneNumber = phone,
            Email = email,
            NotificationType = type,
            Message = externalMessage,
            Channel = channel,
            Status = "Pending",
            CreatedAt = DateTime.Now,
            RelatedEntityType = entityType,
            RelatedEntityId = entityId
        };

        if (!isVerified)
        {
            notification.Status = AwaitingVerificationStatus;
            _db.Notifications.Add(notification);
            await _db.SaveChangesAsync(ct);
            return;
        }

        if (IsWhatsApp(channel))
        {
            notification.Status = string.IsNullOrWhiteSpace(phone) ? "Failed" : "Queued";
            if (string.IsNullOrWhiteSpace(phone))
                notification.ErrorMessage = "لا يوجد رقم هاتف لإرسال رسالة واتساب.";

            _db.Notifications.Add(notification);
            await _db.SaveChangesAsync(ct);

            if (notification.Status == "Queued")
                await _queue.EnqueueAsync(new WhatsAppMessageJob(
                    notification.NotificationId, recipient, phone, externalMessage));

            return;
        }

        // There is no SMS gateway. Never mark a simulated SMS as sent; keep the row honest so the
        // notifications list shows the channel is unavailable instead of a fake success.
        notification.Status = "NotConfigured";
        notification.ErrorMessage = IsEmail(channel)
            ? "قناة البريد الإلكتروني غير مفعّلة في الإشعارات التلقائية."
            : "قناة الرسائل النصية غير مفعّلة؛ استخدم واتساب أو البريد الإلكتروني.";

        _db.Notifications.Add(notification);
        await _db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Delivers everything that was held back while the account was unverified. Called after an
    /// email/WhatsApp OTP succeeds or after staff mark the account verified.
    /// </summary>
    public async Task<int> ReleaseAwaitingVerificationAsync(int studentId, CancellationToken ct = default)
    {
        var pending = await _db.Notifications
            .Where(n => n.StudentId == studentId && n.Status == AwaitingVerificationStatus)
            .OrderBy(n => n.NotificationId)
            .ToListAsync(ct);
        if (pending.Count == 0) return 0;

        foreach (var notification in pending)
        {
            var type = notification.NotificationType;
            var channel = notification.Channel;
            var permitted = await _routing.IsEnabledAsync(type, channel, ct) &&
                await _inbox.IsChannelEnabledAsync(studentId, type, channel, ct);
            if (!permitted)
            {
                notification.Status = NotificationRoutingService.StoppedStatus;
                notification.ErrorMessage = "التسليم معطّل لهذا الحدث وهذه القناة.";
            }
            else if (IsWhatsApp(channel))
            {
                if (string.IsNullOrWhiteSpace(notification.PhoneNumber))
                {
                    notification.Status = "Failed";
                    notification.ErrorMessage = "لا يوجد رقم هاتف لإرسال رسالة واتساب.";
                }
                else
                {
                    notification.Status = "Queued";
                    await _queue.EnqueueAsync(new WhatsAppMessageJob(
                        notification.NotificationId, notification.Recipient, notification.PhoneNumber, notification.Message));
                }
            }
            else if (channel == NotificationChannels.Push)
            {
                notification.Status = _push.IsConfigured ? "Processed" : "NotConfigured";
            }
            else
            {
                notification.Status = "NotConfigured";
                notification.ErrorMessage = IsEmail(channel)
                    ? "قناة البريد الإلكتروني غير مفعّلة في الإشعارات التلقائية."
                    : "قناة الرسائل النصية غير مفعّلة؛ استخدم واتساب أو البريد الإلكتروني.";
            }

            if (_push.IsConfigured && notification.PushSentAt is null &&
                await _routing.IsEnabledAsync(type, NotificationChannels.Push, ct) &&
                await _inbox.IsChannelEnabledAsync(studentId, type, NotificationChannels.Push, ct))
            {
                var clean = NotificationTemplateRenderer.StripPortalLinkLine(notification.Message);
                var entityType = notification.RelatedEntityType;
                var entityId = notification.RelatedEntityId;
                var dedupe = BuildDedupeKey(type, entityType, entityId, clean);
                var inbox = await _db.InAppNotifications.FirstOrDefaultAsync(n => n.StudentId == studentId && n.DedupeKey == dedupe, ct);
                var student = await ResolveStudentAsync(studentId, notification.PhoneNumber ?? "", notification.Email, ct);
                var managed = NotificationRoutingService.Find(type) is not null;
                var push = managed && inbox is not null
                    ? new RenderedEvent(inbox.Body, inbox.Title)
                    : await RenderEventAsync(notification.Recipient, inbox?.Body ?? clean, type,
                        NotificationChannels.Push, entityType, entityId, student, ct, inbox?.Title);
                // Release must not create a new visible entry for a previously suppressed event.
                inbox ??= await GetEventInboxAsync(studentId, type, push, clean, entityType, entityId, false, ct);
                if (await TryPushAsync(inbox, push, ct)) notification.PushSentAt = DateTime.Now;
            }
        }

        await _db.SaveChangesAsync(ct);
        return pending.Count;
    }

    public async Task RetryAsync(int notificationId)
    {
        var notification = await _db.Notifications.FindAsync(notificationId);
        if (notification == null || notification.Status != "Failed" ||
            ApplicationWhatsAppReviewService.IsManagedRow(notification) ||
            notification.RelatedEntityType == "ApplicationMessage") return;

        if (!await _routing.IsEnabledAsync(notification.NotificationType, notification.Channel))
        {
            notification.Status = NotificationRoutingService.StoppedStatus;
            notification.ErrorMessage = "التسليم معطّل لهذا الحدث وهذه القناة.";
            await _db.SaveChangesAsync();
            return;
        }

        notification.RetryCount++;

        if (IsWhatsApp(notification.Channel) && !string.IsNullOrWhiteSpace(notification.PhoneNumber))
        {
            notification.Status = "Queued";
            notification.ErrorMessage = null;
            await _db.SaveChangesAsync();
            await _queue.EnqueueAsync(new WhatsAppMessageJob(
                notification.NotificationId, notification.Recipient, notification.PhoneNumber, notification.Message));
            return;
        }

        notification.Status = "NotConfigured";
        notification.ErrorMessage = IsEmail(notification.Channel)
            ? "قناة البريد الإلكتروني غير مفعّلة في الإشعارات التلقائية."
            : "قناة الرسائل النصية غير مفعّلة؛ استخدم واتساب أو البريد الإلكتروني.";
        await _db.SaveChangesAsync();
    }

    /// <summary>
    /// "SMS" is the app's generic "message the trainee" channel and has no gateway behind it, so a
    /// configured WhatsApp number takes it over. Without WhatsApp the row is recorded as
    /// NotConfigured rather than a simulated success.
    /// </summary>
    private async Task<string> ResolveChannelAsync(string requested)
    {
        if (IsWhatsApp(requested)) return WhatsAppChannel;

        var connection = await _whatsAppSettings.ResolveAsync();
        return connection.CanSend ? WhatsAppChannel : requested;
    }

    /// <summary>
    /// Adds the student portal entry point to the notifications that tell a trainee to act, so the
    /// message itself carries the link. The link is appended once, at creation time.
    /// </summary>
    internal string WithPortalLink(string type, string message)
    {
        if (!PortalLinkNotificationTypes.Contains(type)) return message;
        if (message.Contains(PortalLoginPath, StringComparison.OrdinalIgnoreCase)) return message;

        return $"{message}{Environment.NewLine}بوابة الطالب: {BuildPortalLoginLink()}";
    }

    private string BuildPortalLoginLink()
    {
        var baseUrl = _configuration["PUBLIC_BASE_URL"]
            ?? _configuration["CertificateSecurity:PublicBaseUrl"]
            ?? string.Empty;
        baseUrl = baseUrl.Trim().TrimEnd('/');

        return string.IsNullOrEmpty(baseUrl) ? PortalLoginPath : $"{baseUrl}{PortalLoginPath}";
    }

    public sealed record RenderedEvent(string Body, string Subject);

    public async Task<RenderedEvent> RenderEventAsync(
        string recipient, string message, string type, string channel, string? entityType,
        int? entityId, Student? student, CancellationToken ct, string? fallbackSubject = null, string? fallbackBody = null)
    {
        var managed = NotificationRoutingService.Find(type);
        var template = managed is null
            ? await FindTemplateAsync(type, channel, ct)
            : await _routing.GetSharedTemplateAsync(managed, ct);
        var variables = BuildVariables(recipient, message, type, managed is null ? channel : "إشعار تلقائي",
            entityType, entityId, student);
        var body = NotificationTemplateRenderer.Render(template?.Body, variables);
        var subject = NotificationTemplateRenderer.Render(template?.Subject, variables);
        if (string.IsNullOrWhiteSpace(body)) body = fallbackBody ?? message;
        if (string.IsNullOrWhiteSpace(subject)) subject = fallbackSubject ?? NotificationTypes.Title(type);
        subject = subject.Trim();
        if (subject.Length > 200) subject = subject[..(char.IsHighSurrogate(subject[199]) ? 199 : 200)];
        return new(body, subject);
    }

    private Task<InAppNotification> GetEventInboxAsync(int studentId, string type, RenderedEvent content,
        string dedupeBody, string? entityType, int? entityId, bool showInPortal, CancellationToken ct) =>
        _inbox.EnqueueAsync(new InAppNotificationRequest(studentId, type, content.Subject,
            NotificationTemplateRenderer.StripPortalLinkLine(content.Body), NotificationTypes.Url(type),
            NotificationTypes.Priority(type), BuildDedupeKey(type, entityType, entityId, dedupeBody),
            entityType, entityId, showInPortal), ct);

    private async Task<bool> TryPushAsync(InAppNotification inbox, RenderedEvent push, CancellationToken ct)
    {
        if (inbox.PushSentAt is not null) return false;
        var claimed = await _db.InAppNotifications.Where(n => n.Id == inbox.Id && n.PushSentAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.PushSentAt, DateTime.Now), ct);
        if (claimed != 1) return false;
        await _push.SendAsync(inbox.StudentId, push.Subject, NotificationTemplateRenderer.StripPortalLinkLine(push.Body),
            inbox.Url, inbox.NotificationType, inbox.Priority, ct);
        return true;
    }

    private async Task<NotificationTemplate?> FindTemplateAsync(
        string type, string channel, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(type) || string.IsNullOrWhiteSpace(channel)) return null;

        return await _db.NotificationTemplates.AsNoTracking()
            .Where(t => t.IsActive &&
                        t.Key == type &&
                        t.Channel == channel &&
                        t.Language == TemplateLanguage)
            .OrderByDescending(t => t.UpdatedAt ?? t.CreatedAt)
            .FirstOrDefaultAsync(ct);
    }

    private IReadOnlyDictionary<string, string?> BuildVariables(
        string recipient,
        string message,
        string type,
        string channel,
        string? entityType,
        int? entityId,
        Student? student)
    {
        var portalUrl = BuildPortalLoginLink();
        return new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["name"] = recipient,
            ["recipient"] = recipient,
            ["studentName"] = recipient,
            ["studentNumber"] = student?.StudentNumber,
            ["message"] = message,
            ["type"] = type,
            ["channel"] = channel,
            ["entityType"] = entityType,
            ["entityId"] = entityId?.ToString(),
            ["date"] = DateTime.Now.ToString("dd/MM/yyyy"),
            ["portalUrl"] = portalUrl,
            ["الاسم"] = recipient,
            ["الرسالة"] = message,
            ["الرقم"] = student?.StudentNumber
        };
    }

    private async Task<Student?> ResolveStudentAsync(
        int? studentId, string? phone, string? email, CancellationToken ct)
    {
        Student? student = null;

        if (studentId is { } id)
        {
            student = await _db.Students.AsNoTracking()
                .FirstOrDefaultAsync(s => s.StudentId == id, ct);
        }

        if (student is null)
        {
            var phoneKey = PhoneNumbers.Normalize(phone);
            if (phoneKey is not null)
                student = await _db.Students.AsNoTracking()
                    .FirstOrDefaultAsync(s => s.Phone == phoneKey, ct);
        }

        if (student is null && !string.IsNullOrWhiteSpace(email))
        {
            var emailKey = StudentDirectoryService.NormalizeEmail(email);
            if (!string.IsNullOrWhiteSpace(emailKey))
            {
                var key = emailKey.Trim().ToLowerInvariant();
                student = await _db.Students.AsNoTracking()
                    .FirstOrDefaultAsync(s => s.Email != null && s.Email.Trim().ToLower() == key, ct);
            }
        }

        for (var hops = 0; student?.MergedIntoStudentId is { } keeperId && hops < 5; hops++)
            student = await _db.Students.AsNoTracking()
                .FirstOrDefaultAsync(s => s.StudentId == keeperId, ct);

        return student is { MergedIntoStudentId: null } ? student : null;
    }

    /// <summary>
    /// Stable per-event key: entity-backed events collapse on the entity, message-only events on a
    /// hash of the body. The unique (StudentId, DedupeKey) index keeps a repeated send to one row.
    /// </summary>
    private static string BuildDedupeKey(
        string type, string? entityType, int? entityId, string body)
    {
        var raw = !string.IsNullOrWhiteSpace(entityType) && entityId.HasValue
            ? $"{type}|{entityType}|{entityId.Value}"
            : $"{type}|{Hash(body)}";

        return raw.Length <= DedupeKeyMaxLength ? raw : Hash(raw);
    }

    private static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value ?? string.Empty)))
            .ToLowerInvariant();

    private static bool IsWhatsApp(string? channel) =>
        string.Equals(channel, WhatsAppChannel, StringComparison.OrdinalIgnoreCase);

    private static bool IsEmail(string? channel) =>
        string.Equals(channel, NotificationChannels.Email, StringComparison.OrdinalIgnoreCase);
}
