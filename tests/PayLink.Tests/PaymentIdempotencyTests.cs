using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using PayLink.Api.Data;
using PayLink.Api.Modules.Payments.Application.DTOs;
using PayLink.Api.Modules.Payments.Application.Interfaces;
using PayLink.Api.Modules.Payments.Application.Services;
using PayLink.Api.Modules.Payments.Domain;

namespace PayLink.Tests;

/// <summary>
/// TDD RED tests for US-20 (Idempotent Payment Request Handling).
///
/// Requirements under test:
///   1. The same request with the same idempotency key creates only one payment.
///   2. Money is held only once for that payment.
///   3. The second request returns the original payment result.
///
/// These tests are the specification. Do not change them to make the
/// implementation pass; change the implementation instead.
/// </summary>
public sealed class PaymentIdempotencyTests : IDisposable
{
    private const decimal PaymentAmount = 250.00m;

    private readonly string _databaseName = $"Payments-Idempotency-{Guid.NewGuid():N}";
    private readonly DbContextOptions<PayLinkDbContext> _options;
    private readonly Guid _customerId = Guid.NewGuid();
    private readonly Guid _otherCustomerId = Guid.NewGuid();
    private readonly Guid _serviceId = Guid.NewGuid();

    public PaymentIdempotencyTests()
    {
        _options = new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseInMemoryDatabase(_databaseName)
            .ConfigureWarnings(warnings =>
                warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        using var db = NewContext();
        Seed(db);
        db.SaveChanges();
    }

    public void Dispose()
    {
        using var db = NewContext();
        db.Database.EnsureDeleted();
    }

    // ---------------------------------------------------------------------
    // Requirement 1: a repeated key never creates a second payment.
    // ---------------------------------------------------------------------

    [Fact]
    public async Task New_key_creates_one_payment()
    {
        await using var db = NewContext();
        var pipeline = new RecordingPaymentExecutionPipeline();
        var service = new PaymentProcessingService(db, pipeline);

        var outcome = await service.CreatePaymentAsync(NewRequest("new-key-1"));

        Assert.False(outcome.IsReplay);
        Assert.NotEqual(Guid.Empty, outcome.Payment.PaymentId);
        Assert.False(string.IsNullOrWhiteSpace(outcome.Payment.Reference));
        Assert.Equal(PaymentAmount, outcome.Payment.Amount);
        Assert.Single(pipeline.Executions);

        var stored = await CountStoredAsync();
        Assert.Equal(1, stored.Payments);
        Assert.Equal(1, stored.Keys);
    }

    [Fact]
    public async Task Same_key_and_same_payload_creates_only_one_payment_row()
    {
        await using var db = NewContext();
        var pipeline = new RecordingPaymentExecutionPipeline();
        var service = new PaymentProcessingService(db, pipeline);
        var request = NewRequest("repeat-key");

        await service.CreatePaymentAsync(request);
        await service.CreatePaymentAsync(request);

        var stored = await CountStoredAsync();
        Assert.Equal(1, stored.Payments);
        Assert.Equal(1, stored.Keys);
    }

    [Fact]
    public async Task Same_key_from_the_original_caller_is_flagged_as_a_replay()
    {
        await using var db = NewContext();
        var service = new PaymentProcessingService(db, new RecordingPaymentExecutionPipeline());
        var request = NewRequest("replay-key");

        var first = await service.CreatePaymentAsync(request);
        var second = await service.CreatePaymentAsync(request);

        Assert.False(first.IsReplay);
        Assert.True(second.IsReplay);
    }

    [Fact]
    public async Task Different_keys_create_separate_payments()
    {
        await using var db = NewContext();
        var pipeline = new RecordingPaymentExecutionPipeline();
        var service = new PaymentProcessingService(db, pipeline);

        var first = await service.CreatePaymentAsync(NewRequest("different-key-a"));
        var second = await service.CreatePaymentAsync(NewRequest("different-key-b"));

        Assert.NotEqual(first.Payment.PaymentId, second.Payment.PaymentId);
        Assert.NotEqual(first.Payment.Reference, second.Payment.Reference);

        var stored = await CountStoredAsync();
        Assert.Equal(2, stored.Payments);
        Assert.Equal(2, stored.Keys);
        Assert.Equal(2, pipeline.Executions.Count);
    }

    [Fact]
    public async Task Same_key_reused_by_another_customer_is_rejected_as_a_conflict()
    {
        await using var db = NewContext();
        var pipeline = new RecordingPaymentExecutionPipeline();
        var service = new PaymentProcessingService(db, pipeline);

        var original = await service.CreatePaymentAsync(NewRequest("shared-key"));

        // The approved schema makes idempotency keys globally unique. A second
        // customer reusing the key must be rejected, never receive the original
        // payment (no cross-customer read), and must not create a second payment.
        var exception = await Assert.ThrowsAsync<PaymentIdempotencyConflictException>(() =>
            service.CreatePaymentAsync(NewRequest("shared-key", customerId: _otherCustomerId)));

        Assert.DoesNotContain(
            original.Payment.Reference,
            exception.Message,
            StringComparison.OrdinalIgnoreCase);

        var stored = await CountStoredAsync();
        Assert.Equal(1, stored.Payments);
        Assert.Equal(1, stored.Keys);
        Assert.Single(pipeline.Executions);
    }

    // ---------------------------------------------------------------------
    // Requirement 2: money is held exactly once.
    // ---------------------------------------------------------------------

    [Fact]
    public async Task Same_key_runs_the_payment_pipeline_only_once()
    {
        // The execution pipeline is the only component allowed to hold funds,
        // so running it exactly once is what guarantees a single hold.
        await using var db = NewContext();
        var pipeline = new RecordingPaymentExecutionPipeline();
        var service = new PaymentProcessingService(db, pipeline);
        var request = NewRequest("hold-once-key");

        var first = await service.CreatePaymentAsync(request);
        await service.CreatePaymentAsync(request);

        var executedPaymentId = Assert.Single(pipeline.Executions);
        Assert.Equal(first.Payment.PaymentId, executedPaymentId);
    }

    [Fact]
    public async Task Concurrent_requests_with_the_same_key_create_one_payment_and_one_execution()
    {
        // "or is currently being processed": two in-flight requests must not both win.
        var pipeline = new RecordingPaymentExecutionPipeline();
        var request = NewRequest("in-flight-key");

        async Task<CreatePaymentOutcome> SendAsync()
        {
            await using var db = NewContext();
            var service = new PaymentProcessingService(db, pipeline);
            return await service.CreatePaymentAsync(request);
        }

        var results = await Task.WhenAll(SendAsync(), SendAsync());

        Assert.Single(pipeline.Executions);
        Assert.Single(results.Select(result => result.Payment.PaymentId).Distinct());
        Assert.Single(results.Select(result => result.Payment.Reference).Distinct());

        var stored = await CountStoredAsync();
        Assert.Equal(1, stored.Payments);
        Assert.Equal(1, stored.Keys);
    }

    // ---------------------------------------------------------------------
    // Requirement 3: the replay returns the original result.
    // ---------------------------------------------------------------------

    [Fact]
    public async Task Replay_returns_the_original_payment_result()
    {
        await using var db = NewContext();
        var service = new PaymentProcessingService(db, new RecordingPaymentExecutionPipeline());
        var request = NewRequest("original-result-key");

        var first = await service.CreatePaymentAsync(request);
        var second = await service.CreatePaymentAsync(request);

        // Same payment identity, reference and amounts. State is intentionally
        // not compared: it is the mutable part of the payment life cycle.
        Assert.Equal(first.Payment.PaymentId, second.Payment.PaymentId);
        Assert.Equal(first.Payment.Reference, second.Payment.Reference);
        Assert.Equal(first.Payment.Amount, second.Payment.Amount);
        Assert.Equal(first.Payment.Fee, second.Payment.Fee);
        Assert.Equal(first.Payment.Total, second.Payment.Total);
    }

    // ---------------------------------------------------------------------
    // Key hygiene: the key is stored with the payment and abuse is rejected.
    // ---------------------------------------------------------------------

    [Fact]
    public async Task Idempotency_key_is_stored_against_the_payment_it_created()
    {
        await using var db = NewContext();
        var service = new PaymentProcessingService(db, new RecordingPaymentExecutionPipeline());

        var outcome = await service.CreatePaymentAsync(NewRequest("stored-key"));

        await using var verifyDb = NewContext();
        var stored = await verifyDb.IdempotencyKeys.SingleAsync();
        Assert.Equal("stored-key", stored.Key);
        Assert.Equal(_customerId, stored.CustomerId);
        Assert.Equal(outcome.Payment.PaymentId, stored.PaymentId);
        Assert.False(string.IsNullOrWhiteSpace(stored.RequestHash));
    }

    [Fact]
    public async Task Same_key_with_different_details_is_rejected()
    {
        await using var db = NewContext();
        var pipeline = new RecordingPaymentExecutionPipeline();
        var service = new PaymentProcessingService(db, pipeline);

        await service.CreatePaymentAsync(NewRequest("conflict-key", amount: 250m));

        await Assert.ThrowsAsync<PaymentIdempotencyConflictException>(() =>
            service.CreatePaymentAsync(NewRequest("conflict-key", amount: 300m)));

        var stored = await CountStoredAsync();
        Assert.Equal(1, stored.Payments);
        Assert.Equal(1, stored.Keys);
        Assert.Single(pipeline.Executions);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Blank_idempotency_key_is_rejected_before_anything_is_created(string key)
    {
        await using var db = NewContext();
        var pipeline = new RecordingPaymentExecutionPipeline();
        var service = new PaymentProcessingService(db, pipeline);

        await Assert.ThrowsAnyAsync<ArgumentException>(() =>
            service.CreatePaymentAsync(NewRequest(key)));

        var stored = await CountStoredAsync();
        Assert.Equal(0, stored.Payments);
        Assert.Equal(0, stored.Keys);
        Assert.Empty(pipeline.Executions);
    }

    // ---------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------

    private PayLinkDbContext NewContext() => new(_options);

    private CreatePaymentRequest NewRequest(
        string idempotencyKey,
        decimal amount = PaymentAmount,
        Guid? customerId = null)
    {
        return new CreatePaymentRequest(
            customerId ?? _customerId,
            _serviceId,
            amount,
            idempotencyKey);
    }

    private async Task<(int Payments, int Keys)> CountStoredAsync()
    {
        await using var db = NewContext();
        var payments = await db.Payments.CountAsync();
        var keys = await db.IdempotencyKeys.CountAsync();
        return (payments, keys);
    }

    private void Seed(PayLinkDbContext db)
    {
        AddCustomer(db, _customerId, "Primary Customer");
        AddCustomer(db, _otherCustomerId, "Other Customer");

        var billerId = Guid.NewGuid();
        db.Billers.Add(new Biller
        {
            Id = billerId,
            Code = "ELECTROCO",
            Name = "ElectroCo",
            ServiceType = "Electricity",
            Protocol = "REST",
            Status = "Active",
            AdapterKey = "electroco"
        });

        db.BillerServices.Add(new BillerService
        {
            Id = _serviceId,
            BillerId = billerId,
            Name = "Electricity bill",
            MinAmount = 10.00m,
            MaxAmount = 50_000.00m,
            Status = "Active"
        });
    }

    private static void AddCustomer(PayLinkDbContext db, Guid customerId, string name)
    {
        db.Users.Add(new User
        {
            Id = customerId,
            Name = name,
            Role = "Customer",
            PasswordHash = "not-used-in-this-test",
            CreatedAt = DateTime.UtcNow
        });

        db.Customers.Add(new Customer
        {
            UserId = customerId,
            VerificationLevel = "Basic",
            RegisteredAt = DateTime.UtcNow
        });
    }

    [Fact]
    public void Duplicate_key_sql_error_numbers_2601_and_2627_are_detected()
    {
        var ex2601 = new DbUpdateException("dup", CreateSqlException(2601));
        var ex2627 = new DbUpdateException("dup", CreateSqlException(2627));

        Assert.True(PaymentProcessingService.IsDuplicateKeyViolation(ex2601));
        Assert.True(PaymentProcessingService.IsDuplicateKeyViolation(ex2627));
    }

    [Fact]
    public void Unrelated_sql_error_number_is_not_treated_as_duplicate_key()
    {
        var fkViolation = new DbUpdateException("fk", CreateSqlException(547));
        var deadlock = new DbUpdateException("deadlock", CreateSqlException(1205));

        Assert.False(PaymentProcessingService.IsDuplicateKeyViolation(fkViolation));
        Assert.False(PaymentProcessingService.IsDuplicateKeyViolation(deadlock));
        Assert.False(PaymentProcessingService.IsDuplicateKeyViolation(new DbUpdateException("no inner")));
        Assert.False(PaymentProcessingService.IsDuplicateKeyViolation(new DbUpdateException("wrapped", new InvalidOperationException("not sql"))));
    }

    private static Microsoft.Data.SqlClient.SqlException CreateSqlException(int number)
    {
        var error = Create<Microsoft.Data.SqlClient.SqlError>();
        SetFieldOrProperty(error, "_number", number);
        SetFieldOrProperty(error, "<Number>k__BackingField", number);

        var errorCollection = Create<Microsoft.Data.SqlClient.SqlErrorCollection>();
        // Initialize internal storage used by SqlErrorCollection.Add in Microsoft.Data.SqlClient.
        var errorsField = typeof(Microsoft.Data.SqlClient.SqlErrorCollection)
            .GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            .FirstOrDefault(f => typeof(System.Collections.IList).IsAssignableFrom(f.FieldType));
        if (errorsField is not null)
        {
            var list = (System.Collections.IList)Activator.CreateInstance(errorsField.FieldType)!;
            errorsField.SetValue(errorCollection, list);
            list.Add(error);
        }
        else
        {
            typeof(Microsoft.Data.SqlClient.SqlErrorCollection)
                .GetMethod("Add", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)!
                .Invoke(errorCollection, new object[] { error });
        }

        var create = typeof(Microsoft.Data.SqlClient.SqlException).GetMethods(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)
            .First(m => m.Name == "CreateException" && m.GetParameters().Length == 2 && m.GetParameters()[0].ParameterType == typeof(Microsoft.Data.SqlClient.SqlErrorCollection));
        return (Microsoft.Data.SqlClient.SqlException)create.Invoke(null, new object?[] { errorCollection, "7.0.0" })!;
    }

    private static T Create<T>() => (T)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(T));

    private static void SetFieldOrProperty(object target, string name, object value)
    {
        var type = target.GetType();
        while (type is not null)
        {
            var field = type.GetField(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
            if (field is not null)
            {
                field.SetValue(target, value);
                return;
            }

            var prop = type.GetProperty(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
            if (prop is not null && prop.CanWrite)
            {
                prop.SetValue(target, value);
                return;
            }

            type = type.BaseType;
        }
    }

    private static object? GetFieldOrProperty(object target, string name)
    {
        var type = target.GetType();
        while (type is not null)
        {
            var field = type.GetField(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
            if (field is not null)
            {
                return field.GetValue(target);
            }

            var prop = type.GetProperty(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
            if (prop is not null && prop.CanRead)
            {
                return prop.GetValue(target);
            }

            type = type.BaseType;
        }

        return null;
    }

    /// <summary>
    /// Test double for the money-moving seam. It records every execution so a
    /// test can prove the customer is never charged twice, without depending on
    /// Person 1 or Person 2's modules still being under construction.
    /// </summary>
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
