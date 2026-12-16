using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PayLink.Api.Data;
using PayLink.Api.Modules.Payments.Application.DTOs;
using PayLink.Api.Modules.Payments.Application.Interfaces;
using PayLink.Api.Modules.Payments.Domain;
using PayLink.Api.Modules.Payments.Infrastructure;
using PayLink.Api.Modules.Reconciliation.Application.Configuration;
using PayLink.Api.Modules.Reconciliation.Application.DTOs;
using PayLink.Api.Modules.Reconciliation.Application.Interfaces;

namespace PayLink.Api.Modules.Reconciliation.Application.Services;

public sealed class ReconciliationService : IReconciliationService
{
    private const string DefaultCurrency = "EGP";
    private const int MaxReferenceLength = 128;
    private const int MaxResolutionReasonLength = 1000;

    private static readonly KeyedConcurrencyGate<string> ImportGate = new(StringComparer.Ordinal);

    private static readonly HashSet<string> AllowedResolutionDecisions = new(StringComparer.OrdinalIgnoreCase)
    {
        "REVIEWED_NO_FINANCIAL_CHANGE",
        "ESCALATED_TO_BILLER",
        "CONFIRMED_DISCREPANCY"
    };

    private static readonly HashSet<string> AuthorizedStaffRoles = new(StringComparer.OrdinalIgnoreCase)
    {
        "Admin",
        "Support",
        "SupportEmployee"
    };

    private readonly PayLinkDbContext _db;
    private readonly IPaymentReconciliationSettlementService? _settlementService;
    private readonly IBillerAdapterRegistry? _adapterRegistry;
    private readonly IPaymentSystemActorProvider? _systemActorProvider;
    private readonly ReconciliationOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ReconciliationService> _logger;

    public ReconciliationService(
        PayLinkDbContext db,
        IPaymentReconciliationSettlementService? settlementService = null,
        IOptions<ReconciliationOptions>? options = null,
        TimeProvider? timeProvider = null,
        ILogger<ReconciliationService>? logger = null,
        IBillerAdapterRegistry? adapterRegistry = null,
        IPaymentSystemActorProvider? systemActorProvider = null)
    {
        _db = db;
        _settlementService = settlementService;
        _adapterRegistry = adapterRegistry;
        _systemActorProvider = systemActorProvider;
        _options = options?.Value ?? new ReconciliationOptions();
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger ?? NullLogger<ReconciliationService>.Instance;
    }

    public Task<ImportSettlementResult> ImportAsync(
        Guid billerId,
        DateOnly fileDate,
        Stream csvStream,
        CancellationToken cancellationToken = default) =>
        ImportAsync(billerId, fileDate, csvStream, isAuthoritativeFinal: false, actorUserId: null, cancellationToken);

    public async Task<ImportSettlementResult> ImportAsync(
        Guid billerId,
        DateOnly fileDate,
        Stream csvStream,
        bool isAuthoritativeFinal,
        Guid? actorUserId = null,
        CancellationToken cancellationToken = default)
    {
        if (billerId == Guid.Empty)
        {
            throw new ArgumentException("A biller id is required.", nameof(billerId));
        }

        if (fileDate == default)
        {
            throw new ArgumentException("A valid settlement file date is required.", nameof(fileDate));
        }

        var todayUtc = DateOnly.FromDateTime(_timeProvider.GetUtcNow().UtcDateTime);
        if (fileDate > todayUtc.AddDays(1))
        {
            throw new ArgumentException("Settlement file date cannot be in the future.", nameof(fileDate));
        }

        if (csvStream is null || !csvStream.CanRead)
        {
            throw new ArgumentException("A readable settlement CSV file is required.", nameof(csvStream));
        }

        var biller = await _db.Billers
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == billerId, cancellationToken);

        if (biller is null)
        {
            throw new InvalidOperationException("The specified biller does not exist.");
        }

        // Validate persisted actor when provided by HTTP endpoints.
        User? importActor = null;
        if (actorUserId.HasValue)
        {
            importActor = await EnsureAuthorizedStaffActorAsync(actorUserId.Value, cancellationToken);
        }

        // A caller flag or filesystem marker cannot prove file origin, completeness, finality,
        // biller identity, and settlement-period coverage. Only individual provider status
        // confirmations may resolve Unknown payments.
        if (isAuthoritativeFinal)
        {
            _logger.LogWarning(
                "Ignored unverified authoritative-final flag for biller {BillerCode} on {FileDate}; absence from a file is not proof of nonpayment.",
                biller.Code,
                fileDate);
        }

        // Read, size-check, hash, and fully validate the CSV BEFORE touching the database or wallet.
        var (normalizedCsv, contentHash) = await ReadAndHashCsvAsync(
            csvStream,
            _options.MaxSettlementFileBytes,
            cancellationToken);
        var records = ParseAndValidateCsv(normalizedCsv, _options.MaxSettlementRows);

        if (records.Count == 0)
        {
            throw new ArgumentException("The settlement file contains no records.");
        }

        var importKey = $"{billerId:N}:{fileDate:yyyy-MM-dd}:{contentHash}";
        using var gateLease = await ImportGate.AcquireAsync(importKey, cancellationToken);

        var existingReplay = await TryBuildReplayResultAsync(billerId, fileDate, contentHash, cancellationToken);
        var reprocessExistingFile = existingReplay is not null &&
            (!existingReplay.ProcessingComplete ||
             await HasUnresolvedUnknownDifferencesAsync(existingReplay.SettlementFileId, cancellationToken));
        if (existingReplay is not null && !reprocessExistingFile)
        {
            _logger.LogInformation(
                "Replayed duplicate settlement import for biller {BillerCode} on {FileDate}; returning existing report {ReportId}.",
                biller.Code,
                fileDate,
                existingReplay.ReportId);
            return existingReplay;
        }

        // Phase A: atomically claim the settlement file + rows + initial report (unique index prevents concurrent duplicate imports).
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var settlementCurrency = records
            .Select(r => r.Currency)
            .FirstOrDefault(c => !string.IsNullOrWhiteSpace(c)) ?? DefaultCurrency;

        SettlementFile settlementFile;
        List<SettlementRow> rows;
        ReconciliationReport report;

        await using (var claimTx = await BeginTransactionAsync(cancellationToken))
        {
            try
            {
                if (existingReplay is not null)
                {
                    settlementFile = await LoadSettlementFileForUpdateAsync(
                        existingReplay.SettlementFileId,
                        cancellationToken);
                    var previousReport = await _db.ReconciliationReports
                        .Where(x => x.SettlementFileId == settlementFile.Id)
                        .OrderByDescending(x => x.GeneratedAt)
                        .FirstAsync(cancellationToken);
                    var hasUnresolvedUnknownDifferences =
                        await HasUnresolvedUnknownDifferencesAsync(settlementFile.Id, cancellationToken);
                    if (previousReport.IsProcessed && !hasUnresolvedUnknownDifferences)
                    {
                        await CommitIfOpenAsync(claimTx, cancellationToken);
                        return await TryBuildReplayResultAsync(
                                billerId,
                                fileDate,
                                contentHash,
                                cancellationToken)
                            ?? existingReplay;
                    }

                    rows = await _db.SettlementRows
                        .AsNoTracking()
                        .Where(x => x.SettlementFileId == settlementFile.Id)
                        .OrderBy(x => x.Id)
                        .ToListAsync(cancellationToken);

                    if (!previousReport.IsProcessed)
                    {
                        report = previousReport;
                    }
                    else
                    {
                        if (now <= previousReport.GeneratedAt)
                        {
                            now = previousReport.GeneratedAt.AddTicks(1);
                        }

                        report = new ReconciliationReport
                        {
                            Id = Guid.NewGuid(),
                            SettlementFileId = settlementFile.Id,
                            ReportDate = fileDate,
                            GeneratedAt = now,
                            TotalSettlementRows = rows.Count,
                            MatchedCount = 0,
                            ResolvedUnknownCount = 0,
                            NoDifferences = false,
                            IsProcessed = false
                        };
                        _db.ReconciliationReports.Add(report);

                        Guid auditActorId;
                        string auditActorType;
                        if (importActor is not null)
                        {
                            auditActorId = importActor.Id;
                            auditActorType = "USER";
                        }
                        else
                        {
                            if (_systemActorProvider is null)
                            {
                                throw new InvalidOperationException(
                                    "A persisted system actor is required to audit automated settlement reprocessing.");
                            }

                            var systemActor = await _systemActorProvider.GetAsync(cancellationToken);
                            auditActorId = systemActor.UserId;
                            auditActorType = "SYSTEM";
                        }

                        _db.AuditLogEntries.Add(new AuditLogEntry
                        {
                            Id = Guid.NewGuid(),
                            ActorUserId = auditActorId,
                            ActorType = auditActorType,
                            Action = "SettlementFileReconciliationReprocessed",
                            EntityType = "SettlementFile",
                            EntityId = settlementFile.Id,
                            Why = $"Reprocessed identical settlement content for provider status confirmation for {biller.Code} on {fileDate:yyyy-MM-dd}.",
                            OldValue = previousReport.Id.ToString("D"),
                            NewValue = JsonSerializer.Serialize(new
                            {
                                BillerCode = biller.Code,
                                FileDate = fileDate,
                                RevisionNumber = settlementFile.RevisionNumber,
                                ReportId = report.Id,
                                EvidenceSource = "ProviderStatusQuery"
                            }),
                            At = now
                        });
                    }
                }
                else
                {
                    var previousMaxRevision = await _db.SettlementFiles
                        .AsNoTracking()
                        .Where(x => x.BillerId == billerId && x.FileDate == fileDate)
                        .Select(x => (int?)x.RevisionNumber)
                        .MaxAsync(cancellationToken) ?? 0;

                    settlementFile = new SettlementFile
                    {
                        Id = Guid.NewGuid(),
                        BillerId = billerId,
                        FileDate = fileDate,
                        ImportedAt = now,
                        ContentHash = contentHash,
                        IsAuthoritativeFinal = false,
                        Currency = settlementCurrency,
                        RevisionNumber = previousMaxRevision + 1,
                        ImportedByUserId = importActor?.Id
                    };

                    rows = records.Select(r => new SettlementRow
                    {
                        Id = Guid.NewGuid(),
                        SettlementFileId = settlementFile.Id,
                        Reference = r.Reference,
                        ProviderReference = r.ProviderReference,
                        Amount = r.Amount,
                        Currency = r.Currency,
                        Status = r.NormalizedStatus
                    }).ToList();

                    report = new ReconciliationReport
                    {
                        Id = Guid.NewGuid(),
                        SettlementFileId = settlementFile.Id,
                        ReportDate = fileDate,
                        GeneratedAt = now,
                        TotalSettlementRows = rows.Count,
                        MatchedCount = 0,
                        ResolvedUnknownCount = 0,
                        NoDifferences = false,
                        IsProcessed = false
                    };

                    _db.SettlementFiles.Add(settlementFile);
                    _db.SettlementRows.AddRange(rows);
                    _db.ReconciliationReports.Add(report);

                    if (importActor is not null)
                    {
                        _db.AuditLogEntries.Add(new AuditLogEntry
                        {
                            Id = Guid.NewGuid(),
                            ActorUserId = importActor.Id,
                            ActorType = "USER",
                            Action = "SettlementFileImported",
                            EntityType = "SettlementFile",
                            EntityId = settlementFile.Id,
                            Why = $"Imported settlement file revision {settlementFile.RevisionNumber} for {biller.Code} on {fileDate:yyyy-MM-dd}.",
                            OldValue = null,
                            NewValue = JsonSerializer.Serialize(new
                            {
                                BillerCode = biller.Code,
                                FileDate = fileDate,
                                RevisionNumber = settlementFile.RevisionNumber,
                                IsAuthoritativeFinal = false,
                                RowCount = rows.Count
                            }),
                            At = now
                        });
                    }
                }

                await _db.SaveChangesAsync(cancellationToken);
                await CommitIfOpenAsync(claimTx, cancellationToken);
            }
            catch (DbUpdateException exception) when (IsUniqueConstraintViolation(exception))
            {
                if (claimTx is not null)
                {
                    await claimTx.RollbackAsync(CancellationToken.None);
                }

                _db.ChangeTracker.Clear();
                var concurrentReplay = await TryBuildReplayResultAsync(billerId, fileDate, contentHash, cancellationToken);
                if (concurrentReplay is not null)
                {
                    _logger.LogInformation(
                        "Concurrent duplicate settlement import detected for biller {BillerCode} on {FileDate}; returning report {ReportId}.",
                        biller.Code,
                        fileDate,
                        concurrentReplay.ReportId);
                    return concurrentReplay;
                }

                throw;
            }
        }

        // Phase B & C: match payments, safely resolve eligible Unknown payments, and persist differences + report summary.
        var periodStart = fileDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var periodEnd = fileDate.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);

        var periodPayments = await (
            from payment in _db.Payments.AsNoTracking()
            join service in _db.BillerServices.AsNoTracking()
                on payment.ServiceId equals service.Id
            where service.BillerId == billerId
                  && payment.CreatedAt >= periodStart
                  && payment.CreatedAt < periodEnd
            select payment
        ).ToListAsync(cancellationToken);

        var paymentsByReference = new Dictionary<string, Payment>(StringComparer.OrdinalIgnoreCase);
        var paymentsByProviderRef = new Dictionary<string, Payment>(StringComparer.OrdinalIgnoreCase);
        foreach (var payment in periodPayments)
        {
            paymentsByReference[payment.Reference] = payment;
            if (!string.IsNullOrWhiteSpace(payment.ProviderReference))
            {
                paymentsByProviderRef[payment.ProviderReference] = payment;
            }
        }

        // Look up any settlement references not in the exact UTC day window (e.g. cross-midnight settlement or wrong biller).
        var unmatchedReferences = rows
            .Select(r => r.Reference)
            .Where(reference => !paymentsByReference.ContainsKey(reference))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var unmatchedProviderRefs = rows
            .Select(r => r.ProviderReference)
            .Where(pr => !string.IsNullOrWhiteSpace(pr) && !paymentsByProviderRef.ContainsKey(pr!))
            .Select(pr => pr!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var extraPaymentsByRef = new Dictionary<string, (Payment Payment, Guid BillerId)>(StringComparer.OrdinalIgnoreCase);
        var extraPaymentsByProviderRef = new Dictionary<string, (Payment Payment, Guid BillerId)>(StringComparer.OrdinalIgnoreCase);

        if (unmatchedReferences.Length > 0 || unmatchedProviderRefs.Length > 0)
        {
            var extraRows = await (
                from payment in _db.Payments.AsNoTracking()
                join service in _db.BillerServices.AsNoTracking()
                    on payment.ServiceId equals service.Id
                where unmatchedReferences.Contains(payment.Reference)
                      || (payment.ProviderReference != null && unmatchedProviderRefs.Contains(payment.ProviderReference))
                select new { Payment = payment, service.BillerId }
            ).ToListAsync(cancellationToken);

            foreach (var item in extraRows)
            {
                extraPaymentsByRef[item.Payment.Reference] = (item.Payment, item.BillerId);
                if (!string.IsNullOrWhiteSpace(item.Payment.ProviderReference))
                {
                    extraPaymentsByProviderRef[item.Payment.ProviderReference] = (item.Payment, item.BillerId);
                }
            }
        }

        var allCandidateIds = periodPayments.Select(p => p.Id)
            .Concat(extraPaymentsByRef.Values.Select(v => v.Payment.Id))
            .Concat(extraPaymentsByProviderRef.Values.Select(v => v.Payment.Id))
            .Distinct()
            .ToArray();

        var orderedHistoryByPayment = await LoadOrderedHistoryByPaymentAsync(allCandidateIds, cancellationToken);

        var differences = new List<ReconciliationDifference>();
        var matched = 0;
        var resolvedUnknownCount = 0;

        var seenReferences = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var matchedPaymentIds = new HashSet<Guid>();

        foreach (var row in rows)
        {
            if (!seenReferences.Add(row.Reference))
            {
                differences.Add(CreateDifference(
                    report.Id,
                    null,
                    row.Reference,
                    "DUPLICATE_SETTLEMENT_REFERENCE",
                    row.Status,
                    "NOT_CHECKED",
                    row.Amount,
                    null,
                    "The settlement file contains this payment reference more than once.",
                    BuildEvidence(biller.Code, fileDate, row, null, null)));
                continue;
            }

            if (!TryMatchPayment(
                    billerId,
                    periodStart,
                    periodEnd,
                    row,
                    paymentsByReference,
                    paymentsByProviderRef,
                    extraPaymentsByRef,
                    extraPaymentsByProviderRef,
                    out var payment,
                    out var wrongBillerMatch))
            {
                if (wrongBillerMatch)
                {
                    differences.Add(CreateDifference(
                        report.Id,
                        null,
                        row.Reference,
                        "WRONG_BILLER",
                        row.Status,
                        "OTHER_BILLER",
                        row.Amount,
                        null,
                        "The payment reference belongs to a different biller and was not matched.",
                        BuildEvidence(biller.Code, fileDate, row, null, null)));
                }
                else
                {
                    differences.Add(CreateDifference(
                        report.Id,
                        null,
                        row.Reference,
                        "PAYMENT_NOT_FOUND",
                        row.Status,
                        "NOT_FOUND",
                        row.Amount,
                        null,
                        "The settlement record has no matching PayLink payment for this biller and settlement period.",
                        BuildEvidence(biller.Code, fileDate, row, null, null)));
                }

                continue;
            }

            if (!matchedPaymentIds.Add(payment!.Id))
            {
                differences.Add(CreateDifference(
                    report.Id,
                    payment.Id,
                    row.Reference,
                    "DUPLICATE_SETTLEMENT_REFERENCE",
                    row.Status,
                    GetPayLinkNormalizedStatus(payment, orderedHistoryByPayment),
                    row.Amount,
                    payment.Amount,
                    "Another row in this settlement file already matched this PayLink payment.",
                    BuildEvidence(biller.Code, fileDate, row, payment, orderedHistoryByPayment)));
                continue;
            }

            if (!string.Equals(row.Currency, DefaultCurrency, StringComparison.OrdinalIgnoreCase))
            {
                differences.Add(CreateDifference(
                    report.Id,
                    payment.Id,
                    row.Reference,
                    "CURRENCY_MISMATCH",
                    row.Status,
                    GetPayLinkNormalizedStatus(payment, orderedHistoryByPayment),
                    row.Amount,
                    payment.Amount,
                    $"Settlement currency '{row.Currency}' does not match PayLink currency '{DefaultCurrency}'.",
                    BuildEvidence(biller.Code, fileDate, row, payment, orderedHistoryByPayment)));
                continue;
            }

            var amountMatches = row.Amount == payment.Amount;

            // Settlement rows are untrusted claims. Resolve Unknown payments only when the
            // biller's non-resubmitting status query independently confirms the outcome.
            if (string.Equals(payment.State, PaymentStates.Unknown, StringComparison.Ordinal))
            {
                var providerStatus = amountMatches
                    ? await QueryProviderStatusAsync(biller, payment, payment.ProviderReference, cancellationToken)
                    : null;
                var verifiedStatus = GetVerifiedStatus(providerStatus);

                if (string.Equals(verifiedStatus, "PAID", StringComparison.Ordinal) && _settlementService is not null)
                {
                    var resolution = await _settlementService.ResolveUnknownAsCompletedAsync(
                        payment.Id,
                        row.Amount,
                        providerStatus?.ProviderReference,
                        settlementFile.Id,
                        report.Id,
                        cancellationToken);

                    if (resolution.Applied)
                    {
                        resolvedUnknownCount++;
                        if (string.Equals(row.Status, "PAID", StringComparison.OrdinalIgnoreCase))
                        {
                            matched++;
                        }
                        else
                        {
                            differences.Add(CreateDifference(
                                report.Id,
                                payment.Id,
                                row.Reference,
                                "STATUS_MISMATCH",
                                row.Status,
                                "PAID",
                                row.Amount,
                                payment.Amount,
                                "Settlement record disagreed with the independently confirmed provider status; the provider-confirmed payment was completed.",
                                BuildEvidence(biller.Code, fileDate, row, payment, orderedHistoryByPayment, resolution.ResultingPaymentState)));
                        }

                        continue;
                    }

                    // A concurrent retry/callback may have settled the payment first; re-evaluate against the resulting authoritative state.
                    var updatedNormalized = NormalizeStatus(resolution.ResultingPaymentState);
                    if (string.Equals(updatedNormalized, "PAID", StringComparison.OrdinalIgnoreCase))
                    {
                        matched++;
                        continue;
                    }

                    differences.Add(CreateDifference(
                        report.Id,
                        payment.Id,
                        row.Reference,
                        "STATUS_MISMATCH",
                        row.Status,
                        updatedNormalized,
                        row.Amount,
                        payment.Amount,
                        $"Settlement reported PAID but concurrent processing settled payment as '{resolution.ResultingPaymentState}'.",
                        BuildEvidence(biller.Code, fileDate, row, payment, orderedHistoryByPayment, resolution.ResultingPaymentState)));
                    continue;
                }

                if (string.Equals(verifiedStatus, "FAILED", StringComparison.Ordinal) && _settlementService is not null)
                {
                    var resolution = await _settlementService.ResolveUnknownAsFailedAsync(
                        payment.Id,
                        $"Provider status query confirmed payment failure at biller {biller.Code}.",
                        providerStatus!.ErrorCode!,
                        settlementFile.Id,
                        report.Id,
                        cancellationToken);

                    if (resolution.Applied)
                    {
                        resolvedUnknownCount++;
                        if (string.Equals(row.Status, "FAILED", StringComparison.OrdinalIgnoreCase))
                        {
                            matched++;
                        }
                        else
                        {
                            differences.Add(CreateDifference(
                                report.Id,
                                payment.Id,
                                row.Reference,
                                "STATUS_MISMATCH",
                                row.Status,
                                "FAILED",
                                row.Amount,
                                payment.Amount,
                                "Settlement record disagreed with the independently confirmed provider status; the provider-confirmed nonpayment was refunded.",
                                BuildEvidence(biller.Code, fileDate, row, payment, orderedHistoryByPayment, resolution.ResultingPaymentState)));
                        }

                        continue;
                    }

                    var updatedNormalized = NormalizeStatus(resolution.ResultingPaymentState);
                    if (string.Equals(updatedNormalized, "FAILED", StringComparison.OrdinalIgnoreCase))
                    {
                        matched++;
                        continue;
                    }

                    differences.Add(CreateDifference(
                        report.Id,
                        payment.Id,
                        row.Reference,
                        "STATUS_MISMATCH",
                        row.Status,
                        updatedNormalized,
                        row.Amount,
                        payment.Amount,
                        $"Settlement reported FAILED but concurrent processing settled payment as '{resolution.ResultingPaymentState}'.",
                        BuildEvidence(biller.Code, fileDate, row, payment, orderedHistoryByPayment, resolution.ResultingPaymentState)));
                    continue;
                }

                // Ambiguous provider status or amount mismatch -> keep funds held and flag for support.
                var unknownDiffType = !amountMatches
                    ? "STATUS_AND_AMOUNT_MISMATCH"
                    : "UNKNOWN_AWAITING_REVIEW";
                differences.Add(CreateDifference(
                    report.Id,
                    payment.Id,
                    row.Reference,
                    unknownDiffType,
                    row.Status,
                    "UNKNOWN",
                    row.Amount,
                    payment.Amount,
                    "Payment is Unknown and no definitive provider status was confirmed, or the amount mismatched; funds remain held for support review.",
                    BuildEvidence(biller.Code, fileDate, row, payment, orderedHistoryByPayment)));
                continue;
            }

            var payLinkStatus = GetPayLinkNormalizedStatus(payment, orderedHistoryByPayment);
            var statusMatches = string.Equals(row.Status, payLinkStatus, StringComparison.OrdinalIgnoreCase);

            if (statusMatches && amountMatches)
            {
                matched++;
                continue;
            }

            var type =
                !statusMatches && !amountMatches
                    ? "STATUS_AND_AMOUNT_MISMATCH"
                    : !statusMatches
                        ? "STATUS_MISMATCH"
                        : "AMOUNT_MISMATCH";

            var details =
                $"Settlement status/amount: {row.Status} / " +
                $"{row.Amount.ToString("F2", CultureInfo.InvariantCulture)} {row.Currency}. " +
                $"PayLink status/amount: {payLinkStatus} / " +
                $"{payment.Amount.ToString("F2", CultureInfo.InvariantCulture)} {DefaultCurrency}.";

            differences.Add(CreateDifference(
                report.Id,
                payment.Id,
                row.Reference,
                type,
                row.Status,
                payLinkStatus,
                row.Amount,
                payment.Amount,
                details,
                BuildEvidence(biller.Code, fileDate, row, payment, orderedHistoryByPayment)));
        }

        // Evaluate period PayLink payments that were NOT listed in the settlement file.
        foreach (var payment in periodPayments)
        {
            if (matchedPaymentIds.Contains(payment.Id))
            {
                continue;
            }

            var effectiveState = GetEffectivePaymentState(payment, orderedHistoryByPayment);

            // Pre-dispatch Rejected/Initiated payments never reached the biller -> do not flag as missing.
            if (string.Equals(effectiveState, PaymentStates.Rejected, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(effectiveState, PaymentStates.Initiated, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // Confirmed Failed/Refunded payments are expected to be absent from biller settlement -> do not flag as missing.
            if (string.Equals(effectiveState, PaymentStates.Failed, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(effectiveState, PaymentStates.Refunded, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // Absence from a file never confirms nonpayment. Query the provider for this exact
            // payment and retain the hold whenever its status is not definitive.
            if (string.Equals(payment.State, PaymentStates.Unknown, StringComparison.Ordinal))
            {
                var providerStatus = await QueryProviderStatusAsync(biller, payment, payment.ProviderReference, cancellationToken);
                var verifiedStatus = GetVerifiedStatus(providerStatus);
                if (verifiedStatus == "FAILED" && _settlementService is not null)
                {
                    var resolution = await _settlementService.ResolveUnknownAsFailedAsync(
                        payment.Id,
                        $"Provider status query confirmed payment failure at biller {biller.Code}.",
                        providerStatus!.ErrorCode!,
                        settlementFile.Id,
                        report.Id,
                        cancellationToken);

                    if (resolution.Applied)
                    {
                        resolvedUnknownCount++;
                        continue;
                    }

                    if (string.Equals(resolution.ResultingPaymentState, PaymentStates.Completed, StringComparison.Ordinal))
                    {
                        differences.Add(CreateDifference(
                            report.Id,
                            payment.Id,
                            payment.Reference,
                            "MISSING_FROM_SETTLEMENT",
                            "NOT_REPORTED",
                            "PAID",
                            null,
                            payment.Amount,
                            "Payment completed concurrently but was absent from the settlement file.",
                            BuildEvidence(biller.Code, fileDate, null, payment, orderedHistoryByPayment, resolution.ResultingPaymentState)));
                    }

                    continue;
                }

                if (verifiedStatus == "PAID" && _settlementService is not null)
                {
                    var resolution = await _settlementService.ResolveUnknownAsCompletedAsync(
                        payment.Id,
                        payment.Amount,
                        providerStatus!.ProviderReference,
                        settlementFile.Id,
                        report.Id,
                        cancellationToken);

                    if (resolution.Applied)
                    {
                        resolvedUnknownCount++;
                        differences.Add(CreateDifference(
                            report.Id,
                            payment.Id,
                            payment.Reference,
                            "MISSING_FROM_SETTLEMENT",
                            "NOT_REPORTED",
                            "PAID",
                            null,
                            payment.Amount,
                            "The provider confirmed payment success, but the payment was absent from the settlement file.",
                            BuildEvidence(biller.Code, fileDate, null, payment, orderedHistoryByPayment, resolution.ResultingPaymentState)));
                    }

                    continue;
                }

                differences.Add(CreateDifference(
                    report.Id,
                    payment.Id,
                    payment.Reference,
                    "UNKNOWN_AWAITING_REVIEW",
                    "NOT_REPORTED",
                    "UNKNOWN",
                    null,
                    payment.Amount,
                    "Unknown payment is absent from the settlement file and its provider status could not definitively confirm an outcome; funds remain held for support review.",
                    BuildEvidence(biller.Code, fileDate, null, payment, orderedHistoryByPayment)));
                continue;
            }

            differences.Add(CreateDifference(
                report.Id,
                payment.Id,
                payment.Reference,
                "MISSING_FROM_SETTLEMENT",
                "NOT_REPORTED",
                NormalizeStatus(effectiveState),
                null,
                payment.Amount,
                "The PayLink payment for this biller and file date is missing from the settlement file.",
                BuildEvidence(biller.Code, fileDate, null, payment, orderedHistoryByPayment)));
        }

        // Phase C: persist differences and finalize report summary atomically.
        await using (var finalizeTx = await BeginTransactionAsync(cancellationToken))
        {
            var persistedReport = await _db.ReconciliationReports
                .SingleAsync(x => x.Id == report.Id, cancellationToken);
            persistedReport.TotalSettlementRows = rows.Count;
            persistedReport.MatchedCount = matched;
            persistedReport.ResolvedUnknownCount = resolvedUnknownCount;
            persistedReport.NoDifferences = differences.Count == 0;
            persistedReport.IsProcessed = true;
            persistedReport.GeneratedAt = _timeProvider.GetUtcNow().UtcDateTime;

            if (differences.Count > 0)
            {
                _db.ReconciliationDifferences.AddRange(differences);
            }

            await _db.SaveChangesAsync(cancellationToken);
            await CommitIfOpenAsync(finalizeTx, cancellationToken);
        }

        if (differences.Count > 0)
        {
            _logger.LogWarning(
                "Reconciliation report {ReportId} for biller {BillerCode} on {FileDate} flagged {DifferenceCount} discrepancy(ies) and resolved {ResolvedUnknownCount} unknown payment(s).",
                report.Id,
                biller.Code,
                fileDate,
                differences.Count,
                resolvedUnknownCount);
        }
        else
        {
            _logger.LogInformation(
                "Reconciliation report {ReportId} for biller {BillerCode} on {FileDate} completed with 0 discrepancies ({MatchedCount} matched, {ResolvedUnknownCount} unknown resolved).",
                report.Id,
                biller.Code,
                fileDate,
                matched,
                resolvedUnknownCount);
        }

        return new ImportSettlementResult(
            settlementFile.Id,
            report.Id,
            rows.Count,
            matched,
            differences.Count,
            IsDuplicateReplay: existingReplay is not null,
            RevisionNumber: settlementFile.RevisionNumber,
            ResolvedUnknownCount: resolvedUnknownCount,
            ReconciliationProcessed: true);
    }

    public async Task<ReconciliationReportResponse?> GetReportAsync(
        Guid reportId,
        CancellationToken cancellationToken = default)
    {
        var reportRow = await (
            from report in _db.ReconciliationReports.AsNoTracking()
            join file in _db.SettlementFiles.AsNoTracking()
                on report.SettlementFileId equals file.Id
            where report.Id == reportId
            select new { Report = report, File = file }
        ).FirstOrDefaultAsync(cancellationToken);

        if (reportRow is null)
        {
            return null;
        }

        var rowCount = reportRow.Report.TotalSettlementRows > 0
            ? reportRow.Report.TotalSettlementRows
            : await _db.SettlementRows
                .AsNoTracking()
                .CountAsync(x => x.SettlementFileId == reportRow.Report.SettlementFileId, cancellationToken);

        var differences = await _db.ReconciliationDifferences
            .AsNoTracking()
            .Where(x => x.ReportId == reportId)
            .OrderBy(x => x.Reference)
            .ToListAsync(cancellationToken);

        var differenceResponses = differences.Select(ToResponse).ToList();

        var matchedCount = reportRow.Report.MatchedCount > 0 || reportRow.Report.TotalSettlementRows > 0
            ? reportRow.Report.MatchedCount
            : Math.Max(0, rowCount - differenceResponses.Count(x =>
                x.DifferenceType != "MISSING_FROM_SETTLEMENT" &&
                x.DifferenceType != "UNKNOWN_AWAITING_REVIEW"));

        return new ReconciliationReportResponse(
            reportRow.Report.Id,
            reportRow.Report.SettlementFileId,
            reportRow.Report.ReportDate,
            reportRow.Report.GeneratedAt,
            rowCount,
            matchedCount,
            differenceResponses.Count,
            reportRow.Report.NoDifferences,
            differenceResponses,
            reportRow.File.BillerId,
            reportRow.File.RevisionNumber,
            reportRow.File.IsAuthoritativeFinal,
            reportRow.Report.ResolvedUnknownCount,
            reportRow.Report.IsProcessed);
    }

    public async Task<PagedResult<ReconciliationReportSummaryResponse>> ListReportsAsync(
        ReconciliationReportQuery query,
        CancellationToken cancellationToken = default)
    {
        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, 100);

        var baseQuery =
            from report in _db.ReconciliationReports.AsNoTracking()
            join file in _db.SettlementFiles.AsNoTracking()
                on report.SettlementFileId equals file.Id
            join biller in _db.Billers.AsNoTracking()
                on file.BillerId equals biller.Id
            select new { Report = report, File = file, Biller = biller };

        if (query.BillerId.HasValue)
        {
            baseQuery = baseQuery.Where(x => x.File.BillerId == query.BillerId.Value);
        }

        if (query.FromDate.HasValue)
        {
            baseQuery = baseQuery.Where(x => x.Report.ReportDate >= query.FromDate.Value);
        }

        if (query.ToDate.HasValue)
        {
            baseQuery = baseQuery.Where(x => x.Report.ReportDate <= query.ToDate.Value);
        }

        if (query.HasDifferences.HasValue)
        {
            baseQuery = query.HasDifferences.Value
                ? baseQuery.Where(x => !x.Report.NoDifferences)
                : baseQuery.Where(x => x.Report.NoDifferences);
        }

        var totalCount = await baseQuery.CountAsync(cancellationToken);
        var pageRows = await baseQuery
            .OrderByDescending(x => x.Report.ReportDate)
            .ThenByDescending(x => x.Report.GeneratedAt)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        var reportIds = pageRows.Select(x => x.Report.Id).ToArray();
        var diffCounts = await _db.ReconciliationDifferences
            .AsNoTracking()
            .Where(d => reportIds.Contains(d.ReportId))
            .GroupBy(d => d.ReportId)
            .Select(g => new
            {
                ReportId = g.Key,
                Total = g.Count(),
                Open = g.Count(d => !d.Resolved)
            })
            .ToDictionaryAsync(x => x.ReportId, cancellationToken);

        var items = pageRows.Select(x =>
        {
            diffCounts.TryGetValue(x.Report.Id, out var counts);
            return new ReconciliationReportSummaryResponse(
                x.Report.Id,
                x.Report.SettlementFileId,
                x.File.BillerId,
                x.Biller.Code,
                x.Biller.Name,
                x.Report.ReportDate,
                x.Report.GeneratedAt,
                x.File.RevisionNumber,
                x.File.IsAuthoritativeFinal,
                x.Report.TotalSettlementRows,
                x.Report.MatchedCount,
                x.Report.ResolvedUnknownCount,
                counts?.Total ?? 0,
                counts?.Open ?? 0,
                x.Report.NoDifferences,
                x.Report.IsProcessed);
        }).ToList();

        return new PagedResult<ReconciliationReportSummaryResponse>(items, page, pageSize, totalCount);
    }

    public async Task<PagedResult<ReconciliationDifferenceResponse>?> ListReportDifferencesAsync(
        Guid reportId,
        ReconciliationDifferenceQuery query,
        CancellationToken cancellationToken = default)
    {
        if (!await _db.ReconciliationReports.AsNoTracking().AnyAsync(x => x.Id == reportId, cancellationToken))
        {
            return null;
        }

        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, 200);

        var baseQuery = _db.ReconciliationDifferences
            .AsNoTracking()
            .Where(x => x.ReportId == reportId);

        if (query.Resolved.HasValue)
        {
            baseQuery = baseQuery.Where(x => x.Resolved == query.Resolved.Value);
        }

        if (!string.IsNullOrWhiteSpace(query.DifferenceType))
        {
            var diffType = query.DifferenceType.Trim().ToUpperInvariant();
            baseQuery = baseQuery.Where(x => x.DifferenceType == diffType);
        }

        var totalCount = await baseQuery.CountAsync(cancellationToken);
        var items = await baseQuery
            .OrderBy(x => x.Resolved)
            .ThenBy(x => x.Reference)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        return new PagedResult<ReconciliationDifferenceResponse>(
            items.Select(ToResponse).ToList(),
            page,
            pageSize,
            totalCount);
    }

    public async Task<ReconciliationDifferenceDetailResponse?> GetDifferenceByIdAsync(
        Guid differenceId,
        CancellationToken cancellationToken = default)
    {
        var row = await (
            from diff in _db.ReconciliationDifferences.AsNoTracking()
            join report in _db.ReconciliationReports.AsNoTracking()
                on diff.ReportId equals report.Id
            join file in _db.SettlementFiles.AsNoTracking()
                on report.SettlementFileId equals file.Id
            where diff.Id == differenceId
            select new { Diff = diff, Report = report, File = file }
        ).FirstOrDefaultAsync(cancellationToken);

        return row is null
            ? null
            : ToDetailResponse(row.Diff, row.Report, row.File);
    }

    public async Task<IReadOnlyList<ReconciliationDifferenceResponse>> GetOpenDifferencesAsync(
        CancellationToken cancellationToken = default)
    {
        var differences = await _db.ReconciliationDifferences
            .AsNoTracking()
            .Where(x => !x.Resolved)
            .OrderByDescending(x => x.Id)
            .ToListAsync(cancellationToken);

        return differences.Select(ToResponse).ToList();
    }

    public async Task<ReconciliationDifferenceDetailResponse?> ResolveDifferenceAsync(
        Guid differenceId,
        Guid actorUserId,
        ResolveDifferenceRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var actor = await EnsureAuthorizedStaffActorAsync(actorUserId, cancellationToken);

        var reason = request.Reason?.Trim();
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException("A resolution reason is required.", nameof(request));
        }

        if (reason.Length > MaxResolutionReasonLength)
        {
            throw new ArgumentException(
                $"Resolution reason cannot exceed {MaxResolutionReasonLength} characters.",
                nameof(request));
        }

        var decision = string.IsNullOrWhiteSpace(request.Decision)
            ? "REVIEWED_NO_FINANCIAL_CHANGE"
            : request.Decision.Trim().ToUpperInvariant();

        if (!AllowedResolutionDecisions.Contains(decision))
        {
            throw new ArgumentException(
                $"Unsupported resolution decision '{request.Decision}'. Allowed values: {string.Join(", ", AllowedResolutionDecisions)}.",
                nameof(request));
        }

        await using var tx = await BeginTransactionAsync(cancellationToken);
        try
        {
            var difference = await LoadDifferenceForUpdateAsync(differenceId, cancellationToken);
            if (difference is null)
            {
                await CommitIfOpenAsync(tx, cancellationToken);
                return null;
            }

            if (difference.Resolved)
            {
                throw new ReconciliationConflictException(
                    "This reconciliation difference has already been resolved.");
            }

            var now = _timeProvider.GetUtcNow().UtcDateTime;
            difference.Resolved = true;
            difference.ResolvedByUserId = actor.Id;
            difference.ResolvedAt = now;
            difference.ResolutionDecision = decision;
            difference.ResolutionReason = reason;

            _db.AuditLogEntries.Add(new AuditLogEntry
            {
                Id = Guid.NewGuid(),
                ActorUserId = actor.Id,
                ActorType = "USER",
                Action = "ReconciliationDifferenceResolved",
                EntityType = "ReconciliationDifference",
                EntityId = difference.Id,
                Why = reason,
                OldValue = "OPEN",
                NewValue = JsonSerializer.Serialize(new
                {
                    Decision = decision,
                    Reason = reason,
                    DifferenceType = difference.DifferenceType,
                    PaymentId = difference.PaymentId,
                    Reference = difference.Reference,
                    FinancialSettlementPerformed = false
                }),
                At = now
            });

            await _db.SaveChangesAsync(cancellationToken);
            await CommitIfOpenAsync(tx, cancellationToken);

            var report = await _db.ReconciliationReports.AsNoTracking()
                .SingleAsync(x => x.Id == difference.ReportId, cancellationToken);
            var file = await _db.SettlementFiles.AsNoTracking()
                .SingleAsync(x => x.Id == report.SettlementFileId, cancellationToken);

            _logger.LogInformation(
                "Reconciliation difference {DifferenceId} ({DifferenceType}) manually resolved with decision {Decision} by user {ActorUserId}.",
                difference.Id,
                difference.DifferenceType,
                decision,
                actor.Id);

            return ToDetailResponse(difference, report, file);
        }
        catch (DbUpdateConcurrencyException exception)
        {
            if (tx is not null)
            {
                await tx.RollbackAsync(CancellationToken.None);
            }

            _db.ChangeTracker.Clear();
            throw new ReconciliationConflictException(
                "This reconciliation difference was concurrently resolved by another user.")
            {
                Data = { ["InnerMessage"] = exception.Message }
            };
        }
    }

    private async Task<User> EnsureAuthorizedStaffActorAsync(
        Guid actorUserId,
        CancellationToken cancellationToken)
    {
        if (actorUserId == Guid.Empty)
        {
            throw new UnauthorizedAccessException("An authenticated staff actor is required.");
        }

        var user = await _db.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == actorUserId, cancellationToken);

        if (user is null || !AuthorizedStaffRoles.Contains(user.Role))
        {
            throw new UnauthorizedAccessException(
                "Only persisted Admin or Support staff accounts may perform this reconciliation action.");
        }

        return user;
    }

    private async Task<ImportSettlementResult?> TryBuildReplayResultAsync(
        Guid billerId,
        DateOnly fileDate,
        string contentHash,
        CancellationToken cancellationToken)
    {
        var existingFile = await _db.SettlementFiles
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.BillerId == billerId && x.FileDate == fileDate && x.ContentHash == contentHash,
                cancellationToken);

        if (existingFile is null)
        {
            return null;
        }

        var existingReport = await _db.ReconciliationReports
            .AsNoTracking()
            .Where(x => x.SettlementFileId == existingFile.Id)
            .OrderByDescending(x => x.GeneratedAt)
            .FirstOrDefaultAsync(cancellationToken);

        if (existingReport is null)
        {
            return null;
        }

        var diffCount = await _db.ReconciliationDifferences
            .AsNoTracking()
            .CountAsync(x => x.ReportId == existingReport.Id, cancellationToken);

        return new ImportSettlementResult(
            existingFile.Id,
            existingReport.Id,
            existingReport.TotalSettlementRows,
            existingReport.MatchedCount,
            diffCount,
            IsDuplicateReplay: true,
            RevisionNumber: existingFile.RevisionNumber,
            ResolvedUnknownCount: existingReport.ResolvedUnknownCount,
            ReconciliationProcessed: false,
            ProcessingComplete: existingReport.IsProcessed);
    }

    private async Task<bool> HasUnresolvedUnknownDifferencesAsync(
        Guid settlementFileId,
        CancellationToken cancellationToken)
    {
        var latestReportId = await _db.ReconciliationReports
            .AsNoTracking()
            .Where(report => report.SettlementFileId == settlementFileId)
            .OrderByDescending(report => report.GeneratedAt)
            .Select(report => (Guid?)report.Id)
            .FirstOrDefaultAsync(cancellationToken);

        return latestReportId.HasValue &&
            await _db.ReconciliationDifferences
                .AsNoTracking()
                .AnyAsync(
                    difference =>
                        difference.ReportId == latestReportId.Value &&
                        !difference.Resolved &&
                        difference.DifferenceType == "UNKNOWN_AWAITING_REVIEW" &&
                        difference.PaymentId.HasValue,
                    cancellationToken);
    }

    private async Task<SettlementFile> LoadSettlementFileForUpdateAsync(
        Guid settlementFileId,
        CancellationToken cancellationToken)
    {
        if (_db.Database.IsSqlServer())
        {
            return await _db.SettlementFiles
                .FromSqlInterpolated(
                    $"SELECT * FROM [SETTLEMENT_FILES] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {settlementFileId}")
                .SingleAsync(cancellationToken);
        }

        return await _db.SettlementFiles
            .SingleAsync(file => file.Id == settlementFileId, cancellationToken);
    }

    private async Task<BillerDispatchResult?> QueryProviderStatusAsync(
        Biller biller,
        Payment payment,
        string? providerReference,
        CancellationToken cancellationToken)
    {
        var adapter = _adapterRegistry?.Resolve(biller.AdapterKey);
        if (adapter is null)
        {
            return null;
        }

        var inputs = new Dictionary<string, string>(StringComparer.Ordinal);
        if (payment.InquiryId is { } inquiryId)
        {
            var fieldValues = await _db.BillInquiries
                .AsNoTracking()
                .Where(inquiry => inquiry.Id == inquiryId)
                .Select(inquiry => inquiry.FieldValues)
                .SingleOrDefaultAsync(cancellationToken);
            if (!TryAddProviderInputs(inputs, fieldValues, payment.Id))
            {
                return null;
            }
        }

        if (!TryAddProviderInputs(inputs, payment.BillerInputsJson, payment.Id))
        {
            return null;
        }

        var request = new BillerDispatchRequest(
            payment.Id,
            payment.Reference,
            payment.ServiceId,
            biller.AdapterKey,
            payment.Amount,
            payment.Total,
            DefaultCurrency,
            inputs,
            string.IsNullOrWhiteSpace(providerReference) ? payment.ProviderReference : providerReference);

        return await adapter.QueryStatusAsync(request, cancellationToken);
    }

    private bool TryAddProviderInputs(
        IDictionary<string, string> inputs,
        string? json,
        Guid paymentId)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return true;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            foreach (var property in document.RootElement.EnumerateObject())
            {
                var value = property.Value.ValueKind switch
                {
                    JsonValueKind.String => property.Value.GetString(),
                    JsonValueKind.Number => property.Value.GetRawText(),
                    JsonValueKind.True => bool.TrueString,
                    JsonValueKind.False => bool.FalseString,
                    _ => null
                };
                if (!string.IsNullOrWhiteSpace(property.Name) && value is not null)
                {
                    inputs[property.Name] = value;
                }
            }

            return true;
        }
        catch (JsonException exception)
        {
            _logger.LogWarning(
                exception,
                "Could not load persisted biller inputs for payment {PaymentId}; provider status will not be queried.",
                paymentId);
            return false;
        }
    }

    private static string? GetVerifiedStatus(BillerDispatchResult? result)
    {
        if (result?.Status == BillerDispatchStatus.Succeeded)
        {
            return "PAID";
        }

        return result?.IsDefinitiveFailure == true ? "FAILED" : null;
    }

    private async Task<Dictionary<Guid, IReadOnlyList<PaymentHistoryEvent>>> LoadOrderedHistoryByPaymentAsync(
        Guid[] paymentIds,
        CancellationToken cancellationToken)
    {
        if (paymentIds.Length == 0)
        {
            return [];
        }

        var rawEvents = await _db.PaymentHistoryEvents
            .AsNoTracking()
            .Where(history => paymentIds.Contains(history.PaymentId))
            .ToListAsync(cancellationToken);

        return rawEvents
            .GroupBy(history => history.PaymentId)
            .ToDictionary(
                group => group.Key,
                group => PaymentHistoryOrdering.Order(group));
    }

    private static bool TryMatchPayment(
        Guid billerId,
        DateTime periodStart,
        DateTime periodEnd,
        SettlementRow row,
        Dictionary<string, Payment> periodByRef,
        Dictionary<string, Payment> periodByProviderRef,
        Dictionary<string, (Payment Payment, Guid BillerId)> extraByRef,
        Dictionary<string, (Payment Payment, Guid BillerId)> extraByProviderRef,
        out Payment? payment,
        out bool wrongBillerMatch)
    {
        wrongBillerMatch = false;

        if (periodByRef.TryGetValue(row.Reference, out payment))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(row.ProviderReference) &&
            periodByProviderRef.TryGetValue(row.ProviderReference, out payment))
        {
            return true;
        }

        var graceStart = periodStart.AddDays(-1);
        var graceEnd = periodEnd.AddDays(1);

        if (extraByRef.TryGetValue(row.Reference, out var refMatch))
        {
            if (refMatch.BillerId != billerId)
            {
                wrongBillerMatch = true;
                payment = null;
                return false;
            }

            if (refMatch.Payment.CreatedAt >= graceStart && refMatch.Payment.CreatedAt < graceEnd)
            {
                payment = refMatch.Payment;
                return true;
            }
        }

        if (!string.IsNullOrWhiteSpace(row.ProviderReference) &&
            extraByProviderRef.TryGetValue(row.ProviderReference, out var provMatch))
        {
            if (provMatch.BillerId != billerId)
            {
                wrongBillerMatch = true;
                payment = null;
                return false;
            }

            if (provMatch.Payment.CreatedAt >= graceStart && provMatch.Payment.CreatedAt < graceEnd)
            {
                payment = provMatch.Payment;
                return true;
            }
        }

        payment = null;
        return false;
    }

    private static string GetEffectivePaymentState(
        Payment payment,
        IReadOnlyDictionary<Guid, IReadOnlyList<PaymentHistoryEvent>> orderedHistoryByPayment)
    {
        if (orderedHistoryByPayment.TryGetValue(payment.Id, out var history) && history.Count > 0)
        {
            return history[^1].ToState;
        }

        return payment.State;
    }

    private static string GetPayLinkNormalizedStatus(
        Payment payment,
        IReadOnlyDictionary<Guid, IReadOnlyList<PaymentHistoryEvent>> orderedHistoryByPayment) =>
        NormalizeStatus(GetEffectivePaymentState(payment, orderedHistoryByPayment));

    private static string BuildEvidence(
        string billerCode,
        DateOnly fileDate,
        SettlementRow? row,
        Payment? payment,
        IReadOnlyDictionary<Guid, IReadOnlyList<PaymentHistoryEvent>>? orderedHistoryByPayment,
        string? observedStateOverride = null)
    {
        string[]? historyStates = null;
        if (payment is not null &&
            orderedHistoryByPayment is not null &&
            orderedHistoryByPayment.TryGetValue(payment.Id, out var history))
        {
            historyStates = history.Select(h => h.ToState).ToArray();
        }

        return JsonSerializer.Serialize(new
        {
            BillerCode = billerCode,
            FileDate = fileDate,
            SettlementReference = row?.Reference,
            SettlementProviderReference = row?.ProviderReference,
            SettlementStatus = row?.Status,
            SettlementAmount = row?.Amount,
            SettlementCurrency = row?.Currency,
            PayLinkPaymentId = payment?.Id,
            PayLinkReference = payment?.Reference,
            PayLinkProviderReference = payment?.ProviderReference,
            PayLinkState = observedStateOverride ?? payment?.State,
            PayLinkAmount = payment?.Amount,
            PayLinkFee = payment?.Fee,
            PayLinkTotal = payment?.Total,
            AwaitingReconciliation = payment?.AwaitingReconciliation,
            HistoryTrail = historyStates
        });
    }

    private static ReconciliationDifference CreateDifference(
        Guid reportId,
        Guid? paymentId,
        string reference,
        string type,
        string settlementStatus,
        string payLinkStatus,
        decimal? settlementAmount,
        decimal? payLinkAmount,
        string details,
        string? evidenceJson)
    {
        return new ReconciliationDifference
        {
            Id = Guid.NewGuid(),
            ReportId = reportId,
            PaymentId = paymentId,
            Reference = reference,
            DifferenceType = type,
            SettlementStatus = settlementStatus,
            PaylinkStatus = payLinkStatus,
            SettlementAmount = settlementAmount,
            PayLinkAmount = payLinkAmount,
            Details = details,
            EvidenceJson = evidenceJson,
            Resolved = false
        };
    }

    private static ReconciliationDifferenceResponse ToResponse(ReconciliationDifference x) =>
        new(
            x.Id,
            x.PaymentId,
            x.Reference,
            x.DifferenceType,
            x.SettlementStatus,
            x.PaylinkStatus,
            x.SettlementAmount,
            x.PayLinkAmount,
            x.Details,
            x.Resolved,
            x.ResolvedByUserId,
            x.ResolvedAt,
            x.ResolutionDecision,
            x.ResolutionReason);

    private static ReconciliationDifferenceDetailResponse ToDetailResponse(
        ReconciliationDifference diff,
        ReconciliationReport report,
        SettlementFile file) =>
        new(
            diff.Id,
            diff.ReportId,
            report.SettlementFileId,
            file.BillerId,
            report.ReportDate,
            diff.PaymentId,
            diff.Reference,
            diff.DifferenceType,
            diff.SettlementStatus,
            diff.PaylinkStatus,
            diff.SettlementAmount,
            diff.PayLinkAmount,
            diff.Details,
            diff.EvidenceJson,
            diff.Resolved,
            diff.ResolvedByUserId,
            diff.ResolvedAt,
            diff.ResolutionDecision,
            diff.ResolutionReason);

    internal static string NormalizeStatus(string status)
    {
        var value = status.Trim()
            .Replace("_", string.Empty)
            .Replace("-", string.Empty)
            .Replace(" ", string.Empty)
            .ToUpperInvariant();

        return value switch
        {
            "COMPLETED" or "SUCCESS" or "SUCCEEDED"
                or "PAID" or "SETTLED" => "PAID",

            "REFUNDED" or "FAILED" or "FAILURE"
                or "REJECTED" or "DECLINED" => "FAILED",

            "PENDING" or "PROCESSING" or "SENTTOBILLER"
                or "FUNDSHELD" or "INITIATED" => "PENDING",

            "UNKNOWN" or "INDETERMINATE" => "UNKNOWN",

            _ => value
        };
    }

    private static bool TryNormalizeSettlementStatus(string rawStatus, out string normalized)
    {
        var value = rawStatus.Trim()
            .Replace("_", string.Empty)
            .Replace("-", string.Empty)
            .Replace(" ", string.Empty)
            .ToUpperInvariant();

        normalized = value switch
        {
            "COMPLETED" or "SUCCESS" or "SUCCEEDED" or "PAID" or "SETTLED" => "PAID",
            "REFUNDED" or "FAILED" or "FAILURE" or "REJECTED" or "DECLINED" => "FAILED",
            "PENDING" or "PROCESSING" => "PENDING",
            "UNKNOWN" or "INDETERMINATE" => "UNKNOWN",
            _ => string.Empty
        };

        return normalized.Length > 0;
    }

    private static async Task<(string NormalizedCsv, string ContentHash)> ReadAndHashCsvAsync(
        Stream stream,
        long maxBytes,
        CancellationToken cancellationToken)
    {
        var limit = Math.Max(1024, maxBytes);
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        long totalRead = 0;

        while (true)
        {
            var read = await stream.ReadAsync(chunk, cancellationToken);
            if (read == 0)
            {
                break;
            }

            totalRead += read;
            if (totalRead > limit)
            {
                throw new SettlementFileTooLargeException(
                    $"Settlement file exceeds the maximum allowed size of {limit} bytes.");
            }

            buffer.Write(chunk, 0, read);
        }

        var rawText = Encoding.UTF8.GetString(buffer.ToArray())
            .TrimStart('\uFEFF')
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("\r", "\n", StringComparison.Ordinal);

        var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(rawText.Trim()));
        return (rawText, Convert.ToHexString(hashBytes));
    }

    private static List<SettlementCsvRecord> ParseAndValidateCsv(
        string csvText,
        int maxRows)
    {
        using var reader = new StringReader(csvText);

        var headerLine = reader.ReadLine();
        if (string.IsNullOrWhiteSpace(headerLine))
        {
            throw new ArgumentException("CSV header is missing.");
        }

        var headers = ParseCsvLine(headerLine)
            .Select(x => x.Trim())
            .ToList();

        var referenceIndex = FindHeader(headers, "Reference", "PaymentReference", "SettlementReference");
        var amountIndex = FindHeader(headers, "Amount", "Total");
        var statusIndex = FindHeader(headers, "Status", "PaymentStatus");
        var providerRefIndex = FindHeader(headers, "ProviderReference", "BillerReference");
        var currencyIndex = FindHeader(headers, "Currency");

        if (referenceIndex < 0 || amountIndex < 0 || statusIndex < 0)
        {
            throw new ArgumentException("CSV must contain Reference, Amount, and Status columns.");
        }

        var records = new List<SettlementCsvRecord>();
        var lineNumber = 1;
        var rowLimit = Math.Max(1, maxRows);

        while (reader.ReadLine() is { } line)
        {
            lineNumber++;

            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            if (records.Count >= rowLimit)
            {
                throw new SettlementFileTooLargeException(
                    $"Settlement file exceeds the maximum allowed row count of {rowLimit}.");
            }

            var fields = ParseCsvLine(line);
            var requiredMax = Math.Max(referenceIndex, Math.Max(amountIndex, statusIndex));
            if (fields.Count <= requiredMax)
            {
                throw new ArgumentException($"CSV line {lineNumber} does not contain all required values.");
            }

            var reference = fields[referenceIndex].Trim();
            var rawStatus = fields[statusIndex].Trim();

            if (string.IsNullOrWhiteSpace(reference) || reference.Length > MaxReferenceLength)
            {
                throw new ArgumentException($"CSV line {lineNumber} has an empty or oversized reference.");
            }

            if (string.IsNullOrWhiteSpace(rawStatus) ||
                !TryNormalizeSettlementStatus(rawStatus, out var normalizedStatus))
            {
                throw new ArgumentException($"CSV line {lineNumber} has an unsupported status '{rawStatus}'.");
            }

            var rawAmount = fields[amountIndex].Trim();
            if (!decimal.TryParse(
                    rawAmount,
                    NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture,
                    out var amount) ||
                amount < 0m ||
                decimal.Round(amount, 2) != amount)
            {
                throw new ArgumentException($"CSV line {lineNumber} has an invalid decimal amount.");
            }

            string? providerRef = null;
            if (providerRefIndex >= 0 && providerRefIndex < fields.Count)
            {
                var candidate = fields[providerRefIndex].Trim();
                if (candidate.Length > MaxReferenceLength)
                {
                    throw new ArgumentException($"CSV line {lineNumber} has an oversized provider reference.");
                }

                if (candidate.Length > 0)
                {
                    providerRef = candidate;
                }
            }

            var currency = DefaultCurrency;
            if (currencyIndex >= 0 && currencyIndex < fields.Count)
            {
                var rawCurrency = fields[currencyIndex].Trim().ToUpperInvariant();
                if (rawCurrency.Length > 0)
                {
                    if (rawCurrency.Length != 3 || !rawCurrency.All(char.IsAsciiLetter))
                    {
                        throw new ArgumentException($"CSV line {lineNumber} has an invalid currency code '{rawCurrency}'.");
                    }

                    currency = rawCurrency;
                }
            }

            records.Add(new SettlementCsvRecord(reference, providerRef, amount, currency, normalizedStatus));
        }

        return records;
    }

    private static int FindHeader(IReadOnlyList<string> headers, params string[] candidates)
    {
        for (var i = 0; i < headers.Count; i++)
        {
            if (candidates.Any(c => string.Equals(headers[i], c, StringComparison.OrdinalIgnoreCase)))
            {
                return i;
            }
        }

        return -1;
    }

    private static List<string> ParseCsvLine(string line)
    {
        var values = new List<string>();
        var current = new StringBuilder();
        var quoted = false;

        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];

            if (ch == '"')
            {
                if (quoted && i + 1 < line.Length && line[i + 1] == '"')
                {
                    current.Append('"');
                    i++;
                }
                else
                {
                    quoted = !quoted;
                }
            }
            else if (ch == ',' && !quoted)
            {
                values.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(ch);
            }
        }

        if (quoted)
        {
            throw new ArgumentException("CSV contains an unterminated quoted field.");
        }

        values.Add(current.ToString());
        return values;
    }

    private async Task<ReconciliationDifference?> LoadDifferenceForUpdateAsync(
        Guid differenceId,
        CancellationToken cancellationToken)
    {
        if (_db.Database.IsSqlServer())
        {
            return await _db.ReconciliationDifferences
                .FromSqlInterpolated(
                    $"SELECT * FROM [RECONCILIATION_DIFFERENCES] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {differenceId}")
                .SingleOrDefaultAsync(cancellationToken);
        }

        return await _db.ReconciliationDifferences
            .FirstOrDefaultAsync(x => x.Id == differenceId, cancellationToken);
    }

    private async Task<IDbContextTransaction?> BeginTransactionAsync(CancellationToken cancellationToken)
    {
        if (!_db.Database.IsRelational() || _db.Database.CurrentTransaction is not null)
        {
            return null;
        }

        return await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
    }

    private static async Task CommitIfOpenAsync(
        IDbContextTransaction? transaction,
        CancellationToken cancellationToken)
    {
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }
    }

    private static bool IsUniqueConstraintViolation(DbUpdateException exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqlException sqlException && sqlException.Number is 2601 or 2627)
            {
                return true;
            }
        }

        return false;
    }

    private sealed record SettlementCsvRecord(
        string Reference,
        string? ProviderReference,
        decimal Amount,
        string Currency,
        string NormalizedStatus);
}
