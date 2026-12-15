using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using PayLink.Api.Data;
using PayLink.Api.Modules.Reconciliation.Application.DTOs;
using PayLink.Api.Modules.Reconciliation.Application.Interfaces;

namespace PayLink.Api.Modules.Reconciliation.Presentation;

public static class ReconciliationEndpoints
{
    private static readonly HashSet<string> StaffRoles = new(StringComparer.OrdinalIgnoreCase)
    {
        "Admin",
        "Support",
        "SupportEmployee"
    };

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
                HttpContext httpContext,
                PayLinkDbContext dbContext,
                IReconciliationService service,
                CancellationToken cancellationToken) =>
            {
                var actorResult = await ResolvePersistedStaffActorAsync(httpContext.User, dbContext, cancellationToken);
                if (actorResult.Failure is not null)
                {
                    return actorResult.Failure;
                }

                if (!string.Equals(
                        request.ContentType?.Split(';')[0].Trim(),
                        "text/csv",
                        StringComparison.OrdinalIgnoreCase))
                {
                    return Results.Problem(
                        title: "Unsupported media type",
                        detail: "Settlement files must be uploaded with Content-Type 'text/csv'.",
                        statusCode: StatusCodes.Status415UnsupportedMediaType);
                }

                try
                {
                    var result = await service.ImportAsync(
                        billerId,
                        fileDate,
                        request.Body,
                        false, // Manual uploads are never authoritative; clients cannot assert finality.
                        actorResult.ActorUserId,
                        cancellationToken);

                    return result.IsDuplicateReplay
                        ? Results.Ok(result)
                        : Results.Created($"/api/reconciliation/reports/{result.ReportId}", result);
                }
                catch (SettlementFileTooLargeException exception)
                {
                    return Results.Problem(
                        title: "Payload too large",
                        detail: exception.Message,
                        statusCode: StatusCodes.Status413PayloadTooLarge);
                }
                catch (ArgumentException exception)
                {
                    return Results.Problem(
                        title: "Invalid settlement file",
                        detail: exception.Message,
                        statusCode: StatusCodes.Status400BadRequest);
                }
                catch (UnauthorizedAccessException)
                {
                    return Results.Forbid();
                }
                catch (InvalidOperationException exception)
                {
                    return Results.Problem(
                        title: "Resource not found",
                        detail: exception.Message,
                        statusCode: StatusCodes.Status404NotFound);
                }
            })
            .WithName("ImportSettlementFile")
            .WithSummary("Import a biller settlement CSV and generate its reconciliation report.")
            .Accepts<string>("text/csv")
            .Produces<ImportSettlementResult>(StatusCodes.Status201Created)
            .Produces<ImportSettlementResult>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType);

        group.MapGet("/reports",
            async (
                Guid? billerId,
                DateOnly? fromDate,
                DateOnly? toDate,
                bool? hasDifferences,
                int? page,
                int? pageSize,
                HttpContext httpContext,
                PayLinkDbContext dbContext,
                IReconciliationService service,
                CancellationToken cancellationToken) =>
            {
                var actorResult = await ResolvePersistedStaffActorAsync(httpContext.User, dbContext, cancellationToken);
                if (actorResult.Failure is not null)
                {
                    return actorResult.Failure;
                }

                if (fromDate.HasValue && toDate.HasValue && fromDate.Value > toDate.Value)
                {
                    return Results.Problem(
                        title: "Invalid date range",
                        detail: "fromDate cannot be after toDate.",
                        statusCode: StatusCodes.Status400BadRequest);
                }

                var result = await service.ListReportsAsync(
                    new ReconciliationReportQuery(
                        billerId,
                        fromDate,
                        toDate,
                        hasDifferences,
                        page ?? 1,
                        pageSize ?? 20),
                    cancellationToken);

                return Results.Ok(result);
            })
            .WithName("ListReconciliationReports")
            .WithSummary("List reconciliation reports with pagination and filters.")
            .Produces<PagedResult<ReconciliationReportSummaryResponse>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapGet("/reports/{reportId:guid}",
            async (
                Guid reportId,
                HttpContext httpContext,
                PayLinkDbContext dbContext,
                IReconciliationService service,
                CancellationToken cancellationToken) =>
            {
                var actorResult = await ResolvePersistedStaffActorAsync(httpContext.User, dbContext, cancellationToken);
                if (actorResult.Failure is not null)
                {
                    return actorResult.Failure;
                }

                var report = await service.GetReportAsync(reportId, cancellationToken);
                return report is null
                    ? Results.Problem(
                        title: "Report not found",
                        detail: "The specified reconciliation report does not exist.",
                        statusCode: StatusCodes.Status404NotFound)
                    : Results.Ok(report);
            })
            .WithName("GetReconciliationReport")
            .WithSummary("Get a reconciliation report and its differences.")
            .Produces<ReconciliationReportResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("/reports/{reportId:guid}/differences",
            async (
                Guid reportId,
                bool? resolved,
                string? differenceType,
                int? page,
                int? pageSize,
                HttpContext httpContext,
                PayLinkDbContext dbContext,
                IReconciliationService service,
                CancellationToken cancellationToken) =>
            {
                var actorResult = await ResolvePersistedStaffActorAsync(httpContext.User, dbContext, cancellationToken);
                if (actorResult.Failure is not null)
                {
                    return actorResult.Failure;
                }

                var result = await service.ListReportDifferencesAsync(
                    reportId,
                    new ReconciliationDifferenceQuery(resolved, differenceType, page ?? 1, pageSize ?? 50),
                    cancellationToken);

                return result is null
                    ? Results.Problem(
                        title: "Report not found",
                        detail: "The specified reconciliation report does not exist.",
                        statusCode: StatusCodes.Status404NotFound)
                    : Results.Ok(result);
            })
            .WithName("ListReconciliationReportDifferences")
            .WithSummary("List discrepancies for a reconciliation report with pagination and filters.")
            .Produces<PagedResult<ReconciliationDifferenceResponse>>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("/differences/open",
            async (
                HttpContext httpContext,
                PayLinkDbContext dbContext,
                IReconciliationService service,
                CancellationToken cancellationToken) =>
            {
                var actorResult = await ResolvePersistedStaffActorAsync(httpContext.User, dbContext, cancellationToken);
                if (actorResult.Failure is not null)
                {
                    return actorResult.Failure;
                }

                return Results.Ok(await service.GetOpenDifferencesAsync(cancellationToken));
            })
            .WithName("GetOpenReconciliationDifferences")
            .WithSummary("List unresolved reconciliation differences for support.")
            .Produces<IReadOnlyList<ReconciliationDifferenceResponse>>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapGet("/differences/{differenceId:guid}",
            async (
                Guid differenceId,
                HttpContext httpContext,
                PayLinkDbContext dbContext,
                IReconciliationService service,
                CancellationToken cancellationToken) =>
            {
                var actorResult = await ResolvePersistedStaffActorAsync(httpContext.User, dbContext, cancellationToken);
                if (actorResult.Failure is not null)
                {
                    return actorResult.Failure;
                }

                var detail = await service.GetDifferenceByIdAsync(differenceId, cancellationToken);
                return detail is null
                    ? Results.Problem(
                        title: "Difference not found",
                        detail: "The specified reconciliation difference does not exist.",
                        statusCode: StatusCodes.Status404NotFound)
                    : Results.Ok(detail);
            })
            .WithName("GetReconciliationDifference")
            .WithSummary("Retrieve detailed evidence and resolution state for a reconciliation discrepancy.")
            .Produces<ReconciliationDifferenceDetailResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/differences/{differenceId:guid}/resolve",
            async (
                Guid differenceId,
                ResolveDifferenceRequest? request,
                HttpContext httpContext,
                PayLinkDbContext dbContext,
                IReconciliationService service,
                CancellationToken cancellationToken) =>
            {
                var actorResult = await ResolvePersistedStaffActorAsync(httpContext.User, dbContext, cancellationToken);
                if (actorResult.Failure is not null)
                {
                    return actorResult.Failure;
                }

                if (request is null)
                {
                    return Results.Problem(
                        title: "Invalid resolution request",
                        detail: "A resolution request body containing a reason is required.",
                        statusCode: StatusCodes.Status400BadRequest);
                }

                try
                {
                    var resolved = await service.ResolveDifferenceAsync(
                        differenceId,
                        actorResult.ActorUserId,
                        request,
                        cancellationToken);

                    return resolved is null
                        ? Results.Problem(
                            title: "Difference not found",
                            detail: "The specified reconciliation difference does not exist.",
                            statusCode: StatusCodes.Status404NotFound)
                        : Results.Ok(resolved);
                }
                catch (ArgumentException exception)
                {
                    return Results.Problem(
                        title: "Invalid resolution request",
                        detail: exception.Message,
                        statusCode: StatusCodes.Status400BadRequest);
                }
                catch (ReconciliationConflictException exception)
                {
                    return Results.Problem(
                        title: "Difference already resolved",
                        detail: exception.Message,
                        statusCode: StatusCodes.Status409Conflict);
                }
                catch (UnauthorizedAccessException)
                {
                    return Results.Forbid();
                }
            })
            .WithName("ResolveReconciliationDifference")
            .WithSummary("Record an authorized manual support resolution for a reconciliation discrepancy.")
            .Produces<ReconciliationDifferenceDetailResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        return endpoints;
    }

    private static async Task<(Guid ActorUserId, IResult? Failure)> ResolvePersistedStaffActorAsync(
        ClaimsPrincipal principal,
        PayLinkDbContext dbContext,
        CancellationToken cancellationToken)
    {
        var rawUserId = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? principal.FindFirstValue("sub");
        if (!Guid.TryParse(rawUserId, out var actorUserId) || actorUserId == Guid.Empty)
        {
            return (Guid.Empty, Results.Unauthorized());
        }

        var user = await dbContext.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == actorUserId, cancellationToken);

        if (user is null || !StaffRoles.Contains(user.Role))
        {
            return (Guid.Empty, Results.Forbid());
        }

        return (user.Id, null);
    }
}
