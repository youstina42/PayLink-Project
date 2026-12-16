using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PayLink.Api.Data;
using PayLink.Api.Modules.BillerCatalog.Application.Interfaces;
using PayLink.Api.Modules.BillerIntegration.Application.DTOs;
using PayLink.Api.Modules.BillerIntegration.Application.Interfaces;
using PayLink.Api.Modules.FeesAndCommissions.Application.DTOs;
using PayLink.Api.Modules.FeesAndCommissions.Application.Interfaces;
using PayLink.Api.Modules.Payments.Application.Configuration;
using PayLink.Api.Modules.Payments.Application.DTOs;

namespace PayLink.Api.Modules.Payments.Application.Services;

public sealed class BillInquiryService
{
    private readonly PayLinkDbContext _dbContext;
    private readonly IBillerAdapterFactory _adapterFactory;
    private readonly ICustomerInputValidator _inputValidator;
    private readonly IFeesAndCommissionsService _fees;
    private readonly PaymentsOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<BillInquiryService> _logger;

    public BillInquiryService(
        PayLinkDbContext dbContext,
        IBillerAdapterFactory adapterFactory,
        ICustomerInputValidator inputValidator,
        IFeesAndCommissionsService fees,
        IOptions<PaymentsOptions> options,
        TimeProvider timeProvider,
        ILogger<BillInquiryService> logger)
    {
        _dbContext = dbContext;
        _adapterFactory = adapterFactory;
        _inputValidator = inputValidator;
        _fees = fees;
        _options = options.Value;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async Task<BillInquiryResult> CreateAsync(
        CreateBillInquiryRequest request,
        Guid actorId,
        string? claimRole,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (actorId == Guid.Empty || request.CustomerId == Guid.Empty || request.ServiceId == Guid.Empty)
        {
            throw new ArgumentException("Customer, service, and actor identifiers are required.");
        }

        await EnsureActorCanInquireAsync(actorId, claimRole, request.CustomerId, cancellationToken);

        var catalog = await (
                from service in _dbContext.BillerServices.AsNoTracking()
                join biller in _dbContext.Billers.AsNoTracking() on service.BillerId equals biller.Id
                where service.Id == request.ServiceId
                select new { Service = service, Biller = biller })
            .SingleOrDefaultAsync(cancellationToken);

        if (catalog is null || !IsActive(catalog.Service.Status) || !IsActive(catalog.Biller.Status))
        {
            throw new KeyNotFoundException("The biller service is unavailable.");
        }

        if (!_adapterFactory.TryGetAdapter(catalog.Biller.AdapterKey, out var adapter) || adapter is null)
        {
            throw new NotSupportedException("The configured biller service does not support live inquiries.");
        }

        var fields = await _dbContext.RequiredFields
            .AsNoTracking()
            .Where(field => field.ServiceId == request.ServiceId)
            .ToListAsync(cancellationToken);
        var normalizedInputs = NormalizeInputs(request.Inputs, fields);
        var errors = _inputValidator.Validate(
            fields,
            new Dictionary<string, string>(normalizedInputs, StringComparer.Ordinal));
        if (errors.Count != 0)
        {
            throw new ArgumentException(string.Join(" ", errors));
        }

        BillerInquiryResultDto providerResult;
        using (var timeout = new CancellationTokenSource(_options.BillerTimeout))
        using (var linked = CancellationTokenSource.CreateLinkedTokenSource(
                   cancellationToken,
                   timeout.Token))
        {
            try
            {
                providerResult = await adapter.InquireAsync(
                    new BillerInquiryRequestDto(request.ServiceId, normalizedInputs),
                    linked.Token);
            }
            catch (OperationCanceledException) when (
                timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException("The biller did not respond before the configured inquiry timeout.");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                _logger.LogWarning(
                    "Biller inquiry failed for service {ServiceId} ({ExceptionType}).",
                    request.ServiceId,
                    exception.GetType().Name);
                throw new BillerInquiryProviderException();
            }
        }

        if (!providerResult.IsSuccessful ||
            providerResult.AmountDue is not { } amountDue ||
            amountDue <= 0m ||
            decimal.Round(amountDue, 2, MidpointRounding.AwayFromZero) != amountDue ||
            !string.Equals(providerResult.Currency, "EGP", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(providerResult.ProviderReference))
        {
            _logger.LogInformation(
                "Biller inquiry was rejected for service {ServiceId} with provider code {ErrorCode}.",
                request.ServiceId,
                providerResult.ErrorCode);
            throw new BillerInquiryProviderException();
        }

        var quote = await _fees.CalculateFeeQuoteAsync(
            new FeeCalculationRequest(request.ServiceId, amountDue),
            cancellationToken);
        var now = _timeProvider.GetUtcNow();
        var inquiry = new BillInquiry
        {
            Id = Guid.NewGuid(),
            ServiceId = request.ServiceId,
            CustomerId = request.CustomerId,
            FieldValues = JsonSerializer.Serialize(normalizedInputs),
            ProviderReference = providerResult.ProviderReference.Trim(),
            AmountDue = amountDue,
            Fee = quote.Fee,
            Total = amountDue + quote.Fee,
            CreatedAt = now.UtcDateTime,
            ExpiresAtUtc = now.AddMinutes(10).UtcDateTime
        };
        _dbContext.BillInquiries.Add(inquiry);
        await _dbContext.SaveChangesAsync(cancellationToken);

        return new BillInquiryResult(
            inquiry.Id,
            inquiry.CustomerId,
            inquiry.ServiceId,
            inquiry.AmountDue,
            inquiry.Fee,
            inquiry.Total,
            "EGP",
            inquiry.ProviderReference,
            new DateTimeOffset(DateTime.SpecifyKind(inquiry.CreatedAt, DateTimeKind.Utc)),
            new DateTimeOffset(DateTime.SpecifyKind(inquiry.ExpiresAtUtc, DateTimeKind.Utc)));
    }

    private async Task EnsureActorCanInquireAsync(
        Guid actorId,
        string? claimRole,
        Guid customerId,
        CancellationToken cancellationToken)
    {
        var actor = await _dbContext.Users.AsNoTracking()
            .SingleOrDefaultAsync(user => user.Id == actorId, cancellationToken);
        if (actor is null ||
            !string.Equals(actor.Role, claimRole, StringComparison.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException("The authenticated actor is no longer authorized.");
        }

        if (string.Equals(actor.Role, "Customer", StringComparison.OrdinalIgnoreCase))
        {
            if (actorId != customerId ||
                !await _dbContext.Customers.AsNoTracking()
                    .AnyAsync(customer => customer.UserId == actorId, cancellationToken))
            {
                throw new UnauthorizedAccessException("Customers may inquire only for themselves.");
            }

            return;
        }

        if (string.Equals(actor.Role, "Agent", StringComparison.OrdinalIgnoreCase) &&
            await _dbContext.Agents.AsNoTracking()
                .AnyAsync(agent => agent.UserId == actorId, cancellationToken) &&
            await _dbContext.Customers.AsNoTracking()
                .AnyAsync(customer => customer.UserId == customerId, cancellationToken))
        {
            return;
        }

        throw new UnauthorizedAccessException("Only a customer or authorized agent may submit an inquiry.");
    }

    private static IReadOnlyDictionary<string, string> NormalizeInputs(
        IReadOnlyDictionary<string, string>? inputs,
        IReadOnlyList<RequiredField> fields)
    {
        if (inputs is null)
        {
            throw new ArgumentException("Biller inputs are required.");
        }

        var normalized = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in inputs)
        {
            var field = fields.SingleOrDefault(candidate =>
                string.Equals(candidate.Label, pair.Key?.Trim(), StringComparison.OrdinalIgnoreCase));
            if (field is null)
            {
                throw new ArgumentException("The request contains an unrecognized biller input.");
            }

            if (!normalized.TryAdd(field.Label, pair.Value?.Trim() ?? string.Empty))
            {
                throw new ArgumentException("The request contains duplicate biller inputs.");
            }
        }

        return normalized;
    }

    private static bool IsActive(string status) =>
        string.Equals(status, "ACTIVE", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(status, "ENABLED", StringComparison.OrdinalIgnoreCase);
}

public sealed class BillerInquiryProviderException : Exception
{
    public BillerInquiryProviderException()
        : base("The biller could not complete the inquiry.")
    {
    }
}
