using System.Security.Claims;
using PayLink.Api.Modules.BillerCatalog.Application.DTOs;
using PayLink.Api.Modules.BillerCatalog.Application.Exceptions;
using PayLink.Api.Modules.BillerCatalog.Application.Interfaces;

namespace PayLink.Api.Modules.BillerCatalog.Presentation;

public static class BillerCatalogEndpoints
{
    public static void MapBillerCatalogEndpoints(this WebApplication app)
    {
        app.MapGet("/api/admin/billers", async (
            string? status,
            HttpContext context,
            IBillerCatalogService service,
            CancellationToken cancellationToken) =>
            !TryGetActorId(context.User, out _)
                ? Results.Unauthorized()
                : await ExecuteAsync(async () =>
                    Results.Ok(await service.GetAdminBillersAsync(status, cancellationToken))))
            .RequireAuthorization(policy => policy.RequireRole("Admin"))
            .WithTags("BillerCatalog")
            .WithName("GetAdminBillers");

        app.MapGet("/api/billers", async (
            IBillerCatalogService service,
            CancellationToken cancellationToken) =>
            await ExecuteAsync(async () =>
                Results.Ok(await service.GetBillersAsync("Active", cancellationToken))))
            .WithTags("BillerCatalog")
            .WithName("GetActiveBillers");

        app.MapGet("/api/billers/{id:guid}", async (
            Guid id,
            IBillerCatalogService service,
            CancellationToken cancellationToken) =>
            await ExecuteAsync(async () =>
                Results.Ok(await service.GetBillerAsync(id, cancellationToken))))
            .WithTags("BillerCatalog")
            .WithName("GetActiveBiller");

        app.MapPut("/api/billers/{id:guid}", async (
            Guid id,
            UpdateBillerRequest request,
            HttpContext context,
            IBillerCatalogService service,
            CancellationToken cancellationToken) =>
            !TryGetActorId(context.User, out _)
                ? Results.Unauthorized()
                : await ExecuteAsync(async () =>
                    Results.Ok(await service.ReplaceBillerAsync(id, request, cancellationToken))))
            .RequireAuthorization(policy => policy.RequireRole("Admin"))
            .WithTags("BillerCatalog")
            .WithName("ReplaceBiller");

        app.MapPost("/api/billers", async (
            CreateBillerRequest request,
            HttpContext context,
            IBillerCatalogService service,
            CancellationToken cancellationToken) =>
            !TryGetActorId(context.User, out _)
                ? Results.Unauthorized()
                : await ExecuteAsync(async () =>
                {
                    var biller = await service.CreateBillerAsync(request, cancellationToken);
                    return Results.Created($"/api/billers/{biller.Id}", biller);
                }))
            .RequireAuthorization(policy => policy.RequireRole("Admin"))
            .WithTags("BillerCatalog")
            .WithName("CreateBiller");

        app.MapPatch("/api/billers/{id:guid}", async (
            Guid id,
            UpdateBillerRequest request,
            HttpContext context,
            IBillerCatalogService service,
            CancellationToken cancellationToken) =>
            !TryGetActorId(context.User, out _)
                ? Results.Unauthorized()
                : await ExecuteAsync(async () =>
                    Results.Ok(await service.PatchBillerAsync(id, request, cancellationToken))))
            .RequireAuthorization(policy => policy.RequireRole("Admin"))
            .WithTags("BillerCatalog")
            .WithName("PatchBiller");

        app.MapPost("/api/billers/{billerId:guid}/services", async (
            Guid billerId,
            CreateBillerServiceRequest request,
            HttpContext context,
            IBillerCatalogService service,
            CancellationToken cancellationToken) =>
            !TryGetActorId(context.User, out _)
                ? Results.Unauthorized()
                : await ExecuteAsync(async () =>
                {
                    var billerService = await service.CreateBillerServiceAsync(
                        billerId,
                        request,
                        cancellationToken);
                    return Results.Created(
                        $"/api/billers/{billerId}/services/{billerService.Id}",
                        billerService);
                }))
            .RequireAuthorization(policy => policy.RequireRole("Admin"))
            .WithTags("BillerCatalog")
            .WithName("CreateBillerService");

        app.MapGet("/api/billers/{billerId:guid}/services", async (
            Guid billerId,
            IBillerCatalogService service,
            CancellationToken cancellationToken) =>
            await ExecuteAsync(async () =>
                Results.Ok(await service.GetBillerServicesAsync(billerId, cancellationToken))))
            .WithTags("BillerCatalog")
            .WithName("GetActiveBillerServices");

        app.MapGet("/api/billers/{billerId:guid}/services/{serviceId:guid}", async (
            Guid billerId,
            Guid serviceId,
            IBillerCatalogService service,
            CancellationToken cancellationToken) =>
            await ExecuteAsync(async () =>
                Results.Ok(await service.GetBillerServiceAsync(
                    billerId,
                    serviceId,
                    cancellationToken))))
            .WithTags("BillerCatalog")
            .WithName("GetActiveBillerService");

        app.MapPut("/api/billers/{billerId:guid}/services/{serviceId:guid}", async (
            Guid billerId,
            Guid serviceId,
            UpdateBillerServiceRequest request,
            HttpContext context,
            IBillerCatalogService service,
            CancellationToken cancellationToken) =>
            !TryGetActorId(context.User, out _)
                ? Results.Unauthorized()
                : await ExecuteAsync(async () =>
                    Results.Ok(await service.UpdateBillerServiceAsync(
                        billerId,
                        serviceId,
                        request,
                        cancellationToken))))
            .RequireAuthorization(policy => policy.RequireRole("Admin"))
            .WithTags("BillerCatalog")
            .WithName("UpdateBillerService");

        app.MapPatch("/api/billers/{billerId:guid}/services/{serviceId:guid}", async (
            Guid billerId,
            Guid serviceId,
            UpdateBillerServiceStatusRequest request,
            HttpContext context,
            IBillerCatalogService service,
            CancellationToken cancellationToken) =>
            !TryGetActorId(context.User, out _)
                ? Results.Unauthorized()
                : await ExecuteAsync(async () =>
                    Results.Ok(await service.UpdateBillerServiceStatusAsync(
                        billerId,
                        serviceId,
                        request,
                        cancellationToken))))
            .RequireAuthorization(policy => policy.RequireRole("Admin"))
            .WithTags("BillerCatalog")
            .WithName("UpdateBillerServiceStatus");

        app.MapPost(
            "/api/billers/{billerId:guid}/services/{serviceId:guid}/required-fields",
            async (
                Guid billerId,
                Guid serviceId,
                CreateRequiredFieldRequest request,
                HttpContext context,
                IBillerCatalogService service,
                CancellationToken cancellationToken) =>
                !TryGetActorId(context.User, out _)
                    ? Results.Unauthorized()
                    : await ExecuteAsync(async () =>
                    {
                        var requiredField = await service.CreateRequiredFieldAsync(
                            billerId,
                            serviceId,
                            request,
                            cancellationToken);
                        return Results.Created(
                            $"/api/billers/{billerId}/services/{serviceId}/required-fields/{requiredField.Id}",
                            requiredField);
                    }))
            .RequireAuthorization(policy => policy.RequireRole("Admin"))
            .WithTags("BillerCatalog")
            .WithName("CreateRequiredField");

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
                        cancellationToken))))
            .WithTags("BillerCatalog")
            .WithName("GetRequiredFields");

        app.MapPut(
            "/api/billers/{billerId:guid}/services/{serviceId:guid}/required-fields/{fieldId:guid}",
            async (
                Guid billerId,
                Guid serviceId,
                Guid fieldId,
                UpdateRequiredFieldRequest request,
                HttpContext context,
                IBillerCatalogService service,
                CancellationToken cancellationToken) =>
                !TryGetActorId(context.User, out _)
                    ? Results.Unauthorized()
                    : await ExecuteAsync(async () =>
                        Results.Ok(await service.UpdateRequiredFieldAsync(
                            billerId,
                            serviceId,
                            fieldId,
                            request,
                            cancellationToken))))
            .RequireAuthorization(policy => policy.RequireRole("Admin"))
            .WithTags("BillerCatalog")
            .WithName("UpdateRequiredField");

        app.MapDelete(
            "/api/billers/{billerId:guid}/services/{serviceId:guid}/required-fields/{fieldId:guid}",
            async (
                Guid billerId,
                Guid serviceId,
                Guid fieldId,
                HttpContext context,
                IBillerCatalogService service,
                CancellationToken cancellationToken) =>
                !TryGetActorId(context.User, out _)
                    ? Results.Unauthorized()
                    : await ExecuteAsync(async () =>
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
                    }))
            .RequireAuthorization(policy => policy.RequireRole("Admin"))
            .WithTags("BillerCatalog")
            .WithName("DeleteRequiredField");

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
                }))
            .WithTags("BillerCatalog")
            .WithName("ValidateCustomerInput");
    }

    private static bool TryGetActorId(ClaimsPrincipal principal, out Guid actorId)
    {
        actorId = Guid.Empty;
        if (principal.Identity?.IsAuthenticated != true)
        {
            return false;
        }

        var nameIdentifier = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        var subject = principal.FindFirstValue("sub");
        if (nameIdentifier is not null &&
            (!Guid.TryParse(nameIdentifier, out var identifierId) ||
             (subject is not null &&
              (!Guid.TryParse(subject, out var subjectId) || identifierId != subjectId))))
        {
            return false;
        }

        var value = nameIdentifier ?? subject;
        return Guid.TryParse(value, out actorId) && actorId != Guid.Empty;
    }

    private static async Task<IResult> ExecuteAsync(Func<Task<IResult>> operation)
    {
        try
        {
            return await operation();
        }
        catch (UnauthorizedAccessException)
        {
            return Results.Forbid();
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
