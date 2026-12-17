using System.Text.Json;
using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PayLink.Api.Data;
using PayLink.Api.Modules.AccountsAndWallet.Application.DTOs;
using PayLink.Api.Modules.AccountsAndWallet.Application.Interfaces;
using PayLink.Api.Modules.AccountsAndWallet.Domain;
using PayLink.Api.Modules.BillerCatalog.Application.Interfaces;
using PayLink.Api.Modules.FeesAndCommissions.Application.DTOs;
using PayLink.Api.Modules.FeesAndCommissions.Application.Interfaces;
using PayLink.Api.Modules.Payments.Application.Configuration;
using PayLink.Api.Modules.Payments.Application.DTOs;
using PayLink.Api.Modules.Payments.Application.Interfaces;
using PayLink.Api.Modules.Payments.Domain;
using PayLink.Api.Modules.Payments.Infrastructure;
namespace PayLink.Api.Modules.Payments.Application.Services;

/// <summary>
/// Production payment execution pipeline (Person 3, Task 1).
///
/// For a brand-new payment this component:
///   * validates the persisted biller/service and resolves its adapter;
///   * calculates and persists the fee and total through Fees and Commissions;
///   * holds the total through Accounts and Wallet (the hold enforces account
///     state, payment limits and sufficient available balance);
///   * records each state transition and moves the payment through
///     Initiated -> FundsHeld -> SentToBiller;
///   * dispatches the adapter and records Completed, Failed -> Refunded, Unknown,
///     or leaves a deferred payment in SentToBiller;
///   * captures or releases the hold through Accounts and Wallet's confirmed
///     outcome contract, and records agent commission after a completed agent
///     payment.
///
/// The idempotency layer invokes this exactly once for a new payment and may
/// invoke it again only to repair a terminal wallet outcome. Execution is safe to
/// resume in three narrow cases:
///   * an Initiated payment that already has an ACTIVE hold (the state transition
///     lagged behind the committed hold): the persisted fee/total are reused and
///     the existing hold is never re-created;
///   * a Completed payment whose hold is still ACTIVE: the idempotent capture is
///     retried;
///   * a Failed payment whose hold is still ACTIVE: the idempotent release is
///     retried and the payment is moved to Refunded.
/// A payment that is already SentToBiller, Unknown, Rejected or Refunded is never
/// dispatched or charged again. A FundsHeld payment whose biller is unavailable
/// cannot follow an approved transition, so its hold is retained and a clear
/// blocker is surfaced instead of faking a failure or a dispatch.
/// </summary>
public sealed class PaymentExecutionPipeline : IPaymentExecutionPipeline, IPaymentRetryExecutor
{
    private const string Currency = "EGP";
    private static readonly TimeSpan DefaultRetryClaimLease = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan DefaultRetryClaimRenewalInterval = TimeSpan.FromSeconds(30);

    private readonly PayLinkDbContext _dbContext;
    private readonly IAccountsAndWalletService _walletService;
    private readonly IFeesAndCommissionsService _feesService;
    private readonly ICustomerInputValidator _inputValidator;
    private readonly IBillerAdapterRegistry _adapterRegistry;
    private readonly IPaymentSystemActorProvider _systemActorProvider;
    private readonly IPaymentActorScopeFactory _actorScopes;
    private readonly TimeProvider _timeProvider;
    private readonly PaymentsOptions _options;
    private readonly ILogger<PaymentExecutionPipeline> _logger;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TimeSpan _retryClaimLease;
    private readonly TimeSpan _retryClaimRenewalInterval;

    public PaymentExecutionPipeline(
        PayLinkDbContext dbContext,
        IAccountsAndWalletService walletService,
        IFeesAndCommissionsService feesService,
        ICustomerInputValidator inputValidator,
        IBillerAdapterRegistry adapterRegistry,
        IPaymentSystemActorProvider systemActorProvider,
        IPaymentActorScopeFactory actorScopes,
        TimeProvider timeProvider,
        IOptions<PaymentsOptions> options,
        ILogger<PaymentExecutionPipeline> logger,
        IServiceScopeFactory scopeFactory)
        : this(
            dbContext,
            walletService,
            feesService,
            inputValidator,
            adapterRegistry,
            systemActorProvider,
            actorScopes,
            timeProvider,
            options,
            logger,
            scopeFactory,
            DefaultRetryClaimLease,
            DefaultRetryClaimRenewalInterval)
    {
    }

    internal PaymentExecutionPipeline(
        PayLinkDbContext dbContext,
        IAccountsAndWalletService walletService,
        IFeesAndCommissionsService feesService,
        ICustomerInputValidator inputValidator,
        IBillerAdapterRegistry adapterRegistry,
        IPaymentSystemActorProvider systemActorProvider,
        IPaymentActorScopeFactory actorScopes,
        TimeProvider timeProvider,
        IOptions<PaymentsOptions> options,
        ILogger<PaymentExecutionPipeline> logger,
        IServiceScopeFactory scopeFactory,
        TimeSpan retryClaimLease,
        TimeSpan retryClaimRenewalInterval)
    {
        _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
        _walletService = walletService ?? throw new ArgumentNullException(nameof(walletService));
        _feesService = feesService ?? throw new ArgumentNullException(nameof(feesService));
        _inputValidator = inputValidator ?? throw new ArgumentNullException(nameof(inputValidator));
        _adapterRegistry = adapterRegistry ?? throw new ArgumentNullException(nameof(adapterRegistry));
        _systemActorProvider = systemActorProvider ?? throw new ArgumentNullException(nameof(systemActorProvider));
        _actorScopes = actorScopes ?? throw new ArgumentNullException(nameof(actorScopes));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        if (retryClaimLease <= TimeSpan.Zero ||
            retryClaimRenewalInterval <= TimeSpan.Zero ||
            retryClaimRenewalInterval >= retryClaimLease)
        {
            throw new ArgumentOutOfRangeException(nameof(retryClaimLease));
        }

        _retryClaimLease = retryClaimLease;
        _retryClaimRenewalInterval = retryClaimRenewalInterval;
    }

    public async Task ExecuteAsync(
        Guid paymentId,
        CancellationToken cancellationToken = default)
    {
        if (paymentId == Guid.Empty)
        {
            throw new ArgumentException("A payment id is required.", nameof(paymentId));
        }

        var payment = await LoadPaymentAsync(paymentId, cancellationToken);
        switch (payment.State)
        {
            case PaymentStates.Initiated:
                await ExecuteInitiatedAsync(paymentId, cancellationToken);
                break;

            case PaymentStates.FundsHeld:
                await ResumeAfterHoldAsync(paymentId, cancellationToken);
                break;

            case PaymentStates.Completed:
                await RepairCompletedOutcomeAsync(paymentId, cancellationToken);
                break;

            case PaymentStates.Failed:
                await RepairFailedOutcomeAsync(paymentId, cancellationToken);
                break;

            // SentToBiller, Unknown, Rejected and Refunded are either owned by
            // callbacks/retries/reconciliation or final. Re-running the pipeline must
            // never hold, dispatch, capture or release a second time, and a successful
            // dispatch is never inferred from a history marker.
            default:
                break;
        }
    }

    public async Task RetryAsync(
        Guid retryAttemptId,
        CancellationToken cancellationToken = default)
    {
        if (retryAttemptId == Guid.Empty)
        {
            throw new ArgumentException("A retry attempt id is required.", nameof(retryAttemptId));
        }

        var initialAttempt = await _dbContext.RetryAttempts
            .AsNoTracking()
            .SingleOrDefaultAsync(attempt => attempt.Id == retryAttemptId, cancellationToken)
            ?? throw new InvalidOperationException("The retry attempt does not exist.");
        if (initialAttempt.ExecutedAt is not null || initialAttempt.ScheduledAt > Now)
        {
            return;
        }

        var claim = await TryClaimRetryAsync(initialAttempt, cancellationToken);
        if (claim is null)
        {
            return;
        }

        using var leaseCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var leaseRenewal = MaintainRetryClaimAsync(
            retryAttemptId,
            claim,
            leaseCancellation);

        try
        {
            await ExecuteClaimedRetryAsync(
                retryAttemptId,
                claim,
                leaseCancellation.Token,
                cancellationToken);
        }
        catch (OperationCanceledException) when (
            leaseCancellation.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            // The claim was lost to another worker; the stale worker must not apply
            // its biller result or mark the retry as executed.
        }
        finally
        {
            leaseCancellation.Cancel();
            try
            {
                await leaseRenewal;
            }
            catch (OperationCanceledException) when (leaseCancellation.IsCancellationRequested)
            {
            }
        }
    }

    private async Task ExecuteClaimedRetryAsync(
        Guid retryAttemptId,
        RetryClaim claim,
        CancellationToken leaseToken,
        CancellationToken cancellationToken)
    {
        _dbContext.ChangeTracker.Clear();
        var attempt = await _dbContext.RetryAttempts
            .SingleAsync(candidate => candidate.Id == retryAttemptId, leaseToken);
        var payment = await LoadPaymentAsync(attempt.PaymentId, leaseToken);
        if (!string.Equals(payment.State, PaymentStates.Unknown, StringComparison.Ordinal))
        {
            await FinishRetryAsync(
                attempt.Id,
                claim.Token,
                "PAYMENT_ALREADY_RESOLVED",
                retryAgain: false,
                leaseToken);
            return;
        }

        BillerDispatchResult result;
        try
        {
            var availability = await ResolveBillerAsync(payment, allowInactive: true, leaseToken);
            var adapter = availability.AdapterKey is null
                ? null
                : _adapterRegistry.Resolve(availability.AdapterKey);
            if (availability.ErrorCode is not null || adapter is null)
            {
                result = BillerDispatchResult.Unknown(
                    availability.ErrorCode ?? "ADAPTER_NOT_CONFIGURED",
                    availability.Error ?? "The biller adapter is unavailable.");
            }
            else
            {
                var request = new BillerDispatchRequest(
                    payment.Id,
                    payment.Reference,
                    payment.ServiceId,
                    availability.AdapterKey!,
                    payment.Amount,
                    payment.Total,
                    Currency,
                    await LoadBillerInputsAsync(payment, leaseToken),
                    payment.ProviderReference);

                if (!await IsRetryClaimOwnerAsync(attempt.Id, claim.Token, leaseToken))
                {
                    return;
                }

                using var timeout = new CancellationTokenSource(_options.BillerTimeout);
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                    leaseToken,
                    timeout.Token);

                try
                {
                    result = await adapter.QueryStatusAsync(request, linked.Token)
                        ?? BillerDispatchResult.Unknown(
                            "BILLER_NO_RESPONSE",
                            "The biller adapter returned no status result.");
                }
                catch (OperationCanceledException) when (
                    timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
                {
                    result = BillerDispatchResult.Unknown(
                        "BILLER_TIMEOUT",
                        $"The biller did not respond within {_options.BillerTimeout.TotalSeconds:0} seconds.");
                }
                catch (OperationCanceledException) when (
                    leaseToken.IsCancellationRequested || cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    result = BillerDispatchResult.Unknown("BILLER_ERROR", exception.Message);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException) when (leaseToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            result = BillerDispatchResult.Unknown("BILLER_RETRY_ERROR", exception.Message);
        }

        if (result.Status == BillerDispatchStatus.Failed && !result.IsDefinitiveFailure)
        {
            result = result with
            {
                Status = BillerDispatchStatus.Unknown,
                ErrorCode = result.ErrorCode ?? "BILLER_FAILURE_UNCONFIRMED",
                Message = result.Message ?? "The provider did not definitively confirm the payment failure."
            };
        }

        if (!await IsRetryClaimOwnerAsync(attempt.Id, claim.Token, leaseToken))
        {
            return;
        }

        var retryDelays = _options.GetRetryDelays();
        var maxRetryAttempts = retryDelays.Count;
        var retriesExhausted = attempt.AttemptNo >= maxRetryAttempts;
        var actor = await _systemActorProvider.GetAsync(leaseToken);
        using var actorScope = _actorScopes.BeginSystemActor(actor.UserId, actor.Role);
        switch (result.Status)
        {
            case BillerDispatchStatus.Succeeded:
                await CompleteAsync(attempt.PaymentId, result, actor, leaseToken);
                break;
            case BillerDispatchStatus.Failed:
                await FailAndRefundAsync(
                    attempt.PaymentId,
                    actor,
                    result.ErrorCode ?? "BILLER_REFUSED",
                    result.Message ?? "The biller refused the payment.",
                    result.RawResponse,
                    leaseToken);
                break;
            case BillerDispatchStatus.Pending:
                await MarkUnknownAsync(
                    attempt.PaymentId,
                    result.ErrorCode ?? "BILLER_PENDING",
                    result.Message ?? "The biller reported that the payment is still pending.",
                    leaseToken,
                    awaitingReconciliation: retriesExhausted,
                    providerReference: result.ProviderReference);
                break;
            case BillerDispatchStatus.Unknown:
                await MarkUnknownAsync(
                    attempt.PaymentId,
                    result.ErrorCode ?? "BILLER_UNKNOWN",
                    result.Message ?? "The biller returned an unknown outcome.",
                    leaseToken,
                    awaitingReconciliation: retriesExhausted,
                    providerReference: result.ProviderReference);
                break;
        }

        var shouldRetryAgain = result.Status is BillerDispatchStatus.Unknown or BillerDispatchStatus.Pending;
        await FinishRetryAsync(
            attempt.Id,
            claim.Token,
            result.ErrorCode ?? result.Status.ToString().ToUpperInvariant(),
            retryAgain: shouldRetryAgain,
            leaseToken);
    }

    public async Task<int> RepairPendingAgentCommissionsAsync(
        CancellationToken cancellationToken = default)
    {
        var pendingPaymentIds = await _dbContext.Payments
            .AsNoTracking()
            .Where(payment => payment.State == PaymentStates.Completed &&
                              payment.AgentId != null &&
                              !_dbContext.AgentCommissions.Any(commission => commission.PaymentId == payment.Id))
            .OrderBy(payment => payment.UpdatedAt)
            .Select(payment => payment.Id)
            .Take(50)
            .ToListAsync(cancellationToken);

        var repaired = 0;
        foreach (var paymentId in pendingPaymentIds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await RepairCompletedOutcomeAsync(paymentId, cancellationToken);
                if (await _dbContext.AgentCommissions
                    .AsNoTracking()
                    .AnyAsync(commission => commission.PaymentId == paymentId, cancellationToken))
                {
                    repaired++;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                _logger.LogWarning(
                    "Pending agent commission recovery failed for payment {PaymentId} ({ExceptionType}).",
                    paymentId,
                    exception.GetType().Name);
            }
        }

        return repaired;
    }

    private async Task ExecuteInitiatedAsync(
        Guid paymentId,
        CancellationToken cancellationToken)
    {
        var payment = await LoadPaymentAsync(paymentId, cancellationToken);
        await EnsureInitiatedHistoryAsync(payment, cancellationToken);

        // A committed ACTIVE hold means funds are already reserved even though the
        // Initiated -> FundsHeld transition did not complete (for example after a
        // crash). The hold is authoritative: reuse the persisted fee/total, repair
        // the state, and resume dispatch without calculating a new fee or holding a
        // second time (a changed fee rule must not move more money).
        var existingHold = await FindHoldAsync(paymentId, cancellationToken);
        if (existingHold is not null)
        {
            if (!IsActiveHold(existingHold.Status))
            {
                throw new InvalidOperationException(
                    $"Payment {payment.Reference} is Initiated but has a {existingHold.Status} " +
                    "wallet hold. The payment cannot be resumed safely and needs manual reconciliation.");
            }

            await TransitionAsync(
                paymentId,
                PaymentState.FundsHeld,
                cancellationToken);

            await ResumeAfterHoldAsync(paymentId, cancellationToken);
            return;
        }

        var availability = await ResolveBillerAsync(payment, allowInactive: false, cancellationToken);
        if (availability.ErrorCode is not null)
        {
            await RejectAsync(paymentId, availability.ErrorCode, availability.Error!, cancellationToken);
            return;
        }

        var adapterKey = availability.AdapterKey!;
        var adapter = _adapterRegistry.Resolve(adapterKey);
        if (adapter is null)
        {
            await RejectAsync(
                paymentId,
                "ADAPTER_NOT_CONFIGURED",
                $"No biller adapter is configured for '{adapterKey}'.",
                cancellationToken);
            return;
        }

        var inputValidationError = await ValidateRequiredBillerInputsAsync(payment, cancellationToken);
        if (inputValidationError is not null)
        {
            await RejectAsync(paymentId, "INVALID_BILLER_INPUTS", inputValidationError, cancellationToken);
            return;
        }

        var fee = await CalculateFeeAsync(payment, cancellationToken);
        if (fee.ErrorCode is not null)
        {
            await RejectAsync(paymentId, fee.ErrorCode, fee.Error!, cancellationToken);
            return;
        }

        await PersistFeeAsync(paymentId, fee.Result!, cancellationToken);

        var actor = await _systemActorProvider.GetAsync(cancellationToken);
        using var actorScope = _actorScopes.BeginSystemActor(actor.UserId, actor.Role);

        if (!await TryHoldFundsAsync(paymentId, actor, cancellationToken))
        {
            return;
        }

        await DispatchFromFundsHeldAsync(paymentId, adapterKey, adapter, actor, cancellationToken);
    }

    private async Task ResumeAfterHoldAsync(
        Guid paymentId,
        CancellationToken cancellationToken)
    {
        var payment = await LoadPaymentAsync(paymentId, cancellationToken);
        var availability = await ResolveBillerAsync(payment, allowInactive: false, cancellationToken);
        var actor = await _systemActorProvider.GetAsync(cancellationToken);
        using var actorScope = _actorScopes.BeginSystemActor(actor.UserId, actor.Role);

        if (availability.ErrorCode is not null || availability.AdapterKey is null)
        {
            // FundsHeld allows only FundsHeld -> SentToBiller. There is no approved
            // FundsHeld -> Failed/Refunded transition, and releasing the hold while the
            // payment stays FundsHeld would leave state and wallet inconsistent. Keep
            // the hold and surface the blocker for retry or reconciliation.
            throw FundsHeldDispatchBlocker(
                payment,
                availability.ErrorCode ?? "ADAPTER_NOT_CONFIGURED",
                availability.Error ?? "The biller is no longer available.");
        }

        var adapter = _adapterRegistry.Resolve(availability.AdapterKey);
        if (adapter is null)
        {
            throw FundsHeldDispatchBlocker(
                payment,
                "ADAPTER_NOT_CONFIGURED",
                $"No biller adapter is configured for '{availability.AdapterKey}'.");
        }

        await DispatchFromFundsHeldAsync(
            paymentId,
            availability.AdapterKey,
            adapter,
            actor,
            cancellationToken);
    }

    private async Task<bool> TryHoldFundsAsync(
        Guid paymentId,
        PaymentSystemActor actor,
        CancellationToken cancellationToken)
    {
        var payment = await LoadPaymentAsync(paymentId, cancellationToken);
        var customerWalletId = await FindCustomerWalletIdForPaymentAsync(paymentId, cancellationToken);

        const int maxAttempts = 3;
        for (var attempt = 1; ; attempt++)
        {
            string? rejectionCode = null;
            string? rejectionMessage = null;

            using (await PaymentConcurrencyGate.AcquireAsync(paymentId, cancellationToken))
            {
                await using var transaction = await BeginPaymentTransactionAsync(cancellationToken);
                try
                {
                    if (transaction is not null && customerWalletId is { } walletId)
                    {
                        await LockWalletForUpdateAsync(walletId, cancellationToken);
                    }

                    await _walletService.HoldFundsAsync(
                        new HoldFundsRequest(
                            payment.CustomerId,
                            payment.Id,
                            actor.UserId,
                            payment.Total,
                            Currency,
                            $"Reserve funds for payment {payment.Reference}."),
                        cancellationToken);

                    await TransitionAsync(
                        paymentId,
                        PaymentState.FundsHeld,
                        cancellationToken);

                    if (transaction is not null)
                    {
                        await transaction.CommitAsync(cancellationToken);
                    }

                    return true;
                }
                catch (InsufficientFundsException exception)
                {
                    await RollbackQuietlyAsync(transaction);
                    rejectionCode = "INSUFFICIENT_FUNDS";
                    rejectionMessage = exception.Message;
                }
                catch (PaymentLimitExceededException exception)
                {
                    await RollbackQuietlyAsync(transaction);
                    rejectionCode = "LIMIT_EXCEEDED";
                    rejectionMessage = exception.Message;
                }
                catch (IdempotencyConflictException exception)
                {
                    await RollbackQuietlyAsync(transaction);
                    rejectionCode = "HOLD_CONFLICT";
                    rejectionMessage = exception.Message;
                }
                catch (Exception exception) when (IsRetryableHoldConcurrencyFailure(exception))
                {
                    await RollbackQuietlyAsync(transaction);
                    if (attempt >= maxAttempts)
                    {
                        if (exception is WalletConcurrencyException)
                        {
                            throw;
                        }

                        throw new WalletConcurrencyException(
                            "The payment hold could not complete after retrying concurrency conflicts.",
                            exception);
                    }

                    await Task.Delay(TimeSpan.FromMilliseconds(attempt * 25), cancellationToken);
                    continue;
                }
                catch (InvalidOperationException exception) when (!IsHoldTransitionAtomicityFailure(exception))
                {
                    // Account blocked, payment state changed, or a limit became invalid
                    // between fraud evaluation and the hold. No money moved.
                    await RollbackQuietlyAsync(transaction);
                    rejectionCode = "HOLD_REJECTED";
                    rejectionMessage = exception.Message;
                }
                catch
                {
                    await RollbackQuietlyAsync(transaction);
                    throw;
                }
            }

            if (rejectionCode is not null)
            {
                await RejectAsync(
                    paymentId,
                    rejectionCode,
                    rejectionMessage!,
                    cancellationToken);
                return false;
            }
        }
    }

    private async Task RollbackQuietlyAsync(IDbContextTransaction? transaction)
    {
        if (transaction is not null)
        {
            try
            {
                await transaction.RollbackAsync(CancellationToken.None);
            }
            catch
            {
                // Transaction may already be rolled back or disposed by SQL Server.
            }
        }

        _dbContext.ChangeTracker.Clear();
    }

    private static bool IsRetryableHoldConcurrencyFailure(Exception exception)
    {
        if (exception is WalletConcurrencyException or DbUpdateConcurrencyException)
        {
            return true;
        }

        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqlException { Number: 1205 })
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsHoldTransitionAtomicityFailure(InvalidOperationException exception) =>
        exception.StackTrace?.Contains(nameof(TransitionAsync), StringComparison.Ordinal) == true;

    private async Task DispatchFromFundsHeldAsync(
        Guid paymentId,
        string adapterKey,
        IPaymentBillerAdapter adapter,
        PaymentSystemActor actor,
        CancellationToken cancellationToken)
    {
        var payment = await LoadPaymentAsync(paymentId, cancellationToken);
        if (!string.Equals(payment.State, PaymentStates.FundsHeld, StringComparison.Ordinal))
        {
            return;
        }

        // Prepare the dispatch request and timeout before the payment claims to have
        // been sent. A failure here leaves the payment in FundsHeld with its hold
        // intact instead of recording SentToBiller for a request that never left.
        var inputs = await LoadBillerInputsAsync(payment, cancellationToken);
        var request = new BillerDispatchRequest(
            payment.Id,
            payment.Reference,
            payment.ServiceId,
            adapterKey,
            payment.Amount,
            payment.Total,
            Currency,
            inputs,
            payment.ProviderReference);

        using var timeout = new CancellationTokenSource(_options.BillerTimeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            timeout.Token);

        await TransitionAsync(
            paymentId,
            PaymentState.SentToBiller,
            cancellationToken);

        BillerDispatchResult? result;
        try
        {
            result = await adapter.SendAsync(request, linked.Token);
        }
        catch (OperationCanceledException) when (
            timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            await MarkUnknownAsync(
                paymentId,
                "BILLER_TIMEOUT",
                $"The biller did not respond within {_options.BillerTimeout.TotalSeconds:0} seconds.",
                CancellationToken.None);
            return;
        }
        catch (OperationCanceledException)
        {
            // The caller cancelled while the request was in flight. The biller may
            // already have received it, so the only safe outcome is Unknown.
            await MarkUnknownAsync(
                paymentId,
                "BILLER_CANCELLED",
                "The biller call was cancelled before its outcome was known.",
                CancellationToken.None);
            return;
        }
        catch (Exception exception)
        {
            await MarkUnknownAsync(
                paymentId,
                "BILLER_ERROR",
                exception.Message,
                CancellationToken.None);
            return;
        }

        if (result is null)
        {
            // A null adapter result is not evidence that the biller received the
            // payment. Keep the hold and reconcile rather than faking a failure.
            await MarkUnknownAsync(
                paymentId,
                "BILLER_NO_RESPONSE",
                "The biller adapter returned no result.",
                CancellationToken.None);
            return;
        }

        switch (result.Status)
        {
            case BillerDispatchStatus.Succeeded:
                await CompleteAsync(paymentId, result, actor, CancellationToken.None);
                break;

            case BillerDispatchStatus.Failed:
                await FailAndRefundAsync(
                    paymentId,
                    actor,
                    result.ErrorCode ?? "BILLER_REFUSED",
                    result.Message ?? "The biller refused the payment.",
                    result.RawResponse,
                    CancellationToken.None);
                break;

            case BillerDispatchStatus.Pending:
                // An asynchronous or batch biller has accepted the payment for later processing.
                // Persist any returned provider reference while keeping the payment in SentToBiller.
                if (!string.IsNullOrWhiteSpace(result.ProviderReference))
                {
                    await PersistProviderReferenceAsync(paymentId, result.ProviderReference, CancellationToken.None);
                }

                break;

            default:
                await MarkUnknownAsync(
                    paymentId,
                    result.ErrorCode ?? "BILLER_UNKNOWN",
                    result.Message ?? "The biller returned an unknown outcome.",
                    CancellationToken.None,
                    providerReference: result.ProviderReference);
                break;
        }
    }

    private async Task CompleteAsync(
        Guid paymentId,
        BillerDispatchResult result,
        PaymentSystemActor actor,
        CancellationToken cancellationToken)
    {
        using var paymentGate = await PaymentConcurrencyGate.AcquireAsync(paymentId, cancellationToken);
        var customerWalletId = await FindCustomerWalletIdForPaymentAsync(paymentId, cancellationToken);
        await using var transaction = await BeginPaymentTransactionAsync(cancellationToken);
        if (customerWalletId is { } walletId)
        {
            await LockWalletForUpdateAsync(walletId, cancellationToken);
        }

        var payment = await LoadPaymentForUpdateAsync(paymentId, cancellationToken);
        if (payment.State is not (PaymentStates.SentToBiller or PaymentStates.Unknown))
        {
            return;
        }

        await TransitionAsync(
            paymentId,
            PaymentState.Completed,
            cancellationToken,
            billerResponse: result.ProviderReference ?? result.Message,
            providerReference: result.ProviderReference);

        await _walletService.ProcessPaymentOutcomeAsync(
            new PaymentOutcomeRequest(
                paymentId,
                actor.UserId,
                PaymentOutcome.ConfirmedSuccess,
                "The biller confirmed the payment."),
            cancellationToken);

        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        await TryProcessAgentCommissionAsync(paymentId, cancellationToken);
    }

    private async Task RepairCompletedOutcomeAsync(
        Guid paymentId,
        CancellationToken cancellationToken)
    {
        var payment = await LoadPaymentAsync(paymentId, cancellationToken);
        var hold = await FindHoldAsync(paymentId, cancellationToken);
        if (hold is null)
        {
            throw new InvalidOperationException(
                $"Completed payment {payment.Reference} has no wallet hold. " +
                "Its captured funds cannot be verified and need manual reconciliation.");
        }

        var actor = await _systemActorProvider.GetAsync(cancellationToken);
        using var actorScope = _actorScopes.BeginSystemActor(actor.UserId, actor.Role);

        if (IsActiveHold(hold.Status))
        {
            // The state transition reached Completed but the capture did not commit.
            // Capture is idempotent by (hold id, ledger type), so a retry is safe.
            await _walletService.ProcessPaymentOutcomeAsync(
                new PaymentOutcomeRequest(
                    paymentId,
                    actor.UserId,
                    PaymentOutcome.ConfirmedSuccess,
                    "Repairing the capture for a completed payment."),
                cancellationToken);
        }
        else if (!string.Equals(hold.Status, "CAPTURED", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Completed payment {payment.Reference} has a {hold.Status} wallet hold. " +
                "The wallet outcome is inconsistent and needs manual reconciliation.");
        }

        // Commission is an idempotent side effect and may also have been missed.
        // Keep the trusted system actor scope active for both capture and commission recovery.
        await TryProcessAgentCommissionAsync(paymentId, cancellationToken);
    }

    private async Task RepairFailedOutcomeAsync(
        Guid paymentId,
        CancellationToken cancellationToken)
    {
        var payment = await LoadPaymentAsync(paymentId, cancellationToken);
        var hold = await FindHoldAsync(paymentId, cancellationToken);
        if (hold is null)
        {
            throw new InvalidOperationException(
                $"Failed payment {payment.Reference} has no wallet hold. " +
                "Its refund cannot be completed and needs manual reconciliation.");
        }

        if (IsActiveHold(hold.Status))
        {
            // The state transition reached Failed but the release did not commit.
            // Release is idempotent by (hold id, ledger type), so a retry is safe.
            var actor = await _systemActorProvider.GetAsync(cancellationToken);
            using var actorScope = _actorScopes.BeginSystemActor(actor.UserId, actor.Role);
            var reason = string.IsNullOrWhiteSpace(payment.RejectionReason)
                ? "The biller refused the payment."
                : payment.RejectionReason;
            await _walletService.ProcessPaymentOutcomeAsync(
                new PaymentOutcomeRequest(
                    paymentId,
                    actor.UserId,
                    PaymentOutcome.ConfirmedFailure,
                    reason),
                cancellationToken);
        }
        else if (!string.Equals(hold.Status, "RELEASED", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Failed payment {payment.Reference} has a {hold.Status} wallet hold. " +
                "Its refund needs manual reconciliation.");
        }

        // A crash can also occur after the release but before Failed -> Refunded.
        await TransitionAsync(
            paymentId,
            PaymentState.Refunded,
            cancellationToken,
            billerResponse: "Held funds released to the customer.");
    }

    private async Task FailAndRefundAsync(
        Guid paymentId,
        PaymentSystemActor actor,
        string errorCode,
        string reason,
        CancellationToken cancellationToken)
    {
        await FailAndRefundAsync(
            paymentId,
            actor,
            errorCode,
            reason,
            rawResponse: null,
            cancellationToken);
    }

    private async Task FailAndRefundAsync(
        Guid paymentId,
        PaymentSystemActor actor,
        string errorCode,
        string reason,
        string? rawResponse,
        CancellationToken cancellationToken)
    {
        using var paymentGate = await PaymentConcurrencyGate.AcquireAsync(paymentId, cancellationToken);
        var customerWalletId = await FindCustomerWalletIdForPaymentAsync(paymentId, cancellationToken);
        await using var transaction = await BeginPaymentTransactionAsync(cancellationToken);
        if (customerWalletId is { } walletId)
        {
            await LockWalletForUpdateAsync(walletId, cancellationToken);
        }

        var payment = await LoadPaymentForUpdateAsync(paymentId, cancellationToken);
        if (payment.State is not (PaymentStates.SentToBiller or PaymentStates.Unknown))
        {
            return;
        }

        await TransitionAsync(
            paymentId,
            PaymentState.Failed,
            cancellationToken,
            billerResponse: rawResponse,
            errorCode: errorCode,
            rejectionReason: reason);

        await _walletService.ProcessPaymentOutcomeAsync(
            new PaymentOutcomeRequest(
                paymentId,
                actor.UserId,
                PaymentOutcome.ConfirmedFailure,
                reason),
            cancellationToken);

        await TransitionAsync(
            paymentId,
            PaymentState.Refunded,
            cancellationToken,
            billerResponse: "Held funds released to the customer.");

        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }
    }

    private async Task MarkUnknownAsync(
        Guid paymentId,
        string errorCode,
        string reason,
        CancellationToken cancellationToken,
        bool awaitingReconciliation = false,
        string? providerReference = null)
    {
        using var paymentGate = await PaymentConcurrencyGate.AcquireAsync(paymentId, cancellationToken);
        await using var transaction = await BeginPaymentTransactionAsync(cancellationToken);
        var payment = await LoadPaymentForUpdateAsync(paymentId, cancellationToken);
        if (payment.State is not (PaymentStates.SentToBiller or PaymentStates.Unknown))
        {
            return;
        }

        var retryDelays = _options.GetRetryDelays();
        if (string.Equals(payment.State, PaymentStates.SentToBiller, StringComparison.Ordinal))
        {
            _dbContext.RetryAttempts.Add(new RetryAttempt
            {
                Id = Guid.NewGuid(),
                PaymentId = paymentId,
                AttemptNo = 1,
                ScheduledAt = Now.Add(retryDelays[0])
            });
        }

        await TransitionAsync(
            paymentId,
            PaymentState.Unknown,
            cancellationToken,
            billerResponse: reason,
            errorCode: errorCode,
            awaitingReconciliation: awaitingReconciliation,
            providerReference: providerReference);

        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }
    }

    private async Task<RetryClaim?> TryClaimRetryAsync(
        RetryAttempt attempt,
        CancellationToken cancellationToken)
    {
        var maxRetryAttempts = _options.GetRetryDelays().Count;
        if (attempt.AttemptNo < 1 || attempt.AttemptNo > maxRetryAttempts)
        {
            throw new InvalidOperationException("The payment retry attempt number is invalid.");
        }

        if (attempt.Result is not null &&
            (!TryParseRetryClaim(attempt.Result, out _, out var currentLeaseUntil) ||
             currentLeaseUntil > _timeProvider.GetUtcNow()))
        {
            return null;
        }

        var claimToken = Guid.NewGuid().ToString("N");
        var claim = new RetryClaim(
            claimToken,
            CreateRetryClaimValue(claimToken, _timeProvider.GetUtcNow().Add(_retryClaimLease)));
        using var paymentGate = await PaymentConcurrencyGate.AcquireAsync(
            attempt.PaymentId,
            cancellationToken);

        if (IsInMemoryProvider())
        {
            var current = await _dbContext.RetryAttempts
                .SingleAsync(candidate => candidate.Id == attempt.Id, cancellationToken);
            if (current.ExecutedAt is not null ||
                current.ScheduledAt > Now ||
                !string.Equals(current.Result, attempt.Result, StringComparison.Ordinal))
            {
                return null;
            }

            current.Result = claim.Value;
            await _dbContext.SaveChangesAsync(cancellationToken);
            return claim;
        }

        var updated = await _dbContext.RetryAttempts
            .Where(candidate => candidate.Id == attempt.Id &&
                                candidate.ExecutedAt == null &&
                                candidate.ScheduledAt <= Now &&
                                candidate.Result == attempt.Result)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(candidate => candidate.Result, claim.Value),
                cancellationToken);
        return updated == 1 ? claim : null;
    }

    private async Task MaintainRetryClaimAsync(
        Guid retryAttemptId,
        RetryClaim claim,
        CancellationTokenSource leaseCancellation)
    {
        try
        {
            while (true)
            {
                var leaseToken = leaseCancellation.Token;
                await Task.Delay(_retryClaimRenewalInterval, _timeProvider, leaseToken);
                var renewedValue = CreateRetryClaimValue(
                    claim.Token,
                    _timeProvider.GetUtcNow().Add(_retryClaimLease));

                using var scope = _scopeFactory.CreateScope();
                var dbContext = scope.ServiceProvider.GetRequiredService<PayLinkDbContext>();
                int updated;
                if (IsInMemoryProvider(dbContext))
                {
                    var attempt = await dbContext.RetryAttempts
                        .SingleAsync(candidate => candidate.Id == retryAttemptId, leaseToken);
                    if (attempt.ExecutedAt is not null ||
                        !IsRetryClaimOwnedBy(attempt.Result, claim.Token, _timeProvider.GetUtcNow()))
                    {
                        leaseCancellation.Cancel();
                        return;
                    }

                    attempt.Result = renewedValue;
                    updated = await dbContext.SaveChangesAsync(leaseToken);
                }
                else
                {
                    updated = await dbContext.RetryAttempts
                        .Where(attempt => attempt.Id == retryAttemptId &&
                                          attempt.ExecutedAt == null &&
                                          attempt.Result == claim.Value)
                        .ExecuteUpdateAsync(
                            setters => setters.SetProperty(attempt => attempt.Result, renewedValue),
                            leaseToken);
                }

                if (updated != 1)
                {
                    leaseCancellation.Cancel();
                    return;
                }

                claim.Value = renewedValue;
            }
        }
        catch
        {
            leaseCancellation.Cancel();
            throw;
        }
    }

    private async Task<bool> IsRetryClaimOwnerAsync(
        Guid retryAttemptId,
        string claimToken,
        CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<PayLinkDbContext>();
        var attempt = await dbContext.RetryAttempts
            .AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.Id == retryAttemptId, cancellationToken);

        return attempt is not null &&
            attempt.ExecutedAt is null &&
            IsRetryClaimOwnedBy(attempt.Result, claimToken, _timeProvider.GetUtcNow());
    }

    private async Task FinishRetryAsync(
        Guid retryAttemptId,
        string claimToken,
        string result,
        bool retryAgain,
        CancellationToken cancellationToken)
    {
        var initial = await _dbContext.RetryAttempts
            .AsNoTracking()
            .SingleAsync(attempt => attempt.Id == retryAttemptId, cancellationToken);

        using var paymentGate = await PaymentConcurrencyGate.AcquireAsync(
            initial.PaymentId,
            cancellationToken);
        await using var transaction = await BeginPaymentTransactionAsync(cancellationToken);
        _dbContext.ChangeTracker.Clear();
        var payment = await LoadPaymentForUpdateAsync(initial.PaymentId, cancellationToken);
        var attempt = await LoadRetryAttemptForUpdateAsync(retryAttemptId, cancellationToken);

        if (attempt.ExecutedAt is not null ||
            !IsRetryClaimOwnedBy(attempt.Result, claimToken, _timeProvider.GetUtcNow()))
        {
            return;
        }

        var retryDelays = _options.GetRetryDelays();
        attempt.ExecutedAt = Now;
        attempt.Result = result;
        if (string.Equals(payment.State, PaymentStates.Unknown, StringComparison.Ordinal))
        {
            if (!retryAgain || attempt.AttemptNo >= retryDelays.Count)
            {
                payment.AwaitingReconciliation = true;
                payment.UpdatedAt = Now;
            }
            else
            {
                var nextAttemptNo = attempt.AttemptNo + 1;
                var nextExists = await _dbContext.RetryAttempts.AnyAsync(
                    candidate => candidate.PaymentId == payment.Id &&
                                 candidate.AttemptNo == nextAttemptNo,
                    cancellationToken);
                if (!nextExists)
                {
                    _dbContext.RetryAttempts.Add(new RetryAttempt
                    {
                        Id = Guid.NewGuid(),
                        PaymentId = payment.Id,
                        AttemptNo = nextAttemptNo,
                        ScheduledAt = Now.Add(retryDelays[attempt.AttemptNo])
                    });
                }
            }
        }

        await _dbContext.SaveChangesAsync(cancellationToken);
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }
    }

    private async Task<RetryAttempt> LoadRetryAttemptForUpdateAsync(
        Guid retryAttemptId,
        CancellationToken cancellationToken)
    {
        if (IsInMemoryProvider())
        {
            return await _dbContext.RetryAttempts
                .SingleAsync(attempt => attempt.Id == retryAttemptId, cancellationToken);
        }

        return await _dbContext.RetryAttempts
            .FromSqlInterpolated(
                $"SELECT * FROM [RETRY_ATTEMPTS] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {retryAttemptId}")
            .SingleAsync(cancellationToken);
    }

    private Task<IDbContextTransaction?> BeginPaymentTransactionAsync(
        CancellationToken cancellationToken)
    {
        if (IsInMemoryProvider() || _dbContext.Database.CurrentTransaction is not null)
        {
            return Task.FromResult<IDbContextTransaction?>(null);
        }

        return BeginTransactionAsync(cancellationToken);

        async Task<IDbContextTransaction?> BeginTransactionAsync(CancellationToken token) =>
            await _dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);
    }

    private async Task<Payment> LoadPaymentForUpdateAsync(
        Guid paymentId,
        CancellationToken cancellationToken)
    {
        if (IsInMemoryProvider())
        {
            return await _dbContext.Payments
                .SingleAsync(candidate => candidate.Id == paymentId, cancellationToken);
        }

        return await _dbContext.Payments
            .FromSqlInterpolated(
                $"SELECT * FROM [PAYMENTS] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {paymentId}")
            .SingleAsync(cancellationToken);
    }

    private async Task TryProcessAgentCommissionAsync(
        Guid paymentId,
        CancellationToken cancellationToken)
    {
        var payment = await LoadPaymentAsync(paymentId, cancellationToken);
        if (payment.AgentId is null)
        {
            return;
        }

        try
        {
            await _feesService.ProcessAgentCommissionAsync(paymentId, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The payment is already Completed and its hold is captured. Commission
            // is an idempotent, separately retriable side effect; it must not turn a
            // successful biller outcome into a failed payment request. Log sanitized
            // diagnostics so failures remain visible and recoverable.
            _logger.LogWarning(
                "Agent commission processing failed for completed payment {PaymentId} ({ExceptionType}); will retry asynchronously.",
                paymentId,
                exception.GetType().Name);
        }
    }

    private async Task RejectAsync(
        Guid paymentId,
        string errorCode,
        string reason,
        CancellationToken cancellationToken)
    {
        var payment = await _dbContext.Payments
            .SingleAsync(candidate => candidate.Id == paymentId, cancellationToken);

        if (!string.Equals(payment.State, PaymentStates.Initiated, StringComparison.Ordinal))
        {
            Detach(payment);
            return;
        }

        var fromState = payment.State;
        payment.TransitionTo(PaymentState.Rejected);
        payment.RejectionReason = $"{errorCode}: {reason}";
        payment.UpdatedAt = Now;

        AddHistory(payment.Id, fromState, PaymentState.Rejected, null, errorCode);
        await _dbContext.SaveChangesAsync(cancellationToken);
        Detach(payment);
    }

    private async Task TransitionAsync(
        Guid paymentId,
        PaymentState next,
        CancellationToken cancellationToken,
        string? billerResponse = null,
        string? errorCode = null,
        string? rejectionReason = null,
        bool? awaitingReconciliation = null,
        string? providerReference = null)
    {
        var payment = await _dbContext.Payments
            .SingleAsync(candidate => candidate.Id == paymentId, cancellationToken);

        var target = next.ToString();
        if (string.Equals(payment.State, target, StringComparison.Ordinal))
        {
            var modified = false;
            if (awaitingReconciliation is { } sameStateReconciliation &&
                payment.AwaitingReconciliation != sameStateReconciliation)
            {
                payment.AwaitingReconciliation = sameStateReconciliation;
                modified = true;
            }

            if (!string.IsNullOrWhiteSpace(providerReference) &&
                string.IsNullOrWhiteSpace(payment.ProviderReference))
            {
                payment.ProviderReference = providerReference.Trim();
                modified = true;
            }

            if (modified)
            {
                payment.UpdatedAt = Now;
                await _dbContext.SaveChangesAsync(cancellationToken);
            }

            Detach(payment);
            return;
        }

        var fromState = payment.State;
        payment.TransitionTo(next);
        payment.UpdatedAt = Now;

        if (rejectionReason is not null)
        {
            payment.RejectionReason = rejectionReason;
        }

        if (awaitingReconciliation is { } reconciliation)
        {
            payment.AwaitingReconciliation = reconciliation;
        }

        if (!string.IsNullOrWhiteSpace(providerReference))
        {
            payment.ProviderReference = providerReference.Trim();
        }

        AddHistory(payment.Id, fromState, next, billerResponse, errorCode);
        await _dbContext.SaveChangesAsync(cancellationToken);
        Detach(payment);
    }

    private async Task PersistProviderReferenceAsync(
        Guid paymentId,
        string providerReference,
        CancellationToken cancellationToken)
    {
        var payment = await _dbContext.Payments
            .SingleAsync(candidate => candidate.Id == paymentId, cancellationToken);
        if (!string.IsNullOrWhiteSpace(providerReference))
        {
            payment.ProviderReference = providerReference.Trim();
            payment.UpdatedAt = Now;
            await _dbContext.SaveChangesAsync(cancellationToken);
        }

        Detach(payment);
    }

    private async Task<Guid?> FindCustomerWalletIdForPaymentAsync(
        Guid paymentId,
        CancellationToken cancellationToken) =>
        await (
            from payment in _dbContext.Payments.AsNoTracking()
            join wallet in _dbContext.Wallets.AsNoTracking()
                on payment.CustomerId equals wallet.OwnerUserId
            where payment.Id == paymentId && wallet.OwnerType == "CUSTOMER"
            select (Guid?)wallet.Id)
            .SingleOrDefaultAsync(cancellationToken);

    private async Task LockWalletForUpdateAsync(
        Guid walletId,
        CancellationToken cancellationToken)
    {
        if (IsInMemoryProvider())
        {
            return;
        }

        await _dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT TOP(1) 1 FROM [WALLETS] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {walletId}",
            cancellationToken);
    }

    private async Task EnsureInitiatedHistoryAsync(
        Payment payment,
        CancellationToken cancellationToken)
    {
        var hasHistory = await _dbContext.PaymentHistoryEvents
            .AnyAsync(history => history.PaymentId == payment.Id, cancellationToken);
        if (hasHistory)
        {
            return;
        }

        AddHistory(payment.Id, string.Empty, PaymentState.Initiated, null, null);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    private void AddHistory(
        Guid paymentId,
        string fromState,
        PaymentState toState,
        string? billerResponse,
        string? errorCode)
    {
        _dbContext.PaymentHistoryEvents.Add(new PaymentHistoryEvent
        {
            Id = Guid.NewGuid(),
            PaymentId = paymentId,
            FromState = fromState,
            ToState = toState.ToString(),
            At = Now,
            BillerResponse = billerResponse,
            ErrorCode = errorCode
        });
    }

    private async Task PersistFeeAsync(
        Guid paymentId,
        FeeCalculationResult fee,
        CancellationToken cancellationToken)
    {
        var payment = await _dbContext.Payments
            .SingleAsync(candidate => candidate.Id == paymentId, cancellationToken);

        payment.Fee = fee.Fee;
        payment.Total = payment.Amount + fee.Fee;
        payment.UpdatedAt = Now;

        await _dbContext.SaveChangesAsync(cancellationToken);
        Detach(payment);
    }

    private async Task<BillerAvailability> ResolveBillerAsync(
        Payment payment,
        bool allowInactive,
        CancellationToken cancellationToken)
    {
        var service = await _dbContext.BillerServices
            .AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.Id == payment.ServiceId, cancellationToken);

        if (service is null)
        {
            return BillerAvailability.Failure(
                "BILLER_SERVICE_NOT_FOUND",
                "The biller service does not exist.",
                null);
        }

        if (!allowInactive && !IsActive(service.Status))
        {
            return BillerAvailability.Failure(
                "BILLER_UNAVAILABLE",
                "The biller service is unavailable.",
                null);
        }

        var biller = await _dbContext.Billers
            .AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.Id == service.BillerId, cancellationToken);

        if (biller is null)
        {
            return BillerAvailability.Failure(
                "BILLER_NOT_FOUND",
                "The biller does not exist.",
                null);
        }

        if (!allowInactive && !IsActive(biller.Status))
        {
            return BillerAvailability.Failure(
                "BILLER_UNAVAILABLE",
                "The biller is unavailable.",
                null);
        }

        if (service.MinAmount < 0m || service.MaxAmount < service.MinAmount)
        {
            return BillerAvailability.Failure(
                "BILLER_CONFIGURATION_INVALID",
                "The biller service has invalid amount limits.",
                null);
        }

        var minimum = payment.MaxAmountSnapshot > 0m || payment.MinAmountSnapshot > 0m
            ? payment.MinAmountSnapshot
            : service.MinAmount;
        var maximum = payment.MaxAmountSnapshot > 0m
            ? payment.MaxAmountSnapshot
            : service.MaxAmount;

        if (payment.Amount < minimum || payment.Amount > maximum)
        {
            return BillerAvailability.Failure(
                "AMOUNT_OUT_OF_RANGE",
                "The payment amount is outside the biller service limits.",
                null);
        }

        if (string.IsNullOrWhiteSpace(biller.AdapterKey))
        {
            return BillerAvailability.Failure(
                "ADAPTER_NOT_CONFIGURED",
                "The biller has no configured adapter.",
                null);
        }

        return new BillerAvailability(
            biller.AdapterKey.Trim(),
            null,
            null);
    }

    private async Task<FeeOutcome> CalculateFeeAsync(
        Payment payment,
        CancellationToken cancellationToken)
    {
        try
        {
            if (payment.InquiryId is { } inquiryId)
            {
                var inquiry = await _dbContext.BillInquiries
                    .AsNoTracking()
                    .SingleOrDefaultAsync(item => item.Id == inquiryId, cancellationToken)
                    ?? throw new InvalidOperationException("The persisted bill inquiry does not exist.");

                if (inquiry.CustomerId != payment.CustomerId ||
                    inquiry.ServiceId != payment.ServiceId ||
                    inquiry.AmountDue != payment.Amount ||
                    inquiry.ExpiresAtUtc <= Now ||
                    inquiry.Fee < 0m ||
                    inquiry.Total != inquiry.AmountDue + inquiry.Fee)
                {
                    throw new InvalidOperationException("The persisted bill inquiry is invalid or expired.");
                }

                return new FeeOutcome(
                    new FeeCalculationResult(
                        inquiry.ServiceId,
                        inquiry.AmountDue,
                        inquiry.Fee,
                        "EGP",
                        Guid.Empty,
                        null),
                    null,
                    null);
            }

            var fee = await _feesService.CalculateFeeAsync(
                new FeeCalculationRequest(payment.ServiceId, payment.Amount),
                cancellationToken);
            return new FeeOutcome(fee, null, null);
        }
        catch (ArgumentException exception)
        {
            return new FeeOutcome(null, "FEE_REJECTED", exception.Message);
        }
        catch (InvalidOperationException exception)
        {
            return new FeeOutcome(null, "FEE_REJECTED", exception.Message);
        }
    }

    private async Task<string?> ValidateRequiredBillerInputsAsync(
        Payment payment,
        CancellationToken cancellationToken)
    {
        IReadOnlyDictionary<string, string> inputs;
        try
        {
            inputs = await LoadBillerInputsAsync(payment, cancellationToken);
        }
        catch (ArgumentException exception)
        {
            return exception.Message;
        }

        var requiredFields = await _dbContext.RequiredFields
            .AsNoTracking()
            .Where(field => field.ServiceId == payment.ServiceId)
            .ToListAsync(cancellationToken);
        if (requiredFields.Count == 0)
        {
            return null;
        }

        var errors = _inputValidator.Validate(
            requiredFields,
            new Dictionary<string, string>(inputs, StringComparer.Ordinal));
        return errors.Count == 0 ? null : string.Join(" ", errors);
    }

    private async Task<IReadOnlyDictionary<string, string>> LoadBillerInputsAsync(
        Payment payment,
        CancellationToken cancellationToken)
    {
        var merged = new Dictionary<string, string>(StringComparer.Ordinal);

        if (payment.InquiryId is { } inquiryId)
        {
            var fieldValues = await _dbContext.BillInquiries
                .AsNoTracking()
                .Where(inquiry => inquiry.Id == inquiryId)
                .Select(inquiry => inquiry.FieldValues)
                .SingleOrDefaultAsync(cancellationToken);

            foreach (var pair in ParseFieldValues(fieldValues))
            {
                MergeValidatedInput(merged, pair.Key, pair.Value);
            }
        }

        if (!string.IsNullOrWhiteSpace(payment.BillerInputsJson))
        {
            foreach (var pair in ParseFieldValues(payment.BillerInputsJson))
            {
                MergeValidatedInput(merged, pair.Key, pair.Value);
            }
        }

        return merged;
    }

    private static void MergeValidatedInput(
        IDictionary<string, string> merged,
        string key,
        string value)
    {
        var normalizedKey = (key ?? string.Empty).Trim();
        var normalizedValue = (value ?? string.Empty).Trim();
        if (normalizedKey.Length == 0)
        {
            return;
        }

        if (merged.TryGetValue(normalizedKey, out var existing) &&
            !string.Equals(existing, normalizedValue, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"The biller input '{normalizedKey}' does not match the persisted inquiry.");
        }

        merged[normalizedKey] = normalizedValue;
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

    private async Task<FundsHold?> FindHoldAsync(
        Guid paymentId,
        CancellationToken cancellationToken) =>
        await _dbContext.FundsHolds
            .AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.PaymentId == paymentId, cancellationToken);

    private static InvalidOperationException FundsHeldDispatchBlocker(
        Payment payment,
        string errorCode,
        string reason) =>
        new(
            $"Payment {payment.Reference} is FundsHeld and its funds remain reserved, but it " +
            $"cannot be dispatched ({errorCode}: {reason}). The state diagram allows only " +
            "FundsHeld -> SentToBiller, so the hold is retained for retry or reconciliation.");

    private async Task<Payment> LoadPaymentAsync(
        Guid paymentId,
        CancellationToken cancellationToken) =>
        await _dbContext.Payments
            .AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.Id == paymentId, cancellationToken)
        ?? throw new InvalidOperationException("The payment does not exist.");

    private void Detach(Payment payment) =>
        _dbContext.Entry(payment).State = EntityState.Detached;

    private DateTime Now => _timeProvider.GetUtcNow().UtcDateTime;

    private bool IsInMemoryProvider() =>
        IsInMemoryProvider(_dbContext);

    private static bool IsInMemoryProvider(PayLinkDbContext dbContext) =>
        string.Equals(
            dbContext.Database.ProviderName,
            "Microsoft.EntityFrameworkCore.InMemory",
            StringComparison.Ordinal);

    private static string CreateRetryClaimValue(string token, DateTimeOffset leaseUntil) =>
        $"CLAIMED:{token}:{leaseUntil.UtcDateTime.Ticks.ToString(CultureInfo.InvariantCulture)}";

    private static bool IsRetryClaimOwnedBy(
        string? value,
        string token,
        DateTimeOffset now) =>
        TryParseRetryClaim(value, out var currentToken, out var leaseUntil) &&
        string.Equals(currentToken, token, StringComparison.Ordinal) &&
        leaseUntil > now;

    private static bool TryParseRetryClaim(
        string? value,
        out string token,
        out DateTimeOffset leaseUntil)
    {
        token = string.Empty;
        leaseUntil = default;
        const string prefix = "CLAIMED:";
        if (value is null || !value.StartsWith(prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var claimParts = value[prefix.Length..].Split(':', 2);
        if (claimParts.Length == 2 &&
            long.TryParse(
                claimParts[1],
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var leaseTicks))
        {
            try
            {
                token = claimParts[0];
                leaseUntil = new DateTimeOffset(leaseTicks, TimeSpan.Zero);
                return token.Length > 0;
            }
            catch (ArgumentOutOfRangeException)
            {
                return false;
            }
        }

        // Claims written by the previous version had only a timestamp. Treat
        // them as a lease during rolling deployment, but never as a new owner.
        if (DateTimeOffset.TryParse(
                value[prefix.Length..],
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out var claimedAt))
        {
            token = "legacy";
            leaseUntil = claimedAt.Add(DefaultRetryClaimLease);
            return true;
        }

        return false;
    }

    private static bool IsActive(string status) =>
        string.Equals(status, "ACTIVE", StringComparison.OrdinalIgnoreCase)
        || string.Equals(status, "ENABLED", StringComparison.OrdinalIgnoreCase);

    private static bool IsActiveHold(string status) =>
        string.Equals(status, "ACTIVE", StringComparison.OrdinalIgnoreCase);

    private sealed record BillerAvailability(
        string? AdapterKey,
        string? ErrorCode,
        string? Error)
    {
        public static BillerAvailability Failure(
            string errorCode,
            string error,
            string? adapterKey) =>
            new(adapterKey, errorCode, error);
    }

    private sealed record FeeOutcome(
        FeeCalculationResult? Result,
        string? ErrorCode,
        string? Error);

    private sealed class RetryClaim(string token, string value)
    {
        public string Token { get; } = token;

        public string Value { get; set; } = value;
    }
}
