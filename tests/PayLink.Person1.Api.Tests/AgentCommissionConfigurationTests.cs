using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PayLink.Api.Data;
using PayLink.Api.Modules.AccountsAndWallet.Application.Interfaces;
using PayLink.Api.Modules.AccountsAndWallet.Infrastructure.Persistence;
using PayLink.Api.Modules.FeesAndCommissions.Application.Configuration;
using PayLink.Api.Modules.FeesAndCommissions.Application.Services;
using PayLink.Api.Modules.FeesAndCommissions.Domain;
using PayLink.Api.Modules.FeesAndCommissions.Infrastructure.Persistence;

namespace PayLink.Person1.Api.Tests;

public sealed class AgentCommissionConfigurationTests
{
    [Fact]
    public async Task Default_configuration_preserves_the_forty_percent_commission()
    {
        await using var fixture = await CreateFixtureAsync();

        var result = await fixture.CreateService().ProcessAgentCommissionAsync(fixture.PaymentId);

        Assert.NotNull(result);
        Assert.Equal(1m, result.Commission);
        Assert.Equal(1m, (await fixture.DbContext.Payments.SingleAsync()).CommissionAmount);
    }

    [Fact]
    public async Task Configured_rate_is_applied_with_existing_money_rounding()
    {
        await using var fixture = await CreateFixtureAsync();
        var service = fixture.CreateService(25m);

        var result = await service.ProcessAgentCommissionAsync(fixture.PaymentId);

        Assert.NotNull(result);
        Assert.Equal(0.63m, result.Commission);
        Assert.Equal(0.63m, (await fixture.DbContext.Payments.SingleAsync()).CommissionAmount);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(100, 2.50)]
    public async Task Commission_rate_accepts_zero_and_one_hundred_percent(
        decimal ratePercent,
        decimal expectedCommission)
    {
        await using var fixture = await CreateFixtureAsync();

        var result = await fixture.CreateService(ratePercent)
            .ProcessAgentCommissionAsync(fixture.PaymentId);

        Assert.NotNull(result);
        Assert.Equal(expectedCommission, result.Commission);
    }

    [Fact]
    public async Task Reprocessing_historical_commission_uses_its_persisted_value_not_current_rate()
    {
        await using var fixture = await CreateFixtureAsync();
        var originalService = fixture.CreateService();
        await originalService.ProcessAgentCommissionAsync(fixture.PaymentId);

        var updatedRateService = fixture.CreateService(25m);
        var result = await updatedRateService.ProcessAgentCommissionAsync(fixture.PaymentId);

        Assert.NotNull(result);
        Assert.Equal(1m, result.Commission);
        Assert.Equal(1m, (await fixture.DbContext.Payments.SingleAsync()).CommissionAmount);
        Assert.Single(await fixture.DbContext.AgentCommissions.ToListAsync());
        Assert.Single(await fixture.DbContext.LedgerEntries
            .Where(item => item.Type == "COMMISSION")
            .ToListAsync());
    }

    [Theory]
    [InlineData(-0.01)]
    [InlineData(100.01)]
    public async Task Commission_rates_outside_zero_to_one_hundred_percent_are_rejected(decimal ratePercent)
    {
        await using var fixture = await CreateFixtureAsync();

        Assert.Throws<ArgumentOutOfRangeException>(() => fixture.CreateService(ratePercent));
    }

    private static async Task<Fixture> CreateFixtureAsync()
    {
        var dbContext = new PayLinkDbContext(new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseInMemoryDatabase($"CommissionOptions-{Guid.NewGuid():N}")
            .Options);
        var adminId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var agentId = Guid.NewGuid();
        var billerId = Guid.NewGuid();
        var serviceId = Guid.NewGuid();
        var paymentId = Guid.NewGuid();
        var walletId = Guid.NewGuid();
        var now = DateTime.UtcNow;

        dbContext.Users.AddRange(
            new User
            {
                Id = adminId,
                Name = "Commission test administrator",
                Role = "Admin",
                PasswordHash = "test-only",
                CreatedAt = now
            },
            new User
            {
                Id = customerId,
                Name = "Commission test customer",
                Role = "Customer",
                PasswordHash = "test-only",
                CreatedAt = now
            },
            new User
            {
                Id = agentId,
                Name = "Commission test agent",
                Role = "Agent",
                PasswordHash = "test-only",
                CreatedAt = now
            });
        dbContext.Customers.Add(new Customer
        {
            UserId = customerId,
            VerificationLevel = "Basic",
            RegisteredAt = now
        });
        dbContext.Agents.Add(new Agent
        {
            UserId = agentId,
            ShopName = "Commission test agent shop"
        });
        dbContext.Wallets.Add(new Wallet
        {
            Id = walletId,
            OwnerUserId = agentId,
            OwnerType = "AGENT",
            Currency = "EGP"
        });
        dbContext.Billers.Add(new Biller
        {
            Id = billerId,
            Code = $"COMMISSION-{Guid.NewGuid():N}",
            Name = "Commission test biller",
            ServiceType = "Utility",
            Protocol = "REST",
            Status = "ACTIVE",
            AdapterKey = "test"
        });
        dbContext.BillerServices.Add(new BillerService
        {
            Id = serviceId,
            BillerId = billerId,
            Name = "Commission test service",
            MinAmount = 1m,
            MaxAmount = 10000m,
            Status = "ACTIVE"
        });
        dbContext.Payments.Add(new Payment
        {
            Id = paymentId,
            Reference = $"COMMISSION-{Guid.NewGuid():N}",
            CustomerId = customerId,
            AgentId = agentId,
            ServiceId = serviceId,
            Amount = 100m,
            Fee = 2.50m,
            Total = 102.50m,
            CommissionAmount = 0m,
            State = "Completed",
            MinAmountSnapshot = 1m,
            MaxAmountSnapshot = 10000m,
            CreatedAt = now,
            UpdatedAt = now
        });
        await dbContext.SaveChangesAsync();

        return new Fixture(dbContext, new TestActorContext(adminId), paymentId);
    }

    private sealed record Fixture(
        PayLinkDbContext DbContext,
        IAccountsAndWalletActorContext ActorContext,
        Guid PaymentId) : IAsyncDisposable
    {
        public FeesAndCommissionsService CreateService(decimal? ratePercent = null)
        {
            var options = new FeesAndCommissionsOptions();
            if (ratePercent.HasValue)
            {
                options.AgentCommissionRatePercent = ratePercent.Value;
            }

            return new FeesAndCommissionsService(
                new EfFeesAndCommissionsRepository(DbContext),
                ActorContext,
                new IFeeCalculationStrategy[]
                {
                    new FixedFeeStrategy(),
                    new PercentageFeeStrategy(),
                    new TieredFeeStrategy(),
                    new PromotionalFeeStrategy()
                },
                new EfAccountsAndWalletRepository(DbContext),
                TimeProvider.System,
                Options.Create(options));
        }

        public ValueTask DisposeAsync() => DbContext.DisposeAsync();
    }

    private sealed class TestActorContext(Guid adminId) : IAccountsAndWalletActorContext
    {
        public Guid? UserId => adminId;

        public string? Role => "Admin";

        public bool IsAuthenticated => true;
    }
}
