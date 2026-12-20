using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ECert.Data;
using ECert.Models;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

public sealed record ApplicationWhatsAppCheck(string Token);
public sealed record ApplicationWhatsAppTarget(string Phone, string Token);
public sealed record ApplicationWhatsAppReviewRow(int Id, string Event, string Phone, string Body,
    string Status, DateTime CreatedAt, string? Token, string? Error);

/// <summary>One-message staff proof, deliberately separate from account/contact verification.</summary>
public sealed class ApplicationWhatsAppReviewService(
    ECertDbContext db, ApplicationMessagingPolicy policy, NotificationService notifications,
    NotificationRoutingService routing, INotificationInboxService inbox, IWhatsAppQueue queue,
    AuditLogService audit, IDataProtectionProvider protection)
{
    public const string Pending = "AwaitingStaffConfirmation";
    public const string Cancelled = "CancelledByStaff";
    public const string Sending = "Sending";
    public const string EventEntity = "ApplicationWhatsAppEvent";
    public const string ConfirmedEventEntity = "ApplicationWhatsAppConfirmed";
    public const string ConfirmedManualEntity = "ApplicationWhatsAppManual";
    private const string WhatsApp = NotificationChannels.WhatsApp;
    private static readonly TimeSpan EventLifetime = TimeSpan.FromHours(24);
    private readonly ITimeLimitedDataProtector _protector = protection
        .CreateProtector("ECert.ApplicationWhatsAppReview.v1").ToTimeLimitedDataProtector();

    public static bool IsScopedEvent(string type) => type is
        NotificationTypes.ApplicationSubmitted or NotificationTypes.ApplicationApproved or
        NotificationTypes.ApplicationRejected or NotificationTypes.ApplicationCancelled or
        NotificationTypes.EnrollmentTransferred or NotificationTypes.EnrollmentActivated or
        NotificationRoutingService.GuestApplicationSubmitted;

    public static bool IsManagedRow(AppNotification row) => row.RelatedEntityType is
        EventEntity or ConfirmedEventEntity or ConfirmedManualEntity;

    public static bool IsCheckMethod(string? method) => method is "known-channel" or "in-person";

    private static readonly Regex LtrIdentifiers = new(
        @"((?<![\p{L}\p{N}])(?:[A-Za-z]+[-/])?[0-9]+(?:[-:/.][0-9]+)+(?: [0-9]+:[0-9]+)?)",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    public static string[] DisplayParts(string text) => LtrIdentifiers.Split(text);

    // Authentication/guest-access flows never use this service. Also reject recognizable
    // access/recovery links and credential-bearing text in content submitted for an exception.
    internal static bool IsOrdinaryContent(string body) => !Regex.IsMatch(body,
        @"(?:reset[-_/]?password|recover[-_/]?account|/guest(?:application)?/(?:manage|access)|[?&](?:token|code|key|otp|password)=|(?:كلمة المرور|رمز (?:التحقق|الدخول)|password|verification code)\s*[:：])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    public static string? PhoneFor(Application app) => app.Student?.MergedIntoStudentId is not null ? null :
        PhoneNumbers.Normalize(app.SubmittedPhone) ?? PhoneNumbers.Normalize(app.Student?.Phone);

    private static string? StaffReviewPhone(Application app)
    {
        var phone = PhoneFor(app);
        var linkedPhone = PhoneNumbers.Normalize(app.Student?.Phone);
        return linkedPhone is not null && linkedPhone != phone ? null : phone;
    }

    public Task<bool> IsManualChannelEnabledAsync(int? studentId, CancellationToken ct) =>
        ChannelEnabledAsync(studentId, "ApplicationMessage", ct);

    public ApplicationWhatsAppTarget? ManualTarget(Application app, string actor)
    {
        var phone = StaffReviewPhone(app);
        return phone is null ? null : new(phone, Protect(new("manual", app.ApplicationId, 0,
            actor, app.StudentId, phone, null)));
    }

    public bool MatchesManualTarget(Application app, string actor, string phone, string token) =>
        phone == StaffReviewPhone(app) &&
        Unprotect(token) == new Ticket("manual", app.ApplicationId, 0, actor, app.StudentId, phone, null);

    public async Task QueueEventAsync(Application app, string eventType, string body,
        string relatedEntity, int relatedId, CancellationToken ct = default)
    {
        string? phone = StaffReviewPhone(app);
        if (phone is null || !IsScopedEvent(eventType) ||
            !await ChannelEnabledAsync(app.StudentId, eventType, ct)) return;

        var display = app.Student?.FullName ?? app.SubmittedFullNameArabic ?? app.ApplicationNumber;
        var rendered = await notifications.RenderEventAsync(display, body, eventType, WhatsApp,
            relatedEntity, relatedId, app.Student, ct);
        var text = notifications.WithPortalLink(eventType, rendered.Body);
        var alreadyExists = await Rows(app.ApplicationId).AnyAsync(n => n.NotificationType == eventType &&
            n.Message == text && n.PhoneNumber == phone && n.StudentId == app.StudentId, ct);
        if (alreadyExists) return;

        if (!IsOrdinaryContent(text)) return;

        var row = new AppNotification
        {
            NotificationType = eventType, Channel = WhatsApp, RelatedEntityType = EventEntity,
            RelatedEntityId = app.ApplicationId, ShowInPortal = false, StudentId = app.StudentId,
            Recipient = display, PhoneNumber = phone, Message = text, CreatedAt = DateTime.Now,
            Status = Pending
        };
        db.Notifications.Add(row);
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<ApplicationWhatsAppReviewRow>> ReviewsAsync(Application app, string actor,
        CancellationToken ct = default)
    {
        var rows = await Rows(app.ApplicationId).OrderByDescending(x => x.NotificationId).Take(25).ToListAsync(ct);
        var latest = rows.GroupBy(r => r.NotificationType).ToDictionary(g => g.Key, g => g.First().NotificationId);
        return rows.Select(row =>
        {
            var needsReview = row.Status is Pending or ApplicationMessageStatuses.Failed;
            var actionable = needsReview && latest[row.NotificationType] == row.NotificationId &&
                IsCurrent(row, app) && IsOrdinaryContent(row.Message);
            return new ApplicationWhatsAppReviewRow(row.NotificationId,
                NotificationRoutingService.Find(row.NotificationType)?.Name ?? "إشعار الطلب",
                actionable ? row.PhoneNumber! : StudentOtpService.Mask(row.PhoneNumber ?? "", WhatsApp),
                actionable ? row.Message : "", needsReview && !actionable ? "ReviewExpired" : row.Status,
                row.CreatedAt, actionable ? Protect(ReviewTicket(app, row, actor)) : null, row.ErrorMessage);
        }).ToList();
    }

    public async Task<bool> DecideAsync(Application app, int id, string actor, string token,
        bool send, bool attested, string? method, CancellationToken ct = default)
    {
        var row = await Rows(app.ApplicationId).FirstOrDefaultAsync(r => r.NotificationId == id, ct);
        if (row is null || row.Status is not (Pending or ApplicationMessageStatuses.Failed) ||
            Unprotect(token) != ReviewTicket(app, row, actor)) return false;
        if (send && (!attested || !IsCheckMethod(method) || !IsOrdinaryContent(row.Message) ||
            !IsCurrent(row, app) || !await IsLatestAsync(row, ct) ||
            !await ChannelEnabledAsync(app.StudentId, row.NotificationType, ct))) return false;

        var date = DateTime.Now.AddMinutes(-1);
        if (send && await db.AuditLogs.CountAsync(a => a.UserName == actor && a.Timestamp >= date &&
                a.Action == "ConfirmApplicationWhatsAppEvent", ct) >= ApplicationMessagingRules.MaxMessagesPerMinutePerActor)
            return false;

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var updated = await db.Notifications.Where(n => n.NotificationId == id && n.Status == row.Status &&
                n.Message == row.Message && n.PhoneNumber == row.PhoneNumber && n.RelatedEntityId == app.ApplicationId &&
                n.RetryCount == row.RetryCount)
            .ExecuteUpdateAsync(set => set
                .SetProperty(n => n.Status, send ? ApplicationMessageStatuses.Queued : Cancelled)
                .SetProperty(n => n.RelatedEntityType, send ? ConfirmedEventEntity : row.RelatedEntityType)
                .SetProperty(n => n.ErrorMessage, (string?)null)
                .SetProperty(n => n.RetryCount, n => send ? n.RetryCount + 1 : n.RetryCount), ct);
        if (updated != 1) return false;
        await audit.LogAsync(actor, send ? "ConfirmApplicationWhatsAppEvent" : "CancelApplicationWhatsAppEvent",
            EventEntity, id, row.Status,
            $"Application {app.ApplicationId}; event {row.NotificationType}; destination {StudentOtpService.Mask(row.PhoneNumber!, WhatsApp)}; check {method ?? "-"}");
        await transaction.CommitAsync(ct);
        if (send) await EnqueueAsync(row, ct);
        return true;
    }

    /// <summary>Fresh read at the provider boundary, including queue jobs added by a stale or generic path.</summary>
    public async Task<bool> IsDeliveryCurrentAsync(AppNotification row, WhatsAppMessageJob job, CancellationToken ct)
    {
        if (row.Status != ApplicationMessageStatuses.Queued || row.PhoneNumber != job.PhoneNumber ||
            row.Message != job.Message || row.RelatedEntityId is not int relatedId) return false;
        if (row.RelatedEntityType is ConfirmedManualEntity or "ApplicationMessage")
        {
            var message = await db.ApplicationMessages.AsNoTracking()
                .Include(m => m.Application)!.ThenInclude(a => a!.Student)
                .SingleOrDefaultAsync(m => m.MessageId == relatedId && m.NotificationId == row.NotificationId, ct);
            if (message?.Application is not { } target || PhoneFor(target) != job.PhoneNumber ||
                message.Recipient != job.PhoneNumber || message.Body != job.Message) return false;
            return row.RelatedEntityType == ConfirmedManualEntity
                ? target.StudentId == row.StudentId && StaffReviewPhone(target) == job.PhoneNumber &&
                    IsOrdinaryContent(job.Message) && await IsManualChannelEnabledAsync(target.StudentId, ct)
                : await policy.IsVerifiedAsync(target.ApplicationId, target.Student, WhatsApp, message.Recipient, ct);
        }

        var app = await db.Applications.AsNoTracking().Include(a => a.Student)
            .SingleOrDefaultAsync(a => a.ApplicationId == relatedId, ct);
        if (app is null || !IsCurrent(row, app) || !await IsLatestAsync(row, ct) ||
            !await ChannelEnabledAsync(app.StudentId, row.NotificationType, ct)) return false;
        return row.RelatedEntityType == ConfirmedEventEntity
            ? IsOrdinaryContent(row.Message)
            : await policy.IsVerifiedAsync(app.ApplicationId, app.Student, WhatsApp, job.PhoneNumber!, ct);
    }

    public async Task<bool> IsLegacyEventDestinationCurrentAsync(AppNotification row, WhatsAppMessageJob job,
        CancellationToken ct)
    {
        if (!IsScopedEvent(row.NotificationType) || row.RelatedEntityId is not int id) return true;
        var apps = db.Applications.IgnoreQueryFilters().AsNoTracking().Include(a => a.Student);
        var app = row.RelatedEntityType switch
        {
            "Application" => await apps.FirstOrDefaultAsync(a => a.ApplicationId == id, ct),
            "Enrollment" => await apps.FirstOrDefaultAsync(a => a.EnrollmentId == id, ct),
            _ => null
        };
        if (app is null) return row.RelatedEntityType != "Application";
        var phone = PhoneFor(app);
        return app.DeletedAt is null && phone is not null && phone == PhoneNumbers.Normalize(job.PhoneNumber) &&
            row.StudentId == app.StudentId && row.Status == ApplicationMessageStatuses.Queued &&
            row.PhoneNumber == job.PhoneNumber && row.Message == job.Message &&
            await ChannelEnabledAsync(app.StudentId, row.NotificationType, ct) &&
            await policy.IsVerifiedAsync(app.ApplicationId, app.Student, WhatsApp, phone, ct);
    }

    private static bool IsCurrent(AppNotification row, Application app) =>
        row.PhoneNumber is not null && row.PhoneNumber == StaffReviewPhone(app) && row.StudentId == app.StudentId &&
        row.CreatedAt >= DateTime.Now - EventLifetime && (row.NotificationType switch
        {
            NotificationTypes.ApplicationSubmitted or NotificationRoutingService.GuestApplicationSubmitted =>
                app.Stage is ApplicationStages.UnderReview or ApplicationStages.Waitlisted or ApplicationStages.CorrectionRequested,
            NotificationTypes.ApplicationApproved => app.Stage == ApplicationStages.Approved && app.SeatHeldUntil > DateTime.Now,
            NotificationTypes.ApplicationRejected => app.Stage == ApplicationStages.Rejected,
            NotificationTypes.ApplicationCancelled => app.Stage == ApplicationStages.Cancelled,
            NotificationTypes.EnrollmentActivated => app.Stage == ApplicationStages.Enrolled,
            NotificationTypes.EnrollmentTransferred => app.Stage is ApplicationStages.Approved or ApplicationStages.Enrolled,
            _ => false
        });

    private IQueryable<AppNotification> Rows(int applicationId) => db.Notifications.AsNoTracking().Where(n =>
        n.RelatedEntityId == applicationId && (n.RelatedEntityType == EventEntity || n.RelatedEntityType == ConfirmedEventEntity));

    private async Task<bool> IsLatestAsync(AppNotification row, CancellationToken ct) =>
        !await Rows(row.RelatedEntityId!.Value).AnyAsync(n => n.NotificationType == row.NotificationType &&
            n.NotificationId > row.NotificationId, ct);

    private async Task<bool> ChannelEnabledAsync(int? studentId, string type, CancellationToken ct) =>
        await routing.IsEnabledAsync(type, WhatsApp, ct) &&
        (studentId is not int id || await inbox.IsChannelEnabledAsync(id, type, WhatsApp, ct));

    private ValueTask EnqueueAsync(AppNotification row, CancellationToken ct) => queue.EnqueueAsync(
        new WhatsAppMessageJob(row.NotificationId, row.Recipient, row.PhoneNumber, row.Message), ct);

    private sealed record Ticket(string Kind, int ApplicationId, int MessageId, string Actor,
        int? StudentId, string Phone, string? Body, string? State = null, int Revision = 0);

    private static Ticket ReviewTicket(Application app, AppNotification row, string actor) =>
        new("event", app.ApplicationId, row.NotificationId, actor, row.StudentId, row.PhoneNumber!,
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(row.Message))), row.Status, row.RetryCount);

    private string Protect(Ticket ticket) => _protector.Protect(JsonSerializer.Serialize(ticket), TimeSpan.FromMinutes(30));

    private Ticket? Unprotect(string? token)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 100_000) return null;
        try { return JsonSerializer.Deserialize<Ticket>(_protector.Unprotect(token)); }
        catch (CryptographicException) { return null; }
        catch (JsonException) { return null; }
    }
}
