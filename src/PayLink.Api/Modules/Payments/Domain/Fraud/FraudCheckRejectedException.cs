namespace PayLink.Api.Modules.Payments.Domain.Fraud;

/// <summary>
/// Raised when a fraud check rejects a payment. The payment processing flow must
/// stop before any wallet debit, funds reservation, or biller call.
/// </summary>
public sealed class FraudCheckRejectedException : InvalidOperationException
{
    public FraudCheckRejectedException(string code, string message)
        : base(message)
    {
        Code = code;
    }

    /// <summary>Stable machine-readable reason code for the failed check.</summary>
    public string Code { get; }
}
