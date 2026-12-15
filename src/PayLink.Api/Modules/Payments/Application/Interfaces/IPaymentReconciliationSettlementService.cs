namespace PayLink.Api.Modules.Payments.Application.Interfaces;

public sealed record ReconciliationSettlementOutcome(
    bool Applied,
    string ResultingPaymentState,
    string? Details = null);

/// <summary>
/// Authoritative payment-state and wallet settlement seam invoked by Reconciliation
/// to resolve <c>Unknown</c> payments after a definitive provider status confirmation.
/// Preserves the Payment state machine, canonical <c>WALLETS -&gt; PAYMENTS</c> lock
/// ordering, idempotent hold capture/release, and isolated agent commission processing.
/// Never resubmits payments to external billers and never mutates terminal states.
/// </summary>
public interface IPaymentReconciliationSettlementService
{
    Task<ReconciliationSettlementOutcome> ResolveUnknownAsCompletedAsync(
        Guid paymentId,
        decimal settlementAmount,
        string? providerReference,
        Guid settlementFileId,
        Guid reportId,
        CancellationToken cancellationToken = default);

    Task<ReconciliationSettlementOutcome> ResolveUnknownAsFailedAsync(
        Guid paymentId,
        string reason,
        string errorCode,
        Guid settlementFileId,
        Guid reportId,
        CancellationToken cancellationToken = default);
}
