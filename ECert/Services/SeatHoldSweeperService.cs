namespace ECert.Services;

/// <summary>
/// Releases seats whose payment window elapsed and lets the waitlist move up. Runs on a timer
/// because an approval hold is time-based: without a sweeper an unpaid seat would stay blocked
/// until somebody opened the batch page.
/// </summary>
public sealed class SeatHoldSweeperService : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<SeatHoldSweeperService> _logger;

    public SeatHoldSweeperService(IServiceScopeFactory scopeFactory, ILogger<SeatHoldSweeperService> logger)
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
                var workflow = scope.ServiceProvider.GetRequiredService<EnrollmentWorkflowService>();
                var promoted = await workflow.ExpireOverdueHoldsAsync(DateTime.Now, stoppingToken);

                if (promoted > 0)
                    _logger.LogInformation("Released expired seat holds and promoted {Count} waitlisted applications.", promoted);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Seat hold sweep failed; will retry in {Interval}.", Interval);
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
