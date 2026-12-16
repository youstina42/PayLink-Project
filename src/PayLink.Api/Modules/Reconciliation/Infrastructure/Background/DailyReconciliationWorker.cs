
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PayLink.Api.Modules.Reconciliation.Application.Configuration;
using PayLink.Api.Modules.Reconciliation.Application.Interfaces;

namespace PayLink.Api.Modules.Reconciliation.Infrastructure.Background;

public sealed class DailyReconciliationWorker : BackgroundService
{
    private readonly IReconciliationQueue _queue;
    private readonly ReconciliationOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<DailyReconciliationWorker> _logger;

    private DateOnly? _lastQueuedDate;

    public DailyReconciliationWorker(
        IReconciliationQueue queue,
        IOptions<ReconciliationOptions> options,
        TimeProvider timeProvider,
        ILogger<DailyReconciliationWorker> logger)
    {
        _queue = queue;
        _options = options.Value;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(
        CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            _logger.LogInformation(
                "Daily reconciliation scheduling is disabled.");

            return;
        }

        var interval = TimeSpan.FromSeconds(
            Math.Clamp(_options.PollIntervalSeconds, 5, 3600));

        using var timer = new PeriodicTimer(
            interval,
            _timeProvider);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var utcNow = _timeProvider.GetUtcNow().UtcDateTime;

                if (utcNow.Hour >= Math.Clamp(
                    _options.DailyRunHourUtc, 0, 23))
                {
                    var targetDate = DateOnly
                        .FromDateTime(utcNow)
                        .AddDays(-1);

                    if (_lastQueuedDate != targetDate)
                    {
                        await _queue.PublishAsync(
                            targetDate,
                            stoppingToken);

                        _lastQueuedDate = targetDate;

                        _logger.LogInformation(
                            "Published reconciliation request for {Date}.",
                            targetDate);
                    }
                }
            }
            catch (OperationCanceledException)
                when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                _logger.LogError(
                    exception,
                    "Could not publish daily reconciliation request.");
            }

            try
            {
                if (!await timer.WaitForNextTickAsync(stoppingToken))
                    break;
            }
            catch (OperationCanceledException)
                when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }
}
