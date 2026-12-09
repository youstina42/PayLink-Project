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
    Refund,
    Commission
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

public sealed class IdempotencyConflictException : InvalidOperationException
{
    public IdempotencyConflictException()
        : base("The operation identifier has already been used with different details.")
    {
    }
}

public sealed class PaymentLimitExceededException : InvalidOperationException
{
    public PaymentLimitExceededException(string limitName)
        : base($"The payment exceeds the configured {limitName} limit.")
    {
        LimitName = limitName;
    }

    public string LimitName { get; }
}

public sealed class WalletConcurrencyException : InvalidOperationException
{
    public WalletConcurrencyException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
