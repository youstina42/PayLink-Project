using PayLink.Api.Data;

namespace PayLink.Api.Modules.BillerCatalog.Application.Interfaces;

public interface IBillerCatalogRepository
{
    /// <summary>
    /// Gets billers matching the optional status, ordered by Name using the persistence provider's native ordering.
    /// </summary>
    Task<IReadOnlyList<Biller>> GetBillersAsync(
        string? status,
        CancellationToken cancellationToken = default);

    Task<Biller?> GetBillerAsync(
        Guid id,
        CancellationToken cancellationToken = default);

    Task<bool> BillerCodeExistsAsync(
        string code,
        Guid? excludedBillerId = null,
        CancellationToken cancellationToken = default);

    Task<bool> BillerNameExistsAsync(
        string normalizedName,
        Guid? excludedBillerId = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets a biller's services ordered by Name using the persistence provider's native ordering.
    /// </summary>
    Task<IReadOnlyList<BillerService>> GetBillerServicesAsync(
        Guid billerId,
        CancellationToken cancellationToken = default);

    Task<BillerService?> GetBillerServiceAsync(
        Guid billerId,
        Guid serviceId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<RequiredField>> GetRequiredFieldsAsync(
        Guid serviceId,
        CancellationToken cancellationToken = default);

    Task<RequiredField?> GetRequiredFieldAsync(
        Guid serviceId,
        Guid fieldId,
        CancellationToken cancellationToken = default);

    Task<bool> RequiredFieldLabelExistsAsync(
        Guid serviceId,
        string label,
        Guid? excludedFieldId = null,
        CancellationToken cancellationToken = default);

    Task<User?> GetUserAsync(
        Guid userId,
        CancellationToken cancellationToken = default);

    void Add(Biller biller);

    void Add(BillerService service);

    void Add(RequiredField field);

    void Add(AuditLogEntry auditLogEntry);

    void Remove(RequiredField field);

    Task SaveChangesAsync(CancellationToken cancellationToken = default);
}
