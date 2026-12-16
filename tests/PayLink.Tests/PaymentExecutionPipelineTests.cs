using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PayLink.Api.Data;
using PayLink.Api.Modules.AccountsAndWallet.Application.DTOs;
using PayLink.Api.Modules.AccountsAndWallet.Application.Interfaces;
using PayLink.Api.Modules.AccountsAndWallet.Application.Services;
using PayLink.Api.Modules.AccountsAndWallet.Infrastructure.Persistence;
using PayLink.Api.Modules.BillerCatalog.Application.Validators;
using PayLink.Api.Modules.BillerIntegration.Application.DTOs;
using PayLink.Api.Modules.BillerIntegration.Application.Interfaces;
using PayLink.Api.Modules.BillerIntegration.Infrastructure.Adapters;
using PayLink.Api.Modules.BillerIntegration.Infrastructure.Callbacks;
using PayLink.Api.Modules.FeesAndCommissions.Application.Configuration;
using PayLink.Api.Modules.FeesAndCommissions.Application.Services;
using PayLink.Api.Modules.FeesAndCommissions.Domain;
using PayLink.Api.Modules.FeesAndCommissions.Infrastructure.Persistence;
using PayLink.Api.Modules.Payments.Application.Configuration;
using PayLink.Api.Modules.Payments.Application.DTOs;
using PayLink.Api.Modules.Payments.Application.Interfaces;
using PayLink.Api.Modules.Payments.Application.Services;
using PayLink.Api.Modules.Payments.Infrastructure.Billers;
using PayLink.Api.Modules.Payments.Infrastructure.Security;
using PayLink.Api.Modules.Notifications.Application.Interfaces;
using PayLink.Api.Modules.Notifications.Application.Services;
using PayLink.Api.Modules.Notifications.Domain;

namespace PayLink.Tests;

/// <summary>
/// End-to-end coverage for the production payment execution pipeline: the
/// interaction between idempotent payment creation, Fees and Commissions, the
/// wallet hold/capture/release contract, the state pattern and biller dispatch.
/// </summary>
public sealed class PaymentExecutionPipelineTests : IDisposable
{
    private const decimal CustomerCredit = 1000m;

    private readonly string _databaseName = $"Payments-Pipeline-{Guid.NewGuid():N}";
    private readonly DbContextOptions<PayLinkDbContext> _options;
    private readonly Guid _billerId = Guid.NewGuid();
    private readonly Guid _serviceId = Guid.NewGuid();
    private readonly CustomerFixture _customer;
    private readonly TestAccountsAndWalletActorContext _actorContext = new();
    private readonly PaymentActorContext _paymentActorContext;
    private readonly ServiceProvider _scopeProvider;

    public PaymentExecutionPipelineTests()
    {
        _options = new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseInMemoryDatabase(_databaseName)
            .ConfigureWarnings(warnings =>
                warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        _scopeProvider = new ServiceCollection()
            .AddScoped<PayLinkDbContext>(_ => new PayLinkDbContext(_options))
            .BuildServiceProvider();

        using var db = NewContext();
        _customer = AccountsAndWalletTestData
            .CreateCustomerAsync(db)
            .GetAwaiter()
            .GetResult();
        AccountsAndWalletTestData
            .AddCreditAsync(db, _customer.WalletId, CustomerCredit)
            .GetAwaiter()
            .GetResult();
        SeedCatalog(db);
        SeedFeeRule(db, 5m);

        _actorContext.Authenticate(_customer.UserId, "Customer");
        _paymentActorContext = new PaymentActorContext(_actorContext);
    }

    public void Dispose()
    {
        _scopeProvider.Dispose();
        using var db = NewContext();
        db.Database.EnsureDeleted();
    }

    [Fact]
    public async Task Successful_payment_completes_captures_and_records_history()
    {
        await using var db = NewContext();
        var outcome = await ProcessAsync(db, new SimulatedBillerAdapter(), 100m, "success-key");

        Assert.False(outcome.IsReplay);
        Assert.Equal("Completed", outcome.Payment.State);
        Assert.Equal(5m, outcome.Payment.Fee);
        Assert.Equal(105m, outcome.Payment.Total);

        await using var verify = NewContext();
        var payment = await verify.Payments
            .AsNoTracking()
            .SingleAsync(item => item.Id == outcome.Payment.PaymentId);
        Assert.Equal("Completed", payment.State);
        Assert.Equal(5m, payment.Fee);
        Assert.Equal(105m, payment.Total);

        var hold = await verify.FundsHolds
            .AsNoTracking()
            .SingleAsync(item => item.PaymentId == payment.Id);
        Assert.Equal("CAPTURED", hold.Status);
        Assert.Equal(105m, hold.Amount);

        var entries = await verify.LedgerEntries
            .AsNoTracking()
            .Where(item => item.PaymentId == payment.Id)
            .ToListAsync();
        Assert.Equal(105m, Assert.Single(entries, item => item.Type == "HOLD").Amount);
        Assert.Equal(105m, Assert.Single(entries, item => item.Type == "CAPTURE").Amount);

        var balance = await CreateWalletService(verify).GetWalletBalanceAsync(_customer.UserId);
        Assert.Equal(895m, balance.AvailableBalance);
        Assert.Equal(0m, balance.HeldBalance);

        var history = await verify.PaymentHistoryEvents
            .AsNoTracking()
            .Where(item => item.PaymentId == payment.Id)
            .ToListAsync();
        Assert.Contains(history, item => item.FromState == string.Empty && item.ToState == "Initiated");
        Assert.Contains(history, item => item.FromState == "Initiated" && item.ToState == "FundsHeld");
        Assert.Contains(history, item => item.FromState == "FundsHeld" && item.ToState == "SentToBiller");
        Assert.Contains(history, item => item.FromState == "SentToBiller" && item.ToState == "Completed");
        Assert.Equal(4, history.Count);

        var systemActor = await verify.Users
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.Role == "System");
        Assert.NotNull(systemActor);
    }

    [Fact]
    public async Task HardCase5_Sms_provider_outage_does_not_interrupt_payment_completion()
    {
        await using (var setup = NewContext())
        {
            var customer = await setup.Customers
                .SingleAsync(item => item.UserId == _customer.UserId);
            customer.MobileNumber = "+201000000001";
            await setup.SaveChangesAsync();
        }

        CreatePaymentOutcome outcome;
        await using (var db = NewContext())
        {
            outcome = await ProcessAsync(
                db, new SimulatedBillerAdapter(), 100m, "sms-outage-key");
        }

        Assert.Equal("Completed", outcome.Payment.State);

        await using var verify = NewContext();
        var observer = new PaymentNotificationObserver(
            verify,
            new NoOpNotificationQueue(),
            NullLogger<PaymentNotificationObserver>.Instance);
        await observer.ProcessPendingEventsAsync();

        var smsSender = new FailingSmsSender();
        var service = new NotificationService(
            verify,
            [smsSender, new RecordingPushSender()],
            logger: NullLogger<NotificationService>.Instance);
        await service.ProcessPendingAsync();

        var payment = await verify.Payments
            .AsNoTracking()
            .SingleAsync(item => item.Id == outcome.Payment.PaymentId);
        Assert.Equal("Completed", payment.State);

        var smsNotification = await verify.Notifications
            .AsNoTracking()
            .SingleAsync(item =>
                item.PaymentId == payment.Id &&
                item.Channel == NotificationChannel.SMS.ToString());
        Assert.Equal(1, smsNotification.RetryCount);
        Assert.Equal("PENDING", smsNotification.Status);
        Assert.Equal(1, smsSender.Attempts);
    }

    [Fact]
    public async Task Replaying_the_same_request_does_not_hold_or_capture_twice()
    {
        await using var db = NewContext();
        var service = CreateService(db, new SimulatedBillerAdapter());
        var request = NewRequest(100m, "replay-key");

        var first = await service.CreatePaymentAsync(request);
        var second = await service.CreatePaymentAsync(request);

        Assert.False(first.IsReplay);
        Assert.True(second.IsReplay);
        Assert.Equal(first.Payment.PaymentId, second.Payment.PaymentId);
        Assert.Equal("Completed", second.Payment.State);

        await using var verify = NewContext();
        Assert.Equal(1, await verify.Payments.CountAsync());
        Assert.Equal(1, await verify.FundsHolds.CountAsync());
        Assert.Equal(1, await verify.LedgerEntries.CountAsync(item => item.Type == "HOLD"));
        Assert.Equal(1, await verify.LedgerEntries.CountAsync(item => item.Type == "CAPTURE"));
    }

    [Fact]
    public async Task Insufficient_funds_rejects_without_creating_a_hold()
    {
        await using var db = NewContext();
        var outcome = await ProcessAsync(db, new SimulatedBillerAdapter(), 1000m, "insufficient-key");

        Assert.Equal("Rejected", outcome.Payment.State);
        Assert.Contains("INSUFFICIENT_FUNDS", outcome.Payment.State == "Rejected"
            ? (await LoadRejectionReasonAsync(outcome.Payment.PaymentId))
            : string.Empty, StringComparison.Ordinal);

        await using var verify = NewContext();
        Assert.Empty(await verify.FundsHolds.Where(item => item.PaymentId == outcome.Payment.PaymentId).ToListAsync());
        Assert.Empty(await verify.LedgerEntries
            .Where(item => item.PaymentId == outcome.Payment.PaymentId)
            .ToListAsync());
    }

    [Fact]
    public async Task Disabled_biller_is_rejected_before_the_wallet_is_touched()
    {
        await using (var setup = NewContext())
        {
            var biller = await setup.Billers.SingleAsync(item => item.Id == _billerId);
            biller.Status = "DISABLED";
            await setup.SaveChangesAsync();
        }

        await using var db = NewContext();
        var outcome = await ProcessAsync(db, new SimulatedBillerAdapter(), 100m, "disabled-biller-key");

        Assert.Equal("Rejected", outcome.Payment.State);
        Assert.Equal(0m, outcome.Payment.Fee);
        Assert.Equal(100m, outcome.Payment.Total);
        Assert.Contains("BILLER_UNAVAILABLE", await LoadRejectionReasonAsync(outcome.Payment.PaymentId), StringComparison.Ordinal);

        await using var verify = NewContext();
        Assert.Empty(await verify.FundsHolds.ToListAsync());
    }

    [Fact]
    public async Task Missing_biller_adapter_is_rejected_before_the_wallet_is_touched()
    {
        await using var db = NewContext();
        var outcome = await ProcessAsync(db, adapters: [], amount: 100m, key: "missing-adapter-key");

        Assert.Equal("Rejected", outcome.Payment.State);
        Assert.Contains("ADAPTER_NOT_CONFIGURED", await LoadRejectionReasonAsync(outcome.Payment.PaymentId), StringComparison.Ordinal);

        await using var verify = NewContext();
        Assert.Empty(await verify.FundsHolds.ToListAsync());
    }

    [Fact]
    public async Task Missing_fee_rule_is_rejected_before_the_wallet_is_touched()
    {
        await using (var setup = NewContext())
        {
            var rule = await setup.FeeRules.SingleAsync(item => item.ServiceId == _serviceId);
            setup.FeeRules.Remove(rule);
            await setup.SaveChangesAsync();
        }

        await using var db = NewContext();
        var outcome = await ProcessAsync(db, new SimulatedBillerAdapter(), 100m, "missing-fee-key");

        Assert.Equal("Rejected", outcome.Payment.State);
        Assert.Contains("FEE_REJECTED", await LoadRejectionReasonAsync(outcome.Payment.PaymentId), StringComparison.Ordinal);

        await using var verify = NewContext();
        Assert.Empty(await verify.FundsHolds.ToListAsync());
    }

    [Fact]
    public async Task Biller_refusal_fails_releases_and_refunds_the_payment()
    {
        await using var db = NewContext();
        var adapter = new DelegateBillerAdapter(
            "test",
            _ => BillerDispatchResult.Failed("BILLER_REFUSED", "The amount is above the bill."));
        var outcome = await ProcessAsync(db, adapter, 100m, "refused-key");

        Assert.Equal("Refunded", outcome.Payment.State);
        Assert.Equal(5m, outcome.Payment.Fee);
        Assert.Equal(105m, outcome.Payment.Total);
        Assert.Contains("The amount is above the bill.", await LoadRejectionReasonAsync(outcome.Payment.PaymentId), StringComparison.Ordinal);

        await using var verify = NewContext();
        var hold = await verify.FundsHolds.AsNoTracking().SingleAsync(item => item.PaymentId == outcome.Payment.PaymentId);
        Assert.Equal("RELEASED", hold.Status);

        var entries = await verify.LedgerEntries
            .AsNoTracking()
            .Where(item => item.PaymentId == outcome.Payment.PaymentId)
            .ToListAsync();
        Assert.Equal(105m, Assert.Single(entries, item => item.Type == "HOLD").Amount);
        Assert.Equal(105m, Assert.Single(entries, item => item.Type == "RELEASE").Amount);
        Assert.DoesNotContain(entries, item => item.Type == "CAPTURE");

        var balance = await CreateWalletService(verify).GetWalletBalanceAsync(_customer.UserId);
        Assert.Equal(CustomerCredit, balance.AvailableBalance);
        Assert.Equal(0m, balance.HeldBalance);

        var history = await verify.PaymentHistoryEvents
            .AsNoTracking()
            .Where(item => item.PaymentId == outcome.Payment.PaymentId)
            .ToListAsync();
        Assert.Contains(history, item => item.FromState == "SentToBiller" && item.ToState == "Failed");
        Assert.Contains(history, item => item.FromState == "Failed" && item.ToState == "Refunded");
    }

    [Fact]
    public async Task AquaCo_error_code_failure_is_released_and_records_the_failure_reason()
    {
        await SetBillerAdapterKeyAsync("aquaco");
        await using (var setup = NewContext())
        {
            var customer = await setup.Customers.SingleAsync(item => item.UserId == _customer.UserId);
            customer.MobileNumber = "+201000000001";
            await setup.SaveChangesAsync();
        }

        var providerAdapter = new FixedProviderResultAdapter(
            "aquaco",
            new BillerPaymentResultDto(
                BillerPaymentOutcome.Failed,
                null,
                "AMT-409",
                "AquaCo rejected the payment because the account amount is invalid."));
        var adapter = new PaymentBillerAdapter(new BillerAdapterFactory([providerAdapter]));

        await using var db = NewContext();
        var outcome = await ProcessAsync(db, adapter, 100m, "aquaco-rejection-key");

        Assert.Equal("Refunded", outcome.Payment.State);
        Assert.Contains(
            "AquaCo rejected the payment because the account amount is invalid.",
            await LoadRejectionReasonAsync(outcome.Payment.PaymentId),
            StringComparison.Ordinal);

        await using var verify = NewContext();
        var failedEvent = await verify.PaymentHistoryEvents
            .AsNoTracking()
            .SingleAsync(item => item.PaymentId == outcome.Payment.PaymentId &&
                                 item.FromState == "SentToBiller" &&
                                 item.ToState == "Failed");
        Assert.Equal("AMT-409", failedEvent.ErrorCode);

        var hold = await verify.FundsHolds
            .AsNoTracking()
            .SingleAsync(item => item.PaymentId == outcome.Payment.PaymentId);
        Assert.Equal("RELEASED", hold.Status);
        Assert.Equal(1, await verify.LedgerEntries.CountAsync(
            item => item.PaymentId == outcome.Payment.PaymentId && item.Type == "RELEASE"));
        Assert.Equal(0, await verify.LedgerEntries.CountAsync(
            item => item.PaymentId == outcome.Payment.PaymentId && item.Type == "CAPTURE"));
        Assert.Empty(await verify.Notifications
            .Where(item => item.PaymentId == outcome.Payment.PaymentId)
            .ToListAsync());

        var observer = new PaymentNotificationObserver(
            verify,
            new NoOpNotificationQueue(),
            NullLogger<PaymentNotificationObserver>.Instance);
        await observer.ProcessPendingEventsAsync();

        var notification = await verify.Notifications.AsNoTracking()
            .SingleAsync(item => item.PaymentId == outcome.Payment.PaymentId &&
                                 item.Channel == "SMS");
        Assert.Equal("SMS", notification.Channel);
        Assert.Equal("+201000000001", notification.Recipient);
        Assert.Contains(
            "AquaCo rejected the payment because the account amount is invalid",
            notification.Message,
            StringComparison.Ordinal);

        var smsSender = new RecordingSmsSender();
        await new NotificationService(verify, [smsSender]).ProcessPendingAsync();
        var sent = Assert.Single(smsSender.Messages);
        Assert.Equal(notification.Recipient, sent.Recipient);
        Assert.Contains(
            "AquaCo rejected the payment because the account amount is invalid",
            sent.Message,
            StringComparison.Ordinal);

        var delivered = await verify.Notifications.AsNoTracking()
            .SingleAsync(item => item.PaymentId == outcome.Payment.PaymentId &&
                                 item.Channel == "SMS");
        Assert.Equal("DELIVERED", delivered.Status);
    }

    [Fact]
    public async Task Unknown_biller_outcome_keeps_the_hold_and_schedules_the_first_retry()
    {
        await using var db = NewContext();
        var adapter = new DelegateBillerAdapter(
            "test",
            _ => BillerDispatchResult.Unknown("BILLER_TIMEOUT", "No reply from the biller."));
        var outcome = await ProcessAsync(db, adapter, 100m, "unknown-key");

        Assert.Equal("Unknown", outcome.Payment.State);

        await using var verify = NewContext();
        var payment = await verify.Payments.AsNoTracking().SingleAsync(item => item.Id == outcome.Payment.PaymentId);
        Assert.False(payment.AwaitingReconciliation);
        var retry = await verify.RetryAttempts
            .AsNoTracking()
            .SingleAsync(item => item.PaymentId == payment.Id);
        Assert.Equal(1, retry.AttemptNo);
        Assert.Null(retry.ExecutedAt);
        Assert.InRange(
            retry.ScheduledAt,
            payment.UpdatedAt.AddMinutes(1).AddSeconds(-1),
            payment.UpdatedAt.AddMinutes(1).AddSeconds(1));

        var hold = await verify.FundsHolds.AsNoTracking().SingleAsync(item => item.PaymentId == payment.Id);
        Assert.Equal("ACTIVE", hold.Status);

        var entries = await verify.LedgerEntries
            .AsNoTracking()
            .Where(item => item.PaymentId == payment.Id)
            .ToListAsync();
        Assert.Single(entries, item => item.Type == "HOLD");
        Assert.DoesNotContain(entries, item => item.Type is "CAPTURE" or "RELEASE");

        var balance = await CreateWalletService(verify).GetWalletBalanceAsync(_customer.UserId);
        Assert.Equal(895m, balance.AvailableBalance);
        Assert.Equal(105m, balance.HeldBalance);
    }

    [Fact]
    public async Task Biller_timeout_transitions_to_unknown_and_keeps_funds_held()
    {
        await using var db = NewContext();
        var adapter = new AsyncDelegateBillerAdapter(
            "test",
            async (_, cancellationToken) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                throw new InvalidOperationException("The timeout should cancel this request.");
            });
        var service = new PaymentProcessingService(
            db,
            CreatePipeline(
                db,
                [adapter],
                paymentsOptions: new PaymentsOptions { BillerTimeoutSeconds = 1 }));

        var outcome = await service.CreatePaymentAsync(NewRequest(100m, "pipeline-timeout-key"));

        Assert.Equal("Unknown", outcome.Payment.State);
        await using var verify = NewContext();
        var payment = await verify.Payments.AsNoTracking()
            .SingleAsync(item => item.Id == outcome.Payment.PaymentId);
        var hold = await verify.FundsHolds.AsNoTracking()
            .SingleAsync(item => item.PaymentId == payment.Id);
        Assert.Equal("ACTIVE", hold.Status);
        Assert.Equal(1, await verify.RetryAttempts.CountAsync(item => item.PaymentId == payment.Id));
        var timeoutEvent = await verify.PaymentHistoryEvents.AsNoTracking()
            .SingleAsync(item => item.PaymentId == payment.Id &&
                                 item.FromState == "SentToBiller" &&
                                 item.ToState == "Unknown");
        Assert.Equal("BILLER_TIMEOUT", timeoutEvent.ErrorCode);
    }

    [Theory]
    [InlineData("STATUS_QUERY_NOT_SUPPORTED", false)]
    [InlineData("BILLER_404_NOT_FOUND", true)]
    public async Task Unknown_payment_retries_query_status_only_and_preserve_hold_for_inconclusive_results(
        string statusErrorCode,
        bool returnFailedStatus)
    {
        var sends = 0;
        var queries = 0;
        var adapter = new DelegateBillerAdapter("test", _ =>
        {
            sends++;
            return BillerDispatchResult.Unknown("BILLER_TIMEOUT", "No response.");
        }, _ =>
        {
            queries++;
            return returnFailedStatus
                ? BillerDispatchResult.Failed(statusErrorCode, "The provider returned 404 Not Found.")
                : BillerDispatchResult.Unknown(statusErrorCode, "The provider could not confirm the outcome.");
        });

        await using var db = NewContext();
        var outcome = await ProcessAsync(db, adapter, 100m, "retry-sequence-key");
        var paymentId = outcome.Payment.PaymentId;

        for (var attemptNo = 1; attemptNo <= 3; attemptNo++)
        {
            var attempt = await db.RetryAttempts
                .SingleAsync(item => item.PaymentId == paymentId && item.AttemptNo == attemptNo);
            attempt.ScheduledAt = DateTime.UtcNow.AddSeconds(-1);
            await db.SaveChangesAsync();

            await CreatePipeline(db, [adapter]).RetryAsync(attempt.Id);

            if (attemptNo == 1)
            {
                var firstRetryAt = await db.RetryAttempts
                    .Where(item => item.PaymentId == paymentId && item.AttemptNo == 2)
                    .Select(item => item.ScheduledAt)
                    .SingleAsync();
                Assert.InRange(
                    firstRetryAt,
                    DateTime.UtcNow.AddMinutes(5).AddSeconds(-2),
                    DateTime.UtcNow.AddMinutes(5).AddSeconds(2));
            }
            else if (attemptNo == 2)
            {
                var secondRetryAt = await db.RetryAttempts
                    .Where(item => item.PaymentId == paymentId && item.AttemptNo == 3)
                    .Select(item => item.ScheduledAt)
                    .SingleAsync();
                Assert.InRange(
                    secondRetryAt,
                    DateTime.UtcNow.AddMinutes(15).AddSeconds(-2),
                    DateTime.UtcNow.AddMinutes(15).AddSeconds(2));
            }
        }

        Assert.Equal(1, sends);
        Assert.Equal(3, queries);
        Assert.Equal(3, await db.RetryAttempts.CountAsync(item => item.PaymentId == paymentId));
        Assert.All(
            await db.RetryAttempts.Where(item => item.PaymentId == paymentId).ToListAsync(),
            attempt => Assert.NotNull(attempt.ExecutedAt));
        var payment = await db.Payments.AsNoTracking().SingleAsync(item => item.Id == paymentId);
        Assert.Equal("Unknown", payment.State);
        Assert.True(payment.AwaitingReconciliation);

        var hold = await db.FundsHolds.AsNoTracking().SingleAsync(item => item.PaymentId == paymentId);
        Assert.Equal("ACTIVE", hold.Status);
        Assert.DoesNotContain(await db.LedgerEntries
            .Where(item => item.PaymentId == paymentId)
            .ToListAsync(), entry => entry.Type is "CAPTURE" or "RELEASE");
    }

    [Fact]
    public async Task Active_retry_lease_is_renewed_while_the_biller_request_is_running()
    {
        var paymentId = await SeedPaymentAsync();
        await CreateActiveHoldAsync(paymentId);
        await SetPaymentStateAsync(paymentId, "Unknown");
        var attemptId = Guid.NewGuid();
        await using (var setup = NewContext())
        {
            setup.RetryAttempts.Add(new RetryAttempt
            {
                Id = attemptId,
                PaymentId = paymentId,
                AttemptNo = 1,
                ScheduledAt = DateTime.UtcNow.AddSeconds(-1)
            });
            await setup.SaveChangesAsync();
        }

        var requestStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRequest = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var sends = 0;
        var queries = 0;
        var adapter = new AsyncDelegateBillerAdapter(
            "test",
            (_, _) =>
            {
                Interlocked.Increment(ref sends);
                return Task.FromResult(BillerDispatchResult.Succeeded("unexpected-resubmission"));
            },
            async (_, cancellationToken) =>
            {
                if (Interlocked.Increment(ref queries) == 1)
                {
                    requestStarted.TrySetResult();
                    await releaseRequest.Task.WaitAsync(cancellationToken);
                }

                return BillerDispatchResult.Unknown("BILLER_TIMEOUT", "No response.");
            });

        await using var firstDb = NewContext();
        await using var secondDb = NewContext();
        Task? firstWorker = null;
        Task? secondWorker = null;
        var watchdog = TimeSpan.FromSeconds(10);
        try
        {
            firstWorker = CreatePipeline(
                firstDb,
                [adapter],
                TimeSpan.FromSeconds(5),
                TimeSpan.FromMilliseconds(250))
                .RetryAsync(attemptId);

            using (var startTimeout = new CancellationTokenSource())
            {
                var timeoutTask = Task.Delay(watchdog, startTimeout.Token);
                var startedOrFinished = await Task.WhenAny(requestStarted.Task, firstWorker, timeoutTask);
                startTimeout.Cancel();

                if (startedOrFinished == firstWorker)
                {
                    await firstWorker;
                    throw new InvalidOperationException(
                        "The retry worker completed before the biller request started.");
                }

                if (startedOrFinished != requestStarted.Task)
                {
                    throw new TimeoutException(
                        "The biller request did not start before the test watchdog elapsed.");
                }
            }

            var initialClaimValue = await ReadRetryClaimValueAsync(attemptId, CancellationToken.None);
            Assert.True(
                TryParseRetryClaim(initialClaimValue, out var claimToken, out var initialExpiryTicks),
                "The retry claim must be persisted while the biller request is blocked.");

            using (var renewalTimeout = new CancellationTokenSource(watchdog))
            {
                var renewed = false;
                try
                {
                    while (!renewalTimeout.IsCancellationRequested)
                    {
                        if (firstWorker.IsCompleted)
                        {
                            await firstWorker;
                            throw new InvalidOperationException(
                                "The retry worker completed before its active claim was renewed.");
                        }

                        var currentClaimValue = await ReadRetryClaimValueAsync(
                            attemptId,
                            renewalTimeout.Token);
                        if (TryParseRetryClaim(
                                currentClaimValue,
                                out var currentToken,
                                out var currentExpiryTicks))
                        {
                            Assert.Equal(claimToken, currentToken);
                            if (currentExpiryTicks > initialExpiryTicks)
                            {
                                renewed = true;
                                break;
                            }
                        }

                        await Task.Delay(TimeSpan.FromMilliseconds(10), renewalTimeout.Token);
                    }
                }
                catch (OperationCanceledException) when (renewalTimeout.IsCancellationRequested)
                {
                }

                Assert.True(
                    renewed,
                    "The persisted retry claim expiry did not advance while the biller request was blocked.");
            }

            secondWorker = CreatePipeline(
                    secondDb,
                    [adapter],
                    TimeSpan.FromSeconds(5),
                    TimeSpan.FromMilliseconds(250))
                .RetryAsync(attemptId);
            await secondWorker.WaitAsync(watchdog);

            Assert.Equal(0, Volatile.Read(ref sends));
            Assert.Equal(1, Volatile.Read(ref queries));
        }
        finally
        {
            releaseRequest.TrySetResult();
            if (secondWorker is not null)
            {
                await secondWorker.WaitAsync(watchdog);
            }

            if (firstWorker is not null)
            {
                await firstWorker.WaitAsync(watchdog);
            }
        }

        Assert.Equal(0, Volatile.Read(ref sends));
        Assert.Equal(1, Volatile.Read(ref queries));

        async Task<string?> ReadRetryClaimValueAsync(
            Guid retryId,
            CancellationToken cancellationToken)
        {
            await using var context = NewContext();
            return await context.RetryAttempts
                .AsNoTracking()
                .Where(attempt => attempt.Id == retryId)
                .Select(attempt => attempt.Result)
                .SingleAsync(cancellationToken);
        }

        static bool TryParseRetryClaim(
            string? value,
            out string token,
            out long expiryTicks)
        {
            token = string.Empty;
            expiryTicks = 0;
            if (value is null)
            {
                return false;
            }

            var parts = value.Split(':');
            if (parts.Length != 3 ||
                !string.Equals(parts[0], "CLAIMED", StringComparison.Ordinal) ||
                string.IsNullOrEmpty(parts[1]) ||
                !long.TryParse(
                    parts[2],
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out expiryTicks))
            {
                return false;
            }

            token = parts[1];
            return true;
        }
    }

    [Theory]
    [InlineData(NormalizedBillerCallbackOutcome.Succeeded, "CAPTURED", "CAPTURE", "Completed")]
    [InlineData(NormalizedBillerCallbackOutcome.Failed, "RELEASED", "RELEASE", "Refunded")]
    public async Task Concurrent_duplicate_topupnet_callbacks_apply_wallet_outcome_once(
        NormalizedBillerCallbackOutcome callbackOutcome,
        string expectedHoldStatus,
        string expectedLedgerType,
        string expectedPaymentState)
    {
        var paymentId = await SeedPaymentAsync();
        await CreateActiveHoldAsync(paymentId);
        await SetPaymentStateAsync(paymentId, "Unknown");
        await SetBillerAdapterKeyAsync("topupnet");
        await using var setup = NewContext();
        var targetPayment = await setup.Payments
            .SingleAsync(item => item.Id == paymentId);
        var clientReference = targetPayment.Reference;
        setup.RetryAttempts.Add(new RetryAttempt
        {
            Id = Guid.NewGuid(),
            PaymentId = paymentId,
            AttemptNo = 1,
            ScheduledAt = DateTime.UtcNow.AddMinutes(1)
        });
        await setup.SaveChangesAsync();

        var callbacks = new[]
        {
            NewCallback("event-duplicate", callbackOutcome, clientReference),
            NewCallback("event-duplicate", callbackOutcome, clientReference),
            NewCallback("event-distinct", callbackOutcome, clientReference)
        };
        var callbackLogger = new RecordingLogger<TopUpNetCallbackHandoff>();
        await Task.WhenAll(callbacks.Select(callback => Task.Run(async () =>
        {
            await using var context = NewContext();
            await CreateCallbackHandoff(context, callbackLogger).HandoffAsync(callback);
        })));

        await using var verify = NewContext();
        var payment = await verify.Payments.AsNoTracking().SingleAsync(item => item.Id == paymentId);
        Assert.Equal(expectedPaymentState, payment.State);
        Assert.False(payment.AwaitingReconciliation);
        var hold = await verify.FundsHolds.AsNoTracking().SingleAsync(item => item.PaymentId == paymentId);
        Assert.Equal(expectedHoldStatus, hold.Status);
        Assert.Equal(1, await verify.LedgerEntries.CountAsync(
            item => item.PaymentId == paymentId && item.Type == expectedLedgerType));
        Assert.Equal(0, await verify.LedgerEntries
            .Where(item => item.PaymentId == paymentId)
            .CountAsync(entry =>
                (entry.Type == "CAPTURE" || entry.Type == "RELEASE") &&
                entry.Type != expectedLedgerType));
        Assert.Equal(2, await verify.Callbacks.CountAsync(item => item.PaymentId == paymentId));
        Assert.Equal(1, await verify.Callbacks.CountAsync(
            item => item.PaymentId == paymentId && item.Outcome.StartsWith("APPLIED_")));
        Assert.Contains(
            callbackLogger.Entries,
            entry => entry.Level == LogLevel.Information &&
                     entry.Message.Contains("duplicate", StringComparison.OrdinalIgnoreCase));
        Assert.All(callbackLogger.Entries, entry =>
        {
            Assert.DoesNotContain(clientReference, entry.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("event-duplicate", entry.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("provider-event-duplicate", entry.Message, StringComparison.Ordinal);
        });
        var retry = await verify.RetryAttempts.SingleAsync(item => item.PaymentId == paymentId);
        Assert.NotNull(retry.ExecutedAt);
        Assert.Equal("RESOLVED_BY_CALLBACK", retry.Result);
    }

    [Fact]
    public async Task Throwing_adapter_is_treated_as_an_unknown_outcome()
    {
        await using var db = NewContext();
        var adapter = new DelegateBillerAdapter(
            "test",
            _ => throw new InvalidOperationException("Transport exploded."));
        var outcome = await ProcessAsync(db, adapter, 100m, "throwing-adapter-key");

        Assert.Equal("Unknown", outcome.Payment.State);

        await using var verify = NewContext();
        var hold = await verify.FundsHolds.AsNoTracking().SingleAsync(item => item.PaymentId == outcome.Payment.PaymentId);
        Assert.Equal("ACTIVE", hold.Status);
        var history = await verify.PaymentHistoryEvents
            .AsNoTracking()
            .SingleAsync(item => item.PaymentId == outcome.Payment.PaymentId &&
                                 item.FromState == "SentToBiller" &&
                                 item.ToState == "Unknown");
        Assert.Equal("BILLER_ERROR", history.ErrorCode);
    }

    [Fact]
    public async Task Completed_agent_payment_records_and_credits_commission()
    {
        AgentFixture agent;
        await using (var setup = NewContext())
        {
            agent = await AccountsAndWalletTestData.CreateAgentAsync(setup);
            setup.Wallets.Add(new Wallet
            {
                Id = Guid.NewGuid(),
                OwnerUserId = agent.UserId,
                OwnerType = "AGENT",
                Currency = "EGP"
            });
            await setup.SaveChangesAsync();
        }

        await using var db = NewContext();
        var service = CreateService(db, new SimulatedBillerAdapter());
        var outcome = await service.CreatePaymentAsync(
            NewRequest(100m, "agent-key", agent.UserId));

        Assert.Equal("Completed", outcome.Payment.State);

        await using var verify = NewContext();
        var commission = await verify.AgentCommissions
            .AsNoTracking()
            .SingleAsync(item => item.PaymentId == outcome.Payment.PaymentId);
        Assert.Equal(2m, commission.Amount);
        Assert.Equal(agent.UserId, commission.AgentId);

        var payment = await verify.Payments
            .AsNoTracking()
            .SingleAsync(item => item.Id == outcome.Payment.PaymentId);
        Assert.Equal(2m, payment.CommissionAmount);

        var ledger = await verify.LedgerEntries
            .AsNoTracking()
            .SingleAsync(item => item.Id == commission.LedgerEntryId);
        Assert.Equal("COMMISSION", ledger.Type);
        Assert.Equal(2m, ledger.Amount);
    }

    [Fact]
    public async Task Initiated_payment_with_active_hold_resumes_without_a_second_hold_or_fee_recalculation()
    {
        var paymentId = await SeedPaymentAsync();
        await CreateActiveHoldAsync(paymentId);

        // A changed fee rule proves the resume path reuses the persisted fee/total
        // instead of charging the newly calculated amount.
        await using (var setup = NewContext())
        {
            var rule = await setup.FeeRules.SingleAsync(item => item.ServiceId == _serviceId);
            rule.Value = 50m;
            await setup.SaveChangesAsync();
        }

        await using var db = NewContext();
        await CreatePipeline(db, [new SimulatedBillerAdapter()]).ExecuteAsync(paymentId);

        await using var verify = NewContext();
        var payment = await verify.Payments.AsNoTracking().SingleAsync(item => item.Id == paymentId);
        Assert.Equal("Completed", payment.State);
        Assert.Equal(5m, payment.Fee);
        Assert.Equal(105m, payment.Total);

        var hold = await verify.FundsHolds.AsNoTracking().SingleAsync(item => item.PaymentId == paymentId);
        Assert.Equal("CAPTURED", hold.Status);
        Assert.Equal(105m, hold.Amount);

        Assert.Equal(1, await verify.LedgerEntries.CountAsync(
            item => item.PaymentId == paymentId && item.Type == "HOLD"));
        Assert.Equal(1, await verify.LedgerEntries.CountAsync(
            item => item.PaymentId == paymentId && item.Type == "CAPTURE"));

        var history = await verify.PaymentHistoryEvents
            .AsNoTracking()
            .Where(item => item.PaymentId == paymentId)
            .ToListAsync();
        Assert.Contains(history, item => item.FromState == "Initiated" && item.ToState == "FundsHeld");
        Assert.Contains(history, item => item.FromState == "FundsHeld" && item.ToState == "SentToBiller");
        Assert.Contains(history, item => item.FromState == "SentToBiller" && item.ToState == "Completed");
        Assert.DoesNotContain(history, item => item.ToState == "Rejected");
        Assert.Equal(1, history.Count(item => item.ToState == "FundsHeld"));
    }

    [Fact]
    public async Task Completed_payment_with_active_hold_is_captured_by_terminal_repair()
    {
        var paymentId = await SeedPaymentAsync();
        await CreateActiveHoldAsync(paymentId);
        await SetPaymentStateAsync(paymentId, "Completed");

        await using var db = NewContext();
        await CreatePipeline(db, [new SimulatedBillerAdapter()]).ExecuteAsync(paymentId);

        await using var verify = NewContext();
        var payment = await verify.Payments.AsNoTracking().SingleAsync(item => item.Id == paymentId);
        Assert.Equal("Completed", payment.State);

        var hold = await verify.FundsHolds.AsNoTracking().SingleAsync(item => item.PaymentId == paymentId);
        Assert.Equal("CAPTURED", hold.Status);

        Assert.Equal(1, await verify.LedgerEntries.CountAsync(
            item => item.PaymentId == paymentId && item.Type == "CAPTURE"));
        Assert.Equal(0, await verify.LedgerEntries.CountAsync(
            item => item.PaymentId == paymentId && item.Type == "RELEASE"));
    }

    [Fact]
    public async Task Failed_payment_with_active_hold_is_released_and_refunded_by_terminal_repair()
    {
        var paymentId = await SeedPaymentAsync();
        await CreateActiveHoldAsync(paymentId);
        await SetPaymentStateAsync(paymentId, "Failed", "BILLER_REFUSED: The biller refused the payment.");

        await using var db = NewContext();
        await CreatePipeline(db, [new SimulatedBillerAdapter()]).ExecuteAsync(paymentId);

        await using var verify = NewContext();
        var payment = await verify.Payments.AsNoTracking().SingleAsync(item => item.Id == paymentId);
        Assert.Equal("Refunded", payment.State);

        var hold = await verify.FundsHolds.AsNoTracking().SingleAsync(item => item.PaymentId == paymentId);
        Assert.Equal("RELEASED", hold.Status);

        Assert.Equal(1, await verify.LedgerEntries.CountAsync(
            item => item.PaymentId == paymentId && item.Type == "RELEASE"));
        Assert.Equal(0, await verify.LedgerEntries.CountAsync(
            item => item.PaymentId == paymentId && item.Type == "CAPTURE"));

        var history = await verify.PaymentHistoryEvents
            .AsNoTracking()
            .Where(item => item.PaymentId == paymentId)
            .ToListAsync();
        Assert.Contains(history, item => item.FromState == "Failed" && item.ToState == "Refunded");
    }

    [Fact]
    public async Task Failed_payment_with_already_released_hold_only_completes_the_refund_transition()
    {
        var paymentId = await SeedPaymentAsync();
        await CreateActiveHoldAsync(paymentId);
        await MarkHoldReleasedAsync(paymentId);
        await SetPaymentStateAsync(paymentId, "Failed", "BILLER_REFUSED: The biller refused the payment.");

        await using var db = NewContext();
        await CreatePipeline(db, [new SimulatedBillerAdapter()]).ExecuteAsync(paymentId);

        await using var verify = NewContext();
        var payment = await verify.Payments.AsNoTracking().SingleAsync(item => item.Id == paymentId);
        Assert.Equal("Refunded", payment.State);

        Assert.Equal(1, await verify.LedgerEntries.CountAsync(
            item => item.PaymentId == paymentId && item.Type == "RELEASE"));
        var history = await verify.PaymentHistoryEvents
            .AsNoTracking()
            .SingleAsync(item => item.PaymentId == paymentId);
        Assert.Equal("Failed", history.FromState);
        Assert.Equal("Refunded", history.ToState);
    }

    [Fact]
    public async Task Replay_repairs_a_completed_payment_whose_capture_did_not_commit()
    {
        var request = NewRequest(100m, "replay-terminal-repair-key");
        Guid paymentId;

        await using (var firstDb = NewContext())
        {
            var service = CreateService(firstDb, new SimulatedBillerAdapter());
            var first = await service.CreatePaymentAsync(request);
            Assert.False(first.IsReplay);
            Assert.Equal("Completed", first.Payment.State);
            paymentId = first.Payment.PaymentId;
        }

        // Simulate a crash after SentToBiller -> Completed committed but before the
        // idempotent capture committed.
        await using (var breakDb = NewContext())
        {
            var hold = await breakDb.FundsHolds.SingleAsync(item => item.PaymentId == paymentId);
            hold.Status = "ACTIVE";

            var capture = await breakDb.LedgerEntries
                .SingleAsync(item => item.PaymentId == paymentId && item.Type == "CAPTURE");
            breakDb.LedgerEntries.Remove(capture);
            await breakDb.SaveChangesAsync();
        }

        await using var db = NewContext();
        var replayService = CreateService(db, new SimulatedBillerAdapter());
        var replay = await replayService.CreatePaymentAsync(request);

        Assert.True(replay.IsReplay);
        Assert.Equal("Completed", replay.Payment.State);

        await using var verify = NewContext();
        var holdAfter = await verify.FundsHolds.AsNoTracking().SingleAsync(item => item.PaymentId == paymentId);
        Assert.Equal("CAPTURED", holdAfter.Status);
        Assert.Equal(1, await verify.LedgerEntries.CountAsync(
            item => item.PaymentId == paymentId && item.Type == "CAPTURE"));
    }

    [Fact]
    public async Task FundsHeld_payment_with_unavailable_biller_keeps_hold_and_surfaces_blocker()
    {
        var paymentId = await SeedPaymentAsync();
        await CreateActiveHoldAsync(paymentId);
        await SetPaymentStateAsync(paymentId, "FundsHeld");

        await using (var setup = NewContext())
        {
            var biller = await setup.Billers.SingleAsync(item => item.Id == _billerId);
            biller.Status = "DISABLED";
            await setup.SaveChangesAsync();
        }

        await using var db = NewContext();
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => CreatePipeline(db, [new SimulatedBillerAdapter()]).ExecuteAsync(paymentId));

        Assert.Contains("FundsHeld", exception.Message, StringComparison.Ordinal);

        await using var verify = NewContext();
        var payment = await verify.Payments.AsNoTracking().SingleAsync(item => item.Id == paymentId);
        Assert.Equal("FundsHeld", payment.State);

        var hold = await verify.FundsHolds.AsNoTracking().SingleAsync(item => item.PaymentId == paymentId);
        Assert.Equal("ACTIVE", hold.Status);

        Assert.Equal(0, await verify.LedgerEntries.CountAsync(
            item => item.PaymentId == paymentId &&
                    (item.Type == "CAPTURE" || item.Type == "RELEASE")));
        Assert.Equal(0, await verify.PaymentHistoryEvents.CountAsync(
            item => item.PaymentId == paymentId && item.ToState == "SentToBiller"));
    }

    [Fact]
    public async Task Null_biller_response_is_treated_as_unknown_and_keeps_the_hold()
    {
        await using var db = NewContext();
        var adapter = new DelegateBillerAdapter("test", _ => null!);
        var outcome = await ProcessAsync(db, adapter, 100m, "null-response-key");

        Assert.Equal("Unknown", outcome.Payment.State);

        await using var verify = NewContext();
        var payment = await verify.Payments.AsNoTracking().SingleAsync(item => item.Id == outcome.Payment.PaymentId);
        Assert.False(payment.AwaitingReconciliation);
        Assert.Equal(1, await verify.RetryAttempts.CountAsync(item => item.PaymentId == payment.Id));

        var hold = await verify.FundsHolds.AsNoTracking().SingleAsync(item => item.PaymentId == payment.Id);
        Assert.Equal("ACTIVE", hold.Status);

        var history = await verify.PaymentHistoryEvents
            .AsNoTracking()
            .SingleAsync(item => item.PaymentId == payment.Id &&
                                 item.FromState == "SentToBiller" &&
                                 item.ToState == "Unknown");
        Assert.Equal("BILLER_NO_RESPONSE", history.ErrorCode);
    }

    [Fact]
    public async Task Dispatch_preparation_failure_leaves_the_payment_in_FundsHeld()
    {
        var inquiryId = Guid.NewGuid();
        await using (var setup = NewContext())
        {
            setup.BillInquiries.Add(new BillInquiry
            {
                Id = inquiryId,
                ServiceId = _serviceId,
                CustomerId = _customer.UserId,
                FieldValues = "{ not valid json",
                AmountDue = 100m,
                Fee = 5m,
                Total = 105m,
                CreatedAt = DateTime.UtcNow
            });
            await setup.SaveChangesAsync();
        }

        var paymentId = await SeedPaymentAsync(inquiryId);
        await CreateActiveHoldAsync(paymentId);
        await SetPaymentStateAsync(paymentId, "FundsHeld");

        await using var db = NewContext();
        await Assert.ThrowsAnyAsync<JsonException>(
            () => CreatePipeline(db, [new SimulatedBillerAdapter()]).ExecuteAsync(paymentId));

        await using var verify = NewContext();
        var payment = await verify.Payments.AsNoTracking().SingleAsync(item => item.Id == paymentId);
        Assert.Equal("FundsHeld", payment.State);

        var hold = await verify.FundsHolds.AsNoTracking().SingleAsync(item => item.PaymentId == paymentId);
        Assert.Equal("ACTIVE", hold.Status);

        // The SentToBiller marker must not be written when the request never left.
        Assert.Equal(0, await verify.PaymentHistoryEvents.CountAsync(
            item => item.PaymentId == paymentId && item.ToState == "SentToBiller"));
    }

    [Fact]
    public async Task SentToBiller_payment_is_never_dispatched_again()
    {
        var paymentId = await SeedPaymentAsync();
        await CreateActiveHoldAsync(paymentId);
        await SetPaymentStateAsync(paymentId, "SentToBiller");

        var calls = 0;
        var adapter = new DelegateBillerAdapter("test", _ =>
        {
            calls++;
            return BillerDispatchResult.Succeeded("must-not-be-used");
        });

        await using var db = NewContext();
        await CreatePipeline(db, [adapter]).ExecuteAsync(paymentId);

        Assert.Equal(0, calls);

        await using var verify = NewContext();
        var payment = await verify.Payments.AsNoTracking().SingleAsync(item => item.Id == paymentId);
        Assert.Equal("SentToBiller", payment.State);

        var hold = await verify.FundsHolds.AsNoTracking().SingleAsync(item => item.PaymentId == paymentId);
        Assert.Equal("ACTIVE", hold.Status);
    }

    private async Task<CreatePaymentOutcome> ProcessAsync(
        PayLinkDbContext db,
        IPaymentBillerAdapter? adapter,
        decimal amount,
        string key)
    {
        var service = CreateService(db, adapter);
        return await service.CreatePaymentAsync(NewRequest(amount, key));
    }

    private async Task<CreatePaymentOutcome> ProcessAsync(
        PayLinkDbContext db,
        IPaymentBillerAdapter[] adapters,
        decimal amount,
        string key)
    {
        var service = CreateService(db, adapters);
        return await service.CreatePaymentAsync(NewRequest(amount, key));
    }

    private PaymentProcessingService CreateService(PayLinkDbContext db, IPaymentBillerAdapter? adapter) =>
        CreateService(db, adapter is null ? [] : [adapter]);

    private PaymentProcessingService CreateService(PayLinkDbContext db, IPaymentBillerAdapter[] adapters)
    {
        var pipeline = CreatePipeline(db, adapters);
        return new PaymentProcessingService(db, pipeline);
    }

    private PaymentExecutionPipeline CreatePipeline(
        PayLinkDbContext db,
        IPaymentBillerAdapter[] adapters,
        TimeSpan? retryClaimLease = null,
        TimeSpan? retryClaimRenewalInterval = null,
        PaymentsOptions? paymentsOptions = null)
    {
        var walletRepository = new EfAccountsAndWalletRepository(db);
        var walletService = new AccountsAndWalletService(walletRepository, _paymentActorContext);
        var feeRepository = new EfFeesAndCommissionsRepository(db);
        var feeService = new FeesAndCommissionsService(
            feeRepository,
            _paymentActorContext,
            [
                new FixedFeeStrategy(),
                new PercentageFeeStrategy(),
                new TieredFeeStrategy(),
                new PromotionalFeeStrategy()
            ],
            walletRepository,
            TimeProvider.System,
            Options.Create(new FeesAndCommissionsOptions()));
        var systemActorProvider = new PaymentSystemActorProvider(
            db,
            Options.Create(new PaymentsOptions()),
            TimeProvider.System);
        var registry = new BillerAdapterRegistry(adapters);

        return new PaymentExecutionPipeline(
            db,
            walletService,
            feeService,
            new CustomerInputValidator(),
            registry,
            systemActorProvider,
            _paymentActorContext,
            TimeProvider.System,
            Options.Create(paymentsOptions ?? new PaymentsOptions()),
            NullLogger<PaymentExecutionPipeline>.Instance,
            _scopeProvider.GetRequiredService<IServiceScopeFactory>(),
            retryClaimLease ?? TimeSpan.FromMinutes(2),
            retryClaimRenewalInterval ?? TimeSpan.FromSeconds(30));
    }

    private TopUpNetCallbackHandoff CreateCallbackHandoff(
        PayLinkDbContext db,
        ILogger<TopUpNetCallbackHandoff>? logger = null)
    {
        var walletRepository = new EfAccountsAndWalletRepository(db);
        var walletService = new AccountsAndWalletService(
            walletRepository,
            new PaymentActorContext(_actorContext));
        var feeService = new FeesAndCommissionsService(
            new EfFeesAndCommissionsRepository(db),
            new PaymentActorContext(_actorContext),
            [
                new FixedFeeStrategy(),
                new PercentageFeeStrategy(),
                new TieredFeeStrategy(),
                new PromotionalFeeStrategy()
            ],
            walletRepository,
            TimeProvider.System,
            Options.Create(new FeesAndCommissionsOptions()));
        var actorScopes = new PaymentActorContext(_actorContext);
        return new TopUpNetCallbackHandoff(
            db,
            walletService,
            new PaymentSystemActorProvider(db, Options.Create(new PaymentsOptions()), TimeProvider.System),
            actorScopes,
            feeService,
            TimeProvider.System,
            logger ?? NullLogger<TopUpNetCallbackHandoff>.Instance);
    }

    private AccountsAndWalletService CreateWalletService(PayLinkDbContext db) =>
        new(new EfAccountsAndWalletRepository(db), _paymentActorContext);

    private async Task<Guid> SeedPaymentAsync(
        Guid? inquiryId = null,
        string state = "Initiated",
        string? rejectionReason = null)
    {
        await using var db = NewContext();
        var now = DateTime.UtcNow;
        var payment = new Payment
        {
            Id = Guid.NewGuid(),
            Reference = $"PL-TEST-{Guid.NewGuid():N}",
            CustomerId = _customer.UserId,
            ServiceId = _serviceId,
            InquiryId = inquiryId,
            Amount = 100m,
            Fee = 5m,
            Total = 105m,
            CommissionAmount = 0m,
            State = state,
            RejectionReason = rejectionReason,
            AwaitingReconciliation = false,
            MinAmountSnapshot = 1m,
            MaxAmountSnapshot = 10_000m,
            CreatedAt = now,
            UpdatedAt = now
        };
        db.Payments.Add(payment);
        await db.SaveChangesAsync();
        return payment.Id;
    }

    private async Task CreateActiveHoldAsync(Guid paymentId, decimal amount = 105m)
    {
        await using var db = NewContext();
        var walletService = CreateWalletService(db);
        await walletService.HoldFundsAsync(
            new HoldFundsRequest(
                _customer.UserId,
                paymentId,
                _customer.UserId,
                amount,
                "EGP",
                "Test hold."));
    }

    private async Task SetPaymentStateAsync(
        Guid paymentId,
        string state,
        string? rejectionReason = null)
    {
        await using var db = NewContext();
        var payment = await db.Payments.SingleAsync(item => item.Id == paymentId);
        payment.State = state;
        payment.RejectionReason = rejectionReason ?? payment.RejectionReason;
        payment.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
    }

    private async Task SetBillerAdapterKeyAsync(string adapterKey)
    {
        await using var db = NewContext();
        var biller = await db.Billers.SingleAsync(item => item.Id == _billerId);
        biller.AdapterKey = adapterKey;
        await db.SaveChangesAsync();
    }

    private async Task MarkHoldReleasedAsync(Guid paymentId)
    {
        await using var db = NewContext();
        var hold = await db.FundsHolds.SingleAsync(item => item.PaymentId == paymentId);
        hold.Status = "RELEASED";
        db.LedgerEntries.Add(new LedgerEntry
        {
            Id = Guid.NewGuid(),
            WalletId = hold.WalletId,
            PaymentId = paymentId,
            HoldId = hold.Id,
            Type = "RELEASE",
            Amount = hold.Amount,
            Currency = "EGP",
            Reason = "Simulated release.",
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
    }

    private CreatePaymentRequest NewRequest(decimal amount, string key, Guid? agentId = null) =>
        new(_customer.UserId, _serviceId, amount, key, agentId);

    private static NormalizedBillerCallback NewCallback(
        string eventId,
        NormalizedBillerCallbackOutcome outcome,
        string clientReference) =>
        new(
            eventId,
            clientReference,
            $"provider-{eventId}",
            outcome,
            outcome == NormalizedBillerCallbackOutcome.Failed ? "TOPUPNET_FAILED" : null,
            outcome == NormalizedBillerCallbackOutcome.Failed ? "Provider rejected payment." : null,
            DateTimeOffset.UtcNow);

    private async Task<string> LoadRejectionReasonAsync(Guid paymentId)
    {
        await using var db = NewContext();
        return await db.Payments
            .AsNoTracking()
            .Where(item => item.Id == paymentId)
            .Select(item => item.RejectionReason)
            .SingleAsync() ?? string.Empty;
    }

    private PayLinkDbContext NewContext() => new(_options);

    private void SeedCatalog(PayLinkDbContext db)
    {
        db.Billers.Add(new Biller
        {
            Id = _billerId,
            Code = "TEST-BILLER",
            Name = "Test biller",
            ServiceType = "Electricity",
            Protocol = "REST",
            Status = "ACTIVE",
            AdapterKey = "test"
        });
        db.BillerServices.Add(new BillerService
        {
            Id = _serviceId,
            BillerId = _billerId,
            Name = "Test service",
            MinAmount = 1m,
            MaxAmount = 10_000m,
            Status = "ACTIVE"
        });
        db.SaveChanges();
    }

    private void SeedFeeRule(PayLinkDbContext db, decimal fee)
    {
        db.FeeRules.Add(new FeeRule
        {
            Id = Guid.NewGuid(),
            ServiceId = _serviceId,
            Type = FeeRuleType.Fixed.ToString(),
            Value = fee,
            MinFee = 0m,
            Tiers = "[]"
        });
        db.SaveChanges();
    }

    private sealed class DelegateBillerAdapter : IPaymentBillerAdapter
    {
        private readonly string _adapterKey;
        private readonly Func<BillerDispatchRequest, BillerDispatchResult> _send;
        private readonly Func<BillerDispatchRequest, BillerDispatchResult> _query;

        public DelegateBillerAdapter(
            string adapterKey,
            Func<BillerDispatchRequest, BillerDispatchResult> send,
            Func<BillerDispatchRequest, BillerDispatchResult>? query = null)
        {
            _adapterKey = adapterKey;
            _send = send;
            _query = query ?? (_ => BillerDispatchResult.Unknown(
                "STATUS_QUERY_NOT_SUPPORTED",
                "The test adapter does not provide provider status."));
        }

        public bool CanHandle(string adapterKey) =>
            string.Equals(adapterKey, _adapterKey, StringComparison.OrdinalIgnoreCase);

        public Task<BillerDispatchResult> SendAsync(
            BillerDispatchRequest request,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(_send(request));
        }

        public Task<BillerDispatchResult> QueryStatusAsync(
            BillerDispatchRequest request,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(_query(request));
        }
    }

    private sealed class AsyncDelegateBillerAdapter : IPaymentBillerAdapter
    {
        private readonly string _adapterKey;
        private readonly Func<BillerDispatchRequest, CancellationToken, Task<BillerDispatchResult>> _send;
        private readonly Func<BillerDispatchRequest, CancellationToken, Task<BillerDispatchResult>> _query;

        public AsyncDelegateBillerAdapter(
            string adapterKey,
            Func<BillerDispatchRequest, CancellationToken, Task<BillerDispatchResult>> send,
            Func<BillerDispatchRequest, CancellationToken, Task<BillerDispatchResult>>? query = null)
        {
            _adapterKey = adapterKey;
            _send = send;
            _query = query ?? ((_, _) => Task.FromResult(BillerDispatchResult.Unknown(
                "STATUS_QUERY_NOT_SUPPORTED",
                "The test adapter does not provide provider status.")));
        }

        public bool CanHandle(string adapterKey) =>
            string.Equals(adapterKey, _adapterKey, StringComparison.OrdinalIgnoreCase);

        public Task<BillerDispatchResult> SendAsync(
            BillerDispatchRequest request,
            CancellationToken cancellationToken = default) =>
            _send(request, cancellationToken);

        public Task<BillerDispatchResult> QueryStatusAsync(
            BillerDispatchRequest request,
            CancellationToken cancellationToken = default) =>
            _query(request, cancellationToken);
    }

    private sealed class FixedProviderResultAdapter(
        string adapterKey,
        BillerPaymentResultDto paymentResult) : IBillerProviderAdapter
    {
        public string AdapterKey { get; } = adapterKey;

        public Task<BillerInquiryResultDto> InquireAsync(
            BillerInquiryRequestDto request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<BillerPaymentResultDto> SubmitPaymentAsync(
            BillerPaymentRequestDto request,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(paymentResult);
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        private readonly ConcurrentQueue<(LogLevel Level, string Message)> _entries = new();

        public IReadOnlyCollection<(LogLevel Level, string Message)> Entries => _entries.ToArray();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            _entries.Enqueue((logLevel, formatter(state, exception)));
    }

    private sealed class RecordingSmsSender : INotificationSender
    {
        public NotificationChannel Channel => NotificationChannel.SMS;

        public List<(string Recipient, string Message)> Messages { get; } = [];

        public Task SendAsync(
            string recipient,
            string message,
            CancellationToken cancellationToken = default)
        {
            Messages.Add((recipient, message));
            return Task.CompletedTask;
        }
    }

    private sealed class FailingSmsSender : INotificationSender
    {
        public NotificationChannel Channel => NotificationChannel.SMS;
        public int Attempts { get; private set; }

        public Task SendAsync(
            string recipient,
            string message,
            CancellationToken cancellationToken = default)
        {
            Attempts++;
            throw new InvalidOperationException("SMS provider is unavailable.");
        }
    }

    private sealed class RecordingPushSender : INotificationSender
    {
        public NotificationChannel Channel => NotificationChannel.PUSH;

        public Task SendAsync(
            string recipient,
            string message,
            CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class NoOpNotificationQueue : INotificationQueue
    {
        public Task PublishAsync(
            Guid notificationId,
            CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task ConsumeAsync(
            Func<Guid, Task> handler,
            CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }
}
