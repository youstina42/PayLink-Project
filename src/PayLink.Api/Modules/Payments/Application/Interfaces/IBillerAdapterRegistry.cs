namespace PayLink.Api.Modules.Payments.Application.Interfaces;

/// <summary>
/// Resolves the biller adapter registered for a persisted biller adapter key.
/// </summary>
public interface IBillerAdapterRegistry
{
    IPaymentBillerAdapter? Resolve(string adapterKey);
}
