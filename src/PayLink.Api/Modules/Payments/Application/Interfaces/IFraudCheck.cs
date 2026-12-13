using PayLink.Api.Modules.Payments.Domain.Fraud;

namespace PayLink.Api.Modules.Payments.Application.Interfaces;

/// <summary>
/// One fraud check in the payment fraud Chain of Responsibility. A handler
/// either returns normally (pass) or throws <see cref="FraudCheckRejectedException"/>
/// (fail). Throwing stops the chain.
/// </summary>
public interface IFraudCheck
{
    /// <summary>Stable name used for ordering/diagnostics.</summary>
    string Name { get; }

    Task EvaluateAsync(PaymentFraudContext context, CancellationToken cancellationToken = default);
}
