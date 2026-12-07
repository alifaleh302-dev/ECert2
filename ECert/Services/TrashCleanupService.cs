using ECert.Data;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

/// <summary>
/// Permanently removes applications that have been in the trash longer than the retention window.
/// Enrolled applications are never purged.
/// </summary>
public sealed class TrashCleanupService : BackgroundService
{
    private static readonly TimeSpan Retention = TimeSpan.FromDays(30);
    private static readonly TimeSpan Interval = TimeSpan.FromHours(6);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<TrashCleanupService> _logger;

    public TrashCleanupService(IServiceScopeFactory scopeFactory, ILogger<TrashCleanupService> logger)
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
                var db = scope.ServiceProvider.GetRequiredService<ECertDbContext>();
                var cutoff = DateTime.Now - Retention;
                var ids = await db.Applications.IgnoreQueryFilters()
                    .Where(a => a.DeletedAt != null && a.DeletedAt < cutoff && a.EnrollmentId == null)
                    .OrderBy(a => a.DeletedAt)
                    .Select(a => a.ApplicationId)
                    .Take(200)
                    .ToListAsync(stoppingToken);

                if (ids.Count > 0)
                {
                    await using var tx = await db.Database.BeginTransactionAsync(stoppingToken);
                    await db.GuestApplicationAccessTokens
                        .Where(t => ids.Contains(t.ApplicationId))
                        .ExecuteDeleteAsync(stoppingToken);
                    await db.ApplicationPhoneVerifications
                        .Where(v => v.ApplicationId.HasValue && ids.Contains(v.ApplicationId.Value))
                        .ExecuteDeleteAsync(stoppingToken);
                    await db.ApplicationMessages
                        .Where(m => ids.Contains(m.ApplicationId))
                        .ExecuteDeleteAsync(stoppingToken);
                    await db.ApplicationContactVerifications
                        .Where(c => ids.Contains(c.ApplicationId))
                        .ExecuteDeleteAsync(stoppingToken);
                    await db.ApplicationFees
                        .Where(f => ids.Contains(f.ApplicationId))
                        .ExecuteDeleteAsync(stoppingToken);
                    var deleted = await db.Applications.IgnoreQueryFilters()
                        .Where(a => ids.Contains(a.ApplicationId))
                        .ExecuteDeleteAsync(stoppingToken);
                    await tx.CommitAsync(stoppingToken);
                    _logger.LogInformation("Purged {Count} applications from trash.", deleted);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Trash cleanup failed; will retry in {Interval}.", Interval);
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
}
