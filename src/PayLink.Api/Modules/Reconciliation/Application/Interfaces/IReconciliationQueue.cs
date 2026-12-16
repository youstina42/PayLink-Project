
namespace PayLink.Api.Modules.Reconciliation.Application.Interfaces;

public interface IReconciliationQueue
{
    Task PublishAsync(
        DateOnly reportDate,
        CancellationToken cancellationToken = default);

    Task ConsumeAsync(
        Func<DateOnly, Task> handler,
        CancellationToken cancellationToken = default);
}
