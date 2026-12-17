using PayLink.Api.Data;

namespace PayLink.Api.Modules.AccountsAndWallet.Application.Interfaces;

public interface IAccountsAndWalletRepository
{
    IQueryable<TEntity> Query<TEntity>() where TEntity : class;

    void Add<TEntity>(TEntity entity) where TEntity : class;

    Task<T> ExecuteInTransactionAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken = default);

    Task<T> ExecuteInSerializableTransactionAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken = default) =>
        ExecuteInTransactionAsync(operation, cancellationToken);

    Task<Wallet> LockWalletAsync(Guid walletId, CancellationToken cancellationToken = default);

    void ClearTracking();
}
