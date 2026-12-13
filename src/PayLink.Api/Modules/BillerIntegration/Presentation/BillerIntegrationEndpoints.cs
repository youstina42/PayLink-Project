using PayLink.Api.Modules.BillerIntegration.Application.DTOs;
using PayLink.Api.Modules.BillerIntegration.Application.Interfaces;

namespace PayLink.Api.Modules.BillerIntegration.Presentation;

public static class BillerIntegrationEndpoints
{
    public static IEndpointRouteBuilder MapBillerIntegrationCallbacks(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/biller-callbacks/topupnet", async (
            HttpRequest request,
            IBillerCallbackProcessor processor,
            CancellationToken cancellationToken) =>
        {
            await using var buffer = new MemoryStream();
            await request.Body.CopyToAsync(buffer, cancellationToken);
            var result = await processor.ProcessAsync(
                new BillerCallbackProcessingRequest(
                    request.Headers["X-TopUpNet-Timestamp"].ToString(),
                    request.Headers["X-TopUpNet-Signature"].ToString(),
                    buffer.ToArray()),
                cancellationToken);
            return result switch
            {
                BillerCallbackProcessingResult.Processed => Results.StatusCode(StatusCodes.Status200OK),
                BillerCallbackProcessingResult.Invalid => Results.StatusCode(StatusCodes.Status400BadRequest),
                BillerCallbackProcessingResult.Unavailable =>
                    Results.StatusCode(StatusCodes.Status503ServiceUnavailable),
                _ => throw new InvalidOperationException("Unsupported biller callback processing result.")
            };
        });

        return endpoints;
    }
}
