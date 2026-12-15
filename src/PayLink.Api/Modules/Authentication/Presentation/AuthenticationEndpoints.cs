using PayLink.Api.Modules.Authentication.Application;
using System.Security.Claims;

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
                        string.IsNullOrWhiteSpace(request.Password) ||
                        request.UserId == Guid.Empty ||
                        (request.UserId.HasValue &&
                         (!string.IsNullOrWhiteSpace(request.EmailAddress) ||
                          !string.IsNullOrWhiteSpace(request.MobileNumber))) ||
                        (!string.IsNullOrWhiteSpace(request.EmailAddress) &&
                         !string.IsNullOrWhiteSpace(request.MobileNumber)) ||
                        (request.UserId is null &&
                         string.IsNullOrWhiteSpace(request.EmailAddress) &&
                         string.IsNullOrWhiteSpace(request.MobileNumber)))
                    {
                        return Results.BadRequest(new
                        {
                            error = "One login identifier and a password are required."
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
                        ? Results.Problem(
                            statusCode: StatusCodes.Status401Unauthorized,
                            title: "Unauthorized",
                            detail: "The login credentials are invalid.")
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

        endpoints.MapGet(
                "/api/auth/me",
                async (
                    JwtTokenService service,
                    ClaimsPrincipal principal,
                    CancellationToken cancellationToken) =>
                {
                    var currentUser = await service.GetCurrentUserAsync(principal, cancellationToken);
                    return currentUser is null
                        ? Results.Problem(
                            statusCode: StatusCodes.Status401Unauthorized,
                            title: "Unauthorized",
                            detail: "The authenticated user could not be verified.")
                        : Results.Ok(currentUser);
                })
            .RequireAuthorization()
            .WithTags("Authentication")
            .WithName("GetCurrentUser")
            .WithSummary("Get the authenticated user's profile.")
            .WithDescription("Verifies the JWT identity against persisted user data and returns only safe profile fields.")
            .Produces<CurrentUserResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        return endpoints;
    }
}
