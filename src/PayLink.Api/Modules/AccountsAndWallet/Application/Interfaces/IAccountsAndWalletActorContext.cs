namespace PayLink.Api.Modules.AccountsAndWallet.Application.Interfaces;

public interface IAccountsAndWalletActorContext
{
    Guid? UserId { get; }

    string? Role { get; }

    bool IsAuthenticated { get; }
}
