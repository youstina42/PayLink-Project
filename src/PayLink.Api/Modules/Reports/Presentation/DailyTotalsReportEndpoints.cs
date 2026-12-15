using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using PayLink.Api.Modules.Reports.Application;

namespace PayLink.Api.Modules.Reports.Presentation;

public static class DailyTotalsReportEndpoints
{
    public static WebApplication MapDailyTotalsReportEndpoints(this WebApplication app)
    {
        app.MapGet("/api/admin/reports/daily-totals",
                async Task<IResult> (
                    string? date,
                    DailyTotalsReportService service,
                    HttpContext context,
                    ILoggerFactory loggerFactory,
                    CancellationToken cancellationToken) =>
                {
                    if (!Guid.TryParse(
                            context.User.FindFirstValue(ClaimTypes.NameIdentifier) ??
                            context.User.FindFirstValue("sub"),
                            out var actorId) ||
                        actorId == Guid.Empty)
                    {
                        return TypedResults.Problem(
                            statusCode: StatusCodes.Status401Unauthorized,
                            title: "Unauthorized",
                            detail: "A valid authenticated user identifier is required.");
                    }

                    if (!DateOnly.TryParseExact(
                            date,
                            "yyyy-MM-dd",
                            CultureInfo.InvariantCulture,
                            DateTimeStyles.None,
                            out var reportDate))
                    {
                        return TypedResults.Problem(
                            statusCode: StatusCodes.Status400BadRequest,
                            title: "Invalid date",
                            detail: "Date must use the YYYY-MM-DD format.");
                    }

                    try
                    {
                        var report = await service.GetAsync(actorId, reportDate, cancellationToken);
                        return TypedResults.Ok(new DailyTotalsReportApiResponse(
                            report.Date,
                            report.TotalPayments,
                            report.SuccessfulPayments,
                            report.FailedPayments,
                            report.TotalEarnedServiceFees,
                            report.TotalCommissionsPaid,
                            report.FailuresByBiller));
                    }
                    catch (UnauthorizedAccessException)
                    {
                        return TypedResults.Problem(
                            statusCode: StatusCodes.Status403Forbidden,
                            title: "Forbidden",
                            detail: "The authenticated actor is not authorized for this report.");
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception exception)
                    {
                        loggerFactory.CreateLogger(nameof(DailyTotalsReportEndpoints)).LogError(
                            "Daily totals report failed ({ExceptionType}).",
                            exception.GetType().Name);
                        return TypedResults.Problem(
                            statusCode: StatusCodes.Status500InternalServerError,
                            title: "Internal server error",
                            detail: "The report could not be generated.");
                    }
                })
            .RequireAuthorization(policy => policy.RequireRole("Admin"))
            .WithName("GetDailyPaymentTotals")
            .WithSummary("Get daily payment totals")
            .WithDescription(
                "Aggregates payments created during the UTC interval [date 00:00, next date 00:00). " +
                "Completed payments remain successful after a customer refund; refunded completed payments " +
                "do not contribute service-fee income. Commission totals use persisted commission ledger entries.")
            .Produces<DailyTotalsReportApiResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        return app;
    }
}

public sealed record DailyTotalsReportApiResponse(
    DateOnly Date,
    int TotalPayments,
    int SuccessfulPayments,
    int FailedPayments,
    decimal TotalEarnedServiceFees,
    decimal TotalCommissionsPaid,
    IReadOnlyList<BillerFailureTotal> FailuresByBiller);
