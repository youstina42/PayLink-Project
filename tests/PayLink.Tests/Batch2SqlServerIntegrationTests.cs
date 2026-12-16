using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PayLink.Api.Data;
using PayLink.Api.Modules.AccountsAndWallet.Application.DTOs;
using PayLink.Api.Modules.AccountsAndWallet.Application.Interfaces;
using PayLink.Api.Modules.AccountsAndWallet.Application.Services;
using PayLink.Api.Modules.AccountsAndWallet.Infrastructure.Persistence;
using PayLink.Api.Modules.BillerCatalog.Application.Interfaces;
using PayLink.Api.Modules.BillerCatalog.Application.Validators;
using PayLink.Api.Modules.BillerIntegration.Application.DTOs;
using PayLink.Api.Modules.BillerIntegration.Application.Interfaces;
using PayLink.Api.Modules.BillerIntegration.Infrastructure.Callbacks;
using PayLink.Api.Modules.FeesAndCommissions.Application.Configuration;
using PayLink.Api.Modules.FeesAndCommissions.Application.Interfaces;
using PayLink.Api.Modules.FeesAndCommissions.Application.Services;
using PayLink.Api.Modules.FeesAndCommissions.Domain;
using PayLink.Api.Modules.FeesAndCommissions.Infrastructure.Persistence;
using PayLink.Api.Modules.Payments.Application.Configuration;
using PayLink.Api.Modules.Payments.Application.DTOs;
using PayLink.Api.Modules.Payments.Application.Interfaces;
using PayLink.Api.Modules.Payments.Application.Services;
using PayLink.Api.Modules.Payments.Application.Services.FraudChecks;
using PayLink.Api.Modules.Payments.Domain;
using PayLink.Api.Modules.Payments.Infrastructure.Security;

namespace PayLink.Tests;

public sealed class Batch2SqlServerIntegrationTests
{
    private const string PreviousMigrationId = "20261214204920_AddCustomerEmailAddress";
    private const string Batch2MigrationId = "20261215195924_AddPaymentInputsHistoryOrderingAndRefundConstraints";

    [SqlServerIntegrationFact]
    public async Task Concurrent_duplicate_and_conflicting_topupnet_callbacks_settle_once_and_audit_conflict_on_sql_server()
    {
        await using var database = await IsolatedSqlServerDatabase.CreateAsync();
        var (customerId, agentId, serviceId) = await SeedCatalogAndUsersAsync(database.Context, "topupnet", 500m);

        var adapter = new StaticPendingAdapter("topupnet", "topup-sql-prov-1");
        var paymentOutcome = await ExecutePaymentAsync(
            database,
            customerId,
            adapter,
            new CreatePaymentRequest(
                customerId,
                serviceId,
                100m,
                $"sql-cb-{Guid.NewGuid():N}",
                AgentId: agentId,
                BillerInputs: new Dictionary<string, string> { ["phoneNumber"] = "01012345678" }));

        Assert.Equal(PaymentStates.SentToBiller, paymentOutcome.Payment.State);

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var duplicateSuccess = new NormalizedBillerCallback(
            "sql-evt-dup-1",
            paymentOutcome.Payment.Reference,
            "topup-sql-prov-1",
            NormalizedBillerCallbackOutcome.Succeeded,
            null,
            "Confirmed",
            DateTimeOffset.UtcNow);
        var conflictingFailure = new NormalizedBillerCallback(
            "sql-evt-conflict-1",
            paymentOutcome.Payment.Reference,
            "topup-sql-prov-1",
            NormalizedBillerCallbackOutcome.Failed,
            "LATE_FAIL",
            "Conflicting failure",
            DateTimeOffset.UtcNow);

        var tasks = new[]
        {
            Task.Run(async () => { await gate.Task; await RunCallbackAsync(database, duplicateSuccess); }),
            Task.Run(async () => { await gate.Task; await RunCallbackAsync(database, duplicateSuccess); })
        };
        gate.SetResult();
        await Task.WhenAll(tasks);

        // Send conflicting terminal failure callback after completion.
        await RunCallbackAsync(database, conflictingFailure);

        // Send unknown payment reference callback concurrently.
        var unknownCallback = new NormalizedBillerCallback(
            "sql-evt-unknown-1",
            "PL-SQL-UNKNOWN-REF",
            "topup-unk-sql",
            NormalizedBillerCallbackOutcome.Succeeded,
            null,
            "Unknown ref",
            DateTimeOffset.UtcNow);
        await Task.WhenAll(
            RunCallbackAsync(database, unknownCallback),
            RunCallbackAsync(database, unknownCallback));

        await using var verify = database.CreateContext();
        var payment = await verify.Payments.AsNoTracking().SingleAsync(p => p.Id == paymentOutcome.Payment.PaymentId);
        Assert.Equal(PaymentStates.Completed, payment.State);
        Assert.Equal("topup-sql-prov-1", payment.ProviderReference);
        Assert.Equal("CAPTURED", (await verify.FundsHolds.AsNoTracking().SingleAsync(h => h.PaymentId == payment.Id)).Status);
        Assert.Equal(1, await verify.LedgerEntries.CountAsync(l => l.PaymentId == payment.Id && l.Type == "CAPTURE"));
        Assert.Equal(0, await verify.LedgerEntries.CountAsync(l => l.PaymentId == payment.Id && l.Type == "RELEASE"));
        Assert.Equal(1, await verify.AgentCommissions.CountAsync(c => c.PaymentId == payment.Id));
        Assert.Equal(1, await verify.Callbacks.CountAsync(c => c.ProviderEventId == "sql-evt-dup-1"));
        Assert.Equal(1, await verify.Callbacks.CountAsync(c => c.ProviderEventId == "sql-evt-conflict-1" && c.Outcome == "CONFLICT_TERMINAL"));
        Assert.Equal(1, await verify.AuditLogEntries.CountAsync(a => a.EntityId == payment.Id && a.Action == "CallbackOutcomeConflict"));
        Assert.Equal(1, await verify.Callbacks.CountAsync(c => c.ProviderEventId == "sql-evt-unknown-1" && c.Outcome == "UNKNOWN_REFERENCE"));
    }

    [SqlServerIntegrationFact]
    public async Task Concurrent_refund_requests_and_payment_with_refund_approval_preserve_consistency_on_sql_server()
    {
        await using var database = await IsolatedSqlServerDatabase.CreateAsync();
        var (customerId, _, serviceId) = await SeedCatalogAndUsersAsync(database.Context, "electroco", 500m);
        var otherCustomerId = await SeedAdditionalCustomerAsync(database.Context);
        var supportId = await SeedSupportUserAsync(database.Context);

        var successAdapter = new StaticSuccessAdapter("electroco");
        var completed = await ExecutePaymentAsync(
            database,
            customerId,
            successAdapter,
            new CreatePaymentRequest(customerId, serviceId, 100m, $"sql-refund-pay-{Guid.NewGuid():N}"));
        Assert.Equal(PaymentStates.Completed, completed.Payment.State);

        // 0. Another authenticated customer must still be blocked from requesting a refund for this payment.
        await using (var unauthorizedCtx = database.CreateContext())
        {
            var otherActor = new TestAccountsAndWalletActorContext();
            otherActor.Authenticate(otherCustomerId, "Customer");
            var otherWalletService = new AccountsAndWalletService(
                new EfAccountsAndWalletRepository(unauthorizedCtx),
                otherActor);

            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                otherWalletService.RequestRefundAsync(new RefundRequestCommand(
                    CustomerId: customerId,
                    PaymentId: completed.Payment.PaymentId,
                    ActorUserId: otherCustomerId,
                    Reason: "Cross-customer attempt with owner CustomerId")));

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                otherWalletService.RequestRefundAsync(new RefundRequestCommand(
                    CustomerId: otherCustomerId,
                    PaymentId: completed.Payment.PaymentId,
                    ActorUserId: otherCustomerId,
                    Reason: "Cross-customer attempt with caller CustomerId")));
        }

        // 1. Concurrent RequestRefundAsync calls on independent DbContexts -> exactly 1 succeeds!
        var reqGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var refundTasks = Enumerable.Range(0, 2).Select(_ => Task.Run(async () =>
        {
            await reqGate.Task;
            await using var ctx = database.CreateContext();
            var actor = new TestAccountsAndWalletActorContext();
            actor.Authenticate(customerId, "Customer");
            var walletService = new AccountsAndWalletService(new EfAccountsAndWalletRepository(ctx), actor);
            try
            {
                return (Dto: (RefundRequestDto?)await walletService.RequestRefundAsync(
                    new RefundRequestCommand(
                        CustomerId: customerId,
                        PaymentId: completed.Payment.PaymentId,
                        ActorUserId: customerId,
                        Reason: "Customer dispute")), Error: (Exception?)null);
            }
            catch (InvalidOperationException ex)
            {
                return (Dto: (RefundRequestDto?)null, Error: (Exception?)ex);
            }
        })).ToArray();
        reqGate.SetResult();
        var results = await Task.WhenAll(refundTasks);
        var succeededRefund = Assert.Single(results, r => r.Dto is not null).Dto!;
        Assert.Single(results, r => r.Error is InvalidOperationException);

        // 2. Concurrent ApproveRefundAsync + brand-new payment on the same customer wallet -> zero deadlocks, exact balance!
        var approveGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var approveTask = Task.Run(async () =>
        {
            await approveGate.Task;
            await using var ctx = database.CreateContext();
            var actor = new TestAccountsAndWalletActorContext();
            actor.Authenticate(supportId, "Support");
            var walletService = new AccountsAndWalletService(new EfAccountsAndWalletRepository(ctx), actor);
            return await walletService.ApproveRefundAsync(
                new ApproveRefundCommand(succeededRefund.RefundRequestId, supportId, "Verified duplicate charge"));
        });
        var secondPaymentTask = Task.Run(async () =>
        {
            await approveGate.Task;
            return await ExecutePaymentAsync(
                database,
                customerId,
                successAdapter,
                new CreatePaymentRequest(customerId, serviceId, 50m, $"sql-concurrent-pay-{Guid.NewGuid():N}"));
        });
        approveGate.SetResult();
        await Task.WhenAll(approveTask, secondPaymentTask);

        Assert.Equal(PaymentStates.Completed, (await secondPaymentTask).Payment.State);

        await using var verify = database.CreateContext();
        Assert.Equal(1, await verify.RefundRequests.CountAsync(r => r.PaymentId == completed.Payment.PaymentId));
        Assert.Equal(1, await verify.LedgerEntries.CountAsync(l => l.PaymentId == completed.Payment.PaymentId && l.Type == "REFUND"));

        var readActor = new TestAccountsAndWalletActorContext();
        readActor.Authenticate(customerId, "Customer");
        var balance = await new AccountsAndWalletService(new EfAccountsAndWalletRepository(verify), readActor)
            .GetWalletBalanceAsync(customerId);
        // Initial 500 - 102.50 (pay1) + 102.50 (refund1) - 52.50 (pay2) = 447.50
        Assert.Equal(447.50m, balance.AvailableBalance);
        Assert.Equal(0m, balance.HeldBalance);
    }

    [SqlServerIntegrationFact]
    public async Task Batch2_migration_preserves_existing_rows_and_rejects_duplicate_active_refunds()
    {
        await using var database = await IsolatedSqlServerDatabase.CreateAsync(PreviousMigrationId);
        var (customerId, _, serviceId) = await SeedCatalogAndUsersAsync(database.Context, "electroco", 200m);

        var paymentId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        // Deliberately assign GUIDs whose SQL Server uniqueidentifier sort order is the exact
        // reverse of the chronological transition chain so any migration that fabricated IDENTITY
        // values in clustered-PK order would corrupt the historical sequence.
        var idRefunded = new Guid("00000001-0000-0000-0000-000000000001");
        var idFailed = new Guid("00000002-0000-0000-0000-000000000002");
        var idSentToBiller = new Guid("00000003-0000-0000-0000-000000000003");
        var idFundsHeld = new Guid("00000004-0000-0000-0000-000000000004");
        var idInitiated = new Guid("00000005-0000-0000-0000-000000000005");
        await database.Context.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO [PAYMENTS] ([Id],[Reference],[CustomerId],[AgentId],[ServiceId],[InquiryId],[BatchFileId],[Amount],[Fee],[Total],[CommissionAmount],[State],[RejectionReason],[AwaitingReconciliation],[MinAmountSnapshot],[MaxAmountSnapshot],[CreatedAt],[UpdatedAt])
            VALUES ({paymentId}, {"PL-PREMIG-" + paymentId.ToString("N")}, {customerId}, NULL, {serviceId}, NULL, NULL, 50.00, 2.50, 52.50, 0.00, 'Refunded', 'Refused', 0, 5.00, 1000.00, {now}, {now});
            INSERT INTO [PAYMENT_HISTORY_EVENTS] ([Id],[PaymentId],[FromState],[ToState],[At],[BillerResponse],[ErrorCode])
            VALUES ({idRefunded}, {paymentId}, 'Failed', 'Refunded', {now}, NULL, NULL),
                   ({idFailed}, {paymentId}, 'SentToBiller', 'Failed', {now}, 'Refused', 'REFUSED'),
                   ({idSentToBiller}, {paymentId}, 'FundsHeld', 'SentToBiller', {now}, NULL, NULL),
                   ({idFundsHeld}, {paymentId}, 'Initiated', 'FundsHeld', {now}, NULL, NULL),
                   ({idInitiated}, {paymentId}, '', 'Initiated', {now}, NULL, NULL);
            INSERT INTO [REFUND_REQUESTS] ([Id],[PaymentId],[RequestedBy],[ApprovedBy],[Status],[Reason],[DecidedAt])
            VALUES ({Guid.NewGuid()}, {paymentId}, {customerId}, NULL, 'PENDING', 'Dup 1', NULL),
                   ({Guid.NewGuid()}, {paymentId}, {customerId}, NULL, 'PENDING', 'Dup 2', NULL);
            """);

        var migrator = database.Context.GetService<IMigrator>();
        var sqlError = await Assert.ThrowsAsync<SqlException>(() => migrator.MigrateAsync(Batch2MigrationId));
        Assert.Equal(51002, sqlError.Number);

        // Removing the duplicate row allows the migration to succeed cleanly while preserving historical rows.
        await database.Context.Database.ExecuteSqlInterpolatedAsync(
            $"DELETE TOP (1) FROM [REFUND_REQUESTS] WHERE [PaymentId] = {paymentId}");
        await migrator.MigrateAsync(Batch2MigrationId);

        await using var verify = database.CreateContext();
        var rawHistory = await verify.PaymentHistoryEvents
            .AsNoTracking()
            .Where(h => h.PaymentId == paymentId)
            .ToListAsync();
        Assert.Equal(5, rawHistory.Count);
        // Pre-migration historical rows must retain NULL SequenceNumber rather than receiving
        // fabricated identity values ordered by clustered GUID PK.
        Assert.All(rawHistory, item => Assert.Null(item.SequenceNumber));
        var orderedHistory = PaymentHistoryOrdering.Order(rawHistory);
        Assert.Equal(
            [PaymentStates.Initiated, PaymentStates.FundsHeld, PaymentStates.SentToBiller, PaymentStates.Failed, PaymentStates.Refunded],
            orderedHistory.Select(h => h.ToState).ToArray());

        // Newly inserted post-migration events automatically receive a positive SequenceNumber from PaymentHistorySequence.
        var postMigrationEvent = new PaymentHistoryEvent
        {
            Id = Guid.NewGuid(),
            PaymentId = paymentId,
            FromState = PaymentStates.Refunded,
            ToState = PaymentStates.Refunded,
            At = now.AddSeconds(1),
            BillerResponse = "Post-migration audit note"
        };
        verify.PaymentHistoryEvents.Add(postMigrationEvent);
        await verify.SaveChangesAsync();
        Assert.True(postMigrationEvent.SequenceNumber is > 0);

        var payment = await verify.Payments.AsNoTracking().SingleAsync(p => p.Id == paymentId);
        Assert.Null(payment.BillerInputsJson);
    }

    private static async Task<(Guid CustomerId, Guid AgentId, Guid ServiceId)> SeedCatalogAndUsersAsync(
        PayLinkDbContext db,
        string adapterKey,
        decimal balance)
    {
        var customerId = Guid.NewGuid();
        var agentId = Guid.NewGuid();
        var billerId = Guid.NewGuid();
        var serviceId = Guid.NewGuid();
        var walletId = Guid.NewGuid();
        var now = DateTime.UtcNow;

        db.Users.AddRange(
            new User { Id = customerId, Name = "SQL Customer", Role = "Customer", PasswordHash = "h", CreatedAt = now },
            new User { Id = agentId, Name = "SQL Agent", Role = "Agent", PasswordHash = "h", CreatedAt = now });
        db.Customers.Add(new Customer
        {
            UserId = customerId,
            VerificationLevel = "Basic",
            MobileNumber = "+201012345678",
            RegisteredAt = now
        });
        db.Accounts.Add(new Account { Id = Guid.NewGuid(), CustomerId = customerId, Status = "ACTIVE" });
        db.Wallets.AddRange(
            new Wallet { Id = walletId, OwnerUserId = customerId, OwnerType = "CUSTOMER", Currency = "EGP" },
            new Wallet { Id = Guid.NewGuid(), OwnerUserId = agentId, OwnerType = "AGENT", Currency = "EGP" });
        db.Agents.Add(new Agent { UserId = agentId });
        db.LedgerEntries.Add(new LedgerEntry
        {
            Id = Guid.NewGuid(),
            WalletId = walletId,
            Type = "CREDIT",
            Amount = balance,
            Currency = "EGP",
            Reason = "Seed balance",
            CreatedAt = now
        });
        db.Billers.Add(new Biller
        {
            Id = billerId,
            Code = $"SQL-{billerId:N}"[..14].ToUpperInvariant(),
            Name = $"SQL Biller {billerId:N}",
            ServiceType = "Utility",
            Protocol = "REST",
            Status = "Active",
            AdapterKey = adapterKey
        });
        db.BillerServices.Add(new BillerService
        {
            Id = serviceId,
            BillerId = billerId,
            Name = "SQL Service",
            MinAmount = 5m,
            MaxAmount = 10_000m,
            Status = "Active"
        });
        db.FeeRules.Add(new FeeRule
        {
            Id = Guid.NewGuid(),
            ServiceId = serviceId,
            Type = "Fixed",
            Value = 2.50m,
            MinFee = 0m,
            Tiers = "[]"
        });
        await db.SaveChangesAsync();
        return (customerId, agentId, serviceId);
    }

    private static async Task<Guid> SeedSupportUserAsync(PayLinkDbContext db)
    {
        var id = Guid.NewGuid();
        db.Users.Add(new User { Id = id, Name = "SQL Support", Role = "Support", PasswordHash = "h", CreatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();
        return id;
    }

    private static async Task<Guid> SeedAdditionalCustomerAsync(PayLinkDbContext db)
    {
        var id = Guid.NewGuid();
        var now = DateTime.UtcNow;
        db.Users.Add(new User { Id = id, Name = "Other SQL Customer", Role = "Customer", PasswordHash = "h", CreatedAt = now });
        db.Customers.Add(new Customer
        {
            UserId = id,
            VerificationLevel = "Basic",
            MobileNumber = "+201099999999",
            RegisteredAt = now
        });
        db.Accounts.Add(new Account { Id = Guid.NewGuid(), CustomerId = id, Status = "ACTIVE" });
        db.Wallets.Add(new Wallet { Id = Guid.NewGuid(), OwnerUserId = id, OwnerType = "CUSTOMER", Currency = "EGP" });
        await db.SaveChangesAsync();
        return id;
    }

    private static async Task<CreatePaymentOutcome> ExecutePaymentAsync(
        IsolatedSqlServerDatabase database,
        Guid customerId,
        IPaymentBillerAdapter adapter,
        CreatePaymentRequest request)
    {
        await using var sp = BuildSqlProvider(database, customerId, adapter);
        await using var scope = sp.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IPaymentProcessingService>().CreatePaymentAsync(request);
    }

    private static async Task RunCallbackAsync(
        IsolatedSqlServerDatabase database,
        NormalizedBillerCallback callback)
    {
        await using var sp = BuildSqlProvider(database, Guid.NewGuid(), new StaticPendingAdapter("topupnet", "ref"));
        await using var scope = sp.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ITopUpNetCallbackHandoff>().HandoffAsync(callback);
    }

    private static ServiceProvider BuildSqlProvider(
        IsolatedSqlServerDatabase database,
        Guid actorUserId,
        IPaymentBillerAdapter adapter)
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => database.CreateContext());
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(Options.Create(new PaymentsOptions()));
        services.AddSingleton(Options.Create(new FeesAndCommissionsOptions()));
        services.AddScoped<IAccountsAndWalletRepository, EfAccountsAndWalletRepository>();
        services.AddScoped<IAccountsAndWalletService, AccountsAndWalletService>();
        var inner = new TestAccountsAndWalletActorContext();
        inner.Authenticate(actorUserId, "Customer");
        services.AddScoped(_ => new PaymentActorContext(inner));
        services.AddScoped<IAccountsAndWalletActorContext>(sp => sp.GetRequiredService<PaymentActorContext>());
        services.AddScoped<IPaymentActorScopeFactory>(sp => sp.GetRequiredService<PaymentActorContext>());
        services.AddScoped<IFeesAndCommissionsRepository, EfFeesAndCommissionsRepository>();
        services.AddScoped<IFeesAndCommissionsService, FeesAndCommissionsService>();
        services.AddScoped<IFeeCalculationStrategy, FixedFeeStrategy>();
        services.AddScoped<IFeeCalculationStrategy, PercentageFeeStrategy>();
        services.AddScoped<IFeeCalculationStrategy, TieredFeeStrategy>();
        services.AddScoped<IFeeCalculationStrategy, PromotionalFeeStrategy>();
        services.AddScoped<IPaymentSystemActorProvider, PaymentSystemActorProvider>();
        services.AddScoped<IFraudCheck, BlockedAccountFraudCheck>();
        services.AddScoped<IFraudCheck, VelocityFraudCheck>();
        services.AddScoped<IFraudCheck, DailyLimitFraudCheck>();
        services.AddScoped<IFraudCheckChain, FraudCheckChain>();
        services.AddSingleton(adapter);
        services.AddScoped<IBillerAdapterRegistry, BillerAdapterRegistry>();
        services.AddLogging();
        services.AddScoped<ICustomerInputValidator, CustomerInputValidator>();
        services.AddScoped<PaymentExecutionPipeline>();
        services.AddScoped<IPaymentExecutionPipeline>(sp => sp.GetRequiredService<PaymentExecutionPipeline>());
        services.AddScoped<IPaymentRetryExecutor>(sp => sp.GetRequiredService<PaymentExecutionPipeline>());
        services.AddScoped<IPaymentProcessingService, PaymentProcessingService>();
        services.AddScoped<ITopUpNetCallbackHandoff, TopUpNetCallbackHandoff>();
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    private sealed class StaticPendingAdapter(string adapterKey, string providerRef) : IPaymentBillerAdapter
    {
        public bool CanHandle(string candidate) => string.Equals(candidate, adapterKey, StringComparison.OrdinalIgnoreCase);
        public Task<BillerDispatchResult> SendAsync(BillerDispatchRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(BillerDispatchResult.Pending("Accepted", providerRef));
        public Task<BillerDispatchResult> QueryStatusAsync(BillerDispatchRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(BillerDispatchResult.Pending("Still processing", providerRef));
    }

    private sealed class StaticSuccessAdapter(string adapterKey) : IPaymentBillerAdapter
    {
        public bool CanHandle(string candidate) => string.Equals(candidate, adapterKey, StringComparison.OrdinalIgnoreCase);
        public Task<BillerDispatchResult> SendAsync(BillerDispatchRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(BillerDispatchResult.Succeeded($"SQL-{request.Reference}", "OK"));
        public Task<BillerDispatchResult> QueryStatusAsync(BillerDispatchRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(BillerDispatchResult.Succeeded($"SQL-{request.Reference}", "Confirmed"));
    }
}
