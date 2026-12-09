using PayLink.Api.Modules.AccountsAndWallet.Application.Interfaces;

namespace PayLink.Tests;

internal sealed class TestAccountsAndWalletActorContext : IAccountsAndWalletActorContext
{
    public Guid? UserId { get; private set; }

    public string? Role { get; private set; }

    public bool IsAuthenticated => UserId.HasValue;

    public void Authenticate(Guid userId, string role)
    {
        UserId = userId;
        Role = role;
    }

    public void SignOut()
    {
        UserId = null;
        Role = null;
    }
}
