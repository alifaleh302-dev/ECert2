using System.Security.Claims;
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

        Assert.Equal(ApplicationStages.UnderReview, application.Stage);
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
    public async Task Approval_of_a_fully_exempt_batch_confirms_the_enrollment_immediately()
    {
        var (_, batchId) = await CreateOpenBatchAsync(discountType: "Percentage", discountValue: 100);

        var (applicationId, enrollmentId, invoiceId) = await SubmitAndApproveAsync(batchId, "0771112301");

        var enrollment = await _fixture.Factory.WithDbAsync(db =>
            db.Registrations.AsNoTracking().SingleAsync(r => r.RegistrationId == enrollmentId));
        var application = await _fixture.Factory.WithDbAsync(db =>
            db.Applications.AsNoTracking().SingleAsync(a => a.ApplicationId == applicationId));
        var invoice = await _fixture.Factory.WithDbAsync(db =>
            db.Invoices.AsNoTracking().SingleAsync(i => i.InvoiceId == invoiceId));

        Assert.Equal(EnrollmentStatuses.Accepted, enrollment.Status);
        Assert.NotNull(enrollment.AcceptedDate);
        Assert.Equal("auto-free", enrollment.ProcessedBy);
        Assert.Equal(0m, invoice.TotalAmount);
        Assert.Equal("Paid", invoice.Status);
        Assert.Equal(ApplicationStages.Enrolled, application.Stage);
        Assert.Null(application.SeatHeldUntil);
    }

    [Fact]
    public async Task Approval_of_a_free_batch_confirms_the_enrollment_immediately()
    {
        var (_, batchId) = await CreateOpenBatchAsync(priceOverride: 0m);

        var (applicationId, enrollmentId, invoiceId) = await SubmitAndApproveAsync(batchId, "0771112302");

        var enrollment = await _fixture.Factory.WithDbAsync(db =>
            db.Registrations.AsNoTracking().SingleAsync(r => r.RegistrationId == enrollmentId));
        var application = await _fixture.Factory.WithDbAsync(db =>
            db.Applications.AsNoTracking().SingleAsync(a => a.ApplicationId == applicationId));
        var invoice = await _fixture.Factory.WithDbAsync(db =>
            db.Invoices.AsNoTracking().SingleAsync(i => i.InvoiceId == invoiceId));

        Assert.Equal(EnrollmentStatuses.Accepted, enrollment.Status);
        Assert.NotNull(enrollment.AcceptedDate);
        Assert.Equal("auto-free", enrollment.ProcessedBy);
        Assert.Equal(0m, invoice.TotalAmount);
        Assert.Equal("Paid", invoice.Status);
        Assert.Equal(ApplicationStages.Enrolled, application.Stage);
        Assert.Null(application.SeatHeldUntil);
    }

    [Fact]
    public async Task Expiring_an_overdue_zero_total_hold_activates_instead_of_cancelling()
    {
        var (_, batchId) = await CreateOpenBatchAsync(holdHours: 1);
        var (applicationId, enrollmentId, invoiceId) = await SubmitAndApproveAsync(batchId, "0771112303");

        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ECertDbContext>();
            var invoices = scope.ServiceProvider.GetRequiredService<RegistrationInvoiceService>();
            var enrollment = await db.Registrations
                .Include(r => r.Invoice)
                .Include(r => r.Batch)
                .SingleAsync(r => r.RegistrationId == enrollmentId);

            await invoices.ApplyExemptionAsync(enrollment, 500m, "إعفاء كامل", "test");

            var application = await db.Applications.SingleAsync(a => a.ApplicationId == applicationId);
            application.SeatHeldUntil = DateTime.Now.AddHours(-1);
            await db.SaveChangesAsync();
        }

        int promoted;
        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var workflow = scope.ServiceProvider.GetRequiredService<EnrollmentWorkflowService>();
            promoted = await workflow.ExpireOverdueHoldsAsync(DateTime.Now);
        }

        Assert.Equal(0, promoted);

        var enrollmentAfter = await _fixture.Factory.WithDbAsync(db =>
            db.Registrations.AsNoTracking().SingleAsync(r => r.RegistrationId == enrollmentId));
        var applicationAfter = await _fixture.Factory.WithDbAsync(db =>
            db.Applications.AsNoTracking().SingleAsync(a => a.ApplicationId == applicationId));
        var invoiceAfter = await _fixture.Factory.WithDbAsync(db =>
            db.Invoices.AsNoTracking().SingleAsync(i => i.InvoiceId == invoiceId));

        Assert.Equal(EnrollmentStatuses.Accepted, enrollmentAfter.Status);
        Assert.Equal("auto-free", enrollmentAfter.ProcessedBy);
        Assert.Equal(ApplicationStages.Enrolled, applicationAfter.Stage);
        Assert.Null(applicationAfter.SeatHeldUntil);
        Assert.Equal(0m, invoiceAfter.TotalAmount);
        Assert.Equal("Paid", invoiceAfter.Status);
    }

    [Fact]
    public async Task Approval_of_a_paid_batch_still_holds_the_seat()
    {
        var (_, batchId) = await CreateOpenBatchAsync(holdHours: 48);

        var (applicationId, enrollmentId, invoiceId) = await SubmitAndApproveAsync(batchId, "0771112304");

        var enrollment = await _fixture.Factory.WithDbAsync(db =>
            db.Registrations.AsNoTracking().SingleAsync(r => r.RegistrationId == enrollmentId));
        var application = await _fixture.Factory.WithDbAsync(db =>
            db.Applications.AsNoTracking().SingleAsync(a => a.ApplicationId == applicationId));
        var invoice = await _fixture.Factory.WithDbAsync(db =>
            db.Invoices.AsNoTracking().SingleAsync(i => i.InvoiceId == invoiceId));

        Assert.Equal(EnrollmentStatuses.PendingPayment, enrollment.Status);
        Assert.Null(enrollment.AcceptedDate);
        Assert.Equal(ApplicationStages.Approved, application.Stage);
        Assert.NotNull(application.SeatHeldUntil);
        Assert.Equal(500m, invoice.TotalAmount);
        Assert.Equal("Unpaid", invoice.Status);
    }

    [Fact]
    public async Task A_partial_exemption_activates_an_any_payment_enrollment_but_keeps_the_debt()
    {
        var (_, batchId) = await CreateOpenBatchAsync(policy: PaymentPolicies.AnyPayment);
        var (applicationId, enrollmentId, invoiceId) = await SubmitAndApproveAsync(batchId, "0771112401");

        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ECertDbContext>();
            var invoices = scope.ServiceProvider.GetRequiredService<RegistrationInvoiceService>();
            var workflow = scope.ServiceProvider.GetRequiredService<EnrollmentWorkflowService>();
            var enrollment = await db.Registrations
                .Include(r => r.Invoice)
                .Include(r => r.Batch)
                .SingleAsync(r => r.RegistrationId == enrollmentId);

            await invoices.ApplyExemptionAsync(enrollment, 200m, "إعفاء جزئي", "test");
            await db.SaveChangesAsync();

            Assert.True(await workflow.TryActivateForInvoiceAsync(invoiceId));
        }

        var enrollmentAfter = await _fixture.Factory.WithDbAsync(db =>
            db.Registrations.AsNoTracking().SingleAsync(r => r.RegistrationId == enrollmentId));
        var applicationAfter = await _fixture.Factory.WithDbAsync(db =>
            db.Applications.AsNoTracking().SingleAsync(a => a.ApplicationId == applicationId));
        var invoiceAfter = await _fixture.Factory.WithDbAsync(db =>
            db.Invoices.AsNoTracking().SingleAsync(i => i.InvoiceId == invoiceId));

        Assert.Equal(EnrollmentStatuses.Accepted, enrollmentAfter.Status);
        Assert.Null(applicationAfter.SeatHeldUntil);
        Assert.Equal(ApplicationStages.Enrolled, applicationAfter.Stage);
        Assert.Equal(300m, invoiceAfter.TotalAmount);
        Assert.Equal(0m, invoiceAfter.PaidAmount);
        Assert.Equal(300m, invoiceAfter.RemainingAmount);
    }

    [Fact]
    public async Task A_partial_exemption_does_not_bypass_the_full_payment_policy()
    {
        var (_, batchId) = await CreateOpenBatchAsync(policy: PaymentPolicies.FullPayment);
        var (applicationId, enrollmentId, invoiceId) = await SubmitAndApproveAsync(batchId, "0771112402");

        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ECertDbContext>();
            var invoices = scope.ServiceProvider.GetRequiredService<RegistrationInvoiceService>();
            var workflow = scope.ServiceProvider.GetRequiredService<EnrollmentWorkflowService>();
            var enrollment = await db.Registrations
                .Include(r => r.Invoice)
                .Include(r => r.Batch)
                .SingleAsync(r => r.RegistrationId == enrollmentId);

            await invoices.ApplyExemptionAsync(enrollment, 200m, "إعفاء جزئي", "test");
            await db.SaveChangesAsync();

            Assert.False(await workflow.TryActivateForInvoiceAsync(invoiceId));
        }

        var enrollmentAfter = await _fixture.Factory.WithDbAsync(db =>
            db.Registrations.AsNoTracking().SingleAsync(r => r.RegistrationId == enrollmentId));
        var applicationAfter = await _fixture.Factory.WithDbAsync(db =>
            db.Applications.AsNoTracking().SingleAsync(a => a.ApplicationId == applicationId));
        var invoiceAfter = await _fixture.Factory.WithDbAsync(db =>
            db.Invoices.AsNoTracking().SingleAsync(i => i.InvoiceId == invoiceId));

        Assert.Equal(EnrollmentStatuses.PendingPayment, enrollmentAfter.Status);
        Assert.Equal(ApplicationStages.Approved, applicationAfter.Stage);
        Assert.NotNull(applicationAfter.SeatHeldUntil);
        Assert.Equal(300m, invoiceAfter.TotalAmount);
        Assert.Equal(300m, invoiceAfter.RemainingAmount);
    }

    [Fact]
    public async Task A_full_payment_batch_activates_when_paid_plus_exemption_covers_the_original()
    {
        var (_, batchId) = await CreateOpenBatchAsync(policy: PaymentPolicies.FullPayment);
        var (applicationId, enrollmentId, invoiceId) = await SubmitAndApproveAsync(batchId, "0771112403");

        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ECertDbContext>();
            var invoices = scope.ServiceProvider.GetRequiredService<RegistrationInvoiceService>();
            var workflow = scope.ServiceProvider.GetRequiredService<EnrollmentWorkflowService>();
            var enrollment = await db.Registrations
                .Include(r => r.Invoice)
                .Include(r => r.Batch)
                .SingleAsync(r => r.RegistrationId == enrollmentId);

            await invoices.ApplyExemptionAsync(enrollment, 200m, "إعفاء جزئي", "test");
            enrollment.Invoice!.PaidAmount = 300m;
            enrollment.Invoice.Status = "PartiallyPaid";
            await db.SaveChangesAsync();

            Assert.True(await workflow.TryActivateForInvoiceAsync(invoiceId));
        }

        var enrollmentAfter = await _fixture.Factory.WithDbAsync(db =>
            db.Registrations.AsNoTracking().SingleAsync(r => r.RegistrationId == enrollmentId));
        var applicationAfter = await _fixture.Factory.WithDbAsync(db =>
            db.Applications.AsNoTracking().SingleAsync(a => a.ApplicationId == applicationId));
        var invoiceAfter = await _fixture.Factory.WithDbAsync(db =>
            db.Invoices.AsNoTracking().SingleAsync(i => i.InvoiceId == invoiceId));

        Assert.Equal(EnrollmentStatuses.Accepted, enrollmentAfter.Status);
        Assert.Null(applicationAfter.SeatHeldUntil);
        Assert.Equal(ApplicationStages.Enrolled, applicationAfter.Stage);
        Assert.Equal(300m, invoiceAfter.TotalAmount);
        Assert.Equal(300m, invoiceAfter.PaidAmount);
        Assert.Equal(0m, invoiceAfter.RemainingAmount);
    }

    [Fact]
    public async Task Approving_a_partial_exemption_after_acceptance_activates_and_keeps_the_debt()
    {
        var (_, batchId) = await CreateOpenBatchAsync(policy: PaymentPolicies.AnyPayment);
        await _fixture.Factory.WithDbAsync(async db =>
        {
            var batch = await db.CourseBatches.SingleAsync(b => b.BatchId == batchId);
            batch.ExemptionCapAmount = 1000m;
            batch.ExemptionCapUpdatedBy = "test";
            batch.ExemptionCapUpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return 0;
        });

        var (applicationId, enrollmentId, invoiceId) = await SubmitAndApproveAsync(batchId, "0771112404");

        await _fixture.Factory.WithDbAsync(async db =>
        {
            db.Users.AddRange(
                new User { UserId = 9101, Username = "requester-9101", FullName = "Requester", Email = "r9101@test.local", PasswordHash = "x" },
                new User { UserId = 9102, Username = "approver-9102", FullName = "Approver", Email = "a9102@test.local", PasswordHash = "x" });
            await db.SaveChangesAsync();
            return 0;
        });

        int requestId;
        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var exemptions = scope.ServiceProvider.GetRequiredService<ExemptionService>();
            var requested = await exemptions.RequestAsync(
                StaffPrincipal(9101, AdminPermissions.RequestExemptions), invoiceId, 200m, "إعفاء جزئي");
            Assert.True(requested.Success, requested.Message);
            requestId = requested.Request!.ExemptionRequestId;
        }

        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var exemptions = scope.ServiceProvider.GetRequiredService<ExemptionService>();
            var approved = await exemptions.ApproveAsync(
                StaffPrincipal(9102, AdminPermissions.ApproveExemptions), requestId, "معتمد");
            Assert.True(approved.Success, approved.Message);
        }

        var enrollmentAfter = await _fixture.Factory.WithDbAsync(db =>
            db.Registrations.AsNoTracking().SingleAsync(r => r.RegistrationId == enrollmentId));
        var applicationAfter = await _fixture.Factory.WithDbAsync(db =>
            db.Applications.AsNoTracking().SingleAsync(a => a.ApplicationId == applicationId));
        var invoiceAfter = await _fixture.Factory.WithDbAsync(db =>
            db.Invoices.AsNoTracking().SingleAsync(i => i.InvoiceId == invoiceId));

        Assert.Equal(EnrollmentStatuses.Accepted, enrollmentAfter.Status);
        Assert.Equal(ApplicationStages.Enrolled, applicationAfter.Stage);
        Assert.Null(applicationAfter.SeatHeldUntil);
        Assert.Equal(300m, invoiceAfter.TotalAmount);
        Assert.Equal(0m, invoiceAfter.PaidAmount);
        Assert.Equal(300m, invoiceAfter.RemainingAmount);
    }

    [Fact]
    public async Task An_overdue_hold_whose_exemption_satisfies_the_policy_activates_instead_of_cancelling()
    {
        var (_, batchId) = await CreateOpenBatchAsync(holdHours: 1, policy: PaymentPolicies.AnyPayment);
        var (applicationId, enrollmentId, invoiceId) = await SubmitAndApproveAsync(batchId, "0771112405");

        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ECertDbContext>();
            var invoices = scope.ServiceProvider.GetRequiredService<RegistrationInvoiceService>();
            var enrollment = await db.Registrations
                .Include(r => r.Invoice)
                .Include(r => r.Batch)
                .SingleAsync(r => r.RegistrationId == enrollmentId);

            await invoices.ApplyExemptionAsync(enrollment, 200m, "إعفاء جزئي", "test");

            var application = await db.Applications.SingleAsync(a => a.ApplicationId == applicationId);
            application.SeatHeldUntil = DateTime.Now.AddHours(-1);
            await db.SaveChangesAsync();
        }

        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var workflow = scope.ServiceProvider.GetRequiredService<EnrollmentWorkflowService>();
            Assert.Equal(0, await workflow.ExpireOverdueHoldsAsync(DateTime.Now));
        }

        var enrollmentAfter = await _fixture.Factory.WithDbAsync(db =>
            db.Registrations.AsNoTracking().SingleAsync(r => r.RegistrationId == enrollmentId));
        var applicationAfter = await _fixture.Factory.WithDbAsync(db =>
            db.Applications.AsNoTracking().SingleAsync(a => a.ApplicationId == applicationId));
        var invoiceAfter = await _fixture.Factory.WithDbAsync(db =>
            db.Invoices.AsNoTracking().SingleAsync(i => i.InvoiceId == invoiceId));

        Assert.Equal(EnrollmentStatuses.Accepted, enrollmentAfter.Status);
        Assert.Equal(ApplicationStages.Enrolled, applicationAfter.Stage);
        Assert.Null(applicationAfter.SeatHeldUntil);
        Assert.NotEqual("Cancelled", invoiceAfter.Status);
        Assert.Equal(300m, invoiceAfter.TotalAmount);
        Assert.Equal(300m, invoiceAfter.RemainingAmount);
    }

    [Fact]
    public async Task A_partial_exemption_does_not_unlock_the_certificate()
    {
        var (_, batchId) = await CreateOpenBatchAsync();
        await _fixture.Factory.WithDbAsync(async db =>
        {
            var fee = await db.CourseFees.SingleAsync(f =>
                f.BatchId == batchId && f.FeeType == CourseFeeTypes.Certificate);
            fee.IsActive = false;
            await db.SaveChangesAsync();
            return 0;
        });

        var (_, enrollmentId, _) = await SubmitAndApproveAsync(batchId, "0771112406");

        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ECertDbContext>();
            var invoices = scope.ServiceProvider.GetRequiredService<RegistrationInvoiceService>();
            var enrollment = await db.Registrations
                .Include(r => r.Invoice)
                .Include(r => r.Batch)
                .SingleAsync(r => r.RegistrationId == enrollmentId);

            await invoices.ApplyExemptionAsync(enrollment, 200m, "إعفاء جزئي", "test");
            enrollment.Status = EnrollmentStatuses.Completed;
            enrollment.Batch!.Status = BatchStatuses.Completed;
            await db.SaveChangesAsync();
        }

        CertificateEligibilityResult result;
        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ECertDbContext>();
            var eligibility = scope.ServiceProvider.GetRequiredService<CertificateEligibilityService>();
            var enrollment = await db.Registrations
                .Include(r => r.Invoice)!.ThenInclude(i => i!.Items)
                .SingleAsync(r => r.RegistrationId == enrollmentId);
            result = await eligibility.EvaluateAsync(enrollment);
        }

        Assert.False(result.Eligible);
        Assert.Equal(CertificateEligibilityCode.CertificateFeeUnpaid, result.Code);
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
        decimal? priceOverride = null, string? discountType = null, decimal discountValue = 0)
    {
        var courseId = await _fixture.Factory.CreateCourseAsync($"دورة سير العمل {Guid.NewGuid():N}"[..28]);

        var batchId = await _fixture.Factory.WithDbAsync(async db =>
        {
            var batch = new CourseBatch
            {
                CourseId = courseId,
                BatchCode = $"B-{Guid.NewGuid():N}"[..12],
                Name = "دفعة اختبار",
                Capacity = capacity,
                Status = BatchStatuses.Open,
                DeliveryMode = DeliveryModes.InPerson,
                Price = priceOverride ?? 500m,
                DiscountType = discountType,
                DiscountValue = discountValue,
                SeatHoldHours = holdHours,
                PaymentPolicy = policy,
                StartDate = DateTime.Today.AddDays(40),
                CreatedAt = DateTime.Now
            };
            db.CourseBatches.Add(batch);
            await db.SaveChangesAsync();

            db.CourseFees.Add(new CourseFee
            {
                BatchId = batch.BatchId,
                Name = "رسوم الشهادة",
                FeeType = CourseFeeTypes.Certificate,
                Amount = 100m,
                IsOptional = true,
                IsActive = true,
                CreatedAt = DateTime.Now
            });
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

    private static ClaimsPrincipal StaffPrincipal(int userId, params string[] permissions) =>
        new(new ClaimsIdentity(
            permissions
                .Select(p => new Claim(AdminPrincipalExtensions.PermissionClaimType, p))
                .Append(new Claim(ClaimTypes.NameIdentifier, userId.ToString()))
                .Append(new Claim(ClaimTypes.Name, $"staff-{userId}")),
            "Test"));
}
