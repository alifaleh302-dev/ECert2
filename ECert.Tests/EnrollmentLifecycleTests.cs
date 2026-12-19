using ECert.Data;
using ECert.Models;
using ECert.Services;
using ECert.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ECert.Tests;

/// <summary>
/// Covers the admission lifecycle beyond the happy path: review, reopen, cancellation, transfers,
/// duplicate-identity merges and batch closing. Every test builds its own course and batches.
/// </summary>
[Collection(AppCollection.Name)]
public class EnrollmentLifecycleTests
{
    private readonly AppFixture _fixture;

    public EnrollmentLifecycleTests(AppFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task Application_moves_through_review_rejection_reopen_and_approval()
    {
        var (_, batchId) = await CreateBatchAsync();
        var application = await SubmitAsync(batchId, "0771112401");

        using var scope = _fixture.Factory.Services.CreateScope();
        var workflow = scope.ServiceProvider.GetRequiredService<EnrollmentWorkflowService>();

        var reviewed = await workflow.StartReviewAsync(application.ApplicationId, "reviewer");
        Assert.Equal(ApplicationStages.UnderReview, reviewed.Stage);

        var rejected = await workflow.RejectAsync(application.ApplicationId, "reviewer", "بيانات ناقصة");
        Assert.Equal(ApplicationStages.Rejected, rejected.Stage);
        Assert.Equal("بيانات ناقصة", rejected.RejectionReason);

        var reopened = await workflow.ReopenAsync(application.ApplicationId, "reviewer");
        Assert.Equal(ApplicationStages.UnderReview, reopened.Stage);
        Assert.Null(reopened.RejectionReason);
        Assert.Null(reopened.DecidedBy);

        var approved = await workflow.ApproveAsync(application.ApplicationId, "reviewer");
        Assert.Equal(ApplicationStages.Approved, approved.Stage);
        Assert.NotNull(approved.EnrollmentId);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => workflow.StartReviewAsync(application.ApplicationId, "reviewer"));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => workflow.WaitlistAsync(application.ApplicationId, "reviewer"));
    }

    [Fact]
    public async Task Correction_requested_application_can_be_approved_directly()
    {
        var (_, batchId) = await CreateBatchAsync();
        var application = await SubmitAsync(batchId, "0771112409");

        await _fixture.Factory.WithDbAsync(async db =>
        {
            var app = await db.Applications.SingleAsync(a => a.ApplicationId == application.ApplicationId);
            app.Stage = ApplicationStages.CorrectionRequested;
            await db.SaveChangesAsync();
            return true;
        });

        using var scope = _fixture.Factory.Services.CreateScope();
        var workflow = scope.ServiceProvider.GetRequiredService<EnrollmentWorkflowService>();
        var approved = await workflow.ApproveAsync(application.ApplicationId, "reviewer");

        Assert.Equal(ApplicationStages.Approved, approved.Stage);
    }

    [Fact]
    public async Task Cancelling_an_approved_application_voids_the_invoice_and_promotes_the_waitlist()
    {
        var (_, batchId) = await CreateBatchAsync(capacity: 1);

        var first = await SubmitAsync(batchId, "0771112402");
        using var scope = _fixture.Factory.Services.CreateScope();
        var workflow = scope.ServiceProvider.GetRequiredService<EnrollmentWorkflowService>();
        var approved = await workflow.ApproveAsync(first.ApplicationId, "test");
        var second = await SubmitAsync(batchId, "0771112403");
        Assert.Equal(ApplicationStages.Waitlisted, second.Stage);

        var cancelled = await workflow.CancelAsync(approved.ApplicationId, "test", "انسحاب قبل السداد");

        Assert.Equal(ApplicationStages.Cancelled, cancelled.Stage);
        var enrollment = await _fixture.Factory.WithDbAsync(db =>
            db.Registrations.AsNoTracking().SingleAsync(r => r.RegistrationId == approved.EnrollmentId));
        var invoice = await _fixture.Factory.WithDbAsync(db =>
            db.Invoices.AsNoTracking().SingleAsync(i => i.RegistrationId == approved.EnrollmentId));
        var promoted = await _fixture.Factory.WithDbAsync(db =>
            db.Applications.AsNoTracking().SingleAsync(a => a.ApplicationId == second.ApplicationId));

        Assert.Equal(EnrollmentStatuses.Cancelled, enrollment.Status);
        Assert.Equal("Cancelled", invoice.Status);
        Assert.Equal(ApplicationStages.Approved, promoted.Stage);
        Assert.NotNull(promoted.EnrollmentId);
    }

    [Fact]
    public async Task Transfer_moves_the_enrollment_and_application_and_promotes_the_source_waitlist()
    {
        var courseId = await _fixture.Factory.CreateCourseAsync($"دورة نقل {Guid.NewGuid():N}"[..26]);
        var sourceBatch = await AddBatchAsync(courseId, capacity: 1);
        var targetBatch = await AddBatchAsync(courseId, capacity: 5);

        var first = await SubmitAsync(sourceBatch, "0771112404");
        using var scope = _fixture.Factory.Services.CreateScope();
        var workflow = scope.ServiceProvider.GetRequiredService<EnrollmentWorkflowService>();
        var approved = await workflow.ApproveAsync(first.ApplicationId, "test");
        var waiting = await SubmitAsync(sourceBatch, "0771112405");
        Assert.Equal(ApplicationStages.Waitlisted, waiting.Stage);

        var moved = await workflow.TransferAsync(approved.EnrollmentId!.Value, targetBatch, "test");

        var movedApplication = await _fixture.Factory.WithDbAsync(db =>
            db.Applications.AsNoTracking().SingleAsync(a => a.EnrollmentId == approved.EnrollmentId));
        var promoted = await _fixture.Factory.WithDbAsync(db =>
            db.Applications.AsNoTracking().SingleAsync(a => a.ApplicationId == waiting.ApplicationId));

        Assert.Equal(targetBatch, moved.BatchId);
        Assert.Equal(targetBatch, movedApplication.BatchId);
        Assert.Equal(ApplicationStages.Approved, promoted.Stage);
        Assert.Equal(sourceBatch, await _fixture.Factory.WithDbAsync(db =>
            db.Registrations.Where(r => r.RegistrationId == promoted.EnrollmentId)
                .Select(r => r.BatchId).SingleAsync()));

        var completedBatch = await AddBatchAsync(courseId, status: BatchStatuses.Completed);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => workflow.TransferAsync(approved.EnrollmentId!.Value, completedBatch, "test"));

        await workflow.WithdrawAsync(approved.EnrollmentId!.Value, "test", "انسحاب");
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => workflow.TransferAsync(approved.EnrollmentId!.Value, targetBatch, "test"));
    }

    [Fact]
    public async Task Batch_cannot_close_with_pending_payment_or_cancel_with_active_enrollments()
    {
        var (_, batchId) = await CreateBatchAsync();

        var application = await SubmitAsync(batchId, "0771112406");
        using var scope = _fixture.Factory.Services.CreateScope();
        var workflow = scope.ServiceProvider.GetRequiredService<EnrollmentWorkflowService>();
        var approved = await workflow.ApproveAsync(application.ApplicationId, "test");

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => workflow.CompleteBatchAsync(batchId, "test"));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => workflow.CancelBatchAsync(batchId, "test"));

        await _fixture.Factory.WithDbAsync(async db =>
        {
            var registration = await db.Registrations.SingleAsync(r => r.RegistrationId == approved.EnrollmentId);
            registration.Status = EnrollmentStatuses.Accepted;
            var application = await db.Applications.SingleAsync(a => a.ApplicationId == approved.ApplicationId);
            application.Stage = ApplicationStages.Enrolled;
            var batch = await db.CourseBatches.SingleAsync(b => b.BatchId == batchId);
            batch.Status = BatchStatuses.InProgress;
            await db.SaveChangesAsync();
            return true;
        });

        using var completionScope = _fixture.Factory.Services.CreateScope();
        var completionWorkflow = completionScope.ServiceProvider.GetRequiredService<EnrollmentWorkflowService>();
        await completionWorkflow.CompleteEnrollmentAsync(approved.EnrollmentId!.Value, "test");
        var completed = await completionWorkflow.CompleteBatchAsync(batchId, "test");
        Assert.Equal(1, completed);

        var batch = await _fixture.Factory.WithDbAsync(db =>
            db.CourseBatches.AsNoTracking().SingleAsync(b => b.BatchId == batchId));
        var enrollment = await _fixture.Factory.WithDbAsync(db =>
            db.Registrations.AsNoTracking().SingleAsync(r => r.RegistrationId == approved.EnrollmentId));
        Assert.Equal(BatchStatuses.Completed, batch.Status);
        Assert.Equal(EnrollmentStatuses.Completed, enrollment.Status);
        Assert.NotNull(enrollment.CompletedAt);
    }

    [Fact]
    public async Task Waitlist_promotes_when_seats_become_available()
    {
        var (_, batchId) = await CreateBatchAsync(capacity: 1);

        var first = await SubmitAsync(batchId, "0771112407");
        using var scope = _fixture.Factory.Services.CreateScope();
        var workflow = scope.ServiceProvider.GetRequiredService<EnrollmentWorkflowService>();
        await workflow.ApproveAsync(first.ApplicationId, "test");
        var waiting = await SubmitAsync(batchId, "0771112408");
        Assert.Equal(ApplicationStages.Waitlisted, waiting.Stage);

        await _fixture.Factory.WithDbAsync(async db =>
        {
            var batch = await db.CourseBatches.SingleAsync(b => b.BatchId == batchId);
            batch.Capacity = 2;
            await db.SaveChangesAsync();
            return true;
        });

        var promoted = await workflow.PromoteWaitlistAsync(batchId, "test");
        var waitingAfter = await _fixture.Factory.WithDbAsync(db =>
            db.Applications.AsNoTracking().SingleAsync(a => a.ApplicationId == waiting.ApplicationId));

        Assert.Equal(1, promoted);
        Assert.Equal(ApplicationStages.Approved, waitingAfter.Stage);
        Assert.NotNull(waitingAfter.EnrollmentId);
    }

    [Fact]
    public async Task Merging_duplicate_identity_moves_records_and_retires_the_old_login()
    {
        var (_, keeperBatch) = await CreateBatchAsync();
        var (_, duplicateBatch) = await CreateBatchAsync();
        var (_, thirdBatch) = await CreateBatchAsync();

        var keeperApplication = await SubmitAsync(keeperBatch, "0771112409");
        var duplicateApplication = await SubmitAsync(duplicateBatch, "0771112410", "dup@example.com");

        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var workflow = scope.ServiceProvider.GetRequiredService<EnrollmentWorkflowService>();
            await workflow.ApproveAsync(keeperApplication.ApplicationId, "test");
            await workflow.ApproveAsync(duplicateApplication.ApplicationId, "test");
        }

        await _fixture.Factory.WithDbAsync(async db =>
        {
            var keeper = await db.Students.SingleAsync(s => s.StudentId == keeperApplication.StudentId);
            var duplicate = await db.Students.SingleAsync(s => s.StudentId == duplicateApplication.StudentId);
            keeper.Email = null;
            keeper.EmailVerifiedAt = null;
            duplicate.EmailVerifiedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return true;
        });

        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var merge = scope.ServiceProvider.GetRequiredService<StudentMergeService>();
            var result = await merge.MergeAsync(duplicateApplication.StudentId!.Value, keeperApplication.StudentId!.Value, "test");
            Assert.Equal(keeperApplication.StudentId, result.KeeperStudentId);
            Assert.Equal(1, result.MovedEnrollments);
            Assert.Equal(1, result.MovedApplications);
        }

        var duplicate = await _fixture.Factory.WithDbAsync(db =>
            db.Students.AsNoTracking().SingleAsync(s => s.StudentId == duplicateApplication.StudentId));
        var keeperStudent = await _fixture.Factory.WithDbAsync(db =>
            db.Students.AsNoTracking().SingleAsync(s => s.StudentId == keeperApplication.StudentId));

        Assert.Equal(StudentStatuses.Merged, duplicate.Status);
        Assert.Equal(keeperApplication.StudentId, duplicate.MergedIntoStudentId);
        Assert.NotNull(duplicate.MergedAt);
        Assert.Equal("dup@example.com", keeperStudent.Email);
        Assert.Null(duplicate.Email);
        Assert.Null(duplicate.EmailVerifiedAt);
        Assert.StartsWith("MERGED-", duplicate.Phone);

        var movedEnrollments = await _fixture.Factory.WithDbAsync(db =>
            db.Registrations.CountAsync(r => r.StudentId == keeperApplication.StudentId));
        var movedApplications = await _fixture.Factory.WithDbAsync(db =>
            db.Applications.CountAsync(a => a.StudentId == keeperApplication.StudentId));
        Assert.Equal(2, movedEnrollments);
        Assert.Equal(2, movedApplications);

        var reused = await SubmitAsync(thirdBatch, "0771112409");
        Assert.Equal(keeperApplication.StudentId, reused.StudentId);
    }

    [Fact]
    public async Task Merging_is_blocked_when_both_identities_hold_the_same_batch()
    {
        var (_, batchId) = await CreateBatchAsync();
        var first = await SubmitAsync(batchId, "0771112411", "one@example.com");
        var second = await SubmitAsync(batchId, "0771112412", "two@example.com");

        using var scope = _fixture.Factory.Services.CreateScope();
        var merge = scope.ServiceProvider.GetRequiredService<StudentMergeService>();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => merge.MergeAsync(second.StudentId!.Value, first.StudentId!.Value, "test"));

        var statuses = await _fixture.Factory.WithDbAsync(db =>
            db.Students.Where(s => s.StudentId == first.StudentId || s.StudentId == second.StudentId)
                .Select(s => s.Status).ToListAsync());
        Assert.DoesNotContain(StudentStatuses.Merged, statuses);
    }

    [Fact]
    public void Batch_status_transitions_are_linear()
    {
        Assert.True(BatchStatuses.CanTransition(BatchStatuses.Draft, BatchStatuses.Published));
        Assert.True(BatchStatuses.CanTransition(BatchStatuses.Published, BatchStatuses.Open));
        Assert.True(BatchStatuses.CanTransition(BatchStatuses.Open, BatchStatuses.InProgress));
        Assert.True(BatchStatuses.CanTransition(BatchStatuses.InProgress, BatchStatuses.Completed));
        Assert.False(BatchStatuses.CanTransition(BatchStatuses.Draft, BatchStatuses.Open));
        Assert.False(BatchStatuses.CanTransition(BatchStatuses.Completed, BatchStatuses.Open));
        Assert.False(BatchStatuses.CanTransition(BatchStatuses.Cancelled, BatchStatuses.Draft));
        Assert.Empty(BatchStatuses.NextStatuses(BatchStatuses.Completed));
    }

    [Fact]
    public async Task Application_snapshot_keeps_submitted_values_and_marks_a_reused_profile()
    {
        var (courseId, batchId) = await CreateBatchAsync();
        var secondBatchId = await AddBatchAsync(courseId);

        using var scope = _fixture.Factory.Services.CreateScope();
        var workflow = scope.ServiceProvider.GetRequiredService<EnrollmentWorkflowService>();

        var first = await workflow.SubmitAsync(new ApplicationSubmission
        {
            BatchId = batchId,
            Profile = new StudentProfile
            {
                FullNameArabic = "الاسم الأصلي",
                FullNameEnglish = "Original Name",
                Gender = "Male",
                Phone = "0771112499",
                Email = "original@example.com"
            }
        });
        var second = await workflow.SubmitAsync(new ApplicationSubmission
        {
            BatchId = secondBatchId,
            Profile = new StudentProfile
            {
                FullNameArabic = "اسم مقدم جديد",
                FullNameEnglish = "New Applicant Name",
                Gender = "Female",
                Phone = "0771112499",
                Email = "new.applicant@example.com"
            }
        });

        Assert.False(first.ReusedExistingStudent);
        Assert.True(second.ReusedExistingStudent);
        Assert.Equal("اسم مقدم جديد", second.SubmittedFullNameArabic);
        Assert.Equal("New Applicant Name", second.SubmittedFullNameEnglish);
        Assert.Equal(PhoneNumbers.Normalize("0771112499"), second.SubmittedPhone);
        Assert.Equal("new.applicant@example.com", second.SubmittedEmail);
        Assert.Equal("Female", second.SubmittedGender);

        var student = await _fixture.Factory.WithDbAsync(db => db.Students.AsNoTracking()
            .SingleAsync(s => s.StudentId == second.StudentId));
        Assert.Equal("الاسم الأصلي", student.FullNameArabic);
        Assert.Equal("original@example.com", student.Email);
    }

    [Fact]
    public async Task Action_notifications_include_the_portal_login_link()
    {
        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var notify = scope.ServiceProvider.GetRequiredService<NotificationService>();
            await notify.SendAsync("طالب", "967771112499", null, "ApplicationApproved",
                "تم قبول طلبك.", "SMS", "Application", 1);
        }

        var message = await _fixture.Factory.WithDbAsync(db => db.Notifications.AsNoTracking()
            .Where(n => n.NotificationType == "ApplicationApproved")
            .OrderByDescending(n => n.NotificationId)
            .Select(n => n.Message)
            .FirstAsync());
        Assert.Contains("/portal/login", message);
    }

    private async Task<Application> SubmitAsync(int batchId, string phone, string? email = null)
    {
        using var scope = _fixture.Factory.Services.CreateScope();
        var workflow = scope.ServiceProvider.GetRequiredService<EnrollmentWorkflowService>();
        return await workflow.SubmitAsync(new ApplicationSubmission
        {
            BatchId = batchId,
            Profile = new StudentProfile
            {
                FullNameArabic = "طالب دورة حياة",
                FullNameEnglish = "Lifecycle Student",
                Gender = "Male",
                Phone = phone,
                Email = email ?? $"{phone}@example.com"
            }
        });
    }

    private async Task<(int CourseId, int BatchId)> CreateBatchAsync(
        int capacity = 10, string status = BatchStatuses.Open)
    {
        var courseId = await _fixture.Factory.CreateCourseAsync($"دورة حياة {Guid.NewGuid():N}"[..26]);
        var batchId = await AddBatchAsync(courseId, capacity, status);
        return (courseId, batchId);
    }

    private Task<int> AddBatchAsync(int courseId, int capacity = 10, string status = BatchStatuses.Open) =>
        _fixture.Factory.WithDbAsync(async db =>
        {
            var batch = new CourseBatch
            {
                CourseId = courseId,
                BatchCode = $"B-{Guid.NewGuid():N}"[..12],
                Name = "دفعة دورة الحياة",
                Capacity = capacity,
                Status = status,
                DeliveryMode = DeliveryModes.InPerson,
                Price = 500m,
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
}
