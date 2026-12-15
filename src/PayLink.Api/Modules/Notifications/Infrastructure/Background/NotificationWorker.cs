using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PayLink.Api.Modules.Notifications.Application.Configuration;
using PayLink.Api.Modules.Notifications.Application.Interfaces;
using PayLink.Api.Modules.Notifications.Application.Services;

namespace PayLink.Api.Modules.Notifications.Infrastructure.Background;

public sealed class NotificationWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<NotificationWorker> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly NotificationsOptions _options;

    public NotificationWorker(
        IServiceScopeFactory scopeFactory,
        ILogger<NotificationWorker> logger,
        TimeProvider? timeProvider = null,
        IOptions<NotificationsOptions>? options = null)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _options = options?.Value ?? new NotificationsOptions();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var consumerTask = ConsumeQueueWithReconnectAsync(stoppingToken);
        var pollingTask = PollDatabaseAsync(stoppingToken);

        await Task.WhenAll(consumerTask, pollingTask);
    }

    private async Task ConsumeQueueWithReconnectAsync(CancellationToken stoppingToken)
    {
        var attempt = 0;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var queue = scope.ServiceProvider.GetRequiredService<INotificationQueue>();

                if (attempt > 0)
                {
                    _logger.LogInformation("RabbitMQ notification consumer reconnected after {Attempts} reconnect attempt(s).", attempt);
                    attempt = 0;
                }

                await queue.ConsumeAsync(async notificationId =>
                {
                    using var processingScope = _scopeFactory.CreateScope();
                    var service = processingScope.ServiceProvider.GetRequiredService<INotificationService>();
                    // Process the exact notification ID delivered by RabbitMQ (with atomic SQL claim).
                    // RabbitMQ acknowledges the delivery only after this call persists the outcome cleanly.
                    await service.ProcessNotificationByIdAsync(notificationId, stoppingToken);
                }, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                attempt++;
                var backoffSeconds = Math.Min(30, Math.Max(2, attempt * 5));
                _logger.LogWarning(
                    exception,
                    "RabbitMQ notification consumer disconnected (attempt {Attempt}); database polling remains active. Retrying in {DelaySeconds}s.",
                    attempt,
                    backoffSeconds);

                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(backoffSeconds), _timeProvider, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
            }
        }
    }

    private async Task PollDatabaseAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(Math.Clamp(_options.PollIntervalSeconds, 1, 300));
        using var timer = new PeriodicTimer(interval, _timeProvider);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var observer = scope.ServiceProvider.GetRequiredService<PaymentNotificationObserver>();
                await observer.ProcessPendingEventsAsync(stoppingToken);

                var service = scope.ServiceProvider.GetRequiredService<INotificationService>();
                await service.ProcessPendingAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "Error during database notification recovery sweep.");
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
