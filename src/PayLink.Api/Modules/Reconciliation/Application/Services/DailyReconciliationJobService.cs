using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PayLink.Api.Data;
using PayLink.Api.Modules.Payments.Application.Interfaces;
using PayLink.Api.Modules.Payments.Infrastructure;
using PayLink.Api.Modules.Reconciliation.Application.Configuration;
using PayLink.Api.Modules.Reconciliation.Application.DTOs;
using PayLink.Api.Modules.Reconciliation.Application.Interfaces;

namespace PayLink.Api.Modules.Reconciliation.Application.Services;

public sealed class DailyReconciliationJobService
{
    private static readonly KeyedConcurrencyGate<string> InMemoryClaimGate = new(StringComparer.Ordinal);

    private readonly PayLinkDbContext _db;
    private readonly IReconciliationService _reconciliationService;
    private readonly ISettlementFileSource _fileSource;
    private readonly IPaymentSystemActorProvider? _systemActorProvider;
    private readonly ReconciliationOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<DailyReconciliationJobService> _logger;

    public DailyReconciliationJobService(
        PayLinkDbContext db,
        IReconciliationService reconciliationService,
        ISettlementFileSource fileSource,
        IPaymentSystemActorProvider? systemActorProvider = null,
        IOptions<ReconciliationOptions>? options = null,
        TimeProvider? timeProvider = null,
        ILogger<DailyReconciliationJobService>? logger = null)
    {
        _db = db;
        _reconciliationService = reconciliationService;
        _fileSource = fileSource;
        _systemActorProvider = systemActorProvider;
        _options = options?.Value ?? new ReconciliationOptions();
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger ?? NullLogger<DailyReconciliationJobService>.Instance;
    }

    public async Task<DailyReconciliationRunSummary> RunForDateAsync(
        DateOnly reportDate,
        string? workerOwner = null,
        CancellationToken cancellationToken = default)
    {
        var owner = BuildWorkerOwner(workerOwner);

        var billers = await _db.Billers
            .AsNoTracking()
            .Where(b => b.Status == "Active" || b.Status == "ACTIVE" || b.Status == "ENABLED")
            .OrderBy(b => b.Code)
            .ToListAsync(cancellationToken);

        var reportsGenerated = 0;
        var filesUnavailable = 0;
        var failures = 0;

        foreach (var biller in billers)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                var jobId = await EnsureJobRowExistsAsync(biller.Id, reportDate, cancellationToken);
                if (!await TryClaimJobAsync(jobId, owner, cancellationToken))
                {
                    continue;
                }

                await using var fetchResult = await _fileSource.TryFetchAsync(biller, reportDate, cancellationToken);
                var now = _timeProvider.GetUtcNow().UtcDateTime;

                if (!fetchResult.Found || fetchResult.Content is null)
                {
                    filesUnavailable++;
                    await MarkNoFileOrRetryAsync(
                        jobId,
                        owner,
                        fetchResult.UnavailableReason ?? "Settlement file unavailable.",
                        now,
                        cancellationToken);
                    _logger.LogInformation(
                        "Daily reconciliation for biller {BillerCode} on {ReportDate}: settlement file not available ({Reason}).",
                        biller.Code,
                        reportDate,
                        fetchResult.UnavailableReason ?? "not found");
                    continue;
                }

                var importResult = await _reconciliationService.ImportAsync(
                    biller.Id,
                    reportDate,
                    fetchResult.Content,
                    fetchResult.IsAuthoritativeFinal,
                    actorUserId: null,
                    cancellationToken);

                if (importResult.ReconciliationProcessed)
                {
                    await MarkCompletedAsync(jobId, owner, importResult, now, biller.Code, reportDate, cancellationToken);
                    reportsGenerated++;
                }
                else if (importResult.ProcessingComplete)
                {
                    await MarkDuplicateSkippedAsync(jobId, owner, importResult, now, cancellationToken);
                }
                else
                {
                    throw new InvalidOperationException(
                        "The identical settlement report is still incomplete and could not be resumed.");
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                failures++;
                var sanitized = SanitizeError(exception);
                _logger.LogError(
                    exception,
                    "Daily reconciliation failed for biller {BillerCode} on {ReportDate}; other billers continue unaffected.",
                    biller.Code,
                    reportDate);

                await TryRecordFailureAsync(biller.Id, reportDate, owner, sanitized, cancellationToken);
            }
        }

        return new DailyReconciliationRunSummary(
            reportDate,
            billers.Count,
            reportsGenerated,
            filesUnavailable,
            failures);
    }

    private async Task<Guid> EnsureJobRowExistsAsync(
        Guid billerId,
        DateOnly reportDate,
        CancellationToken cancellationToken)
    {
        var existingId = await _db.ReconciliationJobRuns
            .AsNoTracking()
            .Where(x => x.BillerId == billerId && x.ReportDate == reportDate)
            .Select(x => (Guid?)x.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (existingId.HasValue)
        {
            return existingId.Value;
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var job = new ReconciliationJobRun
        {
            Id = Guid.NewGuid(),
            BillerId = billerId,
            ReportDate = reportDate,
            Status = "PENDING",
            AttemptCount = 0,
            NextAttemptAt = now,
            CreatedAt = now,
            UpdatedAt = now
        };

        try
        {
            _db.ReconciliationJobRuns.Add(job);
            await _db.SaveChangesAsync(cancellationToken);
            return job.Id;
        }
        catch (DbUpdateException exception) when (IsUniqueConstraintViolation(exception))
        {
            _db.ChangeTracker.Clear();
            return await _db.ReconciliationJobRuns
                .AsNoTracking()
                .Where(x => x.BillerId == billerId && x.ReportDate == reportDate)
                .Select(x => x.Id)
                .SingleAsync(cancellationToken);
        }
    }

    private async Task<bool> TryClaimJobAsync(
        Guid jobId,
        string owner,
        CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var leaseUntil = now.AddMinutes(Math.Max(1, _options.ClaimLeaseMinutes));
        var maxAttempts = Math.Max(1, _options.MaxJobRetries + 1);

        if (_db.Database.IsRelational())
        {
            var claimed = await _db.ReconciliationJobRuns
                .Where(x =>
                    x.Id == jobId &&
                    x.Status != "COMPLETED" &&
                    x.Status != "SKIPPED_DUPLICATE" &&
                    x.AttemptCount < maxAttempts &&
                    (
                        ((x.Status == "PENDING" || x.Status == "NO_FILE" || x.Status == "FAILED") &&
                         (x.NextAttemptAt == null || x.NextAttemptAt <= now))
                        ||
                        (x.Status == "RUNNING" && x.ClaimedUntil != null && x.ClaimedUntil <= now)
                    ))
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(x => x.Status, "RUNNING")
                        .SetProperty(x => x.ClaimOwner, owner)
                        .SetProperty(x => x.ClaimedUntil, leaseUntil)
                        .SetProperty(x => x.AttemptCount, x => x.AttemptCount + 1)
                        .SetProperty(x => x.StartedAt, x => x.StartedAt ?? now)
                        .SetProperty(x => x.UpdatedAt, now),
                    cancellationToken);

            return claimed == 1;
        }

        using var _ = await InMemoryClaimGate.AcquireAsync(jobId.ToString("N"), cancellationToken);
        var row = await _db.ReconciliationJobRuns.FirstOrDefaultAsync(x => x.Id == jobId, cancellationToken);
        if (row is null ||
            row.Status is "COMPLETED" or "SKIPPED_DUPLICATE" ||
            row.AttemptCount >= maxAttempts)
        {
            return false;
        }

        var isDue =
            (row.Status is "PENDING" or "NO_FILE" or "FAILED" && (row.NextAttemptAt is null || row.NextAttemptAt <= now)) ||
            (row.Status == "RUNNING" && row.ClaimedUntil is not null && row.ClaimedUntil <= now);

        if (!isDue)
        {
            return false;
        }

        row.Status = "RUNNING";
        row.ClaimOwner = owner;
        row.ClaimedUntil = leaseUntil;
        row.AttemptCount++;
        row.StartedAt ??= now;
        row.UpdatedAt = now;
        await _db.SaveChangesAsync(cancellationToken);
        return true;
    }

    private async Task MarkCompletedAsync(
        Guid jobId,
        string owner,
        ImportSettlementResult result,
        DateTime now,
        string billerCode,
        DateOnly reportDate,
        CancellationToken cancellationToken)
    {
        var job = await _db.ReconciliationJobRuns
            .FirstOrDefaultAsync(x => x.Id == jobId && x.ClaimOwner == owner, cancellationToken);
        if (job is null)
        {
            return;
        }

        job.Status = "COMPLETED";
        job.ClaimOwner = null;
        job.ClaimedUntil = null;
        job.NextAttemptAt = null;
        job.SettlementFileId = result.SettlementFileId;
        job.ReportId = result.ReportId;
        job.LastError = null;
        job.CompletedAt = now;
        job.UpdatedAt = now;

        await TryAppendJobAuditAsync(
            "DailyReconciliationCompleted",
            job.Id,
            $"Daily reconciliation completed for {billerCode} on {reportDate:yyyy-MM-dd}.",
            JsonSerializer.Serialize(new
            {
                BillerCode = billerCode,
                ReportDate = reportDate,
                result.ReportId,
                result.TotalRecords,
                result.MatchedRecords,
                result.DifferenceCount,
                result.ResolvedUnknownCount
            }),
            now,
            cancellationToken);

        await _db.SaveChangesAsync(cancellationToken);
    }

    private async Task MarkDuplicateSkippedAsync(
        Guid jobId,
        string owner,
        ImportSettlementResult result,
        DateTime now,
        CancellationToken cancellationToken)
    {
        var job = await _db.ReconciliationJobRuns
            .FirstOrDefaultAsync(x => x.Id == jobId && x.ClaimOwner == owner, cancellationToken);
        if (job is null)
        {
            return;
        }

        job.Status = "SKIPPED_DUPLICATE";
        job.ClaimOwner = null;
        job.ClaimedUntil = null;
        job.NextAttemptAt = null;
        job.SettlementFileId = result.SettlementFileId;
        job.ReportId = result.ReportId;
        job.LastError = null;
        job.CompletedAt = now;
        job.UpdatedAt = now;

        await TryAppendJobAuditAsync(
            "DailyReconciliationDuplicateSkipped",
            job.Id,
            "Daily reconciliation skipped identical content because its latest report required no further processing.",
            JsonSerializer.Serialize(new
            {
                result.SettlementFileId,
                result.ReportId,
                result.ReconciliationProcessed
            }),
            now,
            cancellationToken);

        await _db.SaveChangesAsync(cancellationToken);
    }

    private async Task MarkNoFileOrRetryAsync(
        Guid jobId,
        string owner,
        string reason,
        DateTime now,
        CancellationToken cancellationToken)
    {
        var job = await _db.ReconciliationJobRuns
            .FirstOrDefaultAsync(x => x.Id == jobId && x.ClaimOwner == owner, cancellationToken);
        if (job is null)
        {
            return;
        }

        var maxAttempts = Math.Max(1, _options.MaxJobRetries + 1);
        job.Status = "NO_FILE";
        job.ClaimOwner = null;
        job.ClaimedUntil = null;
        job.LastError = Truncate(reason, 1000);
        job.NextAttemptAt = job.AttemptCount < maxAttempts
            ? now.Add(_options.GetRetryDelay(job.AttemptCount))
            : null;
        job.UpdatedAt = now;

        await _db.SaveChangesAsync(cancellationToken);
    }

    private async Task TryRecordFailureAsync(
        Guid billerId,
        DateOnly reportDate,
        string owner,
        string errorMessage,
        CancellationToken cancellationToken)
    {
        _db.ChangeTracker.Clear();
        var job = await _db.ReconciliationJobRuns
            .FirstOrDefaultAsync(
                x => x.BillerId == billerId && x.ReportDate == reportDate && x.ClaimOwner == owner,
                cancellationToken);
        if (job is null)
        {
            return;
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var maxAttempts = Math.Max(1, _options.MaxJobRetries + 1);
        job.Status = "FAILED";
        job.ClaimOwner = null;
        job.ClaimedUntil = null;
        job.LastError = Truncate(errorMessage, 1000);
        job.NextAttemptAt = job.AttemptCount < maxAttempts
            ? now.Add(_options.GetRetryDelay(job.AttemptCount))
            : null;
        job.UpdatedAt = now;

        if (job.NextAttemptAt is null)
        {
            await TryAppendJobAuditAsync(
                "DailyReconciliationFailed",
                job.Id,
                $"Daily reconciliation exhausted retries for biller {billerId:D} on {reportDate:yyyy-MM-dd}.",
                JsonSerializer.Serialize(new
                {
                    BillerId = billerId,
                    ReportDate = reportDate,
                    AttemptCount = job.AttemptCount,
                    Error = job.LastError
                }),
                now,
                cancellationToken);
        }

        await _db.SaveChangesAsync(cancellationToken);
    }

    private async Task TryAppendJobAuditAsync(
        string action,
        Guid jobId,
        string why,
        string newValue,
        DateTime now,
        CancellationToken cancellationToken)
    {
        if (_systemActorProvider is null)
        {
            return;
        }

        try
        {
            var actor = await _systemActorProvider.GetAsync(cancellationToken);
            _db.AuditLogEntries.Add(new AuditLogEntry
            {
                Id = Guid.NewGuid(),
                ActorUserId = actor.UserId,
                ActorType = "SYSTEM",
                Action = action,
                EntityType = "ReconciliationJobRun",
                EntityId = jobId,
                Why = why,
                OldValue = null,
                NewValue = newValue,
                At = now
            });
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Could not resolve system actor for reconciliation job audit {JobId}.", jobId);
        }
    }

    /// <summary>
    /// Builds a unique, length-bounded lease owner identifier (column limit 128).
    /// </summary>
    internal static string BuildWorkerOwner(string? requestedOwner)
    {
        const int maxLength = 128;
        const int uniqueSuffixLength = 32;
        const int separatorLength = 1;
        var prefixLength = maxLength - uniqueSuffixLength - separatorLength;
        var prefix = string.IsNullOrWhiteSpace(requestedOwner)
            ? $"reconcile-{Environment.MachineName}"
            : requestedOwner.Trim();

        if (prefix.Length > prefixLength)
        {
            var hash = Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(prefix)))[..32];
            prefix = $"{prefix[..(prefixLength - hash.Length - separatorLength)]}-{hash}";
        }

        return $"{prefix}-{Guid.NewGuid():N}";
    }

    private static string SanitizeError(Exception exception) =>
        exception is ArgumentException or InvalidOperationException or SettlementFileTooLargeException
            ? exception.Message
            : $"{exception.GetType().Name}: settlement processing error.";

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];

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
}
