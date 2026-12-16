using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PayLink.Api.Data;
using PayLink.Api.Modules.AccountsAndWallet.Application.DTOs;
using PayLink.Api.Modules.AccountsAndWallet.Application.Interfaces;
using PayLink.Api.Modules.AccountsAndWallet.Application.Services;
using PayLink.Api.Modules.AccountsAndWallet.Domain;
using PayLink.Api.Modules.AccountsAndWallet.Infrastructure.Persistence;
using PayLink.Api.Modules.BillerIntegration.Application.DTOs;
using PayLink.Api.Modules.BillerIntegration.Application.Interfaces;
using PayLink.Api.Modules.BillerIntegration.Infrastructure.Adapters;
using PayLink.Api.Modules.BillerIntegration.Infrastructure.Callbacks;
using PayLink.Api.Modules.BillerIntegration.Presentation;
using PayLink.Api.Modules.FeesAndCommissions.Application.Configuration;
using PayLink.Api.Modules.FeesAndCommissions.Application.DTOs;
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
using PayLink.Api.Modules.Payments.Domain.Fraud;
using PayLink.Api.Modules.Payments.Infrastructure;
using PayLink.Api.Modules.Payments.Infrastructure.Security;
using IntegrationBillerAdapter = PayLink.Api.Modules.BillerIntegration.Application.Interfaces.IBillerAdapter;
using PaymentAdapterInterface = PayLink.Api.Modules.Payments.Application.Interfaces.IBillerAdapter;

namespace PayLink.Tests;

public sealed class Batch2FinancialAndPipelineRegressionTests
{
    // -------------------------------------------------------------------------
    // Task 1 — Direct payment inputs & required-field validation
    // -------------------------------------------------------------------------

    [Fact]
    public async Task Direct_payment_persists_biller_inputs_and_dispatches_to_real_topupnet_adapter()
    {
        await using var env = await TestEnvironment.CreateAsync(adapterKey: "topupnet");
        string? capturedBody = null;
        using var handler = new StubHttpMessageHandler((req, _) =>
        {
            capturedBody = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            using var doc = JsonDocument.Parse(capturedBody);
            var clientRef = doc.RootElement.GetProperty("clientReference").GetString()!;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Accepted)
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(new
                    {
                        status = "accepted",
                        clientReference = clientRef,
                        providerReference = "topup-prov-001"
                    }),
                    Encoding.UTF8,
                    "application/json")
            });
        });

        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://topupnet.test") };
        var realTopUpNet = new TopUpNetAdapter(httpClient, "http://paylink.test/api/biller-callbacks/topupnet");
        var paymentAdapter = new PaymentBillerAdapter(new BillerAdapterFactory([realTopUpNet]));

        var outcome = await env.CreatePaymentAsync(
            paymentAdapter,
            new CreatePaymentRequest(
                env.CustomerId,
                env.ServiceId,
                50.00m,
                $"topup-direct-{Guid.NewGuid():N}",
                BillerInputs: new Dictionary<string, string> { ["phoneNumber"] = " 01012345678 " }));

        Assert.False(outcome.IsReplay);
        Assert.Equal(PaymentStates.SentToBiller, outcome.Payment.State);
        Assert.NotNull(capturedBody);
        using var sentJson = JsonDocument.Parse(capturedBody!);
        Assert.Equal("01012345678", sentJson.RootElement.GetProperty("phoneNumber").GetString());
        Assert.Equal("50.00", sentJson.RootElement.GetProperty("amount").GetString());

        await using var verify = env.NewContext();
        var payment = await verify.Payments.AsNoTracking().SingleAsync(p => p.Id == outcome.Payment.PaymentId);
        Assert.Equal("{\"phoneNumber\":\"01012345678\"}", payment.BillerInputsJson);
        Assert.Equal("topup-prov-001", payment.ProviderReference);
        var hold = await verify.FundsHolds.AsNoTracking().SingleAsync(h => h.PaymentId == payment.Id);
        Assert.Equal("ACTIVE", hold.Status);
    }

    [Fact]
    public async Task Direct_payment_rejects_missing_or_invalid_required_fields_before_holding_funds()
    {
        await using var env = await TestEnvironment.CreateAsync(adapterKey: "topupnet");
        await using (var setup = env.NewContext())
        {
            setup.RequiredFields.Add(new RequiredField
            {
                Id = Guid.NewGuid(),
                ServiceId = env.ServiceId,
                Label = "phoneNumber",
                Type = "Number",
                ValidationRule = "Required Digits only exactly 11 digits"
            });
            await setup.SaveChangesAsync();
        }

        var adapter = new TrackingBillerAdapter("topupnet");
        var missingOutcome = await env.CreatePaymentAsync(
            adapter,
            new CreatePaymentRequest(
                env.CustomerId,
                env.ServiceId,
                50.00m,
                $"missing-field-{Guid.NewGuid():N}"));

        Assert.Equal(PaymentStates.Rejected, missingOutcome.Payment.State);
        Assert.Equal(0, adapter.SendCount);

        var badFormatOutcome = await env.CreatePaymentAsync(
            adapter,
            new CreatePaymentRequest(
                env.CustomerId,
                env.ServiceId,
                50.00m,
                $"bad-field-{Guid.NewGuid():N}",
                BillerInputs: new Dictionary<string, string> { ["phoneNumber"] = "12345" }));

        Assert.Equal(PaymentStates.Rejected, badFormatOutcome.Payment.State);
        Assert.Equal(0, adapter.SendCount);

        await using var verify = env.NewContext();
        Assert.Equal(0, await verify.FundsHolds.CountAsync());
        var persistedMissing = await verify.Payments.AsNoTracking()
            .SingleAsync(p => p.Id == missingOutcome.Payment.PaymentId);
        Assert.Contains("INVALID_BILLER_INPUTS", persistedMissing.RejectionReason ?? string.Empty);
    }

    [Fact]
    public async Task Inquiry_payment_rejects_conflicting_direct_inputs_and_preserves_idempotency_fingerprint()
    {
        await using var env = await TestEnvironment.CreateAsync(adapterKey: "electroco");
        var inquiryId = Guid.NewGuid();
        await using (var setup = env.NewContext())
        {
            setup.BillInquiries.Add(new BillInquiry
            {
                Id = inquiryId,
                ServiceId = env.ServiceId,
                CustomerId = env.CustomerId,
                FieldValues = "{\"meterNumber\":\"M-100\"}",
                AmountDue = 100m,
                Fee = 2.50m,
                Total = 102.50m,
                CreatedAt = env.Clock.GetUtcNow().UtcDateTime,
                ExpiresAtUtc = env.Clock.GetUtcNow().AddMinutes(10).UtcDateTime
            });
            await setup.SaveChangesAsync();
        }

        var adapter = new TrackingBillerAdapter("electroco");
        // Conflicting direct input must be rejected before creating any payment.
        await Assert.ThrowsAsync<ArgumentException>(() => env.CreatePaymentAsync(
            adapter,
            new CreatePaymentRequest(
                env.CustomerId,
                env.ServiceId,
                100m,
                "inquiry-conflict-key",
                InquiryId: inquiryId,
                BillerInputs: new Dictionary<string, string> { ["meterNumber"] = "M-999" })));
        Assert.Equal(0, adapter.SendCount);

        // Matching direct input with same idempotency key succeeds and replays cleanly.
        var key = $"inquiry-ok-{Guid.NewGuid():N}";
        var first = await env.CreatePaymentAsync(
            adapter,
            new CreatePaymentRequest(
                env.CustomerId,
                env.ServiceId,
                100m,
                key,
                InquiryId: inquiryId,
                BillerInputs: new Dictionary<string, string> { ["meterNumber"] = "M-100" }));
        var replay = await env.CreatePaymentAsync(
            adapter,
            new CreatePaymentRequest(
                env.CustomerId,
                env.ServiceId,
                100m,
                key,
                BillerInputs: new Dictionary<string, string> { ["meterNumber"] = "M-100" }));

        Assert.False(first.IsReplay);
        Assert.True(replay.IsReplay);
        Assert.Equal(first.Payment.PaymentId, replay.Payment.PaymentId);
        Assert.Equal(1, adapter.SendCount);
        Assert.Equal("M-100", adapter.LastSendRequest!.Inputs["meterNumber"]);
    }

    // -------------------------------------------------------------------------
    // Task 2 — Agent commission correctness, isolation & durable recovery
    // -------------------------------------------------------------------------

    [Fact]
    public async Task RepairCompletedOutcomeAsync_credits_missing_commission_when_hold_already_captured()
    {
        await using var env = await TestEnvironment.CreateAsync(adapterKey: "electroco", seedAgentWallet: false);
        var adapter = new TrackingBillerAdapter("electroco");
        var logger = new ListLogger<PaymentExecutionPipeline>();

        // 1. Agent wallet is missing during initial completion -> payment STILL completes & captures,
        //    commission failure is logged (sanitized) without rolling back customer payment.
        var outcome = await env.CreatePaymentAsync(
            adapter,
            new CreatePaymentRequest(
                env.CustomerId,
                env.ServiceId,
                100m,
                $"comm-repair-{Guid.NewGuid():N}",
                AgentId: env.AgentId),
            pipelineLogger: logger);

        Assert.Equal(PaymentStates.Completed, outcome.Payment.State);
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("commission", StringComparison.OrdinalIgnoreCase));

        await using (var check = env.NewContext())
        {
            var hold = await check.FundsHolds.SingleAsync(h => h.PaymentId == outcome.Payment.PaymentId);
            Assert.Equal("CAPTURED", hold.Status);
            Assert.Equal(0, await check.AgentCommissions.CountAsync(c => c.PaymentId == outcome.Payment.PaymentId));
        }

        // 2. Provision the missing agent wallet, then run durable recovery (RepairPendingAgentCommissionsAsync).
        await env.SeedAgentWalletAsync();
        var repairedCount = await env.RunCommissionRecoveryAsync();
        Assert.Equal(1, repairedCount);

        // 3. Running recovery again must be idempotent (0 new credits).
        var secondRunCount = await env.RunCommissionRecoveryAsync();
        Assert.Equal(0, secondRunCount);

        await using var verify = env.NewContext();
        var commission = await verify.AgentCommissions.SingleAsync(c => c.PaymentId == outcome.Payment.PaymentId);
        Assert.Equal(1.00m, commission.Amount); // 40% of 2.50 fixed fee
        Assert.Equal(1, await verify.LedgerEntries.CountAsync(l => l.PaymentId == outcome.Payment.PaymentId && l.Type == "COMMISSION"));
    }

    [Fact]
    public async Task TopUpNet_callback_isolates_commission_failure_and_recovers_without_duplicate_callback()
    {
        await using var env = await TestEnvironment.CreateAsync(adapterKey: "topupnet", seedAgentWallet: false);
        var adapter = new TrackingBillerAdapter("topupnet", sendResult: BillerDispatchResult.Pending("Accepted", "topup-ref-1"));

        var outcome = await env.CreatePaymentAsync(
            adapter,
            new CreatePaymentRequest(
                env.CustomerId,
                env.ServiceId,
                100m,
                $"topup-comm-{Guid.NewGuid():N}",
                AgentId: env.AgentId,
                BillerInputs: new Dictionary<string, string> { ["phoneNumber"] = "01099887766" }));

        Assert.Equal(PaymentStates.SentToBiller, outcome.Payment.State);

        var handoffLogger = new ListLogger<TopUpNetCallbackHandoff>();
        await env.ProcessTopUpNetCallbackAsync(
            new NormalizedBillerCallback(
                "evt-comm-iso-1",
                outcome.Payment.Reference,
                "topup-ref-1",
                NormalizedBillerCallbackOutcome.Succeeded,
                null,
                "Success",
                env.Clock.GetUtcNow()),
            handoffLogger);

        // Payment MUST stay Completed & CAPTURED even though agent wallet was missing.
        await using (var afterCb = env.NewContext())
        {
            var payment = await afterCb.Payments.SingleAsync(p => p.Id == outcome.Payment.PaymentId);
            Assert.Equal(PaymentStates.Completed, payment.State);
            var hold = await afterCb.FundsHolds.SingleAsync(h => h.PaymentId == payment.Id);
            Assert.Equal("CAPTURED", hold.Status);
            Assert.Equal(0, await afterCb.AgentCommissions.CountAsync(c => c.PaymentId == payment.Id));
        }

        Assert.Contains(handoffLogger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("commission", StringComparison.OrdinalIgnoreCase));

        // Now create agent wallet and recover WITHOUT sending another callback!
        await env.SeedAgentWalletAsync();
        Assert.Equal(1, await env.RunCommissionRecoveryAsync());
        Assert.Equal(0, await env.RunCommissionRecoveryAsync());

        await using var verify = env.NewContext();
        var commission = await verify.AgentCommissions.SingleAsync(c => c.PaymentId == outcome.Payment.PaymentId);
        Assert.Equal(1.00m, commission.Amount);
    }

    // -------------------------------------------------------------------------
    // Task 3 — Status-query retries, custom schedule, disabled biller & Pending
    // -------------------------------------------------------------------------

    [Fact]
    public async Task Retry_queries_status_instead_of_resubmitting_honors_options_pending_and_disabled_biller()
    {
        var customOptions = new PaymentsOptions
        {
            MaxRetryAttempts = 2,
            RetryDelayMinutes = [2, 7]
        };
        await using var env = await TestEnvironment.CreateAsync(adapterKey: "electroco", paymentsOptions: customOptions);

        var statusSequence = new Queue<BillerDispatchResult>(
        [
            BillerDispatchResult.Pending("Still processing at biller", "ECO-PROV-1"),
            BillerDispatchResult.Succeeded("ECO-PROV-1", "Confirmed on second status query")
        ]);
        var adapter = new TrackingBillerAdapter(
            "electroco",
            sendResult: BillerDispatchResult.Unknown("BILLER_TIMEOUT", "Timed out"),
            queryHandler: _ => statusSequence.Dequeue());

        var outcome = await env.CreatePaymentAsync(
            adapter,
            new CreatePaymentRequest(
                env.CustomerId,
                env.ServiceId,
                100m,
                $"retry-status-{Guid.NewGuid():N}",
                BillerInputs: new Dictionary<string, string> { ["meterNumber"] = "M-200" }));

        Assert.Equal(PaymentStates.Unknown, outcome.Payment.State);
        Assert.Equal(1, adapter.SendCount);
        Assert.Equal(0, adapter.QueryCount);

        // Disable BOTH biller and service while payment is Unknown — in-flight retries MUST continue!
        await using (var disableDb = env.NewContext())
        {
            var biller = await disableDb.Billers.SingleAsync(b => b.Id == env.BillerId);
            var service = await disableDb.BillerServices.SingleAsync(s => s.Id == env.ServiceId);
            biller.Status = "Inactive";
            service.Status = "Inactive";
            await disableDb.SaveChangesAsync();
        }

        // First retry scheduled at +2 minutes (from custom PaymentsOptions).
        RetryAttempt attempt1;
        await using (var db1 = env.NewContext())
        {
            attempt1 = await db1.RetryAttempts.SingleAsync(r => r.PaymentId == outcome.Payment.PaymentId);
            Assert.Equal(1, attempt1.AttemptNo);
            Assert.Equal(env.Clock.GetUtcNow().UtcDateTime.AddMinutes(2), attempt1.ScheduledAt);
        }

        env.Clock.Advance(TimeSpan.FromMinutes(2));
        await env.RunRetryAsync(adapter, attempt1.Id);

        // Pending outcome keeps payment Unknown, persists provider reference, schedules attempt 2 at +7 min!
        RetryAttempt attempt2;
        await using (var db2 = env.NewContext())
        {
            var payment = await db2.Payments.SingleAsync(p => p.Id == outcome.Payment.PaymentId);
            Assert.Equal(PaymentStates.Unknown, payment.State);
            Assert.False(payment.AwaitingReconciliation);
            Assert.Equal("ECO-PROV-1", payment.ProviderReference);
            attempt2 = await db2.RetryAttempts.SingleAsync(r => r.PaymentId == payment.Id && r.AttemptNo == 2);
            Assert.Equal(env.Clock.GetUtcNow().UtcDateTime.AddMinutes(7), attempt2.ScheduledAt);
        }

        // Second retry succeeds via status query (SendAsync still called ONLY once!).
        env.Clock.Advance(TimeSpan.FromMinutes(7));
        await env.RunRetryAsync(adapter, attempt2.Id);

        Assert.Equal(1, adapter.SendCount);
        Assert.Equal(2, adapter.QueryCount);
        Assert.Equal("ECO-PROV-1", adapter.LastQueryRequest!.ProviderReference);

        await using var verify = env.NewContext();
        var finalPayment = await verify.Payments.SingleAsync(p => p.Id == outcome.Payment.PaymentId);
        Assert.Equal(PaymentStates.Completed, finalPayment.State);
        var hold = await verify.FundsHolds.SingleAsync(h => h.PaymentId == finalPayment.Id);
        Assert.Equal("CAPTURED", hold.Status);
    }

    [Fact]
    public async Task Exhausted_pending_retries_mark_awaiting_reconciliation_without_auto_refund()
    {
        var options = new PaymentsOptions { MaxRetryAttempts = 1, RetryDelayMinutes = [1] };
        await using var env = await TestEnvironment.CreateAsync(adapterKey: "electroco", paymentsOptions: options);
        var adapter = new TrackingBillerAdapter(
            "electroco",
            sendResult: BillerDispatchResult.Unknown("BILLER_TIMEOUT", "Timed out"),
            queryHandler: _ => BillerDispatchResult.Pending("Still pending"));

        var outcome = await env.CreatePaymentAsync(
            adapter,
            new CreatePaymentRequest(env.CustomerId, env.ServiceId, 50m, $"exhaust-{Guid.NewGuid():N}"));

        Guid attemptId;
        await using (var db = env.NewContext())
        {
            attemptId = (await db.RetryAttempts.SingleAsync(r => r.PaymentId == outcome.Payment.PaymentId)).Id;
        }

        env.Clock.Advance(TimeSpan.FromMinutes(1));
        await env.RunRetryAsync(adapter, attemptId);

        await using var verify = env.NewContext();
        var payment = await verify.Payments.SingleAsync(p => p.Id == outcome.Payment.PaymentId);
        Assert.Equal(PaymentStates.Unknown, payment.State);
        Assert.True(payment.AwaitingReconciliation);
        var hold = await verify.FundsHolds.SingleAsync(h => h.PaymentId == payment.Id);
        Assert.Equal("ACTIVE", hold.Status);
    }

    [Fact]
    public async Task Real_adapters_query_payment_status_for_electroco_aquaco_and_topupnet()
    {
        var serviceId = Guid.NewGuid();

        // ElectroCo signed status query
        string? electroPath = null;
        string? electroSig = null;
        using var electroHandler = new StubHttpMessageHandler((req, _) =>
        {
            electroPath = req.RequestUri!.AbsolutePath;
            electroSig = req.Headers.GetValues("X-Signature").Single();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "{\"paymentStatus\":\"PENDING\",\"providerTransactionId\":\"ECO-ST-1\"}",
                    Encoding.UTF8,
                    "application/json")
            });
        });
        using var electroClient = new HttpClient(electroHandler) { BaseAddress = new Uri("http://electroco.test") };
        var electroAdapter = new ElectroCoAdapter(electroClient, new ElectroCoOptions { SigningSecret = new string('s', 32) });
        var electroStatus = await electroAdapter.QueryPaymentStatusAsync(
            new BillerPaymentStatusRequestDto(serviceId, "PL-E1", new Dictionary<string, string>(), "ECO-ST-1"));
        Assert.Equal("/api/v2/payments/status", electroPath);
        Assert.Equal(64, electroSig!.Length);
        Assert.Equal(BillerPaymentOutcome.Accepted, electroStatus.Outcome);

        // AquaCo SOAP status query
        string? aquaAction = null;
        using var aquaHandler = new StubHttpMessageHandler((req, _) =>
        {
            aquaAction = req.Headers.GetValues("SOAPAction").Single();
            const string xml = """
                <soap:Envelope xmlns:soap="http://schemas.xmlsoap.org/soap/envelope/">
                  <soap:Body>
                    <PaymentStatusResponse xmlns="http://paylink.local/aquaco">
                      <ResultCode>00</ResultCode>
                      <ResultText>Approved</ResultText>
                      <Reference>aqua-ref-99</Reference>
                    </PaymentStatusResponse>
                  </soap:Body>
                </soap:Envelope>
                """;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(xml, Encoding.UTF8, "text/xml")
            });
        });
        using var aquaClient = new HttpClient(aquaHandler) { BaseAddress = new Uri("http://aquaco.test") };
        var aquaAdapter = new AquaCoAdapter(aquaClient);
        var aquaStatus = await aquaAdapter.QueryPaymentStatusAsync(
            new BillerPaymentStatusRequestDto(serviceId, "PL-A1", new Dictionary<string, string> { ["accountNumber"] = "ACC-1" }, "aqua-ref-99"));
        Assert.Equal("\"urn:AquaCo/PaymentStatus\"", aquaAction);
        Assert.Equal(BillerPaymentOutcome.Succeeded, aquaStatus.Outcome);

        // TopUpNet GET status query
        string? topUpPath = null;
        using var topUpHandler = new StubHttpMessageHandler((req, _) =>
        {
            topUpPath = req.RequestUri!.AbsolutePath;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "{\"status\":\"failed\",\"clientReference\":\"PL-T1\",\"providerReference\":\"topup-1\",\"errorCode\":\"INSUFFICIENT_STOCK\",\"message\":\"Failed\"}",
                    Encoding.UTF8,
                    "application/json")
            });
        });
        using var topUpClient = new HttpClient(topUpHandler) { BaseAddress = new Uri("http://topupnet.test") };
        var topUpAdapter = new TopUpNetAdapter(topUpClient, "http://paylink.test/api/biller-callbacks/topupnet");
        var topUpStatus = await topUpAdapter.QueryPaymentStatusAsync(
            new BillerPaymentStatusRequestDto(serviceId, "PL-T1", new Dictionary<string, string>()));
        Assert.Equal("/api/v1/topups/PL-T1", topUpPath);
        Assert.Equal(BillerPaymentOutcome.Failed, topUpStatus.Outcome);
        Assert.Equal("INSUFFICIENT_STOCK", topUpStatus.ErrorCode);
    }

    // -------------------------------------------------------------------------
    // Task 4 — TopUpNet callback reliability (size limit, unknown ref, conflicts)
    // -------------------------------------------------------------------------

    [Fact]
    public async Task TopUpNet_callback_endpoint_rejects_oversized_payload_with_413()
    {
        var invoked = false;
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IBillerCallbackProcessor>(new DelegateCallbackProcessor(_ =>
        {
            invoked = true;
            return Task.FromResult(BillerCallbackProcessingResult.Processed);
        }));
        await using var app = builder.Build();
        app.MapBillerIntegrationCallbacks();
        await app.StartAsync();

        using var client = app.GetTestClient();
        var oversized = new byte[BillerIntegrationEndpoints.MaxCallbackBodyBytes + 128];
        Array.Fill(oversized, (byte)'a');
        using var response = await client.PostAsync("/api/biller-callbacks/topupnet", new ByteArrayContent(oversized));

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.False(invoked);
    }

    [Fact]
    public async Task TopUpNet_callback_processor_logs_sanitized_warnings_without_exposing_secrets()
    {
        const string secret = "super-secret-callback-key-do-not-log";
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["BillerIntegration:TopUpNet:CallbackSecret"] = secret
            })
            .Build();
        var logger = new ListLogger<TopUpNetCallbackProcessor>();
        var processor = new TopUpNetCallbackProcessor(
            config,
            new NoOpHandoff(),
            TimeProvider.System,
            logger);

        var badSignature = new string('f', 64);
        var result = await processor.ProcessAsync(new BillerCallbackProcessingRequest(
            DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(),
            badSignature,
            Encoding.UTF8.GetBytes("{\"secretPayload\":\"should-not-log\"}")));

        Assert.Equal(BillerCallbackProcessingResult.Invalid, result);
        Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, logger.Entries[0].Level);
        Assert.DoesNotContain(secret, logger.Entries[0].Message, StringComparison.Ordinal);
        Assert.DoesNotContain(badSignature, logger.Entries[0].Message, StringComparison.Ordinal);
        Assert.DoesNotContain("should-not-log", logger.Entries[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TopUpNet_callback_persists_unknown_reference_and_distinguishes_terminal_conflicts()
    {
        await using var env = await TestEnvironment.CreateAsync(adapterKey: "topupnet");

        // 1. Unknown payment reference -> persisted & audited without throwing.
        await env.ProcessTopUpNetCallbackAsync(new NormalizedBillerCallback(
            "evt-unknown-ref-1",
            "PL-DOES-NOT-EXIST",
            "topup-unk-1",
            NormalizedBillerCallbackOutcome.Succeeded,
            null,
            "Success",
            env.Clock.GetUtcNow()));

        // Duplicate unknown eventId is safely ignored.
        await env.ProcessTopUpNetCallbackAsync(new NormalizedBillerCallback(
            "evt-unknown-ref-1",
            "PL-DOES-NOT-EXIST",
            "topup-unk-1",
            NormalizedBillerCallbackOutcome.Succeeded,
            null,
            "Success",
            env.Clock.GetUtcNow()));

        await using (var checkUnknown = env.NewContext())
        {
            var cb = await checkUnknown.Callbacks.SingleAsync(c => c.ProviderEventId == "evt-unknown-ref-1");
            Assert.Null(cb.PaymentId);
            Assert.Equal("UNKNOWN_REFERENCE", cb.Outcome);
            var audit = await checkUnknown.AuditLogEntries.SingleAsync(a => a.Action == "UnknownCallbackReference" && a.EntityId == cb.Id);
            Assert.Equal("SYSTEM", audit.ActorType);
        }

        // 2. Settled Completed payment receives (a) harmless duplicate success event and (b) conflicting failed event.
        var adapter = new TrackingBillerAdapter("topupnet", sendResult: BillerDispatchResult.Pending("Accepted", "topup-term-1"));
        var outcome = await env.CreatePaymentAsync(
            adapter,
            new CreatePaymentRequest(
                env.CustomerId,
                env.ServiceId,
                80m,
                $"term-cb-{Guid.NewGuid():N}",
                BillerInputs: new Dictionary<string, string> { ["phoneNumber"] = "01055556666" }));

        await env.ProcessTopUpNetCallbackAsync(new NormalizedBillerCallback(
            "evt-ok-1", outcome.Payment.Reference, "topup-term-1",
            NormalizedBillerCallbackOutcome.Succeeded, null, "OK", env.Clock.GetUtcNow()));

        // Harmless duplicate terminal outcome with a different event ID
        await env.ProcessTopUpNetCallbackAsync(new NormalizedBillerCallback(
            "evt-ok-2", outcome.Payment.Reference, "topup-term-1",
            NormalizedBillerCallbackOutcome.Succeeded, null, "OK again", env.Clock.GetUtcNow()));

        // Conflicting terminal outcome (Failed after Completed)
        await env.ProcessTopUpNetCallbackAsync(new NormalizedBillerCallback(
            "evt-conflict-1", outcome.Payment.Reference, "topup-term-1",
            NormalizedBillerCallbackOutcome.Failed, "LATE_FAIL", "Conflicting failure", env.Clock.GetUtcNow()));

        await using var verify = env.NewContext();
        var payment = await verify.Payments.SingleAsync(p => p.Id == outcome.Payment.PaymentId);
        Assert.Equal(PaymentStates.Completed, payment.State);
        Assert.Equal("CAPTURED", (await verify.FundsHolds.SingleAsync(h => h.PaymentId == payment.Id)).Status);
        Assert.Equal(0, await verify.LedgerEntries.CountAsync(l => l.PaymentId == payment.Id && l.Type == "RELEASE"));

        var callbacks = await verify.Callbacks.Where(c => c.PaymentId == payment.Id).ToListAsync();
        Assert.Contains(callbacks, c => c.ProviderEventId == "evt-ok-1" && c.Outcome == "APPLIED_SUCCESS");
        Assert.Contains(callbacks, c => c.ProviderEventId == "evt-ok-2" && c.Outcome == "IGNORED_DUPLICATE_TERMINAL");
        Assert.Contains(callbacks, c => c.ProviderEventId == "evt-conflict-1" && c.Outcome == "CONFLICT_TERMINAL");
        Assert.Single(await verify.AuditLogEntries
            .Where(a => a.EntityId == payment.Id && a.Action == "CallbackOutcomeConflict")
            .ToListAsync());
    }

    // -------------------------------------------------------------------------
    // Task 5 — Daily limits, velocity configurability & expired-block handling
    // -------------------------------------------------------------------------

    [Fact]
    public async Task Failed_and_refunded_payments_do_not_consume_daily_limit_while_in_flight_and_unknown_do()
    {
        await using var env = await TestEnvironment.CreateAsync(adapterKey: "electroco", initialBalance: 20_000m);
        var now = env.Clock.GetUtcNow().UtcDateTime;

        await using (var setup = env.NewContext())
        {
            // Seed Failed (3000) and Refunded (3000) payments today -> MUST NOT count against 5000 Basic daily limit!
            setup.Payments.AddRange(
                CreateSeedPayment(env.CustomerId, env.ServiceId, 3000m, PaymentStates.Failed, now),
                CreateSeedPayment(env.CustomerId, env.ServiceId, 3000m, PaymentStates.Refunded, now),
                // Seed Unknown (2500) and FundsHeld (1500) -> MUST count (4000 used, 1000 remaining)!
                CreateSeedPayment(env.CustomerId, env.ServiceId, 2500m, PaymentStates.Unknown, now),
                CreateSeedPayment(env.CustomerId, env.ServiceId, 1500m, PaymentStates.FundsHeld, now));
            await setup.SaveChangesAsync();
        }

        // 1000 EGP fits exactly in remaining daily capacity (both AccountsAndWalletService & DailyLimitFraudCheck agree).
        await using (var checkDb = env.NewContext())
        {
            var walletService = new AccountsAndWalletService(
                new EfAccountsAndWalletRepository(checkDb),
                new TestAccountsAndWalletActorContext(),
                env.Clock);
            await walletService.ValidatePaymentAsync(new PaymentLimitCheckRequest(env.CustomerId, 1000m, now));
            await Assert.ThrowsAsync<PaymentLimitExceededException>(() =>
                walletService.ValidatePaymentAsync(new PaymentLimitCheckRequest(env.CustomerId, 1000.01m, now)));

            var fraudCheck = new DailyLimitFraudCheck(checkDb);
            await fraudCheck.EvaluateAsync(new PaymentFraudContext(Guid.NewGuid(), env.CustomerId, 1000m, now));
            await Assert.ThrowsAsync<FraudCheckRejectedException>(() =>
                fraudCheck.EvaluateAsync(new PaymentFraudContext(Guid.NewGuid(), env.CustomerId, 1000.01m, now)));
        }
    }

    [Fact]
    public async Task Velocity_check_uses_configured_thresholds_and_records_atomic_audit_entry()
    {
        var customOptions = new PaymentsOptions
        {
            VelocityMaxPaymentsPerWindow = 2,
            VelocityWindowSeconds = 30,
            VelocityBlockDurationMinutes = 5
        };
        await using var env = await TestEnvironment.CreateAsync(adapterKey: "electroco", paymentsOptions: customOptions);
        var adapter = new TrackingBillerAdapter("electroco");

        var first = await env.CreatePaymentAsync(adapter, new CreatePaymentRequest(env.CustomerId, env.ServiceId, 10m, "vel-cfg-1"));
        var second = await env.CreatePaymentAsync(adapter, new CreatePaymentRequest(env.CustomerId, env.ServiceId, 10m, "vel-cfg-2"));
        var third = await env.CreatePaymentAsync(adapter, new CreatePaymentRequest(env.CustomerId, env.ServiceId, 10m, "vel-cfg-3"));

        Assert.Equal(PaymentStates.Completed, first.Payment.State);
        Assert.Equal(PaymentStates.Completed, second.Payment.State);
        Assert.Equal(PaymentStates.Rejected, third.Payment.State);

        await using var verify = env.NewContext();
        var account = await verify.Accounts.SingleAsync(a => a.CustomerId == env.CustomerId);
        var block = await verify.AccountBlocks.SingleAsync(b => b.AccountId == account.Id);
        Assert.Equal(env.Clock.GetUtcNow().UtcDateTime.AddMinutes(5), block.ExpiresAt);

        var audit = await verify.AuditLogEntries.SingleAsync(a =>
            a.EntityId == account.Id && a.Action == "AccountVelocityBlocked");
        Assert.Equal("SYSTEM", audit.ActorType);
    }

    [Fact]
    public async Task Expired_temporary_block_does_not_weaken_subsequent_manual_block()
    {
        await using var env = await TestEnvironment.CreateAsync(adapterKey: "electroco");
        var now = env.Clock.GetUtcNow().UtcDateTime;

        await using (var setup = env.NewContext())
        {
            var account = await setup.Accounts.SingleAsync(a => a.CustomerId == env.CustomerId);
            account.Status = "BLOCKED";
            // Older expired temporary velocity block
            setup.AccountBlocks.Add(new AccountBlock
            {
                Id = Guid.NewGuid(),
                AccountId = account.Id,
                Reason = "Old velocity block",
                Source = VelocityFraudCheck.VelocityBlockSource,
                StartsAt = now.AddHours(-2),
                ExpiresAt = now.AddHours(-1)
            });
            // Newer permanent manual block (even if StartsAt is slightly in future/manual)
            setup.AccountBlocks.Add(new AccountBlock
            {
                Id = Guid.NewGuid(),
                AccountId = account.Id,
                Reason = "Manual compliance hold",
                Source = "SUPPORT",
                StartsAt = now.AddMinutes(5),
                ExpiresAt = null
            });
            await setup.SaveChangesAsync();
        }

        await using var checkDb = env.NewContext();
        var accountEntity = await checkDb.Accounts.AsNoTracking().SingleAsync(a => a.CustomerId == env.CustomerId);
        Assert.True(await AccountBlockRules.IsBlockedAsync(checkDb.AccountBlocks, accountEntity, now));
        await Assert.ThrowsAsync<FraudCheckRejectedException>(() =>
            new BlockedAccountFraudCheck(checkDb).EvaluateAsync(
                new PaymentFraudContext(Guid.NewGuid(), env.CustomerId, 50m, now)));
    }

    // -------------------------------------------------------------------------
    // Task 6 & 7 — Database-side ledger balance aggregation & fee consistency
    // -------------------------------------------------------------------------

    [Fact]
    public async Task Ledger_aggregation_preserves_exact_decimal_balances_across_all_entry_types()
    {
        await using var env = await TestEnvironment.CreateAsync(adapterKey: "electroco", initialBalance: 0m);
        await using (var seed = env.NewContext())
        {
            var wallet = await seed.Wallets.SingleAsync(w => w.OwnerUserId == env.CustomerId);
            seed.LedgerEntries.AddRange(
                new LedgerEntry { Id = Guid.NewGuid(), WalletId = wallet.Id, Type = "CREDIT", Amount = 100.55m, Currency = "EGP", Reason = "c1", CreatedAt = DateTime.UtcNow },
                new LedgerEntry { Id = Guid.NewGuid(), WalletId = wallet.Id, Type = "HOLD", Amount = 40.25m, Currency = "EGP", Reason = "h1", CreatedAt = DateTime.UtcNow },
                new LedgerEntry { Id = Guid.NewGuid(), WalletId = wallet.Id, Type = "CAPTURE", Amount = 10.10m, Currency = "EGP", Reason = "cap1", CreatedAt = DateTime.UtcNow },
                new LedgerEntry { Id = Guid.NewGuid(), WalletId = wallet.Id, Type = "RELEASE", Amount = 15.05m, Currency = "EGP", Reason = "rel1", CreatedAt = DateTime.UtcNow },
                new LedgerEntry { Id = Guid.NewGuid(), WalletId = wallet.Id, Type = "REFUND", Amount = 10.10m, Currency = "EGP", Reason = "ref1", CreatedAt = DateTime.UtcNow },
                new LedgerEntry { Id = Guid.NewGuid(), WalletId = wallet.Id, Type = "COMMISSION", Amount = 2.00m, Currency = "EGP", Reason = "com1", CreatedAt = DateTime.UtcNow });
            await seed.SaveChangesAsync();
        }

        await using var verify = env.NewContext();
        var actor = new TestAccountsAndWalletActorContext();
        actor.Authenticate(env.CustomerId, "Customer");
        var walletService = new AccountsAndWalletService(new EfAccountsAndWalletRepository(verify), actor, env.Clock);
        var balance = await walletService.GetWalletBalanceAsync(env.CustomerId);

        // Available: 100.55 - 40.25 + 15.05 + 10.10 + 2.00 = 87.45
        // Held:      40.25 - 10.10 - 15.05 = 15.10
        Assert.Equal(87.45m, balance.AvailableBalance);
        Assert.Equal(15.10m, balance.HeldBalance);
    }

    [Fact]
    public async Task Fees_service_accepts_enabled_status_allows_inactive_admin_config_and_audits_provisioning()
    {
        await using var env = await TestEnvironment.CreateAsync(adapterKey: "electroco");
        var newServiceId = Guid.NewGuid();
        var adminId = Guid.NewGuid();
        await using (var setup = env.NewContext())
        {
            setup.Users.Add(new User { Id = adminId, Name = "Fee Admin", Role = "Admin", PasswordHash = "h", CreatedAt = DateTime.UtcNow });
            var biller = await setup.Billers.SingleAsync(b => b.Id == env.BillerId);
            biller.Status = "ENABLED";
            var existingService = await setup.BillerServices.SingleAsync(s => s.Id == env.ServiceId);
            existingService.Status = "ENABLED";
            setup.BillerServices.Add(new BillerService
            {
                Id = newServiceId,
                BillerId = env.BillerId,
                Name = "Maintenance Service",
                MinAmount = 5m,
                MaxAmount = 500m,
                Status = "Inactive"
            });
            await setup.SaveChangesAsync();
        }

        await using var db = env.NewContext();
        var actor = new TestAccountsAndWalletActorContext();
        actor.Authenticate(adminId, "Admin");
        var feesService = new FeesAndCommissionsService(
            new EfFeesAndCommissionsRepository(db),
            actor,
            [new FixedFeeStrategy(), new PercentageFeeStrategy(), new TieredFeeStrategy(), new PromotionalFeeStrategy()],
            new EfAccountsAndWalletRepository(db),
            env.Clock);

        // ENABLED status is accepted consistently with PaymentExecutionPipeline.
        var quote = await feesService.CalculateFeeQuoteAsync(new FeeCalculationRequest(env.ServiceId, 100m));
        Assert.Equal(2.50m, quote.Fee);

        // Admin can provision & update fee rule on an Inactive service, and provisioning writes an audit record.
        var provisioned = await feesService.ProvisionFeeRuleIfMissingAsync(
            new FeeRuleProvisioningRequest(newServiceId, FeeRuleType.Fixed, 3.00m, 0m, "[]"));
        Assert.Equal(3.00m, provisioned.Value);

        var updated = await feesService.UpdateFeeRuleAsync(
            new UpdateFeeRuleRequest(provisioned.FeeRuleId, adminId, FeeRuleType.Fixed, 4.00m, 0m, "[]", "Pre-launch tariff"));
        Assert.Equal(4.00m, updated.Value);

        var provisionAudit = await db.AuditLogEntries.SingleAsync(a =>
            a.EntityId == provisioned.FeeRuleId && a.Action == "FeeRuleProvisioned");
        Assert.Equal(adminId, provisionAudit.ActorUserId);
        Assert.Equal("USER", provisionAudit.ActorType);
    }

    // -------------------------------------------------------------------------
    // Task 8 — Deterministic history ordering & reference-counted lock cleanup
    // -------------------------------------------------------------------------

    [Fact]
    public async Task Payment_history_sequence_numbers_order_identical_timestamp_transitions_deterministically()
    {
        await using var env = await TestEnvironment.CreateAsync(adapterKey: "aquaco");
        var adapter = new TrackingBillerAdapter(
            "aquaco",
            sendResult: BillerDispatchResult.Failed("AMT-409", "Amount exceeds bill."));

        // Clock never advances -> all 5 transitions have identical At timestamps!
        var outcome = await env.CreatePaymentAsync(
            adapter,
            new CreatePaymentRequest(env.CustomerId, env.ServiceId, 100m, $"hist-order-{Guid.NewGuid():N}"));

        Assert.Equal(PaymentStates.Refunded, outcome.Payment.State);

        await using var verify = env.NewContext();
        var ordered = await verify.PaymentHistoryEvents
            .AsNoTracking()
            .Where(h => h.PaymentId == outcome.Payment.PaymentId)
            .OrderBy(h => h.At)
            .ThenBy(h => h.SequenceNumber)
            .ToListAsync();

        Assert.Equal(
            [PaymentStates.Initiated, PaymentStates.FundsHeld, PaymentStates.SentToBiller, PaymentStates.Failed, PaymentStates.Refunded],
            ordered.Select(h => h.ToState).ToArray());
        Assert.All(ordered, item => Assert.True(item.SequenceNumber.HasValue));
        Assert.True(ordered.Zip(ordered.Skip(1)).All(pair => pair.First.SequenceNumber!.Value < pair.Second.SequenceNumber!.Value));
        Assert.Equal(
            ordered.Select(h => h.Id).ToArray(),
            PaymentHistoryOrdering.Order(ordered.AsEnumerable().Reverse()).Select(h => h.Id).ToArray());
    }

    [Fact]
    public async Task In_flight_payments_preserve_original_fee_and_total_snapshots_when_fee_rules_and_promotions_change()
    {
        // Scenario A: Unknown payment resolved via status-query retry after fee rule & promotion change.
        await using var retryEnv = await TestEnvironment.CreateAsync(adapterKey: "electroco", initialBalance: 1_000m);
        var unknownAdapter = new TrackingBillerAdapter(
            "electroco",
            sendResult: BillerDispatchResult.Unknown("Timeout", "Timed out waiting for biller."));
        var retryPayment = await retryEnv.CreatePaymentAsync(
            unknownAdapter,
            new CreatePaymentRequest(retryEnv.CustomerId, retryEnv.ServiceId, 100m, "fee-snap-retry-1", AgentId: retryEnv.AgentId));
        Assert.Equal(PaymentStates.Unknown, retryPayment.Payment.State);
        Assert.Equal(2.50m, retryPayment.Payment.Fee);
        Assert.Equal(102.50m, retryPayment.Payment.Total);

        // Scenario B: SentToBiller TopUpNet payment awaiting callback after fee rule & promotion change.
        await using var callbackEnv = await TestEnvironment.CreateAsync(adapterKey: "topupnet", initialBalance: 1_000m);
        var pendingAdapter = new TrackingBillerAdapter(
            "topupnet",
            sendResult: BillerDispatchResult.Pending("Accepted", "topup-snap-prov-1"));
        var callbackPayment = await callbackEnv.CreatePaymentAsync(
            pendingAdapter,
            new CreatePaymentRequest(
                callbackEnv.CustomerId,
                callbackEnv.ServiceId,
                100m,
                "fee-snap-cb-1",
                AgentId: callbackEnv.AgentId,
                BillerInputs: new Dictionary<string, string> { ["phoneNumber"] = "01012345678" }));
        Assert.Equal(PaymentStates.SentToBiller, callbackPayment.Payment.State);
        Assert.Equal(2.50m, callbackPayment.Payment.Fee);
        Assert.Equal(102.50m, callbackPayment.Payment.Total);

        // Scenario C: FundsHeld payment resumed directly through IPaymentExecutionPipeline after fee rule change.
        Guid fundsHeldPaymentId;
        await using (var setup = retryEnv.NewContext())
        {
            var customerWallet = await setup.Wallets.SingleAsync(w => w.OwnerUserId == retryEnv.CustomerId);
            fundsHeldPaymentId = Guid.NewGuid();
            var createdAt = retryEnv.Clock.GetUtcNow().UtcDateTime;
            setup.Payments.Add(new Payment
            {
                Id = fundsHeldPaymentId,
                Reference = "PL-SNAP-HELD-1",
                CustomerId = retryEnv.CustomerId,
                AgentId = retryEnv.AgentId,
                ServiceId = retryEnv.ServiceId,
                Amount = 100m,
                Fee = 2.50m,
                Total = 102.50m,
                CommissionAmount = 0m,
                State = PaymentStates.FundsHeld,
                MinAmountSnapshot = 5m,
                MaxAmountSnapshot = 10_000m,
                CreatedAt = createdAt,
                UpdatedAt = createdAt
            });
            setup.FundsHolds.Add(new FundsHold
            {
                Id = Guid.NewGuid(),
                WalletId = customerWallet.Id,
                PaymentId = fundsHeldPaymentId,
                Amount = 102.50m,
                Status = "ACTIVE",
                CreatedAt = createdAt
            });
            setup.LedgerEntries.Add(new LedgerEntry
            {
                Id = Guid.NewGuid(),
                WalletId = customerWallet.Id,
                PaymentId = fundsHeldPaymentId,
                Type = "HOLD",
                Amount = 102.50m,
                Currency = "EGP",
                Reason = "Existing hold before fee rule mutation",
                CreatedAt = createdAt
            });
            await setup.SaveChangesAsync();
        }

        // Mutate fee rules (2.50 -> 15.00) AND add an active zero-fee promotion on both environments.
        await MutateFeeRuleAndAddPromotionAsync(retryEnv, newFixedFee: 15.00m);
        await MutateFeeRuleAndAddPromotionAsync(callbackEnv, newFixedFee: 15.00m);

        // Resume FundsHeld payment -> must preserve 2.50 fee, 102.50 total, and 1.00 agent commission.
        var successAdapter = new TrackingBillerAdapter("electroco");
        await retryEnv.ExecuteExistingPaymentAsync(successAdapter, fundsHeldPaymentId);

        // Advance clock past retry window + promotion end date and resolve Unknown payment via status query.
        retryEnv.Clock.Advance(TimeSpan.FromDays(5));
        Guid retryAttemptId;
        await using (var db = retryEnv.NewContext())
        {
            retryAttemptId = (await db.RetryAttempts.SingleAsync(r => r.PaymentId == retryPayment.Payment.PaymentId)).Id;
        }

        await retryEnv.RunRetryAsync(successAdapter, retryAttemptId);

        // Resolve TopUpNet SentToBiller payment via callback while mutated fee & active promotion are in effect.
        await callbackEnv.ProcessTopUpNetCallbackAsync(new NormalizedBillerCallback(
            "evt-fee-snap-1",
            callbackPayment.Payment.Reference,
            "topup-snap-prov-1",
            NormalizedBillerCallbackOutcome.Succeeded,
            null,
            "Confirmed",
            callbackEnv.Clock.GetUtcNow()));

        // Verify all three in-flight payments preserved their original 2.50 fee / 102.50 total / 1.00 commission snapshots.
        await using (var verifyRetry = retryEnv.NewContext())
        {
            foreach (var id in new[] { retryPayment.Payment.PaymentId, fundsHeldPaymentId })
            {
                var persisted = await verifyRetry.Payments.AsNoTracking().SingleAsync(p => p.Id == id);
                Assert.Equal(PaymentStates.Completed, persisted.State);
                Assert.Equal(2.50m, persisted.Fee);
                Assert.Equal(102.50m, persisted.Total);
                Assert.Equal(1.00m, persisted.CommissionAmount);

                var capture = await verifyRetry.LedgerEntries.AsNoTracking()
                    .SingleAsync(l => l.PaymentId == id && l.Type == "CAPTURE");
                Assert.Equal(102.50m, capture.Amount);

                var commission = await verifyRetry.AgentCommissions.AsNoTracking()
                    .SingleAsync(c => c.PaymentId == id);
                Assert.Equal(1.00m, commission.Amount);
            }
        }

        await using (var verifyCallback = callbackEnv.NewContext())
        {
            var persisted = await verifyCallback.Payments.AsNoTracking()
                .SingleAsync(p => p.Id == callbackPayment.Payment.PaymentId);
            Assert.Equal(PaymentStates.Completed, persisted.State);
            Assert.Equal(2.50m, persisted.Fee);
            Assert.Equal(102.50m, persisted.Total);
            Assert.Equal(1.00m, persisted.CommissionAmount);

            var capture = await verifyCallback.LedgerEntries.AsNoTracking()
                .SingleAsync(l => l.PaymentId == persisted.Id && l.Type == "CAPTURE");
            Assert.Equal(102.50m, capture.Amount);

            var commission = await verifyCallback.AgentCommissions.AsNoTracking()
                .SingleAsync(c => c.PaymentId == persisted.Id);
            Assert.Equal(1.00m, commission.Amount);
        }
    }

    [Fact]
    public void Historical_identical_timestamp_transitions_without_sequence_numbers_order_by_transition_chain_not_guid()
    {
        var paymentId = Guid.NewGuid();
        var at = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);

        // Reverse GUID order relative to the real transition lifecycle; SequenceNumber is null
        // because pre-migration rows do not receive fabricated identity values.
        var refusalLegacyEvents = new[]
        {
            new PaymentHistoryEvent { Id = new Guid("00000001-0000-0000-0000-000000000001"), PaymentId = paymentId, FromState = PaymentStates.Failed, ToState = PaymentStates.Refunded, At = at, SequenceNumber = null },
            new PaymentHistoryEvent { Id = new Guid("00000002-0000-0000-0000-000000000002"), PaymentId = paymentId, FromState = PaymentStates.SentToBiller, ToState = PaymentStates.Failed, At = at, SequenceNumber = null },
            new PaymentHistoryEvent { Id = new Guid("00000003-0000-0000-0000-000000000003"), PaymentId = paymentId, FromState = PaymentStates.FundsHeld, ToState = PaymentStates.SentToBiller, At = at, SequenceNumber = null },
            new PaymentHistoryEvent { Id = new Guid("00000004-0000-0000-0000-000000000004"), PaymentId = paymentId, FromState = PaymentStates.Initiated, ToState = PaymentStates.FundsHeld, At = at, SequenceNumber = null },
            new PaymentHistoryEvent { Id = new Guid("00000005-0000-0000-0000-000000000005"), PaymentId = paymentId, FromState = string.Empty, ToState = PaymentStates.Initiated, At = at, SequenceNumber = null }
        };

        var orderedRefusal = PaymentHistoryOrdering.Order(refusalLegacyEvents);
        Assert.Equal(
            [PaymentStates.Initiated, PaymentStates.FundsHeld, PaymentStates.SentToBiller, PaymentStates.Failed, PaymentStates.Refunded],
            orderedRefusal.Select(e => e.ToState).ToArray());

        // Also verify historical retry chains containing an Unknown -> Unknown self-transition
        // at the same timestamp place the self-transition before Unknown -> Completed.
        var retryLegacyEvents = new[]
        {
            new PaymentHistoryEvent { Id = new Guid("00000001-0000-0000-0000-000000000011"), PaymentId = paymentId, FromState = PaymentStates.Unknown, ToState = PaymentStates.Completed, At = at, SequenceNumber = null },
            new PaymentHistoryEvent { Id = new Guid("00000002-0000-0000-0000-000000000012"), PaymentId = paymentId, FromState = PaymentStates.Unknown, ToState = PaymentStates.Unknown, At = at, SequenceNumber = null },
            new PaymentHistoryEvent { Id = new Guid("00000003-0000-0000-0000-000000000013"), PaymentId = paymentId, FromState = PaymentStates.SentToBiller, ToState = PaymentStates.Unknown, At = at, SequenceNumber = null },
            new PaymentHistoryEvent { Id = new Guid("00000004-0000-0000-0000-000000000014"), PaymentId = paymentId, FromState = PaymentStates.FundsHeld, ToState = PaymentStates.SentToBiller, At = at, SequenceNumber = null },
            new PaymentHistoryEvent { Id = new Guid("00000005-0000-0000-0000-000000000015"), PaymentId = paymentId, FromState = PaymentStates.Initiated, ToState = PaymentStates.FundsHeld, At = at, SequenceNumber = null },
            new PaymentHistoryEvent { Id = new Guid("00000006-0000-0000-0000-000000000016"), PaymentId = paymentId, FromState = string.Empty, ToState = PaymentStates.Initiated, At = at, SequenceNumber = null }
        };

        var orderedRetry = PaymentHistoryOrdering.Order(retryLegacyEvents);
        Assert.Equal(
            [PaymentStates.Initiated, PaymentStates.FundsHeld, PaymentStates.SentToBiller, PaymentStates.Unknown, PaymentStates.Unknown, PaymentStates.Completed],
            orderedRetry.Select(e => e.ToState).ToArray());
    }

    [Fact]
    public async Task Keyed_concurrency_gate_serializes_waiters_and_cleans_up_on_release_and_cancellation()
    {
        var gate = new KeyedConcurrencyGate<string>(StringComparer.Ordinal);
        var key = $"gate-key-{Guid.NewGuid():N}";

        var holder = await gate.AcquireAsync(key, CancellationToken.None);
        Assert.Equal(1, gate.ActiveCount);

        using var cancelledWaiterCts = new CancellationTokenSource();
        var waiter1Task = gate.AcquireAsync(key, cancelledWaiterCts.Token);
        var waiter2Task = gate.AcquireAsync(key, CancellationToken.None);

        // Cancel waiter 1 while holder still owns the gate -> entry must NOT be removed!
        cancelledWaiterCts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiter1Task);
        Assert.Equal(1, gate.ActiveCount);
        Assert.False(waiter2Task.IsCompleted);

        // Release holder -> waiter 2 acquires the same gate -> entry still active until waiter 2 releases.
        holder.Dispose();
        using var waiter2Lease = await waiter2Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, gate.ActiveCount);

        waiter2Lease.Dispose();
        Assert.Equal(0, gate.ActiveCount);
    }

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

    private static async Task MutateFeeRuleAndAddPromotionAsync(TestEnvironment env, decimal newFixedFee)
    {
        var adminId = Guid.NewGuid();
        Guid feeRuleId;
        await using (var setup = env.NewContext())
        {
            setup.Users.Add(new User
            {
                Id = adminId,
                Name = "Snapshot Fee Admin",
                Role = "Admin",
                PasswordHash = "h",
                CreatedAt = env.Clock.GetUtcNow().UtcDateTime
            });
            feeRuleId = (await setup.FeeRules.SingleAsync(r => r.ServiceId == env.ServiceId)).Id;
            await setup.SaveChangesAsync();
        }

        await using var db = env.NewContext();
        var actor = new TestAccountsAndWalletActorContext();
        actor.Authenticate(adminId, "Admin");
        var feesService = new FeesAndCommissionsService(
            new EfFeesAndCommissionsRepository(db),
            actor,
            [new FixedFeeStrategy(), new PercentageFeeStrategy(), new TieredFeeStrategy(), new PromotionalFeeStrategy()],
            new EfAccountsAndWalletRepository(db),
            env.Clock);

        await feesService.UpdateFeeRuleAsync(new UpdateFeeRuleRequest(
            feeRuleId,
            adminId,
            FeeRuleType.Fixed,
            newFixedFee,
            0m,
            "[]",
            "Tariff change while payments are in flight"));

        var today = DateOnly.FromDateTime(env.Clock.GetUtcNow().UtcDateTime);
        await feesService.CreatePromotionAsync(new CreatePromotionRequest(
            env.BillerId,
            adminId,
            today,
            today.AddDays(2),
            "Zero-fee promotion while payments are in flight"));
    }

    private static Payment CreateSeedPayment(
        Guid customerId,
        Guid serviceId,
        decimal amount,
        string state,
        DateTime createdAt) =>
        new()
        {
            Id = Guid.NewGuid(),
            Reference = $"PL-SEED-{Guid.NewGuid():N}",
            CustomerId = customerId,
            ServiceId = serviceId,
            Amount = amount,
            Fee = 0m,
            Total = amount,
            State = state,
            CreatedAt = createdAt,
            UpdatedAt = createdAt
        };

    private sealed class TestEnvironment : IAsyncDisposable
    {
        private readonly string _dbName = $"Batch2Reg-{Guid.NewGuid():N}";
        private readonly DbContextOptions<PayLinkDbContext> _dbOptions;
        private readonly PaymentsOptions _paymentsOptions;

        private TestEnvironment(
            DbContextOptions<PayLinkDbContext> dbOptions,
            PaymentsOptions paymentsOptions,
            Guid customerId,
            Guid agentId,
            Guid billerId,
            Guid serviceId,
            MutableClock clock)
        {
            _dbOptions = dbOptions;
            _paymentsOptions = paymentsOptions;
            CustomerId = customerId;
            AgentId = agentId;
            BillerId = billerId;
            ServiceId = serviceId;
            Clock = clock;
        }

        public Guid CustomerId { get; }
        public Guid AgentId { get; }
        public Guid BillerId { get; }
        public Guid ServiceId { get; }
        public MutableClock Clock { get; }

        public PayLinkDbContext NewContext() => new(_dbOptions);

        public static async Task<TestEnvironment> CreateAsync(
            string adapterKey,
            decimal initialBalance = 1_000m,
            bool seedAgentWallet = true,
            PaymentsOptions? paymentsOptions = null)
        {
            var clock = new MutableClock(new DateTimeOffset(2026, 12, 15, 10, 0, 0, TimeSpan.Zero));
            var dbName = $"Batch2Reg-{Guid.NewGuid():N}";
            var dbOptions = new DbContextOptionsBuilder<PayLinkDbContext>()
                .UseInMemoryDatabase(dbName)
                .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
                .Options;

            var customerId = Guid.NewGuid();
            var agentId = Guid.NewGuid();
            var billerId = Guid.NewGuid();
            var serviceId = Guid.NewGuid();
            var walletId = Guid.NewGuid();

            await using var db = new PayLinkDbContext(dbOptions);
            db.Users.AddRange(
                new User { Id = customerId, Name = "Batch2 Customer", Role = "Customer", PasswordHash = "h", CreatedAt = clock.GetUtcNow().UtcDateTime },
                new User { Id = agentId, Name = "Batch2 Agent", Role = "Agent", PasswordHash = "h", CreatedAt = clock.GetUtcNow().UtcDateTime });
            db.Customers.Add(new Customer
            {
                UserId = customerId,
                VerificationLevel = "Basic",
                MobileNumber = "+201012345678",
                RegisteredAt = clock.GetUtcNow().UtcDateTime
            });
            db.Accounts.Add(new Account { Id = Guid.NewGuid(), CustomerId = customerId, Status = "ACTIVE" });
            db.Wallets.Add(new Wallet { Id = walletId, OwnerUserId = customerId, OwnerType = "CUSTOMER", Currency = "EGP" });
            if (initialBalance > 0m)
            {
                db.LedgerEntries.Add(new LedgerEntry
                {
                    Id = Guid.NewGuid(),
                    WalletId = walletId,
                    Type = "CREDIT",
                    Amount = initialBalance,
                    Currency = "EGP",
                    Reason = "Initial test funding",
                    CreatedAt = clock.GetUtcNow().UtcDateTime
                });
            }

            db.Agents.Add(new Agent { UserId = agentId });
            if (seedAgentWallet)
            {
                db.Wallets.Add(new Wallet { Id = Guid.NewGuid(), OwnerUserId = agentId, OwnerType = "AGENT", Currency = "EGP" });
            }

            db.LimitRules.AddRange(
                new LimitRule { Id = Guid.NewGuid(), VerificationLevel = "Basic", MinPayment = 5m, MaxPayment = 10_000m, DailyLimit = 5_000m },
                new LimitRule { Id = Guid.NewGuid(), VerificationLevel = "Verified", MinPayment = 5m, MaxPayment = 10_000m, DailyLimit = 30_000m });
            db.Billers.Add(new Biller
            {
                Id = billerId,
                Code = $"B2-{billerId:N}"[..12].ToUpperInvariant(),
                Name = $"Batch2 Biller {billerId:N}",
                ServiceType = "Utility",
                Protocol = "REST",
                Status = "Active",
                AdapterKey = adapterKey
            });
            db.BillerServices.Add(new BillerService
            {
                Id = serviceId,
                BillerId = billerId,
                Name = "Primary Service",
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

            return new TestEnvironment(
                dbOptions,
                paymentsOptions ?? new PaymentsOptions(),
                customerId,
                agentId,
                billerId,
                serviceId,
                clock);
        }

        public async Task SeedAgentWalletAsync()
        {
            await using var db = NewContext();
            if (!await db.Wallets.AnyAsync(w => w.OwnerUserId == AgentId && w.OwnerType == "AGENT"))
            {
                db.Wallets.Add(new Wallet
                {
                    Id = Guid.NewGuid(),
                    OwnerUserId = AgentId,
                    OwnerType = "AGENT",
                    Currency = "EGP"
                });
                await db.SaveChangesAsync();
            }
        }

        public async Task<CreatePaymentOutcome> CreatePaymentAsync(
            PaymentAdapterInterface adapter,
            CreatePaymentRequest request,
            ILogger<PaymentExecutionPipeline>? pipelineLogger = null)
        {
            await using var sp = BuildProvider(adapter, pipelineLogger);
            await using var scope = sp.CreateAsyncScope();
            var service = scope.ServiceProvider.GetRequiredService<IPaymentProcessingService>();
            return await service.CreatePaymentAsync(request);
        }

        public async Task ExecuteExistingPaymentAsync(PaymentAdapterInterface adapter, Guid paymentId)
        {
            await using var sp = BuildProvider(adapter);
            await using var scope = sp.CreateAsyncScope();
            var pipeline = scope.ServiceProvider.GetRequiredService<IPaymentExecutionPipeline>();
            await pipeline.ExecuteAsync(paymentId);
        }

        public async Task RunRetryAsync(PaymentAdapterInterface adapter, Guid retryAttemptId)
        {
            await using var sp = BuildProvider(adapter);
            await using var scope = sp.CreateAsyncScope();
            var executor = scope.ServiceProvider.GetRequiredService<IPaymentRetryExecutor>();
            await executor.RetryAsync(retryAttemptId);
        }

        public async Task<int> RunCommissionRecoveryAsync()
        {
            await using var sp = BuildProvider(new TrackingBillerAdapter("electroco"));
            await using var scope = sp.CreateAsyncScope();
            var executor = scope.ServiceProvider.GetRequiredService<IPaymentRetryExecutor>();
            return await executor.RepairPendingAgentCommissionsAsync();
        }

        public async Task ProcessTopUpNetCallbackAsync(
            NormalizedBillerCallback callback,
            ILogger<TopUpNetCallbackHandoff>? logger = null)
        {
            await using var sp = BuildProvider(new TrackingBillerAdapter("topupnet"), handoffLogger: logger);
            await using var scope = sp.CreateAsyncScope();
            var handoff = scope.ServiceProvider.GetRequiredService<ITopUpNetCallbackHandoff>();
            await handoff.HandoffAsync(callback);
        }

        private ServiceProvider BuildProvider(
            PaymentAdapterInterface adapter,
            ILogger<PaymentExecutionPipeline>? pipelineLogger = null,
            ILogger<TopUpNetCallbackHandoff>? handoffLogger = null)
        {
            var services = new ServiceCollection();
            services.AddScoped(_ => NewContext());
            services.AddSingleton<TimeProvider>(Clock);
            services.AddSingleton(Options.Create(_paymentsOptions));
            services.AddSingleton(Options.Create(new FeesAndCommissionsOptions()));
            services.AddScoped<IAccountsAndWalletRepository, EfAccountsAndWalletRepository>();
            services.AddScoped<IAccountsAndWalletService, AccountsAndWalletService>();
            var innerActor = new TestAccountsAndWalletActorContext();
            innerActor.Authenticate(CustomerId, "Customer");
            services.AddScoped(_ => new PaymentActorContext(innerActor));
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
            if (pipelineLogger is not null)
            {
                services.AddSingleton(pipelineLogger);
            }

            if (handoffLogger is not null)
            {
                services.AddSingleton(handoffLogger);
            }

            services.AddScoped<PaymentExecutionPipeline>();
            services.AddScoped<IPaymentExecutionPipeline>(sp => sp.GetRequiredService<PaymentExecutionPipeline>());
            services.AddScoped<IPaymentRetryExecutor>(sp => sp.GetRequiredService<PaymentExecutionPipeline>());
            services.AddScoped<IPaymentProcessingService, PaymentProcessingService>();
            services.AddScoped<ITopUpNetCallbackHandoff, TopUpNetCallbackHandoff>();
            return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        }

        public async ValueTask DisposeAsync()
        {
            await using var db = NewContext();
            await db.Database.EnsureDeletedAsync();
        }
    }

    private sealed class TrackingBillerAdapter(
        string adapterKey,
        BillerDispatchResult? sendResult = null,
        Func<BillerDispatchRequest, BillerDispatchResult>? queryHandler = null) : PaymentAdapterInterface
    {
        public int SendCount { get; private set; }
        public int QueryCount { get; private set; }
        public BillerDispatchRequest? LastSendRequest { get; private set; }
        public BillerDispatchRequest? LastQueryRequest { get; private set; }

        public bool CanHandle(string candidate) =>
            string.Equals(candidate, adapterKey, StringComparison.OrdinalIgnoreCase);

        public Task<BillerDispatchResult> SendAsync(BillerDispatchRequest request, CancellationToken cancellationToken = default)
        {
            SendCount++;
            LastSendRequest = request;
            return Task.FromResult(sendResult ?? BillerDispatchResult.Succeeded($"PROV-{request.Reference}", "OK"));
        }

        public Task<BillerDispatchResult> QueryStatusAsync(BillerDispatchRequest request, CancellationToken cancellationToken = default)
        {
            QueryCount++;
            LastQueryRequest = request;
            return Task.FromResult(queryHandler is not null
                ? queryHandler(request)
                : BillerDispatchResult.Succeeded(request.ProviderReference ?? $"PROV-{request.Reference}", "Status OK"));
        }
    }

    private sealed class StubHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            handler(request, cancellationToken);
    }

    private sealed class DelegateCallbackProcessor(
        Func<BillerCallbackProcessingRequest, Task<BillerCallbackProcessingResult>> handler) : IBillerCallbackProcessor
    {
        public Task<BillerCallbackProcessingResult> ProcessAsync(
            BillerCallbackProcessingRequest request,
            CancellationToken cancellationToken = default) => handler(request);
    }

    private sealed class NoOpHandoff : ITopUpNetCallbackHandoff
    {
        public Task HandoffAsync(NormalizedBillerCallback callback, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class ListLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }

    private sealed class MutableClock(DateTimeOffset initial) : TimeProvider
    {
        private DateTimeOffset _now = initial;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
    }
}
