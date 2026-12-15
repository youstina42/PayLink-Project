using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using PayLink.Api.Data;
using PayLink.Api.Modules.Payments.Application.DTOs;
using PayLink.Api.Modules.Payments.Application.Interfaces;
using PayLink.Api.Modules.Payments.Domain;
using PayLink.Api.Modules.Payments.Domain.Fraud;
using PayLink.Api.Modules.Payments.Infrastructure;

namespace PayLink.Api.Modules.Payments.Application.Services;

/// <summary>
/// Owns US-20 idempotent payment creation.
///
/// Responsibility split:
///   * this service validates the key and request, computes the request
///     fingerprint, persists the Payment and IdempotencyKey, decides replay vs
///     conflict, and invokes the pipeline exactly once for a brand-new payment;
///   * <see cref="IFraudCheckChain"/> runs before the pipeline so a rejected
///     payment never reaches fee calculation, wallet holds, or biller calls;
///   * <see cref="IPaymentExecutionPipeline"/> owns fee, wallet and biller work,
///     so this service never calculates fees or moves money.
///
/// Crash window: if the process stops after SaveChanges persists the Payment and
/// IdempotencyKey but before <see cref="IPaymentExecutionPipeline.ExecuteAsync"/>
/// runs, the payment remains in the Initiated state with no hold taken and no
/// biller call made. Every retry then replays that stored Initiated payment and
/// deliberately does not re-run the pipeline, because a duplicate request must
/// never execute twice. Recovery before pipeline execution still needs a separate
/// initiation claim/lease, so this limitation is documented rather than worked
/// around with an unsafe replay. Replays do repair terminal payments
/// (Completed/Failed) whose wallet outcome did not commit, because those branches
/// only retry idempotent capture/release and never dispatch.
///
/// Not found / conflict surface: <see cref="PaymentIdempotencyConflictException"/>
/// will map to HTTP 409 Conflict when the API endpoint is added (Task 8). The
/// endpoint and mapping are intentionally not part of this slice.
/// </summary>
public sealed class PaymentProcessingService : IPaymentProcessingService
{
    // Process-local reference-counted per-customer gate for fraud evaluation.
    // Acquired before the SQL Server transaction inserts payment rows and held until
    // the transaction commits or rolls back, preventing a mixed DB-lock/semaphore deadlock.
    // SQL Server also acquires an ACCOUNTS row lock (see LockCustomerAccountRowAsync)
    // before inserting payment rows for cross-process safety.
    private static readonly KeyedConcurrencyGate<Guid> FraudEvaluationLocks = new();

    // Process-local reference-counted per-idempotency-key gate. Prevents same-process
    // concurrent requests from replaying a transient Initiated row that may be rolled back
    // (SQL Server) or removed after a non-fraud evaluation failure (InMemory).
    private static readonly KeyedConcurrencyGate<string> IdempotencyKeyLocks = new(StringComparer.Ordinal);

    internal static int ActiveFraudLockCount => FraudEvaluationLocks.ActiveCount;

    internal static int ActiveIdempotencyLockCount => IdempotencyKeyLocks.ActiveCount;

    private readonly PayLinkDbContext _dbContext;
    private readonly IPaymentExecutionPipeline _executionPipeline;
    private readonly IFraudCheckChain? _fraudCheckChain;
    private readonly TimeProvider _timeProvider;

    public PaymentProcessingService(
        PayLinkDbContext dbContext,
        IPaymentExecutionPipeline executionPipeline,
        IFraudCheckChain? fraudCheckChain = null,
        TimeProvider? timeProvider = null)
    {
        _dbContext = dbContext;
        _executionPipeline = executionPipeline;
        _fraudCheckChain = fraudCheckChain;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<CreatePaymentOutcome> CreatePaymentAsync(
        CreatePaymentRequest request,
        CancellationToken cancellationToken = default)
    {
        ValidateRequest(request);

        var key = IdempotencyKeyRules.Normalize(request.IdempotencyKey);
        var effectiveInputs = await ResolveBillerInputsAsync(request, cancellationToken);
        var fingerprint = PaymentRequestFingerprint.Compute(request, effectiveInputs);

        using var keyLease = await IdempotencyKeyLocks.AcquireAsync(key, cancellationToken);

        var existing = await FindIdempotencyKeyAsync(key, cancellationToken);
        if (existing is not null)
        {
            return await CreateReplayOutcomeAsync(existing, request, fingerprint, cancellationToken);
        }

        var paymentId = Guid.NewGuid();
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var payment = await BuildPendingPaymentAsync(request, effectiveInputs, paymentId, now, cancellationToken);
        var idempotencyKey = BuildIdempotencyKey(key, request.CustomerId, paymentId, fingerprint, now);

        var rejection = await PersistAndEvaluateNewPaymentAsync(
            payment,
            idempotencyKey,
            key,
            request,
            fingerprint,
            cancellationToken);

        if (rejection is not null)
        {
            return rejection;
        }

        // Execute exactly once and only after the key is persisted, so a duplicate
        // request can never run the money-moving pipeline a second time.
        await _executionPipeline.ExecuteAsync(paymentId, cancellationToken);

        var persisted = await _dbContext.Payments
            .AsNoTracking()
            .SingleAsync(candidate => candidate.Id == paymentId, cancellationToken);

        return new CreatePaymentOutcome(ToResult(persisted), IsReplay: false);
    }

    private async Task<CreatePaymentOutcome?> PersistAndEvaluateNewPaymentAsync(
        Payment payment,
        IdempotencyKey idempotencyKey,
        string key,
        CreatePaymentRequest request,
        string fingerprint,
        CancellationToken cancellationToken)
    {
        var useSqlServerTransaction = _dbContext.Database.IsSqlServer();
        IDisposable? fraudLease = _fraudCheckChain is not null
            ? await FraudEvaluationLocks.AcquireAsync(payment.CustomerId, cancellationToken)
            : null;

        var duplicateKeyConflict = false;
        Exception? duplicateKeyException = null;

        try
        {
            await using (var transaction = useSqlServerTransaction
                ? await _dbContext.Database.BeginTransactionAsync(cancellationToken)
                : null)
            {
                try
                {
                    if (useSqlServerTransaction && _fraudCheckChain is not null)
                    {
                        // Acquire the per-customer account row lock before inserting into
                        // PAYMENTS so concurrent requests across processes serialize on
                        // ACCOUNTS first and never hold uncommitted PAYMENTS locks while
                        // waiting to evaluate fraud queries against PAYMENTS.
                        await LockCustomerAccountRowAsync(payment.CustomerId, cancellationToken);
                    }

                    _dbContext.Payments.Add(payment);
                    _dbContext.IdempotencyKeys.Add(idempotencyKey);

                    try
                    {
                        // On SQL Server this runs inside an explicit transaction so the new
                        // key/payment are not visible to other sessions until commit. That
                        // prevents a concurrent same-key request from replaying a row that may
                        // still be rolled back after a non-fraud evaluation failure.
                        await _dbContext.SaveChangesAsync(cancellationToken);
                    }
                    catch (DbUpdateException exception) when (useSqlServerTransaction && IsDuplicateKeyViolation(exception))
                    {
                        // The failed insert dooms the SQL transaction; roll back before replay lookup.
                        await transaction!.RollbackAsync(CancellationToken.None);
                        duplicateKeyConflict = true;
                        duplicateKeyException = exception;
                    }
                    catch (DbUpdateException) when (useSqlServerTransaction)
                    {
                        // Unrelated SQL Server failure (FK/constraint/connectivity/etc.): roll back
                        // and rethrow. Do not route into idempotency replay resolution.
                        await transaction!.RollbackAsync(CancellationToken.None);
                        throw;
                    }
                    catch (ArgumentException exception) when (!useSqlServerTransaction)
                    {
                        // InMemory provider throws ArgumentException for duplicate key values.
                        // Keep this path separate from SQL Server handling.
                        duplicateKeyConflict = true;
                        duplicateKeyException = exception;
                    }

                    if (!duplicateKeyConflict)
                    {
                        // Run fraud checks exactly once for this new payment attempt, before any
                        // money movement or biller call. Replays return earlier and never reach here.
                        var rejection = await EvaluateFraudChecksAsync(payment, cancellationToken);
                        if (rejection is not null)
                        {
                            // EvaluateFraudChecksAsync has already persisted the rejected state.
                            // Commit with CancellationToken.None so a cancellation after the decision
                            // does not roll back an already-recorded fraud rejection.
                            if (transaction is not null)
                            {
                                await transaction.CommitAsync(CancellationToken.None);
                            }

                            return new CreatePaymentOutcome(rejection, IsReplay: false);
                        }

                        // Commit the idempotency key/payment before pipeline execution. Use
                        // CancellationToken.None so a late cancellation does not roll back the key
                        // after fraud evaluation has passed (which would reopen duplicate execution).
                        if (transaction is not null)
                        {
                            await transaction.CommitAsync(CancellationToken.None);
                        }

                        // For InMemory (no real transaction), the committed save is intentional:
                        // the idempotency key must exist before pipeline execution.
                        return null;
                    }
                }
                catch (FraudCheckRejectedException)
                {
                    // Rejection persistence is handled inside EvaluateFraudChecksAsync; any
                    // exception escaping here is unexpected and should not trigger cleanup.
                    if (transaction is not null)
                    {
                        await TryRollbackAsync(transaction);
                    }

                    throw;
                }
                catch (Exception)
                {
                    // Non-fraud/system failure before pipeline execution. On SQL Server the
                    // transaction rollback removes the uncommitted payment+key so no replay can
                    // observe them. On InMemory (no real transaction) remove the unprocessed rows
                    // while the per-key gate is still held to prevent a concurrent replay race.
                    if (transaction is not null)
                    {
                        await TryRollbackAsync(transaction);
                    }
                    else
                    {
                        await TryCleanupUnprocessedPaymentForInMemoryAsync(payment.Id, key);
                    }

                    throw;
                }
            }
        }
        finally
        {
            fraudLease?.Dispose();
        }

        if (duplicateKeyConflict)
        {
            CreatePaymentOutcome? replay;
            try
            {
                replay = await TryResolveConcurrentReplayAsync(
                    key,
                    request,
                    fingerprint,
                    payment.Id,
                    cancellationToken);
            }
            catch (Exception)
            {
                if (!useSqlServerTransaction)
                {
                    await TryCleanupUnprocessedPaymentForInMemoryAsync(payment.Id, key);
                }

                throw;
            }

            if (replay is null)
            {
                if (!useSqlServerTransaction)
                {
                    await TryCleanupUnprocessedPaymentForInMemoryAsync(payment.Id, key);
                }

                ExceptionDispatchInfo.Capture(duplicateKeyException!).Throw();
            }

            return replay;
        }

        return null;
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
        DetachTrackedEntity(_dbContext.ChangeTracker.Entries<Payment>()
            .FirstOrDefault(entry => entry.Entity.Id == attemptedPaymentId));
        DetachTrackedEntity(_dbContext.ChangeTracker.Entries<IdempotencyKey>()
            .FirstOrDefault(entry => string.Equals(entry.Entity.Key, key, StringComparison.Ordinal)));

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

        // Terminal repair only. Completed/Failed are the only states ExecuteAsync
        // treats as polish-only branches: capture/release is idempotent by
        // (hold id, ledger type), and Failed -> Refunded is idempotent because the
        // transition is skipped when the state already matches. Initiated and
        // FundsHeld are deliberately not re-executed here: without an atomic dispatch
        // claim a replay could race the original request and dispatch twice.
        if (string.Equals(payment.State, PaymentStates.Completed, StringComparison.Ordinal) ||
            string.Equals(payment.State, PaymentStates.Failed, StringComparison.Ordinal))
        {
            await _executionPipeline.ExecuteAsync(payment.Id, cancellationToken);

            payment = await _dbContext.Payments
                .AsNoTracking()
                .SingleAsync(candidate => candidate.Id == existing.PaymentId, cancellationToken);
        }

        return new CreatePaymentOutcome(ToResult(payment), IsReplay: true);
    }

    private async Task<Payment> BuildPendingPaymentAsync(
        CreatePaymentRequest request,
        IReadOnlyDictionary<string, string> effectiveInputs,
        Guid paymentId,
        DateTime now,
        CancellationToken cancellationToken)
    {
        var snapshot = await _dbContext.BillerServices
            .AsNoTracking()
            .Where(service => service.Id == request.ServiceId)
            .Select(service => new { service.MinAmount, service.MaxAmount })
            .SingleOrDefaultAsync(cancellationToken);
        var inquirySnapshot = request.InquiryId is { } inquiryId
            ? await _dbContext.BillInquiries
                .AsNoTracking()
                .Where(inquiry => inquiry.Id == inquiryId)
                .Select(inquiry => new { inquiry.ProviderReference })
                .SingleOrDefaultAsync(cancellationToken)
            : null;

        string? serializedInputs = null;
        if (effectiveInputs.Count > 0)
        {
            var sorted = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var pair in effectiveInputs)
            {
                sorted[pair.Key] = pair.Value;
            }

            serializedInputs = JsonSerializer.Serialize(sorted);
        }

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
            BillerInputsJson = serializedInputs,
            ProviderReference = inquirySnapshot?.ProviderReference,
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

    private async Task TryCleanupUnprocessedPaymentForInMemoryAsync(Guid paymentId, string idempotencyKey)
    {
        // Best-effort InMemory-only cleanup. Runs while the per-key gate is held, so
        // no concurrent same-key request can observe/replay the transient Initiated row.
        // SQL Server uses transaction rollback instead and never reaches this path.
        try
        {
            DetachTrackedEntity(_dbContext.ChangeTracker.Entries<Payment>()
                .FirstOrDefault(entry => entry.Entity.Id == paymentId));
            DetachTrackedEntity(_dbContext.ChangeTracker.Entries<IdempotencyKey>()
                .FirstOrDefault(entry => string.Equals(entry.Entity.Key, idempotencyKey, StringComparison.Ordinal)));

            var key = await _dbContext.IdempotencyKeys
                .SingleOrDefaultAsync(candidate => candidate.Key == idempotencyKey);
            var payment = await _dbContext.Payments
                .SingleOrDefaultAsync(candidate => candidate.Id == paymentId);

            if (payment is null || !string.Equals(payment.State, PaymentStates.Initiated, StringComparison.Ordinal))
            {
                return;
            }

            if (key is not null && key.PaymentId == paymentId)
            {
                _dbContext.IdempotencyKeys.Remove(key);
            }

            _dbContext.Payments.Remove(payment);
            await _dbContext.SaveChangesAsync(CancellationToken.None);
        }
        catch
        {
            // Best-effort cleanup only. The original non-fraud exception must not be masked.
            // If cleanup fails, the Initiated+key may remain and requires manual recovery.
            DetachTrackedEntity(_dbContext.ChangeTracker.Entries<Payment>()
                .FirstOrDefault(entry => entry.Entity.Id == paymentId));
            DetachTrackedEntity(_dbContext.ChangeTracker.Entries<IdempotencyKey>()
                .FirstOrDefault(entry => string.Equals(entry.Entity.Key, idempotencyKey, StringComparison.Ordinal)));
        }
    }

    private void DetachTrackedEntity(Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry? entry)
    {
        if (entry is not null)
        {
            entry.State = EntityState.Detached;
        }
    }

    private static async Task TryRollbackAsync(IDbContextTransaction transaction)
    {
        try
        {
            await transaction.RollbackAsync(CancellationToken.None);
        }
        catch
        {
            // Rollback is best effort; the original exception must be preserved.
        }
    }

    internal static bool IsDuplicateKeyViolation(DbUpdateException exception)
    {
        // SQL Server reports duplicate PK/unique-constraint violations as 2627 and
        // duplicate unique-index violations as 2601. Only these should trigger
        // idempotency replay resolution; all other DB failures must be rethrown.
        for (var current = exception.InnerException; current is not null; current = current.InnerException)
        {
            if (current is SqlException sqlException &&
                sqlException.Errors.Cast<SqlError>().Any(error => error.Number is 2601 or 2627))
            {
                return true;
            }
        }

        return false;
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

            if (inquiry.ExpiresAtUtc <= _timeProvider.GetUtcNow().UtcDateTime)
            {
                throw new ArgumentException("The bill inquiry has expired.", nameof(request));
            }

            if (request.Amount != inquiry.AmountDue)
            {
                throw new ArgumentException(
                    "The payment amount must match the persisted bill inquiry.",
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

    private async Task<PaymentResult?> EvaluateFraudChecksAsync(Payment payment, CancellationToken cancellationToken)
    {
        if (_fraudCheckChain is null)
        {
            return null;
        }

        var context = new PaymentFraudContext(
            payment.Id,
            payment.CustomerId,
            payment.Amount,
            payment.CreatedAt);

        // The caller holds FraudEvaluationLocks for this customer, owns the SQL Server
        // transaction, and has already acquired the ACCOUNTS row lock before inserting
        // the pending payment row.
        try
        {
            await _fraudCheckChain.EvaluateAsync(context, cancellationToken);
            return null;
        }
        catch (FraudCheckRejectedException exception)
        {
            // Persist the rejection (and any block created by a check, e.g. velocity)
            // so the same idempotency key replays the original rejected result and the
            // fraud side effects are not re-applied.
            var tracked = await _dbContext.Payments
                .SingleAsync(candidate => candidate.Id == payment.Id, cancellationToken);
            tracked.TransitionTo(PaymentState.Rejected);
            tracked.RejectionReason = $"{exception.Code}: {exception.Message}";
            tracked.UpdatedAt = context.OccurredAtUtc;
            _dbContext.PaymentHistoryEvents.Add(new PaymentHistoryEvent
            {
                Id = Guid.NewGuid(),
                PaymentId = tracked.Id,
                FromState = PaymentStates.Initiated,
                ToState = PaymentStates.Rejected,
                At = context.OccurredAtUtc,
                BillerResponse = null,
                ErrorCode = exception.Code
            });
            await _dbContext.SaveChangesAsync(cancellationToken);

            return ToResult(tracked);
        }
    }

    private async Task LockCustomerAccountRowAsync(Guid customerId, CancellationToken cancellationToken)
    {
        // Serialize fraud evaluation per customer on SQL Server to prevent concurrent
        // requests from bypassing daily-limit or velocity thresholds.
        await _dbContext.Database.ExecuteSqlRawAsync(
            "SELECT TOP(1) 1 FROM ACCOUNTS WITH (UPDLOCK, ROWLOCK) WHERE CustomerId = {0}",
            [customerId],
            cancellationToken);
    }

    private static string NewReference(DateTime now)
    {
        return $"PL-{now.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture)}-{Guid.NewGuid():N}";
    }
}
