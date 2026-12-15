using PayLink.Api.Data;

namespace PayLink.Api.Modules.Reconciliation.Application.Interfaces;

public sealed record SettlementFileFetchResult(
    bool Found,
    Stream? Content = null,
    // Legacy, unverified claim; reconciliation never uses it to authorize financial changes.
    bool IsAuthoritativeFinal = false,
    string? UnavailableReason = null) : IAsyncDisposable
{
    public static SettlementFileFetchResult Available(
        Stream content,
        bool isAuthoritativeFinal = false) =>
        new(true, content, isAuthoritativeFinal, null);

    public static SettlementFileFetchResult NotAvailable(string reason) =>
        new(false, null, false, reason);

    public async ValueTask DisposeAsync()
    {
        if (Content is not null)
        {
            await Content.DisposeAsync();
        }
    }
}

public interface ISettlementFileSource
{
    Task<SettlementFileFetchResult> TryFetchAsync(
        Biller biller,
        DateOnly reportDate,
        CancellationToken cancellationToken = default);
}
