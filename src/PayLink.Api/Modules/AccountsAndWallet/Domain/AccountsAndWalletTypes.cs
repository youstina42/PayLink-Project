namespace PayLink.Api.Modules.AccountsAndWallet.Domain;

public enum VerificationLevel
{
    Basic,
    Verified
}

public enum LedgerEntryType
{
    Credit,
    Debit,
    Hold,
    Release,
    Capture,
    Refund
}

public enum PaymentOutcome
{
    ConfirmedSuccess,
    ConfirmedFailure,
    Unknown
}

public enum RefundStatus
{
    Pending,
    Approved,
    Rejected
}

public sealed class InsufficientFundsException : InvalidOperationException
{
    public InsufficientFundsException()
        : base("The wallet does not have sufficient available funds.")
    {
    }
}
