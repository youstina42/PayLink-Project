namespace PayLink.Api.Modules.Payments.Application.Interfaces;

/// <summary>
/// Temporarily exposes a trusted system actor to the Accounts and Wallet and
/// Fees and Commissions services. The pipeline uses it so automatic capture,
/// release and commission are not rejected as customer-originated operations,
/// while the normal HTTP actor context is left untouched for every other caller.
/// </summary>
public interface IPaymentActorScopeFactory
{
    IDisposable BeginSystemActor(Guid userId, string role);
}
