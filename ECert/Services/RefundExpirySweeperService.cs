using ECert.Data;
using ECert.Models;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

/// <summary>
/// Rejects refund requests that stayed pending for too long. Nothing has moved while a refund is
/// pending, so expiring it only frees the custody reservation and the certificate block.
/// </summary>
public sealed class RefundExpirySweeperService : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan PendingLifetime = TimeSpan.FromDays(7);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<RefundExpirySweeperService> _logger;

    public RefundExpirySweeperService(IServiceScopeFactory scopeFactory,
        ILogger<RefundExpirySweeperService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var expired = await ExpirePendingAsync(scope.ServiceProvider, stoppingToken);
                if (expired > 0)
                    _logger.LogInformation("Expired {Count} pending refund requests.", expired);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Refund expiry sweep failed; will retry in {Interval}.", Interval);
            }

            try
            {
                await Task.Delay(Interval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private static async Task<int> ExpirePendingAsync(IServiceProvider services, CancellationToken ct)
    {
        var db = services.GetRequiredService<ECertDbContext>();
        var ledger = services.GetRequiredService<FinancialLedgerService>();
        var staffTasks = services.GetRequiredService<StaffTaskService>();
        var notifications = services.GetRequiredService<NotificationService>();
        var messagingPolicy = services.GetRequiredService<ApplicationMessagingPolicy>();

        var now = DateTime.Now;
        var cutoff = now - PendingLifetime;
        var pending = await db.Refunds
            .Include(r => r.Invoice)!.ThenInclude(i => i!.Registration)!.ThenInclude(r => r!.Student)
            .Where(r => r.Status == RefundStatus.PendingApproval && r.CreatedAt < cutoff)
            .OrderBy(r => r.RefundId)
            .ToListAsync(ct);

        foreach (var refund in pending)
        {
            refund.Status = RefundStatus.Expired;
            refund.ClosedAt = now;
            refund.ClosedBy = "system";

            ledger.AddAudit("system", FinancialActionTypes.Cancel, refund.Amount,
                referenceType: nameof(Refund), referenceId: refund.RefundId,
                referenceNumber: refund.ReceiptNumber,
                details: "انتهت مهلة اعتماد طلب الاسترداد");

            if (refund.RequestedByUserId is { } requesterId)
            {
                var invoiceNumber = refund.Invoice?.InvoiceNumber ?? refund.InvoiceId.ToString();
                await staffTasks.CreateAsync(requesterId, StaffTaskTypes.RefundExpired,
                    "انتهاء مهلة اعتماد طلب الاسترداد",
                    $"انتهت مهلة اعتماد طلب استرداد بمبلغ {refund.Amount:N2} على الفاتورة {invoiceNumber}، وحُرّر الحجز المرتبط بالعهدة.",
                    nameof(Refund), refund.RefundId, "/Refunds", ContentPriorities.Normal,
                    $"refund-expired:{refund.RefundId}");
            }

            var student = refund.Invoice?.Registration?.Student;
            if (messagingPolicy.ShouldSendAutomaticNotifications(student))
            {
                await notifications.SendAsync(student!.FullName, student.Phone, student.Email,
                    NotificationTypes.RefundIssued,
                    "انتهت مهلة اعتماد طلب استردادك، ولم يُخصم أي مبلغ.",
                    "WhatsApp", nameof(Refund), refund.RefundId, studentId: student.StudentId, ct: ct);
            }
        }

        if (pending.Count > 0) await db.SaveChangesAsync(ct);
        return pending.Count;
    }
}
