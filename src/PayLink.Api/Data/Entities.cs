using PayLink.Api.Modules.Payments.Domain;

namespace PayLink.Api.Data;

// 1. USERS
public class User
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
}

// 2. CUSTOMERS
public class Customer
{
    public Guid UserId { get; set; }
    public string VerificationLevel { get; set; } = string.Empty;
    public string? MobileNumber { get; set; }
    public string? EmailAddress { get; set; }
    public DateTime RegisteredAt { get; set; }
    public Guid? RegistrationOperationId { get; set; }
}

// 3. AGENTS
public class Agent
{
    public Guid UserId { get; set; }
    public string ShopName { get; set; } = string.Empty;
}

// 4. ACCOUNTS
public class Account
{
    public Guid Id { get; set; }
    public Guid CustomerId { get; set; }
    public string Status { get; set; } = string.Empty;
}

// 5. ACCOUNT_BLOCKS
public class AccountBlock
{
    public Guid Id { get; set; }
    public Guid AccountId { get; set; }
    public string Reason { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public DateTime StartsAt { get; set; }
    public DateTime? ExpiresAt { get; set; }
}

// 6. WALLETS
public class Wallet
{
    public Guid Id { get; set; }
    public Guid OwnerUserId { get; set; }
    public string OwnerType { get; set; } = string.Empty;
    public string Currency { get; set; } = string.Empty;
    public byte[] RowVersion { get; set; } = Array.Empty<byte>();
}

// 7. LEDGER_ENTRIES
public class LedgerEntry
{
    public Guid Id { get; set; }
    public Guid WalletId { get; set; }
    public Guid? PaymentId { get; set; }
    public Guid? HoldId { get; set; }
    public string Type { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public string Currency { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
}

// 8. FUNDS_HOLDS
public class FundsHold
{
    public Guid Id { get; set; }
    public Guid WalletId { get; set; }
    public Guid PaymentId { get; set; }
    public decimal Amount { get; set; }
    public string Status { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
}

// 9. TOP_UPS
public class TopUp
{
    public Guid Id { get; set; }
    public Guid WalletId { get; set; }
    public Guid LedgerEntryId { get; set; }
    public Guid? AgentId { get; set; }
    public string Method { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public DateTime CreatedAt { get; set; }
}

// 10. BILLERS
public class Biller
{
    public Guid Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string ServiceType { get; set; } = string.Empty;
    public string Protocol { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string AdapterKey { get; set; } = string.Empty;
}

// 11. BILLER_SERVICES
public class BillerService
{
    public Guid Id { get; set; }
    public Guid BillerId { get; set; }
    public string Name { get; set; } = string.Empty;
    public decimal MinAmount { get; set; }
    public decimal MaxAmount { get; set; }
    public string Status { get; set; } = string.Empty;
}

// 12. REQUIRED_FIELDS
public class RequiredField
{
    public Guid Id { get; set; }
    public Guid ServiceId { get; set; }
    public string Label { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public string ValidationRule { get; set; } = string.Empty;
}

// 13. BILL_INQUIRIES
public class BillInquiry
{
    public Guid Id { get; set; }
    public Guid ServiceId { get; set; }
    public Guid CustomerId { get; set; }
    public string FieldValues { get; set; } = "{}";
    public string? ProviderReference { get; set; }
    public decimal AmountDue { get; set; }
    public decimal Fee { get; set; }
    public decimal Total { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAtUtc { get; set; }
}

// 14. BATCH_FILES
public class BatchFile
{
    public Guid Id { get; set; }
    public Guid BillerId { get; set; }
    public string FileName { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public int TotalPayments { get; set; }
    public string? ResultFile { get; set; }
    public DateTime CreatedAt { get; set; }
}

// 15. PAYMENTS
public class Payment
{
    public Guid Id { get; set; }
    public string Reference { get; set; } = string.Empty;
    public Guid CustomerId { get; set; }
    public Guid? AgentId { get; set; }
    public Guid ServiceId { get; set; }
    public Guid? InquiryId { get; set; }
    public Guid? BatchFileId { get; set; }
    public decimal Amount { get; set; }
    public decimal Fee { get; set; }
    public decimal Total { get; set; }
    public decimal CommissionAmount { get; set; }
    public string State { get; set; } = string.Empty;
    public string? RejectionReason { get; set; }
    public bool AwaitingReconciliation { get; set; }
    public decimal MinAmountSnapshot { get; set; }
    public decimal MaxAmountSnapshot { get; set; }
    public string? BillerInputsJson { get; set; }
    public string? ProviderReference { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    /// <summary>
    /// Returns whether the payment may move from its current state to
    /// <paramref name="next"/>. This is a pure check: it never mutates state.
    /// </summary>
    public bool CanTransitionTo(PaymentState next) =>
        Enum.IsDefined(next) &&
        PaymentStateBehavior.TryFrom(State, out var current) &&
        current.CanTransitionTo(next);

    /// <summary>
    /// Moves the payment to <paramref name="next"/> when the transition is
    /// allowed; otherwise throws <see cref="InvalidPaymentStateTransitionException"/>
    /// and leaves the current state unchanged.
    /// </summary>
    public void TransitionTo(PaymentState next)
    {
        if (!CanTransitionTo(next))
        {
            throw new InvalidPaymentStateTransitionException();
        }

        State = next.ToString();
    }

    /// <summary>Marks a timed-out payment as Unknown.</summary>
    public void MarkUnknown() => TransitionTo(PaymentState.Unknown);

    /// <summary>Completes a payment after the biller confirms success.</summary>
    public void Complete() => TransitionTo(PaymentState.Completed);

    /// <summary>Fails a payment after the biller refuses it or reconciliation proves failure.</summary>
    public void Fail(string reason)
    {
        TransitionTo(PaymentState.Failed);
        RejectionReason = reason;
    }

    /// <summary>Refunds a failed payment after its held funds are released.</summary>
    public void Refund() => TransitionTo(PaymentState.Refunded);
}

public class AgentCommission
{
    public Guid PaymentId { get; set; }
    public Guid AgentId { get; set; }
    public Guid? LedgerEntryId { get; set; }
    public decimal Amount { get; set; }
    public DateTime CreatedAt { get; set; }
}

// 16. IDEMPOTENCY_KEYS
public class IdempotencyKey
{
    public string Key { get; set; } = string.Empty;
    public Guid CustomerId { get; set; }
    public Guid PaymentId { get; set; }
    public string RequestHash { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
}

// 17. PAYMENT_HISTORY_EVENTS
public class PaymentHistoryEvent
{
    public Guid Id { get; set; }
    public Guid PaymentId { get; set; }
    public long? SequenceNumber { get; set; }
    public string FromState { get; set; } = string.Empty;
    public string ToState { get; set; } = string.Empty;
    public DateTime At { get; set; }
    public string? BillerResponse { get; set; }
    public string? ErrorCode { get; set; }
}

// 18. RETRY_ATTEMPTS
public class RetryAttempt
{
    public Guid Id { get; set; }
    public Guid PaymentId { get; set; }
    public int AttemptNo { get; set; }
    public DateTime ScheduledAt { get; set; }
    public DateTime? ExecutedAt { get; set; }
    public string? Result { get; set; }
}

// 19. CALLBACKS
public class Callback
{
    public Guid Id { get; set; }
    public Guid? PaymentId { get; set; }
    public string? ProviderEventId { get; set; }
    public string Reference { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string Outcome { get; set; } = string.Empty;
    public DateTime ReceivedAt { get; set; }
}

// 20. REFUND_REQUESTS
public class RefundRequest
{
    public Guid Id { get; set; }
    public Guid PaymentId { get; set; }
    public Guid RequestedBy { get; set; }
    public Guid? ApprovedBy { get; set; }
    public Guid? DecidedBy { get; set; }
    public string Status { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public DateTime? DecidedAt { get; set; }
}

// 21. FEE_RULES
public class FeeRule
{
    public Guid Id { get; set; }
    public Guid ServiceId { get; set; }
    public string Type { get; set; } = string.Empty;
    public decimal Value { get; set; }
    public decimal MinFee { get; set; }
    public string Tiers { get; set; } = "[]";
}

// 22. PROMOTIONS
public class Promotion
{
    public Guid Id { get; set; }
    public Guid BillerId { get; set; }
    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }
}

// 23. LIMIT_RULES
public class LimitRule
{
    public Guid Id { get; set; }
    public string VerificationLevel { get; set; } = string.Empty;
    public decimal MinPayment { get; set; }
    public decimal MaxPayment { get; set; }
    public decimal DailyLimit { get; set; }
}

// 24. NOTIFICATIONS

public class Notification
{
    public Guid Id { get; set; }
    public Guid PaymentId { get; set; }
    public Guid? PaymentHistoryEventId { get; set; }
    public Guid CustomerId { get; set; }
    public int ChannelCode { get; set; }
    public string Channel { get; set; } = string.Empty;
    public string Recipient { get; set; } = string.Empty;
    public string TemplateKey { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public int RetryCount { get; set; }
    public string Status { get; set; } = "PENDING";
    public DateTime CreatedAt { get; set; }
    public DateTime? NextAttemptAt { get; set; }
    public DateTime? DeliveredAt { get; set; }
    public string? LastError { get; set; }
    public int AttemptCount { get; set; }
    public string? ClaimOwner { get; set; }
    public DateTime? ClaimedUntil { get; set; }
}


// 25. AUDIT_LOG_ENTRIES
public class AuditLogEntry
{
    public Guid Id { get; set; }
    public Guid ActorUserId { get; set; }
    public string ActorType { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public string EntityType { get; set; } = string.Empty;
    public Guid EntityId { get; set; }
    public string Why { get; set; } = string.Empty;
    public string? OldValue { get; set; }
    public string? NewValue { get; set; }
    public DateTime At { get; set; }
}

// 26. SETTLEMENT_FILES
public class SettlementFile
{
    public Guid Id { get; set; }
    public Guid BillerId { get; set; }
    public DateOnly FileDate { get; set; }
    public DateTime ImportedAt { get; set; }
    public string? ContentHash { get; set; }
    public bool IsAuthoritativeFinal { get; set; }
    public string Currency { get; set; } = "EGP";
    public int RevisionNumber { get; set; } = 1;
    public Guid? ImportedByUserId { get; set; }
}

// 27. SETTLEMENT_ROWS
public class SettlementRow
{
    public Guid Id { get; set; }
    public Guid SettlementFileId { get; set; }
    public string Reference { get; set; } = string.Empty;
    public string? ProviderReference { get; set; }
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "EGP";
    public string Status { get; set; } = string.Empty;
}

// 28. RECONCILIATION_REPORTS
public class ReconciliationReport
{
    public Guid Id { get; set; }
    public Guid SettlementFileId { get; set; }
    public DateOnly ReportDate { get; set; }
    public bool NoDifferences { get; set; }
    public bool IsProcessed { get; set; }
    public int TotalSettlementRows { get; set; }
    public int MatchedCount { get; set; }
    public int ResolvedUnknownCount { get; set; }
    public DateTime GeneratedAt { get; set; }
}

// 29. RECONCILIATION_DIFFERENCES
public class ReconciliationDifference
{
    public Guid Id { get; set; }
    public Guid ReportId { get; set; }
    public Guid? PaymentId { get; set; }
    public string Reference { get; set; } = string.Empty;
    public string SettlementStatus { get; set; } = string.Empty;
    public string PaylinkStatus { get; set; } = string.Empty;
    public string DifferenceType { get; set; } = string.Empty;
    public decimal? SettlementAmount { get; set; }
    public decimal? PayLinkAmount { get; set; }
    public string Details { get; set; } = string.Empty;
    public bool Resolved { get; set; }
    public Guid? ResolvedByUserId { get; set; }
    public DateTime? ResolvedAt { get; set; }
    public string? ResolutionDecision { get; set; }
    public string? ResolutionReason { get; set; }
    public string? EvidenceJson { get; set; }
    public byte[] RowVersion { get; set; } = [];
}

// 30. RECONCILIATION_JOB_RUNS
public class ReconciliationJobRun
{
    public Guid Id { get; set; }
    public Guid BillerId { get; set; }
    public DateOnly ReportDate { get; set; }
    public string Status { get; set; } = "PENDING";
    public int AttemptCount { get; set; }
    public string? ClaimOwner { get; set; }
    public DateTime? ClaimedUntil { get; set; }
    public DateTime? NextAttemptAt { get; set; }
    public Guid? SettlementFileId { get; set; }
    public Guid? ReportId { get; set; }
    public string? LastError { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}
