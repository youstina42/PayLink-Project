namespace PayLink.Api.Modules.BillerIntegration.Application.Interfaces;

public interface IBillerAdapterFactory
{
    bool TryGetAdapter(string adapterKey, out IBillerProviderAdapter? adapter);

    IBillerProviderAdapter GetAdapter(string adapterKey);
}
