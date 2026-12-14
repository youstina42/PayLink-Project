using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PayLink.Api.Modules.Notifications.Application.Interfaces;
using PayLink.Api.Modules.Notifications.Application.Services;

namespace PayLink.Api.Modules.Notifications.Infrastructure.Background;

public sealed class NotificationWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<NotificationWorker> _logger;
    private readonly SemaphoreSlim _processingGate = new(1, 1);

    public NotificationWorker(
        IServiceScopeFactory scopeFactory,
        ILogger<NotificationWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(
        CancellationToken stoppingToken)
    {
        var consumerTask = ConsumeQueueWithReconnectAsync(stoppingToken);
        var pollingTask = PollDatabaseAsync(stoppingToken);

        await Task.WhenAll(consumerTask, pollingTask);
    }

    private async Task ConsumeQueueWithReconnectAsync(
        CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();

                var queue = scope.ServiceProvider
                    .GetRequiredService<INotificationQueue>();

                await queue.ConsumeAsync(async _ =>
                {
                    using var processingScope =
                        _scopeFactory.CreateScope();

                    await _processingGate.WaitAsync(stoppingToken);

                    try
                    {
                        var observer = processingScope.ServiceProvider
                            .GetRequiredService<PaymentNotificationObserver>();

                        await observer.ProcessPendingEventsAsync(stoppingToken);

                        var service = processingScope.ServiceProvider
                            .GetRequiredService<INotificationService>();

                        await service.ProcessPendingAsync(stoppingToken);
                    }
                    finally
                    {
                        _processingGate.Release();
                    }
                }, stoppingToken);
            }
            catch (OperationCanceledException)
                when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                _logger.LogWarning(
                    exception,
                    "RabbitMQ notification consumer disconnected; database polling remains active.");

                await Task.Delay(
                    TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
    }

    private async Task PollDatabaseAsync(
        CancellationToken stoppingToken)
    {
        using var timer =
            new PeriodicTimer(TimeSpan.FromSeconds(10));

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();

                await _processingGate.WaitAsync(stoppingToken);

                try
                {
                    var observer = scope.ServiceProvider
                        .GetRequiredService<PaymentNotificationObserver>();

                    await observer.ProcessPendingEventsAsync(stoppingToken);

                    var service = scope.ServiceProvider
                        .GetRequiredService<INotificationService>();

                    await service.ProcessPendingAsync(stoppingToken);
                }
                finally
                {
                    _processingGate.Release();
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
                    "Error processing pending notifications.");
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
