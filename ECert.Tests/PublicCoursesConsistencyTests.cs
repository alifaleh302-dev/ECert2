using System.Net;
using System.Text.Json;
using ECert.Models;
using ECert.Services;
using ECert.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ECert.Tests;

/// <summary>
/// The public catalogue and the registration form must agree on one thing: whether a student can
/// register. Course status is catalogue visibility; batch status and dates are the registration
/// window. These tests cover both sides of that contract.
/// </summary>
[Collection(AppCollection.Name)]
public class PublicCoursesConsistencyTests
{
    private readonly AppFixture _fixture;

    public PublicCoursesConsistencyTests(AppFixture fixture) => _fixture = fixture;

    private TestAppFactory Factory => _fixture.Factory;

    [Fact]
    public void Course_visibility_and_batch_registration_are_separate_lifecycles()
    {
        Assert.True(CourseStatuses.IsPubliclyVisible(CourseStatuses.Published));
        Assert.False(CourseStatuses.IsPubliclyVisible(CourseStatuses.Draft));
        Assert.False(CourseStatuses.IsPubliclyVisible(CourseStatuses.Archived));

        Assert.False(CourseStatuses.CanTransition(CourseStatuses.Draft, CourseStatuses.Completed));
        Assert.True(CourseStatuses.CanTransition(CourseStatuses.Draft, CourseStatuses.Published));
        Assert.True(CourseStatuses.CanTransition(CourseStatuses.Published, CourseStatuses.Archived));

        var publishedBatch = new CourseBatch
        {
            Status = BatchStatuses.Published,
            RegistrationOpenFrom = DateTime.Today.AddDays(-1),
            RegistrationOpenTo = DateTime.Today.AddDays(30)
        };
        var openBatch = new CourseBatch
        {
            Status = BatchStatuses.Open,
            RegistrationOpenFrom = DateTime.Today.AddDays(-1),
            RegistrationOpenTo = DateTime.Today.AddDays(30)
        };

        Assert.False(publishedBatch.IsAcceptingApplications);
        Assert.True(openBatch.IsAcceptingApplications);
    }

    [Fact]
    public async Task Catalogue_card_and_details_show_the_same_registration_state()
    {
        var (courseId, _) = await CreateCourseWithBatchAsync(CourseStatuses.Published, BatchStatuses.Open);
        var course = await Factory.FindCourseAsync(courseId);
        var search = Uri.EscapeDataString(course!.CourseNameEnglish!);

        var index = await Factory.CreateClient().GetStringAsync($"/PublicCourses?search={search}");
        var details = await Factory.CreateClient().GetStringAsync($"/PublicCourses/Details/{courseId}");

        Assert.Contains("التسجيل مفتوح", WebUtility.HtmlDecode(index));
        Assert.Contains("التسجيل مفتوح", WebUtility.HtmlDecode(details));
        Assert.Contains("سجّل الآن", WebUtility.HtmlDecode(index));
        Assert.Contains("سجّل في هذه الدفعة", WebUtility.HtmlDecode(details));
    }

    [Fact]
    public async Task Published_batch_is_visible_but_not_open_for_registration()
    {
        var (courseId, _) = await CreateCourseWithBatchAsync(CourseStatuses.Published, BatchStatuses.Published);
        var course = await Factory.FindCourseAsync(courseId);
        var search = Uri.EscapeDataString(course!.CourseNameEnglish!);

        var index = await Factory.CreateClient().GetStringAsync($"/PublicCourses?search={search}");
        var details = await Factory.CreateClient().GetStringAsync($"/PublicCourses/Details/{courseId}");

        Assert.DoesNotContain("التسجيل مفتوح", WebUtility.HtmlDecode(index));
        Assert.DoesNotContain("سجّل الآن", WebUtility.HtmlDecode(index));
        Assert.Contains("التسجيل مغلق", WebUtility.HtmlDecode(details));
        Assert.DoesNotContain("سجّل في هذه الدفعة", WebUtility.HtmlDecode(details));
    }

    [Fact]
    public async Task Signed_in_student_with_pending_application_sees_follow_up_not_register()
    {
        var (courseId, batchId) = await CreateCourseWithBatchAsync(CourseStatuses.Published, BatchStatuses.Open);
        var phone = NewPhone();
        var studentId = await CreateStudentWithApplicationAsync(courseId, batchId, phone);
        var client = await LoginPortalAsync(phone);

        var details = await client.GetStringAsync($"/PublicCourses/Details/{courseId}");
        var index = await client.GetStringAsync($"/PublicCourses?search={Uri.EscapeDataString("دورة")}");
        var form = await client.GetAsync($"/Registration/Register?courseId={courseId}&batchId={batchId}");

        Assert.Contains("طلبك قيد المراجعة", WebUtility.HtmlDecode(details));
        Assert.Contains("طلبك قيد المراجعة", WebUtility.HtmlDecode(index));
        Assert.DoesNotContain("سجّل في هذه الدفعة", WebUtility.HtmlDecode(details));
        Assert.Contains("لديك طلب/تسجيل قائم بالفعل",
            WebUtility.HtmlDecode(await form.Content.ReadAsStringAsync()));
        Assert.True(studentId > 0);
    }

    [Fact]
    public async Task Signed_in_student_with_registration_sees_registered_state_and_cannot_apply_again()
    {
        var (courseId, batchId) = await CreateCourseWithBatchAsync(CourseStatuses.Published, BatchStatuses.Open);
        var phone = NewPhone();
        var seed = await Factory.SeedPortalStudentAsync(phone, courseId: courseId);
        await Factory.WithDbAsync(async db =>
        {
            var registration = await db.Registrations.SingleAsync(r => r.RegistrationId == seed.RegistrationId);
            registration.BatchId = batchId;
            await db.SaveChangesAsync();
            return true;
        });

        var client = await LoginPortalAsync(phone);
        var details = await client.GetStringAsync($"/PublicCourses/Details/{courseId}");
        Assert.Contains("مسجّل بالفعل في هذه الدفعة", WebUtility.HtmlDecode(details));

        using var scope = Factory.Services.CreateScope();
        var workflow = scope.ServiceProvider.GetRequiredService<EnrollmentWorkflowService>();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => workflow.SubmitAsync(new ApplicationSubmission
        {
            BatchId = batchId,
            Profile = new StudentProfile
            {
                FullNameArabic = "طالب مسجل",
                FullNameEnglish = "Registered Student",
                Gender = "Male",
                Phone = phone,
                Email = $"{Guid.NewGuid():N}@example.com"
            }
        }));

        Assert.Contains("تسجيل قائم", error.Message);
        Assert.Contains("/portal", error.Message);
    }

    private async Task<(int CourseId, int BatchId)> CreateCourseWithBatchAsync(string courseStatus, string batchStatus)
    {
        var courseId = await Factory.CreateCourseAsync($"دورة اتساق {Guid.NewGuid():N}"[..28]);
        await Factory.WithDbAsync(async db =>
        {
            var course = await db.Courses.SingleAsync(c => c.CourseId == courseId);
            course.Status = courseStatus;
            await db.SaveChangesAsync();
            return true;
        });

        var batchId = await Factory.WithDbAsync(async db =>
        {
            var batch = new CourseBatch
            {
                CourseId = courseId,
                BatchCode = $"B-{Guid.NewGuid():N}"[..12],
                Name = "دفعة اتساق",
                Capacity = 10,
                Status = batchStatus,
                DeliveryMode = DeliveryModes.InPerson,
                SeatHoldHours = 72,
                PaymentPolicy = PaymentPolicies.AnyPayment,
                RegistrationOpenFrom = DateTime.Today.AddDays(-1),
                RegistrationOpenTo = DateTime.Today.AddDays(30),
                StartDate = DateTime.Today.AddDays(40),
                CreatedAt = DateTime.Now
            };
            db.CourseBatches.Add(batch);
            await db.SaveChangesAsync();
            return batch.BatchId;
        });

        return (courseId, batchId);
    }

    private async Task<int> CreateStudentWithApplicationAsync(int courseId, int batchId, string phone)
    {
        return await Factory.WithDbAsync(async db =>
        {
            var student = new Student
            {
                StudentNumber = $"STU-TEST-{Guid.NewGuid():N}"[..24],
                FullName = "طالب طلب معلق",
                FullNameArabic = "طالب طلب معلق",
                FullNameEnglish = "Pending Applicant",
                Gender = "Male",
                Phone = PhoneNumbers.Normalize(phone)!,
                Status = StudentStatuses.Active,
                PasswordHash = BCrypt.Net.BCrypt.HashPassword(TestAppFactory.PortalPassword),
                PasswordUpdatedAt = DateTime.Now,
                CreatedAt = DateTime.Now
            };
            db.Students.Add(student);
            await db.SaveChangesAsync();

            db.Applications.Add(new Application
            {
                ApplicationNumber = $"APP-TEST-{Guid.NewGuid():N}"[..20],
                StudentId = student.StudentId,
                CourseId = courseId,
                BatchId = batchId,
                Stage = ApplicationStages.Submitted,
                Source = ApplicationSources.Public,
                SubmittedAt = DateTime.Now,
                CreatedAt = DateTime.Now,
                SubmittedFullNameArabic = student.FullNameArabic,
                SubmittedFullNameEnglish = student.FullNameEnglish,
                SubmittedPhone = student.Phone,
                SubmittedGender = student.Gender
            });
            await db.SaveChangesAsync();
            return student.StudentId;
        });
    }

    private async Task<AppClient> LoginPortalAsync(string phone)
    {
        var client = AppClient.Create(Factory);
        var response = await client.PostJsonAsync("/api/portal/auth/login", new
        {
            identifier = phone,
            password = TestAppFactory.PortalPassword
        });
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(doc.RootElement.GetProperty("success").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/portal/me")).StatusCode);
        return client;
    }

    private static string NewPhone() => "+9677" + Random.Shared.Next(1000000, 9999999);
}
