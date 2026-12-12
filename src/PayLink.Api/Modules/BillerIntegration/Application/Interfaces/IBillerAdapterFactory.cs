namespace PayLink.Api.Modules.BillerIntegration.Application.Interfaces;

public interface IBillerAdapterFactory
{
    IBillerAdapter GetAdapter(string adapterKey);
}
