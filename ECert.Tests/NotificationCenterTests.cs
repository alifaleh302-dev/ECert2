using System.Net;
using ECert.Models;
using ECert.Services;
using ECert.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ECert.Tests;

/// <summary>
/// Notification centre behaviour: the in-app inbox survives external failure, dedupes events, tracks
/// read state, renders templates with a safe fallback, respects preferences, and drives the portal
/// filters and offline mark-read guard.
/// </summary>
[Collection(AppCollection.Name)]
public class NotificationCenterTests
{
    private readonly AppFixture _fixture;

    public NotificationCenterTests(AppFixture fixture) => _fixture = fixture;

    private TestAppFactory Factory => _fixture.Factory;

    [Fact]
    public async Task In_app_notification_is_created_even_when_external_channel_fails()
    {
        var phone = NewPhone();
        var email = NewEmail();
        var seed = await Factory.SeedPortalStudentAsync(phone, email: email, fullName: "طالب فشل القناة");
        var entityId = Random.Shared.Next(1, int.MaxValue);

        await SendAsync("طالب فشل القناة", phone: string.Empty, email: email,
            NotificationTypes.PaymentReminder, "رسالة تذكير بالدفع", NotificationChannels.WhatsApp,
            entityType: "Payment", entityId: entityId, studentId: seed.StudentId);

        var inApp = await Factory.WithDbAsync(db => db.InAppNotifications.AsNoTracking()
            .Where(n => n.StudentId == seed.StudentId &&
                        n.NotificationType == NotificationTypes.PaymentReminder)
            .ToListAsync());
        Assert.Single(inApp);

        var failed = await Factory.WithDbAsync(db => db.Notifications.AsNoTracking()
            .Where(n => n.NotificationType == NotificationTypes.PaymentReminder &&
                        n.RelatedEntityType == "Payment" && n.RelatedEntityId == entityId)
            .SingleAsync());
        Assert.Equal("Failed", failed.Status);
        Assert.Equal(NotificationChannels.WhatsApp, failed.Channel);
    }

    [Fact]
    public async Task Dedupe_prevents_duplicate_in_app_rows_for_the_same_event()
    {
        var phone = NewPhone();
        var seed = await Factory.SeedPortalStudentAsync(phone, fullName: "طالب التكرار");
        var entityId = Random.Shared.Next(1, int.MaxValue);

        for (var i = 0; i < 2; i++)
        {
            await SendAsync("طالب التكرار", phone, null,
                NotificationTypes.CenterAnnouncement, "إعلان متكرر", NotificationChannels.WhatsApp,
                entityType: "Announcement", entityId: entityId, studentId: seed.StudentId);
        }

        var rows = await Factory.WithDbAsync(db => db.InAppNotifications.AsNoTracking()
            .Where(n => n.StudentId == seed.StudentId &&
                        n.NotificationType == NotificationTypes.CenterAnnouncement)
            .ToListAsync());

        Assert.Single(rows);
        Assert.Equal($"CenterAnnouncement|Announcement|{entityId}", rows[0].DedupeKey);
    }

    [Fact]
    public async Task Mark_one_and_all_read_updates_the_unread_count()
    {
        var seed = await Factory.SeedPortalStudentAsync(NewPhone(), fullName: "طالب القراءة");
        using var scope = Factory.Services.CreateScope();
        var inbox = scope.ServiceProvider.GetRequiredService<INotificationInboxService>();

        var first = await inbox.EnqueueAsync(new InAppNotificationRequest(
            seed.StudentId, NotificationTypes.CenterAnnouncement, "الأول", "نص",
            DedupeKey: $"read-{Guid.NewGuid():N}"));
        await inbox.EnqueueAsync(new InAppNotificationRequest(
            seed.StudentId, NotificationTypes.MarketingOffer, "الثاني", "نص",
            DedupeKey: $"read-{Guid.NewGuid():N}"));

        Assert.Equal(2, await inbox.GetUnreadCountAsync(seed.StudentId));
        Assert.True(await inbox.MarkReadAsync(seed.StudentId, first.Id));
        Assert.Equal(1, await inbox.GetUnreadCountAsync(seed.StudentId));
        Assert.Equal(1, await inbox.MarkAllReadAsync(seed.StudentId));
        Assert.Equal(0, await inbox.GetUnreadCountAsync(seed.StudentId));
    }

    [Fact]
    public async Task Template_rendering_and_fallback_message_are_both_applied()
    {
        var key = $"TemplateCenter{Guid.NewGuid():N}"[..30];
        var seed = await Factory.SeedPortalStudentAsync(NewPhone(), fullName: "طالب القالب");
        var entityId = Random.Shared.Next(1, int.MaxValue);

        await Factory.WithDbAsync(async db =>
        {
            db.NotificationTemplates.Add(new NotificationTemplate
            {
                Key = key,
                Channel = NotificationChannels.WhatsApp,
                Language = "ar",
                Subject = "مرحباً {{studentName}}",
                Body = "المحتوى: {{message}}",
                IsActive = true,
                CreatedAt = DateTime.Now
            });
            await db.SaveChangesAsync();
            return true;
        });

        await SendAsync("طالب القالب", phone: string.Empty, email: null,
            key, "النص الأصلي", NotificationChannels.WhatsApp,
            entityType: "Template", entityId: entityId, studentId: seed.StudentId);

        var rendered = await Factory.WithDbAsync(db => db.InAppNotifications.AsNoTracking()
            .SingleAsync(n => n.StudentId == seed.StudentId && n.NotificationType == key));
        Assert.Equal("مرحباً طالب القالب", rendered.Title);
        Assert.Equal("المحتوى: النص الأصلي", rendered.Body);

        var delivery = await Factory.WithDbAsync(db => db.Notifications.AsNoTracking()
            .SingleAsync(n => n.NotificationType == key && n.RelatedEntityId == entityId));
        Assert.Equal("المحتوى: النص الأصلي", delivery.Message);

        var fallbackKey = $"{key}Missing";
        await SendAsync("طالب القالب", phone: string.Empty, email: null,
            fallbackKey, "رسالة افتراضية", NotificationChannels.WhatsApp,
            entityType: "Template", entityId: entityId + 1, studentId: seed.StudentId);

        var fallback = await Factory.WithDbAsync(db => db.InAppNotifications.AsNoTracking()
            .SingleAsync(n => n.StudentId == seed.StudentId && n.NotificationType == fallbackKey));
        Assert.Equal("رسالة افتراضية", fallback.Body);
    }

    [Fact]
    public async Task Preferences_block_optional_channels_but_never_security_critical_ones()
    {
        var seed = await Factory.SeedPortalStudentAsync(NewPhone(), fullName: "طالب التفضيلات");

        await Factory.WithDbAsync(async db =>
        {
            db.NotificationPreferences.AddRange(
                new NotificationPreference
                {
                    StudentId = seed.StudentId,
                    NotificationType = NotificationTypes.CourseAnnouncement,
                    Channel = NotificationChannels.WhatsApp,
                    IsEnabled = false
                },
                new NotificationPreference
                {
                    StudentId = seed.StudentId,
                    NotificationType = NotificationTypes.PasswordChanged,
                    Channel = NotificationChannels.WhatsApp,
                    IsEnabled = false
                });
            await db.SaveChangesAsync();
            return true;
        });

        await SendAsync("طالب التفضيلات", phone: string.Empty, email: null,
            NotificationTypes.CourseAnnouncement, "عرض اختياري", NotificationChannels.WhatsApp,
            entityType: "Preference", entityId: 1, studentId: seed.StudentId);

        var optionalRows = await Factory.WithDbAsync(db => db.Notifications.AsNoTracking()
            .Where(n => n.NotificationType == NotificationTypes.CourseAnnouncement &&
                        n.RelatedEntityType == "Preference" && n.RelatedEntityId == 1)
            .ToListAsync());
        Assert.Empty(optionalRows);

        var optionalInApp = await Factory.WithDbAsync(db => db.InAppNotifications.AsNoTracking()
            .AnyAsync(n => n.StudentId == seed.StudentId &&
                           n.NotificationType == NotificationTypes.CourseAnnouncement));
        Assert.True(optionalInApp, "the portal inbox must still receive the optional event");

        await SendAsync("طالب التفضيلات", phone: string.Empty, email: null,
            NotificationTypes.PasswordChanged, "تغيير كلمة المرور", NotificationChannels.WhatsApp,
            entityType: "Preference", entityId: 2, studentId: seed.StudentId);

        var securityRows = await Factory.WithDbAsync(db => db.Notifications.AsNoTracking()
            .Where(n => n.NotificationType == NotificationTypes.PasswordChanged &&
                        n.RelatedEntityType == "Preference" && n.RelatedEntityId == 2)
            .ToListAsync());
        Assert.Single(securityRows);
    }

    [Fact]
    public async Task Portal_filters_and_mark_read_are_scoped_and_require_network()
    {
        var phone = NewPhone();
        var seed = await Factory.SeedPortalStudentAsync(phone, fullName: "طالب التصفية");
        var marker = Guid.NewGuid().ToString("N")[..8];
        var importantTitle = $"تذكير مهم {marker}";
        var unreadTitle = $"إعلان غير مقروء {marker}";
        var readTitle = $"إعلان مقروء {marker}";

        using var scope = Factory.Services.CreateScope();
        var inbox = scope.ServiceProvider.GetRequiredService<INotificationInboxService>();
        var important = await inbox.EnqueueAsync(new InAppNotificationRequest(
            seed.StudentId, NotificationTypes.PaymentReminder, importantTitle, "نص مهم",
            DedupeKey: $"filter-important-{marker}"));
        var unread = await inbox.EnqueueAsync(new InAppNotificationRequest(
            seed.StudentId, NotificationTypes.CenterAnnouncement, unreadTitle, "نص عادي",
            DedupeKey: $"filter-unread-{marker}"));
        var read = await inbox.EnqueueAsync(new InAppNotificationRequest(
            seed.StudentId, NotificationTypes.CenterAnnouncement, readTitle, "نص مقروء",
            DedupeKey: $"filter-read-{marker}"));
        Assert.True(await inbox.MarkReadAsync(seed.StudentId, read.Id));

        var client = await SignInPortalAsync(phone);

        var allHtml = Decode(await client.GetStringAsync("/portal/notifications"));
        Assert.Contains(importantTitle, allHtml);
        Assert.Contains(unreadTitle, allHtml);
        Assert.Contains(readTitle, allHtml);
        Assert.Contains("data-requires-network", allHtml);

        var unreadHtml = Decode(await client.GetStringAsync("/portal/notifications?filter=unread"));
        Assert.Contains(importantTitle, unreadHtml);
        Assert.Contains(unreadTitle, unreadHtml);
        Assert.DoesNotContain(readTitle, unreadHtml);

        var importantHtml = Decode(await client.GetStringAsync("/portal/notifications?filter=important"));
        Assert.Contains(importantTitle, importantHtml);
        Assert.DoesNotContain(unreadTitle, importantHtml);
        Assert.DoesNotContain(readTitle, importantHtml);

        var token = await client.FetchTokenAsync("/portal/notifications");
        var markResponse = await client.PostFormWithTokenAsync(token, "/portal/notifications/read", new[]
        {
            new KeyValuePair<string, string>("key", $"inapp:{unread.Id}")
        });
        markResponse.EnsureSuccessStatusCode();

        var updated = await Factory.WithDbAsync(db => db.InAppNotifications.AsNoTracking()
            .SingleAsync(n => n.Id == unread.Id));
        Assert.NotNull(updated.ReadAt);

        var offlineScript = await client.GetStringAsync("/js/portal-offline.js");
        Assert.Contains("يتطلب هذا الإجراء اتصالاً", offlineScript);
    }

    [Fact]
    public async Task Unverified_student_notifications_wait_for_verification_then_release()
    {
        var phone = NewPhone();
        var seed = await Factory.SeedPortalStudentAsync(phone, fullName: "طالب غير موثّق");
        var entityId = Random.Shared.Next(1, int.MaxValue);

        await SendAsync("طالب غير موثّق", phone, null,
            NotificationTypes.ApplicationSubmitted, "تم استلام طلبك", NotificationChannels.WhatsApp,
            entityType: "Application", entityId: entityId, studentId: seed.StudentId);

        var waiting = await Factory.WithDbAsync(db => db.Notifications.AsNoTracking()
            .SingleAsync(n => n.StudentId == seed.StudentId &&
                              n.RelatedEntityType == "Application" &&
                              n.RelatedEntityId == entityId));
        Assert.Equal("AwaitingVerification", waiting.Status);
        Assert.Equal(phone, waiting.PhoneNumber);

        using (var scope = Factory.Services.CreateScope())
        {
            var notifications = scope.ServiceProvider.GetRequiredService<NotificationService>();
            Assert.Equal(1, await notifications.ReleaseAwaitingVerificationAsync(seed.StudentId));
        }

        var released = await Factory.WithDbAsync(db => db.Notifications.AsNoTracking()
            .SingleAsync(n => n.NotificationId == waiting.NotificationId));
        // The background WhatsApp worker may already have picked the job up (and marked it
        // Failed without a live session), so the stable assertion is that it left the hold state.
        Assert.NotEqual("AwaitingVerification", released.Status);
    }

    [Fact]
    public async Task Push_is_claimed_once_even_when_the_same_event_uses_two_channels()
    {
        var seed = await Factory.SeedPortalStudentAsync(NewPhone(), email: NewEmail(), fullName: "طالب Push");
        var entityId = Random.Shared.Next(1, int.MaxValue);
        var push = new CapturingPushSender();

        using var scope = Factory.Services.CreateScope();
        var notifications = new NotificationService(
            scope.ServiceProvider.GetRequiredService<ECert.Data.ECertDbContext>(),
            scope.ServiceProvider.GetRequiredService<IWhatsAppQueue>(),
            scope.ServiceProvider.GetRequiredService<WhatsAppSettingsService>(),
            scope.ServiceProvider.GetRequiredService<IConfiguration>(),
            scope.ServiceProvider.GetRequiredService<INotificationInboxService>(),
            push);

        await notifications.SendAsync("طالب Push", string.Empty, null,
            NotificationTypes.PaymentReminder, "تذكير أول", NotificationChannels.WhatsApp,
            entityType: "PushOnce", entityId: entityId, studentId: seed.StudentId);
        await notifications.SendAsync("طالب Push", string.Empty, null,
            NotificationTypes.PaymentReminder, "تذكير ثانٍ", NotificationChannels.Email,
            entityType: "PushOnce", entityId: entityId, studentId: seed.StudentId);

        Assert.Single(push.Calls);
        var inbox = await Factory.WithDbAsync(db => db.InAppNotifications.AsNoTracking()
            .SingleAsync(n => n.StudentId == seed.StudentId &&
                              n.NotificationType == NotificationTypes.PaymentReminder &&
                              n.RelatedEntityId == entityId));
        Assert.NotNull(inbox.PushSentAt);
    }

    [Fact]
    public async Task Automatic_routing_preserves_independent_channels_and_does_not_leak_hidden_deliveries_into_portal()
    {
        var email = NewEmail();
        var student = await Factory.SeedPortalStudentAsync(NewPhone(), email: email, fullName: "طالب توجيه");
        const string type = NotificationTypes.EnrollmentTransferred;
        var item = NotificationRoutingService.Find(type)!;
        var firstId = Random.Shared.Next(1, int.MaxValue - 1);
        var push = new CapturingPushSender();
        using var scope = Factory.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<ECert.Data.ECertDbContext>();
        var routes = sp.GetRequiredService<NotificationRoutingService>();
        var inbox = sp.GetRequiredService<INotificationInboxService>();
        var service = new NotificationService(db, sp.GetRequiredService<IWhatsAppQueue>(),
            sp.GetRequiredService<WhatsAppSettingsService>(), sp.GetRequiredService<IConfiguration>(), inbox, push, routes);
        var portal = sp.GetRequiredService<StudentPortalService>();
        var pushTemplate = new NotificationTemplate
        {
            Key = type, Channel = NotificationRoutingService.SharedTemplateChannel, Language = "ar", IsActive = true,
            Subject = "عنوان خاص", Body = "إشعار القيد: {{message}}"
        };
        db.NotificationTemplates.Add(pushTemplate);
        await db.SaveChangesAsync();
        try
        {
            var ct = CancellationToken.None;
            await routes.SetEnabledAsync(item, NotificationChannels.InApp, false, ct);
            await service.SendAsync("طالب توجيه", "", email, type, "نص أساسي", NotificationChannels.WhatsApp,
                entityType: "RoutingTest", entityId: firstId, studentId: student.StudentId);

            Assert.Empty(await inbox.GetInboxAsync(student.StudentId));
            Assert.DoesNotContain(await portal.GetNotificationsAsync(student.StudentId), n => n.Type == type);
            Assert.Single(push.Calls);
            Assert.Equal("إشعار القيد: نص أساسي", Assert.Single(push.Bodies));
            Assert.Equal("إشعار القيد: نص أساسي", await db.Notifications.Where(n => n.RelatedEntityType == "RoutingTest" && n.RelatedEntityId == firstId).Select(n => n.Message).SingleAsync());
            Assert.False(await db.Notifications.Where(n => n.RelatedEntityType == "RoutingTest" && n.RelatedEntityId == firstId)
                .Select(n => n.ShowInPortal).SingleAsync());

            await routes.SetEnabledAsync(item, NotificationChannels.InApp, true, ct);
            await routes.SetEnabledAsync(item, NotificationChannels.WhatsApp, false, ct);
            await routes.SetEnabledAsync(item, NotificationChannels.Push, false, ct);
            await service.SendAsync("طالب توجيه", "", email, type, "رسالة البوابة", NotificationChannels.WhatsApp,
                entityType: "RoutingTest", entityId: firstId + 1, studentId: student.StudentId);
            var portalRow = Assert.Single(await inbox.GetInboxAsync(student.StudentId));
            Assert.Equal("إشعار القيد: رسالة البوابة", portalRow.Body);
            Assert.Single(push.Calls);
            Assert.False(await db.Notifications.AnyAsync(n => n.RelatedEntityType == "RoutingTest" && n.RelatedEntityId == firstId + 1));
        }
        finally
        {
            await db.NotificationRoutingRules.Where(r => r.EventKey == type).ExecuteDeleteAsync();
            await db.NotificationTemplates.Where(t => t.Id == pushTemplate.Id).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task Existing_receipt_event_setting_remains_the_default_until_a_channel_is_overridden()
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ECert.Data.ECertDbContext>();
        var wa = scope.ServiceProvider.GetRequiredService<WhatsAppSettingsService>();
        var routing = scope.ServiceProvider.GetRequiredService<NotificationRoutingService>();
        var settings = await wa.GetAsync();
        var old = settings.NotifyPaymentReceipts;
        var item = NotificationRoutingService.Find(NotificationTypes.PaymentReceipt)!;
        try
        {
            settings.NotifyPaymentReceipts = false;
            await db.SaveChangesAsync();
            Assert.False(await routing.HasAnyEnabledChannelAsync(item.Key));
            await routing.SetEnabledAsync(item, NotificationChannels.InApp, true, CancellationToken.None);
            Assert.True(await routing.HasAnyEnabledChannelAsync(item.Key));
            Assert.False(await routing.IsEnabledAsync(item.Key, NotificationChannels.WhatsApp));
            Assert.False(await routing.IsEnabledAsync(item.Key, NotificationChannels.Push));
        }
        finally
        {
            settings.NotifyPaymentReceipts = old;
            await db.SaveChangesAsync();
            await db.NotificationRoutingRules.Where(r => r.EventKey == item.Key).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task Unverified_push_can_be_released_when_inbox_and_whatsapp_are_off()
    {
        var seed = await Factory.SeedPortalStudentAsync(NewPhone(), fullName: "طالب تحقق");
        var item = NotificationRoutingService.Find(NotificationTypes.ApplicationCancelled)!;
        using var scope = Factory.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<ECert.Data.ECertDbContext>();
        var routing = sp.GetRequiredService<NotificationRoutingService>();
        var inbox = sp.GetRequiredService<INotificationInboxService>();
        var push = new CapturingPushSender();
        var service = new NotificationService(db, sp.GetRequiredService<IWhatsAppQueue>(),
            sp.GetRequiredService<WhatsAppSettingsService>(), sp.GetRequiredService<IConfiguration>(), inbox, push, routing);
        try
        {
            await routing.SaveSharedTemplateAsync(item.Key, "عنوان وقت الحدث", "وقت الحدث: {{message}}", true, CancellationToken.None);
            await routing.SetEnabledAsync(item, NotificationChannels.InApp, false, CancellationToken.None);
            await routing.SetEnabledAsync(item, NotificationChannels.WhatsApp, false, CancellationToken.None);
            var id = Random.Shared.Next(1, int.MaxValue);
            await service.SendAsync("طالب تحقق", "", null, item.Key, "نص الإلغاء", NotificationChannels.WhatsApp,
                entityType: "IndependentPushRelease", entityId: id, studentId: seed.StudentId);
            Assert.Empty(push.Calls);
            Assert.Empty(await inbox.GetInboxAsync(seed.StudentId));
            var pending = await db.Notifications.SingleAsync(n => n.RelatedEntityType == "IndependentPushRelease" && n.RelatedEntityId == id);
            Assert.Equal("AwaitingVerification", pending.Status);
            Assert.Equal(NotificationChannels.Push, pending.Channel);

            await routing.SaveSharedTemplateAsync(item.Key, "عنوان جديد", "نص جديد", true, CancellationToken.None);
            var student = await db.Students.SingleAsync(x => x.StudentId == seed.StudentId);
            student.PhoneVerifiedAt = DateTime.Now;
            await db.SaveChangesAsync();
            Assert.Equal(1, await service.ReleaseAwaitingVerificationAsync(seed.StudentId));
            Assert.Single(push.Calls);
            Assert.Equal("وقت الحدث: نص الإلغاء", Assert.Single(push.Bodies));
            Assert.Empty(await inbox.GetInboxAsync(seed.StudentId));
            Assert.Equal(0, await service.ReleaseAwaitingVerificationAsync(seed.StudentId));
        }
        finally
        {
            await db.NotificationRoutingRules.Where(r => r.EventKey == item.Key).ExecuteDeleteAsync();
            await db.NotificationTemplates.Where(t => t.Key == item.Key).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task Shared_default_inherits_one_legacy_arabic_template_then_save_and_reset_leave_legacy_rows_intact()
    {
        const string key = NotificationTypes.ApplicationApproved;
        using var scope = Factory.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<ECert.Data.ECertDbContext>();
        var routing = sp.GetRequiredService<NotificationRoutingService>();
        var sender = sp.GetRequiredService<NotificationService>();
        var item = NotificationRoutingService.Find(key)!;
        var legacy = new[]
        {
            new NotificationTemplate { Key = key, Channel = NotificationChannels.InApp, Language = "ar", Body = "نص البوابة القديم" },
            new NotificationTemplate { Key = key, Channel = NotificationChannels.Push, Language = "ar", Body = "نص التطبيق القديم" },
            new NotificationTemplate { Key = key, Channel = NotificationChannels.WhatsApp, Language = "ar", Body = "نص واتساب القديم" }
        };
        db.NotificationTemplates.AddRange(legacy);
        await db.SaveChangesAsync();
        var ct = CancellationToken.None;
        try
        {
            Assert.Equal(NotificationChannels.WhatsApp, (await routing.GetSharedTemplateAsync(item, ct))!.Channel);
            foreach (var channel in routing.Channels(item).Select(c => c.Key))
                Assert.Equal("نص واتساب القديم", (await sender.RenderEventAsync("طالب", "الافتراضي", key, channel, "Application", 1, null, ct)).Body);

            await routing.SaveSharedTemplateAsync(key, "عنوان واحد", "مشترك: {{message}} / {{channel}}", true, ct);
            foreach (var channel in routing.Channels(item).Select(c => c.Key))
            {
                var rendered = await sender.RenderEventAsync("طالب", "الافتراضي", key, channel, "Application", 1, null, ct);
                Assert.Equal("عنوان واحد", rendered.Subject);
                Assert.Equal("مشترك: الافتراضي / إشعار تلقائي", rendered.Body);
            }

            await routing.SaveSharedTemplateAsync(key, null, "{{message}}", false, ct);
            Assert.Null(await routing.GetSharedTemplateAsync(item, ct));
            Assert.Equal("الافتراضي", (await sender.RenderEventAsync("طالب", "الافتراضي", key,
                NotificationChannels.WhatsApp, "Application", 1, null, ct)).Body);
            Assert.Equal(3, await db.NotificationTemplates.CountAsync(t => t.Key == key && t.IsActive));
        }
        finally
        {
            await db.NotificationTemplates.Where(t => t.Key == key).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task Registered_channel_is_discovered_for_its_events_and_requires_independent_opt_in()
    {
        using var scope = Factory.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<ECert.Data.ECertDbContext>();
        var wa = sp.GetRequiredService<WhatsAppSettingsService>();
        var inbox = sp.GetRequiredService<INotificationInboxService>();
        var push = sp.GetRequiredService<IPushNotificationSender>();
        var plugin = new CapturingAdditionalSender();
        var catalog = new AutomaticNotificationChannelCatalog(wa, push, [plugin]);
        var routes = new NotificationRoutingService(db, wa, catalog);
        var workflow = new NotificationService(db, sp.GetRequiredService<IWhatsAppQueue>(), wa,
            sp.GetRequiredService<IConfiguration>(), inbox, push, routes, catalog);
        const string type = NotificationTypes.ApplicationRejected;
        var eventDefinition = NotificationRoutingService.Find(type)!;
        var email = NewEmail();
        var student = await Factory.SeedPortalStudentAsync(NewPhone(), email: email, fullName: "متدرّب تجربة");
        var ct = CancellationToken.None;
        try
        {
            Assert.Contains(catalog.ForEvent(eventDefinition), c => c.Key == NotificationChannels.Email && c.Icon == "bi-envelope");
            Assert.DoesNotContain(catalog.ForEvent(NotificationRoutingService.Find(NotificationTypes.ApplicationApproved)!),
                c => c.Key == NotificationChannels.Email);
            Assert.False(await routes.IsEnabledAsync(type, NotificationChannels.Email, ct));
            await routes.SetEnabledAsync(eventDefinition, NotificationChannels.WhatsApp, false, ct);
            await routes.SaveSharedTemplateAsync(type, "عنوان مشترك", "رسالة: {{message}}", true, ct);
            await workflow.SendAsync("متدرّب تجربة", "", email, type, "قبل التفعيل", NotificationChannels.WhatsApp,
                entityType: "RegisteredChannel", entityId: 1320, studentId: student.StudentId);
            Assert.Empty(plugin.Deliveries);

            await routes.SetEnabledAsync(eventDefinition, NotificationChannels.Email, true, ct);
            await workflow.SendAsync("متدرّب تجربة", "", email, type, "بعد التفعيل", NotificationChannels.WhatsApp,
                entityType: "RegisteredChannel", entityId: 1321, studentId: student.StudentId);
            var delivery = Assert.Single(plugin.Deliveries);
            Assert.Equal("عنوان مشترك", delivery.Subject);
            Assert.Equal("رسالة: بعد التفعيل", delivery.Body);
            Assert.Equal(student.StudentId, delivery.Student.StudentId);
            Assert.False(await routes.IsEnabledAsync(type, NotificationChannels.WhatsApp, ct));
        }
        finally
        {
            await db.NotificationRoutingRules.Where(r => r.EventKey == type).ExecuteDeleteAsync();
            await db.NotificationTemplates.Where(t => t.Key == type).ExecuteDeleteAsync();
        }
    }

    private sealed class CapturingAdditionalSender : IAutomaticNotificationSender
    {
        public List<AutomaticNotificationDelivery> Deliveries { get; } = [];
        public AutomaticNotificationChannel Definition { get; } = new(NotificationChannels.Email, "بريد تجريبي", "bi-envelope");
        public bool IsConfigured => true;
        public bool SupportsEvent(string eventKey) => eventKey == NotificationTypes.ApplicationRejected;
        public bool CanSendTo(Student student) => student.EmailVerifiedAt is not null && student.Email is { Length: > 0 };
        public Task SendAsync(AutomaticNotificationDelivery delivery, CancellationToken ct)
        {
            Deliveries.Add(delivery);
            return Task.CompletedTask;
        }
    }

    private sealed class CapturingPushSender : IPushNotificationSender
    {
        public List<int> Calls { get; } = new();
        public List<string> Bodies { get; } = new();
        public bool IsConfigured => true;

        public Task SendAsync(int studentId, string title, string body, string? url,
            string notificationType, string priority, CancellationToken ct = default)
        {
            Calls.Add(studentId);
            Bodies.Add(body);
            return Task.CompletedTask;
        }
    }

    private async Task SendAsync(
        string recipient, string phone, string? email, string type, string message, string channel,
        string? entityType = null, int? entityId = null, int? studentId = null)
    {
        using var scope = Factory.Services.CreateScope();
        var notifications = scope.ServiceProvider.GetRequiredService<NotificationService>();
        await notifications.SendAsync(recipient, phone, email, type, message, channel,
            entityType, entityId, studentId);
    }

    private async Task<AppClient> SignInPortalAsync(string phone)
    {
        var client = AppClient.Create(Factory);
        var token = await client.FetchTokenAsync("/portal/login");
        var response = await client.PostFormWithTokenAsync(token, "/portal/login", new[]
        {
            new KeyValuePair<string, string>("Identifier", phone),
            new KeyValuePair<string, string>("Password", TestAppFactory.PortalPassword)
        });
        response.EnsureSuccessStatusCode();
        Assert.Equal("/portal", response.RequestMessage?.RequestUri?.AbsolutePath);
        return client;
    }

    private static string Decode(string html) => WebUtility.HtmlDecode(html);

    private static string NewPhone() => "+9677" + Random.Shared.Next(1000000, 9999999);

    private static string NewEmail() => $"notify-{Guid.NewGuid():N}@example.com";
}
