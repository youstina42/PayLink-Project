using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PayLink.Api.Data;
using PayLink.Api.Modules.Payments.Application.DTOs;
using PayLink.Api.Modules.Payments.Application.Interfaces;
using PayLink.Api.Modules.Payments.Domain;

namespace PayLink.Api.Modules.Payments.Application.Services;

/// <summary>
/// Owns US-20 idempotent payment creation.
///
/// Responsibility split:
///   * this service validates the key and request, computes the request
///     fingerprint, persists the Payment and IdempotencyKey, decides replay vs
///     conflict, and invokes the pipeline exactly once for a brand-new payment;
///   * <see cref="IPaymentExecutionPipeline"/> owns all fraud, fee, wallet and
///     biller work, so this service never calculates fees or moves money.
///
/// Crash window: if the process stops after SaveChanges persists the Payment and
/// IdempotencyKey but before <see cref="IPaymentExecutionPipeline.ExecuteAsync"/>
/// runs, the payment remains in the Initiated state with no hold taken and no
/// biller call made. Every retry then replays that stored Initiated payment and
/// deliberately does not re-run the pipeline, because a duplicate request must
/// never execute twice. Recovery needs a claim/lease marker on the payment and is
/// deferred to Task 4; until then this limitation is documented rather than
/// worked around with an unsafe retry.
///
/// Not found / conflict surface: <see cref="PaymentIdempotencyConflictException"/>
/// will map to HTTP 409 Conflict when the API endpoint is added (Task 8). The
/// endpoint and mapping are intentionally not part of this slice.
/// </summary>
public sealed class PaymentProcessingService : IPaymentProcessingService
{
    private readonly PayLinkDbContext _dbContext;
    private readonly IPaymentExecutionPipeline _executionPipeline;

    public PaymentProcessingService(
        PayLinkDbContext dbContext,
        IPaymentExecutionPipeline executionPipeline)
    {
        _dbContext = dbContext;
        _executionPipeline = executionPipeline;
    }

    public async Task<CreatePaymentOutcome> CreatePaymentAsync(
        CreatePaymentRequest request,
        CancellationToken cancellationToken = default)
    {
        ValidateRequest(request);

        var key = IdempotencyKeyRules.Normalize(request.IdempotencyKey);
        var effectiveInputs = await ResolveBillerInputsAsync(request, cancellationToken);
        var fingerprint = PaymentRequestFingerprint.Compute(request, effectiveInputs);

        var existing = await FindIdempotencyKeyAsync(key, cancellationToken);
        if (existing is not null)
        {
            return await CreateReplayOutcomeAsync(existing, request, fingerprint, cancellationToken);
        }

        var paymentId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        var payment = await BuildPendingPaymentAsync(request, paymentId, now, cancellationToken);
        var idempotencyKey = BuildIdempotencyKey(key, request.CustomerId, paymentId, fingerprint, now);

        _dbContext.Payments.Add(payment);
        _dbContext.IdempotencyKeys.Add(idempotencyKey);

        try
        {
            // A single SaveChanges wraps both inserts in one transaction on
            // SQL Server, so either the payment and its key both persist or neither.
            await _dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is DbUpdateException or ArgumentException)
        {
            var replay = await TryResolveConcurrentReplayAsync(
                key,
                request,
                fingerprint,
                paymentId,
                cancellationToken);

            if (replay is null)
            {
                // Not a duplicate-key race (for example a different constraint),
                // so surface the original failure unchanged.
                throw;
            }

            return replay;
        }

        // Execute exactly once and only after the key is persisted, so a duplicate
        // request can never run the money-moving pipeline a second time.
        await _executionPipeline.ExecuteAsync(paymentId, cancellationToken);

        var persisted = await _dbContext.Payments
            .AsNoTracking()
            .SingleAsync(candidate => candidate.Id == paymentId, cancellationToken);

        return new CreatePaymentOutcome(ToResult(persisted), IsReplay: false);
    }

    private async Task<IdempotencyKey?> FindIdempotencyKeyAsync(
        string key,
        CancellationToken cancellationToken)
    {
        return await _dbContext.IdempotencyKeys
            .AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.Key == key, cancellationToken);
    }

    private async Task<CreatePaymentOutcome?> TryResolveConcurrentReplayAsync(
        string key,
        CreatePaymentRequest request,
        string fingerprint,
        Guid attemptedPaymentId,
        CancellationToken cancellationToken)
    {
        // Lost a uniqueness race: another request inserted the same key first.
        // The InMemory provider throws ArgumentException instead of
        // DbUpdateException and ignores transactions, so its losing insert may
        // have left an orphan payment behind; SQL Server rolls the transaction
        // back and the orphan lookup below is simply empty.
        _dbContext.ChangeTracker.Clear();

        var winningKey = await FindIdempotencyKeyAsync(key, cancellationToken);
        if (winningKey is null)
        {
            return null;
        }

        await RemoveOrphanPaymentAsync(attemptedPaymentId, winningKey.PaymentId, cancellationToken);

        return await CreateReplayOutcomeAsync(winningKey, request, fingerprint, cancellationToken);
    }

    private async Task<CreatePaymentOutcome> CreateReplayOutcomeAsync(
        IdempotencyKey existing,
        CreatePaymentRequest request,
        string fingerprint,
        CancellationToken cancellationToken)
    {
        // Check ownership and identity before loading the payment so another
        // customer's payment is never read, let alone returned.
        if (existing.CustomerId != request.CustomerId ||
            !string.Equals(existing.RequestHash, fingerprint, StringComparison.Ordinal))
        {
            throw new PaymentIdempotencyConflictException();
        }

        var payment = await _dbContext.Payments
            .AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.Id == existing.PaymentId, cancellationToken)
            ?? throw new InvalidOperationException(
                "The stored idempotency key references a payment that no longer exists.");

        return new CreatePaymentOutcome(ToResult(payment), IsReplay: true);
    }

    private async Task<Payment> BuildPendingPaymentAsync(
        CreatePaymentRequest request,
        Guid paymentId,
        DateTime now,
        CancellationToken cancellationToken)
    {
        var snapshot = await _dbContext.BillerServices
            .AsNoTracking()
            .Where(service => service.Id == request.ServiceId)
            .Select(service => new { service.MinAmount, service.MaxAmount })
            .SingleOrDefaultAsync(cancellationToken);

        return new Payment
        {
            Id = paymentId,
            Reference = NewReference(now),
            CustomerId = request.CustomerId,
            AgentId = request.AgentId,
            ServiceId = request.ServiceId,
            InquiryId = request.InquiryId,
            Amount = request.Amount,
            // Fee and total are owned by the execution pipeline. The values below
            // are only the initial persisted snapshot a fresh payment starts from.
            Fee = 0m,
            Total = request.Amount,
            CommissionAmount = 0m,
            State = PaymentStates.Initiated,
            AwaitingReconciliation = false,
            MinAmountSnapshot = snapshot?.MinAmount ?? 0m,
            MaxAmountSnapshot = snapshot?.MaxAmount ?? 0m,
            CreatedAt = now,
            UpdatedAt = now
        };
    }

    private static IdempotencyKey BuildIdempotencyKey(
        string key,
        Guid customerId,
        Guid paymentId,
        string fingerprint,
        DateTime now)
    {
        return new IdempotencyKey
        {
            Key = key,
            CustomerId = customerId,
            PaymentId = paymentId,
            RequestHash = fingerprint,
            CreatedAt = now
        };
    }

    private async Task RemoveOrphanPaymentAsync(
        Guid attemptedPaymentId,
        Guid winningPaymentId,
        CancellationToken cancellationToken)
    {
        // Only remove the exact payment this attempt generated, and never when it
        // is the winner's payment. This repairs the InMemory provider's partial
        // insert without ever deleting a valid, existing payment.
        if (attemptedPaymentId == winningPaymentId)
        {
            return;
        }

        var orphan = await _dbContext.Payments
            .SingleOrDefaultAsync(candidate => candidate.Id == attemptedPaymentId, cancellationToken);

        if (orphan is null)
        {
            return;
        }

        _dbContext.Payments.Remove(orphan);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task<IReadOnlyDictionary<string, string>> ResolveBillerInputsAsync(
        CreatePaymentRequest request,
        CancellationToken cancellationToken)
    {
        var merged = new Dictionary<string, string>(StringComparer.Ordinal);

        if (request.InquiryId is { } inquiryId)
        {
            var inquiry = await _dbContext.BillInquiries
                .AsNoTracking()
                .SingleOrDefaultAsync(candidate => candidate.Id == inquiryId, cancellationToken)
                ?? throw new ArgumentException(
                    $"Bill inquiry '{inquiryId}' was not found.",
                    nameof(request));

            if (inquiry.CustomerId != request.CustomerId)
            {
                throw new ArgumentException(
                    "The bill inquiry does not belong to this customer.",
                    nameof(request));
            }

            if (inquiry.ServiceId != request.ServiceId)
            {
                throw new ArgumentException(
                    "The bill inquiry belongs to a different biller service.",
                    nameof(request));
            }

            foreach (var pair in ParseFieldValues(inquiry.FieldValues))
            {
                MergeInput(merged, pair.Key, pair.Value, request);
            }
        }

        // Direct payments carry their inputs on the request. Never drop them: they
        // are part of the payment identity whether or not an inquiry was used.
        if (request.BillerInputs is not null)
        {
            foreach (var pair in request.BillerInputs)
            {
                MergeInput(merged, pair.Key, pair.Value, request);
            }
        }

        return merged;
    }

    private static IReadOnlyDictionary<string, string> ParseFieldValues(string? fieldValues)
    {
        var parsed = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(fieldValues))
        {
            return parsed;
        }

        using var document = JsonDocument.Parse(fieldValues);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            return parsed;
        }

        foreach (var property in document.RootElement.EnumerateObject())
        {
            parsed[property.Name] = property.Value.ValueKind == JsonValueKind.String
                ? property.Value.GetString() ?? string.Empty
                : property.Value.ToString();
        }

        return parsed;
    }

    private static void MergeInput(
        IDictionary<string, string> merged,
        string? key,
        string? value,
        CreatePaymentRequest request)
    {
        var inputKey = (key ?? string.Empty).Trim();
        var inputValue = (value ?? string.Empty).Trim();
        if (inputKey.Length == 0)
        {
            throw new ArgumentException(
                "Biller input names must not be blank.",
                nameof(request));
        }

        if (merged.TryGetValue(inputKey, out var existing) &&
            !string.Equals(existing, inputValue, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"The biller input '{inputKey}' does not match the persisted inquiry.",
                nameof(request));
        }

        merged[inputKey] = inputValue;
    }

    private static void ValidateRequest(CreatePaymentRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.CustomerId == Guid.Empty)
        {
            throw new ArgumentException("A customer id is required.", nameof(request));
        }

        if (request.ServiceId == Guid.Empty)
        {
            throw new ArgumentException("A service id is required.", nameof(request));
        }

        if (request.Amount <= 0m)
        {
            throw new ArgumentException("The payment amount must be greater than zero.", nameof(request));
        }

        if (decimal.Round(request.Amount, 2, MidpointRounding.AwayFromZero) != request.Amount)
        {
            throw new ArgumentException(
                "The payment amount must not have more than two decimal places.",
                nameof(request));
        }
    }

    private static PaymentResult ToResult(Payment payment)
    {
        return new PaymentResult(
            payment.Id,
            payment.Reference,
            payment.State,
            payment.Amount,
            payment.Fee,
            payment.Total);
    }

    private static string NewReference(DateTime now)
    {
        return $"PL-{now.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture)}-{Guid.NewGuid():N}";
    }
}
