using PayLink.Api.Modules.BillerIntegration.Application.DTOs;
using PayLink.Api.Modules.BillerIntegration.Application.Interfaces;

namespace PayLink.Api.Modules.BillerIntegration.Presentation;

public static class BillerIntegrationEndpoints
{
    public const int MaxCallbackBodyBytes = 64 * 1024;

    public static IEndpointRouteBuilder MapBillerIntegrationCallbacks(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/biller-callbacks/topupnet", async (
            HttpRequest request,
            IBillerCallbackProcessor processor,
            CancellationToken cancellationToken) =>
        {
            if (request.ContentLength is > MaxCallbackBodyBytes)
            {
                return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            }

            var rawBody = await ReadBoundedBodyAsync(request.Body, MaxCallbackBodyBytes, cancellationToken);
            if (rawBody is null)
            {
                return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            }

            var result = await processor.ProcessAsync(
                new BillerCallbackProcessingRequest(
                    request.Headers["X-TopUpNet-Timestamp"].ToString(),
                    request.Headers["X-TopUpNet-Signature"].ToString(),
                    rawBody),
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

    private static async Task<byte[]?> ReadBoundedBodyAsync(
        Stream body,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        await using var buffer = new MemoryStream();
        var chunk = new byte[4096];
        var total = 0;

        while (true)
        {
            var read = await body.ReadAsync(chunk, cancellationToken);
            if (read == 0)
            {
                return buffer.ToArray();
            }

            total += read;
            if (total > maxBytes)
            {
                return null;
            }

            await buffer.WriteAsync(chunk.AsMemory(0, read), cancellationToken);
        }
    }
}
