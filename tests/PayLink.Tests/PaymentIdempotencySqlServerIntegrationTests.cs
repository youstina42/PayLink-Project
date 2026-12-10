using Microsoft.EntityFrameworkCore;
using PayLink.Api.Data;
using PayLink.Api.Modules.Payments.Application.DTOs;
using PayLink.Api.Modules.Payments.Application.Interfaces;
using PayLink.Api.Modules.Payments.Application.Services;

namespace PayLink.Tests;

/// <summary>
/// SQL Server tests for the parts InMemory cannot prove: the real unique
/// constraint on IDEMPOTENCY_KEYS and the behaviour of two genuinely concurrent
/// requests. These run only when PAYLINK_TEST_SQLSERVER is set; otherwise they
/// are skipped by <see cref="SqlServerIntegrationFactAttribute"/>.
/// </summary>
public sealed class PaymentIdempotencySqlServerIntegrationTests
{
    [SqlServerIntegrationFact]
    public async Task Database_rejects_a_second_row_for_the_same_idempotency_key()
    {
        await using var database = await IsolatedSqlServerDatabase.CreateAsync();
        var customer = await AccountsAndWalletTestData.CreateCustomerAsync(database.Context);
        var firstPayment = await AccountsAndWalletTestData.CreatePaymentAsync(
            database.Context, customer.UserId, "Initiated");
        var secondPayment = await AccountsAndWalletTestData.CreatePaymentAsync(
            database.Context, customer.UserId, "Initiated");

        await using (var firstContext = database.CreateContext())
        {
            firstContext.IdempotencyKeys.Add(NewKey(
                "duplicate-key", customer.UserId, firstPayment.Id, "hash-a"));
            await firstContext.SaveChangesAsync();
        }

        await using (var secondContext = database.CreateContext())
        {
            secondContext.IdempotencyKeys.Add(NewKey(
                "duplicate-key", customer.UserId, secondPayment.Id, "hash-b"));

            await Assert.ThrowsAsync<DbUpdateException>(
                () => secondContext.SaveChangesAsync());
        }

        await using var verifyContext = database.CreateContext();
        Assert.Equal(
            1,
            await verifyContext.IdempotencyKeys.CountAsync(key => key.Key == "duplicate-key"));
    }

    [SqlServerIntegrationFact]
    public async Task Concurrent_requests_with_the_same_key_persist_one_payment_and_one_key()
    {
        await using var database = await IsolatedSqlServerDatabase.CreateAsync();
        var customer = await AccountsAndWalletTestData.CreateCustomerAsync(database.Context);
        var serviceId = await CreateBillableServiceAsync(database.Context);
        var pipeline = new RecordingPaymentExecutionPipeline();
        var request = new CreatePaymentRequest(
            customer.UserId, serviceId, 100.00m, "concurrent-sql-key");

        async Task<CreatePaymentOutcome> SendAsync()
        {
            await using var context = database.CreateContext();
            var service = new PaymentProcessingService(context, pipeline);
            return await service.CreatePaymentAsync(request);
        }

        var results = await Task.WhenAll(SendAsync(), SendAsync());

        Assert.Single(pipeline.Executions);
        Assert.Single(results.Select(result => result.Payment.PaymentId).Distinct());

        await using var verifyContext = database.CreateContext();
        Assert.Equal(1, await verifyContext.Payments.CountAsync(
            payment => payment.CustomerId == customer.UserId));
        Assert.Equal(1, await verifyContext.IdempotencyKeys.CountAsync(
            key => key.Key == "concurrent-sql-key"));
    }

    private static IdempotencyKey NewKey(
        string key,
        Guid customerId,
        Guid paymentId,
        string requestHash)
    {
        return new IdempotencyKey
        {
            Key = key,
            CustomerId = customerId,
            PaymentId = paymentId,
            RequestHash = requestHash,
            CreatedAt = DateTime.UtcNow
        };
    }

    private static async Task<Guid> CreateBillableServiceAsync(PayLinkDbContext dbContext)
    {
        var billerId = Guid.NewGuid();
        var serviceId = Guid.NewGuid();

        dbContext.Billers.Add(new Biller
        {
            Id = billerId,
            Code = $"SQL-{Guid.NewGuid():N}",
            Name = "SQL test biller",
            ServiceType = "Electricity",
            Protocol = "REST",
            Status = "Active",
            AdapterKey = "electroco"
        });

        dbContext.BillerServices.Add(new BillerService
        {
            Id = serviceId,
            BillerId = billerId,
            Name = "SQL test service",
            MinAmount = 1.00m,
            MaxAmount = 10_000.00m,
            Status = "Active"
        });

        await dbContext.SaveChangesAsync();
        return serviceId;
    }

    private sealed class RecordingPaymentExecutionPipeline : IPaymentExecutionPipeline
    {
        private readonly object _sync = new();
        private readonly List<Guid> _executions = [];

        public IReadOnlyList<Guid> Executions
        {
            get
            {
                lock (_sync)
                {
                    return _executions.ToArray();
                }
            }
        }

        public Task ExecuteAsync(Guid paymentId, CancellationToken cancellationToken = default)
        {
            lock (_sync)
            {
                _executions.Add(paymentId);
            }

            return Task.CompletedTask;
        }
    }
}
