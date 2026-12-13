using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PayLink.Api.Data;
using PayLink.Api.Modules.AccountsAndWallet.Application.DTOs;
using PayLink.Api.Modules.AccountsAndWallet.Application.Interfaces;
using PayLink.Api.Modules.AccountsAndWallet.Application.Services;
using PayLink.Api.Modules.AccountsAndWallet.Domain;
using PayLink.Api.Modules.AccountsAndWallet.Infrastructure.Persistence;
using PayLink.Api.Modules.FeesAndCommissions.Application.Configuration;
using PayLink.Api.Modules.FeesAndCommissions.Application.DTOs;
using PayLink.Api.Modules.FeesAndCommissions.Application.Services;
using PayLink.Api.Modules.FeesAndCommissions.Domain;
using PayLink.Api.Modules.FeesAndCommissions.Infrastructure.Persistence;

namespace PayLink.Person1.Api.Tests;

public sealed class Person1SqlServerIntegrationTests
{
    [SqlServerIntegrationFact]
    public async Task Initial_fee_provisioning_persists_the_configured_default_rules()
    {
        using var timeout = NewTimeout();
        await using var database = await Person1SqlServerDatabase.CreateAsync(timeout.Token);
        var actor = await SeedUserAsync(database.Context, "System", timeout.Token);
        var catalog = await SeedInitialFeeCatalogAsync(database.Context, timeout.Token);
        var service = CreateFeesService(database.Context, actor, "System");
        var provisioner = CreateProvisioner(service, catalog);

        var provisioned = await provisioner.ProvisionAsync(timeout.Token);

        Assert.Equal(4, provisioned.Count);
        Assert.Equal(4, await database.Context.FeeRules.CountAsync(timeout.Token));
        Assert.Equal("Fixed", await database.Context.FeeRules
            .Where(item => item.ServiceId == catalog.ElectricityServiceId)
            .Select(item => item.Type)
            .SingleAsync(timeout.Token));
        Assert.Equal(2.50m, await database.Context.FeeRules
            .Where(item => item.ServiceId == catalog.ElectricityServiceId)
            .Select(item => item.Value)
            .SingleAsync(timeout.Token));
        Assert.Equal("Fixed", await database.Context.FeeRules
            .Where(item => item.ServiceId == catalog.WaterServiceId)
            .Select(item => item.Type)
            .SingleAsync(timeout.Token));
        Assert.Equal(2.50m, await database.Context.FeeRules
            .Where(item => item.ServiceId == catalog.WaterServiceId)
            .Select(item => item.Value)
            .SingleAsync(timeout.Token));
        Assert.Equal("Percentage", await database.Context.FeeRules
            .Where(item => item.ServiceId == catalog.MobileServiceId)
            .Select(item => item.Type)
            .SingleAsync(timeout.Token));
        Assert.Equal(1.5m, await database.Context.FeeRules
            .Where(item => item.ServiceId == catalog.MobileServiceId)
            .Select(item => item.Value)
            .SingleAsync(timeout.Token));
        Assert.Equal(1m, await database.Context.FeeRules
            .Where(item => item.ServiceId == catalog.MobileServiceId)
            .Select(item => item.MinFee)
            .SingleAsync(timeout.Token));
        Assert.Equal("Tiered", await database.Context.FeeRules
            .Where(item => item.ServiceId == catalog.InternetServiceId)
            .Select(item => item.Type)
            .SingleAsync(timeout.Token));
        Assert.Equal(2.50m, (await service.CalculateFeeAsync(
            new FeeCalculationRequest(catalog.ElectricityServiceId, 100m),
            timeout.Token)).Fee);
        Assert.Equal(2.50m, (await service.CalculateFeeAsync(
            new FeeCalculationRequest(catalog.WaterServiceId, 100m),
            timeout.Token)).Fee);
        Assert.Equal(1m, (await service.CalculateFeeAsync(
            new FeeCalculationRequest(catalog.MobileServiceId, 10m),
            timeout.Token)).Fee);
        Assert.Equal(2m, (await service.CalculateFeeAsync(
            new FeeCalculationRequest(catalog.InternetServiceId, 200m),
            timeout.Token)).Fee);
        Assert.Equal(4m, (await service.CalculateFeeAsync(
            new FeeCalculationRequest(catalog.InternetServiceId, 200.01m),
            timeout.Token)).Fee);
    }

    [SqlServerIntegrationFact]
    public async Task Repeated_fee_provisioning_preserves_administrator_changes_without_duplicates()
    {
        using var timeout = NewTimeout();
        await using var database = await Person1SqlServerDatabase.CreateAsync(timeout.Token);
        var actor = await SeedUserAsync(database.Context, "Admin", timeout.Token);
        var catalog = await SeedInitialFeeCatalogAsync(database.Context, timeout.Token);
        var service = CreateFeesService(database.Context, actor, "Admin");
        var provisioner = CreateProvisioner(service, catalog);
        var initial = await provisioner.ProvisionAsync(timeout.Token);
        var electricityRule = initial.Single(item => item.ServiceId == catalog.ElectricityServiceId);

        await service.UpdateFeeRuleAsync(new UpdateFeeRuleRequest(
            electricityRule.FeeRuleId,
            actor,
            FeeRuleType.Fixed,
            3.25m,
            0m,
            "[]",
            "Approved SQL Server integration update"), timeout.Token);
        await provisioner.ProvisionAsync(timeout.Token);

        await using var verification = database.CreateContext();
        var rule = await verification.FeeRules
            .AsNoTracking()
            .SingleAsync(item => item.ServiceId == catalog.ElectricityServiceId, timeout.Token);
        Assert.Equal(3.25m, rule.Value);
        Assert.Equal(4, await verification.FeeRules.CountAsync(timeout.Token));
    }

    [SqlServerIntegrationFact]
    public async Task Concurrent_fee_provisioning_with_independent_contexts_creates_one_rule_per_service()
    {
        using var timeout = NewTimeout();
        await using var database = await Person1SqlServerDatabase.CreateAsync(timeout.Token);
        var actor = await SeedUserAsync(database.Context, "System", timeout.Token);
        var catalog = await SeedInitialFeeCatalogAsync(database.Context, timeout.Token);
        var ready = 0;
        var startGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ =>
        {
            await using var context = database.CreateContext();
            var service = CreateFeesService(context, actor, "System");
            if (Interlocked.Increment(ref ready) == 2)
            {
                startGate.TrySetResult(true);
            }

            await startGate.Task.WaitAsync(timeout.Token);
            await CreateProvisioner(service, catalog).ProvisionAsync(timeout.Token);
        }));

        await using var verification = database.CreateContext();
        Assert.Equal(4, await verification.FeeRules.CountAsync(timeout.Token));
        foreach (var serviceId in catalog.ServiceIds)
        {
            Assert.Equal(1, await verification.FeeRules
                .CountAsync(item => item.ServiceId == serviceId, timeout.Token));
        }
    }

    [SqlServerIntegrationFact]
    public async Task Updated_payment_limits_persist_and_change_subsequent_validation()
    {
        using var timeout = NewTimeout();
        await using var database = await Person1SqlServerDatabase.CreateAsync(timeout.Token);
        var adminId = await SeedUserAsync(database.Context, "Admin", timeout.Token);
        var customer = await SeedCustomerAsync(database.Context, timeout.Token);
        var adminService = CreateAccountsService(database.Context, adminId, "Admin");

        await adminService.UpdatePaymentLimitRuleAsync(new UpdatePaymentLimitRuleRequest(
            VerificationLevel.Basic,
            adminId,
            10m,
            50m,
            20m,
            "SQL Server configurable limit test"), timeout.Token);

        await using var verification = database.CreateContext();
        var persisted = await verification.LimitRules
            .AsNoTracking()
            .SingleAsync(item => item.VerificationLevel == "Basic", timeout.Token);
        Assert.Equal(10m, persisted.MinPayment);
        Assert.Equal(50m, persisted.MaxPayment);
        Assert.Equal(20m, persisted.DailyLimit);

        var validator = CreateAccountsService(verification, adminId, "Admin");
        await validator.ValidatePaymentAsync(
            new PaymentLimitCheckRequest(customer, 10m), timeout.Token);
        var belowMinimum = await Assert.ThrowsAsync<PaymentLimitExceededException>(() =>
            validator.ValidatePaymentAsync(new PaymentLimitCheckRequest(customer, 5m), timeout.Token));
        var aboveMaximum = await Assert.ThrowsAsync<PaymentLimitExceededException>(() =>
            validator.ValidatePaymentAsync(new PaymentLimitCheckRequest(customer, 51m), timeout.Token));
        var dailyLimit = await Assert.ThrowsAsync<PaymentLimitExceededException>(() =>
            validator.ValidatePaymentAsync(new PaymentLimitCheckRequest(customer, 21m), timeout.Token));

        Assert.Equal("single-payment", belowMinimum.LimitName);
        Assert.Equal("single-payment", aboveMaximum.LimitName);
        Assert.Equal("daily", dailyLimit.LimitName);
    }

    [SqlServerIntegrationFact]
    public async Task Promotion_period_persists_and_changes_fee_calculations_at_date_boundaries()
    {
        using var timeout = NewTimeout();
        await using var database = await Person1SqlServerDatabase.CreateAsync(timeout.Token);
        var adminId = await SeedUserAsync(database.Context, "Admin", timeout.Token);
        var catalog = await SeedSingleFeeServiceAsync(database.Context, timeout.Token);
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 8, 15, 12, 0, 0, TimeSpan.Zero));
        var service = CreateFeesService(database.Context, adminId, "Admin", clock);
        var promotion = await service.CreatePromotionAsync(new CreatePromotionRequest(
            catalog.BillerId,
            adminId,
            new DateOnly(2026, 8, 15),
            new DateOnly(2026, 8, 15),
            "SQL Server promotion test"), timeout.Token);

        await using var verification = database.CreateContext();
        var persisted = await verification.Promotions
            .AsNoTracking()
            .SingleAsync(item => item.Id == promotion.PromotionId, timeout.Token);
        Assert.Equal(new DateOnly(2026, 8, 15), persisted.StartDate);
        Assert.Equal(persisted.StartDate, persisted.EndDate);
        Assert.Equal(0m, (await CreateFeesService(verification, adminId, "Admin", clock)
            .CalculateFeeAsync(new FeeCalculationRequest(catalog.ServiceId, 100m), timeout.Token)).Fee);

        clock.SetUtcNow(new DateTimeOffset(2026, 8, 16, 0, 0, 0, TimeSpan.Zero));
        var normalFee = await CreateFeesService(verification, adminId, "Admin", clock)
            .CalculateFeeAsync(new FeeCalculationRequest(catalog.ServiceId, 100m), timeout.Token);
        Assert.Equal(2m, normalFee.Fee);
        Assert.Null(normalFee.PromotionId);
    }

    [SqlServerIntegrationFact]
    public async Task Concurrent_overlapping_promotions_cannot_both_be_persisted()
    {
        using var timeout = NewTimeout();
        await using var database = await Person1SqlServerDatabase.CreateAsync(timeout.Token);
        var adminId = await SeedUserAsync(database.Context, "Admin", timeout.Token);
        var catalog = await SeedSingleFeeServiceAsync(database.Context, timeout.Token);
        var requests = Enumerable.Range(0, 2).Select(_ => new CreatePromotionRequest(
            catalog.BillerId,
            adminId,
            new DateOnly(2026, 8, 1),
            new DateOnly(2026, 8, 31),
            "Concurrent overlap test")).ToArray();
        var ready = 0;
        var startGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var outcomes = await Task.WhenAll(requests.Select(async request =>
        {
            await using var context = database.CreateContext();
            var service = CreateFeesService(context, adminId, "Admin");
            if (Interlocked.Increment(ref ready) == 2)
            {
                startGate.TrySetResult(true);
            }

            await startGate.Task.WaitAsync(timeout.Token);
            try
            {
                await service.CreatePromotionAsync(request, timeout.Token);
                return true;
            }
            catch (InvalidOperationException exception) when (
                exception.Message.Contains("overlaps an existing promotion", StringComparison.Ordinal))
            {
                return false;
            }
        }));

        await using var verification = database.CreateContext();
        Assert.Single(outcomes, created => created);
        Assert.Single(outcomes, created => !created);
        Assert.Equal(1, await verification.Promotions
            .CountAsync(item => item.BillerId == catalog.BillerId, timeout.Token));
    }

    [SqlServerIntegrationFact]
    public async Task Commission_rate_changes_preserve_historical_credit_and_parallel_retries()
    {
        using var timeout = NewTimeout();
        await using var database = await Person1SqlServerDatabase.CreateAsync(timeout.Token);
        var systemId = await SeedUserAsync(database.Context, "System", timeout.Token);
        var fixture = await SeedAgentPaymentAsync(database.Context, timeout.Token);
        var initialService = CreateFeesService(database.Context, systemId, "System", commissionRate: 40m);

        var original = await initialService.ProcessAgentCommissionAsync(fixture.PaymentId, timeout.Token);
        Assert.NotNull(original);
        Assert.Equal(1m, original.Commission);

        var ready = 0;
        var startGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ =>
        {
            await using var context = database.CreateContext();
            var service = CreateFeesService(context, systemId, "System", commissionRate: 25m);
            if (Interlocked.Increment(ref ready) == 2)
            {
                startGate.TrySetResult(true);
            }

            await startGate.Task.WaitAsync(timeout.Token);
            var historical = await service.ProcessAgentCommissionAsync(fixture.PaymentId, timeout.Token);
            Assert.NotNull(historical);
            Assert.Equal(1m, historical.Commission);
        }));

        await using var verification = database.CreateContext();
        var commission = await verification.AgentCommissions
            .AsNoTracking()
            .SingleAsync(item => item.PaymentId == fixture.PaymentId, timeout.Token);
        var payment = await verification.Payments
            .AsNoTracking()
            .SingleAsync(item => item.Id == fixture.PaymentId, timeout.Token);
        var ledgerCredits = await verification.LedgerEntries
            .AsNoTracking()
            .Where(item => item.PaymentId == fixture.PaymentId && item.Type == "COMMISSION")
            .ToListAsync(timeout.Token);

        Assert.Equal(1m, commission.Amount);
        Assert.Equal(1m, payment.CommissionAmount);
        Assert.Single(ledgerCredits);
        Assert.Equal(1m, ledgerCredits[0].Amount);
        Assert.Equal(ledgerCredits[0].Id, commission.LedgerEntryId);
    }

    private static CancellationTokenSource NewTimeout() =>
        new(TimeSpan.FromSeconds(90));

    private static async Task<Guid> SeedUserAsync(
        PayLinkDbContext context,
        string role,
        CancellationToken cancellationToken)
    {
        var id = Guid.NewGuid();
        context.Users.Add(new User
        {
            Id = id,
            Name = $"Person 1 SQL {role}",
            Role = role,
            PasswordHash = "test-only-hash",
            CreatedAt = DateTime.UtcNow
        });
        await context.SaveChangesAsync(cancellationToken);
        return id;
    }

    private static async Task<Guid> SeedCustomerAsync(
        PayLinkDbContext context,
        CancellationToken cancellationToken)
    {
        var userId = await SeedUserAsync(context, "Customer", cancellationToken);
        context.Customers.Add(new Customer
        {
            UserId = userId,
            VerificationLevel = "Basic",
            RegisteredAt = DateTime.UtcNow
        });
        context.Accounts.Add(new Account
        {
            Id = Guid.NewGuid(),
            CustomerId = userId,
            Status = "ACTIVE"
        });
        context.Wallets.Add(new Wallet
        {
            Id = Guid.NewGuid(),
            OwnerUserId = userId,
            OwnerType = "CUSTOMER",
            Currency = "EGP"
        });
        await context.SaveChangesAsync(cancellationToken);
        return userId;
    }

    private static async Task<CatalogFixture> SeedInitialFeeCatalogAsync(
        PayLinkDbContext context,
        CancellationToken cancellationToken)
    {
        var serviceIds = new Guid[4];
        for (var index = 0; index < serviceIds.Length; index++)
        {
            var billerId = Guid.NewGuid();
            serviceIds[index] = Guid.NewGuid();
            context.Billers.Add(CreateBiller(billerId));
            context.BillerServices.Add(CreateService(serviceIds[index], billerId, $"Catalog service {index}"));
        }

        await context.SaveChangesAsync(cancellationToken);
        return new CatalogFixture(serviceIds[0], serviceIds[1], serviceIds[2], serviceIds[3]);
    }

    private static async Task<CatalogServiceFixture> SeedSingleFeeServiceAsync(
        PayLinkDbContext context,
        CancellationToken cancellationToken)
    {
        var billerId = Guid.NewGuid();
        var serviceId = Guid.NewGuid();
        context.Billers.Add(CreateBiller(billerId));
        context.BillerServices.Add(CreateService(serviceId, billerId, "Promotional SQL service"));
        context.FeeRules.Add(new FeeRule
        {
            Id = Guid.NewGuid(),
            ServiceId = serviceId,
            Type = FeeRuleType.Fixed.ToString(),
            Value = 2m,
            MinFee = 0m,
            Tiers = "[]"
        });
        await context.SaveChangesAsync(cancellationToken);
        return new CatalogServiceFixture(billerId, serviceId);
    }

    private static async Task<AgentPaymentFixture> SeedAgentPaymentAsync(
        PayLinkDbContext context,
        CancellationToken cancellationToken)
    {
        var customerId = await SeedCustomerAsync(context, cancellationToken);
        var agentId = await SeedUserAsync(context, "Agent", cancellationToken);
        var billerId = Guid.NewGuid();
        var serviceId = Guid.NewGuid();
        var walletId = Guid.NewGuid();
        var paymentId = Guid.NewGuid();
        var now = DateTime.UtcNow;

        context.Agents.Add(new Agent { UserId = agentId, ShopName = "SQL agent" });
        context.Wallets.Add(new Wallet
        {
            Id = walletId,
            OwnerUserId = agentId,
            OwnerType = "AGENT",
            Currency = "EGP"
        });
        context.Billers.Add(CreateBiller(billerId));
        context.BillerServices.Add(CreateService(serviceId, billerId, "Agent payment service"));
        context.Payments.Add(new Payment
        {
            Id = paymentId,
            Reference = $"P1-{Guid.NewGuid():N}",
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
        await context.SaveChangesAsync(cancellationToken);
        return new AgentPaymentFixture(paymentId);
    }

    private static FeesAndCommissionsService CreateFeesService(
        PayLinkDbContext context,
        Guid actorId,
        string role,
        TimeProvider? timeProvider = null,
        decimal commissionRate = 40m) =>
        new(
            new EfFeesAndCommissionsRepository(context),
            new TestActorContext(actorId, role),
            [
                new FixedFeeStrategy(),
                new PercentageFeeStrategy(),
                new TieredFeeStrategy(),
                new PromotionalFeeStrategy()
            ],
            new EfAccountsAndWalletRepository(context),
            timeProvider ?? TimeProvider.System,
            Options.Create(new FeesAndCommissionsOptions
            {
                AgentCommissionRatePercent = commissionRate
            }));

    private static AccountsAndWalletService CreateAccountsService(
        PayLinkDbContext context,
        Guid actorId,
        string role) =>
        new(new EfAccountsAndWalletRepository(context), new TestActorContext(actorId, role));

    private static InitialFeeRuleProvisioner CreateProvisioner(
        FeesAndCommissionsService service,
        CatalogFixture catalog) =>
        new(service, Options.Create(new InitialFeeRuleProvisioningOptions
        {
            ElectricityServiceId = catalog.ElectricityServiceId,
            WaterServiceId = catalog.WaterServiceId,
            MobileTopUpServiceId = catalog.MobileServiceId,
            InternetServiceId = catalog.InternetServiceId
        }));

    private static Biller CreateBiller(Guid id) =>
        new()
        {
            Id = id,
            Code = $"P1-{Guid.NewGuid():N}",
            Name = $"Person 1 SQL test biller {id:N}",
            ServiceType = "Utility",
            Protocol = "REST",
            Status = "ACTIVE",
            AdapterKey = "test"
        };

    private static BillerService CreateService(Guid id, Guid billerId, string name) =>
        new()
        {
            Id = id,
            BillerId = billerId,
            Name = name,
            MinAmount = 1m,
            MaxAmount = 10000m,
            Status = "ACTIVE"
        };

    private sealed record CatalogFixture(
        Guid ElectricityServiceId,
        Guid WaterServiceId,
        Guid MobileServiceId,
        Guid InternetServiceId)
    {
        public IReadOnlyList<Guid> ServiceIds =>
            [ElectricityServiceId, WaterServiceId, MobileServiceId, InternetServiceId];
    }

    private sealed record CatalogServiceFixture(Guid BillerId, Guid ServiceId);

    private sealed record AgentPaymentFixture(Guid PaymentId);

    private sealed class TestActorContext(Guid actorId, string role) : IAccountsAndWalletActorContext
    {
        public bool IsAuthenticated => true;

        public Guid? UserId => actorId;

        public string? Role => role;
    }

    private sealed class MutableTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        private DateTimeOffset _utcNow = utcNow;

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void SetUtcNow(DateTimeOffset value) => _utcNow = value;
    }
}

internal sealed class SqlServerIntegrationFactAttribute : FactAttribute
{
    public SqlServerIntegrationFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(
                Person1SqlServerDatabase.ConnectionStringEnvironmentVariable)))
        {
            Skip =
                $"Set {Person1SqlServerDatabase.ConnectionStringEnvironmentVariable} to run SQL Server integration tests; the connection value is never logged.";
        }
    }
}
