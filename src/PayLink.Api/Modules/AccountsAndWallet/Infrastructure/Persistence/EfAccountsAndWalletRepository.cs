using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using PayLink.Api.Data;
using PayLink.Api.Modules.AccountsAndWallet.Application.Interfaces;
using PayLink.Api.Modules.AccountsAndWallet.Domain;

namespace PayLink.Api.Modules.AccountsAndWallet.Infrastructure.Persistence;

public sealed class EfAccountsAndWalletRepository : IAccountsAndWalletRepository
{
    private readonly PayLinkDbContext _dbContext;

    public EfAccountsAndWalletRepository(PayLinkDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public IQueryable<TEntity> Query<TEntity>() where TEntity : class =>
        _dbContext.Set<TEntity>();

    public void Add<TEntity>(TEntity entity) where TEntity : class =>
        _dbContext.Set<TEntity>().Add(entity);

    private Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) =>
        _dbContext.SaveChangesAsync(cancellationToken);

    public Task<T> ExecuteInTransactionAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken = default) =>
        ExecuteInTransactionCoreAsync(operation, IsolationLevel.ReadCommitted, cancellationToken);

    public Task<T> ExecuteInSerializableTransactionAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken = default) =>
        ExecuteInTransactionCoreAsync(operation, IsolationLevel.Serializable, cancellationToken);

    private async Task<T> ExecuteInTransactionCoreAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        IsolationLevel isolationLevel,
        CancellationToken cancellationToken)
    {
        if (_dbContext.Database.CurrentTransaction is not null)
        {
            var result = await operation(cancellationToken);
            await SaveChangesAsync(cancellationToken);
            return result;
        }

        if (IsInMemoryProvider())
        {
            var inMemoryResult = await operation(cancellationToken);
            await SaveChangesAsync(cancellationToken);
            return inMemoryResult;
        }

        const int maxAttempts = 3;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var transaction = await _dbContext.Database.BeginTransactionAsync(
                    isolationLevel,
                    cancellationToken);

                var result = await operation(cancellationToken);
                await SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return result;
            }
            catch (Exception exception) when (IsRetryableConcurrencyFailure(exception))
            {
                _dbContext.ChangeTracker.Clear();
                if (attempt >= maxAttempts)
                {
                    throw new WalletConcurrencyException(
                        "The wallet operation could not complete after retrying concurrency conflicts.",
                        exception);
                }

                await Task.Delay(TimeSpan.FromMilliseconds(attempt * 25), cancellationToken);
            }
            catch (DbUpdateException)
            {
                _dbContext.ChangeTracker.Clear();
                throw;
            }
        }
    }

    public async Task<Wallet> LockWalletAsync(
        Guid walletId,
        CancellationToken cancellationToken = default)
    {
        Wallet? wallet;
        if (IsInMemoryProvider())
        {
            wallet = await _dbContext.Wallets
                .SingleOrDefaultAsync(item => item.Id == walletId, cancellationToken);
        }
        else
        {
            wallet = await _dbContext.Wallets
                .FromSqlInterpolated(
                    $"SELECT * FROM [WALLETS] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {walletId}")
                .SingleOrDefaultAsync(cancellationToken);
        }

        return wallet ?? throw new InvalidOperationException("The wallet does not exist.");
    }

    public void ClearTracking() => _dbContext.ChangeTracker.Clear();

    private bool IsInMemoryProvider() =>
        string.Equals(
            _dbContext.Database.ProviderName,
            "Microsoft.EntityFrameworkCore.InMemory",
            StringComparison.Ordinal);

    private static bool IsRetryableConcurrencyFailure(Exception exception)
    {
        if (exception is DbUpdateConcurrencyException)
        {
            return true;
        }

        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqlException { Number: 1205 })
            {
                return true;
            }
        }

        return false;
    }
}
