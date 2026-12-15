using PayLink.Api.Modules.BillerCatalog.Application.DTOs;

namespace PayLink.Api.Modules.BillerCatalog.Application.Interfaces;

public interface IBillerCatalogService
{
    Task<IReadOnlyList<BillerDto>> GetBillersAsync(
        string? status,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<BillerDto>> GetAdminBillersAsync(
        string? status = null,
        CancellationToken cancellationToken = default);

    Task<BillerDto> GetBillerAsync(
        Guid id,
        CancellationToken cancellationToken = default);

    Task<BillerDto> CreateBillerAsync(
        CreateBillerRequest request,
        CancellationToken cancellationToken = default);

    Task<BillerDto> ReplaceBillerAsync(
        Guid id,
        UpdateBillerRequest request,
        CancellationToken cancellationToken = default);

    Task<BillerDto> PatchBillerAsync(
        Guid id,
        UpdateBillerRequest request,
        CancellationToken cancellationToken = default);

    Task<BillerServiceDto> CreateBillerServiceAsync(
        Guid billerId,
        CreateBillerServiceRequest request,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<BillerServiceDto>> GetBillerServicesAsync(
        Guid billerId,
        CancellationToken cancellationToken = default);

    Task<BillerServiceDto> GetBillerServiceAsync(
        Guid billerId,
        Guid serviceId,
        CancellationToken cancellationToken = default);

    Task<BillerServiceDto> UpdateBillerServiceAsync(
        Guid billerId,
        Guid serviceId,
        UpdateBillerServiceRequest request,
        CancellationToken cancellationToken = default);

    Task<BillerServiceDto> UpdateBillerServiceStatusAsync(
        Guid billerId,
        Guid serviceId,
        UpdateBillerServiceStatusRequest request,
        CancellationToken cancellationToken = default);

    Task<RequiredFieldDto> CreateRequiredFieldAsync(
        Guid billerId,
        Guid serviceId,
        CreateRequiredFieldRequest request,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<RequiredFieldDto>> GetRequiredFieldsAsync(
        Guid billerId,
        Guid serviceId,
        CancellationToken cancellationToken = default);

    Task<RequiredFieldDto> UpdateRequiredFieldAsync(
        Guid billerId,
        Guid serviceId,
        Guid fieldId,
        UpdateRequiredFieldRequest request,
        CancellationToken cancellationToken = default);

    Task DeleteRequiredFieldAsync(
        Guid billerId,
        Guid serviceId,
        Guid fieldId,
        CancellationToken cancellationToken = default);

    Task<CustomerInputValidationResultDto> ValidateCustomerInputAsync(
        Guid billerId,
        Guid serviceId,
        ValidateCustomerInputRequest request,
        CancellationToken cancellationToken = default);
}
