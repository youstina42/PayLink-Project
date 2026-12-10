using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PayLink.Api.Data;
using PayLink.Api.Modules.AccountsAndWallet.Application.Interfaces;
using PayLink.Api.Modules.AccountsAndWallet.Infrastructure.Persistence;
using PayLink.Api.Modules.FeesAndCommissions.Application.Configuration;
using PayLink.Api.Modules.FeesAndCommissions.Application.DTOs;
using PayLink.Api.Modules.FeesAndCommissions.Application.Interfaces;
using PayLink.Api.Modules.FeesAndCommissions.Application.Services;
using PayLink.Api.Modules.FeesAndCommissions.Domain;
using PayLink.Api.Modules.FeesAndCommissions.Infrastructure.Persistence;

namespace PayLink.Person1.Api.Tests;

public sealed class InitialFeeRuleProvisionerTests
{
    [Fact]
    public async Task Provisioning_uses_persisted_catalog_ids_and_configured_business_rules()
    {
        await using var fixture = await ProvisioningFixture.CreateAsync();
        var provisioner = fixture.CreateProvisioner();

        var provisioned = await provisioner.ProvisionAsync();
        var electricity = await fixture.GetRuleAsync(fixture.ProvisioningOptions.ElectricityServiceId);
        var water = await fixture.GetRuleAsync(fixture.ProvisioningOptions.WaterServiceId);
        var mobile = await fixture.GetRuleAsync(fixture.ProvisioningOptions.MobileTopUpServiceId);
        var internet = await fixture.GetRuleAsync(fixture.ProvisioningOptions.InternetServiceId);

        Assert.Equal(4, provisioned.Count);
        Assert.Equal(FeeRuleType.Fixed, electricity.Type);
        Assert.Equal(2.50m, electricity.Value);
        Assert.Equal(FeeRuleType.Fixed, water.Type);
        Assert.Equal(2.50m, water.Value);
        Assert.Equal(FeeRuleType.Percentage, mobile.Type);
        Assert.Equal(1.5m, mobile.Value);
        Assert.Equal(1m, mobile.MinimumFee);
        Assert.Equal(FeeRuleType.Tiered, internet.Type);
        Assert.Equal(0m, internet.Value);

        var lowerInternetQuote = await fixture.Service.CalculateFeeQuoteAsync(
            new FeeCalculationRequest(fixture.ProvisioningOptions.InternetServiceId, 200m));
        var upperInternetQuote = await fixture.Service.CalculateFeeQuoteAsync(
            new FeeCalculationRequest(fixture.ProvisioningOptions.InternetServiceId, 200.01m));
        var mobileMinimumQuote = await fixture.Service.CalculateFeeQuoteAsync(
            new FeeCalculationRequest(fixture.ProvisioningOptions.MobileTopUpServiceId, 10m));
        var mobilePercentageQuote = await fixture.Service.CalculateFeeQuoteAsync(
            new FeeCalculationRequest(fixture.ProvisioningOptions.MobileTopUpServiceId, 100m));

        Assert.Equal(2m, lowerInternetQuote.Fee);
        Assert.Equal(4m, upperInternetQuote.Fee);
        Assert.Equal(1m, mobileMinimumQuote.Fee);
        Assert.Equal(1.5m, mobilePercentageQuote.Fee);
    }

    [Fact]
    public async Task Provisioning_values_can_be_overridden_by_configuration()
    {
        await using var fixture = await ProvisioningFixture.CreateAsync();
        fixture.ProvisioningOptions.ElectricityFixedFee = 3.25m;
        fixture.ProvisioningOptions.MobileTopUpPercentage = 2m;
        fixture.ProvisioningOptions.InternetTierBoundary = 250m;
        fixture.ProvisioningOptions.InternetFeeThroughBoundary = 2.25m;
        fixture.ProvisioningOptions.InternetFeeAboveBoundary = 4.5m;

        await fixture.CreateProvisioner().ProvisionAsync();
        var electricity = await fixture.GetRuleAsync(fixture.ProvisioningOptions.ElectricityServiceId);
        var internetLower = await fixture.Service.CalculateFeeQuoteAsync(
            new FeeCalculationRequest(fixture.ProvisioningOptions.InternetServiceId, 250m));
        var internetUpper = await fixture.Service.CalculateFeeQuoteAsync(
            new FeeCalculationRequest(fixture.ProvisioningOptions.InternetServiceId, 250.01m));
        var mobile = await fixture.Service.CalculateFeeQuoteAsync(
            new FeeCalculationRequest(fixture.ProvisioningOptions.MobileTopUpServiceId, 100m));

        Assert.Equal(3.25m, electricity.Value);
        Assert.Equal(2.25m, internetLower.Fee);
        Assert.Equal(4.5m, internetUpper.Fee);
        Assert.Equal(2m, mobile.Fee);
    }

    [Fact]
    public async Task Repeated_provisioning_preserves_existing_administrator_changes()
    {
        await using var fixture = await ProvisioningFixture.CreateAsync();
        var provisioner = fixture.CreateProvisioner();
        var initial = await provisioner.ProvisionAsync();
        var electricityRule = initial.Single(rule =>
            rule.ServiceId == fixture.ProvisioningOptions.ElectricityServiceId);

        await fixture.Service.UpdateFeeRuleAsync(new UpdateFeeRuleRequest(
            electricityRule.FeeRuleId,
            fixture.AdminId,
            FeeRuleType.Fixed,
            3m,
            0m,
            "[]",
            "Approved local policy update"));
        await provisioner.ProvisionAsync();

        var rules = await fixture.Database.FeeRules
            .Where(rule => rule.ServiceId == fixture.ProvisioningOptions.ElectricityServiceId)
            .ToListAsync();
        Assert.Single(rules);
        Assert.Equal(3m, rules[0].Value);
    }

    [Fact]
    public async Task Provisioning_rejects_missing_or_duplicate_catalog_identifiers_before_writes()
    {
        await using var fixture = await ProvisioningFixture.CreateAsync();
        fixture.ProvisioningOptions.WaterServiceId = fixture.ProvisioningOptions.ElectricityServiceId;
        var provisioner = fixture.CreateProvisioner();

        await Assert.ThrowsAsync<OptionsValidationException>(() => provisioner.ProvisionAsync());

        Assert.Empty(await fixture.Database.FeeRules.ToListAsync());
        fixture.ProvisioningOptions.WaterServiceId = Guid.Empty;
        await Assert.ThrowsAsync<OptionsValidationException>(() => provisioner.ProvisionAsync());
    }

    [Fact]
    public async Task Provisioning_rejects_invalid_rule_values_before_any_write()
    {
        await using var fixture = await ProvisioningFixture.CreateAsync();
        fixture.ProvisioningOptions.ElectricityFixedFee = -0.01m;

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            fixture.CreateProvisioner().ProvisionAsync());

        Assert.Empty(await fixture.Database.FeeRules.ToListAsync());
    }

    private sealed class ProvisioningFixture : IAsyncDisposable
    {
        private readonly IAccountsAndWalletRepository _walletRepository;
        private readonly IFeesAndCommissionsRepository _feeRepository;

        private ProvisioningFixture(
            PayLinkDbContext database,
            Guid adminId,
            InitialFeeRuleProvisioningOptions options)
        {
            Database = database;
            AdminId = adminId;
            ProvisioningOptions = options;
            _walletRepository = new EfAccountsAndWalletRepository(database);
            _feeRepository = new EfFeesAndCommissionsRepository(database);
            Service = new FeesAndCommissionsService(
                _feeRepository,
                new FixedActorContext(adminId),
                [
                    new FixedFeeStrategy(),
                    new PercentageFeeStrategy(),
                    new TieredFeeStrategy(),
                    new PromotionalFeeStrategy()
                ],
                _walletRepository,
                TimeProvider.System);
        }

        public PayLinkDbContext Database { get; }

        public Guid AdminId { get; }

        public InitialFeeRuleProvisioningOptions ProvisioningOptions { get; }

        public FeesAndCommissionsService Service { get; }

        public static async Task<ProvisioningFixture> CreateAsync()
        {
            var database = new PayLinkDbContext(new DbContextOptionsBuilder<PayLinkDbContext>()
                .UseInMemoryDatabase($"FeeProvisioning-{Guid.NewGuid():N}")
                .Options);
            var adminId = Guid.NewGuid();
            var serviceIds = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
            var now = DateTime.UtcNow;
            database.Users.Add(new User
            {
                Id = adminId,
                Name = "Provisioning test administrator",
                Role = "Admin",
                PasswordHash = "test-only-hash",
                CreatedAt = now
            });

            for (var index = 0; index < serviceIds.Length; index++)
            {
                var billerId = Guid.NewGuid();
                database.Billers.Add(new Biller
                {
                    Id = billerId,
                    Code = $"PROVISION-{Guid.NewGuid():N}",
                    Name = $"Provisioning test biller {index}",
                    ServiceType = "Utility",
                    Protocol = "REST",
                    Status = "ACTIVE",
                    AdapterKey = "test"
                });
                database.BillerServices.Add(new BillerService
                {
                    Id = serviceIds[index],
                    BillerId = billerId,
                    Name = $"Provisioning test service {index}",
                    MinAmount = 1m,
                    MaxAmount = 10000m,
                    Status = "ACTIVE"
                });
            }

            await database.SaveChangesAsync();

            return new ProvisioningFixture(
                database,
                adminId,
                new InitialFeeRuleProvisioningOptions
                {
                    ElectricityServiceId = serviceIds[0],
                    WaterServiceId = serviceIds[1],
                    MobileTopUpServiceId = serviceIds[2],
                    InternetServiceId = serviceIds[3]
                });
        }

        public InitialFeeRuleProvisioner CreateProvisioner() =>
            new(Service, Microsoft.Extensions.Options.Options.Create(ProvisioningOptions));

        public Task<FeeRuleDto> GetRuleAsync(Guid serviceId) =>
            _feeRepository.Query<FeeRule>()
                .Where(rule => rule.ServiceId == serviceId)
                .Select(rule => new FeeRuleDto(
                    rule.Id,
                    rule.ServiceId,
                    Enum.Parse<FeeRuleType>(rule.Type),
                    rule.Value,
                    rule.MinFee,
                    rule.Tiers))
                .SingleAsync();

        public ValueTask DisposeAsync() => Database.DisposeAsync();
    }

    private sealed class FixedActorContext(Guid adminId) : IAccountsAndWalletActorContext
    {
        public bool IsAuthenticated => true;

        public Guid? UserId => adminId;

        public string? Role => "Admin";
    }
}
