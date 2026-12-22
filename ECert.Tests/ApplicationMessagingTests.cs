using System.Net;
using ECert.Data;
using ECert.Models;
using ECert.Services;
using ECert.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ECert.Tests;

/// <summary>
/// The guest-versus-verified messaging policy and the application message log. A guest application
/// has no verified student account, so its only allowed messages are the OTP and employee messages
/// on a proven channel. A verified student keeps the existing automatic notifications and inbox.
/// </summary>
[Collection(AppCollection.Name)]
public class ApplicationMessagingTests
{
    private const string UserPassword = "User@12345";
    private const string WhatsAppResetSql =
        "UPDATE WhatsAppSettings SET Enabled=0, BaseUrl=NULL, ApiKey=NULL, MinIntervalSeconds=5, MaxIntervalSeconds=12 WHERE WhatsAppSettingsId=1";

    private readonly AppFixture _fixture;

    public ApplicationMessagingTests(AppFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task Guest_application_receives_an_employee_email_from_the_application_contact()
    {
        var (_, batchId) = await CreateOpenBatchAsync();
        var phone = UniquePhone();
        var email = $"guest-{Guid.NewGuid():N}@example.com";
        var application = await SubmitGuestAsync(batchId, phone, email);

        Assert.Null(application.StudentId);
        Assert.Equal(email, application.SubmittedEmail);
        using (var policyScope = _fixture.Factory.Services.CreateScope())
        {
            var policy = policyScope.ServiceProvider.GetRequiredService<ApplicationMessagingPolicy>();
            Assert.False(policy.ShouldSendAutomaticNotifications(null));
        }

        // The recipient must come from the application snapshot because a guest has no Student.
        await MarkVerifiedAsync(application.ApplicationId, ApplicationMessageChannels.Email, email);

        ApplicationMessageSendResult result;
        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<ApplicationMessagingService>();
            result = await service.SendAsync(application.ApplicationId, ApplicationMessageChannels.Email,
                "رسالة تجريبية للمتقدم", ApplicationMessageTemplates.Custom, "employee-1", null);
        }

        Assert.Equal(ApplicationMessageSendStatus.Sent, result.Status);
        Assert.Equal(ApplicationMessageChannels.Email, result.Channel);
        Assert.Equal("g***@example.com", result.MaskedRecipient);
        Assert.Equal("رسالة تجريبية للمتقدم", result.Body);
        Assert.Contains(_fixture.Factory.Messages.Sent,
            m => m.Channel == "Email" && m.Destination == email && m.Code == "رسالة تجريبية للمتقدم");

        var row = await _fixture.Factory.WithDbAsync(db => db.ApplicationMessages.AsNoTracking()
            .SingleAsync(m => m.MessageId == result.MessageId));
        Assert.Equal(application.ApplicationId, row.ApplicationId);
        Assert.Equal(ApplicationMessageStatuses.Sent, row.Status);
        Assert.Equal("employee-1", row.CreatedBy);
        Assert.NotNull(row.SentAt);
        Assert.Null(row.NotificationId);
    }

    [Fact]
    public async Task Unverified_contact_cannot_receive_an_employee_message()
    {
        var (_, batchId) = await CreateOpenBatchAsync();
        var application = await SubmitGuestAsync(batchId, UniquePhone(), null);

        ApplicationMessageSendResult result;
        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<ApplicationMessagingService>();
            result = await service.SendAsync(application.ApplicationId, ApplicationMessageChannels.WhatsApp,
                "لا يجب أن تصل", ApplicationMessageTemplates.Custom, "employee-2", null);
        }

        Assert.Equal(ApplicationMessageSendStatus.Unverified, result.Status);
        Assert.Null(result.MessageId);
        Assert.Equal(0, await _fixture.Factory.WithDbAsync(db => db.ApplicationMessages
            .CountAsync(m => m.ApplicationId == application.ApplicationId)));
    }

    [Fact]
    public async Task Employee_sees_the_exact_body_and_masked_recipient_after_sending()
    {
        var (_, batchId) = await CreateOpenBatchAsync();
        var email = $"employee-{Guid.NewGuid():N}@example.com";
        var application = await SubmitGuestAsync(batchId, UniquePhone(), email);
        await MarkVerifiedAsync(application.ApplicationId, ApplicationMessageChannels.Email, email);

        var manager = await SignInWithPermissionsAsync(AdminPermissions.MessageApplicants);
        const string body = "الرسالة النصية الدقيقة التي يجب أن يراها الموظف";

        var response = await manager.PostFormAsync(
            "/portal/login",
            "/Applications/SendMessage",
            new Dictionary<string, string>
            {
                ["id"] = application.ApplicationId.ToString(),
                ["channel"] = ApplicationMessageChannels.Email,
                ["template"] = ApplicationMessageTemplates.Custom,
                ["messageBody"] = body,
                ["returnUrl"] = $"/Applications/Details/{application.ApplicationId}"
            });

        response.EnsureSuccessStatusCode();
        Assert.Equal($"/Applications?reviewId={application.ApplicationId}",
            response.RequestMessage!.RequestUri!.PathAndQuery);
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        Assert.Contains(body, html);
        Assert.Contains("e***@example.com", html);
        Assert.Contains("تأكيد آخر رسالة", html);
        Assert.Contains("تم الإرسال", html);
    }

    [Fact]
    public async Task Failed_decision_message_is_recorded_retryable_and_does_not_roll_back_the_decision()
    {
        await _fixture.Factory.ExecuteRawAsync(
            "UPDATE WhatsAppSettings SET Enabled=1, BaseUrl='http://127.0.0.1:9', ApiKey='test-key', SessionName='default', MinIntervalSeconds=0, MaxIntervalSeconds=0 WHERE WhatsAppSettingsId=1");

        try
        {
            var (_, batchId) = await CreateOpenBatchAsync();
            var phone = UniquePhone();
            var application = await SubmitGuestAsync(batchId, phone, null);
            await MarkVerifiedAsync(application.ApplicationId, ApplicationMessageChannels.WhatsApp, phone);

            var manager = await SignInWithPermissionsAsync(AdminPermissions.ManageApplications);
            const string body = "قرار الرفض مع رسالة يجب أن تبقى قابلة لإعادة المحاولة";

            var response = await manager.PostFormAsync(
                $"/Applications/Details/{application.ApplicationId}",
                "/Applications/Reject",
                new Dictionary<string, string>
                {
                    ["id"] = application.ApplicationId.ToString(),
                    ["reason"] = "بيانات غير مكتملة",
                    ["returnUrl"] = $"/Applications/Details/{application.ApplicationId}",
                    ["sendMessage"] = "true",
                    ["messageChannel"] = ApplicationMessageChannels.WhatsApp,
                    ["messageTemplate"] = ApplicationMessageTemplates.Custom,
                    ["messageBody"] = body
                });

            response.EnsureSuccessStatusCode();
            var receipt = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
            Assert.Contains("تأكيد آخر رسالة", receipt);
            Assert.Contains(body, receipt);
            Assert.DoesNotContain("سجل رسائل الطلب", receipt);

            var rejected = await LoadApplicationAsync(application.ApplicationId);
            Assert.Equal(ApplicationStages.Rejected, rejected.Stage);

            var message = await _fixture.Factory.WithDbAsync(db => db.ApplicationMessages.AsNoTracking()
                .SingleAsync(m => m.ApplicationId == application.ApplicationId));
            await WaitForMessageStatusAsync(application.ApplicationId, message.MessageId, ApplicationMessageStatuses.Failed);

            var html = WebUtility.HtmlDecode(
                await manager.GetStringAsync($"/Applications/Details/{application.ApplicationId}"));
            Assert.DoesNotContain(body, html);
            Assert.DoesNotContain("سجل رسائل الطلب", html);
            Assert.DoesNotContain("action=\"/Applications/RetryMessage\"", html);
            Assert.Equal(body, message.Body);

            var retry = await manager.PostFormAsync(
                $"/Applications/Details/{application.ApplicationId}",
                "/Applications/RetryMessage",
                new Dictionary<string, string>
                {
                    ["id"] = application.ApplicationId.ToString(),
                    ["messageId"] = message.MessageId.ToString(),
                    ["returnUrl"] = $"/Applications/Details/{application.ApplicationId}"
                });

            retry.EnsureSuccessStatusCode();
            Assert.False(AppClient.IsDenied(retry));

            var afterRetry = await LoadApplicationAsync(application.ApplicationId);
            Assert.Equal(ApplicationStages.Rejected, afterRetry.Stage);

            await WaitForMessageStatusAsync(application.ApplicationId, message.MessageId,
                ApplicationMessageStatuses.Failed);
            var retried = await _fixture.Factory.WithDbAsync(db => db.ApplicationMessages.AsNoTracking()
                .SingleAsync(m => m.MessageId == message.MessageId));
            Assert.True(retried.RetryCount >= 1);
            Assert.NotEqual(ApplicationMessageStatuses.Sent, retried.Status);
        }
        finally
        {
            await _fixture.Factory.ExecuteRawAsync(WhatsAppResetSql);
        }
    }

    [Fact]
    public async Task WhatsApp_and_email_use_real_delivery_paths_and_sms_is_never_sent()
    {
        var (_, batchId) = await CreateOpenBatchAsync();
        var phone = UniquePhone();
        var email = $"channels-{Guid.NewGuid():N}@example.com";
        var application = await SubmitGuestAsync(batchId, phone, email);
        await MarkVerifiedAsync(application.ApplicationId, ApplicationMessageChannels.Email, email);
        await MarkVerifiedAsync(application.ApplicationId, ApplicationMessageChannels.WhatsApp, phone);

        await _fixture.Factory.ExecuteRawAsync(
            "UPDATE WhatsAppSettings SET Enabled=1, BaseUrl='http://127.0.0.1:9', ApiKey='test-key', SessionName='default', MinIntervalSeconds=0, MaxIntervalSeconds=0 WHERE WhatsAppSettingsId=1");

        try
        {
            using var scope = _fixture.Factory.Services.CreateScope();
            var messaging = scope.ServiceProvider.GetRequiredService<ApplicationMessagingService>();
            var notifications = scope.ServiceProvider.GetRequiredService<NotificationService>();
            var db = scope.ServiceProvider.GetRequiredService<ECertDbContext>();

            var emailResult = await messaging.SendAsync(application.ApplicationId,
                ApplicationMessageChannels.Email, "بريد حقيقي", ApplicationMessageTemplates.Custom, "employee-3", null);
            Assert.Equal(ApplicationMessageSendStatus.Sent, emailResult.Status);

            var whatsAppResult = await messaging.SendAsync(application.ApplicationId,
                ApplicationMessageChannels.WhatsApp, "واتساب حقيقي", ApplicationMessageTemplates.Custom, "employee-3", null);
            Assert.Equal(ApplicationMessageSendStatus.Queued, whatsAppResult.Status);
            Assert.NotNull(whatsAppResult.MessageId);

            var whatsAppRow = await db.ApplicationMessages.AsNoTracking()
                .SingleAsync(m => m.MessageId == whatsAppResult.MessageId);
            Assert.NotNull(whatsAppRow.NotificationId);
            var delivery = await db.Notifications.AsNoTracking()
                .SingleAsync(n => n.NotificationId == whatsAppRow.NotificationId);
            Assert.Equal(ApplicationMessageChannels.WhatsApp, delivery.Channel);
            Assert.NotEqual(ApplicationMessageStatuses.Sent, delivery.Status);

            var smsResult = await messaging.SendAsync(application.ApplicationId, NotificationChannels.Sms,
                "لا رسائل نصية", ApplicationMessageTemplates.Custom, "employee-3", null);
            Assert.Equal(ApplicationMessageSendStatus.Invalid, smsResult.Status);

            // A simulated SMS row must be honest: NotConfigured, never Sent and never timestamped.
            await _fixture.Factory.ExecuteRawAsync(WhatsAppResetSql);
            var smsType = $"SmsHonesty-{Guid.NewGuid():N}";
            await notifications.SendAsync("متدرب اختبار", "967700000001", null, smsType,
                "نص SMS", NotificationChannels.Sms);

            var smsRow = await db.Notifications.AsNoTracking()
                .SingleAsync(n => n.NotificationType == smsType);
            Assert.Equal(NotificationChannels.Sms, smsRow.Channel);
            Assert.Equal("NotConfigured", smsRow.Status);
            Assert.Null(smsRow.SentAt);
            Assert.False(string.IsNullOrWhiteSpace(smsRow.ErrorMessage));
        }
        finally
        {
            await _fixture.Factory.ExecuteRawAsync(WhatsAppResetSql);
        }
    }

    [Fact]
    public async Task User_without_message_permission_cannot_read_or_send_messages()
    {
        var (_, batchId) = await CreateOpenBatchAsync();
        var email = $"private-{Guid.NewGuid():N}@example.com";
        var application = await SubmitGuestAsync(batchId, UniquePhone(), email);
        await MarkVerifiedAsync(application.ApplicationId, ApplicationMessageChannels.Email, email);

        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<ApplicationMessagingService>();
            var result = await service.SendAsync(application.ApplicationId, ApplicationMessageChannels.Email,
                "محتوى سري للموظفين فقط", ApplicationMessageTemplates.Custom, "employee-4", null);
            Assert.Equal(ApplicationMessageSendStatus.Sent, result.Status);
        }

        var viewer = await SignInWithPermissionsAsync(AdminPermissions.ViewApplications);
        var html = WebUtility.HtmlDecode(
            await viewer.GetStringAsync($"/Applications/Details/{application.ApplicationId}"));
        Assert.DoesNotContain("محتوى سري للموظفين فقط", html);
        Assert.DoesNotContain("سجل رسائل الطلب", html);

        var denied = await viewer.PostFormAsync(
            "/portal/login",
            "/Applications/SendMessage",
            new Dictionary<string, string>
            {
                ["id"] = application.ApplicationId.ToString(),
                ["channel"] = ApplicationMessageChannels.Email,
                ["template"] = ApplicationMessageTemplates.Custom,
                ["messageBody"] = "محاولة غير مصرّح بها"
            });

        Assert.True(AppClient.IsDenied(denied));
        Assert.Equal(0, await _fixture.Factory.WithDbAsync(db => db.ApplicationMessages
            .CountAsync(m => m.ApplicationId == application.ApplicationId && m.Body == "محاولة غير مصرّح بها")));
    }

    [Fact]
    public async Task Course_scope_and_csrf_are_enforced_on_send()
    {
        var (allowedCourse, allowedBatch) = await CreateOpenBatchAsync();
        var (_, otherBatch) = await CreateOpenBatchAsync();
        var allowedEmail = $"scope-allowed-{Guid.NewGuid():N}@example.com";
        var otherEmail = $"scope-other-{Guid.NewGuid():N}@example.com";
        var allowed = await SubmitGuestAsync(allowedBatch, UniquePhone(), allowedEmail);
        var other = await SubmitGuestAsync(otherBatch, UniquePhone(), otherEmail);
        await MarkVerifiedAsync(allowed.ApplicationId, ApplicationMessageChannels.Email, allowedEmail);
        await MarkVerifiedAsync(other.ApplicationId, ApplicationMessageChannels.Email, otherEmail);

        var user = await CreateUserWithRoleAsync(new[] { AdminPermissions.MessageApplicants });
        await _fixture.Factory.AssignCoursesAsync(user.Username, allowedCourse);
        var client = await SignInAsync(user.Username, user.Password);

        Assert.True(await client.IsDeniedAsync($"/Applications/Details/{other.ApplicationId}"));
        Assert.True(await client.IsDeniedAsync($"/Applications?reviewId={other.ApplicationId}&panel=true"));
        Assert.True(await client.IsDeniedAsync($"/Applications?reviewId={other.ApplicationId}"));

        using var panel = await client.GetAsync($"/Applications?reviewId={allowed.ApplicationId}&panel=true");
        panel.EnsureSuccessStatusCode();
        Assert.True(panel.Headers.CacheControl?.NoStore == true);
        var markup = await panel.Content.ReadAsStringAsync();
        Assert.Contains($"data-application-review=\"{allowed.ApplicationId}\"", markup);
        Assert.DoesNotContain("admin-shell", markup);
        Assert.DoesNotContain("approveDecisionModal", markup);


        var outOfScope = await client.PostFormAsync(
            "/portal/login",
            "/Applications/SendMessage",
            new Dictionary<string, string>
            {
                ["id"] = other.ApplicationId.ToString(),
                ["channel"] = ApplicationMessageChannels.Email,
                ["template"] = ApplicationMessageTemplates.Custom,
                ["messageBody"] = "خارج النطاق"
            });
        Assert.True(AppClient.IsDenied(outOfScope));

        var noToken = await client.PostWithoutTokenAsync("/Applications/SendMessage",
            new Dictionary<string, string>
            {
                ["id"] = allowed.ApplicationId.ToString(),
                ["channel"] = ApplicationMessageChannels.Email,
                ["template"] = ApplicationMessageTemplates.Custom,
                ["messageBody"] = "بلا رمز"
            });
        Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);

        Assert.Equal(0, await _fixture.Factory.WithDbAsync(db => db.ApplicationMessages
            .CountAsync(m => m.ApplicationId == other.ApplicationId)));
    }

    [Fact]
    public async Task Automatic_guest_notifications_are_suppressed_while_verified_students_keep_them()
    {
        var (_, guestBatch) = await CreateOpenBatchAsync();
        var guest = await SubmitGuestAsync(guestBatch, UniquePhone(), $"guest-auto-{Guid.NewGuid():N}@example.com");

        var guestNotifications = await _fixture.Factory.WithDbAsync(db => db.Notifications
            .CountAsync(n => n.RelatedEntityType == "Application" && n.RelatedEntityId == guest.ApplicationId));
        var guestInbox = await _fixture.Factory.WithDbAsync(db => db.InAppNotifications
            .CountAsync(n => n.StudentId == guest.StudentId));
        Assert.Equal(0, guestNotifications);
        Assert.Equal(0, guestInbox);

        var (_, verifiedBatch) = await CreateOpenBatchAsync();
        var verifiedPhone = UniquePhone();
        var normalizedPhone = PhoneNumbers.Normalize(verifiedPhone)!;
        var verifiedStudentId = await _fixture.Factory.WithDbAsync(async db =>
        {
            var student = new Student
            {
                StudentNumber = $"STU-VER-{Guid.NewGuid():N}"[..20],
                FullName = "طالب موثّق",
                FullNameArabic = "طالب موثّق",
                Phone = normalizedPhone,
                PhoneVerifiedAt = DateTime.Now,
                Status = StudentStatuses.Active,
                CreatedAt = DateTime.Now
            };
            db.Students.Add(student);
            await db.SaveChangesAsync();
            return student.StudentId;
        });

        Application verifiedApplication;
        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var workflow = scope.ServiceProvider.GetRequiredService<EnrollmentWorkflowService>();
            verifiedApplication = await workflow.SubmitAsync(new ApplicationSubmission
            {
                Profile = new StudentProfile
                {
                    FullNameArabic = "طالب موثّق",
                    Phone = verifiedPhone,
                    Gender = "Male"
                },
                BatchId = verifiedBatch
            });
        }

        Assert.Equal(verifiedStudentId, verifiedApplication.StudentId);
        var notificationCount = await _fixture.Factory.WithDbAsync(db => db.Notifications
            .CountAsync(n => n.NotificationType == "ApplicationSubmitted" &&
                             n.RelatedEntityType == "Application" &&
                             n.RelatedEntityId == verifiedApplication.ApplicationId));
        var inboxCount = await _fixture.Factory.WithDbAsync(db => db.InAppNotifications
            .CountAsync(n => n.StudentId == verifiedStudentId));
        Assert.Equal(1, notificationCount);
        Assert.Equal(1, inboxCount);
    }

    [Theory]
    [InlineData("Approve", ApplicationStages.Approved, ApplicationStages.Enrolled)]
    [InlineData("Cancel", ApplicationStages.Cancelled, null)]
    [InlineData("Reject", ApplicationStages.Rejected, null)]
    [InlineData("Waitlist", ApplicationStages.Waitlisted, null)]
    public async Task Explicit_notification_off_commits_decision_without_any_notice_to_that_applicant(
        string action, string targetStage, string? alternateStage)
    {
        var (_, batchId) = await CreateOpenBatchAsync();
        var phone = UniquePhone();
        var studentId = await _fixture.Factory.WithDbAsync(async db =>
        {
            var student = new Student
            {
                StudentNumber = $"STU-QUIET-{Guid.NewGuid():N}"[..20],
                FullName = "طالب اختبار القرار",
                FullNameArabic = "طالب اختبار القرار",
                Phone = PhoneNumbers.Normalize(phone)!,
                PhoneVerifiedAt = DateTime.Now,
                Status = StudentStatuses.Active,
                CreatedAt = DateTime.Now
            };
            db.Students.Add(student);
            await db.SaveChangesAsync();
            return student.StudentId;
        });
        Application app;
        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var workflow = scope.ServiceProvider.GetRequiredService<EnrollmentWorkflowService>();
            app = await workflow.SubmitAsync(new ApplicationSubmission
            {
                Profile = new StudentProfile { FullNameArabic = "طالب اختبار القرار", Phone = phone, Gender = "Male" },
                BatchId = batchId
            });
        }
        Assert.Equal(studentId, app.StudentId);
        var manager = await SignInWithPermissionsAsync(AdminPermissions.ManageApplications);
        var url = $"/Applications?reviewId={app.ApplicationId}";
        var response = await manager.PostFormAsync(url, $"/Applications/{action}", new Dictionary<string, string>
        {
            ["id"] = app.ApplicationId.ToString(),
            ["reason"] = "اختبار مسار القرار دون إشعار",
            ["returnUrl"] = url,
            ["sendMessage"] = "false",
            ["messageBody"] = "لا ينبغي إرسال هذه المسودة",
            ["messageChannel"] = ApplicationMessageChannels.WhatsApp
        });
        response.EnsureSuccessStatusCode();
        var saved = await LoadApplicationAsync(app.ApplicationId);
        Assert.Contains(saved.Stage, new[] { targetStage, alternateStage });
        Assert.Equal(0, await _fixture.Factory.WithDbAsync(db => db.ApplicationMessages.CountAsync(m => m.ApplicationId == app.ApplicationId)));
        Assert.Equal(0, await _fixture.Factory.WithDbAsync(db => db.Notifications.CountAsync(n =>
            n.NotificationType != NotificationTypes.ApplicationSubmitted &&
            ((n.RelatedEntityType == "Application" && n.RelatedEntityId == app.ApplicationId) ||
             (n.RelatedEntityType == ApplicationWhatsAppReviewService.EventEntity && n.RelatedEntityId == app.ApplicationId) ||
             (saved.EnrollmentId != null && n.RelatedEntityType == "Enrollment" && n.RelatedEntityId == saved.EnrollmentId)))));
        Assert.Equal(1, await _fixture.Factory.WithDbAsync(db => db.InAppNotifications.CountAsync(n => n.StudentId == studentId)));
    }

    [Fact]
    public async Task Message_history_survives_linking_the_application_to_a_student()
    {
        var (_, batchId) = await CreateOpenBatchAsync();
        var email = $"history-{Guid.NewGuid():N}@example.com";
        var application = await SubmitGuestAsync(batchId, UniquePhone(), email);
        await MarkVerifiedAsync(application.ApplicationId, ApplicationMessageChannels.Email, email);

        int messageId;
        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<ApplicationMessagingService>();
            var result = await service.SendAsync(application.ApplicationId, ApplicationMessageChannels.Email,
                "رسالة تبقى بعد الربط", ApplicationMessageTemplates.Custom, "employee-5", null);
            Assert.Equal(ApplicationMessageSendStatus.Sent, result.Status);
            messageId = result.MessageId!.Value;
        }

        var replacementStudentId = await _fixture.Factory.WithDbAsync(async db =>
        {
            var student = new Student
            {
                StudentNumber = $"STU-LINK-{Guid.NewGuid():N}"[..20],
                FullName = "طالب مرتبط",
                FullNameArabic = "طالب مرتبط",
                Phone = PhoneNumbers.Normalize(UniquePhone())!,
                PhoneVerifiedAt = DateTime.Now,
                Status = StudentStatuses.Active,
                CreatedAt = DateTime.Now
            };
            db.Students.Add(student);
            await db.SaveChangesAsync();

            var row = await db.Applications.SingleAsync(a => a.ApplicationId == application.ApplicationId);
            row.StudentId = student.StudentId;
            await db.SaveChangesAsync();
            return student.StudentId;
        });

        Assert.True(replacementStudentId > 0);

        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<ApplicationMessagingService>();
            var timeline = await service.GetTimelineAsync(application.ApplicationId);
            var message = Assert.Single(timeline);
            Assert.Equal(messageId, message.MessageId);
            Assert.Equal("رسالة تبقى بعد الربط", message.Body);
            Assert.Equal(ApplicationMessageStatuses.Sent, message.Status);
        }

        var stored = await _fixture.Factory.WithDbAsync(db => db.ApplicationMessages.AsNoTracking()
            .SingleAsync(m => m.MessageId == messageId));
        Assert.Equal(application.ApplicationId, stored.ApplicationId);
        Assert.Equal(application.StudentId, stored.StudentId);
    }

    [Fact]
    public async Task Staff_confirmation_sends_one_ordinary_WhatsApp_message_without_verifying_the_contact()
    {
        var (courseId, batchId) = await CreateOpenBatchAsync();
        var app = await SubmitGuestAsync(batchId, UniquePhone(), null);
        using var scope = _fixture.Factory.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<ApplicationMessagingService>();
        var reviews = scope.ServiceProvider.GetRequiredService<ApplicationWhatsAppReviewService>();
        var db = scope.ServiceProvider.GetRequiredService<ECertDbContext>();
        var actor = "test-recipient-review";
        var target = Assert.IsType<ApplicationWhatsAppTarget>(reviews.ManualTarget(app, actor));
        var check = new ApplicationWhatsAppCheck(target.Token);
        const string text = "تفاصيل تجريبية عن طلب الالتحاق";

        Assert.Equal(ApplicationMessageSendStatus.Forbidden, (await service.SendAsync(app.ApplicationId,
            ApplicationMessageChannels.WhatsApp, text, null, actor, Array.Empty<int>(), staffCheck: check)).Status);
        Assert.Equal(ApplicationMessageSendStatus.Invalid, (await service.SendAsync(app.ApplicationId,
            ApplicationMessageChannels.WhatsApp, text, null, "other-user", null, staffCheck: check)).Status);
        Assert.Equal(ApplicationMessageSendStatus.Invalid, (await service.SendAsync(app.ApplicationId,
            ApplicationMessageChannels.WhatsApp, "رمز الدخول: 123456", null, actor, null, staffCheck: check)).Status);
        Assert.Equal(ApplicationMessageSendStatus.Unverified, (await service.SendAsync(app.ApplicationId,
            ApplicationMessageChannels.Email, text, null, actor, null, staffCheck: check)).Status);

        var result = await service.SendAsync(app.ApplicationId, ApplicationMessageChannels.WhatsApp,
            text, null, actor, new[] { courseId }, staffCheck: check);
        Assert.Equal(ApplicationMessageSendStatus.Queued, result.Status);
        var message = await db.ApplicationMessages.AsNoTracking().Include(m => m.Notification)
            .SingleAsync(m => m.MessageId == result.MessageId);
        Assert.Equal(text, message.Body);
        Assert.Equal(target.Phone, message.Recipient);
        Assert.Equal(ApplicationWhatsAppReviewService.ConfirmedManualEntity, message.Notification!.RelatedEntityType);
        Assert.False(message.Notification.ShowInPortal);
        Assert.False(await db.ApplicationContactVerifications.AnyAsync(v => v.ApplicationId == app.ApplicationId));
        Assert.True(await db.AuditLogs.AnyAsync(l => l.Action == "ConfirmApplicationWhatsAppManual" &&
            l.UserName == actor && l.EntityId == message.MessageId));

        await _fixture.Factory.WithDbAsync(async d =>
        {
            var fresh = await d.Applications.SingleAsync(a => a.ApplicationId == app.ApplicationId);
            fresh.SubmittedPhone = UniquePhone();
            await d.SaveChangesAsync();
            return true;
        });
        using var secondScope = _fixture.Factory.Services.CreateScope();
        var second = secondScope.ServiceProvider.GetRequiredService<ApplicationMessagingService>();
        Assert.Equal(ApplicationMessageSendStatus.Invalid, (await second.SendAsync(app.ApplicationId,
            ApplicationMessageChannels.WhatsApp, text, null, actor, null, staffCheck: check)).Status);
        // Test the delivery predicate independently from any network provider.
        message.Notification.Status = ApplicationMessageStatuses.Queued;
        var queued = new WhatsAppMessageJob(message.Notification.NotificationId, message.Notification.Recipient,
            message.Recipient, message.Body);
        Assert.False(await reviews.IsDeliveryCurrentAsync(message.Notification, queued, default));
    }

    [Fact]
    public async Task Automatic_WhatsApp_waits_for_authorized_review_and_cancel_keeps_the_decision()
    {
        var (_, batchId) = await CreateOpenBatchAsync();
        var app = await SubmitGuestAsync(batchId, UniquePhone(), null);
        var manager = await SignInWithPermissionsAsync(AdminPermissions.ManageApplications);
        var url = $"/Applications/Details/{app.ApplicationId}";
        var rejection = await manager.PostFormAsync(url, "/Applications/Reject", new Dictionary<string, string>
        {
            ["id"] = app.ApplicationId.ToString(), ["reason"] = "سبب تجريبي للرفض"
        });
        rejection.EnsureSuccessStatusCode();
        var row = await _fixture.Factory.WithDbAsync(db => db.Notifications.AsNoTracking().SingleAsync(n =>
            n.RelatedEntityId == app.ApplicationId && n.RelatedEntityType == ApplicationWhatsAppReviewService.EventEntity &&
            n.NotificationType == NotificationTypes.ApplicationRejected));
        Assert.Equal(ApplicationWhatsAppReviewService.Pending, row.Status);
        Assert.Contains("سبب تجريبي للرفض", row.Message);
        Assert.Null(row.SentAt);

        var html = WebUtility.HtmlDecode(await manager.GetStringAsync(url));
        Assert.Contains("مراجعة الإشعار", html);
        Assert.DoesNotContain("كيف تأكدت من صاحب الرقم؟", html);
        Assert.Contains("تأكدت أن الرقم يخص صاحب الطلب.", html);
        var ticket = System.Text.RegularExpressions.Regex.Match(html, "name=\"token\" type=\"hidden\" value=\"([^\"]+)\"").Groups[1].Value;
        Assert.NotEmpty(ticket);
        var fields = new Dictionary<string, string>
        {
            ["id"] = app.ApplicationId.ToString(), ["messageId"] = row.NotificationId.ToString(),
            ["token"] = ticket, ["decision"] = "send"
        };
        var viewer = await SignInWithPermissionsAsync(AdminPermissions.ViewApplications);
        Assert.DoesNotContain("إشعارات واتساب للطلب", WebUtility.HtmlDecode(await viewer.GetStringAsync(url)));
        Assert.True(AppClient.IsDenied(await viewer.PostFormAsync("/portal/login", "/Applications/ReviewWhatsApp", fields)));
        Assert.Equal(HttpStatusCode.BadRequest,
            (await manager.PostWithoutTokenAsync("/Applications/ReviewWhatsApp", fields)).StatusCode);
        var noAffirmation = await manager.PostFormAsync(url, "/Applications/ReviewWhatsApp", fields);
        Assert.Contains("لم تُرسل الرسالة", WebUtility.HtmlDecode(await noAffirmation.Content.ReadAsStringAsync()));
        Assert.Equal(ApplicationWhatsAppReviewService.Pending, await _fixture.Factory.WithDbAsync(db =>
            db.Notifications.Where(n => n.NotificationId == row.NotificationId).Select(n => n.Status).SingleAsync()));

        fields["decision"] = "cancel";
        (await manager.PostFormAsync(url, "/Applications/ReviewWhatsApp", fields)).EnsureSuccessStatusCode();
        Assert.Equal(ApplicationWhatsAppReviewService.Cancelled, await _fixture.Factory.WithDbAsync(db =>
            db.Notifications.Where(n => n.NotificationId == row.NotificationId).Select(n => n.Status).SingleAsync()));
        Assert.Equal(ApplicationStages.Rejected, (await LoadApplicationAsync(app.ApplicationId)).Stage);

        fields["decision"] = "send";
        fields["attested"] = "true";
        var replay = await manager.PostFormAsync(url, "/Applications/ReviewWhatsApp", fields);
        Assert.Contains("لم تُرسل الرسالة", WebUtility.HtmlDecode(await replay.Content.ReadAsStringAsync()));
        Assert.Equal(ApplicationWhatsAppReviewService.Cancelled, await _fixture.Factory.WithDbAsync(db =>
            db.Notifications.Where(n => n.NotificationId == row.NotificationId).Select(n => n.Status).SingleAsync()));
    }

    [Fact]
    public async Task Automatic_staff_review_queues_the_exact_message_once_and_refuses_a_changed_preview()
    {
        var (_, batchId) = await CreateOpenBatchAsync();
        var app = await SubmitGuestAsync(batchId, UniquePhone(), null);
        using var scope = _fixture.Factory.Services.CreateScope();
        var reviews = scope.ServiceProvider.GetRequiredService<ApplicationWhatsAppReviewService>();
        var db = scope.ServiceProvider.GetRequiredService<ECertDbContext>();
        var stage = await db.Applications.SingleAsync(a => a.ApplicationId == app.ApplicationId);
        stage.Stage = ApplicationStages.Rejected;
        await db.SaveChangesAsync();
        const string text = "لم يُقبل طلبك التجريبي لأن الدفعة مكتملة.";
        await reviews.QueueEventAsync(stage, NotificationTypes.ApplicationRejected, text,
            "Application", app.ApplicationId);
        var original = Assert.Single(await reviews.ReviewsAsync(stage, "reviewer"), r => r.Body == text);
        Assert.NotNull(original.Token);
        var row = await db.Notifications.SingleAsync(n => n.NotificationId == original.Id);
        row.Message = text + " أُضيفت عبارة بعد المعاينة.";
        await db.SaveChangesAsync();
        Assert.False(await reviews.DecideAsync(stage, original.Id, "reviewer", original.Token!, true, true));
        var updated = (await reviews.ReviewsAsync(stage, "reviewer")).Single(r => r.Id == original.Id);
        Assert.False(await reviews.DecideAsync(stage, updated.Id, "other-reviewer", updated.Token!, true, true));
        Assert.True(await reviews.DecideAsync(stage, updated.Id, "reviewer", updated.Token!, true, true));
        Assert.False(await reviews.DecideAsync(stage, updated.Id, "reviewer", updated.Token!, true, true));
        var persisted = await db.Notifications.AsNoTracking().SingleAsync(n => n.NotificationId == original.Id);
        Assert.Equal(updated.Body, persisted.Message);
        Assert.Equal(updated.Phone, persisted.PhoneNumber);
        Assert.Equal(ApplicationWhatsAppReviewService.ConfirmedEventEntity, persisted.RelatedEntityType);
        Assert.True(await db.AuditLogs.AnyAsync(a => a.EntityId == original.Id && a.UserName == "reviewer" &&
            a.Action == "ConfirmApplicationWhatsAppEvent"));
    }

    private async Task<(int CourseId, int BatchId)> CreateOpenBatchAsync()
    {
        var courseId = await _fixture.Factory.CreateCourseAsync($"دورة مراسلة {Guid.NewGuid():N}"[..28]);
        var batchId = await _fixture.Factory.WithDbAsync(async db =>
        {
            var batch = new CourseBatch
            {
                CourseId = courseId,
                BatchCode = $"B-{Guid.NewGuid():N}"[..12],
                Name = "دفعة مراسلة",
                Capacity = 10,
                Status = BatchStatuses.Open,
                DeliveryMode = DeliveryModes.InPerson,
                Price = 500m,
                SeatHoldHours = 72,
                PaymentPolicy = PaymentPolicies.AnyPayment,
                StartDate = DateTime.Today.AddDays(40),
                CreatedAt = DateTime.Now
            };
            db.CourseBatches.Add(batch);
            await db.SaveChangesAsync();
            return batch.BatchId;
        });

        return (courseId, batchId);
    }

    private async Task<Application> SubmitGuestAsync(int batchId, string phone, string? email)
    {
        Application application;
        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var workflow = scope.ServiceProvider.GetRequiredService<EnrollmentWorkflowService>();
            application = await workflow.SubmitAsync(new ApplicationSubmission
            {
                Profile = new StudentProfile
                {
                    FullNameArabic = "متقدم ضيف",
                    FullNameEnglish = "Guest Applicant",
                    Gender = "Male",
                    Phone = phone,
                    Email = email
                },
                BatchId = batchId
            });
        }

        await _fixture.Factory.WithDbAsync(async db =>
        {
            var row = await db.Applications.SingleAsync(a => a.ApplicationId == application.ApplicationId);
            var studentId = row.StudentId;
            row.StudentId = null;
            row.IdentityStatus = ApplicationIdentityStatuses.Unresolved;
            if (studentId is int id)
            {
                var student = await db.Students.FindAsync(id);
                if (student != null) db.Students.Remove(student);
            }
            await db.SaveChangesAsync();
            return true;
        });

        return await LoadApplicationAsync(application.ApplicationId);
    }

    private Task<Application> LoadApplicationAsync(int applicationId) =>
        _fixture.Factory.WithDbAsync(db => db.Applications.AsNoTracking()
            .SingleAsync(a => a.ApplicationId == applicationId));

    private Task<Student> LoadStudentAsync(int studentId) =>
        _fixture.Factory.WithDbAsync(db => db.Students.AsNoTracking()
            .SingleAsync(s => s.StudentId == studentId));

    private async Task MarkVerifiedAsync(int applicationId, string channel, string destination)
    {
        using var scope = _fixture.Factory.Services.CreateScope();
        var policy = scope.ServiceProvider.GetRequiredService<ApplicationMessagingPolicy>();
        await policy.MarkContactVerifiedAsync(applicationId, channel, destination,
            ApplicationContactVerificationMethods.Otp, "otp-test");
    }

    private async Task WaitForMessageStatusAsync(
        int applicationId, int messageId, string expectedStatus, int seconds = 120)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        string? deliveryStatus = null;
        while (DateTime.UtcNow < deadline)
        {
            deliveryStatus = await _fixture.Factory.WithDbAsync(async db =>
            {
                var notificationId = await db.ApplicationMessages.AsNoTracking()
                    .Where(m => m.MessageId == messageId)
                    .Select(m => m.NotificationId)
                    .SingleAsync();
                if (notificationId is null) return null;
                return await db.Notifications.AsNoTracking()
                    .Where(n => n.NotificationId == notificationId)
                    .Select(n => n.Status)
                    .SingleAsync();
            });

            if (deliveryStatus == expectedStatus)
            {
                // The timeline refresh copies the delivery outcome onto the durable message row.
                using var scope = _fixture.Factory.Services.CreateScope();
                var service = scope.ServiceProvider.GetRequiredService<ApplicationMessagingService>();
                await service.GetTimelineAsync(applicationId);
                return;
            }

            await Task.Delay(500);
        }

        Assert.Fail(
            $"Delivery row for message {messageId} stayed {deliveryStatus ?? "missing"}; expected {expectedStatus}.");
    }

    private static string UniquePhone() => $"+9677{Random.Shared.Next(10000000, 99999999)}";

    private async Task<AppClient> SignInWithPermissionsAsync(params string[] permissionNames)
    {
        var user = await CreateUserWithRoleAsync(permissionNames);
        return await SignInAsync(user.Username, user.Password);
    }

    private async Task<AppClient> SignInAsync(string username, string password)
    {
        var client = AppClient.Create(_fixture.Factory);
        var landing = await client.LoginAsync(username, password);
        Assert.Equal("/Dashboard", landing);
        return client;
    }

    private async Task<TestUser> CreateUserWithRoleAsync(IEnumerable<string> permissionNames)
    {
        var admin = AppClient.Create(_fixture.Factory);
        var landing = await admin.LoginAsync("admin", TestAppFactory.AdminPassword);
        Assert.Equal("/Dashboard", landing);

        var suffix = Guid.NewGuid().ToString("N")[..8];
        var roleName = $"دور مراسلة {suffix}";
        var username = $"msg{suffix}";

        var permissionIds = new List<int>();
        foreach (var name in permissionNames)
            permissionIds.Add(await _fixture.Factory.PermissionIdAsync(name));

        var roleFields = new List<KeyValuePair<string, string>>
        {
            new("RoleName", roleName),
            new("Description", "دور اختبار مراسلة الطلبات")
        };
        roleFields.AddRange(permissionIds.Select(id => new KeyValuePair<string, string>("PermissionIds", id.ToString())));
        (await admin.PostFormAsync("/Roles/Create", "/Roles/Create", roleFields)).EnsureSuccessStatusCode();

        var roleId = await _fixture.Factory.RoleIdAsync(roleName);
        var userFields = new List<KeyValuePair<string, string>>
        {
            new("Username", username),
            new("FullName", "مسؤول المراسلة"),
            new("Email", $"{username}@example.com"),
            new("Phone", "0500000000"),
            new("Password", UserPassword),
            new("RoleId", roleId.ToString())
        };
        (await admin.PostFormAsync("/Users/Create", "/Users/Create", userFields)).EnsureSuccessStatusCode();

        return new TestUser(username, UserPassword);
    }

    private sealed record TestUser(string Username, string Password);
}
