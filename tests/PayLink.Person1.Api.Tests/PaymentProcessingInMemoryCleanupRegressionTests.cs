using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using PayLink.Api.Data;
using PayLink.Api.Modules.Payments.Application.DTOs;
using PayLink.Api.Modules.Payments.Application.Interfaces;
using PayLink.Api.Modules.Payments.Application.Services;
using PayLink.Api.Modules.Payments.Domain;

namespace PayLink.Person1.Api.Tests;

public sealed class PaymentProcessingInMemoryCleanupRegressionTests
{
    [Fact]
    public async Task InMemory_duplicate_key_failure_with_null_replay_cleans_up_orphaned_payment_and_preserves_exception()
    {
        var databaseName = $"InMemory-NullReplay-Cleanup-{Guid.NewGuid():N}";
        var seed = await SeedCustomerAndServiceAsync(databaseName);
        var idempotencyKey = $"null-replay-{Guid.NewGuid():N}";
        var simulatedException = new ArgumentException(
            "Simulated InMemory duplicate-key failure without a surviving winning key.");

        var interceptor = new SimulatedPartialInMemoryInsertInterceptor(
            databaseName,
            onBeforeThrowAsync: null,
            exceptionToThrow: simulatedException);

        await using var context = CreateContext(databaseName, interceptor);
        var pipeline = new NoOpPaymentExecutionPipeline();
        var service = new PaymentProcessingService(context, pipeline);

        var thrown = await Assert.ThrowsAsync<ArgumentException>(() =>
            service.CreatePaymentAsync(new CreatePaymentRequest(
                seed.CustomerId,
                seed.ServiceId,
                50.00m,
                idempotencyKey)));

        Assert.Same(simulatedException, thrown);
        Assert.Contains(
            nameof(SimulatedPartialInMemoryInsertInterceptor.SavingChangesAsync),
            thrown.StackTrace ?? string.Empty,
            StringComparison.Ordinal);
        Assert.Equal(0, pipeline.ExecutionCount);
        Assert.Empty(context.ChangeTracker.Entries<Payment>());
        Assert.Empty(context.ChangeTracker.Entries<IdempotencyKey>());

        await using var verifyContext = CreateContext(databaseName);
        Assert.Equal(0, await verifyContext.Payments.AsNoTracking().CountAsync());
        Assert.Equal(0, await verifyContext.IdempotencyKeys.AsNoTracking().CountAsync());
    }

    [Fact]
    public async Task Cancelled_InMemory_replay_resolution_cleans_up_losing_orphan_and_preserves_winning_records()
    {
        var databaseName = $"InMemory-CancelledReplay-Cleanup-{Guid.NewGuid():N}";
        var seed = await SeedCustomerAndServiceAsync(databaseName);
        var idempotencyKey = $"cancelled-replay-{Guid.NewGuid():N}";
        var winningPaymentId = Guid.NewGuid();
        using var cancellation = new CancellationTokenSource();

        var interceptor = new SimulatedPartialInMemoryInsertInterceptor(
            databaseName,
            onBeforeThrowAsync: async () =>
            {
                // Persist a separate concurrent winner for the same idempotency key, then cancel
                // the losing request before TryResolveConcurrentReplayAsync can query/remove.
                await using var winnerContext = CreateContext(databaseName);
                var now = DateTime.UtcNow;
                winnerContext.Payments.Add(new Payment
                {
                    Id = winningPaymentId,
                    Reference = $"WIN-{winningPaymentId:N}",
                    CustomerId = seed.CustomerId,
                    ServiceId = seed.ServiceId,
                    Amount = 50.00m,
                    Fee = 0m,
                    Total = 50.00m,
                    CommissionAmount = 0m,
                    State = PaymentStates.Completed,
                    MinAmountSnapshot = 1m,
                    MaxAmountSnapshot = 10_000m,
                    CreatedAt = now,
                    UpdatedAt = now
                });
                winnerContext.IdempotencyKeys.Add(new IdempotencyKey
                {
                    Key = idempotencyKey,
                    CustomerId = seed.CustomerId,
                    PaymentId = winningPaymentId,
                    RequestHash = "winning-request-hash",
                    CreatedAt = now
                });
                await winnerContext.SaveChangesAsync(CancellationToken.None);

                cancellation.Cancel();
            },
            exceptionToThrow: new ArgumentException("Simulated InMemory duplicate-key collision."));

        await using var context = CreateContext(databaseName, interceptor);
        var pipeline = new NoOpPaymentExecutionPipeline();
        var service = new PaymentProcessingService(context, pipeline);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.CreatePaymentAsync(
                new CreatePaymentRequest(
                    seed.CustomerId,
                    seed.ServiceId,
                    50.00m,
                    idempotencyKey),
                cancellation.Token));

        Assert.Equal(0, pipeline.ExecutionCount);
        Assert.Empty(context.ChangeTracker.Entries<Payment>());
        Assert.All(
            context.ChangeTracker.Entries<IdempotencyKey>(),
            entry =>
            {
                Assert.Equal(EntityState.Unchanged, entry.State);
                Assert.Equal(winningPaymentId, entry.Entity.PaymentId);
            });

        await using var verifyContext = CreateContext(databaseName);
        var remainingPayments = await verifyContext.Payments.AsNoTracking().ToListAsync();
        var survivingPayment = Assert.Single(remainingPayments);
        Assert.Equal(winningPaymentId, survivingPayment.Id);
        Assert.Equal(PaymentStates.Completed, survivingPayment.State);

        var remainingKeys = await verifyContext.IdempotencyKeys.AsNoTracking().ToListAsync();
        var survivingKey = Assert.Single(remainingKeys);
        Assert.Equal(idempotencyKey, survivingKey.Key);
        Assert.Equal(winningPaymentId, survivingKey.PaymentId);
        Assert.Equal("winning-request-hash", survivingKey.RequestHash);
    }

    private static PayLinkDbContext CreateContext(
        string databaseName,
        IInterceptor? interceptor = null)
    {
        var builder = new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseInMemoryDatabase(databaseName)
            .ConfigureWarnings(warnings =>
                warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning));

        if (interceptor is not null)
        {
            builder.AddInterceptors(interceptor);
        }

        return new PayLinkDbContext(builder.Options);
    }

    private static async Task<SeedData> SeedCustomerAndServiceAsync(string databaseName)
    {
        var customerId = Guid.NewGuid();
        var billerId = Guid.NewGuid();
        var serviceId = Guid.NewGuid();
        var now = DateTime.UtcNow;

        await using var context = CreateContext(databaseName);
        context.Users.Add(new User
        {
            Id = customerId,
            Name = $"Cleanup test customer {customerId:N}",
            Role = "Customer",
            PasswordHash = "test-hash",
            CreatedAt = now
        });
        context.Customers.Add(new Customer
        {
            UserId = customerId,
            VerificationLevel = "Basic",
            RegisteredAt = now
        });
        context.Accounts.Add(new Account
        {
            Id = Guid.NewGuid(),
            CustomerId = customerId,
            Status = "ACTIVE"
        });
        context.Billers.Add(new Biller
        {
            Id = billerId,
            Code = $"CLN-{billerId:N}",
            Name = $"Cleanup test biller {billerId:N}",
            ServiceType = "Electricity",
            Protocol = "REST",
            Status = "ACTIVE",
            AdapterKey = "test"
        });
        context.BillerServices.Add(new BillerService
        {
            Id = serviceId,
            BillerId = billerId,
            Name = "Cleanup test service",
            MinAmount = 1m,
            MaxAmount = 10_000m,
            Status = "ACTIVE"
        });

        await context.SaveChangesAsync();
        return new SeedData(customerId, serviceId);
    }

    private sealed record SeedData(Guid CustomerId, Guid ServiceId);

    private sealed class NoOpPaymentExecutionPipeline : IPaymentExecutionPipeline
    {
        private int _executionCount;

        public int ExecutionCount => Volatile.Read(ref _executionCount);

        public Task ExecuteAsync(Guid paymentId, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _executionCount);
            return Task.CompletedTask;
        }
    }

    private sealed class SimulatedPartialInMemoryInsertInterceptor(
        string databaseName,
        Func<Task>? onBeforeThrowAsync,
        ArgumentException exceptionToThrow) : SaveChangesInterceptor
    {
        private int _triggered;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (eventData.Context is not PayLinkDbContext dbContext)
            {
                return await base.SavingChangesAsync(eventData, result, cancellationToken);
            }

            var addedPayment = dbContext.ChangeTracker
                .Entries<Payment>()
                .FirstOrDefault(entry => entry.State == EntityState.Added)?.Entity;
            var hasAddedKey = dbContext.ChangeTracker
                .Entries<IdempotencyKey>()
                .Any(entry => entry.State == EntityState.Added);

            if (addedPayment is null || !hasAddedKey || Interlocked.Exchange(ref _triggered, 1) != 0)
            {
                return await base.SavingChangesAsync(eventData, result, cancellationToken);
            }

            // Simulate EF Core InMemory partially persisting the new Payment before throwing
            // ArgumentException on the duplicate IdempotencyKey insert.
            await using (var partialSaveContext = CreateContext(databaseName))
            {
                partialSaveContext.Payments.Add(new Payment
                {
                    Id = addedPayment.Id,
                    Reference = addedPayment.Reference,
                    CustomerId = addedPayment.CustomerId,
                    AgentId = addedPayment.AgentId,
                    ServiceId = addedPayment.ServiceId,
                    InquiryId = addedPayment.InquiryId,
                    BatchFileId = addedPayment.BatchFileId,
                    Amount = addedPayment.Amount,
                    Fee = addedPayment.Fee,
                    Total = addedPayment.Total,
                    CommissionAmount = addedPayment.CommissionAmount,
                    State = addedPayment.State,
                    RejectionReason = addedPayment.RejectionReason,
                    AwaitingReconciliation = addedPayment.AwaitingReconciliation,
                    MinAmountSnapshot = addedPayment.MinAmountSnapshot,
                    MaxAmountSnapshot = addedPayment.MaxAmountSnapshot,
                    CreatedAt = addedPayment.CreatedAt,
                    UpdatedAt = addedPayment.UpdatedAt
                });
                await partialSaveContext.SaveChangesAsync(CancellationToken.None);
            }

            if (onBeforeThrowAsync is not null)
            {
                await onBeforeThrowAsync();
            }

            throw exceptionToThrow;
        }
    }
}
