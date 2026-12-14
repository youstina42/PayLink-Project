using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using PayLink.Api.Data;
using PayLink.Api.Modules.AccountsAndWallet.Application.Interfaces;
using PayLink.Api.Modules.FeesAndCommissions.Application.DTOs;
using PayLink.Api.Modules.FeesAndCommissions.Application.Services;
using PayLink.Api.Modules.FeesAndCommissions.Domain;
using PayLink.Api.Modules.FeesAndCommissions.Infrastructure.Persistence;

namespace PayLink.Tests;

public sealed class FeesAndCommissionsSqlServerIntegrationTests
{
    private const string PreCommissionMigrationId =
        "20261208213040_AccountsAndWalletRegistrationAndLimits";
    private const string CommissionMigrationId =
        "20261209182933_AddFeesAndCommissionsConstraints";

    [SqlServerIntegrationFact]
    public async Task Commission_migration_rejects_ledger_entry_without_payment_id()
    {
        await using var database = await IsolatedSqlServerDatabase.CreateAsync(PreCommissionMigrationId);
        var customer = await AccountsAndWalletTestData
            .CreateCustomerForPreMobileNumberSchemaAsync(database.Context);
        var ledgerEntryId = Guid.NewGuid();
        database.Context.LedgerEntries.Add(new LedgerEntry
        {
            Id = ledgerEntryId,
            WalletId = customer.WalletId,
            PaymentId = null,
            Type = "COMMISSION",
            Amount = 1m,
            Currency = "EGP",
            Reason = "Historical migration test",
            CreatedAt = DateTime.UtcNow
        });
        await database.Context.SaveChangesAsync();

        await AssertMigrationFailsAsync(
            database,
            51003,
            "without a valid associated completed agent payment");
        await AssertCommissionMigrationNotAppliedAsync(database);

        await using var verificationContext = database.CreateContext();
        var persistedEntry = await verificationContext.LedgerEntries
            .AsNoTracking()
            .SingleAsync(item => item.Id == ledgerEntryId);
        Assert.Null(persistedEntry.PaymentId);
        Assert.Equal(1m, persistedEntry.Amount);
    }

    [InlineData("fee")]
    [InlineData("commission")]
    [InlineData("ledger")]
    [SqlServerIntegrationTheory]
    public async Task Commission_migration_rejects_negative_historical_amounts(string negativeAmount)
    {
        await using var database = await IsolatedSqlServerDatabase.CreateAsync(PreCommissionMigrationId);
        var fee = 2.50m;
        var commission = 1m;
        decimal? ledgerAmount = 1m;
        var expectedError = 51004;
        var expectedMessage = "negative persisted payment fee or commission amounts";

        if (negativeAmount == "fee")
        {
            fee = -2.50m;
            commission = 0m;
            ledgerAmount = null;
        }
        else if (negativeAmount == "commission")
        {
            commission = -1m;
            ledgerAmount = null;
        }
        else if (negativeAmount == "ledger")
        {
            commission = 0m;
            ledgerAmount = -1m;
            expectedError = 51005;
            expectedMessage = "negative commission ledger amounts";
        }
        else
        {
            throw new ArgumentOutOfRangeException(nameof(negativeAmount), negativeAmount, "Unknown fixture type.");
        }

        var fixture = await SeedHistoricalAgentPaymentAsync(
            database.Context,
            fee,
            commission,
            ledgerAmount);

        await AssertMigrationFailsAsync(database, expectedError, expectedMessage);
        await AssertCommissionMigrationNotAppliedAsync(database);

        await using var verificationContext = database.CreateContext();
        var persistedPayment = await verificationContext.Payments
            .AsNoTracking()
            .SingleAsync(item => item.Id == fixture.PaymentId);
        Assert.Equal(fee, persistedPayment.Fee);
        Assert.Equal(commission, persistedPayment.CommissionAmount);
        if (fixture.LedgerEntryId.HasValue)
        {
            var persistedEntry = await verificationContext.LedgerEntries
                .AsNoTracking()
                .SingleAsync(item => item.Id == fixture.LedgerEntryId.Value);
            Assert.Equal(ledgerAmount, persistedEntry.Amount);
        }
    }

    [SqlServerIntegrationFact]
    public async Task Commission_migration_backfills_valid_historical_agent_commission()
    {
        await using var database = await IsolatedSqlServerDatabase.CreateAsync(PreCommissionMigrationId);
        var fixture = await SeedHistoricalAgentPaymentAsync(database.Context, 2.50m, 1m, 1m);

        await database.Context.Database.MigrateAsync();

        await using var verificationContext = database.CreateContext();
        var commission = await verificationContext.AgentCommissions
            .AsNoTracking()
            .SingleAsync(item => item.PaymentId == fixture.PaymentId);
        Assert.Equal(fixture.AgentId, commission.AgentId);
        Assert.Equal(fixture.LedgerEntryId, commission.LedgerEntryId);
        Assert.Equal(1m, commission.Amount);
        Assert.Contains(
            CommissionMigrationId,
            await verificationContext.Database.GetAppliedMigrationsAsync());
    }

    [SqlServerIntegrationFact]
    public async Task Commission_migration_preserves_valid_zero_fee_agent_payment()
    {
        await using var database = await IsolatedSqlServerDatabase.CreateAsync(PreCommissionMigrationId);
        var fixture = await SeedHistoricalAgentPaymentAsync(database.Context, 0m, 0m, null);

        await database.Context.Database.MigrateAsync();

        await using var verificationContext = database.CreateContext();
        var payment = await verificationContext.Payments
            .AsNoTracking()
            .SingleAsync(item => item.Id == fixture.PaymentId);
        Assert.Equal(0m, payment.Fee);
        Assert.Equal(0m, payment.CommissionAmount);
        Assert.Empty(await verificationContext.AgentCommissions
            .AsNoTracking()
            .Where(item => item.PaymentId == fixture.PaymentId)
            .ToListAsync());
        Assert.Contains(
            CommissionMigrationId,
            await verificationContext.Database.GetAppliedMigrationsAsync());
    }

    [SqlServerIntegrationFact]
    public async Task Fee_rule_update_is_persisted_and_used_by_subsequent_calculations()
    {
        await using var database = await IsolatedSqlServerDatabase.CreateAsync();
        var (adminId, serviceId, ruleId) = await SeedFeeRuleAsync(database.Context);
        var actorContext = new TestAccountsAndWalletActorContext();
        actorContext.Authenticate(adminId, "Admin");
        var service = CreateService(database.Context, actorContext);

        var updated = await service.UpdateFeeRuleAsync(new UpdateFeeRuleRequest(
            ruleId,
            adminId,
            FeeRuleType.Fixed,
            3m,
            0m,
            "[]",
            "Integration-test change"));
        var calculation = await service.CalculateFeeAsync(
            new FeeCalculationRequest(serviceId, 120m));
        var persistedRule = await database.Context.FeeRules
            .AsNoTracking()
            .SingleAsync(item => item.Id == ruleId);

        Assert.Equal(3m, persistedRule.Value);
        Assert.Equal(3m, calculation.Fee);
        Assert.Equal(ruleId, updated.FeeRuleId);
    }

    [SqlServerIntegrationFact]
    public async Task Concurrent_processing_with_independent_contexts_creates_one_commission_entry()
    {
        await using var database = await IsolatedSqlServerDatabase.CreateAsync();
        var customer = await AccountsAndWalletTestData.CreateCustomerAsync(database.Context);
        var agent = await AccountsAndWalletTestData.CreateAgentAsync(database.Context);
        var payment = await AccountsAndWalletTestData.CreatePaymentAsync(
            database.Context, customer.UserId, "Completed", 100m);
        var paymentEntity = await database.Context.Payments
            .SingleAsync(item => item.Id == payment.Id);
        paymentEntity.AgentId = agent.UserId;
        paymentEntity.Fee = 2.50m;
        paymentEntity.Total = 102.50m;
        var systemActorId = Guid.NewGuid();
        database.Context.Users.Add(new User
        {
            Id = systemActorId,
            Name = "Integration test payment processor",
            Role = "System",
            PasswordHash = "test-hash",
            CreatedAt = DateTime.UtcNow
        });
        database.Context.Wallets.Add(new Wallet
        {
            Id = Guid.NewGuid(),
            OwnerUserId = agent.UserId,
            OwnerType = "AGENT",
            Currency = "EGP"
        });
        await database.Context.SaveChangesAsync();

        var actorContext = new TestAccountsAndWalletActorContext();
        actorContext.Authenticate(systemActorId, "System");
        await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ =>
        {
            await using var context = database.CreateContext();
            await CreateService(context, actorContext).ProcessAgentCommissionAsync(payment.Id);
        }));

        await using var verificationContext = database.CreateContext();
        var commissionEntries = await verificationContext.LedgerEntries
            .AsNoTracking()
            .Where(item => item.PaymentId == payment.Id && item.Type == "COMMISSION")
            .ToListAsync();

        Assert.Single(commissionEntries);
        Assert.Equal(1m, commissionEntries[0].Amount);
        Assert.Equal(agent.UserId, verificationContext.Wallets
            .Where(item => item.Id == commissionEntries[0].WalletId)
            .Select(item => item.OwnerUserId)
            .Single());
        Assert.Equal(1m, await verificationContext.Payments
            .Where(item => item.Id == payment.Id)
            .Select(item => item.CommissionAmount)
            .SingleAsync());
        Assert.Single(await verificationContext.AgentCommissions
            .Where(item => item.PaymentId == payment.Id)
            .ToListAsync());
        Assert.Single(await verificationContext.AuditLogEntries
            .Where(item => item.EntityId == commissionEntries[0].Id)
            .ToListAsync());
    }

    private static async Task<(Guid AdminId, Guid ServiceId, Guid RuleId)> SeedFeeRuleAsync(
        PayLinkDbContext dbContext)
    {
        var now = DateTime.UtcNow;
        var adminId = Guid.NewGuid();
        var billerId = Guid.NewGuid();
        var serviceId = Guid.NewGuid();
        var ruleId = Guid.NewGuid();

        dbContext.Users.Add(new User
        {
            Id = adminId,
            Name = "Integration test administrator",
            Role = "Admin",
            PasswordHash = "test-hash",
            CreatedAt = now
        });
        dbContext.Billers.Add(new Biller
        {
            Id = billerId,
            Code = $"FEE-SQL-{Guid.NewGuid():N}",
            Name = "Integration test electricity biller",
            ServiceType = "Electricity",
            Protocol = "REST",
            Status = "ACTIVE",
            AdapterKey = "test"
        });
        dbContext.BillerServices.Add(new BillerService
        {
            Id = serviceId,
            BillerId = billerId,
            Name = "Electricity",
            MinAmount = 1m,
            MaxAmount = 10000m,
            Status = "ACTIVE"
        });
        dbContext.FeeRules.Add(new FeeRule
        {
            Id = ruleId,
            ServiceId = serviceId,
            Type = "Fixed",
            Value = 2.50m,
            MinFee = 0m,
            Tiers = "[]"
        });
        await dbContext.SaveChangesAsync();
        return (adminId, serviceId, ruleId);
    }

    private static async Task<(Guid PaymentId, Guid AgentId, Guid? LedgerEntryId)>
        SeedHistoricalAgentPaymentAsync(
            PayLinkDbContext dbContext,
            decimal fee,
            decimal commission,
            decimal? commissionLedgerAmount)
    {
        var customer = await AccountsAndWalletTestData
            .CreateCustomerForPreMobileNumberSchemaAsync(dbContext);
        var agent = await AccountsAndWalletTestData.CreateAgentAsync(dbContext);
        var payment = await AccountsAndWalletTestData.CreatePaymentAsync(
            dbContext,
            customer.UserId,
            "Completed",
            100m);
        var paymentEntity = await dbContext.Payments.SingleAsync(item => item.Id == payment.Id);
        paymentEntity.AgentId = agent.UserId;
        paymentEntity.Fee = fee;
        paymentEntity.Total = 100m + fee;
        paymentEntity.CommissionAmount = commission;

        var walletId = Guid.NewGuid();
        dbContext.Wallets.Add(new Wallet
        {
            Id = walletId,
            OwnerUserId = agent.UserId,
            OwnerType = "AGENT",
            Currency = "EGP"
        });

        Guid? ledgerEntryId = null;
        if (commissionLedgerAmount.HasValue)
        {
            ledgerEntryId = Guid.NewGuid();
            dbContext.LedgerEntries.Add(new LedgerEntry
            {
                Id = ledgerEntryId.Value,
                WalletId = walletId,
                PaymentId = payment.Id,
                Type = "COMMISSION",
                Amount = commissionLedgerAmount.Value,
                Currency = "EGP",
                Reason = "Historical migration test",
                CreatedAt = DateTime.UtcNow
            });
        }

        await dbContext.SaveChangesAsync();
        return (payment.Id, agent.UserId, ledgerEntryId);
    }

    private static async Task AssertMigrationFailsAsync(
        IsolatedSqlServerDatabase database,
        int expectedErrorNumber,
        string expectedMessage)
    {
        var exception = await Record.ExceptionAsync(() => database.Context.Database.MigrateAsync());
        Assert.NotNull(exception);
        var sqlException = FindSqlException(exception!);
        Assert.NotNull(sqlException);
        Assert.Equal(expectedErrorNumber, sqlException!.Number);
        Assert.Contains(expectedMessage, sqlException.Message);
    }

    private static SqlException? FindSqlException(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqlException sqlException)
            {
                return sqlException;
            }
        }

        return null;
    }

    private static async Task AssertCommissionMigrationNotAppliedAsync(
        IsolatedSqlServerDatabase database)
    {
        await using var verificationContext = database.CreateContext();
        Assert.DoesNotContain(
            CommissionMigrationId,
            await verificationContext.Database.GetAppliedMigrationsAsync());
    }

    private static FeesAndCommissionsService CreateService(
        PayLinkDbContext dbContext,
        IAccountsAndWalletActorContext actorContext) =>
        new(
            new EfFeesAndCommissionsRepository(dbContext),
            actorContext,
            new IFeeCalculationStrategy[]
            {
                new FixedFeeStrategy(),
                new PercentageFeeStrategy(),
                new TieredFeeStrategy(),
                new PromotionalFeeStrategy()
            },
            new PayLink.Api.Modules.AccountsAndWallet.Infrastructure.Persistence.EfAccountsAndWalletRepository(
                dbContext),
            TimeProvider.System);
}
