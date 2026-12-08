using Microsoft.EntityFrameworkCore;
using PayLink.Api.Data;
using PayLink.Api.Modules.AccountsAndWallet.Application.DTOs;
using PayLink.Api.Modules.AccountsAndWallet.Application.Services;
using PayLink.Api.Modules.AccountsAndWallet.Domain;
using PayLink.Api.Modules.AccountsAndWallet.Infrastructure.Persistence;

namespace PayLink.Tests;

public sealed class AccountsAndWalletServiceTests : IDisposable
{
    private readonly DbContextOptions<PayLinkDbContext> _dbOptions;
    private readonly PayLinkDbContext _dbContext;
    private readonly AccountsAndWalletService _service;

    public AccountsAndWalletServiceTests()
    {
        _dbOptions = new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseInMemoryDatabase($"AccountsAndWallet-{Guid.NewGuid():N}")
            .Options;
        _dbContext = new PayLinkDbContext(_dbOptions);
        _service = CreateService(_dbContext);
    }

    [Fact]
    public async Task Registration_creates_a_basic_customer_and_wallet()
    {
        var result = await _service.RegisterCustomerAsync(
            new RegisterCustomerRequest("Customer", "test-password"));

        Assert.NotEqual(Guid.Empty, result.CustomerId);
        Assert.NotEqual(Guid.Empty, result.AccountId);
        Assert.NotEqual(Guid.Empty, result.WalletId);
        Assert.Equal(VerificationLevel.Basic, result.VerificationLevel);
    }

    [Fact]
    public async Task Registration_rejects_invalid_details()
    {
        await Assert.ThrowsAsync<ArgumentException>(() =>
            _service.RegisterCustomerAsync(new RegisterCustomerRequest("", "")));
    }

    [Fact]
    public async Task Registration_rejects_a_duplicate_customer()
    {
        var request = new RegisterCustomerRequest("Customer", "test-password");
        await _service.RegisterCustomerAsync(request);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.RegisterCustomerAsync(request));
    }

    [Fact]
    public async Task Customer_can_be_upgraded_from_basic_to_verified()
    {
        var customer = await CreateCustomerAsync();
        var result = await _service.UpgradeVerificationAsync(
            new UpgradeVerificationRequest(customer.UserId, customer.UserId, "Verification approved"));

        Assert.Equal(VerificationLevel.Verified, result.VerificationLevel);
    }

    [Fact]
    public async Task Account_can_be_blocked_and_unblocked_with_a_reason()
    {
        var customer = await CreateCustomerAsync();

        var blocked = await _service.BlockAccountAsync(
            new AccountBlockRequest(customer.UserId, customer.UserId, "Investigation"));
        var unblocked = await _service.UnblockAccountAsync(
            new AccountBlockRequest(customer.UserId, customer.UserId, "Investigation complete"));

        Assert.True(blocked.IsBlocked);
        Assert.False(unblocked.IsBlocked);
    }

    [Fact]
    public async Task Blocking_an_account_requires_a_reason()
    {
        var customer = await CreateCustomerAsync();

        await Assert.ThrowsAsync<ArgumentException>(() =>
            _service.BlockAccountAsync(new AccountBlockRequest(customer.UserId, customer.UserId, "")));
    }

    [Fact]
    public async Task Customer_information_can_be_retrieved()
    {
        var customer = await CreateCustomerAsync();

        var result = await _service.GetCustomerAsync(customer.UserId);

        Assert.NotNull(result);
        Assert.Equal(customer.UserId, result.CustomerId);
    }

    [Fact]
    public async Task Wallet_balances_are_derived_from_ledger_entries()
    {
        var customer = await CreateCustomerAsync();
        var payment = await CreatePaymentAsync(customer.UserId);
        await AccountsAndWalletTestData.AddCreditAsync(_dbContext, customer.WalletId, 120m);
        await AccountsAndWalletTestData.CreateActiveHoldAsync(
            _dbContext, customer.WalletId, payment.Id, 30m);

        var balance = await _service.GetWalletBalanceAsync(customer.UserId);

        Assert.Equal(90m, balance.AvailableBalance);
        Assert.Equal(30m, balance.HeldBalance);
    }

    [Fact]
    public async Task Wallet_transaction_history_lists_ledger_movements()
    {
        var customer = await CreateCustomerAsync();
        await AccountsAndWalletTestData.AddCreditAsync(_dbContext, customer.WalletId, 250m);

        var history = await _service.GetTransactionHistoryAsync(customer.UserId);

        Assert.NotEmpty(history);
        Assert.Contains(history, transaction => transaction.Type == LedgerEntryType.Credit);
    }

    [Fact]
    public async Task Credit_creates_a_ledger_entry_and_audit_record()
    {
        var customer = await CreateCustomerAsync();
        var request = CreditRequest(customer.UserId, 50m);

        var transaction = await _service.CreditWalletAsync(request);
        var audit = await _service.GetAuditTrailAsync(transaction.Id);

        Assert.Equal(LedgerEntryType.Credit, transaction.Type);
        Assert.Equal(request.Amount, transaction.Amount);
        Assert.Contains(audit, entry => entry.ActorUserId == request.ActorUserId);
        Assert.Contains(audit, entry => entry.Reason == request.Reason);
    }

    [Fact]
    public async Task Credit_ledger_entry_is_associated_with_its_payment_and_operation()
    {
        var customer = await CreateCustomerAsync();
        var payment = await CreatePaymentAsync(customer.UserId);
        var request = CreditRequest(customer.UserId, 50m) with { PaymentId = payment.Id };

        var transaction = await _service.CreditWalletAsync(request);

        Assert.Equal(payment.Id, transaction.PaymentId);
        Assert.Equal(request.OperationId, transaction.OperationId);
    }

    [Fact]
    public async Task Credit_rejects_zero_or_negative_amounts()
    {
        var customer = await CreateCustomerAsync();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            _service.CreditWalletAsync(CreditRequest(customer.UserId, 0m)));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            _service.CreditWalletAsync(CreditRequest(customer.UserId, -1m)));
    }

    [Fact]
    public async Task Duplicate_credit_operation_does_not_create_a_second_movement()
    {
        var customer = await CreateCustomerAsync();
        var request = CreditRequest(customer.UserId, 75m);
        await _service.CreditWalletAsync(request);

        var repeated = await _service.CreditWalletAsync(request);

        Assert.Equal(request.OperationId, repeated.OperationId);
        Assert.Equal(75m, (await _service.GetWalletBalanceAsync(customer.UserId)).AvailableBalance);
    }

    [Fact]
    public async Task Holding_funds_moves_them_from_available_to_held_balance()
    {
        var customer = await CreateCustomerAsync();
        var payment = await CreatePaymentAsync(customer.UserId);
        await AccountsAndWalletTestData.AddCreditAsync(_dbContext, customer.WalletId, 100m);

        var hold = await _service.HoldFundsAsync(HoldRequest(customer, payment.Id, 40m));
        var balance = await _service.GetWalletBalanceAsync(customer.UserId);

        Assert.Equal("ACTIVE", hold.Status);
        Assert.Equal(60m, balance.AvailableBalance);
        Assert.Equal(40m, balance.HeldBalance);
    }

    [Fact]
    public async Task Holding_more_than_an_existing_wallet_balance_is_rejected()
    {
        var customer = await CreateCustomerAsync();
        var payment = await CreatePaymentAsync(customer.UserId);

        await Assert.ThrowsAsync<InsufficientFundsException>(() =>
            _service.HoldFundsAsync(HoldRequest(customer, payment.Id, 1m)));
    }

    [Fact]
    public async Task Duplicate_hold_for_a_payment_does_not_hold_funds_twice()
    {
        var customer = await CreateCustomerAsync();
        var payment = await CreatePaymentAsync(customer.UserId);
        var request = HoldRequest(customer, payment.Id, 20m);
        await AccountsAndWalletTestData.AddCreditAsync(_dbContext, customer.WalletId, 100m);
        var firstHold = await _service.HoldFundsAsync(request);

        var repeatedHold = await _service.HoldFundsAsync(request);

        Assert.Equal(firstHold.HoldId, repeatedHold.HoldId);
        Assert.Equal(80m, (await _service.GetWalletBalanceAsync(customer.UserId)).AvailableBalance);
    }

    [Fact]
    public async Task Confirmed_payment_failure_releases_held_funds()
    {
        var customer = await CreateCustomerAsync();
        var payment = await CreatePaymentAsync(customer.UserId, "Unknown");
        await AccountsAndWalletTestData.AddCreditAsync(_dbContext, customer.WalletId, 100m);
        await AccountsAndWalletTestData.CreateActiveHoldAsync(
            _dbContext, customer.WalletId, payment.Id, 40m);

        var movement = await _service.ProcessPaymentOutcomeAsync(
            new PaymentOutcomeRequest(payment.Id, customer.UserId, PaymentOutcome.ConfirmedFailure, "Biller declined"));

        Assert.NotNull(movement);
        Assert.Equal(LedgerEntryType.Release, movement.Type);
    }

    [Fact]
    public async Task Unknown_payment_does_not_release_held_funds()
    {
        var customer = await CreateCustomerAsync();
        var payment = await CreatePaymentAsync(customer.UserId, "Unknown");
        await AccountsAndWalletTestData.AddCreditAsync(_dbContext, customer.WalletId, 100m);
        await AccountsAndWalletTestData.CreateActiveHoldAsync(
            _dbContext, customer.WalletId, payment.Id, 40m);
        var before = await _service.GetWalletBalanceAsync(customer.UserId);

        var movement = await _service.ProcessPaymentOutcomeAsync(
            new PaymentOutcomeRequest(payment.Id, customer.UserId, PaymentOutcome.Unknown, "Outcome is uncertain"));
        var after = await _service.GetWalletBalanceAsync(customer.UserId);

        Assert.Null(movement);
        Assert.Equal(before, after);
    }

    [Fact]
    public async Task Releasing_the_same_hold_twice_does_not_duplicate_the_ledger_entry()
    {
        var customer = await CreateCustomerAsync();
        var payment = await CreatePaymentAsync(customer.UserId);
        await AccountsAndWalletTestData.AddCreditAsync(_dbContext, customer.WalletId, 50m);
        var hold = await AccountsAndWalletTestData.CreateActiveHoldAsync(
            _dbContext, customer.WalletId, payment.Id, 20m);

        var firstRelease = await _service.ReleaseFundsAsync(
            hold.Id, customer.UserId, "Confirmed failure");
        var repeatedRelease = await _service.ReleaseFundsAsync(
            hold.Id, customer.UserId, "Duplicate callback");

        Assert.Equal(firstRelease.Id, repeatedRelease.Id);
    }

    [Fact]
    public async Task Capturing_a_hold_records_a_capture_ledger_entry()
    {
        var customer = await CreateCustomerAsync();
        var payment = await CreatePaymentAsync(customer.UserId, "Completed");
        await AccountsAndWalletTestData.AddCreditAsync(_dbContext, customer.WalletId, 50m);
        var hold = await AccountsAndWalletTestData.CreateActiveHoldAsync(
            _dbContext, customer.WalletId, payment.Id, 20m);

        var movement = await _service.CaptureFundsAsync(hold.Id, customer.UserId, "Payment completed");

        Assert.Equal(LedgerEntryType.Capture, movement.Type);
    }

    [Fact]
    public async Task Simulated_card_top_up_credits_an_existing_wallet()
    {
        var customer = await CreateCustomerAsync();

        var result = await _service.TopUpByCardAsync(TopUpRequest(customer.UserId, 500m));

        Assert.Equal(LedgerEntryType.Credit, result.Type);
        Assert.Equal(500m, result.Amount);
    }

    [Fact]
    public async Task Agent_cash_top_up_uses_existing_customer_and_agent_fixtures()
    {
        var customer = await CreateCustomerAsync();
        var agent = await AccountsAndWalletTestData.CreateAgentAsync(_dbContext);
        var request = new AgentCashTopUpRequest(
            customer.UserId, agent.UserId, 200m, "EGP", "Cash received", Guid.NewGuid());

        var result = await _service.TopUpByAgentCashAsync(request);

        Assert.Equal(LedgerEntryType.Credit, result.Type);
        Assert.Equal(200m, result.Amount);
    }

    [Fact]
    public async Task Refund_request_is_allowed_only_for_a_completed_payment()
    {
        var customer = await CreateCustomerAsync();
        var completedPayment = await CreatePaymentAsync(customer.UserId, "Completed");
        var unknownPayment = await CreatePaymentAsync(customer.UserId, "Unknown");
        var request = new RefundRequestCommand(
            customer.UserId, completedPayment.Id, customer.UserId, "Incorrect bill payment");

        var refund = await _service.RequestRefundAsync(request);

        Assert.Equal(RefundStatus.Pending, refund.Status);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.RequestRefundAsync(request with { PaymentId = unknownPayment.Id }));
    }

    [Fact]
    public async Task Approved_refund_credits_the_wallet_and_is_audited()
    {
        var customer = await CreateCustomerAsync();
        var approver = await CreateCustomerAsync();
        var payment = await CreatePaymentAsync(customer.UserId, "Completed");
        var pendingRefund = await AccountsAndWalletTestData.CreatePendingRefundAsync(
            _dbContext, payment.Id, customer.UserId);
        var command = new ApproveRefundCommand(pendingRefund.Id, approver.UserId, "Approved");

        var refund = await _service.ApproveRefundAsync(command);
        var audit = await _service.GetAuditTrailAsync(refund.RefundRequestId);

        Assert.Equal(RefundStatus.Approved, refund.Status);
        Assert.Equal(command.ApproverUserId, refund.ApprovedBy);
        Assert.Contains(audit, entry => entry.ActorUserId == command.ApproverUserId);
    }

    [Fact]
    public async Task A_refund_cannot_be_approved_more_than_once()
    {
        var customer = await CreateCustomerAsync();
        var approver = await CreateCustomerAsync();
        var payment = await CreatePaymentAsync(customer.UserId, "Completed");
        var pendingRefund = await AccountsAndWalletTestData.CreatePendingRefundAsync(
            _dbContext, payment.Id, customer.UserId);
        var command = new ApproveRefundCommand(pendingRefund.Id, approver.UserId, "Approved");
        await _service.ApproveRefundAsync(command);

        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.ApproveRefundAsync(command));
    }

    [Fact]
    public async Task Audit_entry_records_actor_timestamp_reason_and_details()
    {
        var customer = await CreateCustomerAsync();
        var request = CreditRequest(customer.UserId, 15m);
        var transaction = await _service.CreditWalletAsync(request);

        var entry = Assert.Single(await _service.GetAuditTrailAsync(transaction.Id));

        Assert.Equal(request.ActorUserId, entry.ActorUserId);
        Assert.NotEqual(default, entry.At);
        Assert.Equal(request.Reason, entry.Reason);
        Assert.Equal(transaction.Id, entry.EntityId);
    }

    [Fact]
    public async Task Concurrent_holds_use_independent_contexts_and_never_make_balance_negative()
    {
        var customer = await CreateCustomerAsync();
        await AccountsAndWalletTestData.AddCreditAsync(_dbContext, customer.WalletId, 100m);
        var payments = new List<Guid>();
        for (var index = 0; index < 10; index++)
        {
            payments.Add((await CreatePaymentAsync(customer.UserId)).Id);
        }

        var outcomes = await Task.WhenAll(payments.Select(async paymentId =>
        {
            await using var context = new PayLinkDbContext(_dbOptions);
            var service = CreateService(context);
            try
            {
                await service.HoldFundsAsync(HoldRequest(customer, paymentId, 15m));
                return true;
            }
            catch (InsufficientFundsException)
            {
                return false;
            }
        }));

        var balance = await _service.GetWalletBalanceAsync(customer.UserId);
        Assert.Equal(6, outcomes.Count(held => held));
        Assert.True(balance.AvailableBalance >= 0m);
        Assert.True(balance.HeldBalance <= 100m);
    }

    private async Task<CustomerFixture> CreateCustomerAsync() =>
        await AccountsAndWalletTestData.CreateCustomerAsync(_dbContext);

    private async Task<PaymentFixture> CreatePaymentAsync(Guid customerId, string state = "FundsHeld") =>
        await AccountsAndWalletTestData.CreatePaymentAsync(_dbContext, customerId, state);

    private static AccountsAndWalletService CreateService(PayLinkDbContext dbContext) =>
        new(new EfAccountsAndWalletRepository(dbContext));

    private static CreditWalletRequest CreditRequest(Guid customerId, decimal amount) =>
        new(customerId, customerId, amount, "EGP", "Test credit", Guid.NewGuid());

    private static HoldFundsRequest HoldRequest(CustomerFixture customer, Guid paymentId, decimal amount) =>
        new(customer.UserId, paymentId, customer.UserId, amount, "EGP", "Test hold");

    private static TopUpWalletRequest TopUpRequest(Guid customerId, decimal amount) =>
        new(customerId, customerId, amount, "EGP", "Card top-up", Guid.NewGuid());

    public void Dispose() => _dbContext.Dispose();
}
