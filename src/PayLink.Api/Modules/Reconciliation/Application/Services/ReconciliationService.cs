using System.Globalization;
using Microsoft.EntityFrameworkCore;
using PayLink.Api.Data;
using PayLink.Api.Modules.Reconciliation.Application.DTOs;
using PayLink.Api.Modules.Reconciliation.Application.Interfaces;

namespace PayLink.Api.Modules.Reconciliation.Application.Services;

public sealed class ReconciliationService : IReconciliationService
{
    private readonly PayLinkDbContext _db;

    public ReconciliationService(PayLinkDbContext db)
    {
        _db = db;
    }

    public async Task<ImportSettlementResult> ImportAsync(
        Guid billerId,
        DateOnly fileDate,
        Stream csvStream,
        CancellationToken cancellationToken = default)
    {
        if (billerId == Guid.Empty)
            throw new ArgumentException("A biller id is required.");

        if (csvStream is null || !csvStream.CanRead)
            throw new ArgumentException(
                "A readable settlement CSV file is required.");

        if (!await _db.Billers.AnyAsync(
                x => x.Id == billerId, cancellationToken))
        {
            throw new InvalidOperationException(
                "The specified biller does not exist.");
        }

        var records = await ReadCsvAsync(
            csvStream, cancellationToken);

        if (records.Count == 0)
            throw new ArgumentException(
                "The settlement file contains no records.");

        var settlementFile = new SettlementFile
        {
            Id = Guid.NewGuid(),
            BillerId = billerId,
            FileDate = fileDate,
            ImportedAt = DateTime.UtcNow
        };

        _db.SettlementFiles.Add(settlementFile);

        var rows = records.Select(r => new SettlementRow
        {
            Id = Guid.NewGuid(),
            SettlementFileId = settlementFile.Id,
            Reference = r.Reference,
            Amount = r.Amount,
            Status = NormalizeStatus(r.Status)
        }).ToList();

        _db.SettlementRows.AddRange(rows);

        var payments = await (
            from payment in _db.Payments.AsNoTracking()
            join service in _db.BillerServices.AsNoTracking()
                on payment.ServiceId equals service.Id
            where service.BillerId == billerId
                  && payment.CreatedAt >=
                     fileDate.ToDateTime(TimeOnly.MinValue)
                  && payment.CreatedAt <
                     fileDate.AddDays(1).ToDateTime(TimeOnly.MinValue)
            select payment
        ).ToListAsync(cancellationToken);

        var paymentIds = payments.Select(payment => payment.Id).ToArray();
        var paymentHistory = await _db.PaymentHistoryEvents
            .AsNoTracking()
            .Where(history => paymentIds.Contains(history.PaymentId))
            .OrderByDescending(history => history.At)
            .ThenByDescending(history => history.Id)
            .Select(history => new
            {
                history.PaymentId,
                history.ToState
            })
            .ToListAsync(cancellationToken);
        var latestEventStates = paymentHistory
            .GroupBy(history => history.PaymentId)
            .ToDictionary(group => group.Key, group => group.First().ToState);

        var paymentsByReference = payments.ToDictionary(
            x => x.Reference,
            StringComparer.OrdinalIgnoreCase);

        var differences = new List<ReconciliationDifference>();
        var matched = 0;

        var seenReferences = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);

        foreach (var row in rows)
        {
            if (!seenReferences.Add(row.Reference))
            {
                differences.Add(CreateDifference(
                    null,
                    row.Reference,
                    "DUPLICATE_SETTLEMENT_REFERENCE",
                    row.Status,
                    "NOT_CHECKED",
                    row.Amount,
                    null,
                    "The settlement file contains this payment reference more than once."));

                continue;
            }

            if (!paymentsByReference.TryGetValue(
                    row.Reference, out var payment))
            {
                differences.Add(CreateDifference(
                    null,
                    row.Reference,
                    "PAYMENT_NOT_FOUND",
                    row.Status,
                    "NOT_FOUND",
                    row.Amount,
                    null,
                    "The settlement record has no matching PayLink payment for this biller and file date."));

                continue;
            }

            var payLinkStatus = GetPayLinkStatus(payment, latestEventStates);

            var statusMatches = string.Equals(
                row.Status,
                payLinkStatus,
                StringComparison.OrdinalIgnoreCase);

            var amountMatches = row.Amount == payment.Amount;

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
                $"{row.Amount.ToString("F2", CultureInfo.InvariantCulture)}. " +
                $"PayLink status/amount: {payLinkStatus} / " +
                $"{payment.Amount.ToString("F2", CultureInfo.InvariantCulture)}.";

            differences.Add(CreateDifference(
                payment.Id,
                row.Reference,
                type,
                row.Status,
                payLinkStatus,
                row.Amount,
                payment.Amount,
                details));
        }

        foreach (var payment in payments)
        {
            if (seenReferences.Contains(payment.Reference))
                continue;

            differences.Add(CreateDifference(
                payment.Id,
                payment.Reference,
                "MISSING_FROM_SETTLEMENT",
                "NOT_REPORTED",
                GetPayLinkStatus(payment, latestEventStates),
                null,
                payment.Amount,
                "The PayLink payment for this biller and file date is missing from the settlement file."));
        }

        var report = new ReconciliationReport
        {
            Id = Guid.NewGuid(),
            SettlementFileId = settlementFile.Id,
            ReportDate = fileDate,
            GeneratedAt = DateTime.UtcNow,
            NoDifferences = differences.Count == 0
        };

        _db.ReconciliationReports.Add(report);

        foreach (var difference in differences)
        {
            difference.ReportId = report.Id;
        }

        _db.ReconciliationDifferences.AddRange(differences);

        await _db.SaveChangesAsync(cancellationToken);

        return new ImportSettlementResult(
            settlementFile.Id,
            report.Id,
            rows.Count,
            matched,
            differences.Count);
    }

    public async Task<ReconciliationReportResponse?> GetReportAsync(
        Guid reportId,
        CancellationToken cancellationToken = default)
    {
        var report = await _db.ReconciliationReports
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.Id == reportId,
                cancellationToken);

        if (report is null)
            return null;

        var rows = await _db.SettlementRows
            .AsNoTracking()
            .Where(x => x.SettlementFileId == report.SettlementFileId)
            .CountAsync(cancellationToken);

        var differences = await _db.ReconciliationDifferences
            .AsNoTracking()
            .Where(x => x.ReportId == reportId)
            .OrderBy(x => x.Reference)
            .ToListAsync(cancellationToken);

        var differenceResponses =
            differences.Select(ToResponse).ToList();

        var settlementRecordDifferences =
            differenceResponses.Count(
                x => x.DifferenceType != "MISSING_FROM_SETTLEMENT");

        return new ReconciliationReportResponse(
            report.Id,
            report.SettlementFileId,
            report.ReportDate,
            report.GeneratedAt,
            rows,
            rows - settlementRecordDifferences,
            differenceResponses.Count,
            report.NoDifferences,
            differenceResponses);
    }

    public async Task<IReadOnlyList<ReconciliationDifferenceResponse>>
        GetOpenDifferencesAsync(
            CancellationToken cancellationToken = default)
    {
        var differences = await _db.ReconciliationDifferences
            .AsNoTracking()
            .Where(x => !x.Resolved)
            .OrderByDescending(x => x.Id)
            .ToListAsync(cancellationToken);

        return differences.Select(ToResponse).ToList();
    }

    public async Task<bool> ResolveDifferenceAsync(
        Guid differenceId,
        CancellationToken cancellationToken = default)
    {
        var difference = await _db.ReconciliationDifferences
            .FirstOrDefaultAsync(
                x => x.Id == differenceId,
                cancellationToken);

        if (difference is null)
            return false;

        difference.Resolved = true;

        await _db.SaveChangesAsync(cancellationToken);

        return true;
    }

    private static ReconciliationDifference CreateDifference(
        Guid? paymentId,
        string reference,
        string type,
        string settlementStatus,
        string payLinkStatus,
        decimal? settlementAmount,
        decimal? payLinkAmount,
        string details)
    {
        return new ReconciliationDifference
        {
            Id = Guid.NewGuid(),
            ReportId = Guid.Empty,
            PaymentId = paymentId,
            Reference = reference,
            DifferenceType = type,
            SettlementStatus = settlementStatus,
            PaylinkStatus = payLinkStatus,
            SettlementAmount = settlementAmount,
            PayLinkAmount = payLinkAmount,
            Details = details,
            Resolved = false
        };
    }

    private static ReconciliationDifferenceResponse ToResponse(
        ReconciliationDifference x)
    {
        return new ReconciliationDifferenceResponse(
            x.Id,
            x.PaymentId,
            x.Reference,
            x.DifferenceType,
            x.SettlementStatus,
            x.PaylinkStatus,
            x.SettlementAmount,
            x.PayLinkAmount,
            x.Details,
            x.Resolved);
    }

    private static string NormalizeStatus(string status)
    {
        var value = status.Trim()
            .Replace("_", string.Empty)
            .Replace(" ", string.Empty)
            .ToUpperInvariant();

        return value switch
        {
            "COMPLETED" or "SUCCESS" or "SUCCEEDED"
                or "PAID" or "SETTLED" => "PAID",

            "REFUNDED" => "FAILED",

            "FAILED" or "FAILURE" or "REJECTED" => "FAILED",

            "PENDING" or "PROCESSING" => "PENDING",

            "UNKNOWN" or "INDETERMINATE" => "UNKNOWN",

            _ => value
        };
    }

    private static string GetPayLinkStatus(
        Payment payment,
        IReadOnlyDictionary<Guid, string> latestEventStates)
    {
        return NormalizeStatus(
            latestEventStates.TryGetValue(payment.Id, out var latestState)
                ? latestState
                : payment.State);
    }

    private static async Task<List<SettlementCsvRecord>> ReadCsvAsync(
        Stream stream,
        CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(
            stream, leaveOpen: true);

        var headerLine =
            await reader.ReadLineAsync(cancellationToken);

        if (string.IsNullOrWhiteSpace(headerLine))
            throw new ArgumentException("CSV header is missing.");

        var headers = ParseCsvLine(headerLine)
            .Select(x => x.Trim())
            .ToList();

        var referenceIndex = FindHeader(
            headers,
            "Reference",
            "PaymentReference",
            "SettlementReference");

        var amountIndex = FindHeader(
            headers,
            "Amount",
            "Total");

        var statusIndex = FindHeader(
            headers,
            "Status",
            "PaymentStatus");

        if (referenceIndex < 0 ||
            amountIndex < 0 ||
            statusIndex < 0)
        {
            throw new ArgumentException(
                "CSV must contain Reference, Amount, and Status columns.");
        }

        var records = new List<SettlementCsvRecord>();
        var lineNumber = 1;

        while (await reader.ReadLineAsync(cancellationToken)
               is { } line)
        {
            lineNumber++;

            if (string.IsNullOrWhiteSpace(line))
                continue;

            var fields = ParseCsvLine(line);

            var max = Math.Max(
                referenceIndex,
                Math.Max(amountIndex, statusIndex));

            if (fields.Count <= max)
            {
                throw new ArgumentException(
                    $"CSV line {lineNumber} does not contain all required values.");
            }

            var reference = fields[referenceIndex].Trim();
            var status = fields[statusIndex].Trim();

            if (string.IsNullOrWhiteSpace(reference) ||
                string.IsNullOrWhiteSpace(status))
            {
                throw new ArgumentException(
                    $"CSV line {lineNumber} has an empty reference or status.");
            }

            if (!decimal.TryParse(
                    fields[amountIndex].Trim(),
                    NumberStyles.Number,
                    CultureInfo.InvariantCulture,
                    out var amount) ||
                amount < 0)
            {
                throw new ArgumentException(
                    $"CSV line {lineNumber} has an invalid amount.");
            }

            records.Add(new SettlementCsvRecord(
                reference, amount, status));
        }

        return records;
    }

    private static int FindHeader(
        IReadOnlyList<string> headers,
        params string[] candidates)
    {
        return headers.ToList().FindIndex(
            x => candidates.Any(
                c => string.Equals(
                    x, c, StringComparison.OrdinalIgnoreCase)));
    }

    private static List<string> ParseCsvLine(string line)
    {
        var values = new List<string>();
        var current = new System.Text.StringBuilder();
        var quoted = false;

        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];

            if (ch == '"')
            {
                if (quoted &&
                    i + 1 < line.Length &&
                    line[i + 1] == '"')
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
            throw new ArgumentException(
                "CSV contains an unterminated quoted field.");
        }

        values.Add(current.ToString());

        return values;
    }

    private sealed record SettlementCsvRecord(
        string Reference,
        decimal Amount,
        string Status);
}
