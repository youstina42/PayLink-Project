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
    private readonly TestAccountsAndWalletActorContext _actorContext = new();
    private readonly AccountsAndWalletService _service;

    public AccountsAndWalletServiceTests()
    {
        _dbOptions = new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseInMemoryDatabase($"AccountsAndWallet-{Guid.NewGuid():N}")
            .Options;
        _dbContext = new PayLinkDbContext(_dbOptions);
        _service = CreateService(_dbContext, _actorContext);
    }

    [Fact]
    public async Task Registration_creates_a_basic_customer_and_wallet()
    {
        var result = await _service.RegisterCustomerAsync(
            RegistrationRequest());

        Assert.NotEqual(Guid.Empty, result.CustomerId);
        Assert.NotEqual(Guid.Empty, result.AccountId);
        Assert.NotEqual(Guid.Empty, result.WalletId);
        Assert.Equal(VerificationLevel.Basic, result.VerificationLevel);
        var customer = await _dbContext.Customers.SingleAsync(item => item.UserId == result.CustomerId);
        Assert.Equal("Basic", customer.VerificationLevel);
        Assert.Equal("+201000000001", customer.MobileNumber);
        Assert.True(await _dbContext.Accounts.AnyAsync(item =>
            item.Id == result.AccountId && item.CustomerId == result.CustomerId));
        Assert.True(await _dbContext.Wallets.AnyAsync(item =>
            item.Id == result.WalletId && item.OwnerUserId == result.CustomerId && item.Currency == "EGP"));
    }

    [Fact]
    public async Task Registration_persists_an_optional_email_address()
    {
        var result = await _service.RegisterCustomerAsync(
            RegistrationRequest() with
            {
                EmailAddress = "  mona@example.test  "
            });

        var customer = await _dbContext.Customers
            .SingleAsync(item => item.UserId == result.CustomerId);
        Assert.Equal("mona@example.test", customer.EmailAddress);
    }

    [Fact]
    public async Task Registration_rejects_an_invalid_email_address()
    {
        await Assert.ThrowsAsync<ArgumentException>(() =>
            _service.RegisterCustomerAsync(
                RegistrationRequest() with
                {
                    EmailAddress = "not-an-email"
                }));
    }

    [Fact]
    public async Task Registration_rejects_invalid_details()
    {
        await Assert.ThrowsAsync<ArgumentException>(() =>
            _service.RegisterCustomerAsync(
                new RegisterCustomerRequest("", "", "EGP", Guid.NewGuid(), "+201000000001")));
    }

    [Fact]
    public async Task Registration_requires_a_mobile_number()
    {
        await Assert.ThrowsAsync<ArgumentException>(() =>
            _service.RegisterCustomerAsync(
                new RegisterCustomerRequest(
                    "Customer",
                    "test-password",
                    "EGP",
                    Guid.NewGuid(),
                    null!)));
    }

    [Fact]
    public async Task Registration_rejects_a_mobile_number_outside_e164_format()
    {
        await Assert.ThrowsAsync<ArgumentException>(() =>
            _service.RegisterCustomerAsync(
                new RegisterCustomerRequest(
                    "Customer",
                    "test-password",
                    "EGP",
                    Guid.NewGuid(),
                    "123-4567")));
    }

    [Fact]
    public async Task Registration_rejects_unsupported_currency()
    {
        await Assert.ThrowsAsync<ArgumentException>(() =>
            _service.RegisterCustomerAsync(
                new RegisterCustomerRequest(
                    "Customer",
                    "test-password",
                    "USD",
                    Guid.NewGuid(),
                    "+201000000001")));
    }

    [Fact]
    public async Task Registration_rejects_reuse_of_a_registration_operation_id()
    {
        var request = RegistrationRequest();
        await _service.RegisterCustomerAsync(request);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.RegisterCustomerAsync(request));
    }

    [Fact]
    public async Task Customer_can_update_their_mobile_number()
    {
        var customer = await CreateCustomerAsync();

        await _service.UpdateCustomerMobileNumberAsync(
            new UpdateCustomerMobileNumberRequest(customer.UserId, "+201234567890"));

        var persisted = await _dbContext.Customers.SingleAsync(item => item.UserId == customer.UserId);
        Assert.Equal("+201234567890", persisted.MobileNumber);
        Assert.Contains(
            await _dbContext.AuditLogEntries.ToListAsync(),
            entry => entry.EntityId == customer.UserId &&
                     entry.Action == "CustomerMobileNumberUpdated" &&
                     entry.OldValue is null &&
                     entry.NewValue is null);
    }

    [Fact]
    public async Task Customer_can_update_or_clear_their_email_address()
    {
        var customer = await CreateCustomerAsync();

        await _service.UpdateCustomerEmailAddressAsync(
            new UpdateCustomerEmailAddressRequest(
                customer.UserId,
                "mona@example.test"));

        var updated = await _dbContext.Customers
            .SingleAsync(item => item.UserId == customer.UserId);
        Assert.Equal("mona@example.test", updated.EmailAddress);

        await _service.UpdateCustomerEmailAddressAsync(
            new UpdateCustomerEmailAddressRequest(customer.UserId, null));

        var cleared = await _dbContext.Customers
            .SingleAsync(item => item.UserId == customer.UserId);
        Assert.Null(cleared.EmailAddress);
    }

    [Fact]
    public async Task Customer_mobile_number_update_rejects_a_non_e164_value()
    {
        var customer = await CreateCustomerAsync();

        await Assert.ThrowsAsync<ArgumentException>(() =>
            _service.UpdateCustomerMobileNumberAsync(
                new UpdateCustomerMobileNumberRequest(customer.UserId, "123-4567")));

        var persisted = await _dbContext.Customers.SingleAsync(item => item.UserId == customer.UserId);
        Assert.Null(persisted.MobileNumber);
    }

    [Fact]
    public async Task Customer_cannot_update_another_customers_mobile_number()
    {
        var customer = await CreateCustomerAsync();
        var otherCustomer = await AccountsAndWalletTestData.CreateCustomerAsync(_dbContext);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            _service.UpdateCustomerMobileNumberAsync(
                new UpdateCustomerMobileNumberRequest(otherCustomer.UserId, "+201234567890")));

        var persisted = await _dbContext.Customers.SingleAsync(item => item.UserId == otherCustomer.UserId);
        Assert.Null(persisted.MobileNumber);
    }

    [Fact]
    public async Task Customer_can_be_upgraded_from_basic_to_verified()
    {
        var customer = await CreateCustomerAsync();
        var support = await CreateSupportActorAsync();
        var result = await _service.UpgradeVerificationAsync(
            new UpgradeVerificationRequest(customer.UserId, support, "Verification approved"));

        Assert.Equal(VerificationLevel.Verified, result.VerificationLevel);
    }

    [Fact]
    public async Task Verification_upgrade_rejects_an_unsupported_existing_level()
    {
        var customer = await CreateCustomerAsync();
        var support = await CreateSupportActorAsync();
        var persistedCustomer = await _dbContext.Customers
            .SingleAsync(item => item.UserId == customer.UserId);
        persistedCustomer.VerificationLevel = "Unrecognized";
        await _dbContext.SaveChangesAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.UpgradeVerificationAsync(
                new UpgradeVerificationRequest(customer.UserId, support, "Verification review")));

        Assert.Equal("Unrecognized", persistedCustomer.VerificationLevel);
    }

    [Fact]
    public async Task Customer_cannot_upgrade_their_own_verification_level()
    {
        var customer = await CreateCustomerAsync();

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            _service.UpgradeVerificationAsync(
                new UpgradeVerificationRequest(customer.UserId, customer.UserId, "Self-upgrade")));

        Assert.Equal("Basic", (await _dbContext.Customers
            .SingleAsync(item => item.UserId == customer.UserId)).VerificationLevel);
    }

    [Fact]
    public async Task Account_can_be_blocked_and_unblocked_with_a_reason()
    {
        var customer = await CreateCustomerAsync();
        var support = await CreateSupportActorAsync();

        var blocked = await _service.BlockAccountAsync(
            new AccountBlockRequest(customer.UserId, support, "Investigation"));
        var unblocked = await _service.UnblockAccountAsync(
            new AccountBlockRequest(customer.UserId, support, "Investigation complete"));

        Assert.True(blocked.IsBlocked);
        Assert.False(unblocked.IsBlocked);
    }

    [Fact]
    public async Task Blocking_an_account_requires_a_reason()
    {
        var customer = await CreateCustomerAsync();
        var support = await CreateSupportActorAsync();

        await Assert.ThrowsAsync<ArgumentException>(() =>
            _service.BlockAccountAsync(new AccountBlockRequest(customer.UserId, support, "")));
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
    public async Task Customer_cannot_access_another_customers_wallet()
    {
        var customer = await CreateCustomerAsync();
        var otherCustomer = await CreateCustomerAsync();
        _actorContext.Authenticate(customer.UserId, "Customer");

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            _service.GetWalletBalanceAsync(otherCustomer.UserId));
    }

    [Fact]
    public async Task Wallet_balances_are_derived_from_ledger_entries()
    {
        var customer = await CreateCustomerAsync();
        var support = await CreateSupportActorAsync();
        var payment = await CreatePaymentAsync(customer.UserId);
        _actorContext.Authenticate(support, "Support");
        await AccountsAndWalletTestData.AddCreditAsync(_dbContext, customer.WalletId, 120m);
        await AccountsAndWalletTestData.CreateActiveHoldAsync(
            _dbContext, customer.WalletId, payment.Id, 30m);

        var balance = await _service.GetWalletBalanceAsync(customer.UserId);

        Assert.Equal(90m, balance.AvailableBalance);
        Assert.Equal(30m, balance.HeldBalance);
    }

    [Fact]
    public async Task Commission_ledger_entry_increases_available_balance()
    {
        var customer = await CreateCustomerAsync();
        var support = await CreateSupportActorAsync();
        _actorContext.Authenticate(support, "Support");
        _dbContext.LedgerEntries.Add(new LedgerEntry
        {
            Id = Guid.NewGuid(),
            WalletId = customer.WalletId,
            Type = "COMMISSION",
            Amount = 1m,
            Currency = "EGP",
            Reason = "Agent commission",
            CreatedAt = DateTime.UtcNow
        });
        await _dbContext.SaveChangesAsync();

        var balance = await _service.GetWalletBalanceAsync(customer.UserId);

        Assert.Equal(1m, balance.AvailableBalance);
        Assert.Equal(0m, balance.HeldBalance);
        Assert.Contains(
            await _service.GetTransactionHistoryAsync(customer.UserId),
            entry => entry.Type == LedgerEntryType.Commission);
    }

    [Fact]
    public async Task Wallet_transaction_history_lists_ledger_movements()
    {
        var customer = await CreateCustomerAsync();
        var support = await CreateSupportActorAsync();
        _actorContext.Authenticate(support, "Support");
        await AccountsAndWalletTestData.AddCreditAsync(_dbContext, customer.WalletId, 250m);

        var history = await _service.GetTransactionHistoryAsync(customer.UserId);

        Assert.NotEmpty(history);
        Assert.Contains(history, transaction => transaction.Type == LedgerEntryType.Credit);
    }

    [Fact]
    public async Task Credit_creates_a_ledger_entry_and_audit_record()
    {
        var customer = await CreateCustomerAsync();
        var support = await CreateSupportActorAsync();
        _actorContext.Authenticate(support, "Support");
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
        var support = await CreateSupportActorAsync();
        var payment = await CreatePaymentAsync(customer.UserId);
        _actorContext.Authenticate(support, "Support");
        var request = CreditRequest(customer.UserId, 50m) with { PaymentId = payment.Id };

        var transaction = await _service.CreditWalletAsync(request);

        Assert.Equal(payment.Id, transaction.PaymentId);
        Assert.Equal(request.OperationId, transaction.OperationId);
    }

    [Fact]
    public async Task Credit_rejects_zero_or_negative_amounts()
    {
        var customer = await CreateCustomerAsync();
        var support = await CreateSupportActorAsync();
        _actorContext.Authenticate(support, "Support");

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            _service.CreditWalletAsync(CreditRequest(customer.UserId, 0m)));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            _service.CreditWalletAsync(CreditRequest(customer.UserId, -1m)));
    }

    [Fact]
    public async Task Duplicate_credit_operation_does_not_create_a_second_movement()
    {
        var customer = await CreateCustomerAsync();
        var support = await CreateSupportActorAsync();
        _actorContext.Authenticate(support, "Support");
        var request = CreditRequest(customer.UserId, 75m);
        await _service.CreditWalletAsync(request);

        var repeated = await _service.CreditWalletAsync(request);

        Assert.Equal(request.OperationId, repeated.OperationId);
        Assert.Equal(75m, (await _service.GetWalletBalanceAsync(customer.UserId)).AvailableBalance);
    }

    [Fact]
    public async Task Reusing_a_credit_operation_identifier_with_different_details_is_rejected()
    {
        var customer = await CreateCustomerAsync();
        var support = await CreateSupportActorAsync();
        var request = CreditRequest(customer.UserId, 75m);
        await _service.CreditWalletAsync(request);

        await Assert.ThrowsAsync<IdempotencyConflictException>(() =>
            _service.CreditWalletAsync(request with { Amount = 76m }));
    }

    [Fact]
    public async Task Customer_cannot_credit_wallet_through_the_privileged_credit_operation()
    {
        var customer = await CreateCustomerAsync();
        var request = CreditRequest(customer.UserId, 20m);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            _service.CreditWalletAsync(request));
    }

    [Fact]
    public async Task Payment_validation_enforces_single_payment_and_daily_limits()
    {
        var customer = await CreateCustomerAsync();

        await Assert.ThrowsAsync<PaymentLimitExceededException>(() =>
            _service.ValidatePaymentAsync(new PaymentLimitCheckRequest(customer.UserId, 4m)));
        await Assert.ThrowsAsync<PaymentLimitExceededException>(() =>
            _service.ValidatePaymentAsync(new PaymentLimitCheckRequest(customer.UserId, 10001m)));

        await CreatePaymentAsync(customer.UserId, "Completed", 4998m);
        await Assert.ThrowsAsync<PaymentLimitExceededException>(() =>
            _service.ValidatePaymentAsync(new PaymentLimitCheckRequest(customer.UserId, 5m)));
    }

    [Fact]
    public async Task Payment_validation_accepts_exact_single_payment_limit_boundaries()
    {
        var customer = await CreateCustomerAsync();
        var support = await CreateSupportActorAsync();
        await _service.UpgradeVerificationAsync(
            new UpgradeVerificationRequest(customer.UserId, support, "Verification approved"));

        await _service.ValidatePaymentAsync(new PaymentLimitCheckRequest(customer.UserId, 5m));
        await _service.ValidatePaymentAsync(new PaymentLimitCheckRequest(customer.UserId, 10000m));
    }

    [Fact]
    public async Task Verified_accounts_use_the_verified_daily_limit()
    {
        var customer = await CreateCustomerAsync();
        var support = await CreateSupportActorAsync();
        await _service.UpgradeVerificationAsync(
            new UpgradeVerificationRequest(customer.UserId, support, "Verification approved"));

        for (var index = 0; index < 2; index++)
        {
            await CreatePaymentAsync(customer.UserId, "Completed", 10000m);
        }

        await _service.ValidatePaymentAsync(new PaymentLimitCheckRequest(customer.UserId, 10000m));

        await CreatePaymentAsync(customer.UserId, "Completed", 10000m);
        await Assert.ThrowsAsync<PaymentLimitExceededException>(() =>
            _service.ValidatePaymentAsync(new PaymentLimitCheckRequest(customer.UserId, 5m)));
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
        var payment = await CreatePaymentAsync(customer.UserId, total: 10m);

        await Assert.ThrowsAsync<InsufficientFundsException>(() =>
            _service.HoldFundsAsync(HoldRequest(customer, payment.Id, 10m)));
    }

    [Fact]
    public async Task Duplicate_hold_for_a_payment_does_not_hold_funds_twice()
    {
        var customer = await CreateCustomerAsync();
        var payment = await CreatePaymentAsync(customer.UserId, total: 20m);
        var request = HoldRequest(customer, payment.Id, 20m);
        await AccountsAndWalletTestData.AddCreditAsync(_dbContext, customer.WalletId, 100m);
        var firstHold = await _service.HoldFundsAsync(request);

        var repeatedHold = await _service.HoldFundsAsync(request);

        Assert.Equal(firstHold.HoldId, repeatedHold.HoldId);
        Assert.Equal(80m, (await _service.GetWalletBalanceAsync(customer.UserId)).AvailableBalance);
    }

    [Fact]
    public async Task Blocked_account_cannot_hold_funds()
    {
        var customer = await CreateCustomerAsync();
        var payment = await CreatePaymentAsync(customer.UserId);
        var support = await CreateSupportActorAsync();
        await AccountsAndWalletTestData.AddCreditAsync(_dbContext, customer.WalletId, 100m);
        await _service.BlockAccountAsync(new AccountBlockRequest(customer.UserId, support, "Review"));
        _actorContext.Authenticate(customer.UserId, "Customer");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.HoldFundsAsync(HoldRequest(customer, payment.Id, 40m)));
    }

    [Fact]
    public async Task Customer_cannot_block_an_account()
    {
        var customer = await CreateCustomerAsync();

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            _service.BlockAccountAsync(
                new AccountBlockRequest(customer.UserId, customer.UserId, "Unauthorized attempt")));
    }

    [Fact]
    public async Task Confirmed_payment_failure_releases_held_funds()
    {
        var customer = await CreateCustomerAsync();
        var support = await CreateSupportActorAsync();
        var payment = await CreatePaymentAsync(customer.UserId, "Failed");
        await AccountsAndWalletTestData.AddCreditAsync(_dbContext, customer.WalletId, 100m);
        await AccountsAndWalletTestData.CreateActiveHoldAsync(
            _dbContext, customer.WalletId, payment.Id, 40m);

        var movement = await _service.ProcessPaymentOutcomeAsync(
            new PaymentOutcomeRequest(payment.Id, support, PaymentOutcome.ConfirmedFailure, "Biller declined"));

        Assert.NotNull(movement);
        Assert.Equal(LedgerEntryType.Release, movement.Type);
    }

    [Fact]
    public async Task Unknown_payment_does_not_release_held_funds()
    {
        var customer = await CreateCustomerAsync();
        var support = await CreateSupportActorAsync();
        var payment = await CreatePaymentAsync(customer.UserId, "Unknown");
        await AccountsAndWalletTestData.AddCreditAsync(_dbContext, customer.WalletId, 100m);
        await AccountsAndWalletTestData.CreateActiveHoldAsync(
            _dbContext, customer.WalletId, payment.Id, 40m);
        var before = await _service.GetWalletBalanceAsync(customer.UserId);

        var movement = await _service.ProcessPaymentOutcomeAsync(
            new PaymentOutcomeRequest(payment.Id, support, PaymentOutcome.Unknown, "Outcome is uncertain"));
        var unconfirmedFailure = await _service.ProcessPaymentOutcomeAsync(
            new PaymentOutcomeRequest(payment.Id, support, PaymentOutcome.ConfirmedFailure, "Still uncertain"));
        var after = await _service.GetWalletBalanceAsync(customer.UserId);

        Assert.Null(movement);
        Assert.Null(unconfirmedFailure);
        Assert.Equal(before, after);
    }

    [Fact]
    public async Task Releasing_the_same_hold_twice_does_not_duplicate_the_ledger_entry()
    {
        var customer = await CreateCustomerAsync();
        var support = await CreateSupportActorAsync();
        var payment = await CreatePaymentAsync(customer.UserId, "Failed", 20m);
        await AccountsAndWalletTestData.AddCreditAsync(_dbContext, customer.WalletId, 50m);
        var hold = await AccountsAndWalletTestData.CreateActiveHoldAsync(
            _dbContext, customer.WalletId, payment.Id, 20m);

        var firstRelease = await _service.ReleaseFundsAsync(
            hold.Id, support, "Confirmed failure");
        var repeatedRelease = await _service.ReleaseFundsAsync(
            hold.Id, support, "Duplicate callback");
        var balance = await _service.GetWalletBalanceAsync(customer.UserId);
        var releaseEntries = await _dbContext.LedgerEntries
            .Where(item => item.Type == "RELEASE" && item.HoldId == hold.Id)
            .ToListAsync();

        Assert.Equal(firstRelease.Id, repeatedRelease.Id);
        Assert.Equal(50m, balance.AvailableBalance);
        Assert.Equal(0m, balance.HeldBalance);
        var releaseEntry = Assert.Single(releaseEntries);
        Assert.Equal(payment.Id, releaseEntry.PaymentId);
        Assert.Equal(customer.WalletId, releaseEntry.WalletId);
        Assert.Equal(hold.Id, releaseEntry.HoldId);
        Assert.Equal(20m, releaseEntry.Amount);
    }

    [Fact]
    public async Task Capturing_a_hold_records_a_capture_ledger_entry()
    {
        var customer = await CreateCustomerAsync();
        var support = await CreateSupportActorAsync();
        var payment = await CreatePaymentAsync(customer.UserId, "Completed", 20m);
        await AccountsAndWalletTestData.AddCreditAsync(_dbContext, customer.WalletId, 50m);
        var hold = await AccountsAndWalletTestData.CreateActiveHoldAsync(
            _dbContext, customer.WalletId, payment.Id, 20m);

        var movement = await _service.CaptureFundsAsync(hold.Id, support, "Payment completed");
        var repeatedMovement = await _service.CaptureFundsAsync(hold.Id, support, "Repeated completion");
        var balance = await _service.GetWalletBalanceAsync(customer.UserId);
        var captureEntries = await _dbContext.LedgerEntries
            .Where(item => item.Type == "CAPTURE" && item.HoldId == hold.Id)
            .ToListAsync();

        Assert.Equal(LedgerEntryType.Capture, movement.Type);
        Assert.Equal(movement.Id, repeatedMovement.Id);
        Assert.Equal(30m, balance.AvailableBalance);
        Assert.Equal(0m, balance.HeldBalance);
        var captureEntry = Assert.Single(captureEntries);
        Assert.Equal(payment.Id, captureEntry.PaymentId);
        Assert.Equal(customer.WalletId, captureEntry.WalletId);
        Assert.Equal(hold.Id, captureEntry.HoldId);
        Assert.Equal(20m, captureEntry.Amount);
    }

    [Fact]
    public async Task Simulated_card_top_up_credits_an_existing_wallet()
    {
        var customer = await CreateCustomerAsync();
        var request = TopUpRequest(customer.UserId, 500m);

        var result = await _service.TopUpByCardAsync(request);
        var topUp = await _dbContext.TopUps.SingleAsync(item => item.Id == request.OperationId);
        var ledgerEntry = await _dbContext.LedgerEntries
            .SingleAsync(item => item.Id == request.OperationId);
        var balance = await _service.GetWalletBalanceAsync(customer.UserId);

        Assert.Equal(LedgerEntryType.Credit, result.Type);
        Assert.Equal(500m, result.Amount);
        Assert.Equal(customer.WalletId, topUp.WalletId);
        Assert.Equal(ledgerEntry.Id, topUp.LedgerEntryId);
        Assert.Equal(customer.WalletId, ledgerEntry.WalletId);
        Assert.Equal(500m, ledgerEntry.Amount);
        Assert.Equal(500m, balance.AvailableBalance);
        Assert.Equal(0m, balance.HeldBalance);
    }

    [Fact]
    public async Task Agent_cash_top_up_uses_existing_customer_and_agent_fixtures()
    {
        var customer = await CreateCustomerAsync();
        var agent = await AccountsAndWalletTestData.CreateAgentAsync(_dbContext);
        _actorContext.Authenticate(agent.UserId, "Agent");
        var request = new AgentCashTopUpRequest(
            customer.UserId, agent.UserId, 200m, "EGP", "Cash received", Guid.NewGuid());

        var result = await _service.TopUpByAgentCashAsync(request);
        var topUp = await _dbContext.TopUps.SingleAsync(item => item.Id == request.OperationId);
        var ledgerEntry = await _dbContext.LedgerEntries
            .SingleAsync(item => item.Id == request.OperationId);
        _actorContext.Authenticate(customer.UserId, "Customer");
        var balance = await _service.GetWalletBalanceAsync(customer.UserId);

        Assert.Equal(LedgerEntryType.Credit, result.Type);
        Assert.Equal(200m, result.Amount);
        Assert.Equal(customer.WalletId, topUp.WalletId);
        Assert.Equal(agent.UserId, topUp.AgentId);
        Assert.Equal(ledgerEntry.Id, topUp.LedgerEntryId);
        Assert.Equal(customer.WalletId, ledgerEntry.WalletId);
        Assert.Equal(200m, ledgerEntry.Amount);
        Assert.Equal(200m, balance.AvailableBalance);
        Assert.Equal(0m, balance.HeldBalance);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task Card_top_up_rejects_non_positive_amounts(decimal amount)
    {
        var customer = await CreateCustomerAsync();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            _service.TopUpByCardAsync(TopUpRequest(customer.UserId, amount)));

        Assert.Empty(await _dbContext.TopUps.ToListAsync());
        Assert.Empty(await _dbContext.LedgerEntries.ToListAsync());
    }

    [Fact]
    public async Task Repeating_a_card_top_up_operation_does_not_duplicate_financial_movements()
    {
        var customer = await CreateCustomerAsync();
        var request = TopUpRequest(customer.UserId, 75m);

        var first = await _service.TopUpByCardAsync(request);
        var repeated = await _service.TopUpByCardAsync(request);

        Assert.Equal(first.Id, repeated.Id);
        Assert.Single(await _dbContext.TopUps
            .Where(item => item.Id == request.OperationId)
            .ToListAsync());
        Assert.Single(await _dbContext.LedgerEntries
            .Where(item => item.Id == request.OperationId && item.Type == "CREDIT")
            .ToListAsync());
        Assert.Equal(75m, (await _service.GetWalletBalanceAsync(customer.UserId)).AvailableBalance);

        await Assert.ThrowsAsync<IdempotencyConflictException>(() =>
            _service.TopUpByCardAsync(request with { Amount = 76m }));
    }

    [Fact]
    public async Task Agent_cash_top_up_rejects_unsupported_requested_currency()
    {
        var customer = await CreateCustomerAsync();
        var agent = await AccountsAndWalletTestData.CreateAgentAsync(_dbContext);
        _actorContext.Authenticate(agent.UserId, "Agent");
        var request = new AgentCashTopUpRequest(
            customer.UserId, agent.UserId, 200m, "USD", "Cash received", Guid.NewGuid());

        await Assert.ThrowsAsync<ArgumentException>(() => _service.TopUpByAgentCashAsync(request));

        Assert.Empty(await _dbContext.LedgerEntries.ToListAsync());
        Assert.Empty(await _dbContext.TopUps.ToListAsync());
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
        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.RequestRefundAsync(request));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.RequestRefundAsync(request with { PaymentId = unknownPayment.Id }));
    }

    [Fact]
    public async Task Customer_cannot_approve_a_refund()
    {
        var customer = await CreateCustomerAsync();
        var payment = await CreatePaymentAsync(customer.UserId, "Completed");
        var pendingRefund = await AccountsAndWalletTestData.CreatePendingRefundAsync(
            _dbContext, payment.Id, customer.UserId);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            _service.ApproveRefundAsync(
                new ApproveRefundCommand(pendingRefund.Id, customer.UserId, "Customer approval attempt")));
    }

    [Fact]
    public async Task Approved_refund_credits_the_wallet_and_is_audited()
    {
        var customer = await CreateCustomerAsync();
        var support = await CreateSupportActorAsync();
        _actorContext.Authenticate(customer.UserId, "Customer");
        var payment = await CreatePaymentAsync(customer.UserId, "Completed");
        var pendingRefund = await AccountsAndWalletTestData.CreatePendingRefundAsync(
            _dbContext, payment.Id, customer.UserId);
        _actorContext.Authenticate(support, "Support");
        var command = new ApproveRefundCommand(pendingRefund.Id, support, "Approved");

        var refund = await _service.ApproveRefundAsync(command);
        var audit = await _service.GetAuditTrailAsync(refund.RefundRequestId);
        var balance = await _service.GetWalletBalanceAsync(customer.UserId);
        var refundEntry = await _dbContext.LedgerEntries
            .SingleAsync(item => item.Type == "REFUND" && item.PaymentId == payment.Id);

        Assert.Equal(RefundStatus.Approved, refund.Status);
        Assert.Equal(command.ApproverUserId, refund.ApprovedBy);
        Assert.Contains(audit, entry => entry.ActorUserId == command.ApproverUserId);
        Assert.Equal(40m, balance.AvailableBalance);
        Assert.Equal(0m, balance.HeldBalance);
        Assert.Equal(customer.WalletId, refundEntry.WalletId);
        Assert.Equal(payment.Id, refundEntry.PaymentId);
        Assert.Equal(40m, refundEntry.Amount);
    }

    [Fact]
    public async Task A_refund_cannot_be_approved_more_than_once()
    {
        var customer = await CreateCustomerAsync();
        var support = await CreateSupportActorAsync();
        _actorContext.Authenticate(customer.UserId, "Customer");
        var payment = await CreatePaymentAsync(customer.UserId, "Completed");
        var pendingRefund = await AccountsAndWalletTestData.CreatePendingRefundAsync(
            _dbContext, payment.Id, customer.UserId);
        _actorContext.Authenticate(support, "Support");
        var command = new ApproveRefundCommand(pendingRefund.Id, support, "Approved");
        await _service.ApproveRefundAsync(command);

        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.ApproveRefundAsync(command));
    }

    [Fact]
    public async Task Audit_entry_records_actor_timestamp_reason_and_details()
    {
        var customer = await CreateCustomerAsync();
        var support = await CreateSupportActorAsync();
        _actorContext.Authenticate(support, "Support");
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
            payments.Add((await CreatePaymentAsync(customer.UserId, total: 15m)).Id);
        }

        var outcomes = await Task.WhenAll(payments.Select(async paymentId =>
        {
            await using var context = new PayLinkDbContext(_dbOptions);
            var service = CreateService(context, _actorContext);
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

        _dbContext.ChangeTracker.Clear();
        var balance = await _service.GetWalletBalanceAsync(customer.UserId);
        var holds = await _dbContext.FundsHolds
            .Where(item => item.WalletId == customer.WalletId)
            .ToListAsync();
        var ledgerEntries = await _dbContext.LedgerEntries
            .Where(item => item.WalletId == customer.WalletId)
            .ToListAsync();

        Assert.Equal(6, outcomes.Count(held => held));
        Assert.Equal(4, outcomes.Count(held => !held));
        Assert.Equal(10m, balance.AvailableBalance);
        Assert.Equal(90m, balance.HeldBalance);
        Assert.Equal(6, holds.Count);
        Assert.All(holds, hold => Assert.Equal("ACTIVE", hold.Status));
        Assert.Equal(1, ledgerEntries.Count(entry => entry.Type == "CREDIT"));
        Assert.Equal(6, ledgerEntries.Count(entry => entry.Type == "HOLD"));
        Assert.Equal(90m, ledgerEntries.Where(entry => entry.Type == "HOLD").Sum(entry => entry.Amount));
    }

    private async Task<CustomerFixture> CreateCustomerAsync()
    {
        var customer = await AccountsAndWalletTestData.CreateCustomerAsync(_dbContext);
        _actorContext.Authenticate(customer.UserId, "Customer");
        return customer;
    }

    private async Task<PaymentFixture> CreatePaymentAsync(
        Guid customerId,
        string state = "Initiated",
        decimal total = 40m) =>
        await AccountsAndWalletTestData.CreatePaymentAsync(_dbContext, customerId, state, total);

    private async Task<Guid> CreateSupportActorAsync()
    {
        var actor = await AccountsAndWalletTestData.CreateSupportActorAsync(_dbContext);
        _actorContext.Authenticate(actor, "Support");
        return actor;
    }

    private static AccountsAndWalletService CreateService(
        PayLinkDbContext dbContext,
        TestAccountsAndWalletActorContext actorContext) =>
        new(new EfAccountsAndWalletRepository(dbContext), actorContext);

    private static RegisterCustomerRequest RegistrationRequest() =>
        new("Customer", "test-password", "EGP", Guid.NewGuid(), "+201000000001");

    private CreditWalletRequest CreditRequest(Guid customerId, decimal amount) =>
        new(customerId, _actorContext.UserId!.Value, amount, "EGP", "Test credit", Guid.NewGuid());

    private static HoldFundsRequest HoldRequest(CustomerFixture customer, Guid paymentId, decimal amount) =>
        new(customer.UserId, paymentId, customer.UserId, amount, "EGP", "Test hold");

    private static TopUpWalletRequest TopUpRequest(Guid customerId, decimal amount) =>
        new(customerId, customerId, amount, "EGP", "Card top-up", Guid.NewGuid());

    public void Dispose() => _dbContext.Dispose();
}
