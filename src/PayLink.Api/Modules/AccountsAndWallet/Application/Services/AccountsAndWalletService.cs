using PayLink.Api.Modules.AccountsAndWallet.Application.DTOs;
using PayLink.Api.Modules.AccountsAndWallet.Application.Interfaces;

namespace PayLink.Api.Modules.AccountsAndWallet.Application.Services;

public sealed class AccountsAndWalletService : IAccountsAndWalletService
{
    private readonly IAccountsAndWalletRepository _repository;

    public AccountsAndWalletService(IAccountsAndWalletRepository repository)
    {
        _repository = repository;
    }

    private NotImplementedException NotImplemented() =>
        new($"Accounts and wallet behavior is not implemented ({_repository.GetType().Name}).");

    public Task<CustomerRegistrationDto> RegisterCustomerAsync(
        RegisterCustomerRequest request,
        CancellationToken cancellationToken = default) =>
        throw NotImplemented();

    public Task<CustomerInformationDto?> GetCustomerAsync(
        Guid customerId,
        CancellationToken cancellationToken = default) =>
        throw NotImplemented();

    public Task<CustomerInformationDto> UpgradeVerificationAsync(
        UpgradeVerificationRequest request,
        CancellationToken cancellationToken = default) =>
        throw NotImplemented();

    public Task<AccountStatusDto> BlockAccountAsync(
        AccountBlockRequest request,
        CancellationToken cancellationToken = default) =>
        throw NotImplemented();

    public Task<AccountStatusDto> UnblockAccountAsync(
        AccountBlockRequest request,
        CancellationToken cancellationToken = default) =>
        throw NotImplemented();

    public Task<WalletBalanceDto> GetWalletBalanceAsync(
        Guid customerId,
        CancellationToken cancellationToken = default) =>
        throw NotImplemented();

    public Task<IReadOnlyList<WalletTransactionDto>> GetTransactionHistoryAsync(
        Guid customerId,
        CancellationToken cancellationToken = default) =>
        throw NotImplemented();

    public Task<WalletTransactionDto> CreditWalletAsync(
        CreditWalletRequest request,
        CancellationToken cancellationToken = default) =>
        throw NotImplemented();

    public Task<FundsHoldDto> HoldFundsAsync(
        HoldFundsRequest request,
        CancellationToken cancellationToken = default) =>
        throw NotImplemented();

    public Task<WalletTransactionDto> ReleaseFundsAsync(
        Guid holdId,
        Guid actorUserId,
        string reason,
        CancellationToken cancellationToken = default) =>
        throw NotImplemented();

    public Task<WalletTransactionDto> CaptureFundsAsync(
        Guid holdId,
        Guid actorUserId,
        string reason,
        CancellationToken cancellationToken = default) =>
        throw NotImplemented();

    public Task<WalletTransactionDto> TopUpByCardAsync(
        TopUpWalletRequest request,
        CancellationToken cancellationToken = default) =>
        throw NotImplemented();

    public Task<WalletTransactionDto> TopUpByAgentCashAsync(
        AgentCashTopUpRequest request,
        CancellationToken cancellationToken = default) =>
        throw NotImplemented();

    public Task<WalletTransactionDto?> ProcessPaymentOutcomeAsync(
        PaymentOutcomeRequest request,
        CancellationToken cancellationToken = default) =>
        throw NotImplemented();

    public Task<RefundRequestDto> RequestRefundAsync(
        RefundRequestCommand request,
        CancellationToken cancellationToken = default) =>
        throw NotImplemented();

    public Task<RefundRequestDto> ApproveRefundAsync(
        ApproveRefundCommand request,
        CancellationToken cancellationToken = default) =>
        throw NotImplemented();

    public Task<IReadOnlyList<AuditLogDto>> GetAuditTrailAsync(
        Guid entityId,
        CancellationToken cancellationToken = default) =>
        throw NotImplemented();
}
