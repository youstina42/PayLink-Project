using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PayLink.Api.Data;
using PayLink.Api.Modules.Payments.Application.Interfaces;

namespace PayLink.Api.Modules.Payments.Infrastructure.Background;

public sealed class PaymentRetryWorker : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<PaymentRetryWorker> _logger;
    private readonly TimeProvider _timeProvider;

    public PaymentRetryWorker(
        IServiceScopeFactory scopeFactory,
        ILogger<PaymentRetryWorker> logger,
        TimeProvider timeProvider)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _timeProvider = timeProvider;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var dbContext = scope.ServiceProvider.GetRequiredService<PayLinkDbContext>();
                var retryExecutor = scope.ServiceProvider.GetRequiredService<IPaymentRetryExecutor>();
                var now = _timeProvider.GetUtcNow().UtcDateTime;
                var dueAttemptIds = await dbContext.RetryAttempts
                    .AsNoTracking()
                    .Where(attempt => attempt.ExecutedAt == null && attempt.ScheduledAt <= now)
                    .OrderBy(attempt => attempt.ScheduledAt)
                    .Select(attempt => attempt.Id)
                    .Take(50)
                    .ToListAsync(stoppingToken);

                foreach (var attemptId in dueAttemptIds)
                {
                    try
                    {
                        await retryExecutor.RetryAsync(attemptId, stoppingToken);
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (Exception exception)
                    {
                        _logger.LogError(
                            exception,
                            "Payment retry attempt {RetryAttemptId} could not be processed.",
                            attemptId);
                    }
                }

                try
                {
                    await retryExecutor.RepairPendingAgentCommissionsAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception exception)
                {
                    _logger.LogError(
                        exception,
                        "Error recovering pending agent commissions for completed payments.");
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "Error processing due payment retries.");
            }

            await Task.Delay(PollInterval, _timeProvider, stoppingToken);
        }
    }
}
