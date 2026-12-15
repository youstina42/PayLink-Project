using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PayLink.Api.Modules.Reconciliation.Application.Configuration;
using PayLink.Api.Modules.Reconciliation.Application.Services;

namespace PayLink.Api.Modules.Reconciliation.Infrastructure.Background;

public sealed class DailyReconciliationWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TimeProvider _timeProvider;
    private readonly ReconciliationOptions _options;
    private readonly ILogger<DailyReconciliationWorker> _logger;

    public DailyReconciliationWorker(
        IServiceScopeFactory scopeFactory,
        TimeProvider timeProvider,
        IOptions<ReconciliationOptions> options,
        ILogger<DailyReconciliationWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _timeProvider = timeProvider;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            _logger.LogInformation("Automated daily reconciliation worker is disabled by configuration.");
            return;
        }

        var interval = TimeSpan.FromSeconds(Math.Clamp(_options.PollIntervalSeconds, 5, 3600));
        using var timer = new PeriodicTimer(interval, _timeProvider);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
                if (utcNow.Hour >= Math.Clamp(_options.DailyRunHourUtc, 0, 23))
                {
                    var targetDate = DateOnly.FromDateTime(utcNow).AddDays(-1);
                    using var scope = _scopeFactory.CreateScope();
                    var jobService = scope.ServiceProvider.GetRequiredService<DailyReconciliationJobService>();
                    await jobService.RunForDateAsync(targetDate, cancellationToken: stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "Unexpected error in automated daily reconciliation worker.");
            }

            try
            {
                if (!await timer.WaitForNextTickAsync(stoppingToken))
                {
                    break;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }
}
