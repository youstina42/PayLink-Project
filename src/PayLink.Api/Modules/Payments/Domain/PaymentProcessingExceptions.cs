namespace PayLink.Api.Modules.Payments.Domain;

/// <summary>
/// Raised when an idempotency key is reused for a *different* payment request.
/// Replaying the exact same request is valid and must return the original result,
/// but reusing the key with different details is a client bug and is rejected.
/// </summary>
public sealed class PaymentIdempotencyConflictException : InvalidOperationException
{
    public PaymentIdempotencyConflictException()
        : base("The idempotency key has already been used for a different payment request.")
    {
    }
}
