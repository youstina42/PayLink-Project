using PayLink.Api.Modules.BillerIntegration.Application.Interfaces;

namespace PayLink.Api.Modules.BillerIntegration.Infrastructure.Adapters;

public sealed class BillerAdapterFactory : IBillerAdapterFactory
{
    private readonly IReadOnlyDictionary<string, IBillerProviderAdapter> _adapters;

    public BillerAdapterFactory(IEnumerable<IBillerProviderAdapter> adapters)
    {
        ArgumentNullException.ThrowIfNull(adapters);

        var adaptersByKey = new Dictionary<string, IBillerProviderAdapter>(StringComparer.OrdinalIgnoreCase);
        foreach (var adapter in adapters)
        {
            ArgumentNullException.ThrowIfNull(adapter);

            if (string.IsNullOrWhiteSpace(adapter.AdapterKey))
            {
                throw new ArgumentException(
                    "Every biller adapter must declare a non-empty AdapterKey.",
                    nameof(adapters));
            }

            var normalizedKey = adapter.AdapterKey.Trim();
            if (!adaptersByKey.TryAdd(normalizedKey, adapter))
            {
                throw new InvalidOperationException(
                    $"More than one biller adapter is registered for AdapterKey '{adapter.AdapterKey}'.");
            }
        }

        _adapters = adaptersByKey;
    }

    public IBillerProviderAdapter GetAdapter(string adapterKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(adapterKey);

        var normalizedKey = adapterKey.Trim();
        return _adapters.TryGetValue(normalizedKey, out var adapter)
            ? adapter
            : throw new KeyNotFoundException(
                $"No biller adapter is registered for AdapterKey '{adapterKey}'.");
    }

    public bool TryGetAdapter(string adapterKey, out IBillerProviderAdapter? adapter)
    {
        if (string.IsNullOrWhiteSpace(adapterKey))
        {
            adapter = null;
            return false;
        }

        return _adapters.TryGetValue(adapterKey.Trim(), out adapter);
    }
}
