using System.Security.Claims;
using System.ComponentModel.DataAnnotations;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using PayLink.Api.Modules.AccountsAndWallet.Application.DTOs;
using PayLink.Api.Modules.AccountsAndWallet.Application.Interfaces;
using PayLink.Api.Modules.AccountsAndWallet.Domain;

namespace PayLink.Api.Modules.AccountsAndWallet.Presentation;

/// <summary>Maps the Accounts and Wallet HTTP endpoints.</summary>
public static class AccountsAndWalletEndpoints
{
    private const string CustomerRole = "Customer";
    private const string AgentRole = "Agent";
    /// <summary>Maps the Accounts and Wallet routes onto an application.</summary>
    public static WebApplication MapAccountsAndWalletEndpoints(this WebApplication app)
    {
        app.MapGet("/api/accounts/admin/payment-limits",
                async Task<IResult> (
                    IAccountsAndWalletService service,
                    HttpContext context,
                    ILoggerFactory loggerFactory,
                    CancellationToken cancellationToken) =>
                {
                    if (!TryGetActorId(context.User, out var actorId))
                    {
                        return AccountsAndWalletApiErrors.Unauthorized(context);
                    }

                    return await AccountsAndWalletApiErrors.ExecuteAsync(
                        async () => (await service.GetPaymentLimitRulesAsync(actorId, cancellationToken))
                            .Select(ToResponse)
                            .ToArray(),
                        TypedResults.Ok,
                        context,
                        loggerFactory.CreateLogger(nameof(AccountsAndWalletEndpoints)),
                        cancellationToken);
                })
            .RequireAuthorization(policy => policy.RequireRole("Admin"))
            .WithName("GetPaymentLimitRules")
            .WithSummary("Get persisted payment limits")
            .WithDescription("Returns the Basic and Verified limits after persisted administrator authorization.")
            .Produces<PaymentLimitRuleApiResponse[]>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        app.MapPut("/api/accounts/admin/payment-limits/{verificationLevel}",
                async Task<IResult> (
                    string verificationLevel,
                    UpdatePaymentLimitRuleApiRequest request,
                    IAccountsAndWalletService service,
                    HttpContext context,
                    ILoggerFactory loggerFactory,
                    CancellationToken cancellationToken) =>
                {
                    if (request is null)
                    {
                        return AccountsAndWalletApiErrors.BadRequest(context, "A request body is required.");
                    }

                    if (!TryGetActorId(context.User, out var actorId))
                    {
                        return AccountsAndWalletApiErrors.Unauthorized(context);
                    }

                    if (!Enum.TryParse<VerificationLevel>(verificationLevel, true, out var level) ||
                        !Enum.IsDefined(level))
                    {
                        return AccountsAndWalletApiErrors.BadRequest(
                            context,
                            "Verification level must be Basic or Verified.");
                    }

                    return await AccountsAndWalletApiErrors.ExecuteAsync(
                        async () => ToResponse(await service.UpdatePaymentLimitRuleAsync(
                            new UpdatePaymentLimitRuleRequest(
                                level,
                                actorId,
                                request.MinPayment,
                                request.MaxPayment,
                                request.DailyLimit,
                                request.Reason),
                            cancellationToken)),
                        TypedResults.Ok,
                        context,
                        loggerFactory.CreateLogger(nameof(AccountsAndWalletEndpoints)),
                        cancellationToken);
                })
            .RequireAuthorization(policy => policy.RequireRole("Admin"))
            .ValidateRequest<UpdatePaymentLimitRuleApiRequest>()
            .WithName("UpdatePaymentLimitRule")
            .WithSummary("Update payment limits")
            .WithDescription("Updates persisted limits for one verification level and records an audit reason.")
            .Produces<PaymentLimitRuleApiResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        app.MapPost("/api/accounts/customers",
                async Task<IResult> (
                    RegisterCustomerApiRequest request,
                    IAccountsAndWalletService service,
                    HttpContext context,
                    ILoggerFactory loggerFactory,
                    CancellationToken cancellationToken) =>
                {
                    if (request is null)
                    {
                        return AccountsAndWalletApiErrors.BadRequest(context, "A request body is required.");
                    }

                    return await AccountsAndWalletApiErrors.ExecuteAsync(
                        () => service.RegisterCustomerAsync(
                            new RegisterCustomerRequest(
                                request.Name,
                                request.Password,
                                request.Currency,
                                request.RegistrationOperationId,
                                request.MobileNumber,
                                request.EmailAddress),
                            cancellationToken),
                        result => TypedResults.Created(
                            $"/api/accounts/customers/{result.CustomerId}",
                            ToResponse(result)),
                        context,
                        loggerFactory.CreateLogger(nameof(AccountsAndWalletEndpoints)),
                        cancellationToken);
                })
            .AllowAnonymous()
            .ValidateRequest<RegisterCustomerApiRequest>()
            .WithName("RegisterCustomer")
            .WithSummary("Register a customer and create a wallet")
            .WithDescription("Creates a Basic customer, account, and wallet. The password is never returned.")
            .Produces<CustomerRegistrationApiResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        app.MapGet("/api/accounts/customers/{customerId:guid}",
                async Task<IResult> (
                    Guid customerId,
                    IAccountsAndWalletService service,
                    HttpContext context,
                    ILoggerFactory loggerFactory,
                    CancellationToken cancellationToken) =>
                {
                    if (!TryGetActorId(context.User, out _))
                    {
                        return AccountsAndWalletApiErrors.Unauthorized(context);
                    }

                    return await AccountsAndWalletApiErrors.ExecuteAsync(
                        async () =>
                        {
                            var result = await service.GetCustomerAsync(customerId, cancellationToken);
                            return result is null
                                ? null
                                : ToResponse(result);
                        },
                        result => result is null
                            ? AccountsAndWalletApiErrors.NotFound(context)
                            : TypedResults.Ok(result),
                        context,
                        loggerFactory.CreateLogger(nameof(AccountsAndWalletEndpoints)),
                        cancellationToken);
                })
            .RequireAuthorization()
            .WithName("GetCustomer")
            .WithSummary("Get customer account information")
            .WithDescription("Returns information for the authenticated customer or an authorized support actor.")
            .Produces<CustomerInformationApiResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        app.MapPut("/api/accounts/customers/{customerId:guid}/mobile-number",
                async Task<IResult> (
                    Guid customerId,
                    UpdateCustomerMobileNumberApiRequest request,
                    IAccountsAndWalletService service,
                    HttpContext context,
                    ILoggerFactory loggerFactory,
                    CancellationToken cancellationToken) =>
                {
                    if (request is null)
                    {
                        return AccountsAndWalletApiErrors.BadRequest(context, "A request body is required.");
                    }

                    return await AccountsAndWalletApiErrors.ExecuteAsync(
                        async () =>
                        {
                            await service.UpdateCustomerMobileNumberAsync(
                                new UpdateCustomerMobileNumberRequest(customerId, request.MobileNumber),
                                cancellationToken);
                            return true;
                        },
                        _ => TypedResults.NoContent(),
                        context,
                        loggerFactory.CreateLogger(nameof(AccountsAndWalletEndpoints)),
                        cancellationToken);
                })
            .RequireAuthorization(policy => policy.RequireRole(CustomerRole))
            .ValidateRequest<UpdateCustomerMobileNumberApiRequest>()
            .WithName("UpdateCustomerMobileNumber")
            .WithSummary("Update the authenticated customer's mobile number")
            .WithDescription("Updates the customer's SMS destination. Customers can update only their own number.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        app.MapPut("/api/accounts/customers/{customerId:guid}/email-address",
                async Task<IResult> (
                    Guid customerId,
                    UpdateCustomerEmailAddressApiRequest request,
                    IAccountsAndWalletService service,
                    HttpContext context,
                    ILoggerFactory loggerFactory,
                    CancellationToken cancellationToken) =>
                {
                    if (request is null)
                    {
                        return AccountsAndWalletApiErrors.BadRequest(
                            context,
                            "A request body is required.");
                    }

                    return await AccountsAndWalletApiErrors.ExecuteAsync(
                        async () =>
                        {
                            await service.UpdateCustomerEmailAddressAsync(
                                new UpdateCustomerEmailAddressRequest(
                                    customerId,
                                    request.EmailAddress),
                                cancellationToken);
                            return true;
                        },
                        _ => TypedResults.NoContent(),
                        context,
                        loggerFactory.CreateLogger(nameof(AccountsAndWalletEndpoints)),
                        cancellationToken);
                })
            .RequireAuthorization(policy =>
                policy.RequireRole(CustomerRole))
            .ValidateRequest<UpdateCustomerEmailAddressApiRequest>()
            .WithName("UpdateCustomerEmailAddress")
            .WithSummary("Update or clear the authenticated customer's email address")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        app.MapGet("/api/accounts/customers/{customerId:guid}/wallet",
                async Task<IResult> (
                    Guid customerId,
                    IAccountsAndWalletService service,
                    HttpContext context,
                    ILoggerFactory loggerFactory,
                    CancellationToken cancellationToken) =>
                {
                    if (!TryGetActorId(context.User, out _))
                    {
                        return AccountsAndWalletApiErrors.Unauthorized(context);
                    }

                    return await AccountsAndWalletApiErrors.ExecuteAsync(
                        async () => ToResponse(await service.GetWalletBalanceAsync(customerId, cancellationToken)),
                        TypedResults.Ok,
                        context,
                        loggerFactory.CreateLogger(nameof(AccountsAndWalletEndpoints)),
                        cancellationToken);
                })
            .RequireAuthorization()
            .WithName("GetWalletBalance")
            .WithSummary("Get a customer's wallet balance")
            .WithDescription("Returns available and held balances calculated from the wallet ledger.")
            .Produces<WalletBalanceApiResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        app.MapGet("/api/accounts/customers/{customerId:guid}/wallet/transactions",
                async Task<IResult> (
                    Guid customerId,
                    IAccountsAndWalletService service,
                    HttpContext context,
                    ILoggerFactory loggerFactory,
                    CancellationToken cancellationToken) =>
                {
                    if (!TryGetActorId(context.User, out _))
                    {
                        return AccountsAndWalletApiErrors.Unauthorized(context);
                    }

                    return await AccountsAndWalletApiErrors.ExecuteAsync(
                        async () =>
                        {
                            var transactions = await service.GetTransactionHistoryAsync(
                                customerId,
                                cancellationToken);
                            return transactions.Select(ToResponse).ToArray();
                        },
                        TypedResults.Ok,
                        context,
                        loggerFactory.CreateLogger(nameof(AccountsAndWalletEndpoints)),
                        cancellationToken);
                })
            .RequireAuthorization()
            .WithName("GetWalletTransactionHistory")
            .WithSummary("Get wallet transaction history")
            .WithDescription("Returns the ledger movements for the customer's wallet.")
            .Produces<IReadOnlyList<WalletTransactionApiResponse>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        app.MapPut("/api/accounts/customers/{customerId:guid}/verification",
                async Task<IResult> (
                    Guid customerId,
                    ReasonApiRequest request,
                    IAccountsAndWalletService service,
                    HttpContext context,
                    ILoggerFactory loggerFactory,
                    CancellationToken cancellationToken) =>
                {
                    if (request is null)
                    {
                        return AccountsAndWalletApiErrors.BadRequest(context, "A request body is required.");
                    }

                    if (!TryGetActorId(context.User, out var actorId))
                    {
                        return AccountsAndWalletApiErrors.Unauthorized(context);
                    }

                    return await AccountsAndWalletApiErrors.ExecuteAsync(
                        async () => ToResponse(await service.UpgradeVerificationAsync(
                            new UpgradeVerificationRequest(customerId, actorId, request.Reason),
                            cancellationToken)),
                        TypedResults.Ok,
                        context,
                        loggerFactory.CreateLogger(nameof(AccountsAndWalletEndpoints)),
                        cancellationToken);
                })
            .RequireAuthorization(policy => policy.RequireRole("Admin", "Support", "SupportEmployee"))
            .ValidateRequest<ReasonApiRequest>()
            .WithName("UpgradeCustomerVerification")
            .WithSummary("Upgrade a customer to verified")
            .WithDescription("Requires a privileged actor; the actor identifier is taken from authenticated claims.")
            .Produces<CustomerInformationApiResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        app.MapPost("/api/accounts/customers/{customerId:guid}/block",
                async Task<IResult> (
                    Guid customerId,
                    BlockAccountApiRequest request,
                    IAccountsAndWalletService service,
                    HttpContext context,
                    ILoggerFactory loggerFactory,
                    CancellationToken cancellationToken) =>
                {
                    if (request is null)
                    {
                        return AccountsAndWalletApiErrors.BadRequest(context, "A request body is required.");
                    }

                    if (!TryGetActorId(context.User, out var actorId))
                    {
                        return AccountsAndWalletApiErrors.Unauthorized(context);
                    }

                    return await AccountsAndWalletApiErrors.ExecuteAsync(
                        async () => ToResponse(await service.BlockAccountAsync(
                            new AccountBlockRequest(
                                customerId,
                                actorId,
                                request.Reason,
                                request.ExpiresAt?.UtcDateTime),
                            cancellationToken)),
                        TypedResults.Ok,
                        context,
                        loggerFactory.CreateLogger(nameof(AccountsAndWalletEndpoints)),
                        cancellationToken);
                })
            .RequireAuthorization(policy => policy.RequireRole("Admin", "Support", "SupportEmployee"))
            .ValidateRequest<BlockAccountApiRequest>()
            .WithName("BlockCustomerAccount")
            .WithSummary("Block a customer account")
            .WithDescription("Blocks an account with an audit reason and optional expiry.")
            .Produces<AccountStatusApiResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        app.MapPost("/api/accounts/customers/{customerId:guid}/unblock",
                async Task<IResult> (
                    Guid customerId,
                    ReasonApiRequest request,
                    IAccountsAndWalletService service,
                    HttpContext context,
                    ILoggerFactory loggerFactory,
                    CancellationToken cancellationToken) =>
                {
                    if (request is null)
                    {
                        return AccountsAndWalletApiErrors.BadRequest(context, "A request body is required.");
                    }

                    if (!TryGetActorId(context.User, out var actorId))
                    {
                        return AccountsAndWalletApiErrors.Unauthorized(context);
                    }

                    return await AccountsAndWalletApiErrors.ExecuteAsync(
                        async () => ToResponse(await service.UnblockAccountAsync(
                            new AccountBlockRequest(customerId, actorId, request.Reason),
                            cancellationToken)),
                        TypedResults.Ok,
                        context,
                        loggerFactory.CreateLogger(nameof(AccountsAndWalletEndpoints)),
                        cancellationToken);
                })
            .RequireAuthorization(policy => policy.RequireRole("Admin", "Support", "SupportEmployee"))
            .ValidateRequest<ReasonApiRequest>()
            .WithName("UnblockCustomerAccount")
            .WithSummary("Unblock a customer account")
            .WithDescription("Reactivates a blocked account and records the administrative reason.")
            .Produces<AccountStatusApiResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        app.MapPost("/api/accounts/customers/{customerId:guid}/refund-requests",
                async Task<IResult> (
                    Guid customerId,
                    RefundRequestApiRequest request,
                    IAccountsAndWalletService service,
                    HttpContext context,
                    ILoggerFactory loggerFactory,
                    CancellationToken cancellationToken) =>
                {
                    if (request is null)
                    {
                        return AccountsAndWalletApiErrors.BadRequest(context, "A request body is required.");
                    }

                    if (!TryGetActorId(context.User, out var actorId))
                    {
                        return AccountsAndWalletApiErrors.Unauthorized(context);
                    }

                    return await AccountsAndWalletApiErrors.ExecuteAsync(
                        async () => ToResponse(await service.RequestRefundAsync(
                            new RefundRequestCommand(customerId, request.PaymentId, actorId, request.Reason),
                            cancellationToken)),
                        result => TypedResults.Accepted((string?)null, result),
                        context,
                        loggerFactory.CreateLogger(nameof(AccountsAndWalletEndpoints)),
                        cancellationToken);
                })
            .RequireAuthorization(policy => policy.RequireRole(CustomerRole))
            .ValidateRequest<RefundRequestApiRequest>()
            .WithName("RequestRefund")
            .WithSummary("Request a refund for a completed payment")
            .WithDescription("Creates a pending refund request for the authenticated customer's completed payment.")
            .Produces<RefundApiResponse>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        app.MapPost("/api/accounts/admin/refund-requests/{refundRequestId:guid}/approval",
                async Task<IResult> (
                    Guid refundRequestId,
                    ApproveRefundApiRequest request,
                    IAccountsAndWalletService service,
                    HttpContext context,
                    ILoggerFactory loggerFactory,
                    CancellationToken cancellationToken) =>
                {
                    if (request is null)
                    {
                        return AccountsAndWalletApiErrors.BadRequest(context, "A request body is required.");
                    }

                    if (!TryGetActorId(context.User, out var actorId))
                    {
                        return AccountsAndWalletApiErrors.Unauthorized(context);
                    }

                    return await AccountsAndWalletApiErrors.ExecuteAsync(
                        async () => ToResponse(await service.ApproveRefundAsync(
                            new ApproveRefundCommand(refundRequestId, actorId, request.Reason),
                            cancellationToken)),
                        TypedResults.Ok,
                        context,
                        loggerFactory.CreateLogger(nameof(AccountsAndWalletEndpoints)),
                        cancellationToken);
                })
            .RequireAuthorization(policy => policy.RequireRole("Admin", "Support", "SupportEmployee"))
            .ValidateRequest<ApproveRefundApiRequest>()
            .WithName("ApproveRefund")
            .WithSummary("Approve a pending refund")
            .WithDescription("Approves a refund only for an eligible completed payment and credits its wallet.")
            .Produces<RefundApiResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        if (app.Environment.IsDevelopment() || app.Environment.IsEnvironment("Testing"))
        {
            app.MapPost("/api/accounts/customers/{customerId:guid}/simulated-card-top-ups",
                    async Task<IResult> (
                        Guid customerId,
                        SimulatedCardTopUpApiRequest request,
                        IAccountsAndWalletService service,
                        HttpContext context,
                        ILoggerFactory loggerFactory,
                        CancellationToken cancellationToken) =>
                    {
                        if (request is null)
                        {
                            return AccountsAndWalletApiErrors.BadRequest(context, "A request body is required.");
                        }

                        if (!TryGetActorId(context.User, out var actorId))
                        {
                            return AccountsAndWalletApiErrors.Unauthorized(context);
                        }

                        return await AccountsAndWalletApiErrors.ExecuteAsync(
                            async () =>
                            {
                                var result = await service.TopUpByCardAsync(
                                    new TopUpWalletRequest(
                                        customerId,
                                        actorId,
                                        request.Amount,
                                        request.Currency,
                                        request.Reason,
                                        request.OperationId),
                                    cancellationToken);
                                return new SimulatedCardTopUpApiResponse(
                                    ToResponse(result),
                                    true,
                                    "Simulation only; no real card charge or payment-provider request was made.");
                            },
                            TypedResults.Ok,
                            context,
                            loggerFactory.CreateLogger(nameof(AccountsAndWalletEndpoints)),
                            cancellationToken);
                    })
                .RequireAuthorization(policy => policy.RequireRole(CustomerRole))
                .ValidateRequest<SimulatedCardTopUpApiRequest>()
                .WithName("SimulatedCardTopUp")
                .WithSummary("Simulate a card top-up")
                .WithDescription("Non-production simulation only. This endpoint is not mapped in Production and never contacts a card provider.")
                .Produces<SimulatedCardTopUpApiResponse>(StatusCodes.Status200OK)
                .ProducesProblem(StatusCodes.Status400BadRequest)
                .ProducesProblem(StatusCodes.Status401Unauthorized)
                .ProducesProblem(StatusCodes.Status403Forbidden)
                .ProducesProblem(StatusCodes.Status404NotFound)
                .ProducesProblem(StatusCodes.Status409Conflict)
                .ProducesProblem(StatusCodes.Status500InternalServerError);
        }

        app.MapPost("/api/accounts/customers/{customerId:guid}/agent-cash-top-ups",
                async Task<IResult> (
                    Guid customerId,
                    AgentCashTopUpApiRequest request,
                    IAccountsAndWalletService service,
                    HttpContext context,
                    ILoggerFactory loggerFactory,
                    CancellationToken cancellationToken) =>
                {
                    if (request is null)
                    {
                        return AccountsAndWalletApiErrors.BadRequest(context, "A request body is required.");
                    }

                    if (!TryGetActorId(context.User, out var actorId))
                    {
                        return AccountsAndWalletApiErrors.Unauthorized(context);
                    }

                    return await AccountsAndWalletApiErrors.ExecuteAsync(
                        async () => ToResponse(await service.TopUpByAgentCashAsync(
                            new AgentCashTopUpRequest(
                                customerId,
                                actorId,
                                request.Amount,
                                request.Currency,
                                request.Reason,
                                request.OperationId),
                            cancellationToken)),
                        TypedResults.Ok,
                        context,
                        loggerFactory.CreateLogger(nameof(AccountsAndWalletEndpoints)),
                        cancellationToken);
                })
            .RequireAuthorization(policy => policy.RequireRole(AgentRole))
            .ValidateRequest<AgentCashTopUpApiRequest>()
            .WithName("AgentCashTopUp")
            .WithSummary("Record an agent cash top-up")
            .WithDescription("Requires an authenticated Agent; the actor identity comes from claims and is verified against the persisted Agent record.")
            .Produces<WalletTransactionApiResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        app.MapGet("/api/admin/customers",
                async Task<IResult> (
                    int? page,
                    int? pageSize,
                    string? search,
                    string? verificationLevel,
                    IAccountsAndWalletService service,
                    HttpContext context,
                    ILoggerFactory loggerFactory,
                    CancellationToken cancellationToken) =>
                {
                    if (!TryGetActorId(context.User, out var actorId))
                    {
                        return AccountsAndWalletApiErrors.Unauthorized(context);
                    }

                    return await AccountsAndWalletApiErrors.ExecuteAsync(
                        async () =>
                        {
                            var result = await service.GetCustomersAsync(
                                actorId,
                                page ?? 1,
                                pageSize ?? 50,
                                search,
                                verificationLevel,
                                cancellationToken);
                            return new CustomerListPageApiResponse(
                                result.Page,
                                result.PageSize,
                                result.TotalCount,
                                result.Items.Select(ToResponse).ToArray());
                        },
                        TypedResults.Ok,
                        context,
                        loggerFactory.CreateLogger(nameof(AccountsAndWalletEndpoints)),
                        cancellationToken);
                })
            .RequireAuthorization(policy => policy.RequireRole("Admin", "Support", "SupportEmployee"))
            .WithName("GetAdministrativeCustomers")
            .WithSummary("List customer profiles for authorized staff")
            .WithDescription("Paged customer list; supports name, email, mobile-number, and verification-level filters. Contact fields are exposed only to the customer and authorized staff.")
            .Produces<CustomerListPageApiResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        app.MapGet("/api/admin/audit-logs",
                async Task<IResult> (
                    int? page,
                    int? pageSize,
                    Guid? actorId,
                    string? action,
                    string? entityType,
                    Guid? entityId,
                    DateTimeOffset? fromUtc,
                    DateTimeOffset? toUtc,
                    IAccountsAndWalletService service,
                    HttpContext context,
                    ILoggerFactory loggerFactory,
                    CancellationToken cancellationToken) =>
                {
                    if (!TryGetActorId(context.User, out var userId))
                    {
                        return AccountsAndWalletApiErrors.Unauthorized(context);
                    }

                    return await AccountsAndWalletApiErrors.ExecuteAsync(
                        async () =>
                        {
                            var result = await service.GetAuditLogsAsync(
                                userId,
                                page ?? 1,
                                pageSize ?? 50,
                                actorId,
                                action,
                                entityType,
                                entityId,
                                fromUtc?.UtcDateTime,
                                toUtc?.UtcDateTime,
                                cancellationToken);
                            return new AuditLogPageApiResponse(
                                result.Page,
                                result.PageSize,
                                result.TotalCount,
                                result.Items.Select(item => new AuditLogApiResponse(
                                    item.Id,
                                    item.ActorUserId,
                                    item.ActorName,
                                    ToDateTimeOffset(item.At),
                                    item.Action,
                                    item.EntityType,
                                    item.EntityId,
                                    RedactAuditReason(item.Reason))).ToArray());
                        },
                        TypedResults.Ok,
                        context,
                        loggerFactory.CreateLogger(nameof(AccountsAndWalletEndpoints)),
                        cancellationToken);
                })
            .RequireAuthorization(policy => policy.RequireRole("Admin", "Support", "SupportEmployee"))
            .WithName("GetAdministrativeAuditLogs")
            .WithSummary("Search paginated audit records without exposing before/after payloads")
            .WithDescription("Returns actor, timestamp, action, reason, and affected entity. Sensitive old/new snapshots are intentionally omitted and reason text is redacted.")
            .Produces<AuditLogPageApiResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        app.MapGet("/api/accounts/customers/{customerId:guid}/refund-requests",
                async Task<IResult> (
                    Guid customerId,
                    int? page,
                    int? pageSize,
                    string? status,
                    IAccountsAndWalletService service,
                    HttpContext context,
                    ILoggerFactory loggerFactory,
                    CancellationToken cancellationToken) =>
                {
                    if (!TryGetActorId(context.User, out var actorId))
                    {
                        return AccountsAndWalletApiErrors.Unauthorized(context);
                    }

                    return await AccountsAndWalletApiErrors.ExecuteAsync(
                        async () => ToResponse(await service.GetCustomerRefundRequestsAsync(
                            customerId,
                            actorId,
                            page ?? 1,
                            pageSize ?? 50,
                            status,
                            cancellationToken)),
                        TypedResults.Ok,
                        context,
                        loggerFactory.CreateLogger(nameof(AccountsAndWalletEndpoints)),
                        cancellationToken);
                })
            .RequireAuthorization(policy => policy.RequireRole(CustomerRole))
            .WithName("GetCustomerRefundRequests")
            .WithSummary("List the authenticated customer's refund requests")
            .Produces<RefundRequestPageApiResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        app.MapGet("/api/accounts/admin/refund-requests",
                async Task<IResult> (
                    int? page,
                    int? pageSize,
                    string? status,
                    IAccountsAndWalletService service,
                    HttpContext context,
                    ILoggerFactory loggerFactory,
                    CancellationToken cancellationToken) =>
                {
                    if (!TryGetActorId(context.User, out var actorId))
                    {
                        return AccountsAndWalletApiErrors.Unauthorized(context);
                    }

                    return await AccountsAndWalletApiErrors.ExecuteAsync(
                        async () => ToResponse(await service.GetStaffRefundRequestsAsync(
                            actorId,
                            page ?? 1,
                            pageSize ?? 50,
                            status,
                            cancellationToken)),
                        TypedResults.Ok,
                        context,
                        loggerFactory.CreateLogger(nameof(AccountsAndWalletEndpoints)),
                        cancellationToken);
                })
            .RequireAuthorization(policy => policy.RequireRole("Admin", "Support", "SupportEmployee"))
            .WithName("GetStaffRefundRequests")
            .WithSummary("List refund requests for authorized staff")
            .Produces<RefundRequestPageApiResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        app.MapGet("/api/accounts/refund-requests/{refundRequestId:guid}",
                async Task<IResult> (
                    Guid refundRequestId,
                    IAccountsAndWalletService service,
                    HttpContext context,
                    ILoggerFactory loggerFactory,
                    CancellationToken cancellationToken) =>
                {
                    if (!TryGetActorId(context.User, out var actorId))
                    {
                        return AccountsAndWalletApiErrors.Unauthorized(context);
                    }

                    return await AccountsAndWalletApiErrors.ExecuteAsync(
                        () => service.GetRefundRequestAsync(refundRequestId, actorId, cancellationToken),
                        result => result is null
                            ? AccountsAndWalletApiErrors.NotFound(context)
                            : TypedResults.Ok(ToResponse(result)),
                        context,
                        loggerFactory.CreateLogger(nameof(AccountsAndWalletEndpoints)),
                        cancellationToken);
                })
            .RequireAuthorization(policy => policy.RequireRole(CustomerRole, "Admin", "Support", "SupportEmployee"))
            .WithName("GetRefundRequest")
            .WithSummary("Get a refund request visible to the authenticated actor")
            .Produces<RefundApiResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        app.MapPost("/api/accounts/admin/refund-requests/{refundRequestId:guid}/rejection",
                async Task<IResult> (
                    Guid refundRequestId,
                    ReasonApiRequest request,
                    IAccountsAndWalletService service,
                    HttpContext context,
                    ILoggerFactory loggerFactory,
                    CancellationToken cancellationToken) =>
                {
                    if (request is null)
                    {
                        return AccountsAndWalletApiErrors.BadRequest(context, "A rejection reason is required.");
                    }

                    if (!TryGetActorId(context.User, out var actorId))
                    {
                        return AccountsAndWalletApiErrors.Unauthorized(context);
                    }

                    return await AccountsAndWalletApiErrors.ExecuteAsync(
                        async () => ToResponse(await service.RejectRefundAsync(
                            new RejectRefundCommand(refundRequestId, actorId, request.Reason),
                            cancellationToken)),
                        TypedResults.Ok,
                        context,
                        loggerFactory.CreateLogger(nameof(AccountsAndWalletEndpoints)),
                        cancellationToken);
                })
            .RequireAuthorization(policy => policy.RequireRole("Admin", "Support", "SupportEmployee"))
            .ValidateRequest<ReasonApiRequest>()
            .WithName("RejectRefund")
            .WithSummary("Reject a pending refund request without moving money")
            .WithDescription("Requires a persisted authorized staff actor and a non-empty reason. The status change and audit record commit atomically; no ledger entry or wallet movement is created.")
            .Produces<RefundApiResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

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

    private static RouteHandlerBuilder ValidateRequest<TRequest>(this RouteHandlerBuilder builder)
        where TRequest : class =>
        builder.AddEndpointFilter(async (context, next) =>
        {
            var request = context.Arguments.OfType<TRequest>().FirstOrDefault();
            if (request is null)
            {
                return AccountsAndWalletApiErrors.BadRequest(context.HttpContext, "A request body is required.");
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

    private static CustomerRegistrationApiResponse ToResponse(CustomerRegistrationDto result) =>
        new(result.CustomerId, result.AccountId, result.WalletId, result.VerificationLevel.ToString());

    private static CustomerInformationApiResponse ToResponse(CustomerInformationDto result) =>
        new(
            result.CustomerId,
            result.Name,
            result.VerificationLevel.ToString(),
            result.IsBlocked,
            ToDateTimeOffset(result.RegisteredAt),
            result.MobileNumber,
            result.EmailAddress);

    private static AccountStatusApiResponse ToResponse(AccountStatusDto result) =>
        new(result.AccountId, result.CustomerId, result.IsBlocked);

    private static WalletBalanceApiResponse ToResponse(WalletBalanceDto result) =>
        new(result.WalletId, result.AvailableBalance, result.HeldBalance, result.Currency);

    private static WalletTransactionApiResponse ToResponse(WalletTransactionDto result) =>
        new(
            result.Id,
            result.WalletId,
            result.Type.ToString(),
            result.Amount,
            result.Currency,
            result.Reason,
            ToDateTimeOffset(result.CreatedAt),
            result.PaymentId,
            result.HoldId,
            result.OperationId);

    private static RefundApiResponse ToResponse(RefundRequestDto result) =>
        new(
            result.RefundRequestId,
            result.PaymentId,
            result.Amount,
            result.Status.ToString(),
            result.RequestedBy,
            result.ApprovedBy,
            result.DecidedBy,
            result.DecidedAt is { } decidedAt ? ToDateTimeOffset(decidedAt) : null,
            result.Reason);

    private static RefundRequestPageApiResponse ToResponse(RefundRequestPageDto result) =>
        new(
            result.Page,
            result.PageSize,
            result.TotalCount,
            result.Items.Select(ToResponse).ToArray());

    private static CustomerListPageApiResponse ToResponse(CustomerListPageDto result) =>
        new(
            result.Page,
            result.PageSize,
            result.TotalCount,
            result.Items.Select(ToResponse).ToArray());

    private static PaymentLimitRuleApiResponse ToResponse(PaymentLimitRuleDto result) =>
        new(
            result.Id,
            result.VerificationLevel.ToString(),
            result.MinPayment,
            result.MaxPayment,
            result.DailyLimit);

    private static DateTimeOffset ToDateTimeOffset(DateTime value) =>
        new(DateTime.SpecifyKind(value, DateTimeKind.Utc));

    private static string RedactAuditReason(string value)
    {
        var result = Regex.Replace(
            value,
            @"(token|secret|password|credential)\s*[:=]\s*[^,\s;]+",
            "$1=[redacted]",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        result = Regex.Replace(result, @"[\w.+-]+@[\w.-]+\.[A-Za-z]{2,}", "[redacted-email]");
        result = Regex.Replace(result, @"\d{8,}", "[redacted-number]");
        return result.Length <= 512 ? result : result[..512];
    }
}

internal static class AccountsAndWalletApiErrors
{
    private static readonly HashSet<string> NotFoundMessages = new(StringComparer.Ordinal)
    {
        "The customer does not exist.",
        "The customer account does not exist.",
        "The customer wallet does not exist.",
        "The wallet does not exist.",
        "The payment does not exist.",
        "The refund request does not exist.",
        "The funds hold does not exist.",
        "The agent does not exist.",
        "The payment limit rule does not exist."
    };

    private static readonly HashSet<string> ConflictMessages = new(StringComparer.Ordinal)
    {
        "The registration operation has already been used.",
        "The registration operation identifier has already been used.",
        "The email address or mobile number is already registered.",
        "The email address is already registered.",
        "The mobile number is already registered.",
        "The account is already blocked.",
        "The account is not blocked.",
        "The customer account is blocked.",
        "The payment cannot be held for this customer in its current state.",
        "The payment outcome does not match the persisted payment state.",
        "Only confirmed failed payments can release held funds.",
        "Only confirmed successful payments can capture held funds.",
        "Only a completed payment owned by the customer can be refunded.",
        "A refund request already exists for this payment.",
        "Only pending refund requests can be approved.",
        "Only pending refund requests can be rejected.",
        "Only completed payments can have refund requests decided.",
        "Only completed payments can be refunded.",
        "The eligible refund amount has already been refunded.",
        "The hold is no longer active.",
        "The credit currency does not match the wallet currency.",
        "The top-up currency does not match the wallet currency."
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
        catch (PaymentLimitExceededException)
        {
            return Problem(context, StatusCodes.Status400BadRequest, "Payment limit exceeded",
                "The operation exceeds an applicable account limit.");
        }
        catch (UnauthorizedAccessException)
        {
            return Problem(context, StatusCodes.Status403Forbidden, "Forbidden",
                "The authenticated actor is not authorized for this operation.");
        }
        catch (InsufficientFundsException)
        {
            return Problem(context, StatusCodes.Status409Conflict, "Insufficient funds",
                "The operation conflicts with the available wallet balance.");
        }
        catch (IdempotencyConflictException)
        {
            return Problem(context, StatusCodes.Status409Conflict, "Idempotency conflict",
                "The operation identifier was already used with different details.");
        }
        catch (WalletConcurrencyException)
        {
            return Problem(context, StatusCodes.Status409Conflict, "Wallet concurrency conflict",
                "The wallet changed concurrently; retry the operation.");
        }
        catch (InvalidOperationException exception) when (NotFoundMessages.Contains(exception.Message))
        {
            return NotFound(context);
        }
        catch (InvalidOperationException exception) when (ConflictMessages.Contains(exception.Message))
        {
            return Problem(context, StatusCodes.Status409Conflict, "Operation conflict",
                "The operation conflicts with the current account or payment state.");
        }
        catch (Exception exception)
        {
            logger.LogError(
                "Unhandled error while processing an Accounts and Wallet API request ({ExceptionType}).",
                exception.GetType().Name);
            return Problem(context, StatusCodes.Status500InternalServerError, "Internal server error",
                "The request could not be completed.");
        }
    }

    public static IResult Unauthorized(HttpContext context) =>
        Problem(context, StatusCodes.Status401Unauthorized, "Unauthorized",
            "A valid authenticated user identifier is required.");

    public static IResult BadRequest(HttpContext context, string detail) =>
        Problem(context, StatusCodes.Status400BadRequest, "Invalid request", detail);

    public static IResult NotFound(HttpContext context) =>
        Problem(context, StatusCodes.Status404NotFound, "Not found",
            "The requested resource was not found.");

    private static IResult Problem(HttpContext context, int statusCode, string title, string detail) =>
        TypedResults.Problem(new ProblemDetails
        {
            Status = statusCode,
            Title = title,
            Detail = detail,
            Instance = context.Request.Path
        });
}
