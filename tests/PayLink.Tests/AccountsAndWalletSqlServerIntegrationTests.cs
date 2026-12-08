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
            new RegisterCustomerRequest("SQL test customer", "test-password"));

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
        var payment = await AccountsAndWalletTestData.CreatePaymentAsync(
            database.Context, customer.UserId, "FundsHeld");
        await AccountsAndWalletTestData.AddCreditAsync(database.Context, customer.WalletId, 120m);
        await AccountsAndWalletTestData.CreateActiveHoldAsync(
            database.Context, customer.WalletId, payment.Id, 30m);

        var balance = await CreateService(database.Context).GetWalletBalanceAsync(customer.UserId);

        Assert.Equal(90m, balance.AvailableBalance);
        Assert.Equal(30m, balance.HeldBalance);
    }

    [SqlServerIntegrationFact]
    public async Task Concurrent_holds_use_separate_contexts_without_negative_balances()
    {
        await using var database = await IsolatedSqlServerDatabase.CreateAsync();
        var customer = await AccountsAndWalletTestData.CreateCustomerAsync(database.Context);
        await AccountsAndWalletTestData.AddCreditAsync(database.Context, customer.WalletId, 100m);
        var paymentIds = new List<Guid>();
        for (var index = 0; index < 10; index++)
        {
            paymentIds.Add((await AccountsAndWalletTestData.CreatePaymentAsync(
                database.Context, customer.UserId, "FundsHeld")).Id);
        }

        var outcomes = await Task.WhenAll(paymentIds.Select(async paymentId =>
        {
            await using var context = database.CreateContext();
            var service = CreateService(context);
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
        var balance = await CreateService(verificationContext).GetWalletBalanceAsync(customer.UserId);

        Assert.Equal(6, outcomes.Count(held => held));
        Assert.True(balance.AvailableBalance >= 0m);
        Assert.True(balance.HeldBalance <= 100m);
    }

    private static AccountsAndWalletService CreateService(PayLinkDbContext dbContext) =>
        new(new EfAccountsAndWalletRepository(dbContext));
}
