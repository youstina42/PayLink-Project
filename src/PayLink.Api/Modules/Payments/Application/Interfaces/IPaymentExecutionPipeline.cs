namespace PayLink.Api.Modules.Payments.Application.Interfaces;

/// <summary>
/// The single seam that performs the money-moving part of a payment request:
/// biller availability, fraud checks, fee calculation, the wallet hold and the
/// biller dispatch (Person 3's Task 1 work, wired to Person 1 and Person 2).
///
/// The idempotency layer calls this exactly once for a newly created payment. It
/// may call it again only to repair an incomplete terminal wallet outcome; those
/// branches retry an idempotent capture/release and never dispatch. Because this
/// is the only component allowed to hold funds, "pipeline executed once" is what
/// guarantees the customer is never charged twice.
/// </summary>
public interface IPaymentExecutionPipeline
{
    Task ExecuteAsync(
        Guid paymentId,
        CancellationToken cancellationToken = default);
}
