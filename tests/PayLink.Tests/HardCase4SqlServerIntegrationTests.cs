using Microsoft.EntityFrameworkCore;
using PayLink.Api.Data;
using PayLink.Api.Modules.AccountsAndWallet.Application.DTOs;
using PayLink.Api.Modules.AccountsAndWallet.Application.Services;
using PayLink.Api.Modules.AccountsAndWallet.Domain;
using PayLink.Api.Modules.AccountsAndWallet.Infrastructure.Persistence;
using PayLink.Api.Modules.Payments.Application.DTOs;
using PayLink.Api.Modules.Payments.Application.Interfaces;
using PayLink.Api.Modules.Payments.Application.Services;

namespace PayLink.Tests;

public sealed class HardCase4SqlServerIntegrationTests
{
    private static readonly TimeSpan SynchronizationTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(40);

    [SqlServerIntegrationFact]
    public async Task Two_distinct_concurrent_payments_cannot_reserve_more_than_the_wallet_balance()
    {
        await using var database = await IsolatedSqlServerDatabase.CreateAsync();
        var customer = await AccountsAndWalletTestData.CreateCustomerAsync(database.Context);
        var serviceId = await CreateBillableServiceAsync(database.Context);
        await AccountsAndWalletTestData.AddCreditAsync(database.Context, customer.WalletId, 100m);

        var actorContext = new TestAccountsAndWalletActorContext();
        actorContext.Authenticate(customer.UserId, "Customer");
        var gate = new AsyncStartGate(participants: 2, SynchronizationTimeout);
        using var cancellation = new CancellationTokenSource(TestTimeout);

        async Task<RequestAttempt> SendAsync(string idempotencyKey)
        {
            await using var context = database.CreateContext();
            context.Database.SetCommandTimeout(TestTimeout);
            var pipeline = new WalletBackedTestPipeline(context, actorContext, gate);
            var service = new PaymentProcessingService(context, pipeline);
            try
            {
                var outcome = await service.CreatePaymentAsync(
                    new CreatePaymentRequest(customer.UserId, serviceId, 80m, idempotencyKey),
                    cancellation.Token);
                return new RequestAttempt(idempotencyKey, outcome, null);
            }
            catch (Exception exception)
            {
                return new RequestAttempt(idempotencyKey, null, exception);
            }
        }

        var attempts = await Task.WhenAll(
                SendAsync("hard-case-4-payment-a"),
                SendAsync("hard-case-4-payment-b"))
            .WaitAsync(TestTimeout);

        var successfulAttempt = Assert.Single(attempts, attempt => attempt.Outcome is not null);
        var rejectedAttempt = Assert.Single(attempts, attempt => attempt.Failure is not null);
        Assert.IsType<InsufficientFundsException>(rejectedAttempt.Failure);

        await using var verificationContext = database.CreateContext();
        verificationContext.Database.SetCommandTimeout(TestTimeout);
        var paymentKeys = await verificationContext.IdempotencyKeys
            .AsNoTracking()
            .Where(item => item.Key == "hard-case-4-payment-a" ||
                           item.Key == "hard-case-4-payment-b")
            .ToListAsync(cancellation.Token);
        Assert.Equal(2, paymentKeys.Count);
        Assert.Equal(2, paymentKeys.Select(item => item.PaymentId).Distinct().Count());

        var successfulPaymentId = successfulAttempt.Outcome!.Payment.PaymentId;
        var rejectedPaymentId = Assert.Single(
            paymentKeys,
            item => item.Key == rejectedAttempt.IdempotencyKey).PaymentId;
        Assert.NotEqual(successfulPaymentId, rejectedPaymentId);

        var walletService = CreateWalletService(verificationContext, actorContext);
        var balance = await walletService.GetWalletBalanceAsync(customer.UserId, cancellation.Token);
        Assert.Equal(20m, balance.AvailableBalance);
        Assert.Equal(80m, balance.HeldBalance);
        Assert.True(balance.AvailableBalance >= 0m);

        var holds = await verificationContext.FundsHolds
            .AsNoTracking()
            .Where(item => item.WalletId == customer.WalletId)
            .ToListAsync(cancellation.Token);
        var hold = Assert.Single(holds);
        Assert.Equal(successfulPaymentId, hold.PaymentId);
        Assert.Equal(customer.WalletId, hold.WalletId);
        Assert.Equal(80m, hold.Amount);
        Assert.Equal("ACTIVE", hold.Status);

        var walletEntries = await verificationContext.LedgerEntries
            .AsNoTracking()
            .Where(item => item.WalletId == customer.WalletId)
            .ToListAsync(cancellation.Token);
        Assert.Single(walletEntries, item => item.Type == "CREDIT" && item.Amount == 100m);
        var holdEntry = Assert.Single(walletEntries, item => item.Type == "HOLD");
        Assert.Equal(80m, holdEntry.Amount);
        Assert.Equal(customer.WalletId, holdEntry.WalletId);
        Assert.Equal(successfulPaymentId, holdEntry.PaymentId);
        Assert.Equal(hold.Id, holdEntry.HoldId);
        Assert.Equal(2, walletEntries.Count);
        Assert.DoesNotContain(walletEntries, item => item.PaymentId == rejectedPaymentId);
        Assert.Single(walletEntries, item => item.HoldId == hold.Id);
        Assert.Equal(1, holds.Count(item => item.PaymentId == successfulPaymentId));
        Assert.Equal(0, holds.Count(item => item.PaymentId == rejectedPaymentId));
    }

    private static async Task<Guid> CreateBillableServiceAsync(PayLinkDbContext dbContext)
    {
        var billerId = Guid.NewGuid();
        var serviceId = Guid.NewGuid();
        dbContext.Billers.Add(new Biller
        {
            Id = billerId,
            Code = $"HC4-{Guid.NewGuid():N}",
            Name = "Hard Case 4 biller",
            ServiceType = "Utility",
            Protocol = "REST",
            Status = "ACTIVE",
            AdapterKey = "hard-case-4"
        });
        dbContext.BillerServices.Add(new BillerService
        {
            Id = serviceId,
            BillerId = billerId,
            Name = "Hard Case 4 service",
            MinAmount = 1m,
            MaxAmount = 10000m,
            Status = "ACTIVE"
        });
        await dbContext.SaveChangesAsync();
        return serviceId;
    }

    private static AccountsAndWalletService CreateWalletService(
        PayLinkDbContext dbContext,
        TestAccountsAndWalletActorContext actorContext) =>
        new(new EfAccountsAndWalletRepository(dbContext), actorContext);

    private sealed class WalletBackedTestPipeline : IPaymentExecutionPipeline
    {
        private readonly PayLinkDbContext _dbContext;
        private readonly AccountsAndWalletService _walletService;
        private readonly AsyncStartGate _startGate;

        public WalletBackedTestPipeline(
            PayLinkDbContext dbContext,
            TestAccountsAndWalletActorContext actorContext,
            AsyncStartGate startGate)
        {
            _dbContext = dbContext;
            _walletService = CreateWalletService(dbContext, actorContext);
            _startGate = startGate;
        }

        public async Task ExecuteAsync(
            Guid paymentId,
            CancellationToken cancellationToken = default)
        {
            await _startGate.SignalAndWaitAsync(cancellationToken);
            var payment = await _dbContext.Payments
                .AsNoTracking()
                .SingleAsync(item => item.Id == paymentId, cancellationToken);

            await _walletService.HoldFundsAsync(
                new HoldFundsRequest(
                    payment.CustomerId,
                    payment.Id,
                    payment.CustomerId,
                    payment.Total,
                    "EGP",
                    "Hard Case 4 concurrent reservation"),
                cancellationToken);
        }
    }

    private sealed class AsyncStartGate
    {
        private readonly int _participants;
        private readonly TimeSpan _timeout;
        private readonly TaskCompletionSource<bool> _allReady =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _arrivals;

        public AsyncStartGate(int participants, TimeSpan timeout)
        {
            _participants = participants;
            _timeout = timeout;
        }

        public async Task SignalAndWaitAsync(CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _arrivals) == _participants)
            {
                _allReady.TrySetResult(true);
            }

            await _allReady.Task.WaitAsync(_timeout, cancellationToken);
        }
    }

    private sealed record RequestAttempt(
        string IdempotencyKey,
        CreatePaymentOutcome? Outcome,
        Exception? Failure);
}
