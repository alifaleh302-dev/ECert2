using System.Net;
using System.Text.Json;
using ECert.Data;
using ECert.Models;
using ECert.Services;
using ECert.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ECert.Tests;

/// <summary>Drives the new lifecycle actions through the real MVC screens.</summary>
[Collection(AppCollection.Name)]
public class EnrollmentLifecycleUiTests
{
    private readonly AppFixture _fixture;

    public EnrollmentLifecycleUiTests(AppFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task Admin_reviews_and_cancels_an_application_in_the_list_workspace()
    {
        var (_, batchId) = await CreateBatchWithCourseAsync();
        var application = await SubmitAsync(batchId, "0771112501");
        var client = await SignInAdminAsync();

        var detailsPath = $"/Applications/Details/{application.ApplicationId}";
        Assert.Equal(ApplicationStages.UnderReview, await _fixture.Factory.WithDbAsync(db =>
            db.Applications.Where(a => a.ApplicationId == application.ApplicationId)
                .Select(a => a.Stage).SingleAsync()));

        using var legacy = await client.GetAsync(detailsPath);
        legacy.EnsureSuccessStatusCode();
        Assert.Equal($"?reviewId={application.ApplicationId}", legacy.RequestMessage!.RequestUri!.Query);
        var detailsHtml = await legacy.Content.ReadAsStringAsync();
        Assert.Contains($"data-application-review=\"{application.ApplicationId}\"", detailsHtml);
        Assert.DoesNotContain("applicationFullDetails", detailsHtml);
        Assert.Contains("قبول وحجز مقعد", detailsHtml);
        Assert.Contains("قائمة الانتظار", detailsHtml);
        Assert.Contains("رفض", detailsHtml);
        Assert.Contains("إلغاء الطلب", detailsHtml);
        Assert.DoesNotContain("سجل رسائل الطلب", detailsHtml);
        Assert.Contains("approveDecisionModal", detailsHtml);
        Assert.Contains("waitlistDecisionModal", detailsHtml);
        Assert.Contains("rejectDecisionModal", detailsHtml);
        Assert.Contains("cancelDecisionModal", detailsHtml);
        Assert.DoesNotContain("تغيير القالب", detailsHtml);
        Assert.Contains("إرسال إشعار للطالب", detailsHtml);
        foreach (var action in new[] { "approve", "waitlist", "reject", "cancel" })
        {
            var footerStart = detailsHtml.IndexOf("<div class=\"modal-footer\">",
                detailsHtml.IndexOf($"id=\"{action}DecisionModal\"", StringComparison.Ordinal), StringComparison.Ordinal);
            var formEnd = detailsHtml.IndexOf("</form>", footerStart, StringComparison.Ordinal);
            var footer = detailsHtml[footerStart..formEnd];
            Assert.Contains($"id=\"noticeStatus-{action}\" data-decision-state aria-live=\"polite\">سيُحفظ القرار بدون إشعار الطالب", footer);
            Assert.Contains($"data-submit-button aria-describedby=\"noticeStatus-{action}\"", footer);
        }
        Assert.DoesNotContain("بيانات الدخول", detailsHtml);
        Assert.DoesNotContain("مراسلة المتقدم", detailsHtml);
        Assert.DoesNotContain("بدء المراجعة", detailsHtml);

        var token = await client.FetchTokenAsync(detailsPath);
        var cancelled = await client.PostFormWithTokenAsync(
            token,
            $"/Applications/Cancel?id={application.ApplicationId}",
            new[]
            {
                new KeyValuePair<string, string>("reason", "إلغاء من الاختبار"),
                new KeyValuePair<string, string>("returnUrl", detailsPath)
            });
        cancelled.EnsureSuccessStatusCode();

        Assert.Equal(ApplicationStages.Cancelled, await _fixture.Factory.WithDbAsync(db =>
            db.Applications.Where(a => a.ApplicationId == application.ApplicationId)
                .Select(a => a.Stage).SingleAsync()));
    }

    [Theory]
    [InlineData("Approve", ApplicationStages.Approved)]
    [InlineData("Waitlist", ApplicationStages.Waitlisted)]
    [InlineData("Reject", ApplicationStages.Rejected)]
    [InlineData("Cancel", ApplicationStages.Cancelled)]
    [InlineData("Approve", ApplicationStages.Waitlisted, true)]
    [InlineData("Reject", ApplicationStages.UnderReview, false, true)]
    public async Task Origin_panel_returns_toast_data_for_saved_decisions_and_retains_failed_confirmation(
        string action, string expectedStage, bool fullBatch = false, bool invalid = false)
    {
        var (_, batchId) = await CreateBatchWithCourseAsync();
        await _fixture.Factory.WithDbAsync(async db =>
        {
            var batch = await db.CourseBatches.SingleAsync(b => b.BatchId == batchId);
            batch.PriceOverride = 15000;
            if (fullBatch) batch.Capacity = 1;
            return await db.SaveChangesAsync();
        });
        var application = await SubmitAsync(batchId, $"07711125{action.Length:00}{(int)action[0] % 10}{(fullBatch ? 1 : invalid ? 2 : 0)}");
        if (fullBatch)
        {
            var seatHolder = await SubmitAsync(batchId, "07711125777");
            using var scope = _fixture.Factory.Services.CreateScope();
            var workflow = scope.ServiceProvider.GetRequiredService<EnrollmentWorkflowService>();
            var reserved = await workflow.ApproveAsync(seatHolder.ApplicationId, "test", notifyApplicant: false);
            Assert.Equal(ApplicationStages.Approved, reserved.Stage);
        }
        using var http = _fixture.Factory.CreateClient();
        var client = new AppClient(http);
        Assert.Equal("/Dashboard", await client.LoginAsync("admin", TestAppFactory.AdminPassword));
        var path = $"/Applications/{action}/{application.ApplicationId}";
        var tokenPath = $"/Applications?reviewId={application.ApplicationId}&panel=true";
        var token = await client.FetchTokenAsync(tokenPath);
        using var request = new HttpRequestMessage(HttpMethod.Post, path);
        request.Headers.Add("X-Application-Decision-Panel", "1");
        request.Content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["reason"] = invalid ? "   " : "سبب تجريبي",
            ["returnUrl"] = "/Students",
            ["sendMessage"] = "false",
            ["acknowledgeUnverified"] = "true",
            ["__RequestVerificationToken"] = token
        });
        using var response = await http.SendAsync(request);
        response.EnsureSuccessStatusCode();
        Assert.Equal(path, response.RequestMessage!.RequestUri!.AbsolutePath);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var body = await response.Content.ReadAsStringAsync();
        if (invalid)
        {
            Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
            Assert.Contains($"data-application-review=\"{application.ApplicationId}\"", body);
            Assert.Contains("data-open-modal=\"reject\"", body);
            Assert.Contains("سبب الرفض مطلوب.", WebUtility.HtmlDecode(body));
            Assert.DoesNotContain("alert-success", body);
        }
        else
        {
            Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
            using var json = JsonDocument.Parse(body);
            var feedback = json.RootElement;
            Assert.Equal(application.ApplicationId, feedback.GetProperty("applicationId").GetInt32());
            Assert.Equal(ApplicationStages.Label(expectedStage), feedback.GetProperty("stageLabel").GetString());
            Assert.False(feedback.TryGetProperty("error", out _));
            if (fullBatch)
            {
                Assert.Contains("الدفعة ممتلئة", feedback.GetProperty("warning").GetString());
                Assert.False(feedback.TryGetProperty("success", out _));
            }
            else
            {
                Assert.StartsWith("تم", feedback.GetProperty("success").GetString());
                Assert.False(feedback.TryGetProperty("warning", out _));
            }
        }

        Assert.Equal(expectedStage, await _fixture.Factory.WithDbAsync(db => db.Applications
            .Where(a => a.ApplicationId == application.ApplicationId).Select(a => a.Stage).SingleAsync()));
    }

    [Fact]
    public async Task Related_admin_pages_link_directly_to_the_applications_panel()
    {
        var (_, batchId) = await CreateBatchWithCourseAsync();
        var application = await SubmitAsync(batchId, "0771112588");
        using var scope = _fixture.Factory.Services.CreateScope();
        var workflow = scope.ServiceProvider.GetRequiredService<EnrollmentWorkflowService>();
        var accepted = await workflow.ApproveAsync(application.ApplicationId, "test", notifyApplicant: false);
        var invoiceId = await _fixture.Factory.WithDbAsync(db => db.Invoices
            .Where(i => i.RegistrationId == accepted.EnrollmentId).Select(i => i.InvoiceId).SingleAsync());
        var client = await SignInAdminAsync();
        var expectedLink = $"href=\"/Applications?reviewId={application.ApplicationId}\"";
        foreach (var path in new[]
        {
            "/Dashboard", $"/BatchesManage/Details/{batchId}", $"/Invoices/Details/{invoiceId}",
            $"/Students/Details/{application.StudentId}"
        })
        {
            var html = await client.GetStringAsync(path);
            Assert.True(html.Contains(expectedLink, StringComparison.Ordinal), $"Application panel link missing on {path}.");
            Assert.DoesNotContain($"/Applications/Details/{application.ApplicationId}", html);
        }
    }

    [Fact]
    public async Task Admin_merges_a_duplicate_student_from_the_merge_page()
    {
        var (_, keeperBatch) = await CreateBatchWithCourseAsync();
        var (_, duplicateBatch) = await CreateBatchWithCourseAsync();
        var keeper = await SubmitAsync(keeperBatch, "0771112502");
        var duplicate = await SubmitAsync(duplicateBatch, "0771112503");
        var keeperStudentId = keeper.StudentId
            ?? throw new InvalidOperationException("Keeper application was not linked to a student.");

        var client = await SignInAdminAsync();
        var pagePath = $"/Students/Merge/{duplicate.StudentId}";
        Assert.True(await client.CanOpenAsync(pagePath));

        var token = await client.FetchTokenAsync(pagePath);
        var response = await client.PostFormWithTokenAsync(
            token,
            pagePath,
            new[] { new KeyValuePair<string, string>("targetStudentId", keeperStudentId.ToString()) });
        response.EnsureSuccessStatusCode();

        var merged = await _fixture.Factory.WithDbAsync(db =>
            db.Students.AsNoTracking().SingleAsync(s => s.StudentId == duplicate.StudentId));
        var moved = await _fixture.Factory.WithDbAsync(db =>
            db.Applications.CountAsync(a => a.StudentId == keeper.StudentId));

        Assert.Equal(StudentStatuses.Merged, merged.Status);
        Assert.Equal(keeper.StudentId, merged.MergedIntoStudentId);
        Assert.Equal(2, moved);

        var keeperPage = await client.GetAsync($"/Students/Details/{keeper.StudentId}");
        keeperPage.EnsureSuccessStatusCode();
        var html = await keeperPage.Content.ReadAsStringAsync();
        Assert.Contains("هويات دُمجت في هذا الملف", html);
    }

    [Fact]
    public async Task Closing_a_batch_from_the_screen_completes_its_enrollments()
    {
        var (_, batchId) = await CreateBatchWithCourseAsync();
        var application = await SubmitAsync(batchId, "0771112504");

        int enrollmentId;
        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var workflow = scope.ServiceProvider.GetRequiredService<EnrollmentWorkflowService>();
            var approved = await workflow.ApproveAsync(application.ApplicationId, "test");
            enrollmentId = approved.EnrollmentId!.Value;
        }

        await _fixture.Factory.WithDbAsync(async db =>
        {
            var enrollment = await db.Registrations.SingleAsync(r => r.RegistrationId == enrollmentId);
            enrollment.Status = EnrollmentStatuses.Accepted;
            var app = await db.Applications.SingleAsync(a => a.ApplicationId == application.ApplicationId);
            app.Stage = ApplicationStages.Enrolled;
            var batch = await db.CourseBatches.SingleAsync(b => b.BatchId == batchId);
            batch.Status = BatchStatuses.InProgress;
            await db.SaveChangesAsync();
            return true;
        });

        var client = await SignInAdminAsync();
        var batchPath = $"/BatchesManage/Details/{batchId}";
        var token = await client.FetchTokenAsync(batchPath);
        var completeResponse = await client.PostFormWithTokenAsync(
            token,
            $"/BatchesManage/CompleteEnrollment?id={batchId}",
            new[]
            {
                new KeyValuePair<string, string>("enrollmentId", enrollmentId.ToString()),
                new KeyValuePair<string, string>("note", "اجتاز المتدرب")
            });
        completeResponse.EnsureSuccessStatusCode();

        token = await client.FetchTokenAsync(batchPath);
        var response = await client.PostFormWithTokenAsync(
            token,
            $"/BatchesManage/ChangeStatus?id={batchId}",
            new[] { new KeyValuePair<string, string>("status", BatchStatuses.Completed) });
        response.EnsureSuccessStatusCode();

        var result = await _fixture.Factory.WithDbAsync(async db => new
        {
            Batch = await db.CourseBatches.AsNoTracking().SingleAsync(b => b.BatchId == batchId),
            Enrollment = await db.Registrations.AsNoTracking().SingleAsync(r => r.RegistrationId == enrollmentId)
        });

        Assert.Equal(BatchStatuses.Completed, result.Batch.Status);
        Assert.Equal(EnrollmentStatuses.Completed, result.Enrollment.Status);
        Assert.NotNull(result.Enrollment.CompletedAt);
    }

    private async Task<AppClient> SignInAdminAsync()
    {
        var client = AppClient.Create(_fixture.Factory);
        Assert.Equal("/Dashboard", await client.LoginAsync("admin", TestAppFactory.AdminPassword));
        return client;
    }

    private async Task<Application> SubmitAsync(int batchId, string phone)
    {
        using var scope = _fixture.Factory.Services.CreateScope();
        var workflow = scope.ServiceProvider.GetRequiredService<EnrollmentWorkflowService>();
        return await workflow.SubmitAsync(new ApplicationSubmission
        {
            BatchId = batchId,
            Profile = new StudentProfile
            {
                FullNameArabic = "طالب واجهة دورة الحياة",
                FullNameEnglish = "Lifecycle UI Student",
                Gender = "Male",
                Phone = phone,
                Email = $"{phone}@example.com"
            }
        });
    }

    private async Task<(int CourseId, int BatchId)> CreateBatchWithCourseAsync()
    {
        var courseId = await _fixture.Factory.CreateCourseAsync($"واجهة حياة {Guid.NewGuid():N}"[..26]);
        var batchId = await _fixture.Factory.WithDbAsync(async db =>
        {
            var batch = new CourseBatch
            {
                CourseId = courseId,
                BatchCode = $"B-{Guid.NewGuid():N}"[..12],
                Name = "دفعة واجهة دورة الحياة",
                Capacity = 5,
                Status = BatchStatuses.Open,
                DeliveryMode = DeliveryModes.InPerson,
                SeatHoldHours = 72,
                PaymentPolicy = PaymentPolicies.AnyPayment,
                StartDate = DateTime.Today.AddDays(40),
                EndDate = DateTime.Today.AddDays(50),
                CreatedAt = DateTime.Now
            };
            db.CourseBatches.Add(batch);
            await db.SaveChangesAsync();
            return batch.BatchId;
        });

        return (courseId, batchId);
    }
}
