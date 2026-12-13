namespace PayLink.Api.Modules.Payments.Domain.Fraud;

/// <summary>
/// Immutable input for a fraud-check evaluation. The values come from the
/// payment request that is being processed and must not be mutated by handlers.
/// </summary>
public sealed record PaymentFraudContext(
    Guid PaymentId,
    Guid CustomerId,
    decimal Amount,
    DateTime OccurredAtUtc);
