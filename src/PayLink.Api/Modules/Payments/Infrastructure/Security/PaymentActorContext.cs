using PayLink.Api.Modules.AccountsAndWallet.Application.Interfaces;
using PayLink.Api.Modules.Payments.Application.Interfaces;

namespace PayLink.Api.Modules.Payments.Infrastructure.Security;

/// <summary>
/// Wraps the production HTTP actor context and optionally overlays a trusted
/// payment-processing actor for the duration of one pipeline execution.
///
/// The overlay exists because automatic capture/release and agent commission are
/// system operations, while the API request that started the payment is normally
/// made by a customer. The overlay is asynchronous-flow local, so concurrent
/// requests and unrelated Accounts and Wallet calls keep their real actor.
/// </summary>
public sealed class PaymentActorContext : IAccountsAndWalletActorContext, IPaymentActorScopeFactory
{
    private static readonly AsyncLocal<ActorOverride?> AmbientActor = new();
    private readonly IAccountsAndWalletActorContext _inner;

    public PaymentActorContext(IAccountsAndWalletActorContext inner)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
    }

    public bool IsAuthenticated => AmbientActor.Value is not null || _inner.IsAuthenticated;

    public Guid? UserId => AmbientActor.Value?.UserId ?? _inner.UserId;

    public string? Role => AmbientActor.Value?.Role ?? _inner.Role;

    public IDisposable BeginSystemActor(Guid userId, string role)
    {
        if (userId == Guid.Empty)
        {
            throw new ArgumentException("A system actor identifier is required.", nameof(userId));
        }

        if (string.IsNullOrWhiteSpace(role))
        {
            throw new ArgumentException("A system actor role is required.", nameof(role));
        }

        var previous = AmbientActor.Value;
        AmbientActor.Value = new ActorOverride(userId, role);
        return new ActorScope(previous);
    }

    private sealed record ActorOverride(Guid UserId, string Role);

    private sealed class ActorScope : IDisposable
    {
        private readonly ActorOverride? _previous;
        private bool _disposed;

        public ActorScope(ActorOverride? previous)
        {
            _previous = previous;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            AmbientActor.Value = _previous;
            _disposed = true;
        }
    }
}
