using Microsoft.Extensions.Options;
using PayLink.Api.Data;
using PayLink.Api.Modules.Reconciliation.Application.Configuration;
using PayLink.Api.Modules.Reconciliation.Application.Interfaces;

namespace PayLink.Api.Modules.Reconciliation.Infrastructure;

public sealed class FileSystemSettlementFileSource : ISettlementFileSource
{
    private readonly ReconciliationOptions _options;

    public FileSystemSettlementFileSource(IOptions<ReconciliationOptions> options)
    {
        _options = options.Value;
    }

    public Task<SettlementFileFetchResult> TryFetchAsync(
        Biller biller,
        DateOnly reportDate,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(_options.SettlementDirectory) ||
            !Directory.Exists(_options.SettlementDirectory))
        {
            return Task.FromResult(SettlementFileFetchResult.NotAvailable(
                "No settlement directory is configured or accessible."));
        }

        var dateToken = reportDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var candidates = new[]
        {
            $"{biller.Code}_{dateToken}.csv",
            $"{biller.AdapterKey}_{dateToken}.csv",
            $"{biller.Code}-{dateToken}.csv",
            $"{biller.AdapterKey}-{dateToken}.csv"
        }
        .Where(name => !string.IsNullOrWhiteSpace(name))
        .Distinct(StringComparer.OrdinalIgnoreCase);

        foreach (var fileName in candidates)
        {
            var safeFileName = Path.GetFileName(fileName);
            var fullPath = Path.Combine(_options.SettlementDirectory, safeFileName);
            if (File.Exists(fullPath))
            {
                var stream = new FileStream(
                    fullPath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read);
                // A local file and optional marker cannot authenticate completeness or origin.
                return Task.FromResult(SettlementFileFetchResult.Available(stream));
            }
        }

        return Task.FromResult(SettlementFileFetchResult.NotAvailable(
            $"Settlement file for biller '{biller.Code}' on {dateToken} is not yet available."));
    }
}
