using PayLink.Api.Modules.Payments.Domain.Fraud;

namespace PayLink.Api.Modules.Payments.Application.Interfaces;

/// <summary>
/// Runs the configured fraud checks in order. The first rejection stops the
/// chain and prevents the payment from proceeding.
/// </summary>
public interface IFraudCheckChain
{
    Task EvaluateAsync(PaymentFraudContext context, CancellationToken cancellationToken = default);
}
