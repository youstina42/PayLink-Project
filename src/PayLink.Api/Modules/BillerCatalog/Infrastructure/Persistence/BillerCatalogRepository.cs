using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using PayLink.Api.Data;
using PayLink.Api.Modules.BillerCatalog.Application.Exceptions;
using PayLink.Api.Modules.BillerCatalog.Application.Interfaces;

namespace PayLink.Api.Modules.BillerCatalog.Infrastructure.Persistence;

public sealed class BillerCatalogRepository : IBillerCatalogRepository
{
    private const string BillerNameCollation = "Latin1_General_100_CI_AS_SC";

    private readonly PayLinkDbContext _dbContext;

    public BillerCatalogRepository(PayLinkDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<IReadOnlyList<Biller>> GetBillersAsync(
        string? status,
        CancellationToken cancellationToken = default)
    {
        IQueryable<Biller> query = _dbContext.Billers.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(status))
        {
            var normalizedStatus = status.Trim().ToUpper();
            query = query.Where(biller => biller.Status.ToUpper() == normalizedStatus);
        }

        return await query
            .OrderBy(biller => biller.Name)
            .ToListAsync(cancellationToken);
    }

    public Task<Biller?> GetBillerAsync(
        Guid id,
        CancellationToken cancellationToken = default) =>
        _dbContext.Billers
            .FirstOrDefaultAsync(biller => biller.Id == id, cancellationToken);

    public Task<bool> BillerCodeExistsAsync(
        string code,
        Guid? excludedBillerId = null,
        CancellationToken cancellationToken = default) =>
        _dbContext.Billers.AnyAsync(
            biller => biller.Code == code &&
                      (!excludedBillerId.HasValue || biller.Id != excludedBillerId.Value),
            cancellationToken);

    public Task<bool> BillerNameExistsAsync(
        string normalizedName,
        Guid? excludedBillerId = null,
        CancellationToken cancellationToken = default) =>
        _dbContext.Billers.AnyAsync(
            biller => EF.Functions.Collate(biller.Name.Trim(), BillerNameCollation) ==
                      EF.Functions.Collate(normalizedName, BillerNameCollation) &&
                      (!excludedBillerId.HasValue || biller.Id != excludedBillerId.Value),
            cancellationToken);

    public async Task<IReadOnlyList<BillerService>> GetBillerServicesAsync(
        Guid billerId,
        CancellationToken cancellationToken = default) =>
        await _dbContext.BillerServices
            .AsNoTracking()
            .Where(service => service.BillerId == billerId)
            .OrderBy(service => service.Name)
            .ToListAsync(cancellationToken);

    public Task<BillerService?> GetBillerServiceAsync(
        Guid billerId,
        Guid serviceId,
        CancellationToken cancellationToken = default) =>
        _dbContext.BillerServices.FirstOrDefaultAsync(
            service => service.BillerId == billerId && service.Id == serviceId,
            cancellationToken);

    public async Task<IReadOnlyList<RequiredField>> GetRequiredFieldsAsync(
        Guid serviceId,
        CancellationToken cancellationToken = default) =>
        await _dbContext.RequiredFields
            .AsNoTracking()
            .Where(field => field.ServiceId == serviceId)
            .ToListAsync(cancellationToken);

    public Task<RequiredField?> GetRequiredFieldAsync(
        Guid serviceId,
        Guid fieldId,
        CancellationToken cancellationToken = default) =>
        _dbContext.RequiredFields.FirstOrDefaultAsync(
            field => field.ServiceId == serviceId && field.Id == fieldId,
            cancellationToken);

    public Task<bool> RequiredFieldLabelExistsAsync(
        Guid serviceId,
        string label,
        Guid? excludedFieldId = null,
        CancellationToken cancellationToken = default)
    {
        var normalizedLabel = label.Trim().ToLower();

        return _dbContext.RequiredFields.AnyAsync(
            field => field.ServiceId == serviceId &&
                     (!excludedFieldId.HasValue || field.Id != excludedFieldId.Value) &&
                     field.Label.ToLower() == normalizedLabel,
            cancellationToken);
    }

    public void Add(Biller biller) => _dbContext.Billers.Add(biller);

    public void Add(BillerService service) => _dbContext.BillerServices.Add(service);

    public void Add(RequiredField field) => _dbContext.RequiredFields.Add(field);

    public void Remove(RequiredField field) => _dbContext.RequiredFields.Remove(field);

    public async Task SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await _dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (IsBillerNameUniqueViolation(exception))
        {
            throw new BillerNameConflictException(exception);
        }
    }

    private static bool IsBillerNameUniqueViolation(DbUpdateException exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqlException sqlException &&
                sqlException.Errors.Cast<SqlError>().Any(error =>
                    error.Number == 51000 &&
                    error.Procedure?.EndsWith(
                        "TR_BILLERS_Name_Unique",
                        StringComparison.OrdinalIgnoreCase) == true))
            {
                return true;
            }
        }

        return false;
    }
}
