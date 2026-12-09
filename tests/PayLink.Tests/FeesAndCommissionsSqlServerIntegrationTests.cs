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
