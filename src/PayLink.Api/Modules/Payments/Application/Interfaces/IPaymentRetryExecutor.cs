namespace PayLink.Api.Modules.Payments.Application.Interfaces;

public interface IPaymentRetryExecutor
{
    Task RetryAsync(Guid retryAttemptId, CancellationToken cancellationToken = default);

    Task<int> RepairPendingAgentCommissionsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(0);
}
