using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PayLink.Api.Data;
using PayLink.Api.Modules.AccountsAndWallet.Application.DTOs;
using PayLink.Api.Modules.AccountsAndWallet.Application.Interfaces;
using PayLink.Api.Modules.AccountsAndWallet.Domain;
using PayLink.Api.Modules.FeesAndCommissions.Application.Interfaces;
using PayLink.Api.Modules.Payments.Application.Interfaces;
using PayLink.Api.Modules.Payments.Domain;
using PayLink.Api.Modules.Payments.Infrastructure;

namespace PayLink.Api.Modules.Payments.Application.Services;

public sealed class PaymentReconciliationSettlementService : IPaymentReconciliationSettlementService
{
    private readonly PayLinkDbContext _dbContext;
    private readonly IAccountsAndWalletService _walletService;
    private readonly IFeesAndCommissionsService _feesService;
    private readonly IPaymentSystemActorProvider _systemActorProvider;
    private readonly IPaymentActorScopeFactory _actorScopes;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<PaymentReconciliationSettlementService> _logger;

    public PaymentReconciliationSettlementService(
        PayLinkDbContext dbContext,
        IAccountsAndWalletService walletService,
        IFeesAndCommissionsService feesService,
        IPaymentSystemActorProvider systemActorProvider,
        IPaymentActorScopeFactory actorScopes,
        TimeProvider? timeProvider = null,
        ILogger<PaymentReconciliationSettlementService>? logger = null)
    {
        _dbContext = dbContext;
        _walletService = walletService;
        _feesService = feesService;
        _systemActorProvider = systemActorProvider;
        _actorScopes = actorScopes;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger ?? NullLogger<PaymentReconciliationSettlementService>.Instance;
    }

    public async Task<ReconciliationSettlementOutcome> ResolveUnknownAsCompletedAsync(
        Guid paymentId,
        decimal settlementAmount,
        string? providerReference,
        Guid settlementFileId,
        Guid reportId,
        CancellationToken cancellationToken = default)
    {
        var customerId = await _dbContext.Payments
            .AsNoTracking()
            .Where(item => item.Id == paymentId)
            .Select(item => (Guid?)item.CustomerId)
            .SingleOrDefaultAsync(cancellationToken);

        if (customerId is null)
        {
            return new ReconciliationSettlementOutcome(false, "NOT_FOUND", "Payment not found.");
        }

        var customerWalletId = await _dbContext.Wallets
            .AsNoTracking()
            .Where(wallet => wallet.OwnerUserId == customerId.Value && wallet.OwnerType == "CUSTOMER")
            .Select(wallet => (Guid?)wallet.Id)
            .SingleOrDefaultAsync(cancellationToken);

        var processAgentCommission = false;
        ReconciliationSettlementOutcome outcome;

        using (await PaymentConcurrencyGate.AcquireAsync(paymentId, cancellationToken))
        {
            await using var transaction = await BeginTransactionAsync(cancellationToken);
            if (customerWalletId is { } walletId)
            {
                await LockWalletForUpdateAsync(walletId, cancellationToken);
            }

            var payment = await LoadPaymentForUpdateAsync(paymentId, cancellationToken);
            if (payment is null)
            {
                await CommitIfOpenAsync(transaction, cancellationToken);
                return new ReconciliationSettlementOutcome(false, "NOT_FOUND", "Payment not found.");
            }

            if (!string.Equals(payment.State, PaymentStates.Unknown, StringComparison.Ordinal))
            {
                await CommitIfOpenAsync(transaction, cancellationToken);
                return new ReconciliationSettlementOutcome(
                    false,
                    payment.State,
                    $"Payment is already in state '{payment.State}' and was not modified by reconciliation.");
            }

            if (settlementAmount != payment.Amount)
            {
                await CommitIfOpenAsync(transaction, cancellationToken);
                return new ReconciliationSettlementOutcome(
                    false,
                    payment.State,
                    "Settlement amount does not match the persisted payment amount; funds remain held for support review.");
            }

            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var actor = await _systemActorProvider.GetAsync(cancellationToken);
            var previousState = payment.State;

            payment.Complete();
            payment.AwaitingReconciliation = false;
            if (!string.IsNullOrWhiteSpace(providerReference) && string.IsNullOrWhiteSpace(payment.ProviderReference))
            {
                payment.ProviderReference = providerReference.Trim();
            }

            payment.UpdatedAt = now;
            AddHistory(
                payment.Id,
                previousState,
                PaymentStates.Completed,
                $"Confirmed by settlement file {settlementFileId:D}.",
                null,
                now);
            await _dbContext.SaveChangesAsync(cancellationToken);

            using (_actorScopes.BeginSystemActor(actor.UserId, actor.Role))
            {
                await _walletService.ProcessPaymentOutcomeAsync(
                    new PaymentOutcomeRequest(
                        payment.Id,
                        actor.UserId,
                        PaymentOutcome.ConfirmedSuccess,
                        $"Reconciliation confirmed payment via settlement file {settlementFileId:D}."),
                    cancellationToken);
            }

            await CancelPendingRetriesAsync(payment.Id, now, cancellationToken);
            _dbContext.AuditLogEntries.Add(new AuditLogEntry
            {
                Id = Guid.NewGuid(),
                ActorUserId = actor.UserId,
                ActorType = "SYSTEM",
                Action = "ReconciliationPaymentCompleted",
                EntityType = "Payment",
                EntityId = payment.Id,
                Why = "The biller's non-resubmitting status query confirmed an Unknown payment succeeded.",
                OldValue = previousState,
                NewValue = JsonSerializer.Serialize(new
                {
                    State = payment.State,
                    SettlementFileId = settlementFileId,
                    ReportId = reportId,
                    EvidenceSource = "BILLER_STATUS_QUERY",
                    ProviderStatus = "SUCCEEDED",
                    Amount = payment.Amount,
                    Fee = payment.Fee,
                    Total = payment.Total,
                    ProviderReference = payment.ProviderReference
                }),
                At = now
            });

            await _dbContext.SaveChangesAsync(cancellationToken);
            await CommitIfOpenAsync(transaction, cancellationToken);

            processAgentCommission = payment.AgentId.HasValue;
            outcome = new ReconciliationSettlementOutcome(
                true,
                payment.State,
                "Unknown payment completed and held funds captured via reconciliation.");
        }

        // Isolate agent commission processing outside the customer capture transaction
        // so commission failure never rolls back a confirmed customer payment; PaymentRetryWorker
        // durably recovers pending agent commissions.
        if (processAgentCommission)
        {
            await TryProcessAgentCommissionAsync(paymentId, cancellationToken);
        }

        return outcome;
    }

    public async Task<ReconciliationSettlementOutcome> ResolveUnknownAsFailedAsync(
        Guid paymentId,
        string reason,
        string errorCode,
        Guid settlementFileId,
        Guid reportId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException("A failure reason is required to refund an Unknown payment.", nameof(reason));
        }

        var customerId = await _dbContext.Payments
            .AsNoTracking()
            .Where(item => item.Id == paymentId)
            .Select(item => (Guid?)item.CustomerId)
            .SingleOrDefaultAsync(cancellationToken);

        if (customerId is null)
        {
            return new ReconciliationSettlementOutcome(false, "NOT_FOUND", "Payment not found.");
        }

        var customerWalletId = await _dbContext.Wallets
            .AsNoTracking()
            .Where(wallet => wallet.OwnerUserId == customerId.Value && wallet.OwnerType == "CUSTOMER")
            .Select(wallet => (Guid?)wallet.Id)
            .SingleOrDefaultAsync(cancellationToken);

        using (await PaymentConcurrencyGate.AcquireAsync(paymentId, cancellationToken))
        {
            await using var transaction = await BeginTransactionAsync(cancellationToken);
            if (customerWalletId is { } walletId)
            {
                await LockWalletForUpdateAsync(walletId, cancellationToken);
            }

            var payment = await LoadPaymentForUpdateAsync(paymentId, cancellationToken);
            if (payment is null)
            {
                await CommitIfOpenAsync(transaction, cancellationToken);
                return new ReconciliationSettlementOutcome(false, "NOT_FOUND", "Payment not found.");
            }

            if (!string.Equals(payment.State, PaymentStates.Unknown, StringComparison.Ordinal))
            {
                await CommitIfOpenAsync(transaction, cancellationToken);
                return new ReconciliationSettlementOutcome(
                    false,
                    payment.State,
                    $"Payment is already in state '{payment.State}' and was not modified by reconciliation.");
            }

            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var actor = await _systemActorProvider.GetAsync(cancellationToken);
            var previousState = payment.State;
            var normalizedReason = reason.Trim();
            var normalizedErrorCode = string.IsNullOrWhiteSpace(errorCode)
                ? "RECONCILIATION_CONFIRMED_NONPAYMENT"
                : errorCode.Trim();

            payment.Fail(normalizedReason);
            payment.AwaitingReconciliation = false;
            payment.UpdatedAt = now;
            AddHistory(
                payment.Id,
                previousState,
                PaymentStates.Failed,
                normalizedReason,
                normalizedErrorCode,
                now);
            await _dbContext.SaveChangesAsync(cancellationToken);

            using (_actorScopes.BeginSystemActor(actor.UserId, actor.Role))
            {
                await _walletService.ProcessPaymentOutcomeAsync(
                    new PaymentOutcomeRequest(
                        payment.Id,
                        actor.UserId,
                        PaymentOutcome.ConfirmedFailure,
                        normalizedReason),
                    cancellationToken);
            }

            var failedState = payment.State;
            payment.Refund();
            payment.UpdatedAt = _timeProvider.GetUtcNow().UtcDateTime;
            AddHistory(
                payment.Id,
                failedState,
                PaymentStates.Refunded,
                "Held funds released to customer after reconciliation confirmed nonpayment.",
                null,
                payment.UpdatedAt);

            await CancelPendingRetriesAsync(payment.Id, now, cancellationToken);
            _dbContext.AuditLogEntries.Add(new AuditLogEntry
            {
                Id = Guid.NewGuid(),
                ActorUserId = actor.UserId,
                ActorType = "SYSTEM",
                Action = "ReconciliationPaymentRefunded",
                EntityType = "Payment",
                EntityId = payment.Id,
                Why = normalizedReason,
                OldValue = previousState,
                NewValue = JsonSerializer.Serialize(new
                {
                    State = payment.State,
                    SettlementFileId = settlementFileId,
                    ReportId = reportId,
                    EvidenceSource = "BILLER_STATUS_QUERY",
                    ProviderStatus = "FAILED",
                    ErrorCode = normalizedErrorCode,
                    TotalReleased = payment.Total
                }),
                At = payment.UpdatedAt
            });

            await _dbContext.SaveChangesAsync(cancellationToken);
            await CommitIfOpenAsync(transaction, cancellationToken);

            return new ReconciliationSettlementOutcome(
                true,
                payment.State,
                "Unknown payment failed and held funds released via reconciliation.");
        }
    }

    private async Task TryProcessAgentCommissionAsync(
        Guid paymentId,
        CancellationToken cancellationToken)
    {
        try
        {
            var actor = await _systemActorProvider.GetAsync(cancellationToken);
            using (_actorScopes.BeginSystemActor(actor.UserId, actor.Role))
            {
                await _feesService.ProcessAgentCommissionAsync(paymentId, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.LogWarning(
                exception,
                "Agent commission processing deferred after reconciliation completed payment {PaymentId}; retry worker will recover it.",
                paymentId);
        }
    }

    private async Task CancelPendingRetriesAsync(
        Guid paymentId,
        DateTime now,
        CancellationToken cancellationToken)
    {
        var pendingRetries = await _dbContext.RetryAttempts
            .Where(attempt => attempt.PaymentId == paymentId && attempt.ExecutedAt == null)
            .ToListAsync(cancellationToken);

        foreach (var attempt in pendingRetries)
        {
            attempt.ExecutedAt = now;
            attempt.Result = "CancelledByReconciliation";
        }
    }

    private void AddHistory(
        Guid paymentId,
        string fromState,
        string toState,
        string? billerResponse,
        string? errorCode,
        DateTime at)
    {
        _dbContext.PaymentHistoryEvents.Add(new PaymentHistoryEvent
        {
            Id = Guid.NewGuid(),
            PaymentId = paymentId,
            FromState = fromState,
            ToState = toState,
            At = at,
            BillerResponse = billerResponse,
            ErrorCode = errorCode
        });
    }

    private async Task<IDbContextTransaction?> BeginTransactionAsync(CancellationToken cancellationToken)
    {
        if (!_dbContext.Database.IsRelational() || _dbContext.Database.CurrentTransaction is not null)
        {
            return null;
        }

        return await _dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
    }

    private static async Task CommitIfOpenAsync(
        IDbContextTransaction? transaction,
        CancellationToken cancellationToken)
    {
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }
    }

    private async Task LockWalletForUpdateAsync(Guid walletId, CancellationToken cancellationToken)
    {
        if (!_dbContext.Database.IsSqlServer())
        {
            return;
        }

        await _dbContext.Wallets
            .FromSqlInterpolated(
                $"SELECT * FROM [WALLETS] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {walletId}")
            .AsNoTracking()
            .Select(wallet => wallet.Id)
            .SingleOrDefaultAsync(cancellationToken);
    }

    private async Task<Payment?> LoadPaymentForUpdateAsync(Guid paymentId, CancellationToken cancellationToken)
    {
        if (_dbContext.Database.IsSqlServer())
        {
            return await _dbContext.Payments
                .FromSqlInterpolated(
                    $"SELECT * FROM [PAYMENTS] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {paymentId}")
                .SingleOrDefaultAsync(cancellationToken);
        }

        return await _dbContext.Payments.SingleOrDefaultAsync(item => item.Id == paymentId, cancellationToken);
    }
}
