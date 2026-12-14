using PayLink.Api.Modules.Reconciliation.Application.DTOs;
using PayLink.Api.Modules.Reconciliation.Application.Interfaces;

namespace PayLink.Api.Modules.Reconciliation.Presentation;

public static class ReconciliationEndpoints
{
    public static IEndpointRouteBuilder MapReconciliationEndpoints(
        this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/reconciliation")
            .WithTags("Reconciliation")
            .RequireAuthorization(policy =>
                policy.RequireRole("Admin", "Support", "SupportEmployee"));

        group.MapPost("/settlement-files",
            async (
                Guid billerId,
                DateOnly fileDate,
                HttpRequest request,
                IReconciliationService service,
                CancellationToken cancellationToken) =>
            {
                if (!string.Equals(
                        request.ContentType?.Split(';')[0].Trim(),
                        "text/csv",
                        StringComparison.OrdinalIgnoreCase))
                {
                    return Results.StatusCode(
                        StatusCodes.Status415UnsupportedMediaType);
                }

                try
                {
                    var result = await service.ImportAsync(
                        billerId,
                        fileDate,
                        request.Body,
                        cancellationToken);

                    return Results.Created(
                        $"/api/reconciliation/reports/{result.ReportId}",
                        result);
                }
                catch (ArgumentException exception)
                {
                    return Results.BadRequest(new { error = exception.Message });
                }
                catch (InvalidOperationException exception)
                {
                    return Results.NotFound(new { error = exception.Message });
                }
            })
            .WithName("ImportSettlementFile")
            .WithSummary("Import a biller settlement CSV and generate its reconciliation report.")
            .Accepts<string>("text/csv")
            .Produces<ImportSettlementResult>(StatusCodes.Status201Created)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status415UnsupportedMediaType);

        group.MapGet("/reports/{reportId:guid}",
            async (
                Guid reportId,
                IReconciliationService service,
                CancellationToken cancellationToken) =>
            {
                var report = await service.GetReportAsync(
                    reportId,
                    cancellationToken);

                return report is null
                    ? Results.NotFound()
                    : Results.Ok(report);
            })
            .WithName("GetReconciliationReport")
            .WithSummary("Get a reconciliation report and its differences.")
            .Produces<ReconciliationReportResponse>()
            .Produces(StatusCodes.Status404NotFound);

        group.MapGet("/differences/open",
            async (
                IReconciliationService service,
                CancellationToken cancellationToken) =>
                Results.Ok(await service.GetOpenDifferencesAsync(
                    cancellationToken)))
            .WithName("GetOpenReconciliationDifferences")
            .WithSummary("List unresolved reconciliation differences for support.")
            .Produces<IReadOnlyList<ReconciliationDifferenceResponse>>();

        group.MapPost("/differences/{differenceId:guid}/resolve",
            async (
                Guid differenceId,
                IReconciliationService service,
                CancellationToken cancellationToken) =>
            {
                var resolved = await service.ResolveDifferenceAsync(
                    differenceId,
                    cancellationToken);

                return resolved
                    ? Results.NoContent()
                    : Results.NotFound();
            })
            .WithName("ResolveReconciliationDifference")
            .WithSummary("Mark a reconciliation difference as resolved.")
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status404NotFound);

        return endpoints;
    }
}
