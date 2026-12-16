using PayLink.Api.Modules.Payments.Application.DTOs;
using PayLink.Api.Modules.Payments.Application.Interfaces;

namespace PayLink.Api.Modules.Payments.Infrastructure.Billers;

/// <summary>
/// In-process stand-in for the real biller transports while external biller
/// connectivity is outside this task's scope. It still goes through the same
/// <see cref="IPaymentBillerAdapter"/> seam as a real REST/XML/batch adapter, so
/// replacing it later does not change the payment pipeline.
///
/// NetCo is modelled as a batch biller: a dispatch is queued and the payment
/// remains in <c>SentToBiller</c> until its result file is reconciled.
/// </summary>
public sealed class SimulatedBillerAdapter : IPaymentBillerAdapter
{
    private static readonly HashSet<string> SupportedAdapterKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "electroco",
        "aquaco",
        "topupnet",
        "netco",
        "test",
        "hard-case-4",
        "simulated"
    };

    public bool CanHandle(string adapterKey) =>
        !string.IsNullOrWhiteSpace(adapterKey) && SupportedAdapterKeys.Contains(adapterKey.Trim());

    public Task<BillerDispatchResult> SendAsync(
        BillerDispatchRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        if (string.Equals(request.AdapterKey, "netco", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(BillerDispatchResult.Pending(
                "The payment was queued for NetCo's next result file."));
        }

        return Task.FromResult(BillerDispatchResult.Succeeded(
            $"SIM-{request.Reference}",
            "Simulated biller accepted the payment."));
    }

    public Task<BillerDispatchResult> QueryStatusAsync(
        BillerDispatchRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        if (string.Equals(request.AdapterKey, "netco", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(BillerDispatchResult.Pending(
                "The payment is still queued for NetCo's next result file.",
                request.ProviderReference));
        }

        return Task.FromResult(BillerDispatchResult.Succeeded(
            request.ProviderReference ?? $"SIM-{request.Reference}",
            "Simulated biller confirmed payment status."));
    }
}
