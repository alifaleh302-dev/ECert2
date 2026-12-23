using System.Data;
using System.Security.Claims;
using ECert.Data;
using ECert.Models;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace ECert.Services;

/// <summary>Everything an applicant supplies when applying to one batch.</summary>
public sealed class ApplicationSubmission
{
    public StudentProfile Profile { get; init; } = new();
    public int BatchId { get; init; }
    public bool CertificateFeeSelected { get; init; }
    public string Source { get; init; } = ApplicationSources.Public;
    public string? CreatedBy { get; init; }

    /// <summary>Staff entries may be recorded outside the public registration window.</summary>
    public bool BypassRegistrationWindow { get; init; }
}

/// <summary>
/// The admission workflow: submit → review → decide (approve / waitlist / reject) → seat hold →
/// payment → active enrollment. Every seat decision runs inside a transaction that locks the batch
/// row, so two simultaneous approvals cannot oversell the last seat, and the waitlist is promoted
/// in order whenever a seat is released.
/// </summary>
public class EnrollmentWorkflowService
{
    private readonly ECertDbContext _db;
    private readonly StudentDirectoryService _students;
    private readonly BatchCapacityService _capacity;
    private readonly RegistrationInvoiceService _invoices;
    private readonly AuditLogService _audit;
    private readonly NotificationService _notifications;
    private readonly ApplicationMessagingPolicy _messagingPolicy;
    private readonly ApplicationWhatsAppReviewService _whatsAppReviews;
    private readonly StudentEnrollmentStatusService _enrollmentStatus;
    private readonly NumberSequenceService _numbers;
    private readonly IOutputCacheStore _publicCache;
    private readonly ILogger<EnrollmentWorkflowService> _logger;

    public EnrollmentWorkflowService(
        ECertDbContext db,
        StudentDirectoryService students,
        BatchCapacityService capacity,
        RegistrationInvoiceService invoices,
        AuditLogService audit,
        NotificationService notifications,
        ApplicationMessagingPolicy messagingPolicy,
        ApplicationWhatsAppReviewService whatsAppReviews,
        StudentEnrollmentStatusService enrollmentStatus,
        NumberSequenceService numbers,
        IOutputCacheStore publicCache, ILogger<EnrollmentWorkflowService> logger)
    {
        _db = db;
        _students = students;
        _capacity = capacity;
        _invoices = invoices;
        _audit = audit;
        _notifications = notifications;
        _messagingPolicy = messagingPolicy;
        _whatsAppReviews = whatsAppReviews;
        _enrollmentStatus = enrollmentStatus;
        _numbers = numbers;
        _publicCache = publicCache;
        _logger = logger;
    }

    public async Task<Application> SubmitAsync(ApplicationSubmission submission, CancellationToken ct = default)
    {
        await using var transaction = await BeginWorkflowTransactionAsync(ct);
        var batch = await LoadAndLockBatchAsync(submission.BatchId, ct)
            ?? throw new InvalidOperationException("الدفعة غير موجودة.");

        if (batch.Course is null || batch.Course.IsDeleted ||
            batch.Course.Status != CourseStatuses.Published)
            throw new InvalidOperationException("الدورة غير متاحة للتسجيل حالياً.");

        if (!submission.BypassRegistrationWindow && !batch.IsAcceptingApplications)
            throw new InvalidOperationException("التسجيل غير متاح لهذه الدفعة حالياً.");

        var existing = await _students.FindExistingAsync(submission.Profile, ct);
        var student = await _students.FindOrCreateAsync(submission.Profile, ct);

        var existingEnrollment = await _enrollmentStatus.FindActiveAsync(student.StudentId, batch.BatchId, ct);
        if (existingEnrollment is not null)
            throw new InvalidOperationException(existingEnrollment.FollowUpMessage);

        var hasSeat = await _capacity.HasCapacityAsync(batch.BatchId, ct);
        var now = DateTime.Now;

        var application = new Application
        {
            ApplicationNumber = await NextApplicationNumberAsync(ct),
            StudentId = student.StudentId,
            Student = student,
            BatchId = batch.BatchId,
            Batch = batch,
            CourseId = batch.CourseId,
            Course = batch.Course,
            Stage = hasSeat ? ApplicationStages.UnderReview : ApplicationStages.Waitlisted,
            Source = submission.Source,
            SubmittedAt = now,
            CreatedAt = now,
            WaitlistedAt = hasSeat ? null : now,
            SubmittedFullNameArabic = submission.Profile.FullNameArabic.Trim(),
            SubmittedFullNameEnglish = submission.Profile.FullNameEnglish.Trim(),
            SubmittedPhone = PhoneNumbers.Normalize(submission.Profile.Phone) ?? string.Empty,
            SubmittedEmail = StudentDirectoryService.NormalizeEmail(submission.Profile.Email),
            SubmittedGender = submission.Profile.Gender?.Trim(),
            SubmittedUniversityName = submission.Profile.UniversityNameSnapshot?.Trim(),
            SubmittedCollegeName = submission.Profile.CollegeNameSnapshot?.Trim(),
            SubmittedSpecializationName = submission.Profile.SpecializationNameSnapshot?.Trim(),
            SubmittedAcademicLevel = submission.Profile.AcademicLevel?.Trim(),
            ReusedExistingStudent = existing is not null,
            IdentityStatus = ApplicationIdentityStatuses.Linked,
            IdentityResolvedAt = now,
            IdentityResolvedBy = submission.CreatedBy ?? submission.Source
        };

        foreach (var fee in batch.Fees.Where(f => f.IsActive))
        {
            application.Fees.Add(new ApplicationFee
            {
                CourseFeeId = fee.CourseFeeId,
                Name = fee.Name,
                FeeType = fee.FeeType,
                Description = fee.Description,
                Amount = fee.Amount,
                IsOptional = fee.IsOptional,
                IsSelected = !fee.IsOptional ||
                             (CourseFeeTypes.IsCertificate(fee.FeeType) && submission.CertificateFeeSelected),
                CreatedAt = now
            });
        }

        _db.Applications.Add(application);
        await _db.SaveChangesAsync(ct);

        await _audit.LogAsync(submission.CreatedBy ?? ApplicationSources.Public, "Submit", "Application",
            application.ApplicationId, null,
            $"Batch {batch.BatchCode}; stage {application.Stage}; student {student.StudentNumber}");

        await NotifyApplicantAsync(student, "ApplicationSubmitted",
            $"تم استلام طلبك {application.ApplicationNumber} للدفعة {batch.BatchCode}. " +
            (hasSeat
                ? "طلبك قيد المراجعة وسنبلغك بالقرار."
                : "الدفعة مكتملة العدد وأُضفت إلى قائمة الانتظار."),
            "Application", application.ApplicationId, ct);

        await transaction.CommitAsync(ct);
        return application;
    }

    public async Task<Application> ApproveAsync(int applicationId, string by, CancellationToken ct = default,
        bool notifyApplicant = true)
    {
        await using var transaction = await BeginWorkflowTransactionAsync(ct);

        var application = await LoadApplicationAsync(applicationId, ct)
            ?? throw new InvalidOperationException("الطلب غير موجود.");

        await LoadAndLockBatchAsync(application.BatchId, ct);
        await _db.Entry(application).ReloadAsync(ct);
        await ApproveCoreAsync(application, by, ct, notifyApplicant);

        await transaction.CommitAsync(ct);
        return application;
    }

    /// <summary>Marks a freshly submitted application as being reviewed by a staff member.</summary>
    public async Task<Application> StartReviewAsync(int applicationId, string by, CancellationToken ct = default)
    {
        var application = await LoadApplicationAsync(applicationId, ct)
            ?? throw new InvalidOperationException("الطلب غير موجود.");

        if (application.Stage == ApplicationStages.UnderReview)
            return application;

        if (application.Stage != ApplicationStages.CorrectionRequested)
            throw new InvalidOperationException("لا يمكن بدء المراجعة إلا لطلب بحاجة إلى تصحيح.");

        application.Stage = ApplicationStages.UnderReview;

        await _db.SaveChangesAsync(ct);
        await _audit.LogAsync(by, "StartReview", "Application", application.ApplicationId, null,
            $"Batch {application.BatchId}");
        return application;
    }

    /// <summary>Manual move to the waitlist (a reviewer can hold an application without rejecting it).</summary>
    public async Task<Application> WaitlistAsync(int applicationId, string by, CancellationToken ct = default)
    {
        var application = await LoadApplicationAsync(applicationId, ct)
            ?? throw new InvalidOperationException("الطلب غير موجود.");

        if (application.Stage == ApplicationStages.Waitlisted)
            return application;

        if (application.Stage is not (ApplicationStages.UnderReview or ApplicationStages.CorrectionRequested))
            throw new InvalidOperationException("لا يمكن نقل هذا الطلب إلى قائمة الانتظار.");

        application.Stage = ApplicationStages.Waitlisted;
        application.WaitlistedAt = DateTime.Now;
        application.DecisionAt = DateTime.Now;
        application.DecidedBy = by;

        await _db.SaveChangesAsync(ct);
        await _audit.LogAsync(by, "Waitlist", "Application", application.ApplicationId, null,
            $"Batch {application.BatchId}");
        return application;
    }

    public async Task<Application> RejectAsync(int applicationId, string by, string reason,
        CancellationToken ct = default, bool notifyApplicant = true)
    {
        var application = await LoadApplicationAsync(applicationId, ct)
            ?? throw new InvalidOperationException("الطلب غير موجود.");

        if (application.Stage is ApplicationStages.Enrolled || application.EnrollmentId != null)
            throw new InvalidOperationException("لا يمكن رفض طلب تحوّل إلى قيد؛ استخدم الانسحاب.");

        if (application.Stage is not (ApplicationStages.UnderReview
            or ApplicationStages.Waitlisted or ApplicationStages.CorrectionRequested))
            throw new InvalidOperationException("لا يمكن رفض هذا الطلب في مرحلته الحالية.");

        application.Stage = ApplicationStages.Rejected;
        application.RejectionReason = reason;
        application.DecisionNote = reason;
        application.DecisionAt = DateTime.Now;
        application.DecidedBy = by;

        await _db.SaveChangesAsync(ct);
        await _audit.LogAsync(by, "Reject", "Application", application.ApplicationId, null, $"Reason: {reason}");

        if (notifyApplicant)
        {
            var student = application.Student;
            if (student == null && application.StudentId is int studentId)
                student = await _db.Students.FindAsync(new object?[] { studentId }, ct);
            await NotifyApplicantAsync(student, "ApplicationRejected",
                $"نأسف لإبلاغك بأن طلبك {application.ApplicationNumber} لم يُقبل. السبب: {reason}",
                "Application", application.ApplicationId, ct);
        }

        return application;
    }

    /// <summary>
    /// Cancels an application that has not become an active enrollment. A held seat is released,
    /// its unpaid invoice is voided and the waitlist moves up; active enrollments must be withdrawn.
    /// </summary>
    public async Task<Application> CancelAsync(int applicationId, string by, string? reason,
        CancellationToken ct = default, bool notifyApplicant = true)
    {
        await using var transaction = await BeginWorkflowTransactionAsync(ct);

        var application = await _db.Applications
            .Include(a => a.Student)
            .Include(a => a.Enrollment)!.ThenInclude(r => r!.Invoice)
            .FirstOrDefaultAsync(a => a.ApplicationId == applicationId, ct)
            ?? throw new InvalidOperationException("الطلب غير موجود.");

        if (application.Stage == ApplicationStages.Cancelled)
            return application;

        if (application.Stage is ApplicationStages.Enrolled or ApplicationStages.Withdrawn)
            throw new InvalidOperationException("القيد نشط أو منسحب؛ استخدم شاشة القيود للانسحاب.");

        if (ApplicationStages.IsTerminal(application.Stage))
            throw new InvalidOperationException("الطلب مغلق بالفعل.");

        if (application.Enrollment is { } enrollment && EnrollmentStatuses.OccupiesSeat(enrollment.Status))
        {
            if (enrollment.Invoice is { PaidAmount: > 0 })
                throw new InvalidOperationException("سُجّل سداد على هذا الطلب؛ استخدم الانسحاب بدل الإلغاء.");

            enrollment.Status = EnrollmentStatuses.Cancelled;
            enrollment.WithdrawnAt = DateTime.Now;
            enrollment.WithdrawalReason = reason ?? "إلغاء الطلب قبل السداد.";
            CancelUnpaidInvoice(enrollment);
        }

        application.Stage = ApplicationStages.Cancelled;
        application.SeatHeldUntil = null;
        application.DecisionAt = DateTime.Now;
        application.DecidedBy = by;
        application.DecisionNote = reason;

        await _db.SaveChangesAsync(ct);
        await _audit.LogAsync(by, "Cancel", "Application", application.ApplicationId, null,
            $"Reason: {reason ?? "-"}");

        if (notifyApplicant)
        {
            await NotifyApplicantAsync(application.Student, "ApplicationCancelled",
                $"تم إلغاء طلبك {application.ApplicationNumber}." +
                (string.IsNullOrWhiteSpace(reason) ? string.Empty : $" السبب: {reason}"),
                "Application", application.ApplicationId, ct);
        }

        if (application.BatchId > 0)
        {
            await LoadAndLockBatchAsync(application.BatchId, ct);
            await PromoteWaitlistCoreAsync(application.BatchId, by, ct);
        }

        await transaction.CommitAsync(ct);
        return application;
    }

    /// <summary>Reopens a rejected, expired or cancelled application for a fresh review.</summary>
    public async Task<Application> ReopenAsync(int applicationId, string by, CancellationToken ct = default)
    {
        var application = await LoadApplicationAsync(applicationId, ct)
            ?? throw new InvalidOperationException("الطلب غير موجود.");

        if (application.Stage is not (ApplicationStages.Rejected or ApplicationStages.Expired
            or ApplicationStages.Cancelled))
            throw new InvalidOperationException("يمكن إعادة فتح الطلبات المرفوضة أو المنتهية أو الملغاة فقط.");

        if (application.Batch is { Status: BatchStatuses.Cancelled or BatchStatuses.Completed })
            throw new InvalidOperationException("لا يمكن إعادة فتح طلب في دفعة مغلقة.");

        application.Stage = ApplicationStages.UnderReview;
        application.EnrollmentId = null;
        application.SeatHeldUntil = null;
        application.RejectionReason = null;
        application.DecisionAt = null;
        application.DecidedBy = null;
        application.DecisionNote = null;
        application.WithdrawnAt = null;

        await _db.SaveChangesAsync(ct);
        await _audit.LogAsync(by, "Reopen", "Application", application.ApplicationId, null,
            $"Batch {application.BatchId}");
        return application;
    }

    /// <summary>Withdraws a confirmed or held enrollment, releases the seat and promotes the waitlist.</summary>
    public async Task<Registration> WithdrawAsync(int enrollmentId, string by, string? reason,
        CancellationToken ct = default)
    {
        await using var transaction = await BeginWorkflowTransactionAsync(ct);

        var enrollment = await _db.Registrations
            .Include(r => r.Batch)
            .Include(r => r.Invoice)
            .Include(r => r.Student)
            .Include(r => r.Certificate)
            .FirstOrDefaultAsync(r => r.RegistrationId == enrollmentId, ct)
            ?? throw new InvalidOperationException("القيد غير موجود.");

        if (enrollment.Status is EnrollmentStatuses.Withdrawn or EnrollmentStatuses.Cancelled)
            return enrollment;

        var batchId = enrollment.BatchId;

        // Withdrawing a graduate must invalidate any certificate already issued for them.
        var certificate = enrollment.Certificate;
        if (certificate == null && enrollment.CertificateIssued)
        {
            certificate = await _db.Certificates
                .FirstOrDefaultAsync(c => c.RegistrationId == enrollment.RegistrationId, ct);
        }

        var certificateRevoked = false;
        if (certificate != null &&
            string.Equals(certificate.Status, "Valid", StringComparison.OrdinalIgnoreCase))
        {
            certificate.Status = "Revoked";
            certificate.RevokedAt = DateTime.Now;
            certificate.RevokedReason = string.IsNullOrWhiteSpace(reason)
                ? "أُلغيت الشهادة لانسحاب المتدرب من الدفعة."
                : reason;
            certificateRevoked = true;
        }

        enrollment.Status = EnrollmentStatuses.Withdrawn;
        enrollment.WithdrawnAt = DateTime.Now;
        enrollment.WithdrawalReason = reason;

        var application = await _db.Applications
            .FirstOrDefaultAsync(a => a.EnrollmentId == enrollment.RegistrationId, ct);
        if (application != null)
        {
            application.Stage = ApplicationStages.Withdrawn;
            application.WithdrawnAt = DateTime.Now;
            application.DecisionNote = reason;
        }

        CancelUnpaidInvoice(enrollment);

        await _db.SaveChangesAsync(ct);
        await _audit.LogAsync(by, "Withdraw", "Enrollment", enrollment.RegistrationId, null,
            $"Reason: {reason ?? "-"}");

        if (certificateRevoked && certificate != null)
        {
            await _audit.LogAsync(by, "Revoke", "Certificate", certificate.CertificateId, "Valid",
                $"Reason: {certificate.RevokedReason}; Enrollment: {enrollment.RegistrationId}");
        }

        if (batchId.HasValue)
        {
            await LoadAndLockBatchAsync(batchId.Value, ct);
            await PromoteWaitlistCoreAsync(batchId.Value, by, ct);
        }

        await transaction.CommitAsync(ct);
        return enrollment;
    }

    /// <summary>Moves an enrollment to another batch of the same course, keeping its invoice and fees.</summary>
    public async Task<Registration> TransferAsync(int enrollmentId, int targetBatchId, string by,
        CancellationToken ct = default)
    {
        await using var transaction = await BeginWorkflowTransactionAsync(ct);

        var enrollment = await _db.Registrations
            .Include(r => r.Batch)
            .Include(r => r.Student)
            .FirstOrDefaultAsync(r => r.RegistrationId == enrollmentId, ct)
            ?? throw new InvalidOperationException("القيد غير موجود.");

        if (!EnrollmentStatuses.OccupiesSeat(enrollment.Status))
            throw new InvalidOperationException("لا يمكن نقل قيد منسحب أو مكتمل أو ملغى.");

        var target = await LoadAndLockBatchAsync(targetBatchId, ct)
            ?? throw new InvalidOperationException("الدفعة الهدف غير موجودة.");

        if (target.CourseId != enrollment.CourseId)
            throw new InvalidOperationException("لا يمكن النقل بين دورتين مختلفتين.");

        if (target.Status is BatchStatuses.Cancelled or BatchStatuses.Completed or BatchStatuses.Draft)
            throw new InvalidOperationException("الدفعة الهدف لا تستقبل قيوداً.");

        if (target.BatchId == enrollment.BatchId)
            return enrollment;

        if (!await _capacity.HasCapacityAsync(target.BatchId, ct))
            throw new InvalidOperationException("الدفعة الهدف مكتملة العدد.");

        var previousBatchId = enrollment.BatchId;
        var previousCode = enrollment.Batch?.BatchCode;
        enrollment.BatchId = target.BatchId;
        enrollment.Batch = target;

        var application = await _db.Applications
            .FirstOrDefaultAsync(a => a.EnrollmentId == enrollment.RegistrationId, ct);
        if (application != null)
        {
            application.BatchId = target.BatchId;
            application.SeatHeldUntil = null;
        }

        await _db.SaveChangesAsync(ct);
        await _audit.LogAsync(by, "Transfer", "Enrollment", enrollment.RegistrationId,
            $"Batch {previousCode ?? previousBatchId?.ToString() ?? "-"}",
            $"Batch {target.BatchCode}");

        if (enrollment.Student is { } student)
        {
            await NotifyApplicantAsync(student, "EnrollmentTransferred",
                $"تم نقلك من الدفعة {previousCode ?? "-"} إلى الدفعة {target.BatchCode}.",
                "Enrollment", enrollment.RegistrationId, ct);
        }

        if (previousBatchId.HasValue)
            await PromoteWaitlistCoreAsync(previousBatchId.Value, by, ct);

        await transaction.CommitAsync(ct);
        return enrollment;
    }

    /// <summary>Closes a batch: its active enrollments become complete and stay eligible for certificates.</summary>
    public async Task<int> CompleteBatchAsync(int batchId, string by, CancellationToken ct = default)
    {
        await using var transaction = await BeginWorkflowTransactionAsync(ct);

        var batch = await LoadAndLockBatchAsync(batchId, ct)
            ?? throw new InvalidOperationException("الدفعة غير موجودة.");

        if (batch.Status == BatchStatuses.Completed)
            return 0;

        if (batch.Status != BatchStatuses.InProgress)
            throw new InvalidOperationException("لا يمكن إغلاق الدفعة إلا بعد أن تصبح «جارية».");

        var readiness = await GetCloseReadinessCoreAsync(batchId, ct);
        if (readiness.BlockingIssues.Count > 0)
            throw new InvalidOperationException(string.Join(" ", readiness.BlockingIssues));

        var wasAccepting = batch.IsAcceptingApplications;
        batch.Status = BatchStatuses.Completed;
        batch.RegistrationOpenDuringStudy = false;
        batch.CompletedAt = DateTime.Now;
        batch.CompletedBy = by;
        await _db.SaveChangesAsync(ct);

        await _audit.LogAsync(by, "Complete", "Batch", batchId, null,
            $"Completed={readiness.CompletedCount}; Debtors={readiness.DebtorCount}; Outstanding={readiness.OutstandingBalance:0.##}");
        await transaction.CommitAsync(ct);
        if (wasAccepting) await EvictPublicRegistrationAfterCommitAsync();
        return readiness.CompletedCount;
    }

    public async Task<bool> ReopenCompletedBatchAsync(int batchId, ClaimsPrincipal actor, string? reason,
        CancellationToken ct = default)
    {
        if (!actor.HasPermission(AdminPermissions.ReopenBatch)) throw new UnauthorizedAccessException();
        reason = reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length > 500)
            throw new InvalidOperationException("اكتب سبب إعادة فتح الدفعة (حتى 500 حرف).");

        await using var transaction = await BeginWorkflowTransactionAsync(ct);
        var batch = await LoadAndLockBatchAsync(batchId, ct);
        if (batch is null) return false;
        if (!actor.CanAccessCourse(batch.CourseId)) throw new UnauthorizedAccessException();
        if (batch.Status != BatchStatuses.Completed)
            throw new InvalidOperationException("هذا الإجراء متاح للدفعات المنتهية فقط.");
        if (batch.Course is null || batch.Course.IsDeleted)
            throw new InvalidOperationException("لا يمكن إعادة فتح دفعة لدورة محذوفة.");

        var previous = $"{BatchStatuses.Completed}; ClosedAt={batch.CompletedAt:O}; ClosedBy={batch.CompletedBy}";
        batch.Status = BatchStatuses.InProgress;
        batch.RegistrationOpenDuringStudy = false;
        batch.CompletedAt = null;
        batch.CompletedBy = null;
        await _audit.LogAsync(actor.Identity?.Name ?? "admin", "Reopen", "Batch", batchId, previous,
            $"{BatchStatuses.InProgress}; Registration=Closed; Reason={reason}");
        await transaction.CommitAsync(ct);
        return true;
    }

    public async Task<bool> SetRegistrationDuringStudyAsync(int batchId, bool open, ClaimsPrincipal actor,
        CancellationToken ct = default)
    {
        if (!actor.HasPermission(AdminPermissions.ManageBatchRegistrationDuringStudy)) throw new UnauthorizedAccessException();
        await using var transaction = await BeginWorkflowTransactionAsync(ct);
        var batch = await LoadAndLockBatchAsync(batchId, ct);
        if (batch is null) return false;
        if (!actor.CanAccessCourse(batch.CourseId)) throw new UnauthorizedAccessException();
        if (batch.Status != BatchStatuses.InProgress)
            throw new InvalidOperationException("هذا الإجراء متاح أثناء الدراسة فقط.");
        if (batch.RegistrationOpenDuringStudy == open) return true;
        if (open && (batch.Course is null || !batch.Course.IsPubliclyVisible))
            throw new InvalidOperationException("انشر الدورة أولاً قبل فتح التسجيل.");
        if (open && (!batch.StartDate.HasValue || !batch.EndDate.HasValue))
            throw new InvalidOperationException("أدخل تاريخ بداية ونهاية الدفعة قبل فتح التسجيل.");

        batch.RegistrationOpenDuringStudy = open;
        await _audit.LogAsync(actor.Identity?.Name ?? "admin", "RegistrationWindow", "Batch", batchId,
            open ? "Closed" : "Open", open ? "Open" : "Closed");
        await transaction.CommitAsync(ct);
        await EvictPublicRegistrationAfterCommitAsync();
        return true;
    }

    // The normal save interceptor also evicts before an explicit transaction commits. Evict again
    // after commit so a catalog read during the transaction cannot leave the prior window cached.
    private async Task EvictPublicRegistrationAfterCommitAsync()
    {
        try
        {
            await _publicCache.EvictByTagAsync("public-courses", CancellationToken.None);
            await _publicCache.EvictByTagAsync("public-home", CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not refresh the public course cache after a batch window update.");
        }
    }

    /// <summary>Marks one accepted enrollment as completed; batch close no longer does this implicitly.</summary>
    public async Task CompleteEnrollmentAsync(int enrollmentId, string by, string? note = null,
        CancellationToken ct = default)
    {
        var enrollment = await _db.Registrations
            .Include(r => r.Batch)
            .FirstOrDefaultAsync(r => r.RegistrationId == enrollmentId, ct)
            ?? throw new InvalidOperationException("القيد غير موجود.");

        if (enrollment.Status == EnrollmentStatuses.Completed)
            return;

        if (enrollment.Status != EnrollmentStatuses.Accepted)
            throw new InvalidOperationException("لا يمكن إكمال إلا قيد مقبول.");

        if (enrollment.Batch is null || enrollment.Batch.Status != BatchStatuses.InProgress)
            throw new InvalidOperationException("لا يمكن إكمال القيد إلا داخل دفعة جارية.");

        enrollment.Status = EnrollmentStatuses.Completed;
        enrollment.CompletedAt = DateTime.Now;
        enrollment.CompletedBy = by;
        enrollment.CompletionNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        await _db.SaveChangesAsync(ct);
        await _audit.LogAsync(by, "Complete", "Enrollment", enrollmentId, null,
            $"Batch {enrollment.BatchId}; Note: {enrollment.CompletionNote ?? "-"}");
    }

    /// <summary>Preflight shown on the batch page before the administrator closes it.</summary>
    public Task<BatchCloseReadiness> GetCloseReadinessAsync(int batchId, CancellationToken ct = default)
        => GetCloseReadinessCoreAsync(batchId, ct);

    private async Task<BatchCloseReadiness> GetCloseReadinessCoreAsync(int batchId, CancellationToken ct)
    {
        var batch = await _db.CourseBatches.AsNoTracking()
            .FirstOrDefaultAsync(b => b.BatchId == batchId, ct)
            ?? throw new InvalidOperationException("الدفعة غير موجودة.");

        var counts = await _db.Registrations.AsNoTracking()
            .Where(r => r.BatchId == batchId)
            .GroupBy(r => r.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToListAsync(ct);

        int Count(string status) => counts.FirstOrDefault(c => c.Status == status)?.Count ?? 0;

        var openApplications = await _db.Applications.AsNoTracking().CountAsync(a =>
            a.BatchId == batchId &&
            (a.Stage == ApplicationStages.UnderReview ||
             a.Stage == ApplicationStages.Waitlisted ||
             a.Stage == ApplicationStages.Approved ||
             a.Stage == ApplicationStages.CorrectionRequested), ct);

        var pendingRefunds = await _db.Refunds.AsNoTracking().CountAsync(r =>
            r.RegistrationId != 0 &&
            _db.Registrations.Any(reg => reg.RegistrationId == r.RegistrationId &&
                                         reg.BatchId == batchId) &&
            r.Status == RefundStatus.PendingApproval, ct);

        var invoices = await _db.Invoices.AsNoTracking()
            .Where(i => i.Registration != null && i.Registration.BatchId == batchId &&
                        i.Status != "Cancelled")
            .Select(i => new { i.TotalAmount, i.PaidAmount })
            .ToListAsync(ct);
        var outstanding = invoices.Sum(i => Math.Max(0, i.TotalAmount - i.PaidAmount));
        var debtors = invoices.Count(i => i.TotalAmount - i.PaidAmount > 0);

        var issues = new List<string>();
        var pendingPayment = Count(EnrollmentStatuses.PendingPayment);
        var suspended = Count(EnrollmentStatuses.Suspended);
        var accepted = Count(EnrollmentStatuses.Accepted);

        if (pendingPayment > 0)
            issues.Add($"توجد {pendingPayment} قيود بانتظار الدفع. سوّها أو ألغها قبل إغلاق الدفعة.");
        if (suspended > 0)
            issues.Add($"توجد {suspended} قيود موقوفة. احسم حالتها قبل إغلاق الدفعة.");
        if (accepted > 0)
            issues.Add($"توجد {accepted} قيود مقبولة لم تُكمل. سجّل إكمالها أو انسحابها أولاً.");
        if (openApplications > 0)
            issues.Add($"توجد {openApplications} طلبات مفتوحة. أنهِ مراجعتها قبل إغلاق الدفعة.");
        if (pendingRefunds > 0)
            issues.Add($"توجد {pendingRefunds} طلبات استرداد معلّقة. اعتمدها أو ألغها قبل الإغلاق.");
        if (!batch.StartDate.HasValue || !batch.EndDate.HasValue)
            issues.Add("أدخل تاريخ بداية ونهاية الدفعة قبل إغلاقها.");

        var warnings = new List<string>();
        if (batch.EndDate.HasValue && batch.EndDate.Value.Date > DateTime.Today)
            warnings.Add("تاريخ نهاية الدفعة لم يحن بعد؛ الإغلاق المبكر سيُسجّل في التدقيق.");
        if (debtors > 0)
            warnings.Add($"توجد مديونية على {debtors} متدربين بإجمالي {outstanding:0.##}. ستُحجب شهاداتهم حتى السداد أو موافقة استثنائية.");

        return new BatchCloseReadiness(
            accepted, pendingPayment, suspended, Count(EnrollmentStatuses.Completed),
            openApplications, pendingRefunds, debtors, outstanding,
            issues, warnings);
    }


    /// <summary>Cancels a batch that has no live enrollments or open applications.</summary>
    public async Task CancelBatchAsync(int batchId, string by, CancellationToken ct = default)
    {
        await using var transaction = await BeginWorkflowTransactionAsync(ct);

        var batch = await LoadAndLockBatchAsync(batchId, ct)
            ?? throw new InvalidOperationException("الدفعة غير موجودة.");

        if (batch.Status == BatchStatuses.Cancelled)
            return;

        if (batch.Status == BatchStatuses.Completed)
            throw new InvalidOperationException("لا يمكن إلغاء دفعة مكتملة.");

        var activeEnrollments = await _db.Registrations.CountAsync(r =>
            r.BatchId == batchId && EnrollmentStatuses.OccupiesSeat(r.Status), ct);
        if (activeEnrollments > 0)
            throw new InvalidOperationException(
                $"توجد {activeEnrollments} قيود نشطة. انسحبت أو نُقلت قبل إلغاء الدفعة.");

        var openApplications = await _db.Applications.CountAsync(a =>
            a.BatchId == batchId &&
            (a.Stage == ApplicationStages.UnderReview ||
             a.Stage == ApplicationStages.Waitlisted ||
             a.Stage == ApplicationStages.Approved ||
             a.Stage == ApplicationStages.CorrectionRequested), ct);
        if (openApplications > 0)
            throw new InvalidOperationException(
                $"توجد {openApplications} طلبات مفتوحة. أنهِ مراجعتها قبل إلغاء الدفعة.");

        var wasAccepting = batch.IsAcceptingApplications;
        batch.Status = BatchStatuses.Cancelled;
        batch.RegistrationOpenDuringStudy = false;
        await _db.SaveChangesAsync(ct);

        await _audit.LogAsync(by, "Cancel", "Batch", batchId, null, "Batch cancelled");
        await transaction.CommitAsync(ct);
        if (wasAccepting) await EvictPublicRegistrationAfterCommitAsync();
    }

    /// <summary>Manually promotes as many waitlisted applicants as the batch has free seats.</summary>
    public async Task<int> PromoteWaitlistAsync(int batchId, string by, CancellationToken ct = default)
    {
        await using var transaction = await BeginWorkflowTransactionAsync(ct);

        var batch = await LoadAndLockBatchAsync(batchId, ct)
            ?? throw new InvalidOperationException("الدفعة غير موجودة.");

        if (batch.Status is BatchStatuses.Cancelled or BatchStatuses.Completed or BatchStatuses.Draft)
            throw new InvalidOperationException("لا يمكن ترقية قائمة الانتظار في هذه الدفعة.");

        var promoted = await PromoteWaitlistCoreAsync(batchId, by, ct);
        if (promoted > 0)
            await _audit.LogAsync(by, "PromoteWaitlist", "Batch", batchId, null,
                $"Promoted {promoted} application(s)");

        await transaction.CommitAsync(ct);
        return promoted;
    }

    /// <summary>
    /// Whether the invoice's paid amount plus its exemption satisfies the batch's activation policy.
    /// A partial exemption counts as payment here only: it never reduces the invoice debt and never
    /// unlocks the certificate.
    /// </summary>
    internal static bool IsActivationSatisfied(Invoice invoice, string? policy)
    {
        if (invoice.TotalAmount <= 0) return true;

        var originalAmount = invoice.OriginalAmount;
        if (originalAmount <= 0) return false;

        var covered = invoice.PaidAmount + invoice.ExemptionAmount;
        return policy == PaymentPolicies.FullPayment
            ? covered >= originalAmount
            : covered > 0;
    }

    /// <summary>
    /// Called after a payment is recorded. Activates a held enrollment as soon as the batch's payment
    /// policy is satisfied, which clears the hold and confirms the seat.
    /// </summary>
    public async Task<bool> TryActivateForInvoiceAsync(int invoiceId, CancellationToken ct = default)
    {
        var invoice = await _db.Invoices
            .Include(i => i.Registration)!.ThenInclude(r => r!.Batch)
            .Include(i => i.Registration)!.ThenInclude(r => r!.Course)
            .Include(i => i.Registration)!.ThenInclude(r => r!.Student)
            .FirstOrDefaultAsync(i => i.InvoiceId == invoiceId, ct);

        var enrollment = invoice?.Registration;
        if (enrollment == null || enrollment.Status != EnrollmentStatuses.PendingPayment)
            return false;

        var policy = enrollment.Batch?.PaymentPolicy ?? PaymentPolicies.AnyPayment;
        if (!IsActivationSatisfied(invoice!, policy)) return false;

        enrollment.Status = EnrollmentStatuses.Accepted;
        enrollment.AcceptedDate = DateTime.Now;
        enrollment.ProcessedBy ??= invoice!.PaidAmount > 0
            ? "payment"
            : invoice.ExemptionAmount > 0 ? "auto-exempt" : "auto-free";

        var application = await _db.Applications
            .FirstOrDefaultAsync(a => a.EnrollmentId == enrollment.RegistrationId, ct);
        if (application != null)
        {
            application.Stage = ApplicationStages.Enrolled;
            application.SeatHeldUntil = null;
            if (application.DecisionAt == null) application.DecisionAt = DateTime.Now;
        }

        await _db.SaveChangesAsync(ct);
        await _audit.LogAsync("payment", "Activate", "Enrollment", enrollment.RegistrationId, null,
            $"Invoice {invoice!.InvoiceNumber}; paid {invoice.PaidAmount}; exempt {invoice.ExemptionAmount}");

        await NotifyEnrollmentActivatedAsync(enrollment.Student, enrollment, invoice,
            enrollment.Course?.CourseNameArabic ?? enrollment.Course?.CourseName,
            "Enrollment", enrollment.RegistrationId, ct);

        return true;
    }

    /// <summary>Expires approvals whose hold lapsed without payment and promotes the waitlist.</summary>
    public async Task<int> ExpireOverdueHoldsAsync(DateTime now, CancellationToken ct = default)
    {
        await using var transaction = await BeginWorkflowTransactionAsync(ct);

        var overdue = await _db.Applications
            .Include(a => a.Enrollment)!.ThenInclude(r => r!.Invoice)
            .Include(a => a.Enrollment)!.ThenInclude(r => r!.Batch)
            .Include(a => a.Enrollment)!.ThenInclude(r => r!.Course)
            .Include(a => a.Enrollment)!.ThenInclude(r => r!.Student)
            .Where(a => a.Stage == ApplicationStages.Approved &&
                        a.SeatHeldUntil != null &&
                        a.SeatHeldUntil < now)
            .ToListAsync(ct);

        if (overdue.Count == 0) return 0;

        var touchedBatches = new HashSet<int>();

        foreach (var application in overdue)
        {
            var enrollment = application.Enrollment;
            if (enrollment == null)
            {
                application.Stage = ApplicationStages.Expired;
                application.DecisionNote = "انتهت مهلة السداد.";
                continue;
            }

            if (enrollment.Status != EnrollmentStatuses.PendingPayment)
                continue;

            if (enrollment.Invoice is { } invoice &&
                IsActivationSatisfied(invoice, enrollment.Batch?.PaymentPolicy))
            {
                enrollment.Status = EnrollmentStatuses.Accepted;
                enrollment.AcceptedDate = now;
                enrollment.ProcessedBy ??= invoice.ExemptionAmount > 0 && invoice.TotalAmount > 0
                    ? "auto-exempt"
                    : "auto-free";

                application.Stage = ApplicationStages.Enrolled;
                application.SeatHeldUntil = null;

                await _audit.LogAsync("system", "Activate", "Application", application.ApplicationId, null,
                    invoice.TotalAmount <= 0
                        ? "Zero-total hold auto-confirmed"
                        : "Exemption-covered hold auto-confirmed");

                await NotifyEnrollmentActivatedAsync(enrollment.Student, enrollment, invoice,
                    enrollment.Course?.CourseNameArabic ?? enrollment.Course?.CourseName,
                    "Enrollment", enrollment.RegistrationId, ct);
                continue;
            }

            enrollment.Status = EnrollmentStatuses.Cancelled;
            enrollment.WithdrawnAt = now;
            enrollment.WithdrawalReason = "انتهت مهلة حجز المقعد دون سداد.";

            application.Stage = ApplicationStages.Expired;
            application.DecisionNote = "انتهت مهلة السداد وأُفرج عن المقعد.";

            CancelUnpaidInvoice(enrollment);
            touchedBatches.Add(application.BatchId);

            await _audit.LogAsync("system", "Expire", "Application", application.ApplicationId, null,
                "Seat hold elapsed");
        }

        await _db.SaveChangesAsync(ct);

        var promoted = 0;
        foreach (var batchId in touchedBatches.OrderBy(id => id))
        {
            await LoadAndLockBatchAsync(batchId, ct);
            promoted += await PromoteWaitlistCoreAsync(batchId, "system", ct);
        }

        await transaction.CommitAsync(ct);
        return promoted;
    }

    private async Task ApproveCoreAsync(Application application, string by, CancellationToken ct, bool notifyApplicant = true)
    {
        if (application.IsIdentityUnresolved || application.StudentId is null)
            throw new InvalidOperationException("لا يمكن قبول طلب هويته غير محلولة؛ اربط الطلب بطالب أو أنشئ طالباً أولاً.");

        if (application.Stage is ApplicationStages.Enrolled or ApplicationStages.Approved)
            return;

        if (application.Stage is not (ApplicationStages.UnderReview
            or ApplicationStages.Waitlisted or ApplicationStages.CorrectionRequested))
            throw new InvalidOperationException("لا يمكن قبول الطلب في مرحلته الحالية.");

        if (!await _capacity.HasCapacityAsync(application.BatchId, ct))
        {
            application.Stage = ApplicationStages.Waitlisted;
            application.WaitlistedAt ??= DateTime.Now;
            await _db.SaveChangesAsync(ct);
            return;
        }

        if (application.Student == null && application.StudentId is int studentId)
            application.Student = await _db.Students.FindAsync(new object?[] { studentId }, ct);

        var batch = application.Batch ?? await _db.CourseBatches
            .Include(b => b.Course)
            .Include(b => b.Fees)
            .FirstAsync(b => b.BatchId == application.BatchId, ct);

        var student = application.Student!;
        var now = DateTime.Now;

        var enrollment = new Registration
        {
            RequestNumber = await NextEnrollmentNumberAsync(ct),
            FullName = student.FullName,
            FullNameArabic = student.FullNameArabic ?? student.FullName,
            FullNameEnglish = student.FullNameEnglish,
            Gender = student.Gender,
            Phone = student.Phone,
            Email = student.Email,
            UniversityId = student.UniversityId,
            CollegeId = student.CollegeId,
            AcademicSpecializationId = student.AcademicSpecializationId,
            AcademicLevel = student.AcademicLevel,
            UniversityNameSnapshot = student.UniversityNameSnapshot,
            CollegeNameSnapshot = student.CollegeNameSnapshot,
            SpecializationNameSnapshot = student.SpecializationNameSnapshot,
            CourseId = batch.CourseId,
            Course = batch.Course,
            StudentId = student.StudentId,
            Student = student,
            BatchId = batch.BatchId,
            Batch = batch,
            Status = EnrollmentStatuses.PendingPayment,
            RegistrationDate = now
        };

        foreach (var fee in application.Fees)
        {
            enrollment.Fees.Add(new RegistrationFee
            {
                CourseFeeId = fee.CourseFeeId,
                Name = fee.Name,
                FeeType = fee.FeeType,
                Description = fee.Description,
                Amount = fee.Amount,
                IsOptional = fee.IsOptional,
                IsSelected = fee.IsSelected,
                CreatedAt = now
            });
        }

        _db.Registrations.Add(enrollment);
        await _db.SaveChangesAsync(ct);

        var invoice = await _invoices.EnsureForAcceptedAsync(enrollment, by);
        await _db.SaveChangesAsync(ct);

        var activated = IsActivationSatisfied(invoice, batch.PaymentPolicy);

        application.Stage = activated ? ApplicationStages.Enrolled : ApplicationStages.Approved;
        application.EnrollmentId = enrollment.RegistrationId;
        application.DecisionAt = now;
        application.DecidedBy = by;
        application.SeatHeldUntil = activated ? null : now.AddHours(Math.Max(1, batch.SeatHoldHours));

        if (activated)
        {
            enrollment.Status = EnrollmentStatuses.Accepted;
            enrollment.AcceptedDate = now;
            enrollment.ProcessedBy ??= invoice.ExemptionAmount > 0 && invoice.TotalAmount > 0
                ? "auto-exempt"
                : "auto-free";
        }

        await _db.SaveChangesAsync(ct);

        await _audit.LogAsync(by, "Approve", "Application", application.ApplicationId, null,
            activated
                ? $"Enrollment {enrollment.RegistrationId}; invoice {invoice.InvoiceNumber}; " +
                  (invoice.TotalAmount <= 0 ? "zero total auto-confirmed" : "exemption-covered auto-confirmed")
                : $"Enrollment {enrollment.RegistrationId}; invoice {invoice.InvoiceNumber}; " +
                  $"hold until {application.SeatHeldUntil:yyyy-MM-dd HH:mm}");

        if (!notifyApplicant) return;

        if (activated)
        {
            await NotifyEnrollmentActivatedAsync(student, enrollment, invoice,
                enrollment.Course?.CourseNameArabic ?? enrollment.Course?.CourseName ?? batch.BatchCode,
                "Enrollment", enrollment.RegistrationId, ct);
        }
        else
        {
            await NotifyApplicantAsync(student, "ApplicationApproved",
                $"تم قبولك مبدئياً في دفعة {batch.BatchCode}. " +
                $"مقعدك محجوز حتى {application.SeatHeldUntil:yyyy-MM-dd HH:mm}. " +
                $"فاتورتك {invoice.InvoiceNumber} بمبلغ {invoice.TotalAmount:0.##}.",
                "Application", application.ApplicationId, ct);
        }
    }

    private async Task NotifyApplicantAsync(Student? student, string type, string message,
        string entityType, int entityId, CancellationToken ct)
    {
        var query = _db.Applications.Include(a => a.Student);
        var app = entityType == "Application"
            ? await query.FirstOrDefaultAsync(a => a.ApplicationId == entityId, ct)
            : await query.FirstOrDefaultAsync(a => a.EnrollmentId == entityId, ct);
        var existingStudentFlow = _messagingPolicy.ShouldSendAutomaticNotifications(student);
        if (app is null)
        {
            // Existing standalone enrollment flows have no application where staff could review it.
            if (existingStudentFlow)
                await _notifications.SendAsync(student!.FullName, student.Phone, student.Email, type, message,
                    "WhatsApp", entityType, entityId, studentId: student.StudentId, ct: ct);
            return;
        }

        var phone = ApplicationWhatsAppReviewService.PhoneFor(app);
        var exactExistingDestination = existingStudentFlow && phone is not null &&
            phone == PhoneNumbers.Normalize(student?.Phone) &&
            await _messagingPolicy.IsVerifiedAsync(app.ApplicationId, app.Student, "WhatsApp", phone, ct);
        if (existingStudentFlow)
            await _notifications.SendAsync(student!.FullName, student.Phone, student.Email, type, message,
                "WhatsApp", entityType, entityId, studentId: student.StudentId, ct: ct,
                suppressExternalWhatsApp: !exactExistingDestination);
        if (!exactExistingDestination)
            await _whatsAppReviews.QueueEventAsync(app, type, message, entityType, entityId, ct);
    }

    /// <summary>One activation message whose wording is chosen from the invoice's fee/exemption shape.</summary>
    private Task NotifyEnrollmentActivatedAsync(Student? student, Registration enrollment, Invoice? invoice,
        string? courseName, string entityType, int entityId, CancellationToken ct)
    {
        var name = string.IsNullOrWhiteSpace(courseName) ? "الدورة" : courseName;
        var message = invoice switch
        {
            { TotalAmount: <= 0, ExemptionAmount: > 0 } =>
                $"تم تأكيد تسجيلك في دورة «{name}» — تم إعفاؤك من الرسوم، ولا مستحقات عليك.",
            { TotalAmount: <= 0 } =>
                $"تم تأكيد تسجيلك في دورة «{name}» — الدورة مجانية، ولا مستحقات عليك.",
            { TotalAmount: > 0, ExemptionAmount: > 0 } =>
                $"تم تأكيد تسجيلك في دورة «{name}» — بعد إعفاء {invoice!.ExemptionAmount:N0}، المتبقي عليك {invoice.RemainingAmount:N0}.",
            _ =>
                $"تم تأكيد تسجيلك في دفعة {enrollment.Batch?.BatchCode ?? string.Empty}. " +
                "يمكنك الآن متابعة دوراتك وفواتيرك من بوابة الطالب."
        };

        return NotifyApplicantAsync(student, "EnrollmentActivated", message, entityType, entityId, ct);
    }

    /// <summary>Promotes the oldest waitlisted applications while seats remain.</summary>
    private async Task<int> PromoteWaitlistCoreAsync(int batchId, string by, CancellationToken ct)
    {
        var promoted = 0;

        while (promoted < 25 && await _capacity.HasCapacityAsync(batchId, ct))
        {
            var next = await _db.Applications
                .Where(a => a.BatchId == batchId && a.Stage == ApplicationStages.Waitlisted &&
                            a.StudentId != null &&
                            a.IdentityStatus != ApplicationIdentityStatuses.Unresolved)
                .OrderBy(a => a.WaitlistedAt ?? a.SubmittedAt)
                .ThenBy(a => a.ApplicationId)
                .FirstOrDefaultAsync(ct);

            if (next == null) break;

            await ApproveCoreAsync(next, by, ct);
            if (next.Stage != ApplicationStages.Approved) break;
            promoted++;
        }

        return promoted;
    }

    private static void CancelUnpaidInvoice(Registration enrollment)
    {
        var invoice = enrollment.Invoice;
        if (invoice == null) return;
        if (invoice.Status == "Cancelled") return;
        if (invoice.PaidAmount > 0) return;

        invoice.Status = "Cancelled";
        invoice.CancelledAt = DateTime.Now;
        invoice.CancelledBy = "system";
    }

    /// <summary>
    /// Seat decisions must observe rows committed while waiting for the batch row lock.
    /// REPEATABLE READ pins the snapshot at the first plain SELECT (which happens before the lock
    /// in approval), so concurrent approvals oversold a batch and reused REG- numbers. READ
    /// COMMITTED refreshes every read after the lock is acquired.
    /// </summary>
    private Task<IDbContextTransaction> BeginWorkflowTransactionAsync(CancellationToken ct) =>
        _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

    private Task<Application?> LoadApplicationAsync(int applicationId, CancellationToken ct) =>
        _db.Applications
            .Include(a => a.Student)
            .Include(a => a.Fees)
            .Include(a => a.Batch)!.ThenInclude(b => b!.Course)
            .Include(a => a.Batch)!.ThenInclude(b => b!.Fees)
            .FirstOrDefaultAsync(a => a.ApplicationId == applicationId, ct);

    /// <summary>Locks the batch row for the duration of the transaction and loads it with its course.</summary>
    private async Task<CourseBatch?> LoadAndLockBatchAsync(int batchId, CancellationToken ct)
    {
        await BatchWorkflowLock.AcquireAsync(_db, batchId, ct);

        return await _db.CourseBatches
            .Include(b => b.Course)
            .Include(b => b.Fees)
            .FirstOrDefaultAsync(b => b.BatchId == batchId, ct);
    }

    private Task<string> NextApplicationNumberAsync(CancellationToken ct) =>
        _numbers.NextApplicationNumberAsync(ct);

    private Task<string> NextEnrollmentNumberAsync(CancellationToken ct) =>
        _numbers.NextEnrollmentNumberAsync(ct);
}
