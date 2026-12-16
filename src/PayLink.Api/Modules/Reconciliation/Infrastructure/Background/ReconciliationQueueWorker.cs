
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PayLink.Api.Modules.Reconciliation.Application.Interfaces;
using PayLink.Api.Modules.Reconciliation.Application.Services;

namespace PayLink.Api.Modules.Reconciliation.Infrastructure.Background;

public sealed class ReconciliationQueueWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IReconciliationQueue _queue;
    private readonly ILogger<ReconciliationQueueWorker> _logger;

    public ReconciliationQueueWorker(
        IServiceScopeFactory scopeFactory,
        IReconciliationQueue queue,
        ILogger<ReconciliationQueueWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _queue = queue;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(
        CancellationToken stoppingToken)
    {
        var attempt = 0;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await _queue.ConsumeAsync(
                    async reportDate =>
                    {
                        using var scope = _scopeFactory.CreateScope();

                        var jobService = scope.ServiceProvider
                            .GetRequiredService<DailyReconciliationJobService>();

                        var result = await jobService.RunForDateAsync(
                            reportDate,
                            cancellationToken: stoppingToken);

                        _logger.LogInformation(
                            "Reconciliation completed for {Date}. Reports: {Reports}, Unavailable files: {Unavailable}, Failures: {Failures}",
                            reportDate,
                            result.ReportsGenerated,
                            result.FilesUnavailable,
                            result.Failures);
                    },
                    stoppingToken);

                attempt = 0;
            }
            catch (OperationCanceledException)
                when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                attempt++;

                var delay = TimeSpan.FromSeconds(
                    Math.Min(30, attempt * 5));

                _logger.LogError(
                    exception,
                    "Reconciliation consumer failed. Reconnecting in {Delay} seconds.",
                    delay.TotalSeconds);

                await Task.Delay(delay, stoppingToken);
            }
        }
    }
}
