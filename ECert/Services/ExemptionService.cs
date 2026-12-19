using System.Data;
using System.Security.Claims;
using ECert.Data;
using ECert.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace ECert.Services;

/// <summary>Outcome of a request/decision operation, with the affected request when successful.</summary>
public sealed record ExemptionActionResult(
    bool Success, string Message, ExemptionRequest? Request = null, bool NoApproverWarning = false);

/// <summary>Cap usage for one batch. <see cref="Available"/> is null when no positive cap is set.</summary>
public sealed record ExemptionCapUsage(
    decimal? Cap, decimal Used, decimal Reserved, string? UpdatedBy, DateTime? UpdatedAt)
{
    public decimal Committed => Used + Reserved;
    public bool IsConfigured => Cap is > 0;
    public decimal? Available => Cap is decimal cap ? cap - Used - Reserved : null;
}

public sealed record ExemptionCapResult(
    bool Success, string Message, bool RequiresSuperAdminConfirmation = false);

/// <summary>
/// The exemption approval workflow. A request reserves part of the batch cap without touching the
/// invoice; approval is the only path that applies the exemption. Every cap check that can be
/// raced is made inside a transaction after a <c>SELECT ... FOR UPDATE</c> on the batch row, so two
/// approvers can never oversubscribe the same ceiling.
/// </summary>
public class ExemptionService
{
    private readonly ECertDbContext _db;
    private readonly RegistrationInvoiceService _invoices;
    private readonly FinancialLedgerService _ledger;
    private readonly AuditLogService _audit;
    private readonly StaffTaskService _staff;
    private readonly EnrollmentWorkflowService _workflow;

    public ExemptionService(ECertDbContext db, RegistrationInvoiceService invoices,
        FinancialLedgerService ledger, AuditLogService audit, StaffTaskService staff,
        EnrollmentWorkflowService workflow)
    {
        _db = db;
        _invoices = invoices;
        _ledger = ledger;
        _audit = audit;
        _staff = staff;
        _workflow = workflow;
    }

    private static int? CurrentUserId(ClaimsPrincipal user) =>
        int.TryParse(user.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : null;

    private static string Actor(ClaimsPrincipal user) => user.Identity?.Name ?? "System";

    public async Task<ExemptionCapUsage> GetUsageAsync(int batchId)
    {
        var approved = await _db.ExemptionRequests
            .Where(r => r.BatchId == batchId && r.Status == ExemptionRequestStatuses.Approved)
            .SumAsync(r => (decimal?)r.Amount) ?? 0m;
        var reserved = await _db.ExemptionRequests
            .Where(r => r.BatchId == batchId && r.Status == ExemptionRequestStatuses.Pending)
            .SumAsync(r => (decimal?)r.Amount) ?? 0m;

        var batch = await _db.CourseBatches.AsNoTracking()
            .Where(b => b.BatchId == batchId)
            .Select(b => new { b.ExemptionCapAmount, b.ExemptionCapUpdatedBy, b.ExemptionCapUpdatedAt })
            .FirstOrDefaultAsync();

        return new ExemptionCapUsage(
            batch?.ExemptionCapAmount is > 0 ? batch.ExemptionCapAmount : null,
            approved, reserved, batch?.ExemptionCapUpdatedBy, batch?.ExemptionCapUpdatedAt);
    }

    public async Task<IReadOnlyDictionary<int, ExemptionCapUsage>> GetUsagesAsync(IEnumerable<int> batchIds)
    {
        var ids = batchIds.Distinct().ToList();
        if (ids.Count == 0) return new Dictionary<int, ExemptionCapUsage>();

        var approved = await _db.ExemptionRequests
            .Where(r => r.BatchId != null && ids.Contains(r.BatchId.Value) &&
                        r.Status == ExemptionRequestStatuses.Approved)
            .GroupBy(r => r.BatchId!.Value)
            .Select(g => new { BatchId = g.Key, Total = g.Sum(r => r.Amount) })
            .ToDictionaryAsync(x => x.BatchId, x => x.Total);

        var reserved = await _db.ExemptionRequests
            .Where(r => r.BatchId != null && ids.Contains(r.BatchId.Value) &&
                        r.Status == ExemptionRequestStatuses.Pending)
            .GroupBy(r => r.BatchId!.Value)
            .Select(g => new { BatchId = g.Key, Total = g.Sum(r => r.Amount) })
            .ToDictionaryAsync(x => x.BatchId, x => x.Total);

        var batches = await _db.CourseBatches.AsNoTracking()
            .Where(b => ids.Contains(b.BatchId))
            .Select(b => new { b.BatchId, b.ExemptionCapAmount, b.ExemptionCapUpdatedBy, b.ExemptionCapUpdatedAt })
            .ToListAsync();

        var result = new Dictionary<int, ExemptionCapUsage>();
        foreach (var batch in batches)
        {
            result[batch.BatchId] = new ExemptionCapUsage(
                batch.ExemptionCapAmount is > 0 ? batch.ExemptionCapAmount : null,
                approved.TryGetValue(batch.BatchId, out var used) ? used : 0m,
                reserved.TryGetValue(batch.BatchId, out var held) ? held : 0m,
                batch.ExemptionCapUpdatedBy, batch.ExemptionCapUpdatedAt);
        }
        return result;
    }

    public Task<ExemptionRequest?> GetPendingForInvoiceAsync(int invoiceId) =>
        _db.ExemptionRequests.AsNoTracking()
            .Include(r => r.Registration)
            .Where(r => r.InvoiceId == invoiceId && r.Status == ExemptionRequestStatuses.Pending)
            .OrderByDescending(r => r.RequestedAt)
            .ThenByDescending(r => r.ExemptionRequestId)
            .FirstOrDefaultAsync();

    public async Task<decimal> GetApprovedTotalForRegistrationAsync(int registrationId) =>
        await _db.ExemptionRequests
            .Where(r => r.RegistrationId == registrationId && r.Status == ExemptionRequestStatuses.Approved)
            .SumAsync(r => (decimal?)r.Amount) ?? 0m;

    /// <summary>Creates a pending request and reserves its amount from the batch cap.</summary>
    public async Task<ExemptionActionResult> RequestAsync(
        ClaimsPrincipal user, int invoiceId, decimal amount, string? reason)
    {
        if (!user.HasPermission(AdminPermissions.RequestExemptions))
            return new ExemptionActionResult(false, "طلب الإعفاء يتطلب صلاحية «طلب إعفاء مالي».");

        amount = Math.Round(amount, 2, MidpointRounding.AwayFromZero);
        reason = reason?.Trim();
        if (amount <= 0)
            return new ExemptionActionResult(false, "مبلغ الإعفاء يجب أن يكون أكبر من صفر.");
        if (string.IsNullOrWhiteSpace(reason))
            return new ExemptionActionResult(false, "سبب الإعفاء مطلوب.");
        if (reason.Length > 500)
            return new ExemptionActionResult(false, "سبب الإعفاء لا يمكن أن يتجاوز 500 حرف.");

        // READ COMMITTED is required: the usage check runs after waiting for the batch row lock,
        // and it must see approvals that committed while this transaction was waiting.
        await using var transaction = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);

        var info = await _db.Invoices.AsNoTracking()
            .Where(i => i.InvoiceId == invoiceId)
            .Select(i => new
            {
                i.InvoiceId,
                i.RegistrationId,
                BatchId = i.Registration!.BatchId,
                CourseId = i.Registration!.CourseId
            })
            .FirstOrDefaultAsync();

        if (info == null)
        {
            await transaction.RollbackAsync();
            return new ExemptionActionResult(false, "الفاتورة غير موجودة.");
        }
        if (!user.CanAccessCourse(info.CourseId))
        {
            await transaction.RollbackAsync();
            return new ExemptionActionResult(false, "هذه الفاتورة خارج نطاق دوراتك.");
        }
        if (info.BatchId is not int batchId)
        {
            await transaction.RollbackAsync();
            return new ExemptionActionResult(false, "لا يمكن طلب إعفاء لقيد غير مرتبط بدفعة.");
        }

        await LockBatchRowAsync(batchId);
        await LockInvoiceRowAsync(invoiceId);

        var invoice = await _db.Invoices
            .Include(i => i.Registration).ThenInclude(r => r!.Batch).ThenInclude(b => b!.Course)
            .FirstOrDefaultAsync(i => i.InvoiceId == invoiceId);
        var registration = invoice?.Registration;
        var batch = registration?.Batch;
        if (invoice == null || registration == null || batch == null)
        {
            await transaction.RollbackAsync();
            return new ExemptionActionResult(false, "تعذّر تحميل بيانات الفاتورة أو الدفعة.");
        }
        if (!user.CanAccessCourse(registration.CourseId))
        {
            await transaction.RollbackAsync();
            return new ExemptionActionResult(false, "هذه الفاتورة خارج نطاق دوراتك.");
        }
        if (batch.BatchId != batchId)
        {
            await transaction.RollbackAsync();
            return new ExemptionActionResult(false, "تغيّرت دفعة القيد أثناء إنشاء الطلب؛ أعد المحاولة.");
        }
        if (registration.Status is not (EnrollmentStatuses.PendingPayment or EnrollmentStatuses.Accepted))
        {
            await transaction.RollbackAsync();
            return new ExemptionActionResult(false, "يمكن طلب الإعفاء للقيود النشطة أو بانتظار الدفع فقط.");
        }
        if (invoice.Status == "Cancelled")
        {
            await transaction.RollbackAsync();
            return new ExemptionActionResult(false, "لا يمكن طلب إعفاء على فاتورة ملغاة.");
        }

        var usage = await GetUsageAsync(batchId);
        if (!usage.IsConfigured)
        {
            await transaction.RollbackAsync();
            return new ExemptionActionResult(false,
                "سقف الإعفاء لهذه الدفعة غير محدد أو صفر. يجب أن يعيّن مسؤول إعفاءات سقفاً موجباً قبل قبول أي طلب.");
        }

        var originalAmount = invoice.OriginalAmount > 0 ? invoice.OriginalAmount : batch.FinalPrice;
        if (originalAmount <= 0)
        {
            await transaction.RollbackAsync();
            return new ExemptionActionResult(false, "لا يمكن طلب إعفاء لفاتورة بلا مبلغ أصلي.");
        }

        var currentExemption = Math.Clamp(registration.ExemptionAmount, 0m, originalAmount);
        var remainingExemptable = originalAmount - currentExemption;
        if (amount > remainingExemptable)
        {
            await transaction.RollbackAsync();
            return new ExemptionActionResult(false,
                $"المبلغ المطلوب يتجاوز المتبقي القابل للإعفاء ({remainingExemptable:N2}).");
        }
        if (invoice.PaidAmount > originalAmount - currentExemption - amount)
        {
            await transaction.RollbackAsync();
            return new ExemptionActionResult(false,
                "لا يمكن طلب هذا الإعفاء لأن المبلغ المدفوع أكبر من المبلغ المستحق بعد الإعفاء.");
        }

        var available = usage.Available ?? 0m;
        if (amount > available)
        {
            await transaction.RollbackAsync();
            return new ExemptionActionResult(false,
                $"المبلغ المطلوب يتجاوز المتاح في سقف الدفعة ({available:N2}).");
        }

        var hasPending = await _db.ExemptionRequests.AnyAsync(r =>
            r.InvoiceId == invoiceId && r.Status == ExemptionRequestStatuses.Pending);
        if (hasPending)
        {
            await transaction.RollbackAsync();
            return new ExemptionActionResult(false, "توجد بالفعل طلب إعفاء معلّق لهذه الفاتورة.");
        }

        var request = new ExemptionRequest
        {
            PublicId = Guid.NewGuid().ToString("N"),
            RegistrationId = registration.RegistrationId,
            InvoiceId = invoice.InvoiceId,
            BatchId = batchId,
            Amount = amount,
            Reason = reason,
            Status = ExemptionRequestStatuses.Pending,
            RequestedBy = Actor(user),
            RequestedByUserId = CurrentUserId(user),
            RequestedAt = DateTime.Now
        };
        _db.ExemptionRequests.Add(request);
        await _db.SaveChangesAsync();

        var outcome = await _staff.NotifyExemptionRequestAsync(request, registration.CourseId,
            registration.FullNameArabic ?? registration.FullName,
            batch.Course?.CourseNameArabic ?? batch.Course?.CourseName ?? invoice.CourseNameArabic ?? invoice.CourseName,
            batch.BatchCode, CurrentUserId(user));

        await _audit.LogAsync(Actor(user), "RequestExemption", "ExemptionRequest", request.ExemptionRequestId,
            null, $"Invoice: {invoice.InvoiceNumber}; Amount: {amount:N2}; Reason: {reason}");

        await transaction.CommitAsync();

        var message = "تم إرسال طلب الإعفاء للاعتماد ولم تتغير الفاتورة بعد.";
        if (outcome.RecipientCount == 0)
            message += " تنبيه: لا يوجد معتمد إعفاءات مؤهل حالياً؛ يلزم تعيين معتمد أو مراجعة الإدارة.";
        else if (outcome.SuperAdminFallback)
            message += " تنبيه: لا يوجد معتمد مؤهل لنطاق الدورة، فأُرسل الطلب إلى مدير النظام.";

        return new ExemptionActionResult(true, message, request, outcome.RecipientCount == 0);
    }

    /// <summary>Approves a pending request and applies it to the invoice inside the batch lock.</summary>
    public async Task<ExemptionActionResult> ApproveAsync(ClaimsPrincipal user, int requestId, string? note)
    {
        if (!user.HasPermission(AdminPermissions.ApproveExemptions))
            return new ExemptionActionResult(false, "اعتماد الإعفاءات يتطلب صلاحية «اعتماد الإعفاءات».");

        note = NormalizeNote(note);

        // See RequestAsync: READ COMMITTED plus the batch lock prevents two approvals from both
        // reading the same "used" total after one of them has already committed.
        await using var transaction = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);

        var info = await _db.ExemptionRequests.AsNoTracking()
            .Where(r => r.ExemptionRequestId == requestId)
            .Select(r => new
            {
                r.ExemptionRequestId,
                BatchId = r.BatchId ?? r.Registration!.BatchId,
                CourseId = r.Registration!.CourseId
            })
            .FirstOrDefaultAsync();
        if (info == null)
        {
            await transaction.RollbackAsync();
            return new ExemptionActionResult(false, "طلب الإعفاء غير موجود.");
        }
        if (!user.CanAccessCourse(info.CourseId))
        {
            await transaction.RollbackAsync();
            return new ExemptionActionResult(false, "طلب الإعفاء خارج نطاق دوراتك.");
        }
        if (info.BatchId is int batchId) await LockBatchRowAsync(batchId);
        await LockRequestRowAsync(requestId);
        if (info.BatchId is null)
        {
            await transaction.RollbackAsync();
            return new ExemptionActionResult(false, "لا يمكن اعتماد إعفاء لقيد بلا دفعة.");
        }

        var request = await _db.ExemptionRequests
            .Include(r => r.Registration).ThenInclude(r => r!.Batch).ThenInclude(b => b!.Course)
            .Include(r => r.Invoice)
            .FirstOrDefaultAsync(r => r.ExemptionRequestId == requestId);
        var registration = request?.Registration;
        var batch = registration?.Batch;
        if (request == null || registration == null || batch == null)
        {
            await transaction.RollbackAsync();
            return new ExemptionActionResult(false, "تعذّر تحميل طلب الإعفاء.");
        }
        if (!user.CanAccessCourse(registration.CourseId))
        {
            await transaction.RollbackAsync();
            return new ExemptionActionResult(false, "طلب الإعفاء خارج نطاق دوراتك.");
        }
        if (request.BatchId is int requestBatchId && requestBatchId != batch.BatchId)
        {
            await transaction.RollbackAsync();
            return new ExemptionActionResult(false,
                "تم نقل القيد إلى دفعة أخرى؛ ألغِ طلب الإعفاء وأعد إنشاءه على الدفعة الجديدة.");
        }
        if (request.Status != ExemptionRequestStatuses.Pending)
        {
            await transaction.RollbackAsync();
            return new ExemptionActionResult(false, "لا يمكن اعتماد طلب ليس بانتظار الاعتماد.");
        }

        var userId = CurrentUserId(user);
        if (request.RequestedByUserId is int requesterId && userId == requesterId)
        {
            await transaction.RollbackAsync();
            return new ExemptionActionResult(false,
                "لا يمكنك اعتماد طلبك بنفسك. يلزم أن يراجعه معتمد آخر (لا يوجد استثناء لمدير النظام حفاظاً على الفصل بين المهام).");
        }

        var usage = await GetUsageAsync(batch.BatchId);
        if (!usage.IsConfigured)
        {
            await transaction.RollbackAsync();
            return new ExemptionActionResult(false,
                "سقف الإعفاء لهذه الدفعة غير محدد أو صفر؛ لا يمكن اعتماد الطلب حتى يُعيَّن سقف موجب.");
        }
        if (usage.Used + request.Amount > usage.Cap)
        {
            await transaction.RollbackAsync();
            return new ExemptionActionResult(false,
                $"لا يمكن الاعتماد: المبلغ يتجاوز سقف الدفعة. المستخدم {usage.Used:N2} والمطلوب {request.Amount:N2} والسقف {usage.Cap:N2}.");
        }

        var invoice = request.Invoice;
        if (invoice == null)
        {
            await transaction.RollbackAsync();
            return new ExemptionActionResult(false, "الفاتورة المرتبطة بالطلب غير موجودة.");
        }
        if (registration.Invoice == null) registration.Invoice = invoice;

        var originalAmount = invoice.OriginalAmount > 0 ? invoice.OriginalAmount : batch.FinalPrice;
        var currentExemption = Math.Clamp(registration.ExemptionAmount, 0m, originalAmount);
        if (currentExemption + request.Amount > originalAmount)
        {
            await transaction.RollbackAsync();
            return new ExemptionActionResult(false,
                "لا يمكن الاعتماد: المبلغ يتجاوز المتبقي القابل للإعفاء في الفاتورة.");
        }
        if (registration.Status is not (EnrollmentStatuses.PendingPayment or EnrollmentStatuses.Accepted))
        {
            await transaction.RollbackAsync();
            return new ExemptionActionResult(false, "لا يمكن اعتماد إعفاء لقيد غير نشط.");
        }
        if (invoice.Status == "Cancelled")
        {
            await transaction.RollbackAsync();
            return new ExemptionActionResult(false, "لا يمكن اعتماد إعفاء على فاتورة ملغاة.");
        }
        var newTotal = originalAmount - currentExemption - request.Amount;
        if (invoice.PaidAmount > newTotal)
        {
            await transaction.RollbackAsync();
            return new ExemptionActionResult(false,
                "لا يمكن اعتماد الإعفاء لأن المبلغ المدفوع أكبر من المبلغ المستحق بعد الإعفاء.");
        }

        var priorReason = registration.ExemptionReason?.Trim();
        var combinedReason = string.IsNullOrWhiteSpace(priorReason)
            ? request.Reason
            : $"{priorReason}؛ {request.Reason}";
        if (combinedReason.Length > 500) combinedReason = combinedReason[..500];

        try
        {
            await _invoices.ApplyExemptionAsync(registration, currentExemption + request.Amount,
                combinedReason, Actor(user));
        }
        catch (InvalidOperationException ex)
        {
            await transaction.RollbackAsync();
            return new ExemptionActionResult(false, ex.Message);
        }

        _ledger.AddAudit(Actor(user), FinancialActionTypes.Exemption, request.Amount,
            referenceType: "ExemptionRequest", referenceId: request.ExemptionRequestId,
            referenceNumber: invoice?.InvoiceNumber,
            details: $"اعتماد إعفاء على القيد {registration.RequestNumber} — الطلب #{request.ExemptionRequestId}");

        request.BatchId = batch.BatchId;
        request.Status = ExemptionRequestStatuses.Approved;
        request.ReviewedBy = Actor(user);
        request.ReviewedByUserId = userId;
        request.ReviewedAt = DateTime.Now;
        request.DecisionNote = note;
        request.AppliedAt = DateTime.Now;

        await _db.SaveChangesAsync();
        await _workflow.TryActivateForInvoiceAsync(invoice!.InvoiceId);
        await _staff.ResolveEntityTasksAsync("ExemptionRequest", request.ExemptionRequestId, userId);
        await _staff.NotifyExemptionDecisionAsync(request, ExemptionRequestStatuses.Approved);

        await _audit.LogAsync(Actor(user), "ApproveExemption", "ExemptionRequest", request.ExemptionRequestId,
            null,
            $"Amount: {request.Amount:N2}; Invoice: {invoice?.InvoiceNumber}; NewTotalExemption: {registration.ExemptionAmount:N2}; Note: {request.DecisionNote ?? "-"}");

        await transaction.CommitAsync();
        return new ExemptionActionResult(true, "تم اعتماد الإعفاء وتحديث الفاتورة.", request);
    }

    /// <summary>Rejects a pending request, releasing its cap reservation without touching the invoice.</summary>
    public async Task<ExemptionActionResult> RejectAsync(ClaimsPrincipal user, int requestId, string? note)
    {
        if (!user.HasPermission(AdminPermissions.ApproveExemptions))
            return new ExemptionActionResult(false, "رفض الإعفاءات يتطلب صلاحية «اعتماد الإعفاءات».");

        note = NormalizeNote(note);

        await using var transaction = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        await LockRequestRowAsync(requestId);

        var request = await _db.ExemptionRequests
            .Include(r => r.Registration)
            .FirstOrDefaultAsync(r => r.ExemptionRequestId == requestId);
        if (request?.Registration == null)
        {
            await transaction.RollbackAsync();
            return new ExemptionActionResult(false, "طلب الإعفاء غير موجود.");
        }
        if (!user.CanAccessCourse(request.Registration.CourseId))
        {
            await transaction.RollbackAsync();
            return new ExemptionActionResult(false, "طلب الإعفاء خارج نطاق دوراتك.");
        }
        if (request.Status != ExemptionRequestStatuses.Pending)
        {
            await transaction.RollbackAsync();
            return new ExemptionActionResult(false, "لا يمكن رفض طلب ليس بانتظار الاعتماد.");
        }

        var userId = CurrentUserId(user);
        if (request.RequestedByUserId is int requesterId && userId == requesterId)
        {
            await transaction.RollbackAsync();
            return new ExemptionActionResult(false,
                "لا يمكنك رفض طلبك بنفسك؛ استخدم إلغاء الطلب بدلاً من ذلك.");
        }

        request.Status = ExemptionRequestStatuses.Rejected;
        request.ReviewedBy = Actor(user);
        request.ReviewedByUserId = userId;
        request.ReviewedAt = DateTime.Now;
        request.DecisionNote = note;

        await _db.SaveChangesAsync();
        await _staff.ResolveEntityTasksAsync("ExemptionRequest", request.ExemptionRequestId, userId);
        await _staff.NotifyExemptionDecisionAsync(request, ExemptionRequestStatuses.Rejected);

        await _audit.LogAsync(Actor(user), "RejectExemption", "ExemptionRequest", request.ExemptionRequestId,
            null, $"Amount: {request.Amount:N2}; Note: {request.DecisionNote ?? "-"}");

        await transaction.CommitAsync();
        return new ExemptionActionResult(true, "تم رفض طلب الإعفاء وتحرير المبلغ المحجوز من السقف.", request);
    }

    /// <summary>Cancels a pending request. Only the requester may withdraw it.</summary>
    public async Task<ExemptionActionResult> CancelAsync(ClaimsPrincipal user, int requestId)
    {
        if (!user.HasPermission(AdminPermissions.RequestExemptions))
            return new ExemptionActionResult(false, "إلغاء الطلب يتطلب صلاحية «طلب إعفاء مالي».");

        var userId = CurrentUserId(user);
        if (userId == null)
            return new ExemptionActionResult(false, "تعذّر تحديد المستخدم الحالي.");

        await using var transaction = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        await LockRequestRowAsync(requestId);

        var request = await _db.ExemptionRequests
            .Include(r => r.Registration)
            .FirstOrDefaultAsync(r => r.ExemptionRequestId == requestId);
        if (request?.Registration == null)
        {
            await transaction.RollbackAsync();
            return new ExemptionActionResult(false, "طلب الإعفاء غير موجود.");
        }
        if (!user.CanAccessCourse(request.Registration.CourseId))
        {
            await transaction.RollbackAsync();
            return new ExemptionActionResult(false, "طلب الإعفاء خارج نطاق دوراتك.");
        }
        if (request.Status != ExemptionRequestStatuses.Pending)
        {
            await transaction.RollbackAsync();
            return new ExemptionActionResult(false, "يمكن إلغاء الطلبات المعلّقة فقط.");
        }
        if (request.RequestedByUserId != userId)
        {
            await transaction.RollbackAsync();
            return new ExemptionActionResult(false, "يمكن لمقدّم الطلب فقط إلغاء طلبه.");
        }

        request.Status = ExemptionRequestStatuses.Cancelled;
        request.ReviewedAt = DateTime.Now;
        request.DecisionNote = "ألغى مقدّم الطلب الطلب.";

        await _db.SaveChangesAsync();
        await _staff.ResolveEntityTasksAsync("ExemptionRequest", request.ExemptionRequestId, userId);
        await _staff.NotifyExemptionDecisionAsync(request, ExemptionRequestStatuses.Cancelled);

        await _audit.LogAsync(Actor(user), "CancelExemption", "ExemptionRequest", request.ExemptionRequestId,
            null, $"Amount: {request.Amount:N2}; Cancelled by requester");

        await transaction.CommitAsync();
        return new ExemptionActionResult(true, "تم إلغاء طلب الإعفاء وتحرير المبلغ المحجوز من السقف.", request);
    }

    /// <summary>
    /// Sets or clears a batch cap. Lowering it below used+reserved is refused unless a SuperAdmin
    /// explicitly confirms, so an existing commitment is never silently stranded.
    /// </summary>
    public async Task<ExemptionCapResult> SetCapAsync(
        ClaimsPrincipal user, int batchId, decimal? newCap, bool confirmBelowUsage)
    {
        if (!user.HasPermission(AdminPermissions.ManageExemptionControl))
            return new ExemptionCapResult(false, "إدارة سقف الإعفاء تتطلب صلاحية «إدارة سقف الإعفاء».");

        if (newCap is < 0)
            return new ExemptionCapResult(false, "سقف الإعفاء لا يمكن أن يكون سالباً.");

        var normalized = newCap is decimal value && value > 0
            ? Math.Round(value, 2, MidpointRounding.AwayFromZero)
            : (decimal?)null;
        if (normalized is > 999_999_999m)
            return new ExemptionCapResult(false, "سقف الإعفاء أكبر من الحد المسموح.");

        await using var transaction = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        await LockBatchRowAsync(batchId);

        var batch = await _db.CourseBatches.FirstOrDefaultAsync(b => b.BatchId == batchId);
        if (batch == null)
        {
            await transaction.RollbackAsync();
            return new ExemptionCapResult(false, "الدفعة غير موجودة.");
        }
        if (!user.CanAccessCourse(batch.CourseId))
        {
            await transaction.RollbackAsync();
            return new ExemptionCapResult(false, "هذه الدفعة خارج نطاق دوراتك.");
        }

        var usage = await GetUsageAsync(batchId);
        var committed = usage.Committed;
        var newValue = normalized ?? 0m;
        if (newValue < committed)
        {
            if (!confirmBelowUsage)
            {
                await transaction.RollbackAsync();
                return new ExemptionCapResult(false,
                    $"السقف الجديد ({newValue:N2}) أقل من المستخدم والمحجوز ({committed:N2}). يتطلب التخفيض تأكيداً صريحاً من مدير النظام.",
                    RequiresSuperAdminConfirmation: true);
            }
            if (!user.IsSuperAdmin())
            {
                await transaction.RollbackAsync();
                return new ExemptionCapResult(false,
                    "خفض السقف إلى أقل من المستخدم والمحجوز يتطلب صلاحية مدير النظام.");
            }
        }

        var oldCap = batch.ExemptionCapAmount;
        batch.ExemptionCapAmount = normalized;
        batch.ExemptionCapUpdatedBy = Actor(user);
        batch.ExemptionCapUpdatedAt = DateTime.Now;

        await _db.SaveChangesAsync();
        await _audit.LogAsync(Actor(user), "UpdateExemptionCap", "CourseBatch", batch.BatchId,
            oldCap?.ToString("N2") ?? "null",
            $"{(normalized?.ToString("N2") ?? "null")}; Used: {usage.Used:N2}; Reserved: {usage.Reserved:N2}");

        await transaction.CommitAsync();
        return new ExemptionCapResult(true,
            normalized is decimal cap
                ? $"تم تعيين سقف الإعفاء للدفعة على {cap:N2}."
                : "تم إلغاء سقف الإعفاء للدفعة؛ لن تُقبل طلبات جديدة حتى يُعيَّن سقف موجب.");
    }

    private static string? NormalizeNote(string? note)
    {
        if (string.IsNullOrWhiteSpace(note)) return null;
        var trimmed = note.Trim();
        return trimmed.Length > 500 ? trimmed[..500] : trimmed;
    }

    private async Task LockBatchRowAsync(int batchId)
    {
        await ExecuteLockAsync("SELECT `BatchId` FROM `CourseBatches` WHERE `BatchId` = @id FOR UPDATE", batchId);
    }

    private async Task LockInvoiceRowAsync(int invoiceId)
    {
        await ExecuteLockAsync("SELECT `InvoiceId` FROM `Invoices` WHERE `InvoiceId` = @id FOR UPDATE", invoiceId);
    }

    private async Task LockRequestRowAsync(int requestId)
    {
        await ExecuteLockAsync("SELECT `ExemptionRequestId` FROM `ExemptionRequests` WHERE `ExemptionRequestId` = @id FOR UPDATE", requestId);
    }

    private async Task ExecuteLockAsync(string sql, int id)
    {
        var connection = _db.Database.GetDbConnection();
        if (connection.State != ConnectionState.Open) await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.Transaction = _db.Database.CurrentTransaction?.GetDbTransaction();
        command.CommandText = sql;
        var parameter = command.CreateParameter();
        parameter.ParameterName = "@id";
        parameter.Value = id;
        command.Parameters.Add(parameter);
        await command.ExecuteScalarAsync();
    }
}
