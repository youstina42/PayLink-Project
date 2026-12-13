namespace PayLink.Api.Modules.Payments.Application.Interfaces;

public interface IPaymentRetryExecutor
{
    Task RetryAsync(Guid retryAttemptId, CancellationToken cancellationToken = default);
}
