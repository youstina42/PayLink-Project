using System.ComponentModel.DataAnnotations;

namespace PayLink.Api.Modules.AccountsAndWallet.Presentation;

/// <summary>Request body for customer registration.</summary>
public sealed record RegisterCustomerApiRequest
{
    /// <summary>Customer display name.</summary>
    [Required]
    public required string Name { get; init; }

    /// <summary>Initial password; the service stores only its password hash.</summary>
    [Required]
    public required string Password { get; init; }

    /// <summary>Wallet currency. PayLink currently supports EGP.</summary>
    [Required]
    public required string Currency { get; init; }

    /// <summary>Unique idempotency key for this registration request.</summary>
    public required Guid RegistrationOperationId { get; init; }

    /// <summary>Mobile number used for payment-failure SMS notifications, in E.164 format.</summary>
    [Required]
    [RegularExpression(@"^\+[1-9][0-9]{7,14}$")]
    [MaxLength(32)]
    public required string MobileNumber { get; init; }

    /// <summary>Optional email address used for payment notifications.</summary>
    [EmailAddress]
    [MaxLength(320)]
    public string? EmailAddress { get; init; }
}

/// <summary>Request body for updating the authenticated customer's mobile number.</summary>
public sealed record UpdateCustomerMobileNumberApiRequest
{
    /// <summary>New mobile number used for payment-failure SMS notifications, in E.164 format.</summary>
    [Required]
    [RegularExpression(@"^\+[1-9][0-9]{7,14}$")]
    [MaxLength(32)]
    public required string MobileNumber { get; init; }
}

/// <summary>Request body for updating or clearing the authenticated customer's email address.</summary>
public sealed record UpdateCustomerEmailAddressApiRequest
{
    /// <summary>Email address used for automatic payment notifications; null or empty clears it.</summary>
    [EmailAddress]
    [MaxLength(320)]
    public string? EmailAddress { get; init; }
}

/// <summary>Request body containing an audit reason.</summary>
public sealed record ReasonApiRequest
{
    /// <summary>Reason for the requested account or refund action.</summary>
    [Required]
    public required string Reason { get; init; }
}

/// <summary>Request body for blocking a customer account.</summary>
public sealed record BlockAccountApiRequest
{
    /// <summary>Reason for blocking the account.</summary>
    [Required]
    public required string Reason { get; init; }

    /// <summary>Optional expiration time for the block.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }
}

/// <summary>Request body for requesting a refund.</summary>
public sealed record RefundRequestApiRequest
{
    /// <summary>Completed payment to request a refund for.</summary>
    public required Guid PaymentId { get; init; }

    /// <summary>Reason for the refund request.</summary>
    [Required]
    public required string Reason { get; init; }
}

/// <summary>Request body for approving a pending refund.</summary>
public sealed record ApproveRefundApiRequest
{
    /// <summary>Reason for approving the refund.</summary>
    [Required]
    public required string Reason { get; init; }
}

/// <summary>Request body for a simulated card top-up; no card data is accepted.</summary>
public sealed record SimulatedCardTopUpApiRequest
{
    /// <summary>Positive top-up amount in major currency units.</summary>
    public required decimal Amount { get; init; }

    /// <summary>Wallet currency. PayLink currently supports EGP.</summary>
    [Required]
    public required string Currency { get; init; }

    /// <summary>Reason recorded with the simulated top-up.</summary>
    [Required]
    public required string Reason { get; init; }

    /// <summary>Idempotency key for the top-up operation.</summary>
    public required Guid OperationId { get; init; }
}

/// <summary>Request body for an authenticated agent cash top-up.</summary>
public sealed record AgentCashTopUpApiRequest
{
    /// <summary>Positive cash amount in major currency units.</summary>
    public required decimal Amount { get; init; }

    /// <summary>Wallet currency. PayLink currently supports EGP.</summary>
    [Required]
    public required string Currency { get; init; }

    /// <summary>Reason recorded with the cash top-up.</summary>
    [Required]
    public required string Reason { get; init; }

    /// <summary>Idempotency key for the top-up operation.</summary>
    public required Guid OperationId { get; init; }
}

/// <summary>Customer, account, and wallet identifiers returned after registration.</summary>
public sealed record CustomerRegistrationApiResponse(
    Guid CustomerId,
    Guid AccountId,
    Guid WalletId,
    string VerificationLevel);

/// <summary>Customer information returned by account reads and verification upgrades.</summary>
public sealed record CustomerInformationApiResponse(
    Guid CustomerId,
    string Name,
    string VerificationLevel,
    bool IsBlocked,
    DateTimeOffset RegisteredAt,
    string? MobileNumber,
    string? EmailAddress);

/// <summary>Account block state returned after an administrative action.</summary>
public sealed record AccountStatusApiResponse(
    Guid AccountId,
    Guid CustomerId,
    bool IsBlocked);

/// <summary>Available and held wallet balances derived from ledger entries.</summary>
public sealed record WalletBalanceApiResponse(
    Guid WalletId,
    decimal AvailableBalance,
    decimal HeldBalance,
    string Currency);

/// <summary>One wallet ledger movement.</summary>
public sealed record WalletTransactionApiResponse(
    Guid Id,
    Guid WalletId,
    string Type,
    decimal Amount,
    string Currency,
    string Reason,
    DateTimeOffset CreatedAt,
    Guid? PaymentId,
    Guid? HoldId,
    Guid? OperationId);

/// <summary>Refund request state and associated payment details.</summary>
public sealed record RefundApiResponse(
    Guid RefundRequestId,
    Guid PaymentId,
    decimal Amount,
    string Status,
    Guid RequestedBy,
    Guid? ApprovedBy,
    Guid? DecidedBy,
    DateTimeOffset? DecidedAt,
    string Reason);

/// <summary>Result of a simulated card top-up; no real card processor is contacted.</summary>
public sealed record SimulatedCardTopUpApiResponse(
    WalletTransactionApiResponse Transaction,
    bool IsSimulated,
    string Notice);

/// <summary>Updated values for one payment-limit verification level.</summary>
public sealed record UpdatePaymentLimitRuleApiRequest
{
    /// <summary>Minimum permitted single payment in EGP.</summary>
    public required decimal MinPayment { get; init; }

    /// <summary>Maximum permitted single payment in EGP.</summary>
    public required decimal MaxPayment { get; init; }

    /// <summary>Maximum total payment amount per day in EGP.</summary>
    public required decimal DailyLimit { get; init; }

    /// <summary>Reason recorded in the administrator audit log.</summary>
    [Required]
    public required string Reason { get; init; }
}

/// <summary>Persisted payment limits for one verification level.</summary>
public sealed record PaymentLimitRuleApiResponse(
    Guid Id,
    string VerificationLevel,
    decimal MinPayment,
    decimal MaxPayment,
    decimal DailyLimit);

/// <summary>Paginated customer directory returned to authorized staff.</summary>
public sealed record CustomerListPageApiResponse(
    int Page,
    int PageSize,
    int TotalCount,
    IReadOnlyList<CustomerInformationApiResponse> Items);

/// <summary>Paginated refund request result.</summary>
public sealed record RefundRequestPageApiResponse(
    int Page,
    int PageSize,
    int TotalCount,
    IReadOnlyList<RefundApiResponse> Items);

/// <summary>Redacted administrative audit event.</summary>
public sealed record AuditLogApiResponse(
    Guid Id,
    Guid ActorUserId,
    string ActorName,
    DateTimeOffset At,
    string Action,
    string EntityType,
    Guid EntityId,
    string Reason);

/// <summary>Paginated audit log search result.</summary>
public sealed record AuditLogPageApiResponse(
    int Page,
    int PageSize,
    int TotalCount,
    IReadOnlyList<AuditLogApiResponse> Items);
