using System.Collections.Concurrent;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PayLink.Api.Data;
using PayLink.Api.Modules.Payments.Application.DTOs;
using PayLink.Api.Modules.Payments.Application.Interfaces;
using PayLink.Api.Modules.Payments.Domain;
using PayLink.Api.Modules.Reconciliation.Application.Configuration;
using PayLink.Api.Modules.Reconciliation.Application.Interfaces;
using PayLink.Api.Modules.Reconciliation.Application.Services;
using PayLink.Api.Modules.Reconciliation.Infrastructure;
using PayLink.Api.Modules.Reconciliation.Infrastructure.Background;

namespace PayLink.Tests;

public sealed class Batch3FinalCorrectionsTests
{
    // -------------------------------------------------------------------------
    // Task 1 - worker owner identifier / background worker
    // -------------------------------------------------------------------------

    [Fact]
    public void Worker_owner_identifiers_are_safe_unique_and_bounded_for_short_and_long_values()
    {
        var generatedA = DailyReconciliationJobService.BuildWorkerOwner(null);
        var generatedB = DailyReconciliationJobService.BuildWorkerOwner("   ");
        Assert.NotEqual(generatedA, generatedB);
        Assert.StartsWith("reconcile-", generatedA);
        Assert.True(generatedA.Length <= 128);

        var shortA = DailyReconciliationJobService.BuildWorkerOwner("  w1  ");
        var shortB = DailyReconciliationJobService.BuildWorkerOwner("  w1  ");
        Assert.NotEqual(shortA, shortB);
        Assert.StartsWith("w1-", shortA);

        var longPrefix = new string('x', 300);
        var longA = DailyReconciliationJobService.BuildWorkerOwner(longPrefix + "A");
        var longB = DailyReconciliationJobService.BuildWorkerOwner(longPrefix + "B");
        Assert.Equal(128, longA.Length);
        Assert.Equal(128, longB.Length);
        Assert.NotEqual(longA, longB);
    }

    [Fact]
    public async Task Reconciliation_queue_worker_runs_job_end_to_end_without_errors_and_releases_its_lease()
    {
        await using var env = await Batch3ReconciliationRegressionTests.ReconciliationEnv.CreateAsync();

        var logs = new ConcurrentQueue<(LogLevel Level, string Message)>();
        var fetchedDates = new ConcurrentQueue<DateOnly>();

        var services = new ServiceCollection();

        services.AddScoped(_ => env.NewContext());

        services.AddSingleton<ISettlementFileSource>(new DelegateSource((biller, date) =>
        {
            fetchedDates.Enqueue(date);

            return Task.FromResult(SettlementFileFetchResult.Available(
                new MemoryStream(Encoding.UTF8.GetBytes(
                    "Reference,Amount,Status\nPL-WORKER-1,10.00,PAID\n"))));
        }));

        services.AddScoped<IReconciliationService, ReconciliationService>();
        services.AddScoped<DailyReconciliationJobService>();

        services.AddLogging(builder =>
            builder.AddProvider(new CaptureProvider(logs)));

        var queue = new SingleMessageReconciliationQueue(
            new DateOnly(2026, 12, 13));

        await using var provider = services.BuildServiceProvider();

        using var worker = new ReconciliationQueueWorker(
            provider.GetRequiredService<IServiceScopeFactory>(),
            queue,
            provider.GetRequiredService<ILogger<ReconciliationQueueWorker>>());

        await worker.StartAsync(CancellationToken.None);

        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(15);
            ReconciliationJobRun? job = null;

            while (DateTime.UtcNow < deadline)
            {
                await using var db = env.NewContext();

                job = await db.ReconciliationJobRuns
                    .AsNoTracking()
                    .FirstOrDefaultAsync(j => j.BillerId == env.BillerId);

                if (job?.Status == "COMPLETED")
                {
                    break;
                }

                await Task.Delay(50);
            }

            Assert.NotNull(job);
            Assert.Equal("COMPLETED", job.Status);
            Assert.Equal(new DateOnly(2026, 12, 13), job.ReportDate);
            Assert.Equal(1, job.AttemptCount);
            Assert.Null(job.ClaimOwner);
            Assert.Null(job.ClaimedUntil);
            Assert.NotNull(job.ReportId);

            Assert.Contains(
                new DateOnly(2026, 12, 13),
                fetchedDates);
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }

        Assert.DoesNotContain(
            logs,
            entry => entry.Level >= LogLevel.Error);

        await using var verify = env.NewContext();

        Assert.Equal(
            1,
            await verify.ReconciliationReports.CountAsync());
    }

    [Fact]
    public async Task Daily_job_marks_identical_already_processed_content_as_skipped_duplicate()
    {
        await using var env = await Batch3ReconciliationRegressionTests.ReconciliationEnv.CreateAsync();

        var date = DateOnly.FromDateTime(env.Clock.GetUtcNow().UtcDateTime);

        const string csv =
            "Reference,Amount,Status\nPL-DUPLICATE-JOB,10.00,PAID\n";

        var initial = await env.ImportAsync(date, csv);

        var services = new ServiceCollection();

        services.AddScoped(_ => env.NewContext());
        services.AddSingleton<TimeProvider>(env.Clock);
        services.AddSingleton(Options.Create(new ReconciliationOptions()));

        services.AddSingleton<ISettlementFileSource>(new DelegateSource((_, _) =>
            Task.FromResult(SettlementFileFetchResult.Available(
                new MemoryStream(Encoding.UTF8.GetBytes(csv))))));

        services.AddScoped<IReconciliationService, ReconciliationService>();
        services.AddScoped<DailyReconciliationJobService>();

        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();

        var summary = await scope.ServiceProvider
            .GetRequiredService<DailyReconciliationJobService>()
            .RunForDateAsync(date, "duplicate-job-test");

        Assert.Equal(0, summary.ReportsGenerated);

        await using var db = env.NewContext();

        var job = await db.ReconciliationJobRuns
            .AsNoTracking()
            .SingleAsync();

        Assert.Equal("SKIPPED_DUPLICATE", job.Status);
        Assert.Equal(initial.SettlementFileId, job.SettlementFileId);
        Assert.Equal(initial.ReportId, job.ReportId);
        Assert.NotNull(job.CompletedAt);
    }

    // -------------------------------------------------------------------------
    // Task 2 - financial safety when settlement rows or absence lack provider confirmation
    // -------------------------------------------------------------------------

    [Fact]
    public async Task Manual_upload_cannot_claim_authoritative_final_and_never_refunds_absent_unknown_payment()
    {
        await using var env = await Batch3ReconciliationRegressionTests.ReconciliationEnv.CreateAsync();

        var payment = await CreateAwaitingUnknownAsync(env, "safety-manual-1");

        var fileDate = DateOnly.FromDateTime(env.Clock.GetUtcNow().UtcDateTime);

        env.Clock.Advance(TimeSpan.FromDays(2));

        var result = await env.ImportAsActorAsync(
            fileDate,
            "Reference,Amount,Status\nSOME-OTHER-REF,10.00,PAID\n",
            claimAuthoritativeFinal: true,
            actorUserId: env.SupportId);

        Assert.Equal(0, result.ResolvedUnknownCount);

        await AssertStillUnknownAndHeldAsync(env, payment.Payment.PaymentId);

        await using var db = env.NewContext();

        var file = await db.SettlementFiles
            .AsNoTracking()
            .SingleAsync(f => f.Id == result.SettlementFileId);

        Assert.False(file.IsAuthoritativeFinal);

        Assert.Contains(
            await db.ReconciliationDifferences
                .AsNoTracking()
                .Where(d => d.ReportId == result.ReportId)
                .ToListAsync(),
            d => d.PaymentId == payment.Payment.PaymentId &&
                 d.DifferenceType == "UNKNOWN_AWAITING_REVIEW");
    }

    [Theory]
    [InlineData("PAID")]
    [InlineData("FAILED")]
    public async Task Manual_settlement_status_claims_cannot_capture_or_release_unknown_funds(
        string settlementStatus)
    {
        await using var env = await Batch3ReconciliationRegressionTests.ReconciliationEnv.CreateAsync();

        var payment = await CreateAwaitingUnknownAsync(
            env,
            $"manual-untrusted-{settlementStatus}");

        var date = DateOnly.FromDateTime(env.Clock.GetUtcNow().UtcDateTime);

        var result = await env.ImportAsActorAsync(
            date,
            $"Reference,Amount,Status\n{payment.Payment.Reference},100.00,{settlementStatus}\n",
            claimAuthoritativeFinal: true,
            actorUserId: env.SupportId);

        Assert.Equal(0, result.ResolvedUnknownCount);

        await AssertStillUnknownAndHeldAsync(env, payment.Payment.PaymentId);

        await using var db = env.NewContext();

        Assert.Contains(
            await db.ReconciliationDifferences
                .AsNoTracking()
                .Where(d => d.ReportId == result.ReportId)
                .ToListAsync(),
            difference => difference.PaymentId == payment.Payment.PaymentId &&
                          difference.DifferenceType == "UNKNOWN_AWAITING_REVIEW");

        Assert.Equal(
            1,
            await db.AuditLogEntries.CountAsync(entry =>
                entry.EntityId == result.SettlementFileId &&
                entry.Action == "SettlementFileImported"));
    }

    [Fact]
    public async Task Ambiguous_provider_not_found_does_not_confirm_nonpayment_for_a_failed_settlement_row()
    {
        await using var env = await Batch3ReconciliationRegressionTests.ReconciliationEnv.CreateAsync();

        var payment = await CreateAwaitingUnknownAsync(env, "manual-notfound-1");

        var result = await env.ImportAsActorAsync(
            DateOnly.FromDateTime(env.Clock.GetUtcNow().UtcDateTime),
            $"Reference,Amount,Status\n{payment.Payment.Reference},100.00,FAILED\n",
            claimAuthoritativeFinal: false,
            actorUserId: env.SupportId,
            providerStatusResult: BillerDispatchResult.Failed(
                "PAYMENT_NOT_FOUND",
                "Payment reference was not found."));

        Assert.Equal(0, result.ResolvedUnknownCount);

        await AssertStillUnknownAndHeldAsync(env, payment.Payment.PaymentId);
    }

    [Fact]
    public async Task Reimported_identical_content_reprocesses_provider_evidence_without_duplicate_financial_transactions()
    {
        await using var env = await Batch3ReconciliationRegressionTests.ReconciliationEnv.CreateAsync(
            initialBalance: 1_000m);

        var adapter = new Batch3ReconciliationRegressionTests.StubBillerAdapter(
            "electroco",
            BillerDispatchResult.Unknown("TIMEOUT", "Biller timed out."));

        var created = await env.CreatePaymentAsync(
            adapter,
            new CreatePaymentRequest(
                env.CustomerId,
                env.ServiceId,
                100m,
                "replay-escalation-1",
                AgentId: env.AgentId));

        var fileDate = DateOnly.FromDateTime(env.Clock.GetUtcNow().UtcDateTime);

        var csv =
            $"Reference,Amount,Status\n{created.Payment.Reference},100.00,PAID\n";

        var initial = await env.ImportAsActorAsync(
            fileDate,
            csv,
            claimAuthoritativeFinal: false,
            actorUserId: env.SupportId);

        Assert.Equal(0, initial.ResolvedUnknownCount);

        var replay = await env.ImportAsActorAsync(
            fileDate,
            csv,
            claimAuthoritativeFinal: false,
            actorUserId: env.SupportId,
            providerStatusResult: BillerDispatchResult.Succeeded(
                "PROV-REPLAY-1",
                "Confirmed by provider"));

        Assert.True(replay.IsDuplicateReplay);
        Assert.True(replay.ReconciliationProcessed);
        Assert.NotEqual(initial.ReportId, replay.ReportId);
        Assert.Equal(1, replay.ResolvedUnknownCount);

        await using var db = env.NewContext();

        var payment = await db.Payments
            .AsNoTracking()
            .SingleAsync(p => p.Id == created.Payment.PaymentId);

        Assert.Equal(PaymentStates.Completed, payment.State);
        Assert.Equal(2.50m, payment.Fee);
        Assert.Equal(102.50m, payment.Total);

        Assert.Single(await db.SettlementFiles.AsNoTracking().ToListAsync());
        Assert.Equal(2, await db.ReconciliationReports.CountAsync());

        Assert.Equal(
            1,
            await db.LedgerEntries.CountAsync(entry =>
                entry.PaymentId == payment.Id &&
                entry.Type == "CAPTURE"));

        Assert.Equal(
            0,
            await db.LedgerEntries.CountAsync(entry =>
                entry.PaymentId == payment.Id &&
                entry.Type == "RELEASE"));

        Assert.Equal(
            1,
            await db.AgentCommissions.CountAsync(
                commission => commission.PaymentId == payment.Id));

        Assert.Equal(
            1,
            await db.AuditLogEntries.CountAsync(entry =>
                entry.EntityId == payment.Id &&
                entry.Action == "ReconciliationPaymentCompleted"));

        Assert.Contains(
            await db.ReconciliationDifferences
                .AsNoTracking()
                .Where(difference => difference.ReportId == initial.ReportId)
                .ToListAsync(),
            difference => difference.PaymentId == payment.Id &&
                          difference.DifferenceType == "UNKNOWN_AWAITING_REVIEW");

        Assert.Empty(
            await db.ReconciliationDifferences
                .AsNoTracking()
                .Where(difference => difference.ReportId == replay.ReportId)
                .ToListAsync());

        Assert.Contains(
            await db.AuditLogEntries
                .AsNoTracking()
                .Where(entry => entry.EntityId == replay.SettlementFileId)
                .ToListAsync(),
            entry => entry.Action == "SettlementFileReconciliationReprocessed");
    }

    [Fact]
    public async Task Caller_claimed_final_file_for_an_open_period_never_refunds_absent_unknown_payment()
    {
        await using var env = await Batch3ReconciliationRegressionTests.ReconciliationEnv.CreateAsync();

        var payment = await CreateAwaitingUnknownAsync(env, "safety-open-1");

        var today = DateOnly.FromDateTime(env.Clock.GetUtcNow().UtcDateTime);

        env.Clock.Advance(TimeSpan.FromHours(12));

        var result = await env.ImportAsync(
            today,
            "Reference,Amount,Status\nSOME-OTHER-REF,10.00,PAID\n",
            isAuthoritativeFinal: true);

        Assert.Equal(0, result.ResolvedUnknownCount);

        await AssertStillUnknownAndHeldAsync(env, payment.Payment.PaymentId);
    }

    [Fact]
    public async Task Caller_claimed_final_file_and_elapsed_age_never_refund_absent_unknown_payment()
    {
        await using var env = await Batch3ReconciliationRegressionTests.ReconciliationEnv.CreateAsync();

        var payment = await CreateAwaitingUnknownAsync(env, "safety-recent-1");

        var fileDate = DateOnly.FromDateTime(env.Clock.GetUtcNow().UtcDateTime);

        env.Clock.Advance(TimeSpan.FromHours(22));

        var result = await env.ImportAsync(
            fileDate,
            "Reference,Amount,Status\nSOME-OTHER-REF,10.00,PAID\n",
            isAuthoritativeFinal: true);

        Assert.Equal(0, result.ResolvedUnknownCount);

        await AssertStillUnknownAndHeldAsync(env, payment.Payment.PaymentId);
    }

    [Fact]
    public async Task Corrected_settlement_files_cannot_refund_twice_recharge_or_contradict_a_settled_payment()
    {
        await using var env = await Batch3ReconciliationRegressionTests.ReconciliationEnv.CreateAsync(
            initialBalance: 1_000m);

        var payment = await CreateAwaitingUnknownAsync(env, "safety-corrected-1");

        var fileDate = DateOnly.FromDateTime(env.Clock.GetUtcNow().UtcDateTime);

        env.Clock.Advance(TimeSpan.FromDays(2));

        var first = await env.ImportAsync(
            fileDate,
            "Reference,Amount,Status\nSOME-OTHER-REF,10.00,PAID\n",
            isAuthoritativeFinal: true,
            providerStatusResult: BillerDispatchResult.Failed(
                "PAYMENT_DECLINED",
                "Confirmed nonpayment"));

        Assert.Equal(1, first.ResolvedUnknownCount);

        // Corrected files (different content) now claim the refunded payment was paid.
        var corrected = await env.ImportAsync(
            fileDate,
            $"Reference,Amount,Status\n{payment.Payment.Reference},100.00,PAID\n",
            isAuthoritativeFinal: false);

        var correctedAuthoritative = await env.ImportAsync(
            fileDate,
            $"Reference,Amount,Status\n{payment.Payment.Reference},100.00,PAID\nANOTHER-REF,5.00,PAID\n",
            isAuthoritativeFinal: true);

        Assert.Equal(0, corrected.ResolvedUnknownCount);
        Assert.Equal(0, correctedAuthoritative.ResolvedUnknownCount);

        await using var db = env.NewContext();

        var persisted = await db.Payments
            .AsNoTracking()
            .SingleAsync(p => p.Id == payment.Payment.PaymentId);

        Assert.Equal(PaymentStates.Refunded, persisted.State);

        Assert.Equal(
            1,
            await db.LedgerEntries.CountAsync(l =>
                l.PaymentId == persisted.Id &&
                l.Type == "RELEASE"));

        Assert.Equal(
            0,
            await db.LedgerEntries.CountAsync(l =>
                l.PaymentId == persisted.Id &&
                l.Type == "CAPTURE"));

        Assert.Equal(
            1,
            await db.AuditLogEntries.CountAsync(a =>
                a.EntityId == persisted.Id &&
                a.Action == "ReconciliationPaymentRefunded"));

        Assert.Contains(
            await db.ReconciliationDifferences
                .AsNoTracking()
                .Where(d => d.ReportId == corrected.ReportId)
                .ToListAsync(),
            d => d.PaymentId == persisted.Id &&
                 d.DifferenceType == "STATUS_MISMATCH");

        var balance = await env.GetCustomerBalanceAsync();

        Assert.Equal(1_000m, balance.AvailableBalance);
        Assert.Equal(0m, balance.HeldBalance);
    }

    [Fact]
    public async Task File_system_marker_never_establishes_settlement_completeness_or_authoritative_finality()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            $"paylink-settlement-{Guid.NewGuid():N}");

        Directory.CreateDirectory(directory);

        try
        {
            var biller = new Biller
            {
                Id = Guid.NewGuid(),
                Code = "FS-BILLER",
                AdapterKey = "electroco"
            };

            var date = new DateOnly(2026, 12, 13);

            var csvPath = Path.Combine(
                directory,
                "FS-BILLER_2026-12-13.csv");

            await File.WriteAllTextAsync(
                csvPath,
                "Reference,Amount,Status\nPL-1,1.00,PAID\n");

            var source = new FileSystemSettlementFileSource(
                Options.Create(new ReconciliationOptions
                {
                    SettlementDirectory = directory
                }));

            await using (var noMarker = await source.TryFetchAsync(biller, date))
            {
                Assert.True(noMarker.Found);
                Assert.False(noMarker.IsAuthoritativeFinal);
            }

            await File.WriteAllTextAsync(
                csvPath + ".final",
                string.Empty);

            await using (var withMarker = await source.TryFetchAsync(biller, date))
            {
                Assert.True(withMarker.Found);
                Assert.False(withMarker.IsAuthoritativeFinal);
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static async Task<CreatePaymentOutcome> CreateAwaitingUnknownAsync(
        Batch3ReconciliationRegressionTests.ReconciliationEnv env,
        string idempotencyKey)
    {
        var adapter = new Batch3ReconciliationRegressionTests.StubBillerAdapter(
            "electroco",
            BillerDispatchResult.Unknown("TIMEOUT", "Biller timed out."));

        var created = await env.CreatePaymentAsync(
            adapter,
            new CreatePaymentRequest(
                env.CustomerId,
                env.ServiceId,
                100m,
                idempotencyKey));

        Assert.Equal(PaymentStates.Unknown, created.Payment.State);

        await using var db = env.NewContext();

        (await db.Payments.SingleAsync(
            p => p.Id == created.Payment.PaymentId)).AwaitingReconciliation = true;

        await db.SaveChangesAsync();

        return created;
    }

    private static async Task AssertStillUnknownAndHeldAsync(
        Batch3ReconciliationRegressionTests.ReconciliationEnv env,
        Guid paymentId)
    {
        await using var db = env.NewContext();

        var payment = await db.Payments
            .AsNoTracking()
            .SingleAsync(p => p.Id == paymentId);

        Assert.Equal(PaymentStates.Unknown, payment.State);

        Assert.Equal(
            "ACTIVE",
            (await db.FundsHolds
                .AsNoTracking()
                .SingleAsync(h => h.PaymentId == paymentId)).Status);

        Assert.Equal(
            0,
            await db.LedgerEntries.CountAsync(l =>
                l.PaymentId == paymentId &&
                (l.Type == "RELEASE" || l.Type == "CAPTURE")));
    }

    private sealed class DelegateSource(
        Func<Biller, DateOnly, Task<SettlementFileFetchResult>> handler)
        : ISettlementFileSource
    {
        public Task<SettlementFileFetchResult> TryFetchAsync(
            Biller biller,
            DateOnly reportDate,
            CancellationToken cancellationToken = default)
            => handler(biller, reportDate);
    }

    private sealed class SingleMessageReconciliationQueue(
        DateOnly reportDate) : IReconciliationQueue
    {
        public Task PublishAsync(
            DateOnly date,
            CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }

        public async Task ConsumeAsync(
            Func<DateOnly, Task> handler,
            CancellationToken cancellationToken = default)
        {
            await handler(reportDate);

            await Task.Delay(
                Timeout.InfiniteTimeSpan,
                cancellationToken);
        }
    }

    [Fact]
    public async Task Default_biller_status_query_does_not_resubmit_the_payment()
    {
        var adapter = new SendOnlyAdapter();

        var request = new BillerDispatchRequest(
            Guid.NewGuid(),
            "PL-NO-RESUBMIT",
            Guid.NewGuid(),
            "test",
            10m,
            10m,
            "EGP",
            new Dictionary<string, string>());

        var result = await ((PayLink.Api.Modules.Payments.Application.Interfaces.IPaymentBillerAdapter)adapter)
            .QueryStatusAsync(request);

        Assert.Equal(BillerDispatchStatus.Unknown, result.Status);
        Assert.Equal(0, adapter.SendCount);
    }

    private sealed class SendOnlyAdapter : PayLink.Api.Modules.Payments.Application.Interfaces.IPaymentBillerAdapter
    {
        public int SendCount { get; private set; }

        public bool CanHandle(string adapterKey)
            => adapterKey == "test";

        public Task<BillerDispatchResult> SendAsync(
            BillerDispatchRequest request,
            CancellationToken cancellationToken = default)
        {
            SendCount++;

            return Task.FromResult(
                BillerDispatchResult.Succeeded("unexpected"));
        }
    }

    private sealed class CaptureProvider(
        ConcurrentQueue<(LogLevel Level, string Message)> sink)
        : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName)
            => new CaptureLogger(sink);

        public void Dispose()
        {
        }

        private sealed class CaptureLogger(
            ConcurrentQueue<(LogLevel Level, string Message)> sink)
            : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
                => sink.Enqueue((
                    logLevel,
                    formatter(state, exception) + (exception?.Message ?? string.Empty)));
        }
    }
}
