namespace PayLink.Api.Modules.Payments.Domain;

/// <summary>
/// Encapsulates the lifecycle behavior for a payment state (State Pattern).
/// Each concrete state defines which transitions are allowed; the Payment entity
/// delegates transition validation to the current state's behavior.
/// </summary>
internal interface IPaymentStateBehavior
{
    PaymentState State { get; }
    bool CanTransitionTo(PaymentState next);
}

internal static class PaymentStateBehavior
{
    public static IPaymentStateBehavior From(PaymentState state) => state switch
    {
        PaymentState.Initiated => InitiatedPaymentState.Instance,
        PaymentState.FundsHeld => FundsHeldPaymentState.Instance,
        PaymentState.SentToBiller => SentToBillerPaymentState.Instance,
        PaymentState.Completed => CompletedPaymentState.Instance,
        PaymentState.Rejected => RejectedPaymentState.Instance,
        PaymentState.Failed => FailedPaymentState.Instance,
        PaymentState.Unknown => UnknownPaymentState.Instance,
        PaymentState.Refunded => RefundedPaymentState.Instance,
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "Unknown payment state.")
    };

    public static bool TryFrom(string state, out IPaymentStateBehavior behavior)
    {
        // Enum.TryParse also accepts numeric strings and surrounding whitespace,
        // so require an exact round-trip to a defined member name.
        if (Enum.TryParse<PaymentState>(state, ignoreCase: false, out var parsed) &&
            Enum.IsDefined(parsed) &&
            string.Equals(state, parsed.ToString(), StringComparison.Ordinal))
        {
            behavior = From(parsed);
            return true;
        }

        behavior = default!;
        return false;
    }
}

internal sealed class InitiatedPaymentState : IPaymentStateBehavior
{
    public static InitiatedPaymentState Instance { get; } = new();
    private InitiatedPaymentState() { }
    public PaymentState State => PaymentState.Initiated;
    public bool CanTransitionTo(PaymentState next) =>
        next is PaymentState.FundsHeld or PaymentState.Rejected;
}

internal sealed class FundsHeldPaymentState : IPaymentStateBehavior
{
    public static FundsHeldPaymentState Instance { get; } = new();
    private FundsHeldPaymentState() { }
    public PaymentState State => PaymentState.FundsHeld;
    public bool CanTransitionTo(PaymentState next) =>
        next == PaymentState.SentToBiller;
}

internal sealed class SentToBillerPaymentState : IPaymentStateBehavior
{
    public static SentToBillerPaymentState Instance { get; } = new();
    private SentToBillerPaymentState() { }
    public PaymentState State => PaymentState.SentToBiller;
    public bool CanTransitionTo(PaymentState next) =>
        next is PaymentState.Completed or PaymentState.Failed or PaymentState.Unknown;
}

internal sealed class UnknownPaymentState : IPaymentStateBehavior
{
    public static UnknownPaymentState Instance { get; } = new();
    private UnknownPaymentState() { }
    public PaymentState State => PaymentState.Unknown;
    public bool CanTransitionTo(PaymentState next) =>
        next is PaymentState.Unknown or PaymentState.Completed or PaymentState.Failed;
}

internal sealed class FailedPaymentState : IPaymentStateBehavior
{
    public static FailedPaymentState Instance { get; } = new();
    private FailedPaymentState() { }
    public PaymentState State => PaymentState.Failed;
    public bool CanTransitionTo(PaymentState next) =>
        next == PaymentState.Refunded;
}

internal sealed class CompletedPaymentState : IPaymentStateBehavior
{
    public static CompletedPaymentState Instance { get; } = new();
    private CompletedPaymentState() { }
    public PaymentState State => PaymentState.Completed;
    public bool CanTransitionTo(PaymentState next) => false;
}

internal sealed class RejectedPaymentState : IPaymentStateBehavior
{
    public static RejectedPaymentState Instance { get; } = new();
    private RejectedPaymentState() { }
    public PaymentState State => PaymentState.Rejected;
    public bool CanTransitionTo(PaymentState next) => false;
}

internal sealed class RefundedPaymentState : IPaymentStateBehavior
{
    public static RefundedPaymentState Instance { get; } = new();
    private RefundedPaymentState() { }
    public PaymentState State => PaymentState.Refunded;
    public bool CanTransitionTo(PaymentState next) => false;
}
