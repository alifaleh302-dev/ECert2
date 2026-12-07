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

/// <summary>
/// Regression coverage for the ten audit gaps fixed together: certificate eligibility after a
/// batch closes, certificate revocation on withdrawal, manual registration capacity, payment
/// reversal, course status transitions, waitlist decisions, closed-batch form preservation,
/// mobile toolbar markup and the two profile phone-change paths.
/// </summary>
[Collection(AppCollection.Name)]
public class AuditGapRegressionTests
{
    private readonly AppFixture _fixture;

    public AuditGapRegressionTests(AppFixture fixture) => _fixture = fixture;

    private TestAppFactory Factory => _fixture.Factory;

    [Fact]
    public async Task Completed_enrollment_is_certificate_eligible()
    {
        var courseId = await Factory.CreateCourseAsync(UniqueName("شهادة مكتملة"));
        var registrationId = await Factory.WithDbAsync(async db =>
        {
            var course = await db.Courses.SingleAsync(c => c.CourseId == courseId);
            course.Status = CourseStatuses.Published;
            await TestAppFactory.EnsureBatchAsync(db, courseId, 0m);
            var batch = new CourseBatch
            {
                CourseId = courseId,
                BatchCode = $"B-{Guid.NewGuid():N}"[..12],
                Status = BatchStatuses.Completed,
                Capacity = 20,
                StartDate = DateTime.Today.AddDays(-30),
                EndDate = DateTime.Today.AddDays(-1),
                CreatedAt = DateTime.Now
            };
            db.CourseBatches.Add(batch);
            await db.SaveChangesAsync();

            var registration = new Registration
            {
                RequestNumber = UniqueRequestNumber(),
                FullName = "طالب مكتمل",
                FullNameArabic = "طالب مكتمل",
                FullNameEnglish = "Completed Student",
                Gender = "Male",
                Phone = UniqueFullPhone(),
                CourseId = courseId,
                BatchId = batch.BatchId,
                Status = EnrollmentStatuses.Completed,
                RegistrationDate = DateTime.Now
            };
            db.Registrations.Add(registration);
            await db.SaveChangesAsync();
            return registration.RegistrationId;
        });

        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ECertDbContext>();
        var service = scope.ServiceProvider.GetRequiredService<CertificateEligibilityService>();
        var registration = await db.Registrations
            .Include(r => r.Course)
            .Include(r => r.Invoice)
            .SingleAsync(r => r.RegistrationId == registrationId);

        var result = await service.EvaluateAsync(registration);

        Assert.True(result.Eligible, result.Message);
    }

    [Fact]
    public async Task Withdrawal_revokes_an_issued_certificate()
    {
        var seed = await Factory.SeedPortalStudentAsync(
            NewPhone(), withCertificate: true, status: EnrollmentStatuses.Accepted);

        await Factory.WithDbAsync(async db =>
        {
            var registration = await db.Registrations.SingleAsync(r => r.RegistrationId == seed.RegistrationId);
            registration.CertificateIssued = true;
            await db.SaveChangesAsync();
            return true;
        });

        using (var scope = Factory.Services.CreateScope())
        {
            var workflow = scope.ServiceProvider.GetRequiredService<EnrollmentWorkflowService>();
            await workflow.WithdrawAsync(seed.RegistrationId, "test", "انسحاب اختباري");
        }

        var result = await Factory.WithDbAsync(async db => new
        {
            Registration = await db.Registrations.AsNoTracking()
                .SingleAsync(r => r.RegistrationId == seed.RegistrationId),
            Certificate = await db.Certificates.AsNoTracking()
                .SingleAsync(c => c.CertificateId == seed.CertificateId)
        });

        Assert.Equal(EnrollmentStatuses.Withdrawn, result.Registration.Status);
        Assert.True(result.Registration.CertificateIssued);
        Assert.Equal("Revoked", result.Certificate.Status);
        Assert.NotNull(result.Certificate.RevokedAt);
        Assert.Equal("انسحاب اختباري", result.Certificate.RevokedReason);
    }

    [Fact]
    public async Task Manual_acceptance_respects_capacity_and_creates_an_application()
    {
        var (courseId, batchId) = await CreateCourseBatchAsync(capacity: 1);
        var admin = await SignInAdminAsync();

        var firstPhone = UniqueLocalPhone();
        var firstName = UniqueName("مقبول يدوي");
        var first = await admin.PostFormAsync("/Applications/Create", "/Applications/Create",
            new Dictionary<string, string>
            {
                ["FullNameArabic"] = firstName,
                ["FullNameEnglish"] = "Manual Accepted",
                ["Phone"] = "0" + firstPhone,
                ["Gender"] = "Male",
                ["CourseId"] = courseId.ToString(),
                ["BatchId"] = batchId.ToString(),
                ["AcceptImmediately"] = "true"
            });
        first.EnsureSuccessStatusCode();

        var registration = await Factory.FindRegistrationByPhoneAsync(PhoneNumbers.Normalize("0" + firstPhone)!);
        Assert.NotNull(registration);
        var application = await Factory.WithDbAsync(db => db.Applications.AsNoTracking()
            .SingleAsync(a => a.EnrollmentId == registration!.RegistrationId));
        Assert.Equal(ApplicationStages.Approved, application.Stage);
        Assert.StartsWith("APP-", application.ApplicationNumber);

        var secondPhone = UniqueLocalPhone();
        var second = await admin.PostFormAsync("/Applications/Create", "/Applications/Create",
            new Dictionary<string, string>
            {
                ["FullNameArabic"] = UniqueName("مرفوض لامتلاء"),
                ["FullNameEnglish"] = "Over Capacity",
                ["Phone"] = "0" + secondPhone,
                ["Gender"] = "Female",
                ["CourseId"] = courseId.ToString(),
                ["BatchId"] = batchId.ToString(),
                ["AcceptImmediately"] = "true"
            });

        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var html = System.Net.WebUtility.HtmlDecode(await second.Content.ReadAsStringAsync());
        Assert.Contains("ممتلئة", html);
        Assert.Null(await Factory.FindRegistrationByPhoneAsync(PhoneNumbers.Normalize("0" + secondPhone)!));
    }

    [Fact]
    public async Task Deleting_the_qualifying_payment_reverts_an_enrollment_to_pending()
    {
        var (courseId, batchId) = await CreateCourseBatchAsync(
            capacity: 5, policy: PaymentPolicies.FullPayment);
        var seed = await Factory.SeedPortalStudentAsync(
            NewPhone(), courseId: courseId, invoiceTotal: 500m, invoicePaid: 0m,
            status: EnrollmentStatuses.Accepted);

        await Factory.WithDbAsync(async db =>
        {
            var registration = await db.Registrations.SingleAsync(r => r.RegistrationId == seed.RegistrationId);
            registration.BatchId = batchId;
            db.Applications.Add(new Application
            {
                ApplicationNumber = UniqueApplicationNumber(),
                StudentId = seed.StudentId,
                BatchId = batchId,
                CourseId = courseId,
                Stage = ApplicationStages.Enrolled,
                Source = ApplicationSources.Staff,
                EnrollmentId = seed.RegistrationId,
                SubmittedAt = DateTime.Now,
                CreatedAt = DateTime.Now
            });
            await db.SaveChangesAsync();
            return true;
        });

        var paymentId = await Factory.AddPaymentAsync(seed.InvoiceId!.Value, 500m);
        var admin = await SignInAdminAsync();
        var token = await admin.FetchTokenAsync($"/Invoices/Details/{seed.InvoiceId}");
        var response = await admin.PostFormWithTokenAsync(token, "/Payments/Delete", new[]
        {
            new KeyValuePair<string, string>("id", paymentId.ToString())
        });
        response.EnsureSuccessStatusCode();

        var result = await Factory.WithDbAsync(async db => new
        {
            Registration = await db.Registrations.AsNoTracking()
                .SingleAsync(r => r.RegistrationId == seed.RegistrationId),
            Invoice = await db.Invoices.AsNoTracking()
                .SingleAsync(i => i.InvoiceId == seed.InvoiceId),
            Application = await db.Applications.AsNoTracking()
                .SingleAsync(a => a.EnrollmentId == seed.RegistrationId)
        });

        Assert.Equal(EnrollmentStatuses.PendingPayment, result.Registration.Status);
        Assert.Null(result.Registration.AcceptedDate);
        Assert.Equal("Unpaid", result.Invoice.Status);
        Assert.Equal(ApplicationStages.Approved, result.Application.Stage);
        Assert.NotNull(result.Application.SeatHeldUntil);
    }

    [Fact]
    public async Task Withdrawn_enrollment_cannot_receive_a_new_payment()
    {
        var courseId = await Factory.CreateCourseAsync(UniqueName("دفعة منسحب"));
        var seed = await Factory.SeedPortalStudentAsync(
            NewPhone(), courseId: courseId, invoiceTotal: 500m, invoicePaid: 0m,
            status: EnrollmentStatuses.Withdrawn);
        var admin = await SignInAdminAsync();

        var page = await admin.GetAsync($"/Payments/Add?invoiceId={seed.InvoiceId}");
        Assert.Equal($"/Invoices/Details/{seed.InvoiceId}", page.RequestMessage?.RequestUri?.AbsolutePath);
        var html = System.Net.WebUtility.HtmlDecode(await page.Content.ReadAsStringAsync());
        Assert.DoesNotContain("/Payments/Add?invoiceId=", html);

        var token = await admin.FetchTokenAsync($"/Invoices/Details/{seed.InvoiceId}");
        var post = await admin.PostFormWithTokenAsync(token, "/Payments/Add", new[]
        {
            new KeyValuePair<string, string>("InvoiceId", seed.InvoiceId!.Value.ToString()),
            new KeyValuePair<string, string>("Amount", "100"),
            new KeyValuePair<string, string>("PaymentMethod", "Cash")
        });
        post.EnsureSuccessStatusCode();

        var count = await Factory.WithDbAsync(db =>
            db.Payments.CountAsync(p => p.InvoiceId == seed.InvoiceId));
        Assert.Equal(0, count);
    }

    [Fact]
    public async Task Course_edit_rejects_an_invalid_status_transition()
    {
        var courseId = await Factory.CreateCourseAsync(UniqueName("دورة حالة"));
        await Factory.WithDbAsync(async db =>
        {
            var course = await db.Courses.SingleAsync(c => c.CourseId == courseId);
            course.Status = CourseStatuses.Published;
            await db.SaveChangesAsync();
            return true;
        });

        var (categoryId, _) = await Factory.FirstCategoryAsync();
        var (instructorId, _) = await Factory.FirstInstructorAsync();
        var admin = await SignInAdminAsync();
        var response = await admin.PostFormAsync($"/CoursesManage/Edit/{courseId}", "/CoursesManage/Edit",
            new Dictionary<string, string>
            {
                ["CourseId"] = courseId.ToString(),
                ["CourseNameArabic"] = "دورة حالة",
                ["CourseNameEnglish"] = "Status Course",
                ["CategoryId"] = categoryId.ToString(),
                ["InstructorId"] = instructorId.ToString(),
                ["SelectedInstructorIds"] = instructorId.ToString(),
                ["Price"] = "500",
                ["Status"] = "Archived"
            });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = System.Net.WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        Assert.Contains("لا يمكن تغيير حالة الدورة", html);
        Assert.Contains("<option value=\"Published\"", html);

        var persistedStatus = await Factory.WithDbAsync(db =>
            db.Courses.Where(c => c.CourseId == courseId).Select(c => c.Status).SingleAsync());
        Assert.Equal(CourseStatuses.Published, persistedStatus);
        Assert.DoesNotContain("Archived", CourseStatuses.SelectableStatuses(CourseStatuses.Published));
    }

    [Fact]
    public async Task Approving_a_waitlisted_application_reports_that_it_remains_waitlisted()
    {
        var (_, batchId) = await CreateCourseBatchAsync(capacity: 1);
        Application waiting;
        using (var scope = Factory.Services.CreateScope())
        {
            var workflow = scope.ServiceProvider.GetRequiredService<EnrollmentWorkflowService>();
            var first = await workflow.SubmitAsync(new ApplicationSubmission
            {
                BatchId = batchId,
                Profile = Profile(UniqueLocalPhone())
            });
            await workflow.ApproveAsync(first.ApplicationId, "test");
            waiting = await workflow.SubmitAsync(new ApplicationSubmission
            {
                BatchId = batchId,
                Profile = Profile(UniqueLocalPhone())
            });
        }

        Assert.Equal(ApplicationStages.Waitlisted, waiting.Stage);

        var admin = await SignInAdminAsync();
        var token = await admin.FetchTokenAsync($"/Applications/Details/{waiting.ApplicationId}");
        var response = await admin.PostFormWithTokenAsync(token, "/Applications/Approve", new[]
        {
            new KeyValuePair<string, string>("id", waiting.ApplicationId.ToString()),
            new KeyValuePair<string, string>("acknowledgeUnverified", "true")
        });
        response.EnsureSuccessStatusCode();

        var html = System.Net.WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        Assert.Contains("ممتلئة", html);
        var persisted = await Factory.WithDbAsync(db => db.Applications.AsNoTracking()
            .SingleAsync(a => a.ApplicationId == waiting.ApplicationId));
        Assert.Equal(ApplicationStages.Waitlisted, persisted.Stage);
        Assert.Null(persisted.EnrollmentId);
    }

    [Fact]
    public async Task Closed_batch_post_preserves_the_registration_form()
    {
        var (courseId, batchId) = await CreateCourseBatchAsync(
            capacity: 5, batchStatus: BatchStatuses.Completed);
        var client = AppClient.Create(Factory);
        var phone = UniqueLocalPhone();
        var name = UniqueName("نموذج مغلق");

        // The GET redirects because the batch is already closed, so borrow a valid antiforgery
        // token from another public form in the same session.
        var token = await client.FetchTokenAsync("/Auth/Login");
        var response = await client.PostFormWithTokenAsync(
            token,
            "/Registration/Register",
            new Dictionary<string, string>
            {
                ["CourseId"] = courseId.ToString(),
                ["BatchId"] = batchId.ToString(),
                ["FullNameArabic"] = name,
                ["FullNameEnglish"] = "Closed Batch",
                ["Gender"] = "Male",
                ["Phone"] = phone
            });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = System.Net.WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        Assert.Contains("لم تعد متاحة", html);
        Assert.Contains(name, html);
        Assert.Null(await Factory.FindRegistrationByPhoneAsync(PhoneNumbers.Normalize(phone)!));
    }

    [Fact]
    public async Task Mobile_registration_toolbar_keeps_labels_and_touch_targets()
    {
        var css = await AppClient.Create(Factory).GetStringAsync("/css/registrations.css");
        Assert.Contains("min-height: 44px", css);
        Assert.DoesNotContain(".registration-filter-toggle span, .registration-search-submit span", css);

        var admin = await SignInAdminAsync();
        var html = await admin.GetStringAsync("/Applications");
        Assert.Contains("<i class=\"bi bi-search\"", html);
        Assert.Contains("بحث", html);
    }

    [Fact]
    public async Task Profile_phone_paths_are_distinct_and_admin_form_hides_while_pending()
    {
        var phone = NewPhone();
        var seed = await Factory.SeedPortalStudentAsync(phone);
        var client = await SignInByPhoneAsync(phone);

        var before = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/portal/profile/contact"));
        Assert.Contains("تغيير الرقم (لديك وصول إلى الرقم الحالي)", before);
        Assert.Contains("id=\"PhoneNew\"", before);
        Assert.Contains("id=\"PhoneAdminNew\"", before);
        Assert.Contains("class=\"pt-lost-access\"", before);

        await Factory.WithDbAsync(async db =>
        {
            db.StudentProfileChangeRequests.Add(new StudentProfileChangeRequest
            {
                StudentId = seed.StudentId,
                Kind = StudentProfileChangeRequestKinds.Phone,
                RequestedPhone = NewPhone(),
                Status = StudentProfileChangeRequestStatuses.Pending,
                RequestedAt = DateTime.Now
            });
            await db.SaveChangesAsync();
            return true;
        });

        var after = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/portal/profile/contact"));
        Assert.Contains("طلب تغيير رقم قيد مراجعة الإدارة", after);
        Assert.DoesNotContain("id=\"PhoneAdminNew\"", after);
    }

    private async Task<AppClient> SignInAdminAsync()
    {
        var client = AppClient.Create(Factory);
        var landing = await client.LoginAsync("admin", TestAppFactory.AdminPassword);
        Assert.Equal("/Dashboard", landing);
        return client;
    }

    private async Task<AppClient> SignInByPhoneAsync(string phone)
    {
        var client = AppClient.Create(Factory);
        var request = await client.PostJsonAsync("/api/portal/auth/request-code", new { identifier = phone });
        using var requestJson = JsonDocument.Parse(await request.Content.ReadAsStringAsync());
        Assert.True(requestJson.RootElement.GetProperty("success").GetBoolean());
        var token = requestJson.RootElement.GetProperty("data").GetProperty("token").GetString();
        Assert.False(string.IsNullOrWhiteSpace(token));

        var code = Factory.Messages.LastCodeFor(PhoneNumbers.Normalize(phone)!);
        Assert.False(string.IsNullOrWhiteSpace(code));
        var verify = await client.PostJsonAsync("/api/portal/auth/verify-code", new { token, code });
        using var verifyJson = JsonDocument.Parse(await verify.Content.ReadAsStringAsync());
        Assert.True(verifyJson.RootElement.GetProperty("success").GetBoolean());
        return client;
    }

    private async Task<(int CourseId, int BatchId)> CreateCourseBatchAsync(
        int capacity = 5,
        string batchStatus = BatchStatuses.Open,
        string policy = PaymentPolicies.AnyPayment)
    {
        var courseId = await Factory.CreateCourseAsync(UniqueName("دورة دفعة"));
        var batchId = await Factory.WithDbAsync(async db =>
        {
            var batch = new CourseBatch
            {
                CourseId = courseId,
                BatchCode = $"T-{Guid.NewGuid():N}"[..12],
                Name = "دفعة اختبار",
                StartDate = DateTime.Today.AddDays(7),
                EndDate = DateTime.Today.AddDays(37),
                Capacity = capacity,
                Status = batchStatus,
                PaymentPolicy = policy,
                CreatedAt = DateTime.Now
            };
            db.CourseBatches.Add(batch);
            await db.SaveChangesAsync();
            return batch.BatchId;
        });
        return (courseId, batchId);
    }

    private static StudentProfile Profile(string phone) => new()
    {
        FullNameArabic = "طالب اختبار",
        FullNameEnglish = "Test Applicant",
        Gender = "Male",
        Phone = phone
    };

    private static string UniqueName(string prefix) => $"{prefix} {Guid.NewGuid():N}"[..24];

    private static string UniqueLocalPhone() => "77" + Random.Shared.Next(1000000, 9999999);

    private static string NewPhone() => "+9677" + Random.Shared.Next(10000000, 99999999);

    private static string UniqueFullPhone() => "+9677" + Random.Shared.Next(10000000, 99999999);

    private static string UniqueRequestNumber() => $"REG-TEST-{Guid.NewGuid():N}"[..20];

    private static string UniqueApplicationNumber() => $"APP-TEST-{Guid.NewGuid():N}"[..20];
}
