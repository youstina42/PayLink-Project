using Microsoft.EntityFrameworkCore;
using PayLink.Api.Data;
using PayLink.Api.Modules.BillerCatalog.Application.Interfaces;
using PayLink.Api.Modules.BillerCatalog.Infrastructure.Persistence;

namespace PayLink.Tests.BillerCatalog.Integration;

internal sealed class InMemoryBillerCatalogRepository : IBillerCatalogRepository
{
    private readonly PayLinkDbContext _dbContext;
    private readonly BillerCatalogRepository _repository;

    public InMemoryBillerCatalogRepository(PayLinkDbContext dbContext)
    {
        _dbContext = dbContext;
        _repository = new BillerCatalogRepository(dbContext);
    }

    public Task<IReadOnlyList<Biller>> GetBillersAsync(
        string? status,
        CancellationToken cancellationToken = default) =>
        _repository.GetBillersAsync(status, cancellationToken);

    public Task<Biller?> GetBillerAsync(
        Guid id,
        CancellationToken cancellationToken = default) =>
        _repository.GetBillerAsync(id, cancellationToken);

    public Task<bool> BillerCodeExistsAsync(
        string code,
        Guid? excludedBillerId = null,
        CancellationToken cancellationToken = default) =>
        _repository.BillerCodeExistsAsync(code, excludedBillerId, cancellationToken);

    public Task<IReadOnlyList<BillerService>> GetBillerServicesAsync(
        Guid billerId,
        CancellationToken cancellationToken = default) =>
        _repository.GetBillerServicesAsync(billerId, cancellationToken);

    public Task<BillerService?> GetBillerServiceAsync(
        Guid billerId,
        Guid serviceId,
        CancellationToken cancellationToken = default) =>
        _repository.GetBillerServiceAsync(billerId, serviceId, cancellationToken);

    public async Task<bool> BillerServiceNameExistsAsync(
        Guid billerId,
        string trimmedName,
        Guid? excludedServiceId = null,
        CancellationToken cancellationToken = default)
    {
        var existingNames = await _dbContext.BillerServices
            .AsNoTracking()
            .Where(service =>
                service.BillerId == billerId &&
                (!excludedServiceId.HasValue || service.Id != excludedServiceId.Value))
            .Select(service => service.Name)
            .ToListAsync(cancellationToken);

        return existingNames.Any(name =>
            string.Equals(
                name.Trim(),
                trimmedName.Trim(),
                StringComparison.OrdinalIgnoreCase));
    }

    public Task<IReadOnlyList<RequiredField>> GetRequiredFieldsAsync(
        Guid serviceId,
        CancellationToken cancellationToken = default) =>
        _repository.GetRequiredFieldsAsync(serviceId, cancellationToken);

    public Task<RequiredField?> GetRequiredFieldAsync(
        Guid serviceId,
        Guid fieldId,
        CancellationToken cancellationToken = default) =>
        _repository.GetRequiredFieldAsync(serviceId, fieldId, cancellationToken);

    public Task<bool> RequiredFieldLabelExistsAsync(
        Guid serviceId,
        string label,
        Guid? excludedFieldId = null,
        CancellationToken cancellationToken = default) =>
        _repository.RequiredFieldLabelExistsAsync(
            serviceId,
            label,
            excludedFieldId,
            cancellationToken);

    public void Add(Biller biller) => _repository.Add(biller);

    public void Add(BillerService service) => _repository.Add(service);

    public void Add(RequiredField field) => _repository.Add(field);

    public void Remove(RequiredField field) => _repository.Remove(field);

    public Task SaveChangesAsync(CancellationToken cancellationToken = default) =>
        _repository.SaveChangesAsync(cancellationToken);
}
