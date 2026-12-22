using System.Security.Cryptography;
using System.Text;
using ECert.Data;
using ECert.Models;
using ECert.Models.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

public enum ApplicationMessageSendStatus
{
    Sent,
    Queued,
    Failed,
    NotConfigured,
    Unverified,
    Invalid,
    Forbidden,
    NotFound,
    RateLimited
}

/// <summary>
/// The result of a send or retry. The controller renders the same values the log stores, so the
/// employee sees the masked destination, the exact body and the real delivery status.
/// </summary>
public sealed record ApplicationMessageSendResult(
    ApplicationMessageSendStatus Status,
    int? MessageId,
    string Channel,
    string MaskedRecipient,
    string Body,
    string? Error)
{
    public bool Accepted => Status is ApplicationMessageSendStatus.Sent or ApplicationMessageSendStatus.Queued;
}

/// <summary>
/// Application-scoped messaging for employees. It resolves the recipient from the application contact
/// (not only from a linked student), requires a proven channel, supports WhatsApp and email only, and
/// never claims Sent before the real outcome is known: WhatsApp is Queued until the worker writes the
/// result, and email is Sent only when Resend accepted it.
/// </summary>
public class ApplicationMessagingService
{
    private const string ApplicationMessageEntity = "ApplicationMessage";

    private readonly ECertDbContext _db;
    private readonly ApplicationMessagingPolicy _policy;
    private readonly IWhatsAppQueue _queue;
    private readonly IStudentMessageSender _sender;
    private readonly AuditLogService _audit;
    private readonly ApplicationWhatsAppReviewService _reviews;

    public ApplicationMessagingService(
        ECertDbContext db,
        ApplicationMessagingPolicy policy,
        IWhatsAppQueue queue,
        IStudentMessageSender sender,
        AuditLogService audit,
        ApplicationWhatsAppReviewService reviews)
    {
        _db = db;
        _policy = policy;
        _queue = queue;
        _sender = sender;
        _audit = audit;
        _reviews = reviews;
    }

    public async Task<ApplicationMessageSendResult> SendAsync(
        int applicationId,
        string? channel,
        string? body,
        string? templateKey,
        string actor,
        IReadOnlyCollection<int>? allowedCourseIds,
        CancellationToken ct = default,
        ApplicationWhatsAppCheck? staffCheck = null)
    {
        var application = await _db.Applications
            .Include(a => a.Student)
            .FirstOrDefaultAsync(a => a.ApplicationId == applicationId, ct);

        if (application is null)
        {
            await AuditRejectedAsync(applicationId, actor, channel, null, body,
                ApplicationMessageSendStatus.NotFound, "الطلب غير موجود.");
            return Result(ApplicationMessageSendStatus.NotFound, null, channel, null, body, "الطلب غير موجود.");
        }

        if (allowedCourseIds is { } allowed && !allowed.Contains(application.CourseId))
        {
            await AuditRejectedAsync(applicationId, actor, channel, null, body,
                ApplicationMessageSendStatus.Forbidden, "لا تملك صلاحية على دورة هذا الطلب.");
            return Result(ApplicationMessageSendStatus.Forbidden, null, channel, null, body, "لا تملك صلاحية على دورة هذا الطلب.");
        }

        var normalizedChannel = ApplicationMessageChannels.IsSupported(channel)
            ? ApplicationMessageChannels.Normalize(channel)
            : null;
        if (normalizedChannel is null)
        {
            await AuditRejectedAsync(applicationId, actor, channel, null, body,
                ApplicationMessageSendStatus.Invalid, "القناة غير مدعومة.");
            return Result(ApplicationMessageSendStatus.Invalid, null, channel, null, body, "القناة غير مدعومة؛ المتاح واتساب أو البريد الإلكتروني.");
        }

        var messageBody = ResolveBody(body, templateKey, application);
        if (messageBody is null)
        {
            await AuditRejectedAsync(applicationId, actor, normalizedChannel, null, body,
                ApplicationMessageSendStatus.Invalid, "نص الرسالة فارغ أو أطول من الحد.");
            return Result(ApplicationMessageSendStatus.Invalid, null, normalizedChannel, null, body,
                $"نص الرسالة مطلوب وألا يتجاوز {ApplicationMessagingRules.MaxBodyLength} حرفاً.");
        }

        var isWhatsApp = normalizedChannel == ApplicationMessageChannels.WhatsApp;
        var recipient = await _policy.ResolveVerifiedRecipientAsync(application, application.Student, normalizedChannel, ct);
        var staffAttested = false;
        if (isWhatsApp && staffCheck is not null)
        {
            var phone = ApplicationWhatsAppReviewService.PhoneFor(application);
            if (phone is null || !_reviews.MatchesManualTarget(application, actor, phone, staffCheck.Token))
                return Result(ApplicationMessageSendStatus.Invalid, null, normalizedChannel, null, messageBody,
                    "لم يعد الرقم مطابقًا للمعاينة. افتح الطلب مجددًا وراجع الرقم قبل الإرسال.");

            if (recipient is null)
            {
                if (!await _reviews.IsManualChannelEnabledAsync(application.StudentId, ct))
                    return Result(ApplicationMessageSendStatus.Invalid, null, normalizedChannel, null, messageBody,
                        "إرسال واتساب غير مسموح لهذا الطلب حاليًا.");
                if (!ApplicationWhatsAppReviewService.IsOrdinaryContent(messageBody))
                    return Result(ApplicationMessageSendStatus.Invalid, null, normalizedChannel, null, messageBody,
                        "لا ترسل رموز الدخول أو روابط استرجاع الحساب من هذا المسار.");
                recipient = new ApplicationMessageRecipient(normalizedChannel, phone,
                    StudentOtpService.Mask(phone, normalizedChannel),
                    application.SubmittedFullNameArabic ?? application.Student?.FullName ?? application.ApplicationNumber);
                staffAttested = true;
            }
        }
        if (recipient is null)
        {
            await AuditRejectedAsync(applicationId, actor, normalizedChannel, null, messageBody,
                ApplicationMessageSendStatus.Unverified, "وجهة القناة غير موثّقة.");
            return Result(ApplicationMessageSendStatus.Unverified, null, normalizedChannel, null, messageBody,
                "لا يمكن الإرسال قبل توثيق وجهة هذه القناة برمز تحقق.");
        }

        if (await IsThrottledAsync(applicationId, actor, ct))
        {
            await AuditRejectedAsync(applicationId, actor, normalizedChannel, recipient.Masked, messageBody,
                ApplicationMessageSendStatus.RateLimited, "تجاوز حد الإرسال.");
            return Result(ApplicationMessageSendStatus.RateLimited, null, normalizedChannel, recipient.Masked, messageBody,
                "تجاوزت الحد المسموح من الرسائل لهذا الطلب؛ انتظر دقيقة قبل المحاولة مجدداً.");
        }

        var message = new ApplicationMessage
        {
            ApplicationId = application.ApplicationId,
            StudentId = application.StudentId > 0 ? application.StudentId : null,
            Channel = normalizedChannel,
            Recipient = recipient.Destination,
            MaskedRecipient = recipient.Masked,
            Body = messageBody,
            TemplateKey = NormalizeTemplateKey(templateKey),
            Status = ApplicationMessageStatuses.Queued,
            CreatedBy = actor,
            CreatedAt = DateTime.Now
        };

        _db.ApplicationMessages.Add(message);
        await _db.SaveChangesAsync(ct);

        await DeliverAsync(message, application, recipient, actor, staffAttested ? "ConfirmApplicationWhatsAppManual" : "SendApplicationMessage", ct, staffAttested);
        return ToResult(message);
    }

    public async Task<ApplicationMessageSendResult> RetryAsync(
        int applicationId,
        int messageId,
        string actor,
        IReadOnlyCollection<int>? allowedCourseIds,
        CancellationToken ct = default)
    {
        var message = await _db.ApplicationMessages
            .Include(m => m.Application)!.ThenInclude(a => a!.Student)
            .Include(m => m.Notification)
            .FirstOrDefaultAsync(m => m.MessageId == messageId, ct);

        if (message?.Application is null || message.ApplicationId != applicationId)
        {
            await AuditRejectedAsync(applicationId, actor, null, null, null,
                ApplicationMessageSendStatus.NotFound, "الرسالة غير موجودة في هذا الطلب.");
            return Result(ApplicationMessageSendStatus.NotFound, messageId, null, null, null, "الرسالة غير موجودة في هذا الطلب.");
        }

        if (allowedCourseIds is { } allowed && !allowed.Contains(message.Application.CourseId))
        {
            await AuditRejectedAsync(applicationId, actor, message.Channel, message.MaskedRecipient, message.Body,
                ApplicationMessageSendStatus.Forbidden, "لا تملك صلاحية على دورة هذا الطلب.");
            return Result(ApplicationMessageSendStatus.Forbidden, messageId, message.Channel, message.MaskedRecipient,
                message.Body, "لا تملك صلاحية على دورة هذا الطلب.");
        }

        if (message.Status != ApplicationMessageStatuses.Failed)
        {
            await AuditRejectedAsync(applicationId, actor, message.Channel, message.MaskedRecipient, message.Body,
                ApplicationMessageSendStatus.Invalid, "الرسالة ليست فاشلة.");
            return Result(ApplicationMessageSendStatus.Invalid, messageId, message.Channel, message.MaskedRecipient,
                message.Body, "لا يمكن إعادة المحاولة إلا لرسالة فاشلة.");
        }

        if (message.Notification?.RelatedEntityType == ApplicationWhatsAppReviewService.ConfirmedManualEntity)
            return Result(ApplicationMessageSendStatus.Unverified, messageId, message.Channel, message.MaskedRecipient,
                message.Body, "يلزم إرسال جديد بعد مراجعة الرقم وتأكيده لهذه المحاولة.");

        var recipient = await _policy.ResolveVerifiedRecipientAsync(
            message.Application, message.Application.Student, message.Channel, ct);
        if (recipient is null || (message.Channel == ApplicationMessageChannels.WhatsApp &&
            recipient.Destination != message.Recipient))
        {
            await AuditRejectedAsync(applicationId, actor, message.Channel, message.MaskedRecipient, message.Body,
                ApplicationMessageSendStatus.Unverified, "وجهة القناة غير موثّقة.");
            return Result(ApplicationMessageSendStatus.Unverified, messageId, message.Channel, message.MaskedRecipient,
                message.Body, "لم تعد وجهة هذه القناة موثّقة؛ لا يمكن إعادة الإرسال.");
        }

        if (await IsThrottledAsync(applicationId, actor, ct))
        {
            await AuditRejectedAsync(applicationId, actor, message.Channel, recipient.Masked, message.Body,
                ApplicationMessageSendStatus.RateLimited, "تجاوز حد الإرسال.");
            return Result(ApplicationMessageSendStatus.RateLimited, messageId, message.Channel, recipient.Masked,
                message.Body, "تجاوزت الحد المسموح من الرسائل لهذا الطلب؛ انتظر دقيقة قبل المحاولة مجدداً.");
        }

        message.RetryCount++;
        message.Recipient = recipient.Destination;
        message.MaskedRecipient = recipient.Masked;
        message.Status = ApplicationMessageStatuses.Queued;
        message.ErrorMessage = null;
        message.UpdatedAt = DateTime.Now;

        await DeliverAsync(message, message.Application, recipient, actor, "RetryApplicationMessage", ct);
        return ToResult(message);
    }

    /// <summary>Refreshes queued rows from their delivery row, then returns the newest-first timeline.</summary>
    public async Task<IReadOnlyList<ApplicationMessageTimelineItem>> GetTimelineAsync(
        int applicationId, CancellationToken ct = default)
    {
        await RefreshDeliveryStatusesAsync(applicationId, ct);

        return await _db.ApplicationMessages.AsNoTracking()
            .Where(m => m.ApplicationId == applicationId)
            .OrderByDescending(m => m.CreatedAt)
            .ThenByDescending(m => m.MessageId)
            .Select(m => new ApplicationMessageTimelineItem(
                m.MessageId, m.CreatedAt, m.CreatedBy, m.Channel, m.MaskedRecipient,
                m.Status, m.Body, m.ErrorMessage, m.RetryCount,
                m.Status == ApplicationMessageStatuses.Failed &&
                (m.Notification == null || m.Notification.RelatedEntityType != ApplicationWhatsAppReviewService.ConfirmedManualEntity)))
            .ToListAsync(ct);
    }

    public async Task<ApplicationMessageTimelineItem?> GetMessageAsync(
        int applicationId, int messageId, CancellationToken ct = default)
    {
        await RefreshDeliveryStatusesAsync(applicationId, ct);

        return await _db.ApplicationMessages.AsNoTracking()
            .Where(m => m.ApplicationId == applicationId && m.MessageId == messageId)
            .Select(m => new ApplicationMessageTimelineItem(
                m.MessageId, m.CreatedAt, m.CreatedBy, m.Channel, m.MaskedRecipient,
                m.Status, m.Body, m.ErrorMessage, m.RetryCount,
                m.Status == ApplicationMessageStatuses.Failed &&
                (m.Notification == null || m.Notification.RelatedEntityType != ApplicationWhatsAppReviewService.ConfirmedManualEntity)))
            .FirstOrDefaultAsync(ct);
    }

    /// <summary>
    /// The guest status page reads only delivered employee messages. The guest branch should call this
    /// instead of exposing the employee timeline or any AppNotification row.
    /// </summary>
    public async Task<IReadOnlyList<ApplicationMessageTimelineItem>> GetGuestVisibleMessagesAsync(
        int applicationId, CancellationToken ct = default)
    {
        await RefreshDeliveryStatusesAsync(applicationId, ct);

        return await _db.ApplicationMessages.AsNoTracking()
            .Where(m => m.ApplicationId == applicationId && m.Status == ApplicationMessageStatuses.Sent)
            .OrderByDescending(m => m.CreatedAt)
            .Select(m => new ApplicationMessageTimelineItem(
                m.MessageId, m.CreatedAt, "إدارة المركز", m.Channel, m.MaskedRecipient,
                m.Status, m.Body, null, m.RetryCount, false))
            .ToListAsync(ct);
    }

    private async Task DeliverAsync(
        ApplicationMessage message,
        Application application,
        ApplicationMessageRecipient recipient,
        string actor,
        string auditAction,
        CancellationToken ct,
        bool staffAttested = false)
    {
        if (message.Channel == ApplicationMessageChannels.Email)
        {
            var subject = $"رسالة من إدارة المركز - {application.ApplicationNumber}";
            var delivery = await _sender.SendEmailTextAsync(recipient.Destination, subject, message.Body, ct);
            message.Status = delivery.Ok ? ApplicationMessageStatuses.Sent : ApplicationMessageStatuses.Failed;
            message.SentAt = delivery.Ok ? DateTime.Now : null;
            message.ErrorMessage = delivery.Ok ? null : delivery.Error ?? "تعذر إرسال البريد الآن.";
            message.UpdatedAt = DateTime.Now;
            await _db.SaveChangesAsync(ct);
        }
        else
        {
            var notification = await SyncWhatsAppRowAsync(message, recipient, ct);
            if (staffAttested)
            {
                notification.RelatedEntityType = ApplicationWhatsAppReviewService.ConfirmedManualEntity;
                notification.ShowInPortal = false;
            }
            await _db.SaveChangesAsync(ct);
            message.NotificationId = notification.NotificationId;
            message.UpdatedAt = DateTime.Now;
            await _db.SaveChangesAsync(ct);

            await _audit.LogAsync(actor, auditAction, ApplicationMessageEntity, message.MessageId, null,
                BuildAuditSummary(message, application));
            await _queue.EnqueueAsync(new WhatsAppMessageJob(
                notification.NotificationId, recipient.DisplayName, recipient.Destination, message.Body));
            return;
        }

        await _audit.LogAsync(actor, auditAction, ApplicationMessageEntity, message.MessageId, null,
            BuildAuditSummary(message, application));
    }

    private async Task<AppNotification> SyncWhatsAppRowAsync(
        ApplicationMessage message, ApplicationMessageRecipient recipient, CancellationToken ct)
    {
        var notification = message.NotificationId is { } id
            ? await _db.Notifications.FirstOrDefaultAsync(n => n.NotificationId == id, ct)
            : null;

        if (notification is null)
        {
            notification = new AppNotification
            {
                Recipient = recipient.DisplayName,
                StudentId = message.StudentId,
                PhoneNumber = recipient.Destination,
                NotificationType = "ApplicationMessage",
                Channel = ApplicationMessageChannels.WhatsApp,
                CreatedAt = DateTime.Now,
                RelatedEntityType = ApplicationMessageEntity,
                RelatedEntityId = message.MessageId
            };
            _db.Notifications.Add(notification);
        }

        notification.PhoneNumber = recipient.Destination;
        notification.Message = message.Body;
        notification.Status = ApplicationMessageStatuses.Queued;
        notification.ErrorMessage = null;
        notification.SentAt = null;
        return notification;
    }

    /// <summary>Reconciles queued message statuses without reading their full history.</summary>
    public async Task RefreshDeliveryStatusesAsync(int applicationId, CancellationToken ct = default)
    {
        var queued = await _db.ApplicationMessages
            .Where(m => m.ApplicationId == applicationId && m.Status == ApplicationMessageStatuses.Queued)
            .ToListAsync(ct);
        if (queued.Count == 0) return;

        var notificationIds = queued
            .Where(m => m.NotificationId is not null)
            .Select(m => m.NotificationId!.Value)
            .ToList();
        var rows = notificationIds.Count == 0
            ? new Dictionary<int, AppNotification>()
            : await _db.Notifications.AsNoTracking()
                .Where(n => notificationIds.Contains(n.NotificationId))
                .ToDictionaryAsync(n => n.NotificationId, ct);

        var changed = false;
        foreach (var message in queued)
        {
            if (message.NotificationId is not { } notificationId)
            {
                // A row queued without a delivery row cannot progress; surface it instead of hanging.
                message.Status = ApplicationMessageStatuses.Failed;
                message.ErrorMessage = "لم يُنشأ صف تسليم لهذه الرسالة.";
                message.UpdatedAt = DateTime.Now;
                changed = true;
                continue;
            }

            if (!rows.TryGetValue(notificationId, out var row)) continue;
            if (row.Status is not (ApplicationMessageStatuses.Sent or ApplicationMessageStatuses.Failed or NotificationRoutingService.StoppedStatus)) continue;

            message.Status = row.Status == NotificationRoutingService.StoppedStatus ? ApplicationMessageStatuses.Failed : row.Status;
            message.ErrorMessage = row.ErrorMessage;
            message.SentAt = row.SentAt;
            message.UpdatedAt = DateTime.Now;
            changed = true;
        }

        if (changed) await _db.SaveChangesAsync(ct);
    }

    private async Task<bool> IsThrottledAsync(int applicationId, string actor, CancellationToken ct)
    {
        var since = DateTime.Now.AddMinutes(-1);
        var count = await _db.ApplicationMessages.AsNoTracking()
            .CountAsync(m => m.ApplicationId == applicationId &&
                             m.CreatedBy == actor &&
                             m.CreatedAt >= since, ct);
        return count >= ApplicationMessagingRules.MaxMessagesPerMinutePerActor;
    }

    private static string? ResolveBody(string? body, string? templateKey, Application application)
    {
        var text = string.IsNullOrWhiteSpace(body)
            ? ApplicationMessageTemplates.Render(templateKey, application)
            : body.Trim();

        if (string.IsNullOrWhiteSpace(text)) return null;
        if (text.Length > ApplicationMessagingRules.MaxBodyLength) return null;
        return text;
    }

    private static string? NormalizeTemplateKey(string? templateKey) =>
        ApplicationMessageTemplates.Find(templateKey)?.Key;

    private static ApplicationMessageSendResult Result(
        ApplicationMessageSendStatus status,
        int? messageId,
        string? channel,
        string? maskedRecipient,
        string? body,
        string? error) =>
        new(status, messageId,
            ApplicationMessageChannels.IsSupported(channel)
                ? ApplicationMessageChannels.Normalize(channel)
                : channel ?? string.Empty,
            maskedRecipient ?? string.Empty, body ?? string.Empty, error);

    private static ApplicationMessageSendResult ToResult(ApplicationMessage message) =>
        new(message.Status switch
            {
                ApplicationMessageStatuses.Sent => ApplicationMessageSendStatus.Sent,
                ApplicationMessageStatuses.Queued => ApplicationMessageSendStatus.Queued,
                ApplicationMessageStatuses.NotConfigured => ApplicationMessageSendStatus.NotConfigured,
                _ => ApplicationMessageSendStatus.Failed
            },
            message.MessageId, message.Channel, message.MaskedRecipient, message.Body, message.ErrorMessage);

    private async Task AuditRejectedAsync(
        int applicationId, string actor, string? channel, string? maskedRecipient,
        string? body, ApplicationMessageSendStatus status, string reason)
    {
        var summary = $"channel {channel ?? "-"}; status {status}; recipient {maskedRecipient ?? "-"}; " +
                      $"bodySha256 {HashBody(body)}; reason {reason}";
        await _audit.LogAsync(actor, "ApplicationMessageRejected", "Application", applicationId, null, summary);
    }

    private static string BuildAuditSummary(ApplicationMessage message, Application application) =>
        $"Application {application.ApplicationNumber}; channel {message.Channel}; " +
        $"recipient {message.MaskedRecipient}; status {message.Status}; " +
        $"bodySha256 {HashBody(message.Body)}";

    private static string HashBody(string? body) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body ?? string.Empty))).ToLowerInvariant();
}
