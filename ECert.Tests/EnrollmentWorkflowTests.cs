using ECert.Data;
using ECert.Models;
using ECert.Services;
using ECert.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ECert.Tests;

/// <summary>
/// Exercises the admission workflow against the real schema: submit, approve, hold, pay, waitlist
/// promotion and hold expiry. Each test builds its own batch so the shared fixture database cannot
/// make one test's seats leak into another.
/// </summary>
[Collection(AppCollection.Name)]
public class EnrollmentWorkflowTests
{
    private readonly AppFixture _fixture;

    public EnrollmentWorkflowTests(AppFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task Submitting_an_application_creates_the_student_and_snapshots_the_fees()
    {
        var (_, batchId) = await CreateOpenBatchAsync();

        Application application;
        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var workflow = scope.ServiceProvider.GetRequiredService<EnrollmentWorkflowService>();
            application = await workflow.SubmitAsync(new ApplicationSubmission
            {
                Profile = Profile("0771112201"),
                BatchId = batchId,
                CertificateFeeSelected = true
            });
        }

        Assert.Equal(ApplicationStages.Submitted, application.Stage);
        Assert.StartsWith("APP-", application.ApplicationNumber);

        var student = await _fixture.Factory.WithDbAsync(db =>
            db.Students.AsNoTracking().SingleAsync(s => s.Phone == "+967771112201"));
        Assert.StartsWith("STU-", student.StudentNumber);

        var fee = await _fixture.Factory.WithDbAsync(db =>
            db.ApplicationFees.AsNoTracking().SingleAsync(f => f.ApplicationId == application.ApplicationId));
        Assert.True(fee.IsSelected);
        Assert.Equal(100m, fee.Amount);
    }

    [Fact]
    public async Task A_public_resubmission_never_overwrites_the_existing_identity()
    {
        var (_, firstBatch) = await CreateOpenBatchAsync();
        var (_, secondBatch) = await CreateOpenBatchAsync();
        const string phone = "0771112299";

        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var workflow = scope.ServiceProvider.GetRequiredService<EnrollmentWorkflowService>();
            await workflow.SubmitAsync(new ApplicationSubmission { Profile = Profile(phone), BatchId = firstBatch });
            await workflow.SubmitAsync(new ApplicationSubmission
            {
                Profile = new StudentProfile
                {
                    FullNameArabic = "اسم بديل",
                    Email = "attacker@example.com",
                    Phone = phone
                },
                BatchId = secondBatch
            });
        }

        var student = await _fixture.Factory.WithDbAsync(db =>
            db.Students.AsNoTracking().SingleAsync(s => s.Phone == "+967771112299"));

        Assert.Equal("طالب اختبار", student.FullNameArabic);
        Assert.Equal("0771112299@example.com", student.Email);
    }

    [Fact]
    public async Task A_batch_price_override_is_used_on_the_invoice()
    {
        var (_, batchId) = await CreateOpenBatchAsync(priceOverride: 350m);

        var (_, _, invoiceId) = await SubmitAndApproveAsync(batchId, "0771112298");

        var invoice = await _fixture.Factory.WithDbAsync(db =>
            db.Invoices.AsNoTracking().SingleAsync(i => i.InvoiceId == invoiceId));

        Assert.Equal(350m, invoice.OriginalAmount);
        Assert.Equal(350m, invoice.TotalAmount);
    }

    [Fact]
    public async Task A_second_application_from_the_same_phone_reuses_the_student()
    {
        var (_, firstBatch) = await CreateOpenBatchAsync();
        var (_, secondBatch) = await CreateOpenBatchAsync();

        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var workflow = scope.ServiceProvider.GetRequiredService<EnrollmentWorkflowService>();
            await workflow.SubmitAsync(new ApplicationSubmission { Profile = Profile("0771112202"), BatchId = firstBatch });
            await workflow.SubmitAsync(new ApplicationSubmission { Profile = Profile("0771112202"), BatchId = secondBatch });
        }

        var students = await _fixture.Factory.WithDbAsync(db =>
            db.Students.CountAsync(s => s.Phone == "+967771112202"));
        var applications = await _fixture.Factory.WithDbAsync(db =>
            db.Applications.CountAsync(a => a.Student!.Phone == "+967771112202"));

        Assert.Equal(1, students);
        Assert.Equal(2, applications);
    }

    [Fact]
    public async Task Approval_creates_a_held_enrollment_with_an_invoice()
    {
        var (_, batchId) = await CreateOpenBatchAsync(holdHours: 48);

        var (applicationId, enrollmentId, invoiceId) = await SubmitAndApproveAsync(batchId, "0771112203");

        var enrollment = await _fixture.Factory.WithDbAsync(db =>
            db.Registrations.AsNoTracking().SingleAsync(r => r.RegistrationId == enrollmentId));
        var application = await _fixture.Factory.WithDbAsync(db =>
            db.Applications.AsNoTracking().SingleAsync(a => a.ApplicationId == applicationId));
        var invoice = await _fixture.Factory.WithDbAsync(db =>
            db.Invoices.AsNoTracking().SingleAsync(i => i.InvoiceId == invoiceId));

        Assert.Equal(EnrollmentStatuses.PendingPayment, enrollment.Status);
        Assert.Equal(batchId, enrollment.BatchId);
        Assert.NotNull(enrollment.StudentId);
        Assert.Equal(ApplicationStages.Approved, application.Stage);
        Assert.Equal(enrollmentId, application.EnrollmentId);
        Assert.NotNull(application.SeatHeldUntil);
        Assert.InRange(application.SeatHeldUntil!.Value, DateTime.Now.AddHours(47), DateTime.Now.AddHours(49));
        Assert.Equal("Unpaid", invoice.Status);
    }

    [Fact]
    public async Task A_full_batch_puts_new_applicants_on_the_waitlist()
    {
        var (_, batchId) = await CreateOpenBatchAsync(capacity: 1);

        await SubmitAndApproveAsync(batchId, "0771112204");

        Application waiting;
        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var workflow = scope.ServiceProvider.GetRequiredService<EnrollmentWorkflowService>();
            waiting = await workflow.SubmitAsync(new ApplicationSubmission
            {
                Profile = Profile("0771112205"),
                BatchId = batchId
            });
        }

        Assert.Equal(ApplicationStages.Waitlisted, waiting.Stage);
        Assert.NotNull(waiting.WaitlistedAt);
    }

    [Fact]
    public async Task Paying_the_invoice_activates_the_enrollment()
    {
        var (_, batchId) = await CreateOpenBatchAsync();

        var (applicationId, enrollmentId, invoiceId) = await SubmitAndApproveAsync(batchId, "0771112206");

        await _fixture.Factory.WithDbAsync(async db =>
        {
            var invoice = await db.Invoices.SingleAsync(i => i.InvoiceId == invoiceId);
            invoice.PaidAmount = invoice.TotalAmount;
            invoice.Status = "Paid";
            await db.SaveChangesAsync();
            return 0;
        });

        bool activated;
        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var workflow = scope.ServiceProvider.GetRequiredService<EnrollmentWorkflowService>();
            activated = await workflow.TryActivateForInvoiceAsync(invoiceId);
        }

        Assert.True(activated);

        var enrollment = await _fixture.Factory.WithDbAsync(db =>
            db.Registrations.AsNoTracking().SingleAsync(r => r.RegistrationId == enrollmentId));
        var application = await _fixture.Factory.WithDbAsync(db =>
            db.Applications.AsNoTracking().SingleAsync(a => a.ApplicationId == applicationId));

        Assert.Equal(EnrollmentStatuses.Accepted, enrollment.Status);
        Assert.NotNull(enrollment.AcceptedDate);
        Assert.Equal(ApplicationStages.Enrolled, application.Stage);
        Assert.Null(application.SeatHeldUntil);
    }

    [Fact]
    public async Task Withdrawing_frees_the_seat_and_promotes_the_waitlist()
    {
        var (_, batchId) = await CreateOpenBatchAsync(capacity: 1);

        var (_, enrollmentId, _) = await SubmitAndApproveAsync(batchId, "0771112207");

        Application waiting;
        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var workflow = scope.ServiceProvider.GetRequiredService<EnrollmentWorkflowService>();
            waiting = await workflow.SubmitAsync(new ApplicationSubmission
            {
                Profile = Profile("0771112208"),
                BatchId = batchId
            });
            Assert.Equal(ApplicationStages.Waitlisted, waiting.Stage);

            await workflow.WithdrawAsync(enrollmentId, "test", "انسحاب اختباري");
        }

        var promoted = await _fixture.Factory.WithDbAsync(db =>
            db.Applications.AsNoTracking().SingleAsync(a => a.ApplicationId == waiting.ApplicationId));

        Assert.Equal(ApplicationStages.Approved, promoted.Stage);
        Assert.NotNull(promoted.EnrollmentId);
    }

    [Fact]
    public async Task An_expired_hold_releases_the_seat_and_promotes_the_waitlist()
    {
        var (_, batchId) = await CreateOpenBatchAsync(capacity: 1, holdHours: 1);

        var (firstApplicationId, firstEnrollmentId, _) = await SubmitAndApproveAsync(batchId, "0771112209");

        Application waiting;
        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var workflow = scope.ServiceProvider.GetRequiredService<EnrollmentWorkflowService>();
            waiting = await workflow.SubmitAsync(new ApplicationSubmission
            {
                Profile = Profile("0771112210"),
                BatchId = batchId
            });
            Assert.Equal(ApplicationStages.Waitlisted, waiting.Stage);
        }

        await _fixture.Factory.WithDbAsync(async db =>
        {
            var application = await db.Applications.SingleAsync(a => a.ApplicationId == firstApplicationId);
            application.SeatHeldUntil = DateTime.Now.AddMinutes(-5);
            await db.SaveChangesAsync();
            return 0;
        });

        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var workflow = scope.ServiceProvider.GetRequiredService<EnrollmentWorkflowService>();
            var promoted = await workflow.ExpireOverdueHoldsAsync(DateTime.Now);
            Assert.Equal(1, promoted);
        }

        var expired = await _fixture.Factory.WithDbAsync(db =>
            db.Applications.AsNoTracking().SingleAsync(a => a.ApplicationId == firstApplicationId));
        var expiredEnrollment = await _fixture.Factory.WithDbAsync(db =>
            db.Registrations.AsNoTracking().SingleAsync(r => r.RegistrationId == firstEnrollmentId));
        var promotedApplication = await _fixture.Factory.WithDbAsync(db =>
            db.Applications.AsNoTracking().SingleAsync(a => a.ApplicationId == waiting.ApplicationId));

        Assert.Equal(ApplicationStages.Expired, expired.Stage);
        Assert.Equal(EnrollmentStatuses.Cancelled, expiredEnrollment.Status);
        Assert.Equal(ApplicationStages.Approved, promotedApplication.Stage);
    }

    [Fact]
    public async Task The_migration_links_a_legacy_registration_to_a_student_batch_and_application()
    {
        var courseId = await _fixture.Factory.CreateCourseAsync($"دورة ترحيل {Guid.NewGuid():N}"[..26]);

        var registrationId = await _fixture.Factory.WithDbAsync(async db =>
        {
            var registration = new Registration
            {
                RequestNumber = $"REG-LEGACY-{Guid.NewGuid():N}"[..24],
                FullName = "متدرب قديم",
                FullNameArabic = "متدرب قديم",
                FullNameEnglish = "Legacy Trainee",
                Gender = "Male",
                Phone = "+967771112211",
                CourseId = courseId,
                Status = "Accepted",
                RegistrationDate = DateTime.Now
            };
            db.Registrations.Add(registration);
            await db.SaveChangesAsync();
            return registration.RegistrationId;
        });

        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var migration = scope.ServiceProvider.GetRequiredService<EnrollmentSchemaMigrationService>();
            await migration.EnsureAsync();
        }

        var registrationAfter = await _fixture.Factory.WithDbAsync(db =>
            db.Registrations.AsNoTracking().SingleAsync(r => r.RegistrationId == registrationId));
        var application = await _fixture.Factory.WithDbAsync(db =>
            db.Applications.AsNoTracking().SingleAsync(a => a.EnrollmentId == registrationId));

        Assert.NotNull(registrationAfter.StudentId);
        Assert.NotNull(registrationAfter.BatchId);

        var student = await _fixture.Factory.WithDbAsync(db =>
            db.Students.AsNoTracking().SingleAsync(s => s.StudentId == registrationAfter.StudentId));
        Assert.Equal("+967771112211", student.Phone);
        Assert.Equal(ApplicationStages.Enrolled, application.Stage);
        Assert.Equal(registrationAfter.BatchId, application.BatchId);
    }

    private async Task<(int ApplicationId, int EnrollmentId, int InvoiceId)> SubmitAndApproveAsync(
        int batchId, string phone)
    {
        using var scope = _fixture.Factory.Services.CreateScope();
        var workflow = scope.ServiceProvider.GetRequiredService<EnrollmentWorkflowService>();

        var application = await workflow.SubmitAsync(new ApplicationSubmission
        {
            Profile = Profile(phone),
            BatchId = batchId
        });

        var approved = await workflow.ApproveAsync(application.ApplicationId, "test");
        Assert.NotNull(approved.EnrollmentId);

        var invoiceId = await _fixture.Factory.WithDbAsync(db =>
            db.Invoices.Where(i => i.RegistrationId == approved.EnrollmentId).Select(i => i.InvoiceId).SingleAsync());

        return (approved.ApplicationId, approved.EnrollmentId!.Value, invoiceId);
    }

    private async Task<(int CourseId, int BatchId)> CreateOpenBatchAsync(
        int capacity = 10, int holdHours = 72, string policy = PaymentPolicies.AnyPayment,
        decimal? priceOverride = null)
    {
        var courseId = await _fixture.Factory.CreateCourseAsync($"دورة سير العمل {Guid.NewGuid():N}"[..28]);

        var batchId = await _fixture.Factory.WithDbAsync(async db =>
        {
            db.CourseFees.Add(new CourseFee
            {
                CourseId = courseId,
                Name = "رسوم الشهادة",
                FeeType = CourseFeeTypes.Certificate,
                Amount = 100m,
                IsOptional = true,
                IsActive = true,
                CreatedAt = DateTime.Now
            });

            var batch = new CourseBatch
            {
                CourseId = courseId,
                BatchCode = $"B-{Guid.NewGuid():N}"[..12],
                Name = "دفعة اختبار",
                Capacity = capacity,
                Status = BatchStatuses.Open,
                DeliveryMode = DeliveryModes.InPerson,
                PriceOverride = priceOverride,
                SeatHoldHours = holdHours,
                PaymentPolicy = policy,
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

    private static StudentProfile Profile(string phone) => new()
    {
        FullNameArabic = "طالب اختبار",
        FullNameEnglish = "Test Student",
        Gender = "Male",
        Phone = phone,
        Email = $"{phone}@example.com"
    };
}
