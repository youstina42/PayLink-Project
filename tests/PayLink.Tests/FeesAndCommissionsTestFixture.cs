using Microsoft.EntityFrameworkCore;
using PayLink.Api.Data;
using PayLink.Api.Modules.AccountsAndWallet.Application.Interfaces;
using PayLink.Api.Modules.FeesAndCommissions.Application.Interfaces;
using PayLink.Api.Modules.FeesAndCommissions.Application.Services;
using PayLink.Api.Modules.FeesAndCommissions.Domain;
using PayLink.Api.Modules.FeesAndCommissions.Infrastructure.Persistence;

namespace PayLink.Tests;

internal sealed record FeeServiceFixture(
    Guid BillerId,
    Guid ServiceId,
    Guid FeeRuleId);

internal sealed class FeesAndCommissionsTestFixture : IAsyncDisposable
{
    private FeesAndCommissionsTestFixture(PayLinkDbContext dbContext, TimeProvider timeProvider)
    {
        DbContext = dbContext;
        TimeProvider = timeProvider;
        ActorContext = new TestAccountsAndWalletActorContext();
        Service = new FeesAndCommissionsService(
            new EfFeesAndCommissionsRepository(dbContext),
            ActorContext,
            new IFeeCalculationStrategy[]
            {
                new FixedFeeStrategy(),
                new PercentageFeeStrategy(),
                new TieredFeeStrategy(),
                new PromotionalFeeStrategy()
            },
            new PayLink.Api.Modules.AccountsAndWallet.Infrastructure.Persistence.EfAccountsAndWalletRepository(dbContext),
            timeProvider);
    }

    public PayLinkDbContext DbContext { get; }

    public TestAccountsAndWalletActorContext ActorContext { get; }

    public TimeProvider TimeProvider { get; }

    public IFeesAndCommissionsService Service { get; }

    public DateTime CurrentTimeUtc => TimeProvider.GetUtcNow().UtcDateTime;

    public DateOnly Today => DateOnly.FromDateTime(CurrentTimeUtc);

    public Guid AdminId { get; private set; }

    public Guid CustomerId { get; private set; }

    public Guid AgentId { get; private set; }

    public Guid AgentWalletId { get; private set; }

    public FeeServiceFixture Electricity { get; private set; } = null!;

    public FeeServiceFixture Water { get; private set; } = null!;

    public FeeServiceFixture Mobile { get; private set; } = null!;

    public FeeServiceFixture Internet { get; private set; } = null!;

    public static async Task<FeesAndCommissionsTestFixture> CreateAsync(
        DbContextOptions<PayLinkDbContext>? options = null,
        DateTimeOffset? currentTimeUtc = null)
    {
        options ??= new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseInMemoryDatabase($"FeesAndCommissionsTests-{Guid.NewGuid():N}")
            .Options;

        var fixture = new FeesAndCommissionsTestFixture(
            new PayLinkDbContext(options),
            new FixedTimeProvider(currentTimeUtc ?? new DateTimeOffset(2026, 1, 15, 12, 0, 0, TimeSpan.Zero)));
        await fixture.SeedAsync();
        fixture.ActorContext.Authenticate(fixture.AdminId, "Admin");
        return fixture;
    }

    public async Task<Payment> CreatePaymentAsync(
        string state = "Completed",
        decimal amount = 100m,
        decimal fee = 2.50m,
        Guid? agentId = null)
    {
        var payment = new Payment
        {
            Id = Guid.NewGuid(),
            Reference = $"FEE-TEST-{Guid.NewGuid():N}",
            CustomerId = CustomerId,
            AgentId = agentId,
            ServiceId = Electricity.ServiceId,
            Amount = amount,
            Fee = fee,
            Total = amount + fee,
            CommissionAmount = 0m,
            State = state,
            MinAmountSnapshot = 1m,
            MaxAmountSnapshot = 10000m,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        DbContext.Payments.Add(payment);
        await DbContext.SaveChangesAsync();
        return payment;
    }

    public async Task AddPromotionAsync(Guid billerId, DateOnly startDate, DateOnly endDate)
    {
        DbContext.Promotions.Add(new Promotion
        {
            Id = Guid.NewGuid(),
            BillerId = billerId,
            StartDate = startDate,
            EndDate = endDate
        });
        await DbContext.SaveChangesAsync();
    }

    public async ValueTask DisposeAsync() =>
        await DbContext.DisposeAsync();

    private async Task SeedAsync()
    {
        AdminId = Guid.NewGuid();
        CustomerId = Guid.NewGuid();
        AgentId = Guid.NewGuid();
        AgentWalletId = Guid.NewGuid();
        var now = DateTime.UtcNow;

        DbContext.Users.AddRange(
            new User
            {
                Id = AdminId,
                Name = "Test admin",
                Role = "Admin",
                PasswordHash = "test-hash",
                CreatedAt = now
            },
            new User
            {
                Id = CustomerId,
                Name = "Test customer",
                Role = "Customer",
                PasswordHash = "test-hash",
                CreatedAt = now
            },
            new User
            {
                Id = AgentId,
                Name = "Test agent",
                Role = "Agent",
                PasswordHash = "test-hash",
                CreatedAt = now
            });
        DbContext.Customers.Add(new Customer
        {
            UserId = CustomerId,
            VerificationLevel = "Basic",
            RegisteredAt = now
        });
        DbContext.Agents.Add(new Agent
        {
            UserId = AgentId,
            ShopName = "Test agent shop"
        });
        DbContext.Wallets.Add(new Wallet
        {
            Id = AgentWalletId,
            OwnerUserId = AgentId,
            OwnerType = "AGENT",
            Currency = "EGP"
        });

        Electricity = AddService("Electricity", "Fixed", 2.50m, 0m, "[]");
        Water = AddService("Water", "Fixed", 2.50m, 0m, "[]");
        Mobile = AddService("Mobile top-up", "Percentage", 1.5m, 1m, "[]");
        Internet = AddService(
            "Internet",
            "Tiered",
            0m,
            0m,
            """[{"upTo":200.00,"fee":2.00},{"upTo":null,"fee":4.00}]""");

        await DbContext.SaveChangesAsync();
    }

    private FeeServiceFixture AddService(
        string serviceType,
        string ruleType,
        decimal value,
        decimal minimumFee,
        string tiers)
    {
        var billerId = Guid.NewGuid();
        var serviceId = Guid.NewGuid();
        var feeRuleId = Guid.NewGuid();
        DbContext.Billers.Add(new Biller
        {
            Id = billerId,
            Code = $"FEE-{Guid.NewGuid():N}",
            Name = $"{serviceType} test biller",
            ServiceType = serviceType,
            Protocol = "REST",
            Status = "ACTIVE",
            AdapterKey = "test"
        });
        DbContext.BillerServices.Add(new BillerService
        {
            Id = serviceId,
            BillerId = billerId,
            Name = serviceType,
            MinAmount = 1m,
            MaxAmount = 10000m,
            Status = "ACTIVE"
        });
        DbContext.FeeRules.Add(new FeeRule
        {
            Id = feeRuleId,
            ServiceId = serviceId,
            Type = ruleType,
            Value = value,
            MinFee = minimumFee,
            Tiers = tiers
        });
        return new FeeServiceFixture(billerId, serviceId, feeRuleId);
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
