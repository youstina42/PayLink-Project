using PayLink.Api.Modules.BillerCatalog.Application.DTOs;
using PayLink.Api.Modules.BillerCatalog.Application.Exceptions;
using PayLink.Api.Modules.BillerCatalog.Application.Interfaces;

namespace PayLink.Api.Modules.BillerCatalog.Presentation;

public static class BillerCatalogEndpoints
{
    public static void MapBillerCatalogEndpoints(this WebApplication app)
    {
        app.MapGet("/api/billers", async (
            string? status,
            IBillerCatalogService service,
            CancellationToken cancellationToken) =>
            await ExecuteAsync(async () =>
                Results.Ok(await service.GetBillersAsync(status, cancellationToken))));

        app.MapGet("/api/billers/{id:guid}", async (
            Guid id,
            IBillerCatalogService service,
            CancellationToken cancellationToken) =>
            await ExecuteAsync(async () =>
                Results.Ok(await service.GetBillerAsync(id, cancellationToken))));

        app.MapPut("/api/billers/{id:guid}", async (
            Guid id,
            UpdateBillerRequest request,
            IBillerCatalogService service,
            CancellationToken cancellationToken) =>
            await ExecuteAsync(async () =>
                Results.Ok(await service.ReplaceBillerAsync(id, request, cancellationToken))));

        app.MapPost("/api/billers", async (
            CreateBillerRequest request,
            IBillerCatalogService service,
            CancellationToken cancellationToken) =>
            await ExecuteAsync(async () =>
            {
                var biller = await service.CreateBillerAsync(request, cancellationToken);
                return Results.Created($"/api/billers/{biller.Id}", biller);
            }));

        app.MapPatch("/api/billers/{id:guid}", async (
            Guid id,
            UpdateBillerRequest request,
            IBillerCatalogService service,
            CancellationToken cancellationToken) =>
            await ExecuteAsync(async () =>
                Results.Ok(await service.PatchBillerAsync(id, request, cancellationToken))));

        app.MapPost("/api/billers/{billerId:guid}/services", async (
            Guid billerId,
            CreateBillerServiceRequest request,
            IBillerCatalogService service,
            CancellationToken cancellationToken) =>
            await ExecuteAsync(async () =>
            {
                var billerService = await service.CreateBillerServiceAsync(
                    billerId,
                    request,
                    cancellationToken);
                return Results.Created(
                    $"/api/billers/{billerId}/services/{billerService.Id}",
                    billerService);
            }));

        app.MapGet("/api/billers/{billerId:guid}/services", async (
            Guid billerId,
            IBillerCatalogService service,
            CancellationToken cancellationToken) =>
            await ExecuteAsync(async () =>
                Results.Ok(await service.GetBillerServicesAsync(billerId, cancellationToken))));

        app.MapGet("/api/billers/{billerId:guid}/services/{serviceId:guid}", async (
            Guid billerId,
            Guid serviceId,
            IBillerCatalogService service,
            CancellationToken cancellationToken) =>
            await ExecuteAsync(async () =>
                Results.Ok(await service.GetBillerServiceAsync(
                    billerId,
                    serviceId,
                    cancellationToken))));

        app.MapPut("/api/billers/{billerId:guid}/services/{serviceId:guid}", async (
            Guid billerId,
            Guid serviceId,
            UpdateBillerServiceRequest request,
            IBillerCatalogService service,
            CancellationToken cancellationToken) =>
            await ExecuteAsync(async () =>
                Results.Ok(await service.UpdateBillerServiceAsync(
                    billerId,
                    serviceId,
                    request,
                    cancellationToken))));

        app.MapPatch("/api/billers/{billerId:guid}/services/{serviceId:guid}", async (
            Guid billerId,
            Guid serviceId,
            UpdateBillerServiceStatusRequest request,
            IBillerCatalogService service,
            CancellationToken cancellationToken) =>
            await ExecuteAsync(async () =>
                Results.Ok(await service.UpdateBillerServiceStatusAsync(
                    billerId,
                    serviceId,
                    request,
                    cancellationToken))));

        app.MapPost(
            "/api/billers/{billerId:guid}/services/{serviceId:guid}/required-fields",
            async (
                Guid billerId,
                Guid serviceId,
                CreateRequiredFieldRequest request,
                IBillerCatalogService service,
                CancellationToken cancellationToken) =>
                await ExecuteAsync(async () =>
                {
                    var requiredField = await service.CreateRequiredFieldAsync(
                        billerId,
                        serviceId,
                        request,
                        cancellationToken);
                    return Results.Created(
                        $"/api/billers/{billerId}/services/{serviceId}/required-fields/{requiredField.Id}",
                        requiredField);
                }));

        app.MapGet(
            "/api/billers/{billerId:guid}/services/{serviceId:guid}/required-fields",
            async (
                Guid billerId,
                Guid serviceId,
                IBillerCatalogService service,
                CancellationToken cancellationToken) =>
                await ExecuteAsync(async () =>
                    Results.Ok(await service.GetRequiredFieldsAsync(
                        billerId,
                        serviceId,
                        cancellationToken))));

        app.MapPut(
            "/api/billers/{billerId:guid}/services/{serviceId:guid}/required-fields/{fieldId:guid}",
            async (
                Guid billerId,
                Guid serviceId,
                Guid fieldId,
                UpdateRequiredFieldRequest request,
                IBillerCatalogService service,
                CancellationToken cancellationToken) =>
                await ExecuteAsync(async () =>
                    Results.Ok(await service.UpdateRequiredFieldAsync(
                        billerId,
                        serviceId,
                        fieldId,
                        request,
                        cancellationToken))));

        app.MapDelete(
            "/api/billers/{billerId:guid}/services/{serviceId:guid}/required-fields/{fieldId:guid}",
            async (
                Guid billerId,
                Guid serviceId,
                Guid fieldId,
                IBillerCatalogService service,
                CancellationToken cancellationToken) =>
                await ExecuteAsync(async () =>
                {
                    await service.DeleteRequiredFieldAsync(
                        billerId,
                        serviceId,
                        fieldId,
                        cancellationToken);
                    return Results.Ok(new
                    {
                        message = "Required field deleted successfully."
                    });
                }));

        app.MapPost(
            "/api/billers/{billerId:guid}/services/{serviceId:guid}/validate-input",
            async (
                Guid billerId,
                Guid serviceId,
                ValidateCustomerInputRequest request,
                IBillerCatalogService service,
                CancellationToken cancellationToken) =>
                await ExecuteAsync(async () =>
                {
                    var result = await service.ValidateCustomerInputAsync(
                        billerId,
                        serviceId,
                        request,
                        cancellationToken);

                    return result.IsValid
                        ? Results.Ok(new
                        {
                            valid = true,
                            message = result.Message
                        })
                        : Results.BadRequest(new
                        {
                            valid = false,
                            errors = result.Errors
                        });
                }));
    }

    private static async Task<IResult> ExecuteAsync(Func<Task<IResult>> operation)
    {
        try
        {
            return await operation();
        }
        catch (BillerCatalogException exception)
        {
            var message = new { message = exception.Message };
            return exception.Kind switch
            {
                BillerCatalogErrorKind.NotFound => Results.NotFound(message),
                BillerCatalogErrorKind.Validation => Results.BadRequest(message),
                BillerCatalogErrorKind.Conflict => Results.Conflict(message),
                _ => throw new InvalidOperationException(
                    $"Unsupported BillerCatalog error kind: {exception.Kind}.",
                    exception)
            };
        }
    }
}
