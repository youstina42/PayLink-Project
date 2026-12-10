namespace PayLink.Api.Modules.Payments.Application.Interfaces;

/// <summary>
/// Narrow adapter over Person 1's Accounts and Wallet module. It is retained as a
/// dedicated port (interface segregation) instead of injecting the full
/// IAccountsAndWalletService, whose HoldFundsAsync(HoldFundsRequest) requires
/// Currency, Reason and ActorUserId that the payment module supplies.
///
/// The concrete adapter lives in this module and delegates to
/// IAccountsAndWalletService.HoldFundsAsync, so the Accounts and Wallet module is
/// never modified. It is consumed by <see cref="IPaymentExecutionPipeline"/>,
/// not by the idempotency layer.
/// </summary>
public interface IWalletHoldGateway
{
    Task<WalletHoldResult> HoldAsync(
        Guid customerId,
        Guid paymentId,
        decimal amount,
        CancellationToken cancellationToken = default);
}

public sealed record WalletHoldResult(
    Guid HoldId,
    decimal Amount);
