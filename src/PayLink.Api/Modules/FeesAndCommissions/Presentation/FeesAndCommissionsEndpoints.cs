using System.Security.Claims;
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using PayLink.Api.Modules.AccountsAndWallet.Application.Interfaces;
using PayLink.Api.Modules.FeesAndCommissions.Application.DTOs;
using PayLink.Api.Modules.FeesAndCommissions.Application.Interfaces;
using PayLink.Api.Modules.FeesAndCommissions.Domain;

namespace PayLink.Api.Modules.FeesAndCommissions.Presentation;

/// <summary>Maps the Fees and Commissions HTTP endpoints.</summary>
public static class FeesAndCommissionsEndpoints
{
    /// <summary>Maps the Fees and Commissions routes onto an application.</summary>
    public static WebApplication MapFeesAndCommissionsEndpoints(this WebApplication app)
    {
        app.MapPost("/api/fees/quotes",
                async Task<IResult> (
                    FeeQuoteApiRequest request,
                    IFeesAndCommissionsService service,
                    HttpContext context,
                    ILoggerFactory loggerFactory,
                    CancellationToken cancellationToken) =>
                {
                    if (request is null)
                    {
                        return FeesAndCommissionsApiErrors.BadRequest(context, "A request body is required.");
                    }

                    if (!TryGetActorId(context.User, out _))
                    {
                        return FeesAndCommissionsApiErrors.Unauthorized(context);
                    }

                    return await FeesAndCommissionsApiErrors.ExecuteAsync(
                        async () =>
                        {
                            var result = await service.CalculateFeeQuoteAsync(
                                new FeeCalculationRequest(request.ServiceId, request.PaymentAmount),
                                cancellationToken);
                            return new FeeQuoteApiResponse(
                                result.ServiceId,
                                result.PaymentAmount,
                                result.Fee,
                                result.Currency,
                                result.FeeRuleId,
                                result.PromotionId,
                                new DateTimeOffset(DateTime.SpecifyKind(result.QuotedAtUtc, DateTimeKind.Utc)));
                        },
                        TypedResults.Ok,
                        context,
                        loggerFactory.CreateLogger(nameof(FeesAndCommissionsEndpoints)),
                        cancellationToken);
                })
            .RequireAuthorization()
            .ValidateRequest<FeeQuoteApiRequest>()
            .WithName("CalculateFeeQuote")
            .WithSummary("Calculate a fee quote")
            .WithDescription("Returns a read-only fee quote using the active persisted rule and promotion.")
            .Produces<FeeQuoteApiResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        app.MapGet("/api/admin/fees/rules",
                async Task<IResult> (
                    IFeesAndCommissionsService service,
                    HttpContext context,
                    ILoggerFactory loggerFactory,
                    CancellationToken cancellationToken) =>
                {
                    if (!TryGetActorId(context.User, out var actorId))
                    {
                        return FeesAndCommissionsApiErrors.Unauthorized(context);
                    }

                    return await FeesAndCommissionsApiErrors.ExecuteAsync(
                        async () => (await service.GetFeeRulesAsync(actorId, cancellationToken))
                            .Select(ToResponse)
                            .ToArray(),
                        TypedResults.Ok,
                        context,
                        loggerFactory.CreateLogger(nameof(FeesAndCommissionsEndpoints)),
                        cancellationToken);
                })
            .RequireAuthorization(policy => policy.RequireRole("Admin"))
            .WithName("GetFeeRules")
            .WithSummary("List configured fee rules")
            .WithDescription("Returns persisted fee rules in service and rule identifier order.")
            .Produces<FeeRuleApiResponse[]>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        app.MapGet("/api/admin/fees/rules/{feeRuleId:guid}",
                async Task<IResult> (
                    Guid feeRuleId,
                    IFeesAndCommissionsService service,
                    HttpContext context,
                    ILoggerFactory loggerFactory,
                    CancellationToken cancellationToken) =>
                {
                    if (!TryGetActorId(context.User, out var actorId))
                    {
                        return FeesAndCommissionsApiErrors.Unauthorized(context);
                    }

                    return await FeesAndCommissionsApiErrors.ExecuteAsync(
                        async () => await service.GetFeeRuleAsync(feeRuleId, actorId, cancellationToken),
                        result => result is null
                            ? FeesAndCommissionsApiErrors.NotFound(context)
                            : TypedResults.Ok(ToResponse(result)),
                        context,
                        loggerFactory.CreateLogger(nameof(FeesAndCommissionsEndpoints)),
                        cancellationToken);
                })
            .RequireAuthorization(policy => policy.RequireRole("Admin"))
            .WithName("GetFeeRule")
            .WithSummary("Get a fee rule")
            .WithDescription("Returns one persisted fee rule by identifier.")
            .Produces<FeeRuleApiResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        app.MapPost("/api/admin/fees/rules",
                async Task<IResult> (
                    CreateFeeRuleApiRequest request,
                    IFeesAndCommissionsService service,
                    IAccountsAndWalletActorContext actorContext,
                    HttpContext context,
                    ILoggerFactory loggerFactory,
                    CancellationToken cancellationToken) =>
                {
                    if (request is null)
                    {
                        return FeesAndCommissionsApiErrors.BadRequest(context, "A request body is required.");
                    }

                    if (!TryGetActorId(context.User, out var actorId))
                    {
                        return FeesAndCommissionsApiErrors.Unauthorized(context);
                    }

                    if (!TryParseRuleType(request.Type, out var type))
                    {
                        return FeesAndCommissionsApiErrors.BadRequest(context,
                            "Type must be Fixed, Percentage, or Tiered.");
                    }

                    if (!actorContext.IsAuthenticated ||
                        actorContext.UserId != actorId ||
                        !string.Equals(actorContext.Role, context.User.FindFirstValue(ClaimTypes.Role)
                            ?? context.User.FindFirstValue("role"), StringComparison.OrdinalIgnoreCase))
                    {
                        return FeesAndCommissionsApiErrors.Forbidden(context);
                    }

                    return await FeesAndCommissionsApiErrors.ExecuteAsync(
                        async () =>
                        {
                            var result = await service.CreateFeeRuleAsync(
                                new CreateFeeRuleRequest(
                                    request.ServiceId,
                                    actorId,
                                    type,
                                    request.Value,
                                    request.MinimumFee,
                                    request.Tiers,
                                    request.Reason),
                                cancellationToken);
                            return TypedResults.Created(
                                $"/api/admin/fees/rules/{result.FeeRuleId}",
                                ToResponse(result));
                        },
                        result => result,
                        context,
                        loggerFactory.CreateLogger(nameof(FeesAndCommissionsEndpoints)),
                        cancellationToken);
                })
            .RequireAuthorization(policy => policy.RequireRole("Admin"))
            .ValidateRequest<CreateFeeRuleApiRequest>()
            .WithName("CreateFeeRule")
            .WithSummary("Create a fee rule")
            .WithDescription("Creates the sole fee rule for an active service and records the configuration audit atomically.")
            .Produces<FeeRuleApiResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        app.MapPut("/api/admin/fees/rules/{feeRuleId:guid}",
                async Task<IResult> (
                    Guid feeRuleId,
                    UpdateFeeRuleApiRequest request,
                    IFeesAndCommissionsService service,
                    IAccountsAndWalletActorContext actorContext,
                    HttpContext context,
                    ILoggerFactory loggerFactory,
                    CancellationToken cancellationToken) =>
                {
                    if (request is null)
                    {
                        return FeesAndCommissionsApiErrors.BadRequest(context, "A request body is required.");
                    }

                    if (!TryGetActorId(context.User, out var actorId))
                    {
                        return FeesAndCommissionsApiErrors.Unauthorized(context);
                    }

                    if (!TryParseRuleType(request.Type, out var type))
                    {
                        return FeesAndCommissionsApiErrors.BadRequest(context,
                            "Type must be Fixed, Percentage, or Tiered.");
                    }

                    if (!actorContext.IsAuthenticated ||
                        actorContext.UserId != actorId ||
                        !string.Equals(actorContext.Role, context.User.FindFirstValue(ClaimTypes.Role)
                            ?? context.User.FindFirstValue("role"), StringComparison.OrdinalIgnoreCase))
                    {
                        return FeesAndCommissionsApiErrors.Forbidden(context);
                    }

                    return await FeesAndCommissionsApiErrors.ExecuteAsync(
                        async () =>
                        {
                            var result = await service.UpdateFeeRuleAsync(
                                new UpdateFeeRuleRequest(
                                    feeRuleId,
                                    actorId,
                                    type,
                                    request.Value,
                                    request.MinimumFee,
                                    request.Tiers,
                                    request.Reason),
                                cancellationToken);
                            return new FeeRuleApiResponse(
                                result.FeeRuleId,
                                result.ServiceId,
                                result.Type.ToString(),
                                result.Value,
                                result.MinimumFee,
                                result.Tiers);
                        },
                        TypedResults.Ok,
                        context,
                        loggerFactory.CreateLogger(nameof(FeesAndCommissionsEndpoints)),
                        cancellationToken);
                })
            .RequireAuthorization(policy => policy.RequireRole("Admin"))
            .ValidateRequest<UpdateFeeRuleApiRequest>()
            .WithName("UpdateFeeRule")
            .WithSummary("Update an existing fee rule")
            .WithDescription("Administrator identity is derived from authenticated claims and verified by the service against the persisted user; the rule ID comes from the route.")
            .Produces<FeeRuleApiResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        app.MapGet("/api/admin/fees/promotions",
                async Task<IResult> (
                    Guid? billerId,
                    IFeesAndCommissionsService service,
                    HttpContext context,
                    ILoggerFactory loggerFactory,
                    CancellationToken cancellationToken) =>
                {
                    if (!TryGetActorId(context.User, out var actorId))
                    {
                        return FeesAndCommissionsApiErrors.Unauthorized(context);
                    }

                    return await FeesAndCommissionsApiErrors.ExecuteAsync(
                        async () => (await service.GetPromotionsAsync(
                                actorId,
                                billerId,
                                cancellationToken))
                            .Select(ToResponse)
                            .ToArray(),
                        TypedResults.Ok,
                        context,
                        loggerFactory.CreateLogger(nameof(FeesAndCommissionsEndpoints)),
                        cancellationToken);
                })
            .RequireAuthorization(policy => policy.RequireRole("Admin"))
            .WithName("GetPromotions")
            .WithSummary("List configured promotion periods")
            .WithDescription("Lists persisted promotion periods, optionally filtered by an existing biller.")
            .Produces<PromotionApiResponse[]>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        app.MapGet("/api/admin/fees/promotions/{promotionId:guid}",
                async Task<IResult> (
                    Guid promotionId,
                    IFeesAndCommissionsService service,
                    HttpContext context,
                    ILoggerFactory loggerFactory,
                    CancellationToken cancellationToken) =>
                {
                    if (!TryGetActorId(context.User, out var actorId))
                    {
                        return FeesAndCommissionsApiErrors.Unauthorized(context);
                    }

                    return await FeesAndCommissionsApiErrors.ExecuteAsync(
                        () => service.GetPromotionAsync(promotionId, actorId, cancellationToken),
                        result => result is null
                            ? FeesAndCommissionsApiErrors.NotFound(context)
                            : TypedResults.Ok(ToResponse(result)),
                        context,
                        loggerFactory.CreateLogger(nameof(FeesAndCommissionsEndpoints)),
                        cancellationToken);
                })
            .RequireAuthorization(policy => policy.RequireRole("Admin"))
            .WithName("GetPromotion")
            .WithSummary("Get a promotion period")
            .WithDescription("Returns a persisted promotion after administrator authorization.")
            .Produces<PromotionApiResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        app.MapPost("/api/admin/fees/promotions",
                async Task<IResult> (
                    CreatePromotionApiRequest request,
                    IFeesAndCommissionsService service,
                    HttpContext context,
                    ILoggerFactory loggerFactory,
                    CancellationToken cancellationToken) =>
                {
                    if (request is null)
                    {
                        return FeesAndCommissionsApiErrors.BadRequest(context, "A request body is required.");
                    }

                    if (!TryGetActorId(context.User, out var actorId))
                    {
                        return FeesAndCommissionsApiErrors.Unauthorized(context);
                    }

                    return await FeesAndCommissionsApiErrors.ExecuteAsync(
                        async () =>
                        {
                            var result = await service.CreatePromotionAsync(
                                new CreatePromotionRequest(
                                    request.BillerId,
                                    actorId,
                                    request.StartDate,
                                    request.EndDate,
                                    request.Reason),
                                cancellationToken);
                            var response = ToResponse(result);
                            return TypedResults.Created(
                                $"/api/admin/fees/promotions/{result.PromotionId}",
                                response);
                        },
                        result => result,
                        context,
                        loggerFactory.CreateLogger(nameof(FeesAndCommissionsEndpoints)),
                        cancellationToken);
                })
            .RequireAuthorization(policy => policy.RequireRole("Admin"))
            .ValidateRequest<CreatePromotionApiRequest>()
            .WithName("CreatePromotion")
            .WithSummary("Create a biller promotion period")
            .WithDescription("Creates an inclusive zero-fee period for an existing biller and records an audit reason.")
            .Produces<PromotionApiResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        app.MapPut("/api/admin/fees/promotions/{promotionId:guid}",
                async Task<IResult> (
                    Guid promotionId,
                    UpdatePromotionApiRequest request,
                    IFeesAndCommissionsService service,
                    HttpContext context,
                    ILoggerFactory loggerFactory,
                    CancellationToken cancellationToken) =>
                {
                    if (request is null)
                    {
                        return FeesAndCommissionsApiErrors.BadRequest(context, "A request body is required.");
                    }

                    if (!TryGetActorId(context.User, out var actorId))
                    {
                        return FeesAndCommissionsApiErrors.Unauthorized(context);
                    }

                    return await FeesAndCommissionsApiErrors.ExecuteAsync(
                        async () => ToResponse(await service.UpdatePromotionAsync(
                            new UpdatePromotionRequest(
                                promotionId,
                                actorId,
                                request.StartDate,
                                request.EndDate,
                                request.Reason),
                            cancellationToken)),
                        TypedResults.Ok,
                        context,
                        loggerFactory.CreateLogger(nameof(FeesAndCommissionsEndpoints)),
                        cancellationToken);
                })
            .RequireAuthorization(policy => policy.RequireRole("Admin"))
            .ValidateRequest<UpdatePromotionApiRequest>()
            .WithName("UpdatePromotion")
            .WithSummary("Update a promotion period")
            .WithDescription("Changes inclusive promotion dates and records an audit reason.")
            .Produces<PromotionApiResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        return app;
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

    private static bool TryParseRuleType(string value, out FeeRuleType type)
    {
        type = default;
        if (!Enum.GetNames<FeeRuleType>().Contains(value, StringComparer.OrdinalIgnoreCase) ||
            !Enum.TryParse(value, true, out type) ||
            !Enum.IsDefined(type) ||
            type == FeeRuleType.Promotional)
        {
            type = default;
            return false;
        }

        return true;
    }

    private static PromotionApiResponse ToResponse(PromotionDto promotion) =>
        new(promotion.PromotionId, promotion.BillerId, promotion.StartDate, promotion.EndDate);

    private static FeeRuleApiResponse ToResponse(FeeRuleDto rule) =>
        new(rule.FeeRuleId, rule.ServiceId, rule.Type.ToString(), rule.Value, rule.MinimumFee, rule.Tiers);

    private static RouteHandlerBuilder ValidateRequest<TRequest>(this RouteHandlerBuilder builder)
        where TRequest : class =>
        builder.AddEndpointFilter(async (context, next) =>
        {
            var request = context.Arguments.OfType<TRequest>().FirstOrDefault();
            if (request is null)
            {
                return FeesAndCommissionsApiErrors.BadRequest(
                    context.HttpContext,
                    "A request body is required.");
            }

            var validationResults = new List<ValidationResult>();
            if (!Validator.TryValidateObject(
                    request,
                    new ValidationContext(request),
                    validationResults,
                    validateAllProperties: true))
            {
                var errors = validationResults
                    .SelectMany(result => result.MemberNames.DefaultIfEmpty(string.Empty)
                        .Select(member => new
                        {
                            Member = member,
                            Message = result.ErrorMessage ?? "The request is invalid."
                        }))
                    .GroupBy(error => error.Member)
                    .ToDictionary(
                        group => group.Key,
                        group => group.Select(error => error.Message).Distinct().ToArray());
                return TypedResults.ValidationProblem(errors);
            }

            return await next(context);
        });
}

internal static class FeesAndCommissionsApiErrors
{
    private static readonly HashSet<string> NotFoundMessages = new(StringComparer.Ordinal)
    {
        "The fee rule does not exist.",
        "No fee rule is configured for the biller service.",
        "The biller service or its biller does not exist.",
        "The biller does not exist.",
        "The promotion does not exist."
    };

    private static readonly HashSet<string> ConflictMessages = new(StringComparer.Ordinal)
    {
        "The biller service or its biller is inactive.",
        "The promotion period overlaps an existing promotion.",
        "A fee rule is already configured for this service.",
        "The service has multiple fee rules; resolve the configuration before provisioning.",
        "The service has multiple fee rules; resolve the configuration before updating it."
    };

    public static async Task<IResult> ExecuteAsync<T>(
        Func<Task<T>> execute,
        Func<T, IResult> onSuccess,
        HttpContext context,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        try
        {
            return onSuccess(await execute());
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (ArgumentException)
        {
            return Problem(context, StatusCodes.Status400BadRequest, "Invalid request",
                "The request contains invalid values.");
        }
        catch (UnauthorizedAccessException)
        {
            return Forbidden(context);
        }
        catch (InvalidOperationException exception) when (NotFoundMessages.Contains(exception.Message))
        {
            return NotFound(context);
        }
        catch (InvalidOperationException exception) when (ConflictMessages.Contains(exception.Message))
        {
            return Problem(context, StatusCodes.Status409Conflict, "Operation conflict",
                "The operation conflicts with the current fee configuration.");
        }
        catch (Exception exception)
        {
            logger.LogError(
                "Unhandled error while processing a Fees and Commissions API request ({ExceptionType}).",
                exception.GetType().Name);
            return Problem(context, StatusCodes.Status500InternalServerError, "Internal server error",
                "The request could not be completed.");
        }
    }

    public static IResult Unauthorized(HttpContext context) =>
        Problem(context, StatusCodes.Status401Unauthorized, "Unauthorized",
            "A valid authenticated user identifier is required.");

    public static IResult Forbidden(HttpContext context) =>
        Problem(context, StatusCodes.Status403Forbidden, "Forbidden",
            "The authenticated actor is not authorized for this operation.");

    public static IResult BadRequest(HttpContext context, string detail) =>
        Problem(context, StatusCodes.Status400BadRequest, "Invalid request", detail);

    public static IResult NotFound(HttpContext context) =>
        Problem(context, StatusCodes.Status404NotFound, "Not found",
            "The requested fee resource was not found.");

    private static IResult Problem(HttpContext context, int statusCode, string title, string detail) =>
        TypedResults.Problem(new ProblemDetails
        {
            Status = statusCode,
            Title = title,
            Detail = detail,
            Instance = context.Request.Path
        });
}
