using ECert.Data;
using ECert.Models;
using ECert.Models.ViewModels;
using ECert.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ECert.Controllers;

/// <summary>
/// Notification workspace: reusable templates, rendered previews and the external delivery log.
/// Reads need view-notifications; every write needs manage-notifications. The in-app inbox and the
/// student preference matrix live in the portal.
/// </summary>
[Authorize]
public class NotificationsAdminController : Controller
{
    private const int DeliveryPageSize = 50;
    private const string DefaultLanguage = NotificationRoutingService.TemplateLanguage;

    private readonly ECertDbContext _db;
    private readonly NotificationService _notifications;
    private readonly INotificationInboxService _inbox;
    private readonly AuditLogService _audit;
    private readonly NotificationRoutingService _routing;
    private readonly AutomaticNotificationChannelCatalog _channels;

    public NotificationsAdminController(
        ECertDbContext db, NotificationService notifications, INotificationInboxService inbox,
        AuditLogService audit, NotificationRoutingService routing, AutomaticNotificationChannelCatalog channels)
    {
        _db = db;
        _notifications = notifications;
        _inbox = inbox;
        _audit = audit;
        _routing = routing;
        _channels = channels;
    }

    private bool CanView => User.HasAnyPermission(
        AdminPermissions.ManageNotifications, AdminPermissions.ViewNotifications);

    private bool CanManage => User.HasPermission(AdminPermissions.ManageNotifications);

    public async Task<IActionResult> Index(CancellationToken ct)
    {
        if (!CanView) return Forbid();

        ViewData["Title"] = "الإشعارات";
        ViewData["PageIcon"] = "bi-bell";
        ViewData["PageDesc"] = "قوالب الإشعارات وقنوات التسليم وسجل الإرسال";

        var model = new NotificationAdminIndexViewModel
        {
            TemplateCount = await _db.NotificationTemplates.CountAsync(ct),
            ActiveTemplateCount = await _db.NotificationTemplates.CountAsync(t => t.IsActive, ct),
            FailedDeliveryCount = await _db.Notifications.CountAsync(n => n.Status == "Failed", ct),
            QueuedDeliveryCount = await _db.Notifications.CountAsync(n => n.Status == "Queued", ct),
            InAppNotificationCount = await _db.InAppNotifications.CountAsync(n => n.ShowInPortal, ct)
        };

        return View(model);
    }

    private bool IsAutomaticPanelRequest => Request.Headers["X-Notification-Panel"] == "1";

    [HttpGet]
    public async Task<IActionResult> Automatic(CancellationToken ct)
    {
        if (!CanView) return Forbid();

        var rules = await _db.NotificationRoutingRules.AsNoTracking().ToListAsync(ct);
        var keys = NotificationRoutingService.Events.Select(e => e.Key).ToList();
        var templates = await _db.NotificationTemplates.AsNoTracking()
            .Where(t => keys.Contains(t.Key) && t.Language == DefaultLanguage &&
                (t.IsActive || t.Channel == NotificationRoutingService.SharedTemplateChannel)).ToListAsync(ct);
        var readiness = await _channels.GetReadinessAsync(ct);
        var rows = new List<AutomaticNotificationEventRow>();
        foreach (var item in NotificationRoutingService.Events)
        {
            var defaultEnabled = await _routing.DefaultEnabledAsync(item.Key, ct);
            rows.Add(new AutomaticNotificationEventRow(item.Key, item.Name, item.Group,
                NotificationRoutingService.SelectSharedTemplate(item, templates) is not null,
                _routing.Channels(item).Select(channel => new AutomaticChannelRow(channel.Key, channel.Label, channel.Icon,
                    rules.FirstOrDefault(r => r.EventKey == item.Key && r.Channel == channel.Key)?.IsEnabled ??
                        (defaultEnabled && channel.EnabledByDefault), readiness[channel.Key])).ToArray()));
        }
        return View(new AutomaticNotificationViewModel { CanManage = CanManage, Events = rows });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SetAutomaticChannel(string? eventKey, string? channel, bool? enabled, CancellationToken ct)
    {
        if (!CanManage) return Forbid();
        var item = NotificationRoutingService.Find(eventKey);
        var canonical = _routing.CanonicalChannel(item, channel);
        if (item is null || canonical is null || enabled is null || !ModelState.IsValid) return BadRequest();

        var previous = await _routing.IsEnabledAsync(item.Key, canonical, ct);
        await _routing.SetEnabledAsync(item, canonical, enabled.Value, ct);
        if (previous != enabled.Value)
            await _audit.LogAsync(User.Identity?.Name ?? "", "Update", "AutomaticNotificationChannel",
                null, $"{item.Key}/{canonical}: {previous}", $"{item.Key}/{canonical}: {enabled.Value}");
        if (IsAutomaticPanelRequest) return Json(new { enabled = enabled.Value });
        TempData["Success"] = enabled.Value ? "تم تفعيل القناة لهذا الحدث." : "تم إيقاف القناة لهذا الحدث.";
        return RedirectToAction(nameof(Automatic), null, null, $"event-{item.Key}");
    }

    [HttpGet]
    public async Task<IActionResult> AutomaticTemplate(string? eventKey, CancellationToken ct)
    {
        if (!CanView) return Forbid();
        var item = NotificationRoutingService.Find(eventKey);
        if (item is null) return NotFound();
        var existing = await _routing.GetSharedTemplateAsync(item, ct);
        var model = new AutomaticNotificationTemplateViewModel();
        FillAutomaticTemplate(model, item, existing);
        if (existing is not null)
        {
            model.Subject = existing.Subject;
            model.Body = existing.Body;
        }
        return IsAutomaticPanelRequest ? PartialView("_AutomaticTemplateForm", model) : View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AutomaticTemplate(
        [Bind("EventKey,Subject,Body")] AutomaticNotificationTemplateViewModel model, CancellationToken ct)
    {
        if (!CanManage) return Forbid();
        var item = NotificationRoutingService.Find(model.EventKey);
        if (item is null) return NotFound();
        var existing = await _routing.GetSharedTemplateAsync(item, ct);
        if (!ModelState.IsValid)
        {
            FillAutomaticTemplate(model, item, existing);
            if (IsAutomaticPanelRequest)
            {
                Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
                return PartialView("_AutomaticTemplateForm", model);
            }
            return View(model);
        }

        var subject = string.IsNullOrWhiteSpace(model.Subject) ? null : model.Subject.Trim();
        await _routing.SaveSharedTemplateAsync(item.Key, subject, model.Body.Trim(), true, ct);
        await _audit.LogAsync(User.Identity?.Name ?? "", "Update", "NotificationTemplate", null,
            null, $"{item.Key}/{NotificationRoutingService.SharedTemplateChannel}/{DefaultLanguage}");
        const string message = "تم حفظ القالب المشترك دون إرسال أي إشعار.";
        if (IsAutomaticPanelRequest) return Json(new { message, customized = true });
        TempData["Success"] = message;
        return RedirectToAction(nameof(AutomaticTemplate), new { eventKey = item.Key });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ResetAutomaticTemplate(string? eventKey, CancellationToken ct)
    {
        if (!CanManage) return Forbid();
        var item = NotificationRoutingService.Find(eventKey);
        if (item is null) return NotFound();
        await _routing.SaveSharedTemplateAsync(item.Key, null, "{{message}}", false, ct);
        await _audit.LogAsync(User.Identity?.Name ?? "", "Reset", "NotificationTemplate", null,
            null, $"{item.Key}/{NotificationRoutingService.SharedTemplateChannel}/{DefaultLanguage}");
        const string message = "عاد هذا الحدث إلى النص الافتراضي لكل قنواته.";
        if (IsAutomaticPanelRequest) return Json(new { message, customized = false });
        TempData["Success"] = message;
        return RedirectToAction(nameof(AutomaticTemplate), new { eventKey = item.Key });
    }

    private void FillAutomaticTemplate(AutomaticNotificationTemplateViewModel model,
        AutomaticNotificationEvent item, NotificationTemplate? existing)
    {
        model.EventKey = item.Key;
        model.EventName = item.Name;
        model.Channels = _routing.Channels(item).Select(channel => channel.Label).ToArray();
        model.SupportsSubject = _routing.Channels(item).Any(channel => channel.UsesSubject);
        model.DefaultSubject = NotificationTypes.Title(item.Key);
        model.CanManage = CanManage;
        model.HasOverride = existing is not null;
        model.FromLegacy = existing is not null && existing.Channel != NotificationRoutingService.SharedTemplateChannel;
    }

    private static bool IsManagedArabic(string? key, string? language) =>
        string.Equals(language, DefaultLanguage, StringComparison.OrdinalIgnoreCase) &&
        NotificationRoutingService.Find(key) is not null;

    [HttpGet]
    public async Task<IActionResult> Analytics(CancellationToken ct)
    {
        if (!CanView) return Forbid();

        ViewData["Title"] = "تحليلات الإشعارات";
        ViewData["PageIcon"] = "bi-graph-up-arrow";
        ViewData["PageDesc"] = "معدل قراءة صندوق الوارد ونتائج التسليم حسب القناة وأكثر الأنواع";

        return View(await _inbox.GetEngagementAsync(ct));
    }

    public async Task<IActionResult> Templates(
        string? key, string? channel, string? language, bool? active, CancellationToken ct)
    {
        if (!CanView) return Forbid();

        ViewData["Title"] = "قوالب الإشعارات";
        ViewData["PageIcon"] = "bi-file-earmark-text";
        ViewData["PageDesc"] = "قوالب الرسائل لكل نوع وقناة ولغة";

        var managedKeys = NotificationRoutingService.Events.Select(item => item.Key).ToList();
        var query = _db.NotificationTemplates.AsNoTracking().Where(t =>
            t.Channel != NotificationRoutingService.SharedTemplateChannel &&
            !(t.Language == DefaultLanguage && managedKeys.Contains(t.Key)));
        if (!string.IsNullOrWhiteSpace(key))
        {
            var value = key.Trim();
            query = query.Where(t => t.Key.Contains(value));
        }
        if (!string.IsNullOrWhiteSpace(channel))
        {
            var value = channel.Trim();
            query = query.Where(t => t.Channel == value);
        }
        if (!string.IsNullOrWhiteSpace(language))
        {
            var value = language.Trim();
            query = query.Where(t => t.Language == value);
        }
        if (active.HasValue)
            query = query.Where(t => t.IsActive == active.Value);

        var templates = await query
            .OrderBy(t => t.Key)
            .ThenBy(t => t.Channel)
            .ThenBy(t => t.Language)
            .ToListAsync(ct);

        return View(new NotificationTemplateListViewModel
        {
            Key = key,
            Channel = channel,
            Language = language,
            IsActive = active,
            Templates = templates
        });
    }

    [HttpGet]
    public IActionResult CreateTemplate()
    {
        if (!CanManage) return Forbid();

        ViewData["Title"] = "قالب إشعار جديد";
        ViewData["PageIcon"] = "bi-plus-circle";
        ViewData["PageDesc"] = "أنشئ قالباً قابلاً لإعادة الاستخدام مع متغيرات";
        return View("TemplateEdit", new NotificationTemplate
        {
            Channel = NotificationChannels.WhatsApp,
            Language = DefaultLanguage,
            IsActive = true
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateTemplate(
        [Bind("Key,Channel,Subject,Body,Language,IsActive")] NotificationTemplate model,
        CancellationToken ct)
    {
        if (!CanManage) return Forbid();

        NormalizeTemplate(model);
        if (IsManagedArabic(model.Key, model.Language))
            return RedirectToAction(nameof(AutomaticTemplate), new { eventKey = model.Key });
        await ValidateTemplateAsync(model, null, ct);
        if (!ModelState.IsValid) return TemplateEditView(model, "قالب إشعار جديد");

        model.CreatedAt = DateTime.Now;
        model.UpdatedAt = null;
        _db.NotificationTemplates.Add(model);
        await _db.SaveChangesAsync(ct);

        await _audit.LogAsync(User.Identity?.Name ?? "", "Create", "NotificationTemplate",
            model.Id, null, $"{model.Key}/{model.Channel}/{model.Language}");
        TempData["Success"] = "تم إنشاء قالب الإشعار.";
        return RedirectToAction(nameof(Templates));
    }

    [HttpGet]
    public async Task<IActionResult> EditTemplate(int id, CancellationToken ct)
    {
        if (!CanManage) return Forbid();

        var template = await _db.NotificationTemplates.FindAsync([id], ct);
        if (template is null) return NotFound();
        if (IsManagedArabic(template.Key, template.Language))
            return RedirectToAction(nameof(AutomaticTemplate), new { eventKey = template.Key });

        return TemplateEditView(template, "تعديل قالب إشعار");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> EditTemplate(
        int id, [Bind("Key,Channel,Subject,Body,Language,IsActive")] NotificationTemplate model,
        CancellationToken ct)
    {
        if (!CanManage) return Forbid();

        var existing = await _db.NotificationTemplates.FindAsync([id], ct);
        if (existing is null) return NotFound();
        if (IsManagedArabic(existing.Key, existing.Language))
            return RedirectToAction(nameof(AutomaticTemplate), new { eventKey = existing.Key });

        NormalizeTemplate(model);
        if (IsManagedArabic(model.Key, model.Language))
            return RedirectToAction(nameof(AutomaticTemplate), new { eventKey = model.Key });
        await ValidateTemplateAsync(model, id, ct);
        if (!ModelState.IsValid)
        {
            model.Id = id;
            return TemplateEditView(model, "تعديل قالب إشعار");
        }

        existing.Key = model.Key;
        existing.Channel = model.Channel;
        existing.Subject = model.Subject;
        existing.Body = model.Body;
        existing.Language = model.Language;
        existing.IsActive = model.IsActive;
        existing.UpdatedAt = DateTime.Now;

        await _db.SaveChangesAsync(ct);
        await _audit.LogAsync(User.Identity?.Name ?? "", "Update", "NotificationTemplate",
            id, null, $"{existing.Key}/{existing.Channel}/{existing.Language}");
        TempData["Success"] = "تم تحديث قالب الإشعار.";
        return RedirectToAction(nameof(Templates));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteTemplate(int id, CancellationToken ct)
    {
        if (!CanManage) return Forbid();

        var template = await _db.NotificationTemplates.FindAsync([id], ct);
        if (template is null) return NotFound();
        if (IsManagedArabic(template.Key, template.Language))
            return RedirectToAction(nameof(AutomaticTemplate), new { eventKey = template.Key });

        _db.NotificationTemplates.Remove(template);
        await _db.SaveChangesAsync(ct);
        await _audit.LogAsync(User.Identity?.Name ?? "", "Delete", "NotificationTemplate",
            id, $"{template.Key}/{template.Channel}/{template.Language}", null);
        TempData["Success"] = "تم حذف قالب الإشعار.";
        return RedirectToAction(nameof(Templates));
    }

    [HttpGet]
    public async Task<IActionResult> PreviewTemplate(
        int id, string? studentName, string? message, string? entityType, int? entityId,
        CancellationToken ct)
    {
        if (!CanView) return Forbid();

        var template = await _db.NotificationTemplates.AsNoTracking()
            .FirstOrDefaultAsync(t => t.Id == id, ct);
        if (template is null) return NotFound();

        var sampleName = string.IsNullOrWhiteSpace(studentName) ? "أحمد محمد" : studentName.Trim();
        var sampleMessage = string.IsNullOrWhiteSpace(message)
            ? "تم قبول طلبك في الدورة وسنبلغك بموعد البدء."
            : message.Trim();

        var variables = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["name"] = sampleName,
            ["recipient"] = sampleName,
            ["studentName"] = sampleName,
            ["studentNumber"] = "STU-2026-00001",
            ["message"] = sampleMessage,
            ["type"] = template.Key,
            ["channel"] = template.Channel,
            ["entityType"] = entityType,
            ["entityId"] = entityId?.ToString(),
            ["date"] = DateTime.Now.ToString("dd/MM/yyyy"),
            ["portalUrl"] = "/portal/login",
            ["الاسم"] = sampleName,
            ["الرسالة"] = sampleMessage,
            ["الرقم"] = "STU-2026-00001"
        };

        ViewData["Title"] = "معاينة القالب";
        ViewData["PageIcon"] = "bi-eye";
        ViewData["PageDesc"] = "معاينة فورية بمتغيرات تجريبية";

        return View(new NotificationTemplatePreviewViewModel
        {
            Template = template,
            RenderedSubject = NotificationTemplateRenderer.Render(template.Subject, variables),
            RenderedBody = NotificationTemplateRenderer.Render(template.Body, variables),
            StudentName = sampleName,
            Message = sampleMessage,
            EntityType = entityType,
            EntityId = entityId
        });
    }

    public async Task<IActionResult> DeliveryLog(
        string? status, string? channel, string? type, DateTime? from, DateTime? to,
        int page = 1, CancellationToken ct = default)
    {
        if (!CanView) return Forbid();

        ViewData["Title"] = "سجل الإرسال";
        ViewData["PageIcon"] = "bi-send-check";
        ViewData["PageDesc"] = "حالة الرسائل الخارجية وأسباب الفشل وإعادة المحاولة";

        var query = _db.Notifications.AsNoTracking().Where(n =>
            n.RelatedEntityType != ApplicationWhatsAppReviewService.EventEntity &&
            n.RelatedEntityType != ApplicationWhatsAppReviewService.ConfirmedEventEntity &&
            n.RelatedEntityType != ApplicationWhatsAppReviewService.ConfirmedManualEntity);

        if (!string.IsNullOrWhiteSpace(status))
        {
            var value = status.Trim();
            query = query.Where(n => n.Status == value);
        }
        if (!string.IsNullOrWhiteSpace(channel))
        {
            var value = channel.Trim();
            query = query.Where(n => n.Channel == value);
        }
        if (!string.IsNullOrWhiteSpace(type))
        {
            var value = type.Trim();
            query = query.Where(n => n.NotificationType.Contains(value));
        }
        if (from.HasValue)
            query = query.Where(n => n.CreatedAt >= from.Value.Date);
        if (to.HasValue)
        {
            var endExclusive = to.Value.Date.AddDays(1);
            query = query.Where(n => n.CreatedAt < endExclusive);
        }

        var total = await query.CountAsync(ct);
        var currentPage = Math.Max(1, page);
        var rows = await query
            .OrderByDescending(n => n.NotificationId)
            .Skip((currentPage - 1) * DeliveryPageSize)
            .Take(DeliveryPageSize)
            .ToListAsync(ct);

        return View(new NotificationDeliveryLogViewModel
        {
            Status = status,
            Channel = channel,
            Type = type,
            From = from,
            To = to,
            Page = currentPage,
            PageSize = DeliveryPageSize,
            TotalCount = total,
            Rows = rows.Select(ToDeliveryRow).ToList()
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RetryDelivery(int id, CancellationToken ct)
    {
        if (!CanManage) return Forbid();

        var notification = await _db.Notifications.AsNoTracking()
            .FirstOrDefaultAsync(n => n.NotificationId == id, ct);
        if (notification is null) return NotFound();

        if (ApplicationWhatsAppReviewService.IsManagedRow(notification) || notification.RelatedEntityType == "ApplicationMessage")
        {
            TempData["Error"] = "تُراجع رسائل الطلبات وتُعاد محاولتها من صفحة الطلب فقط.";
            return RedirectToAction(nameof(DeliveryLog));
        }

        if (notification.Status != "Failed" ||
            !string.Equals(notification.Channel, NotificationChannels.WhatsApp, StringComparison.OrdinalIgnoreCase))
        {
            TempData["Error"] = "إعادة المحاولة متاحة فقط لرسائل واتساب الفاشلة.";
            return RedirectToAction(nameof(DeliveryLog));
        }

        if (!await _routing.IsEnabledAsync(notification.NotificationType, notification.Channel, ct))
        {
            TempData["Error"] = "هذه القناة معطّلة لهذا الحدث. لم يُعد إرسال الرسالة.";
            return RedirectToAction(nameof(DeliveryLog));
        }

        await _notifications.RetryAsync(id);
        await _audit.LogAsync(User.Identity?.Name ?? "", "Retry", "Notification", id,
            notification.Status, "Queued");
        TempData["Success"] = "أُعيدت الرسالة إلى قائمة الإرسال.";
        return RedirectToAction(nameof(DeliveryLog));
    }

    private IActionResult TemplateEditView(NotificationTemplate model, string title)
    {
        ViewData["Title"] = title;
        ViewData["PageIcon"] = model.Id > 0 ? "bi-pencil-square" : "bi-plus-circle";
        ViewData["PageDesc"] = "استخدم {{studentName}} و{{message}} و{{date}} و{{portalUrl}} كمتغيرات";
        return View("TemplateEdit", model);
    }

    private async Task ValidateTemplateAsync(
        NotificationTemplate model, int? currentId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(model.Key))
            ModelState.AddModelError(nameof(model.Key), "مفتاح القالب مطلوب.");
        else if (model.Key.Length > 120)
            ModelState.AddModelError(nameof(model.Key), "مفتاح القالب أطول من الحد المسموح.");

        if (!NotificationChannels.Values.Contains(model.Channel, StringComparer.OrdinalIgnoreCase))
            ModelState.AddModelError(nameof(model.Channel), "اختر قناة صحيحة.");

        if (string.IsNullOrWhiteSpace(model.Body))
            ModelState.AddModelError(nameof(model.Body), "نص القالب مطلوب.");

        if (model.Language.Length > 10)
            ModelState.AddModelError(nameof(model.Language), "رمز اللغة أطول من الحد المسموح.");

        if (!ModelState.IsValid) return;

        var duplicate = await _db.NotificationTemplates.AsNoTracking().AnyAsync(t =>
            t.Key == model.Key && t.Channel == model.Channel && t.Language == model.Language &&
            (!currentId.HasValue || t.Id != currentId.Value), ct);

        if (duplicate)
            ModelState.AddModelError(nameof(model.Key),
                "يوجد قالب مطابق لنفس المفتاح والقناة واللغة. عدّل القالب الموجود بدلاً من إنشاء نسخة.");
    }

    private static void NormalizeTemplate(NotificationTemplate model)
    {
        model.Key = (model.Key ?? string.Empty).Trim();
        model.Channel = (model.Channel ?? string.Empty).Trim();
        model.Language = string.IsNullOrWhiteSpace(model.Language)
            ? DefaultLanguage
            : model.Language.Trim().ToLowerInvariant();
        model.Subject = string.IsNullOrWhiteSpace(model.Subject) ? null : model.Subject.Trim();
        model.Body = (model.Body ?? string.Empty).Trim();
    }

    private static NotificationDeliveryRow ToDeliveryRow(AppNotification row) =>
        new(
            row.NotificationId,
            MaskName(row.Recipient),
            MaskContact(row),
            row.NotificationType,
            row.Channel,
            row.Status,
            row.RetryCount,
            row.CreatedAt,
            row.SentAt,
            SanitizeError(row.ErrorMessage, row.PhoneNumber, row.Email),
            row.Status == "Failed" &&
                string.Equals(row.Channel, NotificationChannels.WhatsApp, StringComparison.OrdinalIgnoreCase));

    private static string MaskName(string? name)
    {
        var value = (name ?? string.Empty).Trim();
        if (value.Length == 0) return "—";
        return value.Length == 1 ? "***" : $"{value[0]}***";
    }

    private static string MaskContact(AppNotification row)
    {
        var phone = (row.PhoneNumber ?? string.Empty).Trim();
        if (phone.Length > 0)
            return phone.Length <= 4 ? "****" : $"****{phone[^4..]}";

        var email = (row.Email ?? string.Empty).Trim();
        if (email.Length == 0) return "—";

        var at = email.IndexOf('@');
        if (at <= 0) return "***";
        var domain = email[(at + 1)..];
        return $"***@{domain}";
    }

    private static string? SanitizeError(string? error, string? phone, string? email)
    {
        if (string.IsNullOrWhiteSpace(error)) return null;

        var value = error.Trim();
        if (!string.IsNullOrWhiteSpace(phone) && phone.Length > 4)
            value = value.Replace(phone, $"****{phone[^4..]}", StringComparison.Ordinal);
        if (!string.IsNullOrWhiteSpace(email) && email.Contains('@'))
            value = value.Replace(email, $"***@{email[(email.IndexOf('@') + 1)..]}",
                StringComparison.OrdinalIgnoreCase);

        return value.Length <= 200 ? value : value[..200];
    }
}
