namespace PayLink.Api.Modules.Payments.Domain;

/// <summary>
/// The payment states from the Phase 1 state diagram. Only these transitions are
/// allowed: Initiated to FundsHeld or Rejected, FundsHeld to SentToBiller,
/// SentToBiller to Completed, Rejected, Failed or Unknown, Unknown to Completed,
/// Failed or Refunded, and Completed to Refunded.
/// </summary>
public static class PaymentStates
{
    public const string Initiated = "Initiated";
    public const string FundsHeld = "FundsHeld";
    public const string SentToBiller = "SentToBiller";
    public const string Completed = "Completed";
    public const string Rejected = "Rejected";
    public const string Failed = "Failed";
    public const string Unknown = "Unknown";
    public const string Refunded = "Refunded";
}
