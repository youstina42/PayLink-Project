using Microsoft.EntityFrameworkCore;
using PayLink.Api.Data;
using PayLink.Api.Modules.AccountsAndWallet.Application.DTOs;
using PayLink.Api.Modules.AccountsAndWallet.Application.Services;
using PayLink.Api.Modules.AccountsAndWallet.Domain;
using PayLink.Api.Modules.AccountsAndWallet.Infrastructure.Persistence;

namespace PayLink.Tests;

public sealed class AccountsAndWalletSqlServerIntegrationTests
{
    [SqlServerIntegrationFact]
    public async Task Registration_persists_customer_account_and_automatic_wallet()
    {
        await using var database = await IsolatedSqlServerDatabase.CreateAsync();
        var service = CreateService(database.Context);

        var registration = await service.RegisterCustomerAsync(
            new RegisterCustomerRequest(
                "SQL test customer",
                "test-password",
                "EGP",
                Guid.NewGuid(),
                "+201000000001"));

        var customer = await database.Context.Customers
            .SingleAsync(item => item.UserId == registration.CustomerId);
        var account = await database.Context.Accounts
            .SingleAsync(item => item.Id == registration.AccountId);
        var wallet = await database.Context.Wallets
            .SingleAsync(item => item.Id == registration.WalletId);

        Assert.Equal("Basic", customer.VerificationLevel);
        Assert.Equal(registration.CustomerId, account.CustomerId);
        Assert.Equal(registration.CustomerId, wallet.OwnerUserId);
    }

    [SqlServerIntegrationFact]
    public async Task Wallet_balance_is_derived_from_persisted_ledger_entries()
    {
        await using var database = await IsolatedSqlServerDatabase.CreateAsync();
        var customer = await AccountsAndWalletTestData.CreateCustomerAsync(database.Context);
        var actorContext = new TestAccountsAndWalletActorContext();
        actorContext.Authenticate(customer.UserId, "Customer");
        var payment = await AccountsAndWalletTestData.CreatePaymentAsync(
            database.Context, customer.UserId, "FundsHeld", 30m);
        await AccountsAndWalletTestData.AddCreditAsync(database.Context, customer.WalletId, 120m);
        await AccountsAndWalletTestData.CreateActiveHoldAsync(
            database.Context, customer.WalletId, payment.Id, 30m);

        var balance = await CreateService(database.Context, actorContext).GetWalletBalanceAsync(customer.UserId);

        Assert.Equal(90m, balance.AvailableBalance);
        Assert.Equal(30m, balance.HeldBalance);
    }

    [SqlServerIntegrationFact]
    public async Task Concurrent_holds_use_separate_contexts_without_negative_balances()
    {
        await using var database = await IsolatedSqlServerDatabase.CreateAsync();
        var customer = await AccountsAndWalletTestData.CreateCustomerAsync(database.Context);
        var actorContext = new TestAccountsAndWalletActorContext();
        actorContext.Authenticate(customer.UserId, "Customer");
        await AccountsAndWalletTestData.AddCreditAsync(database.Context, customer.WalletId, 100m);
        var paymentIds = new List<Guid>();
        for (var index = 0; index < 10; index++)
        {
            paymentIds.Add((await AccountsAndWalletTestData.CreatePaymentAsync(
                database.Context, customer.UserId, "Initiated", 15m)).Id);
        }

        var outcomes = await Task.WhenAll(paymentIds.Select(async paymentId =>
        {
            await using var context = database.CreateContext();
            var service = CreateService(context, actorContext);
            try
            {
                await service.HoldFundsAsync(new HoldFundsRequest(
                    customer.UserId,
                    paymentId,
                    customer.UserId,
                    15m,
                    "EGP",
                    "Concurrent SQL integration hold"));
                return true;
            }
            catch (InsufficientFundsException)
            {
                return false;
            }
        }));

        await using var verificationContext = database.CreateContext();
        var balance = await CreateService(verificationContext, actorContext).GetWalletBalanceAsync(customer.UserId);
        var holds = await verificationContext.FundsHolds
            .AsNoTracking()
            .Where(item => item.WalletId == customer.WalletId)
            .ToListAsync();
        var ledgerEntries = await verificationContext.LedgerEntries
            .AsNoTracking()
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

    private static AccountsAndWalletService CreateService(
        PayLinkDbContext dbContext,
        TestAccountsAndWalletActorContext? actorContext = null)
    {
        actorContext ??= new TestAccountsAndWalletActorContext();
        return new AccountsAndWalletService(new EfAccountsAndWalletRepository(dbContext), actorContext);
    }
}
