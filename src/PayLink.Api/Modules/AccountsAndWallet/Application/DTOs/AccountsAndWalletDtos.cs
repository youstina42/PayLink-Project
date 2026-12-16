using PayLink.Api.Modules.AccountsAndWallet.Domain;

namespace PayLink.Api.Modules.AccountsAndWallet.Application.DTOs;

/// <summary>Details required to register a customer.</summary>
/// <param name="RegistrationOperationId">
/// Idempotency key for this registration request; it is not a customer identity.
/// </param>
public sealed record RegisterCustomerRequest(
    string Name,
    string Password,
    string Currency,
    Guid RegistrationOperationId,
    string MobileNumber,
    string? EmailAddress = null);

public sealed record UpdateCustomerMobileNumberRequest(
    Guid CustomerId,
    string MobileNumber);

public sealed record UpdateCustomerEmailAddressRequest(
    Guid CustomerId,
    string? EmailAddress);

public sealed record CustomerRegistrationDto(
    Guid CustomerId,
    Guid AccountId,
    Guid WalletId,
    VerificationLevel VerificationLevel);

public sealed record CustomerInformationDto(
    Guid CustomerId,
    string Name,
    VerificationLevel VerificationLevel,
    bool IsBlocked,
    DateTime RegisteredAt,
    string? MobileNumber,
    string? EmailAddress);

public sealed record CustomerListPageDto(
    int Page,
    int PageSize,
    int TotalCount,
    IReadOnlyList<CustomerInformationDto> Items);

public sealed record UpgradeVerificationRequest(
    Guid CustomerId,
    Guid ActorUserId,
    string Reason);

public sealed record AccountStatusDto(
    Guid AccountId,
    Guid CustomerId,
    bool IsBlocked);

public sealed record AccountBlockRequest(
    Guid CustomerId,
    Guid ActorUserId,
    string Reason,
    DateTime? ExpiresAt = null);

public sealed record WalletBalanceDto(
    Guid WalletId,
    decimal AvailableBalance,
    decimal HeldBalance,
    string Currency);

public sealed record WalletTransactionDto(
    Guid Id,
    Guid WalletId,
    LedgerEntryType Type,
    decimal Amount,
    string Currency,
    string Reason,
    DateTime CreatedAt,
    Guid? PaymentId,
    Guid? HoldId,
    Guid? OperationId);

public sealed record CreditWalletRequest(
    Guid CustomerId,
    Guid ActorUserId,
    decimal Amount,
    string Currency,
    string Reason,
    Guid OperationId,
    Guid? PaymentId = null);

public sealed record HoldFundsRequest(
    Guid CustomerId,
    Guid PaymentId,
    Guid ActorUserId,
    decimal Amount,
    string Currency,
    string Reason);

public sealed record FundsHoldDto(
    Guid HoldId,
    Guid PaymentId,
    decimal Amount,
    string Status,
    DateTime CreatedAt);

public sealed record TopUpWalletRequest(
    Guid CustomerId,
    Guid ActorUserId,
    decimal Amount,
    string Currency,
    string Reason,
    Guid OperationId);

public sealed record AgentCashTopUpRequest(
    Guid CustomerId,
    Guid AgentId,
    decimal Amount,
    string Currency,
    string Reason,
    Guid OperationId);

public sealed record PaymentOutcomeRequest(
    Guid PaymentId,
    Guid ActorUserId,
    PaymentOutcome Outcome,
    string Reason);

public sealed record RefundRequestCommand(
    Guid CustomerId,
    Guid PaymentId,
    Guid ActorUserId,
    string Reason);

public sealed record ApproveRefundCommand(
    Guid RefundRequestId,
    Guid ApproverUserId,
    string Reason);

public sealed record RejectRefundCommand(
    Guid RefundRequestId,
    Guid RejectorUserId,
    string Reason);

public sealed record RefundRequestDto(
    Guid RefundRequestId,
    Guid PaymentId,
    decimal Amount,
    RefundStatus Status,
    Guid RequestedBy,
    Guid? ApprovedBy,
    Guid? DecidedBy,
    DateTime? DecidedAt,
    string Reason);

public sealed record RefundRequestPageDto(
    int Page,
    int PageSize,
    int TotalCount,
    IReadOnlyList<RefundRequestDto> Items);

public sealed record AuditLogDto(
    Guid Id,
    Guid ActorUserId,
    DateTime At,
    string Action,
    string EntityType,
    Guid EntityId,
    string Reason,
    string? OldValue,
    string? NewValue);

public sealed record AuditLogListItemDto(
    Guid Id,
    Guid ActorUserId,
    string ActorName,
    DateTime At,
    string Action,
    string EntityType,
    Guid EntityId,
    string Reason);

public sealed record AuditLogPageDto(
    int Page,
    int PageSize,
    int TotalCount,
    IReadOnlyList<AuditLogListItemDto> Items);

public sealed record PaymentLimitCheckRequest(
    Guid CustomerId,
    decimal Amount,
    DateTime? AtUtc = null);

public sealed record PaymentLimitRuleDto(
    Guid Id,
    VerificationLevel VerificationLevel,
    decimal MinPayment,
    decimal MaxPayment,
    decimal DailyLimit);

public sealed record UpdatePaymentLimitRuleRequest(
    VerificationLevel VerificationLevel,
    Guid ActorUserId,
    decimal MinPayment,
    decimal MaxPayment,
    decimal DailyLimit,
    string Reason);
