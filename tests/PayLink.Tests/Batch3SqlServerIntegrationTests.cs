using System.Collections.Concurrent;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PayLink.Api.Data;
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
using PayLink.Api.Modules.Notifications.Application.Configuration;
using PayLink.Api.Modules.Notifications.Application.Interfaces;
using PayLink.Api.Modules.Notifications.Application.Services;
using PayLink.Api.Modules.Notifications.Domain;
using PayLink.Api.Modules.Payments.Application.Configuration;
using PayLink.Api.Modules.Payments.Application.DTOs;
using PayLink.Api.Modules.Payments.Application.Interfaces;
using PayLink.Api.Modules.Payments.Application.Services;
using PayLink.Api.Modules.Payments.Application.Services.FraudChecks;
using PayLink.Api.Modules.Payments.Domain;
using PayLink.Api.Modules.Payments.Infrastructure.Security;
using PayLink.Api.Modules.Reconciliation.Application.Configuration;
using PayLink.Api.Modules.Reconciliation.Application.DTOs;
using PayLink.Api.Modules.Reconciliation.Application.Interfaces;
using PayLink.Api.Modules.Reconciliation.Application.Services;

namespace PayLink.Tests;

public sealed class Batch3SqlServerIntegrationTests
{
    private const string PreBatch3MigrationId = "20261215195924_AddPaymentInputsHistoryOrderingAndRefundConstraints";
    private const string Batch3MigrationId = "20261215203039_AddBatch3ReconciliationAndNotificationReliability";

    [SqlServerIntegrationFact]
    public async Task Concurrent_duplicate_settlement_imports_persist_once_and_settle_unknown_payment_once_on_sql_server()
    {
        await using var database = await IsolatedSqlServerDatabase.CreateAsync();
        var (customerId, agentId, supportId, billerId, serviceId) = await SeedAsync(database.Context, "electroco", 500m);

        var timeoutAdapter = new StaticAdapter("electroco", BillerDispatchResult.Unknown("TIMEOUT", "Timed out"));
        var created = await CreatePaymentAsync(
            database,
            customerId,
            timeoutAdapter,
            new CreatePaymentRequest(customerId, serviceId, 100m, $"sql-b3-imp-{Guid.NewGuid():N}", AgentId: agentId));
        Assert.Equal(PaymentStates.Unknown, created.Payment.State);

        var fileDate = DateOnly.FromDateTime(DateTime.UtcNow);
        var csv = $"Reference,Amount,Status\n{created.Payment.Reference},100.00,PAID\n";

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = Enumerable.Range(0, 2).Select(_ => Task.Run(async () =>
        {
            await gate.Task;
            await using var sp = BuildProvider(database, customerId, timeoutAdapter);
            await using var scope = sp.CreateAsyncScope();
            var recon = scope.ServiceProvider.GetRequiredService<IReconciliationService>();
            await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));
            return await recon.ImportAsync(billerId, fileDate, stream, isAuthoritativeFinal: false, actorUserId: supportId);
        })).ToArray();
        gate.SetResult();

        var results = await Task.WhenAll(tasks);
        Assert.Single(results, r => !r.IsDuplicateReplay);
        Assert.Single(results, r => r.IsDuplicateReplay);
        Assert.Equal(results[0].SettlementFileId, results[1].SettlementFileId);
        Assert.Equal(results[0].ReportId, results[1].ReportId);

        await using var verify = database.CreateContext();
        Assert.Equal(1, await verify.SettlementFiles.CountAsync(f => f.BillerId == billerId));
        Assert.Equal(1, await verify.ReconciliationReports.CountAsync());
        Assert.Equal(PaymentStates.Completed, (await verify.Payments.SingleAsync(p => p.Id == created.Payment.PaymentId)).State);
        Assert.Equal(1, await verify.LedgerEntries.CountAsync(l => l.PaymentId == created.Payment.PaymentId && l.Type == "CAPTURE"));
        Assert.Equal(1, await verify.AgentCommissions.CountAsync(c => c.PaymentId == created.Payment.PaymentId));
    }

    [SqlServerIntegrationFact]
    public async Task Concurrent_reconciliation_retry_and_topupnet_callback_settle_same_unknown_payment_once_on_sql_server()
    {
        await using var database = await IsolatedSqlServerDatabase.CreateAsync();
        var (customerId, agentId, supportId, billerId, serviceId) = await SeedAsync(database.Context, "topupnet", 500m);

        var timeoutAdapter = new StaticAdapter(
            "topupnet",
            sendResult: BillerDispatchResult.Unknown("TIMEOUT", "Timed out"),
            queryResult: BillerDispatchResult.Succeeded("TOPUP-RACE-1", "Confirmed via retry"));
        var created = await CreatePaymentAsync(
            database,
            customerId,
            timeoutAdapter,
            new CreatePaymentRequest(
                customerId,
                serviceId,
                100m,
                $"sql-b3-race-{Guid.NewGuid():N}",
                AgentId: agentId,
                BillerInputs: new Dictionary<string, string> { ["phoneNumber"] = "01012345678" }));
        Assert.Equal(PaymentStates.Unknown, created.Payment.State);

        Guid retryId;
        await using (var db = database.CreateContext())
        {
            var retry = await db.RetryAttempts.SingleAsync(r => r.PaymentId == created.Payment.PaymentId);
            retry.ScheduledAt = DateTime.UtcNow.AddMinutes(-1);
            await db.SaveChangesAsync();
            retryId = retry.Id;
        }

        var fileDate = DateOnly.FromDateTime(DateTime.UtcNow);
        var csv = $"Reference,Amount,Status\n{created.Payment.Reference},100.00,PAID\n";
        var callback = new NormalizedBillerCallback(
            $"evt-race-{Guid.NewGuid():N}",
            created.Payment.Reference,
            "TOPUP-RACE-1",
            NormalizedBillerCallbackOutcome.Succeeded,
            null,
            "Confirmed via callback",
            DateTimeOffset.UtcNow);

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var reconTask = Task.Run(async () =>
        {
            await gate.Task;
            await using var sp = BuildProvider(database, customerId, timeoutAdapter);
            await using var scope = sp.CreateAsyncScope();
            var recon = scope.ServiceProvider.GetRequiredService<IReconciliationService>();
            await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));
            await recon.ImportAsync(billerId, fileDate, stream, false, supportId);
        });

        var retryTask = Task.Run(async () =>
        {
            await gate.Task;
            await using var sp = BuildProvider(database, customerId, timeoutAdapter);
            await using var scope = sp.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IPaymentRetryExecutor>().RetryAsync(retryId);
        });

        var callbackTask = Task.Run(async () =>
        {
            await gate.Task;
            await using var sp = BuildProvider(database, customerId, timeoutAdapter);
            await using var scope = sp.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ITopUpNetCallbackHandoff>().HandoffAsync(callback);
        });

        gate.SetResult();
        await Task.WhenAll(reconTask, retryTask, callbackTask);

        await using var verify = database.CreateContext();
        var payment = await verify.Payments.AsNoTracking().SingleAsync(p => p.Id == created.Payment.PaymentId);
        Assert.Equal(PaymentStates.Completed, payment.State);
        Assert.Equal("CAPTURED", (await verify.FundsHolds.AsNoTracking().SingleAsync(h => h.PaymentId == payment.Id)).Status);
        Assert.Equal(1, await verify.LedgerEntries.CountAsync(l => l.PaymentId == payment.Id && l.Type == "CAPTURE"));
        Assert.Equal(0, await verify.LedgerEntries.CountAsync(l => l.PaymentId == payment.Id && l.Type == "RELEASE"));
        Assert.Equal(1, await verify.AgentCommissions.CountAsync(c => c.PaymentId == payment.Id));
        Assert.Equal(1, await verify.LedgerEntries.CountAsync(l => l.PaymentId == payment.Id && l.Type == "COMMISSION"));
    }

    [SqlServerIntegrationFact]
    public async Task Concurrent_notification_workers_claim_each_notification_once_on_sql_server()
    {
        await using var database = await IsolatedSqlServerDatabase.CreateAsync();
        var (customerId, _, _, _, serviceId) = await SeedAsync(database.Context, "electroco", 500m);

        var paymentId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        database.Context.Payments.Add(new Payment
        {
            Id = paymentId,
            Reference = $"PL-SQL-NOTIF-{paymentId:N}"[..24],
            CustomerId = customerId,
            ServiceId = serviceId,
            Amount = 50m,
            Fee = 2.50m,
            Total = 52.50m,
            State = PaymentStates.Completed,
            CreatedAt = now,
            UpdatedAt = now
        });

        var notificationIds = Enumerable.Range(0, 6).Select(_ => Guid.NewGuid()).ToArray();
        foreach (var id in notificationIds)
        {
            database.Context.Notifications.Add(new Notification
            {
                Id = id,
                PaymentId = paymentId,
                CustomerId = customerId,
                ChannelCode = (int)NotificationChannel.SMS,
                Channel = NotificationChannel.SMS.ToString(),
                Recipient = "+201012345678",
                TemplateKey = "PaymentCompleted",
                Message = "Payment completed",
                Status = NotificationStatus.PENDING.ToString(),
                CreatedAt = now,
                NextAttemptAt = now.AddSeconds(-1)
            });
        }

        await database.Context.SaveChangesAsync();

        var sentKeys = new ConcurrentBag<string>();
        var sender = new SlowCountingSender(NotificationChannel.SMS, sentKeys);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var workerTasks = Enumerable.Range(0, 4).Select(_ => Task.Run(async () =>
        {
            await gate.Task;
            await using var ctx = database.CreateContext();
            var service = new NotificationService(ctx, [sender]);
            await service.ProcessPendingAsync();
        })).ToArray();

        gate.SetResult();
        await Task.WhenAll(workerTasks);

        Assert.Equal(notificationIds.Length, sentKeys.Count);
        Assert.Equal(notificationIds.Length, sentKeys.Distinct(StringComparer.Ordinal).Count());

        await using var verify = database.CreateContext();
        var rows = await verify.Notifications.AsNoTracking().Where(n => notificationIds.Contains(n.Id)).ToListAsync();
        Assert.All(rows, row =>
        {
            Assert.Equal(NotificationStatus.DELIVERED.ToString(), row.Status);
            Assert.Equal(1, row.AttemptCount);
            Assert.Null(row.ClaimOwner);
        });
    }

    [SqlServerIntegrationFact]
    public async Task Concurrent_daily_reconciliation_workers_claim_biller_job_once_on_sql_server()
    {
        await using var database = await IsolatedSqlServerDatabase.CreateAsync();
        var (_, _, _, billerId, _) = await SeedAsync(database.Context, "electroco", 200m);

        var reportDate = new DateOnly(2026, 12, 14);
        var fetchCount = 0;
        var source = new CountingFileSource((biller, _) =>
        {
            if (biller.Id != billerId)
            {
                return Task.FromResult(SettlementFileFetchResult.NotAvailable("n/a"));
            }

            Interlocked.Increment(ref fetchCount);
            return Task.FromResult(SettlementFileFetchResult.Available(
                new MemoryStream(Encoding.UTF8.GetBytes("Reference,Amount,Status\nPL-SQL-JOB-1,10.00,PAID\n"))));
        });

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = Enumerable.Range(0, 3).Select(i => Task.Run(async () =>
        {
            await gate.Task;
            await using var ctx = database.CreateContext();
            var recon = new ReconciliationService(ctx);
            var jobService = new DailyReconciliationJobService(ctx, recon, source);
            return await jobService.RunForDateAsync(reportDate, $"sql-worker-{i}");
        })).ToArray();

        gate.SetResult();
        var summaries = await Task.WhenAll(tasks);

        Assert.Equal(1, fetchCount);
        Assert.Equal(1, summaries.Sum(s => s.ReportsGenerated));

        await using var verify = database.CreateContext();
        var job = await verify.ReconciliationJobRuns.AsNoTracking().SingleAsync(j => j.BillerId == billerId && j.ReportDate == reportDate);
        Assert.Equal("COMPLETED", job.Status);
        Assert.Equal(1, job.AttemptCount);
        Assert.NotNull(job.ReportId);
        Assert.Equal(1, await verify.ReconciliationReports.CountAsync());
    }

    [SqlServerIntegrationFact]
    public async Task Batch3_migration_upgrades_pre_batch3_schema_preserving_existing_rows_on_sql_server()
    {
        await using var database = await IsolatedSqlServerDatabase.CreateAsync(PreBatch3MigrationId);
        var (customerId, _, _, billerId, serviceId) = await SeedAsync(database.Context, "electroco", 200m);

        var fileId = Guid.NewGuid();
        var rowId = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        var diffId = Guid.NewGuid();
        var paymentId = Guid.NewGuid();
        var notifId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        var fileDate = new DateOnly(2026, 12, 13);

        await database.Context.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO [PAYMENTS] ([Id],[Reference],[CustomerId],[AgentId],[ServiceId],[InquiryId],[BatchFileId],[Amount],[Fee],[Total],[CommissionAmount],[State],[RejectionReason],[AwaitingReconciliation],[MinAmountSnapshot],[MaxAmountSnapshot],[CreatedAt],[UpdatedAt],[BillerInputsJson],[ProviderReference])
            VALUES ({paymentId}, {"PL-PREB3-" + paymentId.ToString("N")}, {customerId}, NULL, {serviceId}, NULL, NULL, 40.00, 2.50, 42.50, 0.00, 'Completed', NULL, 0, 5.00, 10000.00, {now}, {now}, NULL, NULL);
            INSERT INTO [SETTLEMENT_FILES] ([Id],[BillerId],[FileDate],[ImportedAt])
            VALUES ({fileId}, {billerId}, {fileDate}, {now});
            INSERT INTO [SETTLEMENT_ROWS] ([Id],[SettlementFileId],[Reference],[Amount],[Status])
            VALUES ({rowId}, {fileId}, {"PL-PREB3-" + paymentId.ToString("N")}, 40.00, 'PAID');
            INSERT INTO [RECONCILIATION_REPORTS] ([Id],[SettlementFileId],[ReportDate],[NoDifferences],[GeneratedAt])
            VALUES ({reportId}, {fileId}, {fileDate}, 0, {now});
            INSERT INTO [RECONCILIATION_DIFFERENCES] ([Id],[ReportId],[PaymentId],[Reference],[SettlementStatus],[PaylinkStatus],[DifferenceType],[SettlementAmount],[PayLinkAmount],[Details],[Resolved])
            VALUES ({diffId}, {reportId}, {paymentId}, {"PL-PREB3-" + paymentId.ToString("N")}, 'PAID', 'FAILED', 'STATUS_MISMATCH', 40.00, 40.00, 'Legacy diff', 0);
            INSERT INTO [NOTIFICATIONS] ([Id],[PaymentId],[PaymentHistoryEventId],[CustomerId],[ChannelCode],[Channel],[Recipient],[TemplateKey],[Message],[RetryCount],[Status],[CreatedAt],[NextAttemptAt],[DeliveredAt],[LastError])
            VALUES ({notifId}, {paymentId}, NULL, {customerId}, 0, 'SMS', '+201012345678', 'PaymentCompleted', 'Legacy sms', 0, 'PENDING', {now}, {now}, NULL, NULL);
            """);

        var migrator = database.Context.GetService<IMigrator>();
        await migrator.MigrateAsync(Batch3MigrationId);

        await using var verify = database.CreateContext();
        var file = await verify.SettlementFiles.AsNoTracking().SingleAsync(f => f.Id == fileId);
        Assert.Equal(1, file.RevisionNumber);
        Assert.Equal("EGP", file.Currency);
        Assert.False(file.IsAuthoritativeFinal);
        Assert.Null(file.ContentHash);

        var diff = await verify.ReconciliationDifferences.AsNoTracking().SingleAsync(d => d.Id == diffId);
        Assert.False(diff.Resolved);
        Assert.NotEmpty(diff.RowVersion);

        var notif = await verify.Notifications.AsNoTracking().SingleAsync(n => n.Id == notifId);
        Assert.Equal("PENDING", notif.Status);
        Assert.Equal(0, notif.AttemptCount);
        Assert.Null(notif.ClaimOwner);
    }

    private static async Task<(Guid CustomerId, Guid AgentId, Guid SupportId, Guid BillerId, Guid ServiceId)> SeedAsync(
        PayLinkDbContext db,
        string adapterKey,
        decimal balance)
    {
        var customerId = Guid.NewGuid();
        var agentId = Guid.NewGuid();
        var supportId = Guid.NewGuid();
        var billerId = Guid.NewGuid();
        var serviceId = Guid.NewGuid();
        var walletId = Guid.NewGuid();
        var now = DateTime.UtcNow;

        db.Users.AddRange(
            new User { Id = customerId, Name = "SQL Customer", Role = "Customer", PasswordHash = "h", CreatedAt = now },
            new User { Id = agentId, Name = "SQL Agent", Role = "Agent", PasswordHash = "h", CreatedAt = now },
            new User { Id = supportId, Name = "SQL Support", Role = "Support", PasswordHash = "h", CreatedAt = now });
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
            Code = $"B3-{billerId:N}"[..12].ToUpperInvariant(),
            Name = $"Batch3 SQL Biller {billerId:N}",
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
        return (customerId, agentId, supportId, billerId, serviceId);
    }

    private static async Task<CreatePaymentOutcome> CreatePaymentAsync(
        IsolatedSqlServerDatabase database,
        Guid customerId,
        IPaymentBillerAdapter adapter,
        CreatePaymentRequest request)
    {
        await using var sp = BuildProvider(database, customerId, adapter);
        await using var scope = sp.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IPaymentProcessingService>().CreatePaymentAsync(request);
    }

    private static ServiceProvider BuildProvider(
        IsolatedSqlServerDatabase database,
        Guid actorUserId,
        IPaymentBillerAdapter adapter)
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => database.CreateContext());
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(Options.Create(new PaymentsOptions()));
        services.AddSingleton(Options.Create(new FeesAndCommissionsOptions()));
        services.AddSingleton(Options.Create(new ReconciliationOptions()));
        services.AddSingleton(Options.Create(new NotificationsOptions()));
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
        services.AddScoped<IPaymentReconciliationSettlementService, PaymentReconciliationSettlementService>();
        services.AddScoped<IReconciliationService, ReconciliationService>();
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    private sealed class StaticAdapter(
        string adapterKey,
        BillerDispatchResult? sendResult = null,
        BillerDispatchResult? queryResult = null) : IPaymentBillerAdapter
    {
        public bool CanHandle(string candidate) => string.Equals(candidate, adapterKey, StringComparison.OrdinalIgnoreCase);
        public Task<BillerDispatchResult> SendAsync(BillerDispatchRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(sendResult ?? BillerDispatchResult.Succeeded($"SQL-{request.Reference}", "OK"));
        public Task<BillerDispatchResult> QueryStatusAsync(BillerDispatchRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(queryResult ?? BillerDispatchResult.Succeeded($"SQL-{request.Reference}", "OK"));
    }

    private sealed class SlowCountingSender(NotificationChannel channel, ConcurrentBag<string> sentKeys) : INotificationSender
    {
        public NotificationChannel Channel { get; } = channel;
        public Task SendAsync(string recipient, string message, CancellationToken cancellationToken = default) =>
            SendAsync(recipient, message, string.Empty, cancellationToken);
        public async Task SendAsync(string recipient, string message, string idempotencyKey, CancellationToken cancellationToken = default)
        {
            await Task.Delay(30, cancellationToken);
            sentKeys.Add(idempotencyKey);
        }
    }

    private sealed class CountingFileSource(Func<Biller, DateOnly, Task<SettlementFileFetchResult>> handler) : ISettlementFileSource
    {
        public Task<SettlementFileFetchResult> TryFetchAsync(Biller biller, DateOnly reportDate, CancellationToken cancellationToken = default) =>
            handler(biller, reportDate);
    }
}
