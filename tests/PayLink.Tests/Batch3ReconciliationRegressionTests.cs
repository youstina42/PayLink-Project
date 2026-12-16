using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PayLink.Api.Data;
using PayLink.Api.Modules.AccountsAndWallet.Application.Interfaces;
using PayLink.Api.Modules.AccountsAndWallet.Application.Services;
using PayLink.Api.Modules.AccountsAndWallet.Infrastructure.Persistence;
using PayLink.Api.Modules.Authentication.Application;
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
using PayLink.Api.Modules.Reconciliation.Application.Configuration;
using PayLink.Api.Modules.Reconciliation.Application.DTOs;
using PayLink.Api.Modules.Reconciliation.Application.Interfaces;
using PayLink.Api.Modules.Reconciliation.Application.Services;

namespace PayLink.Tests;

public sealed class Batch3ReconciliationRegressionTests
{
    [Fact]
    public async Task Reconciliation_matching_uses_biller_reference_provider_ref_currency_and_history_order_without_false_missing_flags()
    {
        await using var env = await ReconciliationEnv.CreateAsync();
        var fileDate = new DateOnly(2026, 12, 14);
        var at = new DateTime(2026, 12, 14, 11, 0, 0, DateTimeKind.Utc);
        var otherBillerId = Guid.NewGuid();
        var otherServiceId = Guid.NewGuid();

        await using (var db = env.NewContext())
        {
            db.Billers.Add(new Biller
            {
                Id = otherBillerId,
                Code = "OTHER-B",
                Name = "Other Biller",
                ServiceType = "Water",
                Protocol = "SOAP",
                Status = "Active",
                AdapterKey = "aquaco"
            });
            db.BillerServices.Add(new BillerService
            {
                Id = otherServiceId,
                BillerId = otherBillerId,
                Name = "Water",
                MinAmount = 5m,
                MaxAmount = 10_000m,
                Status = "Active"
            });

            // 1. Completed payment matched by ProviderReference (not by amount!).
            var provMatchId = Guid.NewGuid();
            db.Payments.Add(new Payment
            {
                Id = provMatchId,
                Reference = "PL-INTERNAL-1",
                ProviderReference = "ELEC-PROV-999",
                CustomerId = env.CustomerId,
                ServiceId = env.ServiceId,
                Amount = 150m,
                Fee = 2.50m,
                Total = 152.50m,
                State = PaymentStates.Completed,
                CreatedAt = at,
                UpdatedAt = at
            });

            // 2. Unrelated payment with the SAME amount (150m) that is NOT in CSV -> must NOT be matched to another row by amount!
            db.Payments.Add(new Payment
            {
                Id = Guid.NewGuid(),
                Reference = "PL-SAME-AMOUNT-MISSING",
                CustomerId = env.CustomerId,
                ServiceId = env.ServiceId,
                Amount = 150m,
                Fee = 2.50m,
                Total = 152.50m,
                State = PaymentStates.Completed,
                CreatedAt = at,
                UpdatedAt = at
            });

            // 3. Pre-dispatch Rejected payment -> must NEVER be flagged as MISSING_FROM_SETTLEMENT!
            db.Payments.Add(new Payment
            {
                Id = Guid.NewGuid(),
                Reference = "PL-PRE-DISPATCH-REJECTED",
                CustomerId = env.CustomerId,
                ServiceId = env.ServiceId,
                Amount = 75m,
                Fee = 0m,
                Total = 75m,
                State = PaymentStates.Rejected,
                RejectionReason = "Daily limit exceeded",
                CreatedAt = at,
                UpdatedAt = at
            });

            // 4. Confirmed Failed/Refunded payment absent from settlement -> must NEVER be flagged as MISSING_FROM_SETTLEMENT!
            var refundedId = Guid.NewGuid();
            db.Payments.Add(new Payment
            {
                Id = refundedId,
                Reference = "PL-CONFIRMED-REFUNDED",
                CustomerId = env.CustomerId,
                ServiceId = env.ServiceId,
                Amount = 80m,
                Fee = 2.50m,
                Total = 82.50m,
                State = PaymentStates.Refunded,
                CreatedAt = at,
                UpdatedAt = at
            });
            // Historical identical-timestamp events with deliberately reverse GUIDs -> PaymentHistoryOrdering must resolve Refunded, not Initiated!
            db.PaymentHistoryEvents.AddRange(
                new PaymentHistoryEvent { Id = new Guid("00000001-0000-0000-0000-000000000001"), PaymentId = refundedId, FromState = PaymentStates.Failed, ToState = PaymentStates.Refunded, At = at, SequenceNumber = null },
                new PaymentHistoryEvent { Id = new Guid("00000002-0000-0000-0000-000000000002"), PaymentId = refundedId, FromState = PaymentStates.SentToBiller, ToState = PaymentStates.Failed, At = at, SequenceNumber = null },
                new PaymentHistoryEvent { Id = new Guid("00000003-0000-0000-0000-000000000003"), PaymentId = refundedId, FromState = PaymentStates.FundsHeld, ToState = PaymentStates.SentToBiller, At = at, SequenceNumber = null },
                new PaymentHistoryEvent { Id = new Guid("00000004-0000-0000-0000-000000000004"), PaymentId = refundedId, FromState = PaymentStates.Initiated, ToState = PaymentStates.FundsHeld, At = at, SequenceNumber = null },
                new PaymentHistoryEvent { Id = new Guid("00000005-0000-0000-0000-000000000005"), PaymentId = refundedId, FromState = string.Empty, ToState = PaymentStates.Initiated, At = at, SequenceNumber = null });

            // 5. Payment belonging to a DIFFERENT biller.
            db.Payments.Add(new Payment
            {
                Id = Guid.NewGuid(),
                Reference = "PL-OTHER-BILLER",
                CustomerId = env.CustomerId,
                ServiceId = otherServiceId,
                Amount = 120m,
                Fee = 2.50m,
                Total = 122.50m,
                State = PaymentStates.Completed,
                CreatedAt = at,
                UpdatedAt = at
            });

            // 6. Payment with currency mismatch in CSV.
            db.Payments.Add(new Payment
            {
                Id = Guid.NewGuid(),
                Reference = "PL-USD-ROW",
                CustomerId = env.CustomerId,
                ServiceId = env.ServiceId,
                Amount = 50m,
                Fee = 2.50m,
                Total = 52.50m,
                State = PaymentStates.Completed,
                CreatedAt = at,
                UpdatedAt = at
            });

            await db.SaveChangesAsync();
        }

        var csv =
            "Reference,ProviderReference,Amount,Currency,Status\n" +
            "BILLER-EXT-1,ELEC-PROV-999,150.00,EGP,PAID\n" +
            "PL-OTHER-BILLER,,120.00,EGP,PAID\n" +
            "PL-USD-ROW,,50.00,USD,PAID\n" +
            "PL-UNKNOWN-REF,,150.00,EGP,PAID\n";

        var result = await env.ImportAsync(fileDate, csv);
        var report = await env.GetReportAsync(result.ReportId);

        Assert.NotNull(report);
        Assert.Equal(4, result.TotalRecords);
        Assert.Equal(1, result.MatchedRecords); // Only ELEC-PROV-999 matched!
        Assert.Contains(report.Differences, d => d.Reference == "PL-OTHER-BILLER" && d.DifferenceType == "WRONG_BILLER");
        Assert.Contains(report.Differences, d => d.Reference == "PL-USD-ROW" && d.DifferenceType == "CURRENCY_MISMATCH");
        Assert.Contains(report.Differences, d => d.Reference == "PL-UNKNOWN-REF" && d.DifferenceType == "PAYMENT_NOT_FOUND");
        Assert.Contains(report.Differences, d => d.Reference == "PL-SAME-AMOUNT-MISSING" && d.DifferenceType == "MISSING_FROM_SETTLEMENT");
        Assert.DoesNotContain(report.Differences, d => d.Reference == "PL-PRE-DISPATCH-REJECTED");
        Assert.DoesNotContain(report.Differences, d => d.Reference == "PL-CONFIRMED-REFUNDED");
    }

    [Fact]
    public async Task Duplicate_import_resumes_when_processing_failed_after_initial_report_was_saved()
    {
        await using var env = await ReconciliationEnv.CreateAsync(initialBalance: 500m);
        var payment = await env.CreatePaymentAsync(
            new StubBillerAdapter(
                "electroco",
                result: BillerDispatchResult.Unknown("TIMEOUT", "Biller timed out.")),
            new CreatePaymentRequest(
                env.CustomerId,
                env.ServiceId,
                100m,
                "recon-recovery-1"));

        Assert.Equal(PaymentStates.Unknown, payment.Payment.State);
        var fileDate = DateOnly.FromDateTime(env.Clock.GetUtcNow().UtcDateTime);
        var csv = $"Reference,Amount,Status\n{payment.Payment.Reference},100.00,PAID\n";
        var adapter = new FailOnceStatusQueryAdapter(
            "electroco",
            BillerDispatchResult.Succeeded("PROV-RECOVERY-1", "Confirmed by provider"));

        await Assert.ThrowsAsync<IOException>(
            () => env.ImportWithAdapterAsync(fileDate, csv, adapter));

        await using (var afterFailure = env.NewContext())
        {
            Assert.Single(await afterFailure.SettlementFiles.ToListAsync());
            var report = Assert.Single(await afterFailure.ReconciliationReports.ToListAsync());
            Assert.Equal(0, report.MatchedCount);
            Assert.False(report.NoDifferences);
        }

        var resumed = await env.ImportWithAdapterAsync(fileDate, csv, adapter);

        Assert.True(resumed.ReconciliationProcessed);
        Assert.Equal(1, resumed.MatchedRecords);
        Assert.Equal(0, resumed.DifferenceCount);

        await using var verify = env.NewContext();
        Assert.Single(await verify.SettlementFiles.ToListAsync());
        var completedReport = Assert.Single(await verify.ReconciliationReports.ToListAsync());
        Assert.Equal(1, completedReport.MatchedCount);
        Assert.True(completedReport.NoDifferences);
        Assert.True(completedReport.IsProcessed);
        Assert.Equal(
            PaymentStates.Completed,
            (await verify.Payments.SingleAsync(item => item.Id == payment.Payment.PaymentId)).State);
        Assert.Equal(
            1,
            await verify.LedgerEntries.CountAsync(
                item => item.PaymentId == payment.Payment.PaymentId && item.Type == "CAPTURE"));
    }

    [Fact]
    public async Task Reconciliation_resolves_unknown_payment_as_completed_capturing_hold_crediting_commission_and_notifying_once()
    {
        await using var env = await ReconciliationEnv.CreateAsync(initialBalance: 500m);
        var timeoutAdapter = new StubBillerAdapter("electroco", BillerDispatchResult.Unknown("TIMEOUT", "Biller timed out."));

        var created = await env.CreatePaymentAsync(
            timeoutAdapter,
            new CreatePaymentRequest(env.CustomerId, env.ServiceId, 100m, "recon-unk-ok-1", AgentId: env.AgentId));

        Assert.Equal(PaymentStates.Unknown, created.Payment.State);
        Assert.Equal(2.50m, created.Payment.Fee);
        Assert.Equal(102.50m, created.Payment.Total);

        var fileDate = DateOnly.FromDateTime(env.Clock.GetUtcNow().UtcDateTime);
        var csv = $"Reference,ProviderReference,Amount,Status\n{created.Payment.Reference},PROV-RECON-1,100.00,PAID\n";

        var importResult = await env.ImportAsync(
            fileDate,
            csv,
            providerStatusResult: BillerDispatchResult.Succeeded("PROV-RECON-1", "Confirmed by provider"));
        Assert.Equal(1, importResult.MatchedRecords);
        Assert.Equal(1, importResult.ResolvedUnknownCount);
        Assert.Equal(0, importResult.DifferenceCount);

        // Trigger notification observer -> should emit PaymentCompleted (not stale PaymentUnknown!).
        var queue = new RecordingQueue();
        await using (var notifDb = env.NewContext())
        {
            var observer = new PaymentNotificationObserver(notifDb, queue, NullLogger<PaymentNotificationObserver>.Instance, env.Clock);
            await observer.ProcessPendingEventsAsync();
        }

        await using var verify = env.NewContext();
        var payment = await verify.Payments.AsNoTracking().SingleAsync(p => p.Id == created.Payment.PaymentId);
        Assert.Equal(PaymentStates.Completed, payment.State);
        Assert.False(payment.AwaitingReconciliation);
        Assert.Equal("PROV-RECON-1", payment.ProviderReference);
        Assert.Equal(2.50m, payment.Fee);
        Assert.Equal(102.50m, payment.Total);
        Assert.Equal(1.00m, payment.CommissionAmount);

        var hold = await verify.FundsHolds.AsNoTracking().SingleAsync(h => h.PaymentId == payment.Id);
        Assert.Equal("CAPTURED", hold.Status);
        Assert.Equal(1, await verify.LedgerEntries.CountAsync(l => l.PaymentId == payment.Id && l.Type == "CAPTURE"));
        Assert.Equal(1, await verify.AgentCommissions.CountAsync(c => c.PaymentId == payment.Id && c.Amount == 1.00m));
        Assert.Equal(1, await verify.AuditLogEntries.CountAsync(a => a.EntityId == payment.Id && a.Action == "ReconciliationPaymentCompleted"));
        Assert.All(await verify.RetryAttempts.Where(r => r.PaymentId == payment.Id).ToListAsync(), r => Assert.NotNull(r.ExecutedAt));

        var notifications = await verify.Notifications.AsNoTracking().Where(n => n.PaymentId == payment.Id).ToListAsync();
        Assert.Contains(notifications, n => n.Channel == "SMS" && n.TemplateKey == "PaymentCompleted");
        Assert.Contains(notifications, n => n.Channel == "PUSH" && n.TemplateKey == "PaymentCompleted");
        Assert.DoesNotContain(notifications, n => n.TemplateKey == "PaymentUnknown");
    }

    [Fact]
    public async Task Reconciliation_resolves_unknown_payment_as_failed_and_refunded_on_provider_confirmation_and_notifies_customer()
    {
        await using var env = await ReconciliationEnv.CreateAsync(initialBalance: 500m);
        var timeoutAdapter = new StubBillerAdapter("electroco", BillerDispatchResult.Unknown("TIMEOUT", "Biller timed out."));

        // Payment 1: explicit FAILED row in settlement file.
        var explicitFail = await env.CreatePaymentAsync(
            timeoutAdapter,
            new CreatePaymentRequest(env.CustomerId, env.ServiceId, 100m, "recon-unk-fail-1", AgentId: env.AgentId));

        // Payment 2 is absent from the file; the provider query independently confirms failure.
        var absentFinal = await env.CreatePaymentAsync(
            timeoutAdapter,
            new CreatePaymentRequest(env.CustomerId, env.ServiceId, 50m, "recon-unk-fail-2", AgentId: env.AgentId));

        await using (var setup = env.NewContext())
        {
            var p2 = await setup.Payments.SingleAsync(p => p.Id == absentFinal.Payment.PaymentId);
            p2.AwaitingReconciliation = true;
            await setup.SaveChangesAsync();
        }

        var fileDate = DateOnly.FromDateTime(env.Clock.GetUtcNow().UtcDateTime);
        var csv = $"Reference,Amount,Status\n{explicitFail.Payment.Reference},100.00,FAILED\n";

        // File age/finality are irrelevant; only the configured provider response confirms failure.
        env.Clock.Advance(TimeSpan.FromDays(1));

        var importResult = await env.ImportAsync(
            fileDate,
            csv,
            isAuthoritativeFinal: false,
            providerStatusResult: BillerDispatchResult.Failed("PAYMENT_DECLINED", "Confirmed nonpayment"));
        Assert.Equal(2, importResult.ResolvedUnknownCount);
        Assert.Equal(0, importResult.DifferenceCount);

        await using (var notifDb = env.NewContext())
        {
            var observer = new PaymentNotificationObserver(notifDb, new RecordingQueue(), NullLogger<PaymentNotificationObserver>.Instance, env.Clock);
            await observer.ProcessPendingEventsAsync();
        }

        await using var verify = env.NewContext();
        foreach (var id in new[] { explicitFail.Payment.PaymentId, absentFinal.Payment.PaymentId })
        {
            var payment = await verify.Payments.AsNoTracking().SingleAsync(p => p.Id == id);
            Assert.Equal(PaymentStates.Refunded, payment.State);
            Assert.False(payment.AwaitingReconciliation);
            Assert.Equal("RELEASED", (await verify.FundsHolds.AsNoTracking().SingleAsync(h => h.PaymentId == id)).Status);
            Assert.Equal(1, await verify.LedgerEntries.CountAsync(l => l.PaymentId == id && l.Type == "RELEASE"));
            Assert.Equal(0, await verify.LedgerEntries.CountAsync(l => l.PaymentId == id && l.Type == "CAPTURE"));
            Assert.Equal(0, await verify.AgentCommissions.CountAsync(c => c.PaymentId == id));
            Assert.Equal(1, await verify.AuditLogEntries.CountAsync(a => a.EntityId == id && a.Action == "ReconciliationPaymentRefunded"));
            Assert.Contains(
                await verify.Notifications.AsNoTracking().Where(n => n.PaymentId == id).ToListAsync(),
                n => n.Channel == "SMS" && n.TemplateKey == "PaymentFailedWithReason");
        }

        var balance = await env.GetCustomerBalanceAsync();
        Assert.Equal(500m, balance.AvailableBalance);
        Assert.Equal(0m, balance.HeldBalance);
    }

    [Fact]
    public async Task Reconciliation_never_refunds_unknown_payment_without_provider_confirmation_or_on_amount_mismatch()
    {
        await using var env = await ReconciliationEnv.CreateAsync(initialBalance: 1000m);
        var timeoutAdapter = new StubBillerAdapter("electroco", BillerDispatchResult.Unknown("TIMEOUT", "Timed out"));

        // 1. AwaitingReconciliation = true and absent from the settlement file -> still needs provider confirmation.
        var nonAuthAbsent = await env.CreatePaymentAsync(
            timeoutAdapter,
            new CreatePaymentRequest(env.CustomerId, env.ServiceId, 100m, "safe-nonauth-1"));
        await using (var setup = env.NewContext())
        {
            (await setup.Payments.SingleAsync(p => p.Id == nonAuthAbsent.Payment.PaymentId)).AwaitingReconciliation = true;
            await setup.SaveChangesAsync();
        }

        // 2. Retries still pending (AwaitingReconciliation = false), also absent and unconfirmed.
        var pendingRetries = await env.CreatePaymentAsync(
            timeoutAdapter,
            new CreatePaymentRequest(env.CustomerId, env.ServiceId, 80m, "safe-pending-2"));

        // 3. Present as PAID but with wrong amount (95.00 instead of 60.00) -> MUST remain Unknown + held + flagged!
        var amountMismatch = await env.CreatePaymentAsync(
            timeoutAdapter,
            new CreatePaymentRequest(env.CustomerId, env.ServiceId, 60m, "safe-amt-3"));

        var fileDate = DateOnly.FromDateTime(env.Clock.GetUtcNow().UtcDateTime);
        var csv = $"Reference,Amount,Status\n{amountMismatch.Payment.Reference},95.00,PAID\n";
        env.Clock.Advance(TimeSpan.FromDays(1)); // Close the settlement period.

        var result = await env.ImportAsync(fileDate, csv, isAuthoritativeFinal: false);
        Assert.Equal(0, result.ResolvedUnknownCount);
        Assert.Equal(3, result.DifferenceCount);

        await using var verify = env.NewContext();
        foreach (var id in new[] { nonAuthAbsent.Payment.PaymentId, pendingRetries.Payment.PaymentId, amountMismatch.Payment.PaymentId })
        {
            var payment = await verify.Payments.AsNoTracking().SingleAsync(p => p.Id == id);
            Assert.Equal(PaymentStates.Unknown, payment.State);
            Assert.Equal("ACTIVE", (await verify.FundsHolds.AsNoTracking().SingleAsync(h => h.PaymentId == id)).Status);
            Assert.Equal(0, await verify.LedgerEntries.CountAsync(l => l.PaymentId == id && (l.Type == "CAPTURE" || l.Type == "RELEASE")));
        }

        // A caller-supplied finality claim cannot replace a definitive provider status.
        var csv2 = $"Reference,Amount,Status\n{amountMismatch.Payment.Reference},95.00,PENDING\n";
        var result2 = await env.ImportAsync(fileDate, csv2, isAuthoritativeFinal: true);
        Assert.Equal(0, result2.ResolvedUnknownCount);

        await using var verify2 = env.NewContext();
        Assert.Equal(PaymentStates.Unknown, (await verify2.Payments.SingleAsync(p => p.Id == nonAuthAbsent.Payment.PaymentId)).State);
        Assert.Equal(PaymentStates.Unknown, (await verify2.Payments.SingleAsync(p => p.Id == pendingRetries.Payment.PaymentId)).State);
        Assert.Equal(PaymentStates.Unknown, (await verify2.Payments.SingleAsync(p => p.Id == amountMismatch.Payment.PaymentId)).State);
    }

    [Fact]
    public async Task HardCase7_failed_payment_listed_as_paid_in_settlement_flags_discrepancy_without_recharging_and_enforces_authorized_manual_resolution()
    {
        await using var env = await ReconciliationEnv.CreateAsync(initialBalance: 500m);
        var failAdapter = new StubBillerAdapter("electroco", BillerDispatchResult.Failed("ERR-500", "Biller refused"));

        var failed = await env.CreatePaymentAsync(
            failAdapter,
            new CreatePaymentRequest(env.CustomerId, env.ServiceId, 100m, "hc7-pay-1"));
        Assert.Equal(PaymentStates.Refunded, failed.Payment.State);

        var fileDate = DateOnly.FromDateTime(env.Clock.GetUtcNow().UtcDateTime);
        var csv = $"Reference,Amount,Status\n{failed.Payment.Reference},100.00,PAID\n";
        var importResult = await env.ImportAsync(fileDate, csv);

        Assert.Equal(0, importResult.MatchedRecords);
        Assert.Equal(1, importResult.DifferenceCount);

        var report = await env.GetReportAsync(importResult.ReportId);
        Assert.NotNull(report);
        var diff = Assert.Single(report.Differences);
        Assert.Equal("STATUS_MISMATCH", diff.DifferenceType);
        Assert.Equal("PAID", diff.SettlementStatus);
        Assert.Equal("FAILED", diff.PayLinkStatus);
        Assert.False(diff.Resolved);

        // Payment and wallet MUST remain untouched (never auto-converted to Completed or recharged!).
        await using (var check = env.NewContext())
        {
            var payment = await check.Payments.AsNoTracking().SingleAsync(p => p.Id == failed.Payment.PaymentId);
            Assert.Equal(PaymentStates.Refunded, payment.State);
            Assert.Equal(0, await check.LedgerEntries.CountAsync(l => l.PaymentId == payment.Id && l.Type == "CAPTURE"));
        }

        var balance = await env.GetCustomerBalanceAsync();
        Assert.Equal(500m, balance.AvailableBalance);
        Assert.Equal(0m, balance.HeldBalance);

        // Detail endpoint includes sanitized evidence for support investigation.
        await using (var serviceDb = env.NewContext())
        {
            var reconService = env.CreateReconciliationService(serviceDb);
            var detail = await reconService.GetDifferenceByIdAsync(diff.Id);
            Assert.NotNull(detail);
            Assert.NotNull(detail.EvidenceJson);
            Assert.Contains(failed.Payment.Reference, detail.EvidenceJson);

            // Customer is forbidden from resolving discrepancies.
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                reconService.ResolveDifferenceAsync(diff.Id, env.CustomerId, new ResolveDifferenceRequest("Customer attempt")));

            // Empty reason is rejected.
            await Assert.ThrowsAsync<ArgumentException>(() =>
                reconService.ResolveDifferenceAsync(diff.Id, env.SupportId, new ResolveDifferenceRequest("   ")));

            // Authorized support staff resolves with reason and explicit decision.
            var resolved = await reconService.ResolveDifferenceAsync(
                diff.Id,
                env.SupportId,
                new ResolveDifferenceRequest("Escalated to ElectroCo billing team for manual reversal.", "ESCALATED_TO_BILLER"));

            Assert.NotNull(resolved);
            Assert.True(resolved.Resolved);
            Assert.Equal(env.SupportId, resolved.ResolvedByUserId);
            Assert.Equal("ESCALATED_TO_BILLER", resolved.ResolutionDecision);
            Assert.NotNull(resolved.ResolvedAt);

            // Duplicate resolution is rejected with conflict.
            await Assert.ThrowsAsync<ReconciliationConflictException>(() =>
                reconService.ResolveDifferenceAsync(
                    diff.Id,
                    env.SupportId,
                    new ResolveDifferenceRequest("Duplicate decision", "REVIEWED_NO_FINANCIAL_CHANGE")));

            var audit = await serviceDb.AuditLogEntries.AsNoTracking()
                .SingleAsync(a => a.EntityId == diff.Id && a.Action == "ReconciliationDifferenceResolved");
            Assert.Equal(env.SupportId, audit.ActorUserId);
            Assert.Contains("\"FinancialSettlementPerformed\":false", audit.NewValue);
        }
    }

    [Fact]
    public async Task Settlement_import_validates_files_replays_identical_imports_and_tracks_revisions_for_corrected_files()
    {
        await using var env = await ReconciliationEnv.CreateAsync();
        var fileDate = new DateOnly(2026, 12, 14);

        // Invalid status, >2 decimal places, oversized file -> all rejected with zero persisted rows!
        await Assert.ThrowsAsync<ArgumentException>(() =>
            env.ImportAsync(fileDate, "Reference,Amount,Status\nPL-1,10.00,BOGUS_STATUS\n"));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            env.ImportAsync(fileDate, "Reference,Amount,Status\nPL-1,10.123,PAID\n"));
        await Assert.ThrowsAsync<SettlementFileTooLargeException>(() =>
            env.ImportAsync(fileDate, "Reference,Amount,Status\n" + new string('A', 2000), maxBytes: 1024));

        await using (var check = env.NewContext())
        {
            Assert.Equal(0, await check.SettlementFiles.CountAsync());
            Assert.Equal(0, await check.ReconciliationReports.CountAsync());
        }

        // First valid import (with duplicate reference inside file).
        var csvV1 = "Reference,Amount,Status\nPL-DUP,10.00,PAID\nPL-DUP,10.00,PAID\n";
        var first = await env.ImportAsync(fileDate, csvV1);
        Assert.False(first.IsDuplicateReplay);
        Assert.Equal(1, first.RevisionNumber);

        // Exact identical replay (even with CRLF vs LF) -> returns existing report without creating a second file!
        var replay = await env.ImportAsync(fileDate, csvV1.Replace("\n", "\r\n"));
        Assert.True(replay.IsDuplicateReplay);
        Assert.Equal(first.SettlementFileId, replay.SettlementFileId);
        Assert.Equal(first.ReportId, replay.ReportId);

        // Corrected settlement file (different content hash) -> creates Revision 2 and preserves Revision 1 history!
        var csvV2 = "Reference,Amount,Status\nPL-DUP,10.00,PAID\n";
        var corrected = await env.ImportAsync(fileDate, csvV2);
        Assert.False(corrected.IsDuplicateReplay);
        Assert.Equal(2, corrected.RevisionNumber);
        Assert.NotEqual(first.ReportId, corrected.ReportId);

        await using var verify = env.NewContext();
        Assert.Equal(2, await verify.SettlementFiles.CountAsync());
        Assert.Equal(2, await verify.ReconciliationReports.CountAsync());
    }

    [Fact]
    public async Task Daily_reconciliation_job_isolates_failures_handles_missing_files_bounds_retries_and_recovers_expired_leases()
    {
        await using var env = await ReconciliationEnv.CreateAsync();
        var billerB = Guid.NewGuid();
        var billerC = Guid.NewGuid();
        var reportDate = new DateOnly(2026, 12, 14);

        await using (var setup = env.NewContext())
        {
            setup.Billers.AddRange(
                new Biller { Id = billerB, Code = "AQUA-DAILY", Name = "Aqua Daily", ServiceType = "Water", Protocol = "SOAP", Status = "Active", AdapterKey = "aquaco" },
                new Biller { Id = billerC, Code = "TOPUP-DAILY", Name = "TopUp Daily", ServiceType = "Mobile", Protocol = "REST", Status = "Active", AdapterKey = "topupnet" });
            await setup.SaveChangesAsync();
        }

        var billerCAttempts = 0;
        var source = new DelegateFileSource((biller, _) =>
        {
            if (biller.Id == env.BillerId)
            {
                return Task.FromResult(SettlementFileFetchResult.Available(
                    new MemoryStream(Encoding.UTF8.GetBytes("Reference,Amount,Status\nPL-DAILY-1,10.00,PAID\n"))));
            }

            if (biller.Id == billerB)
            {
                return Task.FromResult(SettlementFileFetchResult.NotAvailable("File not delivered yet."));
            }

            billerCAttempts++;
            throw new IOException("Transient SFTP outage");
        });

        var options = Options.Create(new ReconciliationOptions
        {
            MaxJobRetries = 2,
            RetryDelayMinutes = [5, 10],
            ClaimLeaseMinutes = 5
        });

        await using (var db = env.NewContext())
        {
            var jobService = new DailyReconciliationJobService(
                db,
                env.CreateReconciliationService(db),
                source,
                options: options,
                timeProvider: env.Clock);

            var run1 = await jobService.RunForDateAsync(reportDate, "worker-1");
            Assert.Equal(3, run1.BillersChecked);
            Assert.Equal(1, run1.ReportsGenerated);
            Assert.Equal(1, run1.FilesUnavailable);
            Assert.Equal(1, run1.Failures);

            // Advance past retry 1 (5 min) and retry 2 (10 min) -> bounded retries exhaust at AttemptCount = 3 (1 + 2 retries).
            env.Clock.Advance(TimeSpan.FromMinutes(6));
            await jobService.RunForDateAsync(reportDate, "worker-1");
            env.Clock.Advance(TimeSpan.FromMinutes(11));
            await jobService.RunForDateAsync(reportDate, "worker-1");
            env.Clock.Advance(TimeSpan.FromMinutes(30));
            await jobService.RunForDateAsync(reportDate, "worker-1");
        }

        Assert.Equal(3, billerCAttempts); // Never retries infinitely!

        // Simulate crashed worker lease (Status = RUNNING with expired ClaimedUntil) on billerB and verify recovery!
        await using (var crashDb = env.NewContext())
        {
            var jobB = await crashDb.ReconciliationJobRuns.SingleAsync(j => j.BillerId == billerB && j.ReportDate == reportDate);
            jobB.Status = "RUNNING";
            jobB.AttemptCount = 1;
            jobB.ClaimOwner = "dead-worker";
            jobB.ClaimedUntil = env.Clock.GetUtcNow().UtcDateTime.AddMinutes(-1);
            await crashDb.SaveChangesAsync();
        }

        var recoveredSource = new DelegateFileSource((biller, _) =>
            biller.Id == billerB
                ? Task.FromResult(SettlementFileFetchResult.Available(
                    new MemoryStream(Encoding.UTF8.GetBytes("Reference,Amount,Status\nPL-RECOVERED,20.00,PAID\n"))))
                : Task.FromResult(SettlementFileFetchResult.NotAvailable("n/a")));

        await using (var recoverDb = env.NewContext())
        {
            var jobService = new DailyReconciliationJobService(
                recoverDb,
                env.CreateReconciliationService(recoverDb),
                recoveredSource,
                options: options,
                timeProvider: env.Clock);
            var recoveryRun = await jobService.RunForDateAsync(reportDate, "worker-2");
            Assert.Equal(1, recoveryRun.ReportsGenerated);

            var recoveredJob = await recoverDb.ReconciliationJobRuns.AsNoTracking()
                .SingleAsync(j => j.BillerId == billerB && j.ReportDate == reportDate);
            Assert.Equal("COMPLETED", recoveredJob.Status);
            Assert.NotNull(recoveredJob.ReportId);
        }
    }

    [Fact]
    public async Task Reconciliation_http_endpoints_enforce_auth_persisted_actors_pagination_problem_details_and_openapi()
    {
        const string signingKey = "batch3-reconciliation-http-test-signing-key-32bytes!";
        const string password = "StrongPassword!123";
        var dbName = $"Batch3Http-{Guid.NewGuid():N}";
        var supportId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var billerId = Guid.NewGuid();
        var serviceId = Guid.NewGuid();

        await using var app = Program.BuildApplication(
            ["--environment=Development"],
            configureBuilder: builder =>
            {
                builder.WebHost.UseTestServer();
                builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:DefaultConnection"] = "Server=localhost;Database=UnusedInMemory;Trusted_Connection=True;",
                    ["Authentication:Jwt:SigningKey"] = signingKey,
                    ["BillerIntegration:TopUpNet:CallbackSecret"] = "test-topupnet-callback-secret-for-http-test",
                    ["BillerIntegration:ElectroCo:SigningSecret"] = "test-electroco-signing-secret-for-http-test",
                    ["Payments:UseSimulatedBillerAdapter"] = "true",
                    ["Reconciliation:Enabled"] = "false",
                    ["Reconciliation:MaxSettlementFileBytes"] = "2048"
                });
            },
            configureServices: services =>
            {
                services.RemoveAll<Microsoft.EntityFrameworkCore.Infrastructure.IDbContextOptionsConfiguration<PayLinkDbContext>>();
                services.RemoveAll<DbContextOptions<PayLinkDbContext>>();
                services.RemoveAll<PayLinkDbContext>();
                services.AddDbContext<PayLinkDbContext>(opts =>
                    opts.UseInMemoryDatabase(dbName)
                        .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)));
                services.RemoveAll<Microsoft.Extensions.Hosting.IHostedService>();
                services.RemoveAll<INotificationQueue>();
                services.AddSingleton<INotificationQueue, RecordingQueue>();
            });

        await app.StartAsync();

        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PayLinkDbContext>();
            var hasher = new PasswordHasher<User>();
            var support = new User { Id = supportId, Name = "Support Staff", Role = "Support", CreatedAt = DateTime.UtcNow };
            support.PasswordHash = hasher.HashPassword(support, password);
            var customer = new User { Id = customerId, Name = "Regular Customer", Role = "Customer", CreatedAt = DateTime.UtcNow };
            customer.PasswordHash = hasher.HashPassword(customer, password);
            db.Users.AddRange(support, customer);
            db.Billers.Add(new Biller
            {
                Id = billerId,
                Code = "HTTP-ELEC",
                Name = "HTTP ElectroCo",
                ServiceType = "Electricity",
                Protocol = "REST",
                Status = "Active",
                AdapterKey = "electroco"
            });
            db.BillerServices.Add(new BillerService
            {
                Id = serviceId,
                BillerId = billerId,
                Name = "Electricity",
                MinAmount = 5m,
                MaxAmount = 10_000m,
                Status = "Active"
            });
            await db.SaveChangesAsync();
        }

        using var client = app.GetTestClient();

        // 1. OpenAPI exposes all 7 Reconciliation endpoints.
        using var openApiResponse = await client.GetAsync("/openapi/v1.json");
        openApiResponse.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await openApiResponse.Content.ReadAsStringAsync());
        var paths = doc.RootElement.GetProperty("paths");
        Assert.True(paths.TryGetProperty("/api/reconciliation/settlement-files", out _));
        Assert.True(paths.TryGetProperty("/api/reconciliation/reports", out _));
        Assert.True(paths.TryGetProperty("/api/reconciliation/reports/{reportId}", out _));
        Assert.True(paths.TryGetProperty("/api/reconciliation/reports/{reportId}/differences", out _));
        Assert.True(paths.TryGetProperty("/api/reconciliation/differences/open", out _));
        Assert.True(paths.TryGetProperty("/api/reconciliation/differences/{differenceId}", out _));
        Assert.True(paths.TryGetProperty("/api/reconciliation/differences/{differenceId}/resolve", out _));

        // 2. Anonymous -> 401; Customer -> 403.
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/reconciliation/reports")).StatusCode);
        var customerToken = await GetTokenAsync(client, customerId, password);
        using (var req = new HttpRequestMessage(HttpMethod.Get, "/api/reconciliation/reports"))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", customerToken);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(req)).StatusCode);
        }

        var supportToken = await GetTokenAsync(client, supportId, password);

        // 3. Unsupported media type -> 415; oversized CSV -> 413.
        using (var wrongType = new HttpRequestMessage(HttpMethod.Post, $"/api/reconciliation/settlement-files?billerId={billerId}&fileDate=2026-12-14"))
        {
            wrongType.Headers.Authorization = new AuthenticationHeaderValue("Bearer", supportToken);
            wrongType.Content = new StringContent("{}", Encoding.UTF8, "application/json");
            Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await client.SendAsync(wrongType)).StatusCode);
        }

        using (var tooLarge = new HttpRequestMessage(HttpMethod.Post, $"/api/reconciliation/settlement-files?billerId={billerId}&fileDate=2026-12-14"))
        {
            tooLarge.Headers.Authorization = new AuthenticationHeaderValue("Bearer", supportToken);
            tooLarge.Content = new StringContent("Reference,Amount,Status\n" + new string('X', 3000), Encoding.UTF8, "text/csv");
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await client.SendAsync(tooLarge)).StatusCode);
        }

        // 4. Import valid CSV -> 201 Created; duplicate replay -> 200 OK.
        const string csv = "Reference,Amount,Status\nPL-HTTP-MISS,45.00,PAID\n";
        ImportSettlementResult imported;
        using (var upload = new HttpRequestMessage(
                   HttpMethod.Post,
                   $"/api/reconciliation/settlement-files?billerId={billerId}&fileDate=2026-12-14&isAuthoritativeFinal=true"))
        {
            upload.Headers.Authorization = new AuthenticationHeaderValue("Bearer", supportToken);
            upload.Content = new StringContent(csv, Encoding.UTF8, "text/csv");
            using var resp = await client.SendAsync(upload);
            Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
            imported = (await resp.Content.ReadFromJsonAsync<ImportSettlementResult>())!;
            Assert.False(imported.IsDuplicateReplay);
        }

        await using (var verifyUploadScope = app.Services.CreateAsyncScope())
        {
            var db = verifyUploadScope.ServiceProvider.GetRequiredService<PayLinkDbContext>();
            var importedFile = await db.SettlementFiles.AsNoTracking()
                .SingleAsync(file => file.Id == imported.SettlementFileId);
            Assert.False(importedFile.IsAuthoritativeFinal);
        }

        using (var replay = new HttpRequestMessage(HttpMethod.Post, $"/api/reconciliation/settlement-files?billerId={billerId}&fileDate=2026-12-14"))
        {
            replay.Headers.Authorization = new AuthenticationHeaderValue("Bearer", supportToken);
            replay.Content = new StringContent(csv, Encoding.UTF8, "text/csv");
            using var resp = await client.SendAsync(replay);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            var replayBody = (await resp.Content.ReadFromJsonAsync<ImportSettlementResult>())!;
            Assert.True(replayBody.IsDuplicateReplay);
            Assert.Equal(imported.ReportId, replayBody.ReportId);
        }

        // 5. List reports, list report differences, get difference detail, resolve + duplicate 409!
        using (var listReq = new HttpRequestMessage(HttpMethod.Get, $"/api/reconciliation/reports?billerId={billerId}&hasDifferences=true&page=1&pageSize=10"))
        {
            listReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", supportToken);
            using var resp = await client.SendAsync(listReq);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            var paged = (await resp.Content.ReadFromJsonAsync<PagedResult<ReconciliationReportSummaryResponse>>())!;
            Assert.Equal(1, paged.TotalCount);
            Assert.Single(paged.Items);
        }

        Guid differenceId;
        using (var diffsReq = new HttpRequestMessage(HttpMethod.Get, $"/api/reconciliation/reports/{imported.ReportId}/differences?resolved=false&differenceType=PAYMENT_NOT_FOUND"))
        {
            diffsReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", supportToken);
            using var resp = await client.SendAsync(diffsReq);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            var paged = (await resp.Content.ReadFromJsonAsync<PagedResult<ReconciliationDifferenceResponse>>())!;
            differenceId = Assert.Single(paged.Items).Id;
        }

        using (var detailReq = new HttpRequestMessage(HttpMethod.Get, $"/api/reconciliation/differences/{differenceId}"))
        {
            detailReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", supportToken);
            using var resp = await client.SendAsync(detailReq);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            var detail = (await resp.Content.ReadFromJsonAsync<ReconciliationDifferenceDetailResponse>())!;
            Assert.Equal("PL-HTTP-MISS", detail.Reference);
            Assert.NotNull(detail.EvidenceJson);
        }

        using (var badResolve = new HttpRequestMessage(HttpMethod.Post, $"/api/reconciliation/differences/{differenceId}/resolve"))
        {
            badResolve.Headers.Authorization = new AuthenticationHeaderValue("Bearer", supportToken);
            badResolve.Content = JsonContent.Create(new ResolveDifferenceRequest("  "));
            Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(badResolve)).StatusCode);
        }

        using (var resolveReq = new HttpRequestMessage(HttpMethod.Post, $"/api/reconciliation/differences/{differenceId}/resolve"))
        {
            resolveReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", supportToken);
            resolveReq.Content = JsonContent.Create(new ResolveDifferenceRequest("Verified manual biller adjustment", "CONFIRMED_DISCREPANCY"));
            using var resp = await client.SendAsync(resolveReq);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            var resolved = (await resp.Content.ReadFromJsonAsync<ReconciliationDifferenceDetailResponse>())!;
            Assert.True(resolved.Resolved);
            Assert.Equal(supportId, resolved.ResolvedByUserId);
            Assert.Equal("CONFIRMED_DISCREPANCY", resolved.ResolutionDecision);
        }

        using (var dupResolve = new HttpRequestMessage(HttpMethod.Post, $"/api/reconciliation/differences/{differenceId}/resolve"))
        {
            dupResolve.Headers.Authorization = new AuthenticationHeaderValue("Bearer", supportToken);
            dupResolve.Content = JsonContent.Create(new ResolveDifferenceRequest("Second resolve"));
            Assert.Equal(HttpStatusCode.Conflict, (await client.SendAsync(dupResolve)).StatusCode);
        }
    }

    private static async Task<string> GetTokenAsync(HttpClient client, Guid userId, string password)
    {
        using var response = await client.PostAsJsonAsync(
            "/api/auth/token",
            new CreateAccessTokenRequest(userId, password));
        response.EnsureSuccessStatusCode();
        var token = await response.Content.ReadFromJsonAsync<AccessTokenResponse>();
        return token!.AccessToken;
    }

    internal sealed class ReconciliationEnv : IAsyncDisposable
    {
        private readonly DbContextOptions<PayLinkDbContext> _dbOptions;

        private ReconciliationEnv(
            DbContextOptions<PayLinkDbContext> dbOptions,
            Guid customerId,
            Guid agentId,
            Guid supportId,
            Guid billerId,
            Guid serviceId,
            MutableClock clock)
        {
            _dbOptions = dbOptions;
            CustomerId = customerId;
            AgentId = agentId;
            SupportId = supportId;
            BillerId = billerId;
            ServiceId = serviceId;
            Clock = clock;
        }

        public Guid CustomerId { get; }
        public Guid AgentId { get; }
        public Guid SupportId { get; }
        public Guid BillerId { get; }
        public Guid ServiceId { get; }
        public MutableClock Clock { get; }

        public PayLinkDbContext NewContext() => new(_dbOptions);

        public static async Task<ReconciliationEnv> CreateAsync(decimal initialBalance = 1_000m)
        {
            var clock = new MutableClock(new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.Zero));
            var dbOptions = new DbContextOptionsBuilder<PayLinkDbContext>()
                .UseInMemoryDatabase($"Batch3Recon-{Guid.NewGuid():N}")
                .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
                .Options;

            var customerId = Guid.NewGuid();
            var agentId = Guid.NewGuid();
            var supportId = Guid.NewGuid();
            var billerId = Guid.NewGuid();
            var serviceId = Guid.NewGuid();
            var walletId = Guid.NewGuid();
            var now = clock.GetUtcNow().UtcDateTime;

            await using var db = new PayLinkDbContext(dbOptions);
            db.Users.AddRange(
                new User { Id = customerId, Name = "Recon Customer", Role = "Customer", PasswordHash = "h", CreatedAt = now },
                new User { Id = agentId, Name = "Recon Agent", Role = "Agent", PasswordHash = "h", CreatedAt = now },
                new User { Id = supportId, Name = "Recon Support", Role = "Support", PasswordHash = "h", CreatedAt = now });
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
                Amount = initialBalance,
                Currency = "EGP",
                Reason = "Seed balance",
                CreatedAt = now
            });
            db.LimitRules.AddRange(
                new LimitRule { Id = Guid.NewGuid(), VerificationLevel = "Basic", MinPayment = 5m, MaxPayment = 10_000m, DailyLimit = 5_000m },
                new LimitRule { Id = Guid.NewGuid(), VerificationLevel = "Verified", MinPayment = 5m, MaxPayment = 10_000m, DailyLimit = 30_000m });
            db.Billers.Add(new Biller
            {
                Id = billerId,
                Code = "ELEC-B3",
                Name = "ElectroCo Batch3",
                ServiceType = "Electricity",
                Protocol = "REST",
                Status = "Active",
                AdapterKey = "electroco"
            });
            db.BillerServices.Add(new BillerService
            {
                Id = serviceId,
                BillerId = billerId,
                Name = "Electricity",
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

            return new ReconciliationEnv(dbOptions, customerId, agentId, supportId, billerId, serviceId, clock);
        }

        public async Task<CreatePaymentOutcome> CreatePaymentAsync(IPaymentBillerAdapter adapter, CreatePaymentRequest request)
        {
            await using var sp = BuildProvider(adapter);
            await using var scope = sp.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<IPaymentProcessingService>().CreatePaymentAsync(request);
        }

        public async Task<ImportSettlementResult> ImportAsync(
            DateOnly fileDate,
            string csv,
            bool isAuthoritativeFinal = false,
            long? maxBytes = null,
            BillerDispatchResult? providerStatusResult = null)
        {
            await using var sp = BuildProvider(
                new StubBillerAdapter("electroco", queryStatusResult: providerStatusResult),
                maxBytes);
            await using var scope = sp.CreateAsyncScope();
            var recon = scope.ServiceProvider.GetRequiredService<IReconciliationService>();
            await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));
            // Authoritative files model the trusted automated source (no human actor).
            return await recon.ImportAsync(BillerId, fileDate, stream, isAuthoritativeFinal, isAuthoritativeFinal ? null : SupportId);
        }

        public async Task<ImportSettlementResult> ImportAsActorAsync(
            DateOnly fileDate,
            string csv,
            bool claimAuthoritativeFinal,
            Guid? actorUserId,
            BillerDispatchResult? providerStatusResult = null)
        {
            await using var sp = BuildProvider(
                new StubBillerAdapter("electroco", queryStatusResult: providerStatusResult));
            await using var scope = sp.CreateAsyncScope();
            var recon = scope.ServiceProvider.GetRequiredService<IReconciliationService>();
            await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));
            return await recon.ImportAsync(BillerId, fileDate, stream, claimAuthoritativeFinal, actorUserId);
        }

        public async Task<ImportSettlementResult> ImportWithAdapterAsync(
            DateOnly fileDate,
            string csv,
            IPaymentBillerAdapter adapter)
        {
            await using var sp = BuildProvider(adapter);
            await using var scope = sp.CreateAsyncScope();
            var recon = scope.ServiceProvider.GetRequiredService<IReconciliationService>();
            await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));
            return await recon.ImportAsync(
                BillerId,
                fileDate,
                stream,
                isAuthoritativeFinal: false,
                actorUserId: SupportId);
        }

        public async Task<ReconciliationReportResponse?> GetReportAsync(Guid reportId)
        {
            await using var db = NewContext();
            return await CreateReconciliationService(db).GetReportAsync(reportId);
        }

        public async Task<PayLink.Api.Modules.AccountsAndWallet.Application.DTOs.WalletBalanceDto> GetCustomerBalanceAsync()
        {
            await using var db = NewContext();
            var actor = new TestAccountsAndWalletActorContext();
            actor.Authenticate(CustomerId, "Customer");
            return await new AccountsAndWalletService(new EfAccountsAndWalletRepository(db), actor, Clock)
                .GetWalletBalanceAsync(CustomerId);
        }

        public ReconciliationService CreateReconciliationService(PayLinkDbContext db) =>
            new(db, timeProvider: Clock);

        private ServiceProvider BuildProvider(IPaymentBillerAdapter adapter, long? maxBytes = null)
        {
            var services = new ServiceCollection();
            services.AddScoped(_ => NewContext());
            services.AddSingleton<TimeProvider>(Clock);
            services.AddSingleton(Options.Create(new PaymentsOptions()));
            services.AddSingleton(Options.Create(new FeesAndCommissionsOptions()));
            services.AddSingleton(Options.Create(new ReconciliationOptions
            {
                MaxSettlementFileBytes = maxBytes ?? 5 * 1024 * 1024
            }));
            services.AddScoped<IAccountsAndWalletRepository, EfAccountsAndWalletRepository>();
            services.AddScoped<IAccountsAndWalletService, AccountsAndWalletService>();
            var inner = new TestAccountsAndWalletActorContext();
            inner.Authenticate(CustomerId, "Customer");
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
            services.AddScoped<IPaymentReconciliationSettlementService, PaymentReconciliationSettlementService>();
            services.AddScoped<IReconciliationService, ReconciliationService>();
            return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        }

        public async ValueTask DisposeAsync()
        {
            await using var db = NewContext();
            await db.Database.EnsureDeletedAsync();
        }
    }

    internal sealed class StubBillerAdapter(
        string adapterKey,
        BillerDispatchResult? result = null,
        BillerDispatchResult? queryStatusResult = null) : IPaymentBillerAdapter
    {
        public bool CanHandle(string candidate) => string.Equals(candidate, adapterKey, StringComparison.OrdinalIgnoreCase);
        public Task<BillerDispatchResult> SendAsync(BillerDispatchRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(result ?? BillerDispatchResult.Succeeded($"PROV-{request.Reference}", "OK"));
        public Task<BillerDispatchResult> QueryStatusAsync(BillerDispatchRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(queryStatusResult ?? BillerDispatchResult.Unknown(
                "STATUS_QUERY_NOT_CONFIGURED",
                "The test provider has no independently confirmed status."));
    }

    private sealed class FailOnceStatusQueryAdapter(
        string adapterKey,
        BillerDispatchResult queryStatusResult) : IPaymentBillerAdapter
    {
        private int _queryCount;

        public bool CanHandle(string candidate) =>
            string.Equals(candidate, adapterKey, StringComparison.OrdinalIgnoreCase);

        public Task<BillerDispatchResult> SendAsync(
            BillerDispatchRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("The settlement test does not dispatch new payments.");

        public Task<BillerDispatchResult> QueryStatusAsync(
            BillerDispatchRequest request,
            CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _queryCount) == 1)
            {
                throw new IOException("Simulated interruption during provider status query.");
            }

            return Task.FromResult(queryStatusResult);
        }
    }

    private sealed class DelegateFileSource(Func<Biller, DateOnly, Task<SettlementFileFetchResult>> handler) : ISettlementFileSource
    {
        public Task<SettlementFileFetchResult> TryFetchAsync(Biller biller, DateOnly reportDate, CancellationToken cancellationToken = default) =>
            handler(biller, reportDate);
    }

    private sealed class RecordingQueue : INotificationQueue
    {
        public List<Guid> PublishedIds { get; } = [];
        public Task PublishAsync(Guid notificationId, CancellationToken cancellationToken = default)
        {
            PublishedIds.Add(notificationId);
            return Task.CompletedTask;
        }
        public Task ConsumeAsync(Func<Guid, Task> handler, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    internal sealed class MutableClock(DateTimeOffset initial) : TimeProvider
    {
        private DateTimeOffset _now = initial;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
    }
}
