using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PayLink.Api.Data;
using PayLink.Api.Modules.AccountsAndWallet.Application.Interfaces;
using PayLink.Api.Modules.AccountsAndWallet.Application.Services;
using PayLink.Api.Modules.AccountsAndWallet.Infrastructure.Persistence;
using PayLink.Api.Modules.BillerCatalog.Application.Validators;
using PayLink.Api.Modules.FeesAndCommissions.Application.Configuration;
using PayLink.Api.Modules.FeesAndCommissions.Application.Interfaces;
using PayLink.Api.Modules.FeesAndCommissions.Application.Services;
using PayLink.Api.Modules.FeesAndCommissions.Domain;
using PayLink.Api.Modules.FeesAndCommissions.Infrastructure.Persistence;
using PayLink.Api.Modules.Payments.Application.Configuration;
using PayLink.Api.Modules.Payments.Application.DTOs;
using PayLink.Api.Modules.Payments.Application.Interfaces;
using PayLink.Api.Modules.Payments.Application.Services;
using PayLink.Api.Modules.Payments.Domain;
using PayLink.Api.Modules.Payments.Infrastructure.Security;

namespace PayLink.Tests;

public sealed class PaymentHoldAtomicitySqlServerIntegrationTests
{
    [SqlServerIntegrationFact]
    public async Task Failed_funds_held_transition_rolls_back_wallet_hold_and_ledger_atomically()
    {
        await using var database = await IsolatedSqlServerDatabase.CreateAsync();
        var customer = await AccountsAndWalletTestData.CreateCustomerAsync(database.Context);
        await AccountsAndWalletTestData.AddCreditAsync(database.Context, customer.WalletId, 100m);
        var serviceId = await SeedBillableServiceWithFeeAsync(database.Context, fixedFee: 2.50m);

        var paymentId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        database.Context.Payments.Add(new Payment
        {
            Id = paymentId,
            Reference = $"PAY-ATOM-{Guid.NewGuid():N}"[..24],
            CustomerId = customer.UserId,
            ServiceId = serviceId,
            Amount = 25m,
            Fee = 0m,
            Total = 25m,
            State = PaymentStates.Initiated,
            MinAmountSnapshot = 5m,
            MaxAmountSnapshot = 10000m,
            BillerInputsJson = "{\"meterNumber\":\"MTR-ATOM-1\"}",
            CreatedAt = now,
            UpdatedAt = now
        });
        await database.Context.SaveChangesAsync();

        var connectionString = database.Context.Database.GetConnectionString()!;

        // Inject a failure on the exact SaveChanges call that persists Initiated -> FundsHeld.
        var faultInterceptor = new FailOnFundsHeldTransitionInterceptor();
        await using (var failingContext = CreateContextWithInterceptor(connectionString, faultInterceptor))
        {
            var pipeline = BuildPipeline(failingContext, connectionString);
            await Assert.ThrowsAsync<InvalidOperationException>(() => pipeline.ExecuteAsync(paymentId));
        }

        Assert.True(faultInterceptor.Triggered, "Fault interceptor must trigger on FundsHeld transition.");

        // Fresh DbContext must observe ZERO committed holds, ZERO HOLD ledger entries, and ZERO FundsHeld audits.
        await using (var verifyContext = database.CreateContext())
        {
            var persistedPayment = await verifyContext.Payments.AsNoTracking().SingleAsync(p => p.Id == paymentId);
            Assert.Equal(PaymentStates.Initiated, persistedPayment.State);

            var holds = await verifyContext.FundsHolds.AsNoTracking().Where(h => h.PaymentId == paymentId).ToListAsync();
            Assert.Empty(holds);

            var holdLedgers = await verifyContext.LedgerEntries
                .AsNoTracking()
                .Where(l => l.PaymentId == paymentId && l.Type == "HOLD")
                .ToListAsync();
            Assert.Empty(holdLedgers);

            var heldAudits = await verifyContext.AuditLogEntries
                .AsNoTracking()
                .Where(a => a.Action == "FundsHeld")
                .ToListAsync();
            Assert.Empty(heldAudits);

            var actorContext = new TestAccountsAndWalletActorContext();
            actorContext.Authenticate(customer.UserId, "Customer");
            var walletService = new AccountsAndWalletService(
                new EfAccountsAndWalletRepository(verifyContext),
                actorContext);
            var balance = await walletService.GetWalletBalanceAsync(customer.UserId);
            Assert.Equal(100m, balance.AvailableBalance);
            Assert.Equal(0m, balance.HeldBalance);
        }

        // Subsequent clean execution succeeds without duplicate holds or fee corruption.
        await using (var retryContext = database.CreateContext())
        {
            var pipeline = BuildPipeline(retryContext, connectionString);
            await pipeline.ExecuteAsync(paymentId);
        }

        await using (var finalContext = database.CreateContext())
        {
            var completed = await finalContext.Payments.AsNoTracking().SingleAsync(p => p.Id == paymentId);
            Assert.Equal(PaymentStates.Completed, completed.State);
            Assert.Equal(2.50m, completed.Fee);
            Assert.Equal(27.50m, completed.Total);

            var hold = await finalContext.FundsHolds.AsNoTracking().SingleAsync(h => h.PaymentId == paymentId);
            Assert.Equal("CAPTURED", hold.Status);

            var actorContext = new TestAccountsAndWalletActorContext();
            actorContext.Authenticate(customer.UserId, "Customer");
            var walletService = new AccountsAndWalletService(
                new EfAccountsAndWalletRepository(finalContext),
                actorContext);
            var balance = await walletService.GetWalletBalanceAsync(customer.UserId);
            Assert.Equal(72.50m, balance.AvailableBalance);
            Assert.Equal(0m, balance.HeldBalance);
        }
    }

    [SqlServerIntegrationFact]
    public async Task Concurrent_different_customer_payments_complete_without_serialization_deadlocks()
    {
        await using var database = await IsolatedSqlServerDatabase.CreateAsync();
        var serviceId = await SeedBillableServiceWithFeeAsync(database.Context, fixedFee: 2.50m);

        const int customerCount = 12;
        var items = new List<(CustomerFixture Customer, Guid PaymentId)>(customerCount);
        var now = DateTime.UtcNow;

        for (var i = 0; i < customerCount; i++)
        {
            var customer = await AccountsAndWalletTestData.CreateCustomerAsync(database.Context);
            await AccountsAndWalletTestData.AddCreditAsync(database.Context, customer.WalletId, 100m);
            var paymentId = Guid.NewGuid();
            database.Context.Payments.Add(new Payment
            {
                Id = paymentId,
                Reference = $"PAY-CONC-{i:D2}-{Guid.NewGuid():N}"[..24],
                CustomerId = customer.UserId,
                ServiceId = serviceId,
                Amount = 25m,
                Fee = 0m,
                Total = 25m,
                State = PaymentStates.Initiated,
                MinAmountSnapshot = 5m,
                MaxAmountSnapshot = 10000m,
                BillerInputsJson = $"{{\"meterNumber\":\"MTR-CONC-{i:D4}\"}}",
                CreatedAt = now,
                UpdatedAt = now
            });
            items.Add((customer, paymentId));
        }

        await database.Context.SaveChangesAsync();

        var connectionString = database.Context.Database.GetConnectionString()!;
        var remaining = customerCount;
        var startGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await Task.WhenAll(items.Select(async item =>
        {
            await using var context = database.CreateContext();
            var pipeline = BuildPipeline(context, connectionString);
            if (Interlocked.Decrement(ref remaining) == 0)
            {
                startGate.TrySetResult();
            }
            await startGate.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await pipeline.ExecuteAsync(item.PaymentId);
        }));

        await using var verifyContext = database.CreateContext();
        var payments = await verifyContext.Payments.AsNoTracking().ToListAsync();
        Assert.Equal(customerCount, payments.Count);
        Assert.All(payments, p => Assert.Equal(PaymentStates.Completed, p.State));

        var captures = await verifyContext.LedgerEntries
            .AsNoTracking()
            .Where(l => l.Type == "CAPTURE")
            .ToListAsync();
        Assert.Equal(customerCount, captures.Count);
    }

    private static PayLinkDbContext CreateContextWithInterceptor(
        string connectionString,
        IInterceptor interceptor)
    {
        var options = new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseSqlServer(connectionString)
            .AddInterceptors(interceptor)
            .Options;
        return new PayLinkDbContext(options);
    }

    private static async Task<Guid> SeedBillableServiceWithFeeAsync(PayLinkDbContext db, decimal fixedFee)
    {
        var billerId = Guid.NewGuid();
        var serviceId = Guid.NewGuid();
        db.Billers.Add(new Biller
        {
            Id = billerId,
            Code = $"ELEC-{Guid.NewGuid():N}"[..16],
            Name = $"Atomicity Biller {Guid.NewGuid():N}"[..32],
            ServiceType = "Electricity",
            Protocol = "REST",
            Status = "Active",
            AdapterKey = "electroco"
        });
        db.BillerServices.Add(new BillerService
        {
            Id = serviceId,
            BillerId = billerId,
            Name = "Electricity Bill Payment",
            MinAmount = 5m,
            MaxAmount = 10000m,
            Status = "Active"
        });
        db.RequiredFields.Add(new RequiredField
        {
            Id = Guid.NewGuid(),
            ServiceId = serviceId,
            Label = "meterNumber",
            Type = "Text",
            ValidationRule = "Required min length 3 max length 40"
        });
        db.FeeRules.Add(new FeeRule
        {
            Id = Guid.NewGuid(),
            ServiceId = serviceId,
            Type = "Fixed",
            Value = fixedFee,
            MinFee = 0m,
            Tiers = "[]"
        });
        await db.SaveChangesAsync();
        return serviceId;
    }

    private static PaymentExecutionPipeline BuildPipeline(PayLinkDbContext dbContext, string connectionString)
    {
        var baseActor = new TestAccountsAndWalletActorContext();
        var paymentActorContext = new PaymentActorContext(baseActor);
        var walletRepo = new EfAccountsAndWalletRepository(dbContext);
        var walletService = new AccountsAndWalletService(walletRepo, paymentActorContext);
        var feesRepo = new EfFeesAndCommissionsRepository(dbContext);
        var strategies = new IFeeCalculationStrategy[]
        {
            new FixedFeeStrategy(),
            new PercentageFeeStrategy(),
            new TieredFeeStrategy(),
            new PromotionalFeeStrategy()
        };
        var feesService = new FeesAndCommissionsService(
            feesRepo,
            paymentActorContext,
            strategies,
            walletRepo,
            TimeProvider.System,
            Options.Create(new FeesAndCommissionsOptions()));
        var paymentsOptions = Options.Create(new PaymentsOptions());
        var systemActorProvider = new PaymentSystemActorProvider(dbContext, paymentsOptions, TimeProvider.System);
        var adapterRegistry = new StaticAdapterRegistry(new SuccessfulStubBillerAdapter());

        var services = new ServiceCollection();
        services.AddDbContext<PayLinkDbContext>(o => o.UseSqlServer(connectionString));
        var provider = services.BuildServiceProvider();

        return new PaymentExecutionPipeline(
            dbContext,
            walletService,
            feesService,
            new CustomerInputValidator(),
            adapterRegistry,
            systemActorProvider,
            paymentActorContext,
            TimeProvider.System,
            paymentsOptions,
            NullLogger<PaymentExecutionPipeline>.Instance,
            provider.GetRequiredService<IServiceScopeFactory>());
    }

    private sealed class FailOnFundsHeldTransitionInterceptor : SaveChangesInterceptor
    {
        public bool Triggered { get; private set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (!Triggered &&
                eventData.Context is not null &&
                eventData.Context.ChangeTracker.Entries<PaymentHistoryEvent>()
                    .Any(e => e.State == EntityState.Added &&
                              string.Equals(e.Entity.ToState, PaymentStates.FundsHeld, StringComparison.Ordinal)))
            {
                Triggered = true;
                throw new InvalidOperationException("Simulated failure persisting FundsHeld state.");
            }

            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    private sealed class StaticAdapterRegistry(IPaymentBillerAdapter adapter) : IBillerAdapterRegistry
    {
        public IPaymentBillerAdapter? Resolve(string adapterKey) => adapter;
    }

    private sealed class SuccessfulStubBillerAdapter : IPaymentBillerAdapter
    {
        public bool CanHandle(string adapterKey) => true;

        public Task<BillerDispatchResult> SendAsync(BillerDispatchRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(BillerDispatchResult.Succeeded($"STUB-{request.Reference}", "OK"));

        public Task<BillerDispatchResult> QueryStatusAsync(BillerDispatchRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(BillerDispatchResult.Succeeded(request.ProviderReference ?? $"STUB-{request.Reference}", "OK"));
    }
}
