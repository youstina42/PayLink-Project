using PayLink.Api.Data;
using PayLink.Api.Modules.FeesAndCommissions.Application.Interfaces;

namespace PayLink.Api.Modules.FeesAndCommissions.Infrastructure.Persistence;

public sealed class EfFeesAndCommissionsRepository : IFeesAndCommissionsRepository
{
    private readonly PayLinkDbContext _dbContext;

    public EfFeesAndCommissionsRepository(PayLinkDbContext dbContext)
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
