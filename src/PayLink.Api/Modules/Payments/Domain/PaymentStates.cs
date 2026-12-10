namespace PayLink.Api.Modules.Payments.Domain;

/// <summary>
/// The payment states from the Phase 1 state diagram. Only these transitions are
/// allowed: Initiated to FundsHeld or Rejected, FundsHeld to SentToBiller,
/// SentToBiller to Completed, Failed or Unknown, Unknown to Unknown (an
/// idempotent no-op), Unknown to Completed or Failed, and Failed to Refunded.
/// Completed, Rejected and Refunded are terminal states.
/// </summary>
public static class PaymentStates
{
    public const string Initiated = nameof(PaymentState.Initiated);
    public const string FundsHeld = nameof(PaymentState.FundsHeld);
    public const string SentToBiller = nameof(PaymentState.SentToBiller);
    public const string Completed = nameof(PaymentState.Completed);
    public const string Rejected = nameof(PaymentState.Rejected);
    public const string Failed = nameof(PaymentState.Failed);
    public const string Unknown = nameof(PaymentState.Unknown);
    public const string Refunded = nameof(PaymentState.Refunded);
}
