using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using PayLink.Api.Data;
using PayLink.Api.Modules.AccountsAndWallet.Domain;
using PayLink.Api.Modules.Payments.Application.DTOs;
using PayLink.Api.Modules.Payments.Application.Services;
using PayLink.Api.Modules.Payments.Application.Interfaces;
using PayLink.Api.Modules.Payments.Domain;

namespace PayLink.Api.Modules.Payments.Presentation;

public static partial class PaymentEndpoints
{
    public static WebApplication MapPaymentEndpoints(this WebApplication app)
    {
        app.MapPost("/api/payments/inquiries",
                async Task<IResult> (
                    CreateBillInquiryRequest request,
                    BillInquiryService service,
                    HttpContext context,
                    CancellationToken cancellationToken) =>
                {
                    if (request is null || !TryGetActor(context.User, out var actorId, out var claimRole))
                    {
                        return Results.Problem(
                            statusCode: StatusCodes.Status401Unauthorized,
                            title: "Unauthorized",
                            detail: "A valid authenticated actor is required.");
                    }

                    try
                    {
                        var result = await service.CreateAsync(
                            request,
                            actorId,
                            claimRole,
                            cancellationToken);
                        return Results.Created($"/api/payments/inquiries/{result.InquiryId}", result);
                    }
                    catch (UnauthorizedAccessException)
                    {
                        return Results.Problem(
                            statusCode: StatusCodes.Status403Forbidden,
                            title: "Forbidden",
                            detail: "The authenticated actor cannot submit this inquiry.");
                    }
                    catch (ArgumentException)
                    {
                        return Results.Problem(
                            statusCode: StatusCodes.Status400BadRequest,
                            title: "Invalid inquiry",
                            detail: "The inquiry request or biller inputs are invalid.");
                    }
                    catch (KeyNotFoundException)
                    {
                        return Results.Problem(
                            statusCode: StatusCodes.Status404NotFound,
                            title: "Biller service unavailable",
                            detail: "The requested active biller service was not found.");
                    }
                    catch (NotSupportedException)
                    {
                        return Results.Problem(
                            statusCode: StatusCodes.Status501NotImplemented,
                            title: "Inquiry not supported",
                            detail: "The configured biller does not support live inquiries.");
                    }
                    catch (TimeoutException)
                    {
                        return Results.Problem(
                            statusCode: StatusCodes.Status504GatewayTimeout,
                            title: "Biller timeout",
                            detail: "The biller did not respond before the configured timeout.");
                    }
                    catch (BillerInquiryProviderException)
                    {
                        return Results.Problem(
                            statusCode: StatusCodes.Status502BadGateway,
                            title: "Biller inquiry failed",
                            detail: "The biller could not complete the inquiry.");
                    }
                })
            .RequireAuthorization(policy => policy.RequireRole("Customer", "Agent"))
            .WithName("CreateBillInquiry")
            .WithSummary("Inquire about a bill without moving wallet funds")
            .WithDescription("Calls the configured biller adapter, calculates the fee through the fee service, and stores a customer-owned inquiry valid for ten minutes. No funds are held or deducted.")
            .Produces<BillInquiryResult>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status501NotImplemented)
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .ProducesProblem(StatusCodes.Status504GatewayTimeout);

        app.MapPost("/api/payments",
                async Task<IResult> (
                    CreatePaymentApiRequest request,
                    IPaymentProcessingService service,
                    PayLinkDbContext db,
                    HttpContext context,
                    CancellationToken cancellationToken) =>
                {
                    if (request is null || !TryGetActor(context.User, out var actorId, out var claimRole))
                    {
                        return Results.Problem(
                            statusCode: StatusCodes.Status401Unauthorized,
                            title: "Unauthorized",
                            detail: "A valid authenticated actor is required.");
                    }

                    var actor = await db.Users.AsNoTracking()
                        .SingleOrDefaultAsync(user => user.Id == actorId, cancellationToken);
                    if (actor is null ||
                        !string.Equals(actor.Role, claimRole, StringComparison.OrdinalIgnoreCase))
                    {
                        return Results.Problem(
                            statusCode: StatusCodes.Status403Forbidden,
                            title: "Forbidden",
                            detail: "The persisted actor identity does not match the authenticated claims.");
                    }

                    Guid customerId;
                    Guid? agentId = null;
                    if (string.Equals(actor.Role, "Customer", StringComparison.OrdinalIgnoreCase))
                    {
                        if (request.CustomerId is { } suppliedCustomerId && suppliedCustomerId != actorId)
                        {
                            return Results.Problem(
                                statusCode: StatusCodes.Status403Forbidden,
                                title: "Forbidden",
                                detail: "Customers may pay only from their own identity.");
                        }

                        customerId = actorId;
                        if (!await db.Customers.AsNoTracking()
                                .AnyAsync(customer => customer.UserId == actorId, cancellationToken))
                        {
                            return Results.Problem(
                                statusCode: StatusCodes.Status403Forbidden,
                                title: "Forbidden",
                                detail: "The authenticated customer profile is unavailable.");
                        }
                    }
                    else if (string.Equals(actor.Role, "Agent", StringComparison.OrdinalIgnoreCase))
                    {
                        if (request.CustomerId is not { } targetCustomerId ||
                            !await db.Agents.AsNoTracking().AnyAsync(agent => agent.UserId == actorId, cancellationToken) ||
                            !await db.Customers.AsNoTracking()
                                .AnyAsync(customer => customer.UserId == targetCustomerId, cancellationToken))
                        {
                            return Results.Problem(
                                statusCode: StatusCodes.Status403Forbidden,
                                title: "Forbidden",
                                detail: "An authorized agent and existing customer are required.");
                        }

                        customerId = targetCustomerId;
                        agentId = actorId;
                    }
                    else
                    {
                        return Results.Problem(
                            statusCode: StatusCodes.Status403Forbidden,
                            title: "Forbidden",
                            detail: "Only customers and authorized agents may create payments.");
                    }

                    try
                    {
                        var outcome = await service.CreatePaymentAsync(
                            new CreatePaymentRequest(
                                customerId,
                                request.ServiceId,
                                request.Amount,
                                request.IdempotencyKey,
                                agentId,
                                request.InquiryId,
                                request.Inputs),
                            cancellationToken);
                        var status = outcome.IsReplay
                            ? StatusCodes.Status200OK
                            : StatusCodes.Status201Created;
                        context.Response.Headers["Idempotent-Replay"] = outcome.IsReplay ? "true" : "false";
                        return Results.Json(outcome.Payment, statusCode: status);
                    }
                    catch (PaymentIdempotencyConflictException)
                    {
                        return Results.Problem(
                            statusCode: StatusCodes.Status409Conflict,
                            title: "Idempotency conflict",
                            detail: "The idempotency key was already used with different payment details.");
                    }
                    catch (ArgumentException)
                    {
                        return Results.Problem(
                            statusCode: StatusCodes.Status400BadRequest,
                            title: "Invalid payment",
                            detail: "The payment request or associated inquiry is invalid, expired, or does not match.");
                    }
                    catch (UnauthorizedAccessException)
                    {
                        return Results.Problem(
                            statusCode: StatusCodes.Status403Forbidden,
                            title: "Forbidden",
                            detail: "The authenticated actor cannot create this payment.");
                    }
                    catch (InsufficientFundsException)
                    {
                        return Results.Problem(
                            statusCode: StatusCodes.Status409Conflict,
                            title: "Insufficient funds",
                            detail: "The customer wallet does not have enough available funds.");
                    }
                })
            .RequireAuthorization(policy => policy.RequireRole("Customer", "Agent"))
            .WithName("CreatePayment")
            .WithSummary("Create and process an idempotent payment")
            .WithDescription("Payment amounts and fees are taken from the persisted inquiry when one is supplied. The payment pipeline owns fee snapshots, wallet holds, biller dispatch, and ledger changes.")
            .Produces<PaymentResult>(StatusCodes.Status201Created)
            .Produces<PaymentResult>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        app.MapGet("/api/payments/{paymentId:guid}",
                async Task<IResult> (
                    Guid paymentId,
                    PayLinkDbContext db,
                    HttpContext context,
                    CancellationToken cancellationToken) =>
                {
                    var access = await ResolveAccessAsync(db, context.User, cancellationToken);
                    if (access is null)
                    {
                        return Results.Unauthorized();
                    }

                    var payment = await db.Payments.AsNoTracking()
                        .SingleOrDefaultAsync(item => item.Id == paymentId, cancellationToken);
                    if (payment is null)
                    {
                        return Results.NotFound();
                    }

                    if (!CanReadPayment(access, payment))
                    {
                        return Results.Forbid();
                    }

                    var response = await BuildResponseAsync(db, payment, cancellationToken);
                    return Results.Ok(response);
                })
            .RequireAuthorization()
            .WithName("GetPayment")
            .WithSummary("Get payment details, sanitized history, and related ledger records")
            .Produces<PaymentApiResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        app.MapGet("/api/payments/by-reference/{reference}",
                async Task<IResult> (
                    string reference,
                    PayLinkDbContext db,
                    HttpContext context,
                    CancellationToken cancellationToken) =>
                {
                    var access = await ResolveAccessAsync(db, context.User, cancellationToken);
                    if (access is null)
                    {
                        return Results.Unauthorized();
                    }

                    var payment = await db.Payments.AsNoTracking()
                        .SingleOrDefaultAsync(item => item.Reference == reference, cancellationToken);
                    if (payment is null)
                    {
                        return Results.NotFound();
                    }

                    if (!CanReadPayment(access, payment))
                    {
                        return Results.Forbid();
                    }

                    return Results.Ok(await BuildResponseAsync(db, payment, cancellationToken));
                })
            .RequireAuthorization()
            .WithName("GetPaymentByReference")
            .WithSummary("Get a payment by its PayLink reference")
            .Produces<PaymentApiResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        app.MapGet("/api/payments",
                async Task<IResult> (
                    int? page,
                    int? pageSize,
                    string? state,
                    DateTimeOffset? fromUtc,
                    DateTimeOffset? toUtc,
                    Guid? customerId,
                    PayLinkDbContext db,
                    HttpContext context,
                    CancellationToken cancellationToken) =>
                {
                    var access = await ResolveAccessAsync(db, context.User, cancellationToken);
                    if (access is null)
                    {
                        return Results.Unauthorized();
                    }

                    var pageNumber = page ?? 1;
                    var pageLength = pageSize ?? 50;
                    if (pageNumber < 1 || pageLength is < 1 or > 200 ||
                        (fromUtc is not null && toUtc is not null && fromUtc > toUtc))
                    {
                        return Results.Problem(
                            statusCode: StatusCodes.Status400BadRequest,
                            title: "Invalid filters",
                            detail: "Page, pageSize, and UTC date filters are invalid.");
                    }

                    var query = db.Payments.AsNoTracking().AsQueryable();
                    if (access.Role == "Customer")
                    {
                        query = query.Where(payment => payment.CustomerId == access.UserId);
                    }
                    else if (access.Role == "Agent")
                    {
                        query = query.Where(payment => payment.AgentId == access.UserId);
                    }
                    else if (customerId is { } requestedCustomer)
                    {
                        query = query.Where(payment => payment.CustomerId == requestedCustomer);
                    }

                    if (!string.IsNullOrWhiteSpace(state))
                    {
                        query = query.Where(payment => payment.State == state);
                    }

                    if (fromUtc is { } from)
                    {
                        query = query.Where(payment => payment.CreatedAt >= from.UtcDateTime);
                    }

                    if (toUtc is { } to)
                    {
                        query = query.Where(payment => payment.CreatedAt <= to.UtcDateTime);
                    }

                    var totalCount = await query.CountAsync(cancellationToken);
                    var payments = await query
                        .OrderByDescending(payment => payment.CreatedAt)
                        .ThenBy(payment => payment.Id)
                        .Skip((pageNumber - 1) * pageLength)
                        .Take(pageLength)
                        .ToListAsync(cancellationToken);
                    var items = new List<PaymentApiResponse>(payments.Count);
                    foreach (var payment in payments)
                    {
                        items.Add(await BuildResponseAsync(db, payment, cancellationToken));
                    }

                    return Results.Ok(new PaymentHistoryPageApiResponse(
                        pageNumber,
                        pageLength,
                        totalCount,
                        items));
                })
            .RequireAuthorization()
            .WithName("GetPaymentHistory")
            .WithSummary("List payments visible to the authenticated actor")
            .WithDescription("Customers see their own payments, agents see payments they processed, and Support/Admin see complete ordered payment history. Results are ordered newest first and paged.")
            .Produces<PaymentHistoryPageApiResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        return app;
    }

    private static async Task<ActorAccess?> ResolveAccessAsync(
        PayLinkDbContext db,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        if (!TryGetActor(principal, out var actorId, out var claimRole))
        {
            return null;
        }

        var actor = await db.Users.AsNoTracking()
            .SingleOrDefaultAsync(user => user.Id == actorId, cancellationToken);
        if (actor is null ||
            !string.Equals(actor.Role, claimRole, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var role = actor.Role;
        if (role.Equals("Customer", StringComparison.OrdinalIgnoreCase) &&
            await db.Customers.AsNoTracking().AnyAsync(customer => customer.UserId == actorId, cancellationToken))
        {
            return new ActorAccess(actorId, "Customer");
        }

        if (role.Equals("Agent", StringComparison.OrdinalIgnoreCase) &&
            await db.Agents.AsNoTracking().AnyAsync(agent => agent.UserId == actorId, cancellationToken))
        {
            return new ActorAccess(actorId, "Agent");
        }

        if (role.Equals("Admin", StringComparison.OrdinalIgnoreCase) ||
            role.Equals("Support", StringComparison.OrdinalIgnoreCase) ||
            role.Equals("SupportEmployee", StringComparison.OrdinalIgnoreCase))
        {
            return new ActorAccess(
                actorId,
                role.Equals("Admin", StringComparison.OrdinalIgnoreCase)
                    ? "Admin"
                    : role.Equals("Support", StringComparison.OrdinalIgnoreCase)
                        ? "Support"
                        : "SupportEmployee");
        }

        return null;
    }

    private static bool CanReadPayment(ActorAccess actor, Payment payment) =>
        actor.Role is "Admin" or "Support" or "SupportEmployee" ||
        actor.Role == "Customer" && payment.CustomerId == actor.UserId ||
        actor.Role == "Agent" && payment.AgentId == actor.UserId;

    private static async Task<PaymentApiResponse> BuildResponseAsync(
        PayLinkDbContext db,
        Payment payment,
        CancellationToken cancellationToken)
    {
        var history = await db.PaymentHistoryEvents.AsNoTracking()
            .Where(item => item.PaymentId == payment.Id)
            .OrderBy(item => item.SequenceNumber)
            .ThenBy(item => item.At)
            .ThenBy(item => item.Id)
            .Select(item => new PaymentHistoryApiResponse(
                item.FromState,
                item.ToState,
                new DateTimeOffset(DateTime.SpecifyKind(item.At, DateTimeKind.Utc)),
                SanitizeBillerResponse(item.BillerResponse),
                SanitizeCode(item.ErrorCode)))
            .ToArrayAsync(cancellationToken);

        var ledger = await db.LedgerEntries.AsNoTracking()
            .Where(item => item.PaymentId == payment.Id)
            .OrderBy(item => item.CreatedAt)
            .ThenBy(item => item.Id)
            .Select(item => new PaymentLedgerApiResponse(
                item.Type,
                item.Amount,
                item.Currency,
                item.Reason,
                new DateTimeOffset(DateTime.SpecifyKind(item.CreatedAt, DateTimeKind.Utc))))
            .ToArrayAsync(cancellationToken);

        return new PaymentApiResponse(
            payment.Id,
            payment.Reference,
            payment.CustomerId,
            payment.AgentId,
            payment.ServiceId,
            payment.InquiryId,
            payment.Amount,
            payment.Fee,
            payment.Total,
            payment.State,
            payment.ProviderReference,
            new DateTimeOffset(DateTime.SpecifyKind(payment.CreatedAt, DateTimeKind.Utc)),
            new DateTimeOffset(DateTime.SpecifyKind(payment.UpdatedAt, DateTimeKind.Utc)),
            history,
            ledger);
    }

    private static string? SanitizeCode(string? value) =>
        value is not null && Regex.IsMatch(value, "^[A-Za-z0-9_-]{1,64}$")
            ? value
            : null;

    private static string? SanitizeBillerResponse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var sanitized = SensitiveValuePattern().Replace(value, "$1=[redacted]");
        sanitized = LongDigitSequencePattern().Replace(sanitized, "[redacted]");
        sanitized = new string(sanitized.Where(character => !char.IsControl(character) || character == '\n').ToArray());
        return sanitized.Length <= 512 ? sanitized : sanitized[..512];
    }

    private static bool TryGetActor(ClaimsPrincipal principal, out Guid actorId, out string? role)
    {
        actorId = Guid.Empty;
        role = principal.FindFirstValue(ClaimTypes.Role) ?? principal.FindFirstValue("role");
        if (principal.Identity?.IsAuthenticated != true)
        {
            return false;
        }

        var nameIdentifier = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        var subject = principal.FindFirstValue("sub");
        if (nameIdentifier is not null &&
            (!Guid.TryParse(nameIdentifier, out var nameIdentifierId) ||
             (subject is not null &&
              (!Guid.TryParse(subject, out var subjectId) || nameIdentifierId != subjectId))))
        {
            return false;
        }

        return Guid.TryParse(nameIdentifier ?? subject, out actorId) &&
               actorId != Guid.Empty &&
               !string.IsNullOrWhiteSpace(role);
    }

    [GeneratedRegex(@"(token|secret|password|credential|account|meter|phone|mobile|email)\s*[:=]\s*[^,\s;]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SensitiveValuePattern();

    [GeneratedRegex(@"\d{6,}", RegexOptions.CultureInvariant)]
    private static partial Regex LongDigitSequencePattern();

    private sealed record ActorAccess(Guid UserId, string Role);
}

public sealed record CreatePaymentApiRequest(
    Guid? CustomerId,
    Guid ServiceId,
    decimal Amount,
    string IdempotencyKey,
    Guid? InquiryId,
    IReadOnlyDictionary<string, string>? Inputs);

public sealed record PaymentHistoryPageApiResponse(
    int Page,
    int PageSize,
    int TotalCount,
    IReadOnlyList<PaymentApiResponse> Items);
