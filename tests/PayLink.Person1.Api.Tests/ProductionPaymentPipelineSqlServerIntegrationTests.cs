using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using System.Text;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PayLink.Api.Data;
using PayLink.Api.Modules.AccountsAndWallet.Application.Interfaces;
using PayLink.Api.Modules.AccountsAndWallet.Application.Services;
using PayLink.Api.Modules.AccountsAndWallet.Infrastructure.Persistence;
using PayLink.Api.Modules.BillerCatalog.Application.Interfaces;
using PayLink.Api.Modules.BillerCatalog.Application.Validators;
using PayLink.Api.Modules.FeesAndCommissions.Application.Configuration;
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
using Xunit.Abstractions;

namespace PayLink.Person1.Api.Tests;

public sealed class ProductionPaymentPipelineSqlServerIntegrationTests
{
    private const string AdapterKey = "prod-hc4-biller";
    private const decimal InitialWalletBalance = 100.00m;
    private const decimal PaymentAmount = 77.50m;
    private const decimal FixedServiceFee = 2.50m;
    private const decimal ExpectedPaymentTotal = 80.00m;
    private const decimal ExpectedRemainingBalance = 20.00m;

    private static readonly TimeSpan SynchronizationTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan SqlCommandTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan ConcurrentExecutionTimeout = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan CleanupDrainTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan OverallTestTimeout = TimeSpan.FromSeconds(60);

    private readonly ITestOutputHelper _output;

    public ProductionPaymentPipelineSqlServerIntegrationTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [SqlServerIntegrationFact]
    public async Task Two_concurrent_production_payments_cannot_overspend_the_same_wallet()
    {
        var diagnostics = new DiagnosticRecorder();
        using var overallCts = new CancellationTokenSource(OverallTestTimeout);

        try
        {
            await using var database = await Person1SqlServerDatabase.CreateAsync(overallCts.Token);
            diagnostics.Record("Test", "Isolated SQL Server test database created and migrated.");

            var customer = await SeedCustomerWithBalanceAsync(
                database.Context,
                InitialWalletBalance,
                overallCts.Token);
            var catalog = await SeedBillableServiceWithFixedFeeAsync(
                database.Context,
                FixedServiceFee,
                overallCts.Token);
            diagnostics.Record("Test", "Seeded active customer, 100 EGP wallet credit, active biller/service, and 2.50 EGP fixed fee rule.");

            // Confirm that the migrated Basic payment limit rule is present and allows our test payments.
            var basicLimit = await database.Context.LimitRules
                .AsNoTracking()
                .SingleAsync(rule => rule.VerificationLevel == "Basic", overallCts.Token);
            Assert.True(PaymentAmount >= basicLimit.MinPayment && PaymentAmount <= basicLimit.MaxPayment);
            Assert.True(PaymentAmount * 2m <= basicLimit.DailyLimit);

            var testDatabaseConnectionString = database.Context.Database.GetConnectionString()
                ?? throw new InvalidOperationException("The isolated test database connection string is unavailable.");

            var billerAdapter = new RecordingSuccessBillerAdapter(AdapterKey, diagnostics);
            await using var serviceProvider = BuildProductionServiceProvider(
                testDatabaseConnectionString,
                customer.UserId,
                billerAdapter,
                diagnostics);

            var idempotencyKeyA = $"prod-hc4-payment-a-{Guid.NewGuid():N}";
            var idempotencyKeyB = $"prod-hc4-payment-b-{Guid.NewGuid():N}";
            var startGate = new AsyncStartGate(participants: 2, SynchronizationTimeout, diagnostics);

            using var requestCts = CancellationTokenSource.CreateLinkedTokenSource(overallCts.Token);
            requestCts.CancelAfter(ConcurrentExecutionTimeout);

            Task<PaymentAttempt> SendConcurrentPaymentAsync(string requestLabel, string idempotencyKey) =>
                Task.Run(async () =>
                {
                    diagnostics.Record(requestLabel, $"Task started (UTC {DateTime.UtcNow:O}).");
                    await using var scope = serviceProvider.CreateAsyncScope();
                    var requestContext = scope.ServiceProvider.GetRequiredService<ScopedRequestLabel>();
                    requestContext.Label = requestLabel;
                    var paymentService = scope.ServiceProvider.GetRequiredService<IPaymentProcessingService>();

                    try
                    {
                        await startGate.SignalAndWaitAsync(requestLabel, requestCts.Token);
                        diagnostics.Record(requestLabel, "Invoking PaymentProcessingService.CreatePaymentAsync.");

                        var outcome = await paymentService.CreatePaymentAsync(
                            new CreatePaymentRequest(
                                customer.UserId,
                                catalog.ServiceId,
                                PaymentAmount,
                                idempotencyKey),
                            requestCts.Token);

                        diagnostics.Record(
                            requestLabel,
                            $"CreatePaymentAsync returned State={outcome.Payment.State}, IsReplay={outcome.IsReplay}, PaymentId={outcome.Payment.PaymentId}.");

                        return new PaymentAttempt(requestLabel, idempotencyKey, outcome, null);
                    }
                    catch (Exception exception)
                    {
                        diagnostics.Record(
                            requestLabel,
                            $"CreatePaymentAsync failed (requestCancelled={requestCts.IsCancellationRequested}, overallCancelled={overallCts.IsCancellationRequested}): {FormatExceptionChain(exception)}");

                        return new PaymentAttempt(requestLabel, idempotencyKey, null, exception);
                    }
                }, CancellationToken.None);

            var taskA = SendConcurrentPaymentAsync("Request-A", idempotencyKeyA);
            var taskB = SendConcurrentPaymentAsync("Request-B", idempotencyKeyB);

            PaymentAttempt[] attempts;
            try
            {
                attempts = await Task.WhenAll(taskA, taskB)
                    .WaitAsync(ConcurrentExecutionTimeout + TimeSpan.FromSeconds(5), overallCts.Token);
            }
            catch (Exception waitException)
            {
                diagnostics.Record(
                    "Test",
                    $"Concurrent execution wait threw (requestCancelled={requestCts.IsCancellationRequested}, overallCancelled={overallCts.IsCancellationRequested}): {FormatExceptionChain(waitException)}");
                requestCts.Cancel();
                await DrainConcurrentTasksSafelyAsync([taskA, taskB], diagnostics);
                throw;
            }
            finally
            {
                // Ensure neither concurrent request is still running before ServiceProvider or test DB disposal.
                if (!taskA.IsCompleted || !taskB.IsCompleted)
                {
                    requestCts.Cancel();
                    await DrainConcurrentTasksSafelyAsync([taskA, taskB], diagnostics);
                }
            }

            // 14. No unexpected exceptions or concurrency failures occur.
            Assert.All(attempts, attempt =>
            {
                Assert.True(
                    attempt.Failure is null,
                    $"{attempt.RequestLabel} failed unexpectedly: {(attempt.Failure is null ? "none" : FormatExceptionChain(attempt.Failure))}");
                Assert.NotNull(attempt.Outcome);
                Assert.False(attempt.Outcome!.IsReplay);
            });

            // 1 & 2 (returned outcomes): Exactly one Completed and one Rejected.
            var completedAttempt = Assert.Single(
                attempts,
                attempt => string.Equals(attempt.Outcome!.Payment.State, PaymentStates.Completed, StringComparison.Ordinal));
            var rejectedAttempt = Assert.Single(
                attempts,
                attempt => string.Equals(attempt.Outcome!.Payment.State, PaymentStates.Rejected, StringComparison.Ordinal));

            Assert.NotEqual(completedAttempt.Outcome!.Payment.PaymentId, rejectedAttempt.Outcome!.Payment.PaymentId);
            Assert.Equal(PaymentAmount, completedAttempt.Outcome.Payment.Amount);
            Assert.Equal(FixedServiceFee, completedAttempt.Outcome.Payment.Fee);
            Assert.Equal(ExpectedPaymentTotal, completedAttempt.Outcome.Payment.Total);
            Assert.Equal(PaymentAmount, rejectedAttempt.Outcome.Payment.Amount);
            Assert.Equal(FixedServiceFee, rejectedAttempt.Outcome.Payment.Fee);
            Assert.Equal(ExpectedPaymentTotal, rejectedAttempt.Outcome.Payment.Total);

            // Verify all persisted state through a fresh DbContext.
            await using var verificationContext = database.CreateContext();
            verificationContext.Database.SetCommandTimeout(SqlCommandTimeout);

            // 3. Both payment records and both idempotency keys are persisted.
            var persistedPayments = await verificationContext.Payments
                .AsNoTracking()
                .Where(payment => payment.CustomerId == customer.UserId)
                .ToListAsync(overallCts.Token);
            Assert.Equal(2, persistedPayments.Count);

            var persistedKeys = await verificationContext.IdempotencyKeys
                .AsNoTracking()
                .Where(key => key.Key == idempotencyKeyA || key.Key == idempotencyKeyB)
                .ToListAsync(overallCts.Token);
            Assert.Equal(2, persistedKeys.Count);
            Assert.Equal(2, persistedKeys.Select(key => key.PaymentId).Distinct().Count());

            // 1, 2 & 12 (persisted payments): states, rejection reason, fees, and totals.
            var completedPayment = Assert.Single(
                persistedPayments,
                payment => string.Equals(payment.State, PaymentStates.Completed, StringComparison.Ordinal));
            var rejectedPayment = Assert.Single(
                persistedPayments,
                payment => string.Equals(payment.State, PaymentStates.Rejected, StringComparison.Ordinal));

            Assert.Equal(completedAttempt.Outcome.Payment.PaymentId, completedPayment.Id);
            Assert.Equal(rejectedAttempt.Outcome.Payment.PaymentId, rejectedPayment.Id);

            Assert.Equal(PaymentAmount, completedPayment.Amount);
            Assert.Equal(FixedServiceFee, completedPayment.Fee);
            Assert.Equal(ExpectedPaymentTotal, completedPayment.Total);
            Assert.False(completedPayment.AwaitingReconciliation);

            Assert.Equal(PaymentAmount, rejectedPayment.Amount);
            Assert.Equal(FixedServiceFee, rejectedPayment.Fee);
            Assert.Equal(ExpectedPaymentTotal, rejectedPayment.Total);
            Assert.NotNull(rejectedPayment.RejectionReason);
            Assert.StartsWith("INSUFFICIENT_FUNDS:", rejectedPayment.RejectionReason, StringComparison.Ordinal);

            var historyEvents = await verificationContext.PaymentHistoryEvents
                .AsNoTracking()
                .Where(item => item.PaymentId == completedPayment.Id || item.PaymentId == rejectedPayment.Id)
                .OrderBy(item => item.At)
                .ToListAsync(overallCts.Token);

            var completedStates = historyEvents
                .Where(item => item.PaymentId == completedPayment.Id)
                .Select(item => item.ToState)
                .ToArray();
            Assert.Equal(
                [PaymentStates.Initiated, PaymentStates.FundsHeld, PaymentStates.SentToBiller, PaymentStates.Completed],
                completedStates);

            var rejectedEvent = Assert.Single(
                historyEvents,
                item => item.PaymentId == rejectedPayment.Id &&
                        string.Equals(item.ToState, PaymentStates.Rejected, StringComparison.Ordinal));
            Assert.Equal(PaymentStates.Initiated, rejectedEvent.FromState);
            Assert.Equal("INSUFFICIENT_FUNDS", rejectedEvent.ErrorCode);

            // 4 & 5. Final available balance is 20 EGP and held balance is 0 EGP.
            var verificationWalletService = new AccountsAndWalletService(
                new EfAccountsAndWalletRepository(verificationContext),
                new AuthenticatedActorContext(customer.UserId, "Customer"));
            var finalBalance = await verificationWalletService.GetWalletBalanceAsync(
                customer.UserId,
                overallCts.Token);
            Assert.Equal(ExpectedRemainingBalance, finalBalance.AvailableBalance);
            Assert.Equal(0m, finalBalance.HeldBalance);
            Assert.True(finalBalance.AvailableBalance >= 0m);
            Assert.Equal("EGP", finalBalance.Currency);

            // 6, 7 & 9 (funds holds): Exactly one hold exists, captured for the winner, none for the rejected payment.
            var paymentIds = new[] { completedPayment.Id, rejectedPayment.Id };
            var holdsForPayments = await verificationContext.FundsHolds
                .AsNoTracking()
                .Where(hold => paymentIds.Contains(hold.PaymentId))
                .ToListAsync(overallCts.Token);
            var holdsForWallet = await verificationContext.FundsHolds
                .AsNoTracking()
                .Where(hold => hold.WalletId == customer.WalletId)
                .ToListAsync(overallCts.Token);

            var capturedHold = Assert.Single(holdsForPayments);
            Assert.Single(holdsForWallet);
            Assert.Equal(completedPayment.Id, capturedHold.PaymentId);
            Assert.Equal(customer.WalletId, capturedHold.WalletId);
            Assert.Equal(ExpectedPaymentTotal, capturedHold.Amount);
            Assert.Equal("CAPTURED", capturedHold.Status);
            Assert.DoesNotContain(holdsForWallet, hold => hold.PaymentId == rejectedPayment.Id);

            // 8, 9 & 11 (ledger entries): Exact initial CREDIT + one HOLD + one CAPTURE for winner; none for loser.
            var walletEntries = await verificationContext.LedgerEntries
                .AsNoTracking()
                .Where(entry => entry.WalletId == customer.WalletId)
                .ToListAsync(overallCts.Token);
            Assert.Equal(3, walletEntries.Count);

            var creditEntry = Assert.Single(walletEntries, entry => entry.Type == "CREDIT");
            Assert.Equal(InitialWalletBalance, creditEntry.Amount);
            Assert.Equal("EGP", creditEntry.Currency);

            var holdEntry = Assert.Single(walletEntries, entry => entry.Type == "HOLD");
            Assert.Equal(ExpectedPaymentTotal, holdEntry.Amount);
            Assert.Equal("EGP", holdEntry.Currency);
            Assert.Equal(customer.WalletId, holdEntry.WalletId);
            Assert.Equal(completedPayment.Id, holdEntry.PaymentId);
            Assert.Equal(capturedHold.Id, holdEntry.HoldId);

            var captureEntry = Assert.Single(walletEntries, entry => entry.Type == "CAPTURE");
            Assert.Equal(ExpectedPaymentTotal, captureEntry.Amount);
            Assert.Equal("EGP", captureEntry.Currency);
            Assert.Equal(customer.WalletId, captureEntry.WalletId);
            Assert.Equal(completedPayment.Id, captureEntry.PaymentId);
            Assert.Equal(capturedHold.Id, captureEntry.HoldId);

            Assert.DoesNotContain(walletEntries, entry => entry.Type is "RELEASE" or "DEBIT");
            Assert.DoesNotContain(walletEntries, entry => entry.PaymentId == rejectedPayment.Id);
            Assert.Equal(
                0,
                await verificationContext.LedgerEntries
                    .AsNoTracking()
                    .CountAsync(entry => entry.PaymentId == rejectedPayment.Id, overallCts.Token));

            // 10. External biller adapter invoked exactly once for the winning payment.
            Assert.Equal(1, billerAdapter.InvocationCount);
            var dispatchedRequest = Assert.Single(billerAdapter.Requests);
            Assert.Equal(completedPayment.Id, dispatchedRequest.PaymentId);
            Assert.Equal(completedPayment.Reference, dispatchedRequest.Reference);
            Assert.Equal(catalog.ServiceId, dispatchedRequest.ServiceId);
            Assert.Equal(AdapterKey, dispatchedRequest.AdapterKey);
            Assert.Equal(PaymentAmount, dispatchedRequest.Amount);
            Assert.Equal(ExpectedPaymentTotal, dispatchedRequest.Total);
            Assert.Equal("EGP", dispatchedRequest.Currency);

            // 13. Wallet audit records are consistent with the HOLD and CAPTURE operations.
            var systemUser = await verificationContext.Users
                .AsNoTracking()
                .SingleAsync(user => user.Role == "System", overallCts.Token);

            var holdAudits = await verificationContext.AuditLogEntries
                .AsNoTracking()
                .Where(entry => entry.EntityType == "FundsHold")
                .OrderBy(entry => entry.At)
                .ToListAsync(overallCts.Token);
            Assert.Equal(2, holdAudits.Count);

            var heldAudit = Assert.Single(holdAudits, entry => entry.Action == "FundsHeld");
            Assert.Equal(capturedHold.Id, heldAudit.EntityId);
            Assert.Equal("SYSTEM", heldAudit.ActorType);
            Assert.Equal(systemUser.Id, heldAudit.ActorUserId);
            Assert.Null(heldAudit.OldValue);
            Assert.NotNull(heldAudit.NewValue);
            Assert.Contains(holdEntry.Id.ToString(), heldAudit.NewValue, StringComparison.OrdinalIgnoreCase);

            var capturedAudit = Assert.Single(holdAudits, entry => entry.Action == "FundsCaptured");
            Assert.Equal(capturedHold.Id, capturedAudit.EntityId);
            Assert.Equal("SYSTEM", capturedAudit.ActorType);
            Assert.Equal(systemUser.Id, capturedAudit.ActorUserId);
            Assert.Equal("ACTIVE", capturedAudit.OldValue);
            Assert.NotNull(capturedAudit.NewValue);
            Assert.Contains(captureEntry.Id.ToString(), capturedAudit.NewValue, StringComparison.OrdinalIgnoreCase);

            Assert.Equal(
                0,
                await verificationContext.AuditLogEntries
                    .AsNoTracking()
                    .CountAsync(entry => entry.Action == "FundsReleased", overallCts.Token));
        }
        finally
        {
            diagnostics.WriteSummaryTo(_output);
        }
    }

    private static async Task DrainConcurrentTasksSafelyAsync(
        Task<PaymentAttempt>[] tasks,
        DiagnosticRecorder diagnostics)
    {
        try
        {
            await Task.WhenAll(tasks).WaitAsync(CleanupDrainTimeout);
            diagnostics.Record("Test", "Concurrent request tasks drained cleanly before database cleanup.");
        }
        catch (Exception drainException)
        {
            diagnostics.Record(
                "Test",
                $"Concurrent request drain did not finish within {CleanupDrainTimeout.TotalSeconds:0}s: {FormatExceptionChain(drainException)}");
        }
    }

    private static ServiceProvider BuildProductionServiceProvider(
        string testDatabaseConnectionString,
        Guid authenticatedCustomerId,
        IPaymentBillerAdapter billerAdapter,
        DiagnosticRecorder diagnostics)
    {
        var services = new ServiceCollection();
        services.AddLogging();

        services.AddScoped<ScopedRequestLabel>();
        services.AddScoped(provider =>
        {
            var label = provider.GetRequiredService<ScopedRequestLabel>();
            var options = new DbContextOptionsBuilder<PayLinkDbContext>()
                .UseSqlServer(
                    testDatabaseConnectionString,
                    sql => sql.CommandTimeout((int)SqlCommandTimeout.TotalSeconds))
                .AddInterceptors(
                    new DiagnosticDbCommandInterceptor(label, diagnostics),
                    new DiagnosticDbTransactionInterceptor(label, diagnostics))
                .Options;
            return new PayLinkDbContext(options);
        });

        // Accounts and Wallet (Person 1)
        services.AddScoped<IAccountsAndWalletRepository, EfAccountsAndWalletRepository>();
        services.AddScoped<IAccountsAndWalletService, AccountsAndWalletService>();
        services.AddScoped(_ => new PaymentActorContext(
            new AuthenticatedActorContext(authenticatedCustomerId, "Customer")));
        services.AddScoped<IAccountsAndWalletActorContext>(provider =>
            provider.GetRequiredService<PaymentActorContext>());
        services.AddScoped<IPaymentActorScopeFactory>(provider =>
            provider.GetRequiredService<PaymentActorContext>());

        // Fees and Commissions (Person 1)
        services.Configure<FeesAndCommissionsOptions>(_ => { });
        services.AddScoped<IFeesAndCommissionsRepository, EfFeesAndCommissionsRepository>();
        services.AddScoped<IFeesAndCommissionsService, FeesAndCommissionsService>();
        services.AddScoped<IFeeCalculationStrategy, FixedFeeStrategy>();
        services.AddScoped<IFeeCalculationStrategy, PercentageFeeStrategy>();
        services.AddScoped<IFeeCalculationStrategy, TieredFeeStrategy>();
        services.AddScoped<IFeeCalculationStrategy, PromotionalFeeStrategy>();
        services.AddScoped<INotificationService, NotificationService>();

        // Fraud Check Chain (Person 3)
        services.AddScoped<IFraudCheck, BlockedAccountFraudCheck>();
        services.AddScoped<IFraudCheck, DailyLimitFraudCheck>();
        services.AddScoped<IFraudCheck, VelocityFraudCheck>();
        services.AddScoped<IFraudCheckChain, FraudCheckChain>();

        // Notifications (Person 4) - real service without external senders (matches PaymentExecutionPipelineTests)
        services.AddScoped<INotificationService, NotificationService>();

        // Payment Processing Pipeline (Person 3)
        services.AddLogging();
        services.Configure<PaymentsOptions>(_ => { });
        services.AddSingleton(billerAdapter);
        services.AddScoped<IBillerAdapterRegistry, BillerAdapterRegistry>();
        services.AddScoped<IPaymentSystemActorProvider, PaymentSystemActorProvider>();
        services.AddScoped<ICustomerInputValidator, CustomerInputValidator>();
        services.AddScoped<IPaymentExecutionPipeline, PaymentExecutionPipeline>();
        services.AddScoped<IPaymentProcessingService, PaymentProcessingService>();

        services.AddSingleton(TimeProvider.System);

        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        });
    }

    private static async Task<CustomerWalletFixture> SeedCustomerWithBalanceAsync(
        PayLinkDbContext context,
        decimal initialBalance,
        CancellationToken cancellationToken)
    {
        var userId = Guid.NewGuid();
        var accountId = Guid.NewGuid();
        var walletId = Guid.NewGuid();
        var now = DateTime.UtcNow;

        context.Users.Add(new User
        {
            Id = userId,
            Name = $"Hard Case 4 customer {userId:N}",
            Role = "Customer",
            PasswordHash = "test-hash",
            CreatedAt = now
        });
        context.Customers.Add(new Customer
        {
            UserId = userId,
            VerificationLevel = "Basic",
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
        context.LedgerEntries.Add(new LedgerEntry
        {
            Id = Guid.NewGuid(),
            WalletId = walletId,
            Type = "CREDIT",
            Amount = initialBalance,
            Currency = "EGP",
            Reason = "Initial wallet funding for production Hard Case 4 test.",
            CreatedAt = now
        });

        await context.SaveChangesAsync(cancellationToken);
        return new CustomerWalletFixture(userId, accountId, walletId);
    }

    private static async Task<BillerCatalogFixture> SeedBillableServiceWithFixedFeeAsync(
        PayLinkDbContext context,
        decimal fixedFee,
        CancellationToken cancellationToken)
    {
        var billerId = Guid.NewGuid();
        var serviceId = Guid.NewGuid();

        context.Billers.Add(new Biller
        {
            Id = billerId,
            Code = $"PHC4-{billerId:N}",
            Name = $"Production Hard Case 4 biller {billerId:N}",
            ServiceType = "Electricity",
            Protocol = "REST",
            Status = "ACTIVE",
            AdapterKey = AdapterKey
        });
        context.BillerServices.Add(new BillerService
        {
            Id = serviceId,
            BillerId = billerId,
            Name = $"Production Hard Case 4 service {serviceId:N}",
            MinAmount = 1m,
            MaxAmount = 10_000m,
            Status = "ACTIVE"
        });
        context.FeeRules.Add(new FeeRule
        {
            Id = Guid.NewGuid(),
            ServiceId = serviceId,
            Type = FeeRuleType.Fixed.ToString(),
            Value = fixedFee,
            MinFee = 0m,
            Tiers = "[]"
        });

        await context.SaveChangesAsync(cancellationToken);
        return new BillerCatalogFixture(billerId, serviceId);
    }

    private static string SanitizeSqlTemplate(string? commandText)
    {
        if (string.IsNullOrWhiteSpace(commandText))
        {
            return "<empty>";
        }

        // Log only the parameterized SQL structure; parameter values are never read or printed.
        var collapsed = string.Join(
            ' ',
            commandText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return collapsed.Length <= 220 ? collapsed : collapsed[..220] + "...";
    }

    private static string FormatExceptionChain(Exception exception)
    {
        var builder = new StringBuilder();
        var depth = 0;
        for (var current = exception; current is not null && depth < 8; current = current.InnerException, depth++)
        {
            if (depth > 0)
            {
                builder.Append(" -> ");
            }

            builder.Append(current.GetType().Name);
            if (current is SqlException sqlException)
            {
                var errorNumbers = string.Join(
                    ",",
                    sqlException.Errors.Cast<SqlError>().Select(error => error.Number));
                builder.Append($"(SqlErrors=[{errorNumbers}])");
            }

            builder.Append(": ").Append(current.Message);
        }

        return builder.ToString();
    }

    private sealed record CustomerWalletFixture(Guid UserId, Guid AccountId, Guid WalletId);

    private sealed record BillerCatalogFixture(Guid BillerId, Guid ServiceId);

    private sealed record PaymentAttempt(
        string RequestLabel,
        string IdempotencyKey,
        CreatePaymentOutcome? Outcome,
        Exception? Failure);

    private sealed class ScopedRequestLabel
    {
        public string Label { get; set; } = "Unassigned";
    }

    private sealed class AuthenticatedActorContext(Guid userId, string role) : IAccountsAndWalletActorContext
    {
        public bool IsAuthenticated => true;

        public Guid? UserId => userId;

        public string? Role => role;
    }

    private sealed class DiagnosticRecorder
    {
        private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
        private readonly ConcurrentQueue<string> _entries = new();
        private readonly ConcurrentDictionary<string, string> _lastCompleted = new(StringComparer.Ordinal);

        public void Record(string source, string message, bool markCompleted = true)
        {
            var timestampMs = _stopwatch.ElapsedMilliseconds;
            var line = $"[+{timestampMs,6} ms] [{source}] {message}";
            _entries.Enqueue(line);
            if (markCompleted)
            {
                _lastCompleted[source] = line;
            }
        }

        public void WriteSummaryTo(ITestOutputHelper output)
        {
            output.WriteLine("=== Production Hard Case 4 Diagnostic Timeline ===");
            foreach (var entry in _entries)
            {
                output.WriteLine(entry);
            }

            output.WriteLine("=== Last Completed Operation Per Request ===");
            foreach (var pair in _lastCompleted.OrderBy(item => item.Key, StringComparer.Ordinal))
            {
                output.WriteLine($"{pair.Key}: {pair.Value}");
            }
        }
    }

    private sealed class DiagnosticDbCommandInterceptor(
        ScopedRequestLabel requestLabel,
        DiagnosticRecorder diagnostics) : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            diagnostics.Record(
                requestLabel.Label,
                $"SQL Reader START [{eventData.CommandId:N}]: {SanitizeSqlTemplate(command.CommandText)}",
                markCompleted: false);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command,
            CommandExecutedEventData eventData,
            DbDataReader result,
            CancellationToken cancellationToken = default)
        {
            diagnostics.Record(
                requestLabel.Label,
                $"SQL Reader DONE [{eventData.CommandId:N}] ({eventData.Duration.TotalMilliseconds:F1} ms): {SanitizeSqlTemplate(command.CommandText)}");
            return base.ReaderExecutedAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            diagnostics.Record(
                requestLabel.Label,
                $"SQL NonQuery START [{eventData.CommandId:N}]: {SanitizeSqlTemplate(command.CommandText)}",
                markCompleted: false);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<int> NonQueryExecutedAsync(
            DbCommand command,
            CommandExecutedEventData eventData,
            int result,
            CancellationToken cancellationToken = default)
        {
            diagnostics.Record(
                requestLabel.Label,
                $"SQL NonQuery DONE [{eventData.CommandId:N}] ({eventData.Duration.TotalMilliseconds:F1} ms, rows={result}): {SanitizeSqlTemplate(command.CommandText)}");
            return base.NonQueryExecutedAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<object> result,
            CancellationToken cancellationToken = default)
        {
            diagnostics.Record(
                requestLabel.Label,
                $"SQL Scalar START [{eventData.CommandId:N}]: {SanitizeSqlTemplate(command.CommandText)}",
                markCompleted: false);
            return base.ScalarExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<object?> ScalarExecutedAsync(
            DbCommand command,
            CommandExecutedEventData eventData,
            object? result,
            CancellationToken cancellationToken = default)
        {
            diagnostics.Record(
                requestLabel.Label,
                $"SQL Scalar DONE [{eventData.CommandId:N}] ({eventData.Duration.TotalMilliseconds:F1} ms): {SanitizeSqlTemplate(command.CommandText)}");
            return base.ScalarExecutedAsync(command, eventData, result, cancellationToken);
        }

        public override Task CommandFailedAsync(
            DbCommand command,
            CommandErrorEventData eventData,
            CancellationToken cancellationToken = default)
        {
            diagnostics.Record(
                requestLabel.Label,
                $"SQL FAILED [{eventData.CommandId:N}] ({eventData.Duration.TotalMilliseconds:F1} ms): {SanitizeSqlTemplate(command.CommandText)} | {FormatExceptionChain(eventData.Exception)}",
                markCompleted: false);
            return base.CommandFailedAsync(command, eventData, cancellationToken);
        }

        public override Task CommandCanceledAsync(
            DbCommand command,
            CommandEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            diagnostics.Record(
                requestLabel.Label,
                $"SQL CANCELED [{eventData.CommandId:N}] ({eventData.Duration.TotalMilliseconds:F1} ms): {SanitizeSqlTemplate(command.CommandText)}",
                markCompleted: false);
            return base.CommandCanceledAsync(command, eventData, cancellationToken);
        }
    }

    private sealed class DiagnosticDbTransactionInterceptor(
        ScopedRequestLabel requestLabel,
        DiagnosticRecorder diagnostics) : DbTransactionInterceptor
    {
        public override ValueTask<DbTransaction> TransactionStartedAsync(
            DbConnection connection,
            TransactionEndEventData eventData,
            DbTransaction result,
            CancellationToken cancellationToken = default)
        {
            diagnostics.Record(
                requestLabel.Label,
                $"TX STARTED [{eventData.TransactionId:N}] Isolation={result.IsolationLevel}");
            return base.TransactionStartedAsync(connection, eventData, result, cancellationToken);
        }

        public override Task TransactionCommittedAsync(
            DbTransaction transaction,
            TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            diagnostics.Record(
                requestLabel.Label,
                $"TX COMMITTED [{eventData.TransactionId:N}] ({eventData.Duration.TotalMilliseconds:F1} ms)");
            return base.TransactionCommittedAsync(transaction, eventData, cancellationToken);
        }

        public override Task TransactionRolledBackAsync(
            DbTransaction transaction,
            TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            diagnostics.Record(
                requestLabel.Label,
                $"TX ROLLED BACK [{eventData.TransactionId:N}] ({eventData.Duration.TotalMilliseconds:F1} ms)");
            return base.TransactionRolledBackAsync(transaction, eventData, cancellationToken);
        }

        public override Task TransactionFailedAsync(
            DbTransaction transaction,
            TransactionErrorEventData eventData,
            CancellationToken cancellationToken = default)
        {
            diagnostics.Record(
                requestLabel.Label,
                $"TX FAILED [{eventData.TransactionId:N}] ({eventData.Duration.TotalMilliseconds:F1} ms): {FormatExceptionChain(eventData.Exception)}",
                markCompleted: false);
            return base.TransactionFailedAsync(transaction, eventData, cancellationToken);
        }
    }

    private sealed class RecordingSuccessBillerAdapter(
        string adapterKey,
        DiagnosticRecorder diagnostics) : IPaymentBillerAdapter
    {
        private readonly ConcurrentQueue<BillerDispatchRequest> _requests = new();
        private int _invocationCount;

        public int InvocationCount => Volatile.Read(ref _invocationCount);

        public IReadOnlyCollection<BillerDispatchRequest> Requests => _requests.ToArray();

        public bool CanHandle(string candidateKey) =>
            string.Equals(candidateKey, adapterKey, StringComparison.OrdinalIgnoreCase);

        public Task<BillerDispatchResult> SendAsync(
            BillerDispatchRequest request,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            cancellationToken.ThrowIfCancellationRequested();

            var count = Interlocked.Increment(ref _invocationCount);
            _requests.Enqueue(request);
            diagnostics.Record(
                "BillerAdapter",
                $"SendAsync invoked (#{count}) for PaymentId={request.PaymentId}, Amount={request.Amount}, Total={request.Total}, Currency={request.Currency}.");

            return Task.FromResult(BillerDispatchResult.Succeeded(
                $"HC4-PROV-{request.Reference}",
                "Deterministic test biller confirmed the payment."));
        }
    }

    private sealed class AsyncStartGate(
        int participants,
        TimeSpan timeout,
        DiagnosticRecorder diagnostics)
    {
        private readonly TaskCompletionSource<bool> _allReady =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _arrivals;

        public async Task SignalAndWaitAsync(string requestLabel, CancellationToken cancellationToken)
        {
            var arrival = Interlocked.Increment(ref _arrivals);
            diagnostics.Record(requestLabel, $"AsyncStartGate ENTER ({arrival}/{participants}).");

            if (arrival == participants)
            {
                _allReady.TrySetResult(true);
            }

            await _allReady.Task.WaitAsync(timeout, cancellationToken);
            diagnostics.Record(requestLabel, "AsyncStartGate EXIT.");
        }
    }
}
