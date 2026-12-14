using System.Security.Claims;
using PayLink.Api.Modules.Notifications.Application.DTOs;
using PayLink.Api.Modules.Notifications.Application.Interfaces;

namespace PayLink.Api.Modules.Notifications.Presentation;

public static class NotificationEndpoints
{
    public static IEndpointRouteBuilder MapNotificationsEndpoints(
        this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/notifications")
            .WithTags("Notifications")
            .RequireAuthorization();

        group.MapPost("",
            async (
                CreateNotificationRequest request,
                INotificationService service,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (request is null)
                {
                    return Results.BadRequest(new
                    {
                        error = "A notification request is required."
                    });
                }

                if (!CanAccessCustomer(context.User, request.CustomerId))
                {
                    return Results.Forbid();
                }

                try
                {
                    var result = IsStaff(context.User)
                        ? await service.CreateAsync(request, cancellationToken)
                        : await service.CreateForCustomerAsync(
                            GetCustomerId(context.User),
                            request,
                            cancellationToken);

                    return Results.Created(
                        $"/api/notifications/{result.Id}",
                        result);
                }
                catch (ArgumentException exception)
                {
                    return Results.BadRequest(new { error = exception.Message });
                }
                catch (InvalidOperationException exception)
                {
                    return Results.BadRequest(new { error = exception.Message });
                }
            })
            .WithName("CreateNotification")
            .WithSummary("Queue a notification for SMS, email, or push delivery.")
            .Produces<NotificationResponse>(StatusCodes.Status201Created)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);

        group.MapGet("/{id:guid}",
            async (
                Guid id,
                INotificationService service,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var result = await service.GetByIdAsync(
                    id,
                    cancellationToken);

                if (result is null ||
                    !CanAccessCustomer(context.User, result.CustomerId))
                {
                    return Results.NotFound();
                }

                return Results.Ok(result);
            })
            .WithName("GetNotification")
            .WithSummary("Get notification delivery status.")
            .Produces<NotificationResponse>()
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound);

        group.MapGet("/customer/{customerId:guid}",
            async (
                Guid customerId,
                INotificationService service,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (!CanAccessCustomer(context.User, customerId))
                {
                    return Results.Forbid();
                }

                return Results.Ok(await service.GetByCustomerAsync(
                    customerId,
                    cancellationToken));
            })
            .WithName("GetCustomerNotifications")
            .WithSummary("List notifications for a customer.")
            .Produces<IReadOnlyList<NotificationResponse>>()
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);

        return endpoints;
    }

    private static bool CanAccessCustomer(
        ClaimsPrincipal principal,
        Guid customerId)
    {
        if (IsStaff(principal))
        {
            return true;
        }

        return principal.IsInRole("Customer") &&
               TryGetCustomerId(principal, out var userId) &&
               userId == customerId;
    }

    private static bool IsStaff(ClaimsPrincipal principal) =>
        principal.IsInRole("Admin") ||
        principal.IsInRole("Support") ||
        principal.IsInRole("SupportEmployee");

    private static Guid GetCustomerId(ClaimsPrincipal principal)
    {
        TryGetCustomerId(principal, out var customerId);
        return customerId;
    }

    private static bool TryGetCustomerId(
        ClaimsPrincipal principal,
        out Guid customerId)
    {
        var id = principal.FindFirstValue(ClaimTypes.NameIdentifier) ??
                 principal.FindFirstValue("sub");
        return Guid.TryParse(id, out customerId);
    }
}
