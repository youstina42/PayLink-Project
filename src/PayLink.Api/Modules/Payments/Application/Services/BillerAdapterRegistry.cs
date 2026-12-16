using PayLink.Api.Modules.Payments.Application.Interfaces;

namespace PayLink.Api.Modules.Payments.Application.Services;

public sealed class BillerAdapterRegistry : IBillerAdapterRegistry
{
    private readonly IReadOnlyList<IPaymentBillerAdapter> _adapters;

    public BillerAdapterRegistry(IEnumerable<IPaymentBillerAdapter> adapters)
    {
        ArgumentNullException.ThrowIfNull(adapters);
        _adapters = adapters.ToArray();
    }

    public IPaymentBillerAdapter? Resolve(string adapterKey)
    {
        if (string.IsNullOrWhiteSpace(adapterKey))
        {
            return null;
        }

        var normalized = adapterKey.Trim();
        return _adapters.FirstOrDefault(adapter => adapter.CanHandle(normalized));
    }
}
