namespace PayLink.Api.Modules.Payments.Domain;

/// <summary>
/// Raised when a payment is asked to move to a state that the Phase 1 state
/// diagram does not allow. The payment must stay in its current state.
/// </summary>
public sealed class InvalidPaymentStateTransitionException : InvalidOperationException
{
    public InvalidPaymentStateTransitionException()
        : base("The payment cannot move to the requested state.")
    {
    }
}
