using ECert.Data;
using ECert.Models;
using ECert.Services;
using ECert.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ECert.Tests;

/// <summary>Drives the new admissions screens over HTTP as a real administrator.</summary>
[Collection(AppCollection.Name)]
public class EnrollmentAdminUiTests
{
    private readonly AppFixture _fixture;

    public EnrollmentAdminUiTests(AppFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task Admin_can_open_the_enrollment_screens()
    {
        var client = await SignInAdminAsync();

        Assert.True(await client.CanOpenAsync("/BatchesManage"));
        Assert.True(await client.CanOpenAsync("/Applications"));
        Assert.True(await client.CanOpenAsync("/Students"));
    }

    [Fact]
    public async Task Admin_creates_a_batch_from_the_form()
    {
        var courseId = await _fixture.Factory.CreateCourseAsync($"دورة دفعات {Guid.NewGuid():N}"[..26]);
        var client = await SignInAdminAsync();
        var token = await client.FetchTokenAsync("/BatchesManage/Create");

        var (instructorId, _) = await _fixture.Factory.FirstInstructorAsync();
        var response = await client.PostFormWithTokenAsync(token, "/BatchesManage/Create", new[]
        {
            new KeyValuePair<string, string>("CourseId", courseId.ToString()),
            new KeyValuePair<string, string>("SelectedInstructorIds", instructorId.ToString()),
            new KeyValuePair<string, string>("Name", "دفعة اختبار الواجهة"),
            new KeyValuePair<string, string>("Capacity", "15"),
            new KeyValuePair<string, string>("SeatHoldHours", "24"),
            new KeyValuePair<string, string>("DeliveryMode", DeliveryModes.InPerson),
            new KeyValuePair<string, string>("PaymentPolicy", PaymentPolicies.FullPayment),
            new KeyValuePair<string, string>("Status", BatchStatuses.Draft)
        });

        response.EnsureSuccessStatusCode();
        var batch = await _fixture.Factory.WithDbAsync(db =>
            db.CourseBatches.AsNoTracking().SingleAsync(b => b.CourseId == courseId));
        Assert.Equal(15, batch.Capacity);
        Assert.Equal(24, batch.SeatHoldHours);
        Assert.Equal(PaymentPolicies.FullPayment, batch.PaymentPolicy);
        Assert.Matches($@"^{DateTime.Now.Year}-\d{{3,}}$", batch.BatchCode);
    }

    [Fact]
    public async Task Admin_approves_an_application_from_its_details_page()
    {
        var (_, batchId) = await CreateOpenBatchAsync();
        int applicationId;

        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var workflow = scope.ServiceProvider.GetRequiredService<EnrollmentWorkflowService>();
            var application = await workflow.SubmitAsync(new ApplicationSubmission
            {
                BatchId = batchId,
                Profile = new StudentProfile
                {
                    FullNameArabic = "طالب واجهة",
                    FullNameEnglish = "UI Student",
                    Gender = "Male",
                    Phone = "0771112301"
                }
            });
            applicationId = application.ApplicationId;
        }

        var client = await SignInAdminAsync();
        var token = await client.FetchTokenAsync($"/Applications/Details/{applicationId}");

        var response = await client.PostFormWithTokenAsync(
            token,
            $"/Applications/Approve?id={applicationId}",
            new[]
            {
                new KeyValuePair<string, string>("acknowledgeUnverified", "true"),
                new KeyValuePair<string, string>("returnUrl", $"/Applications/Details/{applicationId}")
            });

        response.EnsureSuccessStatusCode();

        var approved = await _fixture.Factory.WithDbAsync(db =>
            db.Applications.AsNoTracking().SingleAsync(a => a.ApplicationId == applicationId));
        Assert.Equal(ApplicationStages.Approved, approved.Stage);
        Assert.NotNull(approved.EnrollmentId);

        var invoiceCount = await _fixture.Factory.WithDbAsync(db =>
            db.Invoices.CountAsync(i => i.RegistrationId == approved.EnrollmentId));
        Assert.Equal(1, invoiceCount);
    }

    private async Task<AppClient> SignInAdminAsync()
    {
        var client = AppClient.Create(_fixture.Factory);
        var landing = await client.LoginAsync("admin", TestAppFactory.AdminPassword);
        Assert.Equal("/Dashboard", landing);
        return client;
    }

    private async Task<(int CourseId, int BatchId)> CreateOpenBatchAsync()
    {
        var courseId = await _fixture.Factory.CreateCourseAsync($"دورة واجهة {Guid.NewGuid():N}"[..26]);

        var batchId = await _fixture.Factory.WithDbAsync(async db =>
        {
            var batch = new CourseBatch
            {
                CourseId = courseId,
                BatchCode = $"B-{Guid.NewGuid():N}"[..12],
                Name = "دفعة واجهة",
                Capacity = 5,
                Status = BatchStatuses.Open,
                DeliveryMode = DeliveryModes.InPerson,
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
}
