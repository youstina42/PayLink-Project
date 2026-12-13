namespace PayLink.Api.Modules.BillerIntegration.Application.Interfaces;

public interface IBillerAdapterFactory
{
    bool TryGetAdapter(string adapterKey, out IBillerAdapter? adapter);

    IBillerAdapter GetAdapter(string adapterKey);
}
