namespace PayLink.Api.Modules.FeesAndCommissions.Application.Interfaces;

public interface IFeesAndCommissionsRepository
{
    IQueryable<TEntity> Query<TEntity>() where TEntity : class;

    void Add<TEntity>(TEntity entity) where TEntity : class;

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}
