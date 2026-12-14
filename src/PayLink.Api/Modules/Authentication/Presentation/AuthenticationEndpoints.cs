using PayLink.Api.Modules.Authentication.Application;

namespace PayLink.Api.Modules.Authentication.Presentation;

public static class AuthenticationEndpoints
{
    public static IEndpointRouteBuilder MapAuthenticationEndpoints(
        this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost(
                "/api/auth/token",
                async (
                    CreateAccessTokenRequest request,
                    JwtTokenService service,
                    JwtTokenOptions options,
                    CancellationToken cancellationToken) =>
                {
                    if (request is null ||
                        request.UserId == Guid.Empty ||
                        string.IsNullOrWhiteSpace(request.Password))
                    {
                        return Results.BadRequest(new
                        {
                            error = "A user ID and password are required."
                        });
                    }

                    if (!options.HasValidSettings)
                    {
                        return Results.Problem(
                            statusCode: StatusCodes.Status503ServiceUnavailable,
                            title: "Authentication is not configured",
                            detail: "Configure a JWT signing key of at least 32 bytes, a non-empty issuer and audience, and an access-token lifetime between 1 and 1440 minutes.");
                    }

                    var token = await service.CreateAsync(
                        request,
                        cancellationToken);

                    return token is null
                        ? Results.Unauthorized()
                        : Results.Ok(token);
                })
            .AllowAnonymous()
            .WithTags("Authentication")
            .WithName("CreateAccessToken")
            .WithSummary("Issue a short-lived JWT access token.")
            .Produces<AccessTokenResponse>()
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        return endpoints;
    }
}
