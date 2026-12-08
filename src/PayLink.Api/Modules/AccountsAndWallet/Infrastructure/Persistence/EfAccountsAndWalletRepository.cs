using Microsoft.EntityFrameworkCore;
using PayLink.Api.Data;
using PayLink.Api.Modules.AccountsAndWallet.Application.Interfaces;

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

    public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) =>
        _dbContext.SaveChangesAsync(cancellationToken);
}
