namespace PayLink.Api.Modules.AccountsAndWallet.Application.Interfaces;

public interface IAccountsAndWalletRepository
{
    IQueryable<TEntity> Query<TEntity>() where TEntity : class;

    void Add<TEntity>(TEntity entity) where TEntity : class;

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}
