using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PayLink.Api.Data;
using PayLink.Api.Modules.AccountsAndWallet.Application.DTOs;
using PayLink.Api.Modules.AccountsAndWallet.Application.Interfaces;
using PayLink.Api.Modules.AccountsAndWallet.Application.Services;
using PayLink.Api.Modules.AccountsAndWallet.Domain;
using PayLink.Api.Modules.AccountsAndWallet.Infrastructure.Persistence;
using PayLink.Api.Modules.BillerCatalog.Application.Interfaces;
using PayLink.Api.Modules.BillerCatalog.Application.Validators;
using PayLink.Api.Modules.BillerIntegration.Application.DTOs;
using PayLink.Api.Modules.BillerIntegration.Application.Interfaces;
using PayLink.Api.Modules.BillerIntegration.Infrastructure.Callbacks;
using PayLink.Api.Modules.FeesAndCommissions.Application.Configuration;
using PayLink.Api.Modules.FeesAndCommissions.Application.DTOs;
using PayLink.Api.Modules.FeesAndCommissions.Application.Interfaces;
using PayLink.Api.Modules.FeesAndCommissions.Application.Services;
using PayLink.Api.Modules.FeesAndCommissions.Domain;
using PayLink.Api.Modules.FeesAndCommissions.Infrastructure.Persistence;
using PayLink.Api.Modules.Notifications.Application.Interfaces;
using PayLink.Api.Modules.Notifications.Application.Services;
using PayLink.Api.Modules.Payments.Application.Configuration;
using PayLink.Api.Modules.Payments.Application.DTOs;
using PayLink.Api.Modules.Payments.Application.Interfaces;
using PayLink.Api.Modules.Payments.Application.Services;
using PayLink.Api.Modules.Payments.Application.Services.FraudChecks;
using PayLink.Api.Modules.Payments.Domain;
using PayLink.Api.Modules.Payments.Infrastructure.Security;

namespace PayLink.Person1.Api.Tests;

public sealed class ProductionFinancialLifecycleSqlServerIntegrationTests
{
    private const string DefaultAdapterKey = "prod-fin-biller";
    private const string TopUpNetAdapterKey = "topupnet";
    private static readonly TimeSpan SynchronizationTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(60);

    // -------------------------------------------------------------------------
    // Task 1 — Retry financial settlement (Success & Failure)
    // -------------------------------------------------------------------------

    [SqlServerIntegrationFact]
    public async Task Unknown_payment_settled_by_successful_retry_captures_once_credits_configured_agent_commission_and_ignores_replay()
    {
        using var cancellation = new CancellationTokenSource(TestTimeout);
        await using var database = await Person1SqlServerDatabase.CreateAsync(cancellation.Token);

        const decimal initialBalance = 500.00m;
        const decimal paymentAmount = 100.00m;
        const decimal fixedFee = 10.00m;
        const decimal expectedTotal = 110.00m;
        const decimal configuredCommissionRate = 25.00m; // Non-default rate (default is 40%)
        const decimal expectedCommission = 2.50m;        // 25% of 10.00 EGP

        var startUtc = new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);
        var clock = new MutableTimeProvider(startUtc);

        var customer = await SeedCustomerWithBalanceAsync(database.Context, initialBalance, "+201011112222", cancellation.Token);
        var agent = await SeedAgentWithWalletAsync(database.Context, cancellation.Token);
        var catalog = await SeedBillableServiceAsync(
            database.Context,
            DefaultAdapterKey,
            FeeRuleType.Fixed,
            fixedFee,
            0m,
            "[]",
            cancellation.Token);

        var adapter = new SequencedBillerAdapter(
            DefaultAdapterKey,
            BillerDispatchResult.Unknown("BILLER_TIMEOUT", "Initial dispatch timed out."),
            queryResults: [BillerDispatchResult.Succeeded("PROV-RETRY-OK-01", "Confirmed on first retry.")]);

        var actor = new SwitchableActorContext(customer.UserId, "Customer");
        await using var provider = BuildProductionServiceProvider(
            database,
            actor,
            adapter,
            clock,
            configuredCommissionRate);

        var idempotencyKey = $"retry-success-{Guid.NewGuid():N}";
        var request = new CreatePaymentRequest(
            customer.UserId,
            catalog.ServiceId,
            paymentAmount,
            idempotencyKey,
            agent.UserId);

        CreatePaymentOutcome initialOutcome;
        await using (var scope = provider.CreateAsyncScope())
        {
            var paymentService = scope.ServiceProvider.GetRequiredService<IPaymentProcessingService>();
            initialOutcome = await paymentService.CreatePaymentAsync(request, cancellation.Token);
        }

        Assert.False(initialOutcome.IsReplay);
        Assert.Equal(PaymentStates.Unknown, initialOutcome.Payment.State);
        Assert.Equal(fixedFee, initialOutcome.Payment.Fee);
        Assert.Equal(expectedTotal, initialOutcome.Payment.Total);

        // Verify funds remain strictly held while Unknown (no premature capture/release/commission).
        Guid retryAttemptId;
        await using (var midVerify = database.CreateContext())
        {
            var midWallet = CreateWalletService(midVerify, customer.UserId, "Customer");
            var midBalance = await midWallet.GetWalletBalanceAsync(customer.UserId, cancellation.Token);
            Assert.Equal(initialBalance - expectedTotal, midBalance.AvailableBalance);
            Assert.Equal(expectedTotal, midBalance.HeldBalance);

            var midHold = await midVerify.FundsHolds.AsNoTracking()
                .SingleAsync(item => item.PaymentId == initialOutcome.Payment.PaymentId, cancellation.Token);
            Assert.Equal("ACTIVE", midHold.Status);
            Assert.Equal(0, await midVerify.AgentCommissions.AsNoTracking()
                .CountAsync(item => item.PaymentId == initialOutcome.Payment.PaymentId, cancellation.Token));

            var scheduledRetry = await midVerify.RetryAttempts.AsNoTracking()
                .SingleAsync(item => item.PaymentId == initialOutcome.Payment.PaymentId, cancellation.Token);
            Assert.Equal(1, scheduledRetry.AttemptNo);
            Assert.Null(scheduledRetry.ExecutedAt);
            retryAttemptId = scheduledRetry.Id;
        }

        // Advance deterministic clock past the 1-minute first retry delay and execute the retry.
        clock.Advance(TimeSpan.FromMinutes(2));
        await using (var retryScope = provider.CreateAsyncScope())
        {
            var retryExecutor = retryScope.ServiceProvider.GetRequiredService<IPaymentRetryExecutor>();
            await retryExecutor.RetryAsync(retryAttemptId, cancellation.Token);
        }

        // Replay the completed request with the same idempotency key; no financial operation may duplicate.
        CreatePaymentOutcome replayOutcome;
        await using (var replayScope = provider.CreateAsyncScope())
        {
            var paymentService = replayScope.ServiceProvider.GetRequiredService<IPaymentProcessingService>();
            replayOutcome = await paymentService.CreatePaymentAsync(request, cancellation.Token);
        }

        Assert.True(replayOutcome.IsReplay);
        Assert.Equal(initialOutcome.Payment.PaymentId, replayOutcome.Payment.PaymentId);
        Assert.Equal(PaymentStates.Completed, replayOutcome.Payment.State);
        Assert.Equal(1, adapter.SendCount);
        Assert.Equal(1, adapter.QueryCount);

        // Verify final persisted state through a fresh DbContext.
        await using var verify = database.CreateContext();
        var payment = await verify.Payments.AsNoTracking()
            .SingleAsync(item => item.Id == initialOutcome.Payment.PaymentId, cancellation.Token);
        Assert.Equal(PaymentStates.Completed, payment.State);
        Assert.Equal(fixedFee, payment.Fee);
        Assert.Equal(expectedTotal, payment.Total);
        Assert.Equal(expectedCommission, payment.CommissionAmount);
        Assert.False(payment.AwaitingReconciliation);

        var customerBalance = await CreateWalletService(verify, customer.UserId, "Customer")
            .GetWalletBalanceAsync(customer.UserId, cancellation.Token);
        Assert.Equal(initialBalance - expectedTotal, customerBalance.AvailableBalance);
        Assert.Equal(0m, customerBalance.HeldBalance);

        var hold = await verify.FundsHolds.AsNoTracking()
            .SingleAsync(item => item.PaymentId == payment.Id, cancellation.Token);
        Assert.Equal("CAPTURED", hold.Status);
        Assert.Equal(expectedTotal, hold.Amount);

        var customerEntries = await verify.LedgerEntries.AsNoTracking()
            .Where(item => item.WalletId == customer.WalletId)
            .ToListAsync(cancellation.Token);
        Assert.Equal(3, customerEntries.Count);
        Assert.Equal(initialBalance, Assert.Single(customerEntries, item => item.Type == "CREDIT").Amount);
        var holdEntry = Assert.Single(customerEntries, item => item.Type == "HOLD");
        var captureEntry = Assert.Single(customerEntries, item => item.Type == "CAPTURE");
        Assert.Equal(expectedTotal, holdEntry.Amount);
        Assert.Equal(expectedTotal, captureEntry.Amount);
        Assert.Equal(hold.Id, holdEntry.HoldId);
        Assert.Equal(hold.Id, captureEntry.HoldId);

        // Agent commission persisted once at the configured 25% rate.
        var commission = await verify.AgentCommissions.AsNoTracking()
            .SingleAsync(item => item.PaymentId == payment.Id, cancellation.Token);
        Assert.Equal(agent.UserId, commission.AgentId);
        Assert.Equal(expectedCommission, commission.Amount);
        Assert.NotNull(commission.LedgerEntryId);

        var agentEntries = await verify.LedgerEntries.AsNoTracking()
            .Where(item => item.WalletId == agent.WalletId)
            .ToListAsync(cancellation.Token);
        var commissionEntry = Assert.Single(agentEntries);
        Assert.Equal("COMMISSION", commissionEntry.Type);
        Assert.Equal(expectedCommission, commissionEntry.Amount);
        Assert.Equal(payment.Id, commissionEntry.PaymentId);
        Assert.Equal(commission.LedgerEntryId, commissionEntry.Id);

        // Audit records: FundsHeld, FundsCaptured, and AgentCommissionCredited.
        var holdAudits = await verify.AuditLogEntries.AsNoTracking()
            .Where(item => item.EntityType == "FundsHold" && item.EntityId == hold.Id)
            .ToListAsync(cancellation.Token);
        Assert.Equal(2, holdAudits.Count);
        Assert.Single(holdAudits, item => item.Action == "FundsHeld" && item.ActorType == "SYSTEM");
        Assert.Single(holdAudits, item => item.Action == "FundsCaptured" && item.ActorType == "SYSTEM");

        var commissionAudit = await verify.AuditLogEntries.AsNoTracking()
            .SingleAsync(item => item.Action == "AgentCommissionCredited" && item.EntityId == commissionEntry.Id, cancellation.Token);
        Assert.Equal("LedgerEntry", commissionAudit.EntityType);
        Assert.Equal("SYSTEM", commissionAudit.ActorType);
    }

    [SqlServerIntegrationFact]
    public async Task Unknown_payment_settled_by_failed_retry_releases_hold_restores_balance_and_skips_commission()
    {
        using var cancellation = new CancellationTokenSource(TestTimeout);
        await using var database = await Person1SqlServerDatabase.CreateAsync(cancellation.Token);

        const decimal initialBalance = 300.00m;
        const decimal paymentAmount = 80.00m;
        const decimal fixedFee = 5.00m;
        const decimal expectedTotal = 85.00m;

        var startUtc = new DateTimeOffset(2026, 12, 14, 11, 0, 0, TimeSpan.Zero);
        var clock = new MutableTimeProvider(startUtc);

        var customer = await SeedCustomerWithBalanceAsync(database.Context, initialBalance, "+201022223333", cancellation.Token);
        var agent = await SeedAgentWithWalletAsync(database.Context, cancellation.Token);
        var catalog = await SeedBillableServiceAsync(
            database.Context,
            DefaultAdapterKey,
            FeeRuleType.Fixed,
            fixedFee,
            0m,
            "[]",
            cancellation.Token);

        var adapter = new SequencedBillerAdapter(
            DefaultAdapterKey,
            BillerDispatchResult.Unknown("BILLER_TIMEOUT", "Initial request timed out."),
            queryResults: [BillerDispatchResult.Failed("BILLER_REFUSED", "Confirmed refusal on retry.")]);

        var actor = new SwitchableActorContext(customer.UserId, "Customer");
        await using var provider = BuildProductionServiceProvider(database, actor, adapter, clock);

        CreatePaymentOutcome initialOutcome;
        await using (var scope = provider.CreateAsyncScope())
        {
            var paymentService = scope.ServiceProvider.GetRequiredService<IPaymentProcessingService>();
            initialOutcome = await paymentService.CreatePaymentAsync(
                new CreatePaymentRequest(
                    customer.UserId,
                    catalog.ServiceId,
                    paymentAmount,
                    $"retry-fail-{Guid.NewGuid():N}",
                    agent.UserId),
                cancellation.Token);
        }

        Assert.Equal(PaymentStates.Unknown, initialOutcome.Payment.State);

        Guid retryAttemptId;
        await using (var midVerify = database.CreateContext())
        {
            var midHold = await midVerify.FundsHolds.AsNoTracking()
                .SingleAsync(item => item.PaymentId == initialOutcome.Payment.PaymentId, cancellation.Token);
            Assert.Equal("ACTIVE", midHold.Status);

            var retry = await midVerify.RetryAttempts.AsNoTracking()
                .SingleAsync(item => item.PaymentId == initialOutcome.Payment.PaymentId, cancellation.Token);
            retryAttemptId = retry.Id;
        }

        clock.Advance(TimeSpan.FromMinutes(2));
        await using (var retryScope = provider.CreateAsyncScope())
        {
            var retryExecutor = retryScope.ServiceProvider.GetRequiredService<IPaymentRetryExecutor>();
            await retryExecutor.RetryAsync(retryAttemptId, cancellation.Token);
        }

        await using var verify = database.CreateContext();
        Assert.Equal(1, adapter.SendCount);
        Assert.Equal(1, adapter.QueryCount);
        var payment = await verify.Payments.AsNoTracking()
            .SingleAsync(item => item.Id == initialOutcome.Payment.PaymentId, cancellation.Token);
        Assert.Equal(PaymentStates.Refunded, payment.State);
        Assert.Equal(0m, payment.CommissionAmount);
        Assert.False(payment.AwaitingReconciliation);

        var hold = await verify.FundsHolds.AsNoTracking()
            .SingleAsync(item => item.PaymentId == payment.Id, cancellation.Token);
        Assert.Equal("RELEASED", hold.Status);

        var walletService = CreateWalletService(verify, customer.UserId, "Customer");
        var balance = await walletService.GetWalletBalanceAsync(customer.UserId, cancellation.Token);
        Assert.Equal(initialBalance, balance.AvailableBalance);
        Assert.Equal(0m, balance.HeldBalance);

        var history = await walletService.GetTransactionHistoryAsync(customer.UserId, cancellation.Token);
        Assert.Equal(3, history.Count);
        Assert.Single(history, item => item.Type == LedgerEntryType.Credit && item.Amount == initialBalance);
        Assert.Single(history, item => item.Type == LedgerEntryType.Hold && item.Amount == expectedTotal && item.PaymentId == payment.Id);
        Assert.Single(history, item => item.Type == LedgerEntryType.Release && item.Amount == expectedTotal && item.PaymentId == payment.Id);
        Assert.DoesNotContain(history, item => item.Type == LedgerEntryType.Capture);

        Assert.Equal(0, await verify.AgentCommissions.AsNoTracking()
            .CountAsync(item => item.PaymentId == payment.Id, cancellation.Token));
        Assert.Equal(0, await verify.LedgerEntries.AsNoTracking()
            .CountAsync(item => item.WalletId == agent.WalletId, cancellation.Token));

        var holdAudits = await verify.AuditLogEntries.AsNoTracking()
            .Where(item => item.EntityType == "FundsHold" && item.EntityId == hold.Id)
            .ToListAsync(cancellation.Token);
        Assert.Equal(2, holdAudits.Count);
        Assert.Single(holdAudits, item => item.Action == "FundsHeld" && item.ActorType == "SYSTEM");
        Assert.Single(holdAudits, item => item.Action == "FundsReleased" && item.ActorType == "SYSTEM");
    }

    // -------------------------------------------------------------------------
    // Task 2 — Concurrent duplicate TopUpNet callbacks on SQL Server
    // -------------------------------------------------------------------------

    [SqlServerIntegrationTheory]
    [InlineData(NormalizedBillerCallbackOutcome.Succeeded)]
    [InlineData(NormalizedBillerCallbackOutcome.Failed)]
    public async Task Concurrent_duplicate_topupnet_callbacks_settle_financials_once_on_sql_server(
        NormalizedBillerCallbackOutcome callbackOutcome)
    {
        using var cancellation = new CancellationTokenSource(TestTimeout);
        await using var database = await Person1SqlServerDatabase.CreateAsync(cancellation.Token);

        const decimal initialBalance = 400.00m;
        const decimal paymentAmount = 100.00m;
        const decimal fixedFee = 10.00m;
        const decimal expectedTotal = 110.00m;
        const decimal commissionRate = 30.00m;
        const decimal expectedCommission = 3.00m;

        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero));
        var customer = await SeedCustomerWithBalanceAsync(database.Context, initialBalance, "+201033334444", cancellation.Token);
        var agent = await SeedAgentWithWalletAsync(database.Context, cancellation.Token);
        var catalog = await SeedBillableServiceAsync(
            database.Context,
            TopUpNetAdapterKey,
            FeeRuleType.Fixed,
            fixedFee,
            0m,
            "[]",
            cancellation.Token);

        var adapter = new SequencedBillerAdapter(
            TopUpNetAdapterKey,
            BillerDispatchResult.Pending("TopUpNet accepted request for async callback."));

        var actor = new SwitchableActorContext(customer.UserId, "Customer");
        await using var provider = BuildProductionServiceProvider(
            database,
            actor,
            adapter,
            clock,
            commissionRate);

        CreatePaymentOutcome initialOutcome;
        await using (var createScope = provider.CreateAsyncScope())
        {
            var paymentService = createScope.ServiceProvider.GetRequiredService<IPaymentProcessingService>();
            initialOutcome = await paymentService.CreatePaymentAsync(
                new CreatePaymentRequest(
                    customer.UserId,
                    catalog.ServiceId,
                    paymentAmount,
                    $"topupnet-cb-{Guid.NewGuid():N}",
                    agent.UserId),
                cancellation.Token);
        }

        Assert.Equal(PaymentStates.SentToBiller, initialOutcome.Payment.State);
        var clientReference = initialOutcome.Payment.Reference;

        var callbacks = new[]
        {
            CreateTopUpNetCallback($"evt-dup-{Guid.NewGuid():N}", clientReference, callbackOutcome, clock.GetUtcNow()),
            CreateTopUpNetCallback($"evt-distinct-{Guid.NewGuid():N}", clientReference, callbackOutcome, clock.GetUtcNow())
        };
        // Three concurrent deliveries: two identical ProviderEventIds + one distinct ProviderEventId.
        var deliveries = new[] { callbacks[0], callbacks[0], callbacks[1] };
        var startGate = new AsyncStartGate(deliveries.Length, SynchronizationTimeout);

        var tasks = deliveries.Select(cb => Task.Run(async () =>
        {
            await using var scope = provider.CreateAsyncScope();
            var handoff = scope.ServiceProvider.GetRequiredService<ITopUpNetCallbackHandoff>();
            await startGate.SignalAndWaitAsync(cancellation.Token);
            await handoff.HandoffAsync(cb, cancellation.Token);
        }, cancellation.Token)).ToArray();

        await Task.WhenAll(tasks).WaitAsync(TestTimeout, cancellation.Token);

        // Deliver a conflicting opposite-outcome callback after terminal settlement.
        var conflictingOutcome = callbackOutcome == NormalizedBillerCallbackOutcome.Succeeded
            ? NormalizedBillerCallbackOutcome.Failed
            : NormalizedBillerCallbackOutcome.Succeeded;
        var conflictingCallback = CreateTopUpNetCallback(
            $"evt-conflict-{Guid.NewGuid():N}",
            clientReference,
            conflictingOutcome,
            clock.GetUtcNow());
        await using (var conflictScope = provider.CreateAsyncScope())
        {
            var handoff = conflictScope.ServiceProvider.GetRequiredService<ITopUpNetCallbackHandoff>();
            await handoff.HandoffAsync(conflictingCallback, cancellation.Token);
        }

        await using var verify = database.CreateContext();
        var payment = await verify.Payments.AsNoTracking()
            .SingleAsync(item => item.Id == initialOutcome.Payment.PaymentId, cancellation.Token);
        var hold = await verify.FundsHolds.AsNoTracking()
            .SingleAsync(item => item.PaymentId == payment.Id, cancellation.Token);

        var expectedAppliedOutcome = callbackOutcome == NormalizedBillerCallbackOutcome.Succeeded
            ? "APPLIED_SUCCESS"
            : "APPLIED_FAILURE";
        var callbackRows = await verify.Callbacks.AsNoTracking()
            .Where(item => item.PaymentId == payment.Id)
            .ToListAsync(cancellation.Token);
        Assert.Equal(3, callbackRows.Count);
        Assert.Equal(3, callbackRows.Select(item => item.ProviderEventId).Distinct(StringComparer.Ordinal).Count());
        Assert.Single(callbackRows, item => item.Outcome == expectedAppliedOutcome);
        Assert.Single(callbackRows, item => item.Outcome == "IGNORED_DUPLICATE_TERMINAL");
        Assert.Single(callbackRows, item =>
            item.ProviderEventId == conflictingCallback.EventId &&
            item.Outcome == "CONFLICT_TERMINAL");
        Assert.Equal(1, await verify.AuditLogEntries.AsNoTracking()
            .CountAsync(item => item.EntityType == "Payment" &&
                                item.EntityId == payment.Id &&
                                item.Action == "CallbackOutcomeConflict", cancellation.Token));

        var customerEntries = await verify.LedgerEntries.AsNoTracking()
            .Where(item => item.WalletId == customer.WalletId)
            .ToListAsync(cancellation.Token);
        Assert.Equal(3, customerEntries.Count);
        Assert.Single(customerEntries, item => item.Type == "CREDIT" && item.Amount == initialBalance);
        Assert.Single(customerEntries, item => item.Type == "HOLD" && item.Amount == expectedTotal);

        var customerBalance = await CreateWalletService(verify, customer.UserId, "Customer")
            .GetWalletBalanceAsync(customer.UserId, cancellation.Token);
        Assert.Equal(0m, customerBalance.HeldBalance);

        var holdAudits = await verify.AuditLogEntries.AsNoTracking()
            .Where(item => item.EntityType == "FundsHold" && item.EntityId == hold.Id)
            .ToListAsync(cancellation.Token);
        Assert.Equal(2, holdAudits.Count);
        Assert.Single(holdAudits, item => item.Action == "FundsHeld");

        if (callbackOutcome == NormalizedBillerCallbackOutcome.Succeeded)
        {
            Assert.Equal(PaymentStates.Completed, payment.State);
            Assert.Equal("CAPTURED", hold.Status);
            Assert.Equal(initialBalance - expectedTotal, customerBalance.AvailableBalance);
            Assert.Single(customerEntries, item => item.Type == "CAPTURE" && item.Amount == expectedTotal);
            Assert.DoesNotContain(customerEntries, item => item.Type == "RELEASE");
            Assert.Single(holdAudits, item => item.Action == "FundsCaptured");

            var commission = await verify.AgentCommissions.AsNoTracking()
                .SingleAsync(item => item.PaymentId == payment.Id, cancellation.Token);
            Assert.Equal(expectedCommission, commission.Amount);
            Assert.Equal(expectedCommission, payment.CommissionAmount);

            var agentEntries = await verify.LedgerEntries.AsNoTracking()
                .Where(item => item.WalletId == agent.WalletId)
                .ToListAsync(cancellation.Token);
            var agentCommissionEntry = Assert.Single(agentEntries);
            Assert.Equal("COMMISSION", agentCommissionEntry.Type);
            Assert.Equal(expectedCommission, agentCommissionEntry.Amount);

            var agentBalance = agentEntries.Sum(entry => entry.Amount);
            Assert.Equal(expectedCommission, agentBalance);
            Assert.Equal(1, await verify.AuditLogEntries.AsNoTracking()
                .CountAsync(item => item.Action == "AgentCommissionCredited" && item.EntityId == agentCommissionEntry.Id, cancellation.Token));
        }
        else
        {
            Assert.Equal(PaymentStates.Refunded, payment.State);
            Assert.Equal("RELEASED", hold.Status);
            Assert.Equal(initialBalance, customerBalance.AvailableBalance);
            Assert.Single(customerEntries, item => item.Type == "RELEASE" && item.Amount == expectedTotal);
            Assert.DoesNotContain(customerEntries, item => item.Type == "CAPTURE");
            Assert.Single(holdAudits, item => item.Action == "FundsReleased");

            Assert.Equal(0m, payment.CommissionAmount);
            Assert.Equal(0, await verify.AgentCommissions.AsNoTracking()
                .CountAsync(item => item.PaymentId == payment.Id, cancellation.Token));
            Assert.Equal(0, await verify.LedgerEntries.AsNoTracking()
                .CountAsync(item => item.WalletId == agent.WalletId, cancellation.Token));
        }
    }

    // -------------------------------------------------------------------------
    // Task 3 — Non-fixed fee strategies through real production pipeline
    // -------------------------------------------------------------------------

    [SqlServerIntegrationFact]
    public async Task Percentage_tiered_and_promotional_fees_settle_accurately_through_production_pipeline()
    {
        using var cancellation = new CancellationTokenSource(TestTimeout);
        await using var database = await Person1SqlServerDatabase.CreateAsync(cancellation.Token);

        const decimal initialBalance = 2_000.00m;
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 15, 22, 0, 0, TimeSpan.Zero));
        // Use a second customer for promotional payments so the 6 fee-strategy payments remain
        // strictly below VelocityFraudCheck's 5-payments-per-60s threshold (which uses DateTime.UtcNow).
        var customer = await SeedCustomerWithBalanceAsync(database.Context, initialBalance, "+201044445555", cancellation.Token);
        var promoCustomer = await SeedCustomerWithBalanceAsync(database.Context, initialBalance, "+201044445556", cancellation.Token);

        // 1. Percentage rule: 1.5% with 1.00 EGP minimum fee.
        var percentageCatalog = await SeedBillableServiceAsync(
            database.Context,
            DefaultAdapterKey,
            FeeRuleType.Percentage,
            1.5m,
            1.00m,
            "[]",
            cancellation.Token);

        // 2. Tiered rule: <= 200 EGP => 2.00 EGP; > 200 EGP => 4.00 EGP.
        var tiersJson = JsonSerializer.Serialize(new[]
        {
            new FeeTier(200.00m, 2.00m),
            new FeeTier(null, 4.00m)
        });
        var tieredCatalog = await SeedBillableServiceAsync(
            database.Context,
            DefaultAdapterKey,
            FeeRuleType.Tiered,
            0m,
            0m,
            tiersJson,
            cancellation.Token);

        // 3. Promotional biller: normal Percentage 2.0% (min 1.00), active promotion 2026-12-10..2026-12-15.
        var promoCatalog = await SeedBillableServiceAsync(
            database.Context,
            DefaultAdapterKey,
            FeeRuleType.Percentage,
            2.0m,
            1.00m,
            "[]",
            cancellation.Token);
        database.Context.Promotions.Add(new Promotion
        {
            Id = Guid.NewGuid(),
            BillerId = promoCatalog.BillerId,
            StartDate = new DateOnly(2026, 12, 10),
            EndDate = new DateOnly(2026, 12, 15)
        });
        await database.Context.SaveChangesAsync(cancellation.Token);

        var adapter = new AlwaysSuccessBillerAdapter(DefaultAdapterKey);
        var actor = new SwitchableActorContext(customer.UserId, "Customer");
        await using var provider = BuildProductionServiceProvider(database, actor, adapter, clock);

        var remainingBalances = new Dictionary<Guid, decimal>
        {
            [customer.UserId] = initialBalance,
            [promoCustomer.UserId] = initialBalance
        };

        async Task ExecuteAndAssertPaymentAsync(
            CustomerWalletFixture targetCustomer,
            Guid serviceId,
            decimal amount,
            decimal expectedFee,
            string keyPrefix)
        {
            actor.Authenticate(targetCustomer.UserId, "Customer");
            var expectedTotal = amount + expectedFee;
            CreatePaymentOutcome outcome;
            await using (var scope = provider.CreateAsyncScope())
            {
                var paymentService = scope.ServiceProvider.GetRequiredService<IPaymentProcessingService>();
                outcome = await paymentService.CreatePaymentAsync(
                    new CreatePaymentRequest(
                        targetCustomer.UserId,
                        serviceId,
                        amount,
                        $"{keyPrefix}-{Guid.NewGuid():N}"),
                    cancellation.Token);
            }

            Assert.Equal(PaymentStates.Completed, outcome.Payment.State);
            Assert.Equal(expectedFee, outcome.Payment.Fee);
            Assert.Equal(expectedTotal, outcome.Payment.Total);

            remainingBalances[targetCustomer.UserId] -= expectedTotal;

            await using var verify = database.CreateContext();
            var payment = await verify.Payments.AsNoTracking()
                .SingleAsync(item => item.Id == outcome.Payment.PaymentId, cancellation.Token);
            Assert.Equal(expectedFee, payment.Fee);
            Assert.Equal(expectedTotal, payment.Total);

            var hold = await verify.FundsHolds.AsNoTracking()
                .SingleAsync(item => item.PaymentId == payment.Id, cancellation.Token);
            Assert.Equal("CAPTURED", hold.Status);
            Assert.Equal(expectedTotal, hold.Amount);

            var paymentEntries = await verify.LedgerEntries.AsNoTracking()
                .Where(item => item.PaymentId == payment.Id)
                .ToListAsync(cancellation.Token);
            Assert.Equal(expectedTotal, Assert.Single(paymentEntries, item => item.Type == "HOLD").Amount);
            Assert.Equal(expectedTotal, Assert.Single(paymentEntries, item => item.Type == "CAPTURE").Amount);

            var balance = await CreateWalletService(verify, targetCustomer.UserId, "Customer")
                .GetWalletBalanceAsync(targetCustomer.UserId, cancellation.Token);
            Assert.Equal(remainingBalances[targetCustomer.UserId], balance.AvailableBalance);
            Assert.Equal(0m, balance.HeldBalance);
        }

        // Percentage below floor: 1.5% of 40.00 = 0.60 -> MinFee 1.00.
        await ExecuteAndAssertPaymentAsync(customer, percentageCatalog.ServiceId, 40.00m, 1.00m, "pct-min");
        // Percentage above floor: 1.5% of 200.00 = 3.00.
        await ExecuteAndAssertPaymentAsync(customer, percentageCatalog.ServiceId, 200.00m, 3.00m, "pct-normal");
        // Tiered at boundary: 200.00 -> 2.00.
        await ExecuteAndAssertPaymentAsync(customer, tieredCatalog.ServiceId, 200.00m, 2.00m, "tier-boundary");
        // Tiered above boundary: 200.01 -> 4.00.
        await ExecuteAndAssertPaymentAsync(customer, tieredCatalog.ServiceId, 200.01m, 4.00m, "tier-above");
        // Active promotion (2026-12-15 inclusive): 0.00 fee.
        await ExecuteAndAssertPaymentAsync(promoCustomer, promoCatalog.ServiceId, 100.00m, 0.00m, "promo-active");

        // Advance deterministic clock past promotion expiry (2026-12-16 01:00 UTC).
        clock.Advance(TimeSpan.FromHours(3));
        // Expired promotion falls back to Percentage 2.0% of 150.00 = 3.00.
        await ExecuteAndAssertPaymentAsync(promoCustomer, promoCatalog.ServiceId, 150.00m, 3.00m, "promo-expired");
    }

    // -------------------------------------------------------------------------
    // Task 4 — Persisted configurable payment limits through production pipeline
    // -------------------------------------------------------------------------

    [SqlServerIntegrationFact]
    public async Task Persisted_payment_limits_and_verification_upgrade_are_enforced_by_production_pipeline()
    {
        using var cancellation = new CancellationTokenSource(TestTimeout);
        await using var database = await Person1SqlServerDatabase.CreateAsync(cancellation.Token);

        const decimal initialBalance = 10_000.00m;
        const decimal fixedFee = 2.00m;
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 14, 13, 0, 0, TimeSpan.Zero));

        var adminId = await SeedUserAsync(database.Context, "Admin", cancellation.Token);
        var customer = await SeedCustomerWithBalanceAsync(database.Context, initialBalance, "+201055556666", cancellation.Token);
        var catalog = await SeedBillableServiceAsync(
            database.Context,
            DefaultAdapterKey,
            FeeRuleType.Fixed,
            fixedFee,
            0m,
            "[]",
            cancellation.Token,
            minAmount: 1m,
            maxAmount: 50_000m);

        var adapter = new AlwaysSuccessBillerAdapter(DefaultAdapterKey);
        var actor = new SwitchableActorContext(adminId, "Admin");
        await using var provider = BuildProductionServiceProvider(database, actor, adapter, clock);

        // Configure persisted limits via real administrative service operations.
        await using (var adminScope = provider.CreateAsyncScope())
        {
            var accountsService = adminScope.ServiceProvider.GetRequiredService<IAccountsAndWalletService>();
            await accountsService.UpdatePaymentLimitRuleAsync(
                new UpdatePaymentLimitRuleRequest(VerificationLevel.Basic, adminId, 25.00m, 300.00m, 400.00m, "Configure Basic limits for integration test."),
                cancellation.Token);
            await accountsService.UpdatePaymentLimitRuleAsync(
                new UpdatePaymentLimitRuleRequest(VerificationLevel.Verified, adminId, 25.00m, 1_500.00m, 2_000.00m, "Configure Verified limits for integration test."),
                cancellation.Token);
        }

        actor.Authenticate(customer.UserId, "Customer");

        async Task<CreatePaymentOutcome> PayAsync(decimal amount, string keyPrefix)
        {
            await using var scope = provider.CreateAsyncScope();
            var paymentService = scope.ServiceProvider.GetRequiredService<IPaymentProcessingService>();
            return await paymentService.CreatePaymentAsync(
                new CreatePaymentRequest(
                    customer.UserId,
                    catalog.ServiceId,
                    amount,
                    $"{keyPrefix}-{Guid.NewGuid():N}"),
                cancellation.Token);
        }

        // 1. Below configured MinPayment (24.99 < 25.00) -> Rejected, no hold/ledger.
        var belowMin = await PayAsync(24.99m, "limit-below-min");
        Assert.Equal(PaymentStates.Rejected, belowMin.Payment.State);

        // 2. Above configured MaxPayment (300.01 > 300.00) -> Rejected, no hold/ledger.
        var aboveMax = await PayAsync(300.01m, "limit-above-max");
        Assert.Equal(PaymentStates.Rejected, aboveMax.Payment.State);

        // 3. Valid Basic payment (250.00 + 2.00 fee = 252.00) -> Completed.
        var validBasic = await PayAsync(250.00m, "limit-valid-basic");
        Assert.Equal(PaymentStates.Completed, validBasic.Payment.State);

        // 4. Exceeds Basic DailyLimit (250.00 + 150.01 = 400.01 > 400.00, within MaxPayment 300.00) -> Rejected.
        var aboveBasicDaily = await PayAsync(150.01m, "limit-above-basic-daily");
        Assert.Equal(PaymentStates.Rejected, aboveBasicDaily.Payment.State);

        // 5. Upgrade customer from Basic to Verified via real admin service operation.
        actor.Authenticate(adminId, "Admin");
        await using (var upgradeScope = provider.CreateAsyncScope())
        {
            var accountsService = upgradeScope.ServiceProvider.GetRequiredService<IAccountsAndWalletService>();
            var upgraded = await accountsService.UpgradeVerificationAsync(
                new UpgradeVerificationRequest(customer.UserId, adminId, "KYC verified for higher limits."),
                cancellation.Token);
            Assert.Equal(VerificationLevel.Verified, upgraded.VerificationLevel);
        }

        // 6. Verified payment (1,000.00 + 2.00 fee = 1,002.00; daily total 1,250.00 <= 2,000.00) -> Completed.
        actor.Authenticate(customer.UserId, "Customer");
        var validVerified = await PayAsync(1_000.00m, "limit-valid-verified");
        Assert.Equal(PaymentStates.Completed, validVerified.Payment.State);

        // 7. Dynamically tighten Verified DailyLimit without redeployment (to 1,300.00) and verify immediate enforcement.
        actor.Authenticate(adminId, "Admin");
        await using (var tightenScope = provider.CreateAsyncScope())
        {
            var accountsService = tightenScope.ServiceProvider.GetRequiredService<IAccountsAndWalletService>();
            await accountsService.UpdatePaymentLimitRuleAsync(
                new UpdatePaymentLimitRuleRequest(VerificationLevel.Verified, adminId, 25.00m, 1_500.00m, 1_300.00m, "Tighten Verified daily limit dynamically."),
                cancellation.Token);
        }

        actor.Authenticate(customer.UserId, "Customer");
        var aboveUpdatedDaily = await PayAsync(100.00m, "limit-above-updated-daily");
        Assert.Equal(PaymentStates.Rejected, aboveUpdatedDaily.Payment.State);

        // Verify persisted states, rejection reasons, zero holds/ledgers on rejections, and final balance.
        await using var verify = database.CreateContext();
        var rejectedIds = new[]
        {
            belowMin.Payment.PaymentId,
            aboveMax.Payment.PaymentId,
            aboveBasicDaily.Payment.PaymentId,
            aboveUpdatedDaily.Payment.PaymentId
        };

        Assert.Equal(0, await verify.FundsHolds.AsNoTracking()
            .CountAsync(item => rejectedIds.Contains(item.PaymentId), cancellation.Token));
        Assert.Equal(0, await verify.LedgerEntries.AsNoTracking()
            .CountAsync(item => item.PaymentId != null && rejectedIds.Contains(item.PaymentId.Value), cancellation.Token));

        var persistedBelowMin = await verify.Payments.AsNoTracking()
            .SingleAsync(item => item.Id == belowMin.Payment.PaymentId, cancellation.Token);
        var persistedAboveMax = await verify.Payments.AsNoTracking()
            .SingleAsync(item => item.Id == aboveMax.Payment.PaymentId, cancellation.Token);
        var persistedAboveBasicDaily = await verify.Payments.AsNoTracking()
            .SingleAsync(item => item.Id == aboveBasicDaily.Payment.PaymentId, cancellation.Token);
        var persistedAboveUpdatedDaily = await verify.Payments.AsNoTracking()
            .SingleAsync(item => item.Id == aboveUpdatedDaily.Payment.PaymentId, cancellation.Token);

        Assert.StartsWith("LIMIT_EXCEEDED:", persistedBelowMin.RejectionReason ?? string.Empty, StringComparison.Ordinal);
        Assert.StartsWith("LIMIT_EXCEEDED:", persistedAboveMax.RejectionReason ?? string.Empty, StringComparison.Ordinal);
        Assert.StartsWith("daily_limit_exceeded:", persistedAboveBasicDaily.RejectionReason ?? string.Empty, StringComparison.Ordinal);
        Assert.StartsWith("daily_limit_exceeded:", persistedAboveUpdatedDaily.RejectionReason ?? string.Empty, StringComparison.Ordinal);

        var finalBalance = await CreateWalletService(verify, customer.UserId, "Customer")
            .GetWalletBalanceAsync(customer.UserId, cancellation.Token);
        var expectedSpent = (250.00m + fixedFee) + (1_000.00m + fixedFee);
        Assert.Equal(initialBalance - expectedSpent, finalBalance.AvailableBalance);
        Assert.Equal(0m, finalBalance.HeldBalance);
        Assert.Equal(2, adapter.InvocationCount);
    }

    // -------------------------------------------------------------------------
    // Task 5 — Approved refund lifecycle & concurrent double-approval protection
    // -------------------------------------------------------------------------

    [SqlServerIntegrationFact]
    public async Task Approved_refund_for_completed_payment_restores_full_total_once_under_concurrent_approvals()
    {
        using var cancellation = new CancellationTokenSource(TestTimeout);
        await using var database = await Person1SqlServerDatabase.CreateAsync(cancellation.Token);

        const decimal initialBalance = 500.00m;
        const decimal paymentAmount = 120.00m;
        const decimal fixedFee = 3.50m;
        const decimal expectedTotal = 123.50m;

        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 14, 14, 0, 0, TimeSpan.Zero));
        var approverId = await SeedUserAsync(database.Context, "Admin", cancellation.Token);
        var customer = await SeedCustomerWithBalanceAsync(database.Context, initialBalance, "+201066667777", cancellation.Token);
        var catalog = await SeedBillableServiceAsync(
            database.Context,
            DefaultAdapterKey,
            FeeRuleType.Fixed,
            fixedFee,
            0m,
            "[]",
            cancellation.Token);

        var adapter = new AlwaysSuccessBillerAdapter(DefaultAdapterKey);
        var actor = new SwitchableActorContext(customer.UserId, "Customer");
        await using var provider = BuildProductionServiceProvider(database, actor, adapter, clock);

        CreatePaymentOutcome completedOutcome;
        await using (var payScope = provider.CreateAsyncScope())
        {
            var paymentService = payScope.ServiceProvider.GetRequiredService<IPaymentProcessingService>();
            completedOutcome = await paymentService.CreatePaymentAsync(
                new CreatePaymentRequest(
                    customer.UserId,
                    catalog.ServiceId,
                    paymentAmount,
                    $"refund-src-{Guid.NewGuid():N}"),
                cancellation.Token);
        }

        Assert.Equal(PaymentStates.Completed, completedOutcome.Payment.State);
        var paymentId = completedOutcome.Payment.PaymentId;

        RefundRequestDto requestedRefund;
        await using (var requestScope = provider.CreateAsyncScope())
        {
            var accountsService = requestScope.ServiceProvider.GetRequiredService<IAccountsAndWalletService>();
            requestedRefund = await accountsService.RequestRefundAsync(
                new RefundRequestCommand(customer.UserId, paymentId, customer.UserId, "Duplicate bill payment dispute."),
                cancellation.Token);
        }

        Assert.Equal(RefundStatus.Pending, requestedRefund.Status);
        Assert.Equal(expectedTotal, requestedRefund.Amount);

        // Race two concurrent privileged ApproveRefundAsync calls on independent scopes and DbContexts.
        actor.Authenticate(approverId, "Admin");
        var gate = new AsyncStartGate(participants: 2, SynchronizationTimeout);

        Task<ApprovalAttempt> ApproveAsync() => Task.Run(async () =>
        {
            await using var scope = provider.CreateAsyncScope();
            var accountsService = scope.ServiceProvider.GetRequiredService<IAccountsAndWalletService>();
            await gate.SignalAndWaitAsync(cancellation.Token);
            try
            {
                var approved = await accountsService.ApproveRefundAsync(
                    new ApproveRefundCommand(requestedRefund.RefundRequestId, approverId, "Approved after verification."),
                    cancellation.Token);
                return new ApprovalAttempt(approved, null);
            }
            catch (Exception exception)
            {
                return new ApprovalAttempt(null, exception);
            }
        }, cancellation.Token);

        var results = await Task.WhenAll(ApproveAsync(), ApproveAsync())
            .WaitAsync(TestTimeout, cancellation.Token);

        var winner = Assert.Single(results, item => item.Result is not null);
        var loser = Assert.Single(results, item => item.Failure is not null);
        Assert.Equal(RefundStatus.Approved, winner.Result!.Status);
        Assert.Equal(expectedTotal, winner.Result.Amount);
        Assert.Equal(approverId, winner.Result.ApprovedBy);
        Assert.NotNull(winner.Result.DecidedAt);
        Assert.IsType<InvalidOperationException>(loser.Failure);

        // Verify persisted refund, ledger, wallet balance, transaction history, and audits via fresh DbContext.
        await using var verify = database.CreateContext();
        var persistedPayment = await verify.Payments.AsNoTracking()
            .SingleAsync(item => item.Id == paymentId, cancellation.Token);
        // Existing documented contract: completed payment state remains Completed after approved refund.
        Assert.Equal(PaymentStates.Completed, persistedPayment.State);

        var persistedRefund = await verify.RefundRequests.AsNoTracking()
            .SingleAsync(item => item.Id == requestedRefund.RefundRequestId, cancellation.Token);
        Assert.Equal("APPROVED", persistedRefund.Status);
        Assert.Equal(approverId, persistedRefund.ApprovedBy);

        var walletService = CreateWalletService(verify, customer.UserId, "Customer");
        var finalBalance = await walletService.GetWalletBalanceAsync(customer.UserId, cancellation.Token);
        Assert.Equal(initialBalance, finalBalance.AvailableBalance);
        Assert.Equal(0m, finalBalance.HeldBalance);

        var history = await walletService.GetTransactionHistoryAsync(customer.UserId, cancellation.Token);
        Assert.Equal(4, history.Count);
        Assert.Single(history, item => item.Type == LedgerEntryType.Credit && item.Amount == initialBalance);
        Assert.Single(history, item => item.Type == LedgerEntryType.Hold && item.Amount == expectedTotal && item.PaymentId == paymentId);
        Assert.Single(history, item => item.Type == LedgerEntryType.Capture && item.Amount == expectedTotal && item.PaymentId == paymentId);
        Assert.Single(history, item => item.Type == LedgerEntryType.Refund && item.Amount == expectedTotal && item.PaymentId == paymentId);

        var refundAudits = await verify.AuditLogEntries.AsNoTracking()
            .Where(item => item.EntityType == "RefundRequest" && item.EntityId == requestedRefund.RefundRequestId)
            .ToListAsync(cancellation.Token);
        Assert.Equal(2, refundAudits.Count);
        Assert.Single(refundAudits, item => item.Action == "RefundRequested" && item.ActorUserId == customer.UserId);
        Assert.Single(refundAudits, item => item.Action == "RefundApproved" && item.ActorUserId == approverId);
    }

    // -------------------------------------------------------------------------
    // Task 6 — Direct biller refusal on SQL Server (PR #29 transaction path)
    // -------------------------------------------------------------------------

    [SqlServerIntegrationFact]
    public async Task Direct_biller_refusal_releases_hold_restores_balance_and_records_audits_on_sql_server()
    {
        using var cancellation = new CancellationTokenSource(TestTimeout);
        await using var database = await Person1SqlServerDatabase.CreateAsync(cancellation.Token);

        const decimal initialBalance = 200.00m;
        const decimal paymentAmount = 96.00m;
        const decimal fixedFee = 4.00m;
        const decimal expectedTotal = 100.00m;

        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 14, 15, 0, 0, TimeSpan.Zero));
        var customer = await SeedCustomerWithBalanceAsync(database.Context, initialBalance, "+201077778888", cancellation.Token);
        var agent = await SeedAgentWithWalletAsync(database.Context, cancellation.Token);
        var catalog = await SeedBillableServiceAsync(
            database.Context,
            DefaultAdapterKey,
            FeeRuleType.Fixed,
            fixedFee,
            0m,
            "[]",
            cancellation.Token);

        var adapter = new SequencedBillerAdapter(
            DefaultAdapterKey,
            BillerDispatchResult.Failed("AMT-409", "Biller refused the direct payment amount."));

        var actor = new SwitchableActorContext(customer.UserId, "Customer");
        await using var provider = BuildProductionServiceProvider(database, actor, adapter, clock);

        CreatePaymentOutcome outcome;
        await using (var scope = provider.CreateAsyncScope())
        {
            var paymentService = scope.ServiceProvider.GetRequiredService<IPaymentProcessingService>();
            outcome = await paymentService.CreatePaymentAsync(
                new CreatePaymentRequest(
                    customer.UserId,
                    catalog.ServiceId,
                    paymentAmount,
                    $"direct-refusal-{Guid.NewGuid():N}",
                    agent.UserId),
                cancellation.Token);
        }

        Assert.False(outcome.IsReplay);
        Assert.Equal(PaymentStates.Refunded, outcome.Payment.State);
        Assert.Equal(fixedFee, outcome.Payment.Fee);
        Assert.Equal(expectedTotal, outcome.Payment.Total);
        Assert.Equal(1, adapter.InvocationCount);

        await using var verify = database.CreateContext();
        var payment = await verify.Payments.AsNoTracking()
            .SingleAsync(item => item.Id == outcome.Payment.PaymentId, cancellation.Token);
        Assert.Equal(PaymentStates.Refunded, payment.State);
        Assert.Equal(0m, payment.CommissionAmount);
        Assert.Contains("Biller refused the direct payment amount.", payment.RejectionReason ?? string.Empty, StringComparison.Ordinal);

        var historyEvents = await verify.PaymentHistoryEvents.AsNoTracking()
            .Where(item => item.PaymentId == payment.Id)
            .ToListAsync(cancellation.Token);
        var orderedLifecycle = WalkPersistedTransitionChain(historyEvents);
        Assert.Equal(
            [PaymentStates.Initiated, PaymentStates.FundsHeld, PaymentStates.SentToBiller, PaymentStates.Failed, PaymentStates.Refunded],
            orderedLifecycle);
        var failedHistory = Assert.Single(historyEvents, item => item.ToState == PaymentStates.Failed);
        Assert.Equal(PaymentStates.SentToBiller, failedHistory.FromState);
        Assert.Equal("AMT-409", failedHistory.ErrorCode);

        var hold = await verify.FundsHolds.AsNoTracking()
            .SingleAsync(item => item.PaymentId == payment.Id, cancellation.Token);
        Assert.Equal("RELEASED", hold.Status);
        Assert.Equal(expectedTotal, hold.Amount);

        var walletService = CreateWalletService(verify, customer.UserId, "Customer");
        var balance = await walletService.GetWalletBalanceAsync(customer.UserId, cancellation.Token);
        Assert.Equal(initialBalance, balance.AvailableBalance);
        Assert.Equal(0m, balance.HeldBalance);

        var history = await walletService.GetTransactionHistoryAsync(customer.UserId, cancellation.Token);
        Assert.Equal(3, history.Count);
        Assert.Single(history, item => item.Type == LedgerEntryType.Credit && item.Amount == initialBalance);
        Assert.Single(history, item => item.Type == LedgerEntryType.Hold && item.Amount == expectedTotal && item.PaymentId == payment.Id);
        Assert.Single(history, item => item.Type == LedgerEntryType.Release && item.Amount == expectedTotal && item.PaymentId == payment.Id);
        Assert.DoesNotContain(history, item => item.Type == LedgerEntryType.Capture);

        Assert.Equal(0, await verify.AgentCommissions.AsNoTracking()
            .CountAsync(item => item.PaymentId == payment.Id, cancellation.Token));
        Assert.Equal(0, await verify.LedgerEntries.AsNoTracking()
            .CountAsync(item => item.WalletId == agent.WalletId, cancellation.Token));

        var holdAudits = await verify.AuditLogEntries.AsNoTracking()
            .Where(item => item.EntityType == "FundsHold" && item.EntityId == hold.Id)
            .ToListAsync(cancellation.Token);
        Assert.Equal(2, holdAudits.Count);
        Assert.Single(holdAudits, item => item.Action == "FundsHeld" && item.ActorType == "SYSTEM");
        Assert.Single(holdAudits, item => item.Action == "FundsReleased" && item.ActorType == "SYSTEM");

        // Exercise the real PaymentNotificationObserver (Observer pattern) before verifying notifications.
        await using (var observerScope = provider.CreateAsyncScope())
        {
            var observer = observerScope.ServiceProvider.GetRequiredService<PaymentNotificationObserver>();
            await observer.ProcessPendingEventsAsync(cancellation.Token);
            // Second pass verifies observer idempotency (no duplicate notifications for the same history event).
            await observer.ProcessPendingEventsAsync(cancellation.Token);
        }

        var notifications = await verify.Notifications.AsNoTracking()
            .Where(item => item.PaymentId == payment.Id)
            .ToListAsync(cancellation.Token);
        Assert.Equal(2, notifications.Count);

        var smsNotification = Assert.Single(notifications, item => item.Channel == "SMS");
        Assert.Equal("+201077778888", smsNotification.Recipient);
        Assert.Equal("PaymentFailedWithReason", smsNotification.TemplateKey);
        Assert.Equal(failedHistory.Id, smsNotification.PaymentHistoryEventId);
        Assert.Equal("PENDING", smsNotification.Status);
        Assert.Contains("Biller refused the direct payment amount.", smsNotification.Message, StringComparison.Ordinal);

        var pushNotification = Assert.Single(notifications, item => item.Channel == "PUSH");
        Assert.Equal(customer.UserId.ToString("D"), pushNotification.Recipient);
        Assert.Equal("PaymentFailedWithReason", pushNotification.TemplateKey);
        Assert.Equal(failedHistory.Id, pushNotification.PaymentHistoryEventId);
        Assert.Equal("PENDING", pushNotification.Status);
    }

    // -------------------------------------------------------------------------
    // Task 7 — Customer mobile number SQL Server persistence & authorization
    // -------------------------------------------------------------------------

    [SqlServerIntegrationFact]
    public async Task Customer_mobile_number_registration_update_validation_and_authorization_persist_on_sql_server()
    {
        using var cancellation = new CancellationTokenSource(TestTimeout);
        await using var database = await Person1SqlServerDatabase.CreateAsync(cancellation.Token);

        var adminId = await SeedUserAsync(database.Context, "Admin", cancellation.Token);

        // 1. Invalid E.164 registration is rejected without persisting any customer.
        await using (var invalidRegContext = database.CreateContext())
        {
            var service = new AccountsAndWalletService(
                new EfAccountsAndWalletRepository(invalidRegContext),
                new SwitchableActorContext(null, null));
            await Assert.ThrowsAsync<ArgumentException>(() =>
                service.RegisterCustomerAsync(
                    new RegisterCustomerRequest("Invalid Mobile Customer", "Password123!", "EGP", Guid.NewGuid(), "01099887766"),
                    cancellation.Token));
        }

        // 2. Valid E.164 registration persists Customer.MobileNumber on SQL Server.
        CustomerRegistrationDto registered;
        await using (var regContext = database.CreateContext())
        {
            var service = new AccountsAndWalletService(
                new EfAccountsAndWalletRepository(regContext),
                new SwitchableActorContext(null, null));
            registered = await service.RegisterCustomerAsync(
                new RegisterCustomerRequest("Valid Mobile Customer", "Password123!", "EGP", Guid.NewGuid(), "+201099887766"),
                cancellation.Token);
        }

        await using (var verifyReg = database.CreateContext())
        {
            var persisted = await verifyReg.Customers.AsNoTracking()
                .SingleAsync(item => item.UserId == registered.CustomerId, cancellation.Token);
            Assert.Equal("+201099887766", persisted.MobileNumber);
        }

        // 3. Authenticated customer updates their own mobile number; persisted & audited.
        await using (var updateContext = database.CreateContext())
        {
            var service = CreateWalletService(updateContext, registered.CustomerId, "Customer");
            await service.UpdateCustomerMobileNumberAsync(
                new UpdateCustomerMobileNumberRequest(registered.CustomerId, "+201122334455"),
                cancellation.Token);
        }

        // 4. Unauthorized actors (another customer and Admin) cannot update this customer's mobile number.
        var otherCustomer = await SeedCustomerWithBalanceAsync(database.Context, 0m, "+201088889999", cancellation.Token);
        await using (var otherContext = database.CreateContext())
        {
            var otherService = CreateWalletService(otherContext, otherCustomer.UserId, "Customer");
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                otherService.UpdateCustomerMobileNumberAsync(
                    new UpdateCustomerMobileNumberRequest(registered.CustomerId, "+201555556666"),
                    cancellation.Token));
        }

        await using (var adminContext = database.CreateContext())
        {
            var adminService = CreateWalletService(adminContext, adminId, "Admin");
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                adminService.UpdateCustomerMobileNumberAsync(
                    new UpdateCustomerMobileNumberRequest(registered.CustomerId, "+201555557777"),
                    cancellation.Token));
        }

        // 5. Verify final persisted value, audit record, and unchanged GetCustomerAsync read contract.
        await using var verifyFinal = database.CreateContext();
        var finalCustomer = await verifyFinal.Customers.AsNoTracking()
            .SingleAsync(item => item.UserId == registered.CustomerId, cancellation.Token);
        Assert.Equal("+201122334455", finalCustomer.MobileNumber);

        var audit = await verifyFinal.AuditLogEntries.AsNoTracking()
            .SingleAsync(
                item => item.EntityType == "Customer" &&
                        item.EntityId == registered.CustomerId &&
                        item.Action == "CustomerMobileNumberUpdated",
                cancellation.Token);
        Assert.Equal(registered.CustomerId, audit.ActorUserId);
        Assert.Equal("USER", audit.ActorType);

        var profile = await CreateWalletService(verifyFinal, registered.CustomerId, "Customer")
            .GetCustomerAsync(registered.CustomerId, cancellation.Token);
        Assert.NotNull(profile);
        Assert.Equal(registered.CustomerId, profile!.CustomerId);
        Assert.Equal("Valid Mobile Customer", profile.Name);
        Assert.Equal(VerificationLevel.Basic, profile.VerificationLevel);
    }

    // -------------------------------------------------------------------------
    // Shared real-SQL fixture helpers
    // -------------------------------------------------------------------------

    private static ServiceProvider BuildProductionServiceProvider(
        Person1SqlServerDatabase database,
        IAccountsAndWalletActorContext innerActorContext,
        IPaymentBillerAdapter billerAdapter,
        TimeProvider timeProvider,
        decimal agentCommissionRatePercent = 40m)
    {
        var services = new ServiceCollection();

        services.AddScoped(_ =>
        {
            var context = database.CreateContext();
            context.Database.SetCommandTimeout(TestTimeout);
            return context;
        });

        // Accounts and Wallet (Person 1)
        services.AddScoped<IAccountsAndWalletRepository, EfAccountsAndWalletRepository>();
        services.AddScoped<IAccountsAndWalletService, AccountsAndWalletService>();
        services.AddScoped(_ => new PaymentActorContext(innerActorContext));
        services.AddScoped<IAccountsAndWalletActorContext>(provider =>
            provider.GetRequiredService<PaymentActorContext>());
        services.AddScoped<IPaymentActorScopeFactory>(provider =>
            provider.GetRequiredService<PaymentActorContext>());

        // Fees and Commissions (Person 1)
        services.Configure<FeesAndCommissionsOptions>(options =>
            options.AgentCommissionRatePercent = agentCommissionRatePercent);
        services.AddScoped<IFeesAndCommissionsRepository, EfFeesAndCommissionsRepository>();
        services.AddScoped<IFeesAndCommissionsService, FeesAndCommissionsService>();
        services.AddScoped<IFeeCalculationStrategy, FixedFeeStrategy>();
        services.AddScoped<IFeeCalculationStrategy, PercentageFeeStrategy>();
        services.AddScoped<IFeeCalculationStrategy, TieredFeeStrategy>();
        services.AddScoped<IFeeCalculationStrategy, PromotionalFeeStrategy>();

        // Fraud Check Chain (Person 3)
        services.AddScoped<IFraudCheck, BlockedAccountFraudCheck>();
        services.AddScoped<IFraudCheck, DailyLimitFraudCheck>();
        services.AddScoped<IFraudCheck, VelocityFraudCheck>();
        services.AddScoped<IFraudCheckChain, FraudCheckChain>();

        // Notifications (Person 4) - real service & observer without external RabbitMQ broker
        services.AddSingleton<INotificationQueue, NoOpNotificationQueue>();
        services.AddScoped<INotificationService, NotificationService>();
        services.AddScoped<PaymentNotificationObserver>();

        // Payment Processing Pipeline & Callback Handoff (Person 2/3)
        services.AddLogging();
        services.Configure<PaymentsOptions>(_ => { });
        services.AddSingleton(billerAdapter);
        services.AddScoped<IBillerAdapterRegistry, BillerAdapterRegistry>();
        services.AddScoped<IPaymentSystemActorProvider, PaymentSystemActorProvider>();
        services.AddScoped<ICustomerInputValidator, CustomerInputValidator>();
        services.AddScoped<PaymentExecutionPipeline>();
        services.AddScoped<IPaymentExecutionPipeline>(provider =>
            provider.GetRequiredService<PaymentExecutionPipeline>());
        services.AddScoped<IPaymentRetryExecutor>(provider =>
            provider.GetRequiredService<PaymentExecutionPipeline>());
        services.AddScoped<IPaymentProcessingService, PaymentProcessingService>();
        services.AddScoped<ITopUpNetCallbackHandoff, TopUpNetCallbackHandoff>();

        services.AddSingleton(timeProvider);

        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        });
    }

    private static AccountsAndWalletService CreateWalletService(
        PayLinkDbContext context,
        Guid actorUserId,
        string role) =>
        new(new EfAccountsAndWalletRepository(context), new SwitchableActorContext(actorUserId, role));

    private static async Task<Guid> SeedUserAsync(
        PayLinkDbContext context,
        string role,
        CancellationToken cancellationToken)
    {
        var userId = Guid.NewGuid();
        context.Users.Add(new User
        {
            Id = userId,
            Name = $"Financial test {role} {userId:N}",
            Role = role,
            PasswordHash = "test-hash",
            CreatedAt = DateTime.UtcNow
        });
        await context.SaveChangesAsync(cancellationToken);
        return userId;
    }

    private static async Task<CustomerWalletFixture> SeedCustomerWithBalanceAsync(
        PayLinkDbContext context,
        decimal initialBalance,
        string mobileNumber,
        CancellationToken cancellationToken)
    {
        var userId = Guid.NewGuid();
        var accountId = Guid.NewGuid();
        var walletId = Guid.NewGuid();
        var now = DateTime.UtcNow;

        context.Users.Add(new User
        {
            Id = userId,
            Name = $"Financial test customer {userId:N}",
            Role = "Customer",
            PasswordHash = "test-hash",
            CreatedAt = now
        });
        context.Customers.Add(new Customer
        {
            UserId = userId,
            VerificationLevel = "Basic",
            MobileNumber = mobileNumber,
            RegisteredAt = now
        });
        context.Accounts.Add(new Account
        {
            Id = accountId,
            CustomerId = userId,
            Status = "ACTIVE"
        });
        context.Wallets.Add(new Wallet
        {
            Id = walletId,
            OwnerUserId = userId,
            OwnerType = "CUSTOMER",
            Currency = "EGP"
        });
        if (initialBalance > 0m)
        {
            context.LedgerEntries.Add(new LedgerEntry
            {
                Id = Guid.NewGuid(),
                WalletId = walletId,
                Type = "CREDIT",
                Amount = initialBalance,
                Currency = "EGP",
                Reason = "Initial wallet funding for financial integration test.",
                CreatedAt = now
            });
        }

        await context.SaveChangesAsync(cancellationToken);
        return new CustomerWalletFixture(userId, accountId, walletId);
    }

    private static async Task<AgentWalletFixture> SeedAgentWithWalletAsync(
        PayLinkDbContext context,
        CancellationToken cancellationToken)
    {
        var agentId = Guid.NewGuid();
        var walletId = Guid.NewGuid();
        var now = DateTime.UtcNow;

        context.Users.Add(new User
        {
            Id = agentId,
            Name = $"Financial test agent {agentId:N}",
            Role = "Agent",
            PasswordHash = "test-hash",
            CreatedAt = now
        });
        context.Agents.Add(new Agent
        {
            UserId = agentId,
            ShopName = $"Financial test shop {agentId:N}"
        });
        context.Wallets.Add(new Wallet
        {
            Id = walletId,
            OwnerUserId = agentId,
            OwnerType = "AGENT",
            Currency = "EGP"
        });
        await context.SaveChangesAsync(cancellationToken);
        return new AgentWalletFixture(agentId, walletId);
    }

    private static async Task<CatalogServiceFixture> SeedBillableServiceAsync(
        PayLinkDbContext context,
        string adapterKey,
        FeeRuleType feeType,
        decimal value,
        decimal minFee,
        string tiers,
        CancellationToken cancellationToken,
        decimal minAmount = 1m,
        decimal maxAmount = 10_000m)
    {
        var billerId = Guid.NewGuid();
        var serviceId = Guid.NewGuid();

        context.Billers.Add(new Biller
        {
            Id = billerId,
            Code = $"FIN-{billerId:N}",
            Name = $"Financial integration biller {billerId:N}",
            ServiceType = "Utility",
            Protocol = "REST",
            Status = "ACTIVE",
            AdapterKey = adapterKey
        });
        context.BillerServices.Add(new BillerService
        {
            Id = serviceId,
            BillerId = billerId,
            Name = $"Financial integration service {serviceId:N}",
            MinAmount = minAmount,
            MaxAmount = maxAmount,
            Status = "ACTIVE"
        });
        context.FeeRules.Add(new FeeRule
        {
            Id = Guid.NewGuid(),
            ServiceId = serviceId,
            Type = feeType.ToString(),
            Value = value,
            MinFee = minFee,
            Tiers = tiers
        });

        await context.SaveChangesAsync(cancellationToken);
        return new CatalogServiceFixture(billerId, serviceId);
    }

    private static IReadOnlyList<string> WalkPersistedTransitionChain(
        IReadOnlyCollection<PaymentHistoryEvent> events)
    {
        var orderedStates = new List<string>(events.Count);
        var visitedIds = new HashSet<Guid>();
        var currentState = string.Empty;
        DateTime? previousAt = null;

        for (var step = 0; step < events.Count; step++)
        {
            var nextEvent = Assert.Single(
                events,
                item => string.Equals(item.FromState, currentState, StringComparison.Ordinal));
            Assert.True(visitedIds.Add(nextEvent.Id), "Persisted payment history contains a cycle or duplicate transition.");
            if (previousAt is { } prior)
            {
                Assert.True(
                    nextEvent.At >= prior,
                    $"Persisted payment history timestamp moved backwards between '{currentState}' ({prior:O}) and '{nextEvent.ToState}' ({nextEvent.At:O}).");
            }

            orderedStates.Add(nextEvent.ToState);
            currentState = nextEvent.ToState;
            previousAt = nextEvent.At;
        }

        Assert.Equal(events.Count, visitedIds.Count);
        return orderedStates;
    }

    private static NormalizedBillerCallback CreateTopUpNetCallback(
        string eventId,
        string clientReference,
        NormalizedBillerCallbackOutcome outcome,
        DateTimeOffset occurredAt) =>
        new(
            eventId,
            clientReference,
            $"provider-{eventId}",
            outcome,
            outcome == NormalizedBillerCallbackOutcome.Failed ? "TOPUPNET_FAILED" : null,
            outcome == NormalizedBillerCallbackOutcome.Failed ? "TopUpNet reported top-up failure." : "TopUpNet confirmed top-up.",
            occurredAt);

    private sealed record CustomerWalletFixture(Guid UserId, Guid AccountId, Guid WalletId);

    private sealed record AgentWalletFixture(Guid UserId, Guid WalletId);

    private sealed record CatalogServiceFixture(Guid BillerId, Guid ServiceId);

    private sealed record ApprovalAttempt(RefundRequestDto? Result, Exception? Failure);

    private sealed class SwitchableActorContext(Guid? userId, string? role) : IAccountsAndWalletActorContext
    {
        private Guid? _userId = userId;
        private string? _role = role;

        public bool IsAuthenticated => _userId.HasValue && _userId.Value != Guid.Empty && !string.IsNullOrWhiteSpace(_role);

        public Guid? UserId => _userId;

        public string? Role => _role;

        public void Authenticate(Guid userId, string role)
        {
            _userId = userId;
            _role = role;
        }
    }

    private sealed class MutableTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        private DateTimeOffset _utcNow = utcNow;

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
    }

    private sealed class SequencedBillerAdapter(
        string adapterKey,
        BillerDispatchResult sendResult,
        params BillerDispatchResult[] queryResults) : IPaymentBillerAdapter
    {
        private readonly ConcurrentQueue<BillerDispatchResult> _queryResults = new(queryResults);
        private int _sendCount;
        private int _queryCount;

        public int SendCount => Volatile.Read(ref _sendCount);
        public int QueryCount => Volatile.Read(ref _queryCount);
        public int InvocationCount => SendCount + QueryCount;

        public bool CanHandle(string candidateKey) =>
            string.Equals(candidateKey, adapterKey, StringComparison.OrdinalIgnoreCase);

        public Task<BillerDispatchResult> SendAsync(
            BillerDispatchRequest request,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            cancellationToken.ThrowIfCancellationRequested();
            Interlocked.Increment(ref _sendCount);
            return Task.FromResult(sendResult);
        }

        public Task<BillerDispatchResult> QueryStatusAsync(
            BillerDispatchRequest request,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            cancellationToken.ThrowIfCancellationRequested();
            Interlocked.Increment(ref _queryCount);

            return Task.FromResult(_queryResults.TryDequeue(out var result)
                ? result
                : BillerDispatchResult.Unknown(
                    "STATUS_QUERY_NOT_CONFIGURED",
                    "No status-query result was scripted."));
        }
    }

    private sealed class AlwaysSuccessBillerAdapter(string adapterKey) : IPaymentBillerAdapter
    {
        private int _invocationCount;

        public int InvocationCount => Volatile.Read(ref _invocationCount);

        public bool CanHandle(string candidateKey) =>
            string.Equals(candidateKey, adapterKey, StringComparison.OrdinalIgnoreCase);

        public Task<BillerDispatchResult> SendAsync(
            BillerDispatchRequest request,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            cancellationToken.ThrowIfCancellationRequested();
            Interlocked.Increment(ref _invocationCount);
            return Task.FromResult(BillerDispatchResult.Succeeded(
                $"PROV-{request.Reference}",
                "Deterministic biller confirmed the payment."));
        }

        public Task<BillerDispatchResult> QueryStatusAsync(
            BillerDispatchRequest request,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(BillerDispatchResult.Succeeded(
                $"PROV-{request.Reference}",
                "Deterministic biller confirmed the payment."));
        }
    }

    private sealed class NoOpNotificationQueue : INotificationQueue
    {
        public Task PublishAsync(Guid notificationId, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task ConsumeAsync(Func<Guid, Task> handler, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class AsyncStartGate(int participants, TimeSpan timeout)
    {
        private readonly TaskCompletionSource<bool> _allReady =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _arrivals;

        public async Task SignalAndWaitAsync(CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _arrivals) == participants)
            {
                _allReady.TrySetResult(true);
            }

            await _allReady.Task.WaitAsync(timeout, cancellationToken);
        }
    }
}

internal sealed class SqlServerIntegrationTheoryAttribute : TheoryAttribute
{
    public SqlServerIntegrationTheoryAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(
                Person1SqlServerDatabase.ConnectionStringEnvironmentVariable)))
        {
            Skip =
                $"Set {Person1SqlServerDatabase.ConnectionStringEnvironmentVariable} to run SQL Server integration tests; the connection value is never logged.";
        }
    }
}
