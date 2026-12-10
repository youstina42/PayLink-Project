namespace PayLink.Api.Modules.Payments.Domain;

/// <summary>
/// The canonical payment states from the Phase 1 state diagram. The persisted
/// <c>Payment.State</c> remains a string for compatibility with existing
/// consumers; this enum is the domain-level representation.
/// </summary>
public enum PaymentState
{
    Initiated,
    FundsHeld,
    SentToBiller,
    Completed,
    Rejected,
    Failed,
    Unknown,
    Refunded
}
