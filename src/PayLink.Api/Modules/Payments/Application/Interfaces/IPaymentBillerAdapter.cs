using PayLink.Api.Modules.Payments.Application.DTOs;

namespace PayLink.Api.Modules.Payments.Application.Interfaces;

/// <summary>
/// A biller-specific transport adapter. The payment pipeline resolves the adapter
/// from <see cref="IBillerAdapterRegistry"/> before any money is held, so a biller
/// without a configured adapter is rejected without touching the wallet.
/// </summary>
public interface IPaymentBillerAdapter
{
    /// <summary>
    /// Returns whether this adapter can handle the persisted <c>Biller.AdapterKey</c>.
    /// </summary>
    bool CanHandle(string adapterKey);

    Task<BillerDispatchResult> SendAsync(
        BillerDispatchRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Queries the biller for the authoritative status of a previously submitted payment
    /// without resubmitting a new payment request.
    /// </summary>
    Task<BillerDispatchResult> QueryStatusAsync(
        BillerDispatchRequest request,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(BillerDispatchResult.Unknown(
            "STATUS_QUERY_NOT_SUPPORTED",
            "This biller adapter does not support payment status queries."));
}
