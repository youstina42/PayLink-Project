using PayLink.Api.Modules.AccountsAndWallet.Application.DTOs;

namespace PayLink.Api.Modules.AccountsAndWallet.Application.Interfaces;

public interface IAccountsAndWalletService
{
    Task<CustomerRegistrationDto> RegisterCustomerAsync(
        RegisterCustomerRequest request,
        CancellationToken cancellationToken = default);

    Task UpdateCustomerMobileNumberAsync(
        UpdateCustomerMobileNumberRequest request,
        CancellationToken cancellationToken = default);

    Task UpdateCustomerEmailAddressAsync(
        UpdateCustomerEmailAddressRequest request,
        CancellationToken cancellationToken = default);

    Task<CustomerInformationDto?> GetCustomerAsync(
        Guid customerId,
        CancellationToken cancellationToken = default);

    Task<CustomerListPageDto> GetCustomersAsync(
        Guid actorUserId,
        int page,
        int pageSize,
        string? search,
        string? verificationLevel,
        CancellationToken cancellationToken = default);

    Task<CustomerInformationDto> UpgradeVerificationAsync(
        UpgradeVerificationRequest request,
        CancellationToken cancellationToken = default);

    Task<AccountStatusDto> BlockAccountAsync(
        AccountBlockRequest request,
        CancellationToken cancellationToken = default);

    Task<AccountStatusDto> UnblockAccountAsync(
        AccountBlockRequest request,
        CancellationToken cancellationToken = default);

    Task<WalletBalanceDto> GetWalletBalanceAsync(
        Guid customerId,
        CancellationToken cancellationToken = default);

    Task ValidatePaymentAsync(
        PaymentLimitCheckRequest request,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PaymentLimitRuleDto>> GetPaymentLimitRulesAsync(
        Guid actorUserId,
        CancellationToken cancellationToken = default);

    Task<PaymentLimitRuleDto> UpdatePaymentLimitRuleAsync(
        UpdatePaymentLimitRuleRequest request,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<WalletTransactionDto>> GetTransactionHistoryAsync(
        Guid customerId,
        CancellationToken cancellationToken = default);

    Task<WalletTransactionDto> CreditWalletAsync(
        CreditWalletRequest request,
        CancellationToken cancellationToken = default);

    Task<FundsHoldDto> HoldFundsAsync(
        HoldFundsRequest request,
        CancellationToken cancellationToken = default);

    Task<WalletTransactionDto> ReleaseFundsAsync(
        Guid holdId,
        Guid actorUserId,
        string reason,
        CancellationToken cancellationToken = default);

    Task<WalletTransactionDto> CaptureFundsAsync(
        Guid holdId,
        Guid actorUserId,
        string reason,
        CancellationToken cancellationToken = default);

    Task<WalletTransactionDto> TopUpByCardAsync(
        TopUpWalletRequest request,
        CancellationToken cancellationToken = default);

    Task<WalletTransactionDto> TopUpByAgentCashAsync(
        AgentCashTopUpRequest request,
        CancellationToken cancellationToken = default);

    Task<WalletTransactionDto?> ProcessPaymentOutcomeAsync(
        PaymentOutcomeRequest request,
        CancellationToken cancellationToken = default);

    Task<RefundRequestDto> RequestRefundAsync(
        RefundRequestCommand request,
        CancellationToken cancellationToken = default);

    Task<RefundRequestDto> ApproveRefundAsync(
        ApproveRefundCommand request,
        CancellationToken cancellationToken = default);

    Task<RefundRequestDto> RejectRefundAsync(
        RejectRefundCommand request,
        CancellationToken cancellationToken = default);

    Task<RefundRequestPageDto> GetCustomerRefundRequestsAsync(
        Guid customerId,
        Guid actorUserId,
        int page,
        int pageSize,
        string? status,
        CancellationToken cancellationToken = default);

    Task<RefundRequestPageDto> GetStaffRefundRequestsAsync(
        Guid actorUserId,
        int page,
        int pageSize,
        string? status,
        CancellationToken cancellationToken = default);

    Task<RefundRequestDto?> GetRefundRequestAsync(
        Guid refundRequestId,
        Guid actorUserId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AuditLogDto>> GetAuditTrailAsync(
        Guid entityId,
        CancellationToken cancellationToken = default);

    Task<AuditLogPageDto> GetAuditLogsAsync(
        Guid actorUserId,
        int page,
        int pageSize,
        Guid? filterActorId,
        string? action,
        string? entityType,
        Guid? entityId,
        DateTime? fromUtc,
        DateTime? toUtc,
        CancellationToken cancellationToken = default);
}
