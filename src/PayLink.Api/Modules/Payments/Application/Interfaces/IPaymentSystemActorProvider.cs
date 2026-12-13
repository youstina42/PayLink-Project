namespace PayLink.Api.Modules.Payments.Application.Interfaces;

/// <summary>
/// The trusted service account used by the payment pipeline for privileged wallet
/// operations. It is a persisted user with the <c>System</c> role.
/// </summary>
public sealed record PaymentSystemActor(Guid UserId, string Role);

/// <summary>
/// Supplies the persisted service account used for hold, capture, release and
/// agent-commission processing.
/// </summary>
public interface IPaymentSystemActorProvider
{
    Task<PaymentSystemActor> GetAsync(CancellationToken cancellationToken = default);
}
