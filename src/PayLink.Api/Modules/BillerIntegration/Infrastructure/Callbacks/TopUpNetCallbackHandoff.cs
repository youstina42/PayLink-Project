using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using PayLink.Api.Data;
using PayLink.Api.Modules.AccountsAndWallet.Application.DTOs;
using PayLink.Api.Modules.AccountsAndWallet.Application.Interfaces;
using PayLink.Api.Modules.AccountsAndWallet.Domain;
using PayLink.Api.Modules.BillerIntegration.Application.DTOs;
using PayLink.Api.Modules.BillerIntegration.Application.Interfaces;
using PayLink.Api.Modules.FeesAndCommissions.Application.Interfaces;
using PayLink.Api.Modules.Payments.Application.Interfaces;
using PayLink.Api.Modules.Payments.Domain;
using PayLink.Api.Modules.Payments.Infrastructure;

namespace PayLink.Api.Modules.BillerIntegration.Infrastructure.Callbacks;

public sealed class TopUpNetCallbackHandoff(
    PayLinkDbContext dbContext,
    IAccountsAndWalletService walletService,
    IPaymentSystemActorProvider systemActorProvider,
    IPaymentActorScopeFactory actorScopes,
    IFeesAndCommissionsService feesService,
    TimeProvider timeProvider,
    ILogger<TopUpNetCallbackHandoff> logger) : ITopUpNetCallbackHandoff
{
    private static readonly KeyedConcurrencyGate<string> UnknownCallbackEventGate = new(StringComparer.Ordinal);

    public async Task HandoffAsync(
        NormalizedBillerCallback callback,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(callback);

        var target = await (
            from candidate in dbContext.Payments.AsNoTracking()
            join service in dbContext.BillerServices.AsNoTracking()
                on candidate.ServiceId equals service.Id
            join biller in dbContext.Billers.AsNoTracking()
                on service.BillerId equals biller.Id
            where candidate.Reference == callback.ClientReference
            select new { candidate.Id, candidate.CustomerId, biller.AdapterKey })
            .SingleOrDefaultAsync(cancellationToken);

        if (target is null)
        {
            await RecordUnknownReferenceCallbackAsync(callback, cancellationToken);
            return;
        }

        if (!string.Equals(target.AdapterKey, "topupnet", StringComparison.OrdinalIgnoreCase))
        {
            await RecordAdapterMismatchCallbackAsync(target.Id, callback, cancellationToken);
            return;
        }

        var customerWalletId = await dbContext.Wallets
            .AsNoTracking()
            .Where(wallet => wallet.OwnerUserId == target.CustomerId && wallet.OwnerType == "CUSTOMER")
            .Select(wallet => (Guid?)wallet.Id)
            .SingleOrDefaultAsync(cancellationToken);

        var processAgentCommission = false;
        using (await PaymentConcurrencyGate.AcquireAsync(target.Id, cancellationToken))
        {
            await using var transaction = await BeginTransactionAsync(cancellationToken);
            try
            {
                if (customerWalletId is { } walletId)
                {
                    await LockWalletForUpdateAsync(walletId, cancellationToken);
                }

                var payment = await LoadPaymentForUpdateAsync(target.Id, cancellationToken);

                if (await dbContext.Callbacks.AnyAsync(
                        item => item.ProviderEventId == callback.EventId,
                        cancellationToken))
                {
                    logger.LogInformation("Ignored duplicate TopUpNet callback event.");
                    if (transaction is not null)
                    {
                        await transaction.CommitAsync(cancellationToken);
                    }

                    return;
                }

                var now = timeProvider.GetUtcNow().UtcDateTime;
                var statusLabel = callback.Outcome == NormalizedBillerCallbackOutcome.Succeeded ? "SUCCESS" : "FAILED";
                var canApply = payment.State is PaymentStates.SentToBiller or PaymentStates.Unknown;
                var isConflictingTerminal = !canApply && IsConflictingTerminalOutcome(payment.State, callback.Outcome);

                var callbackRow = new Callback
                {
                    Id = Guid.NewGuid(),
                    PaymentId = payment.Id,
                    ProviderEventId = callback.EventId,
                    Reference = payment.Reference,
                    Status = statusLabel,
                    Outcome = canApply
                        ? callback.Outcome == NormalizedBillerCallbackOutcome.Succeeded
                            ? "APPLIED_SUCCESS"
                            : "APPLIED_FAILURE"
                        : isConflictingTerminal
                            ? "CONFLICT_TERMINAL"
                            : "IGNORED_DUPLICATE_TERMINAL",
                    ReceivedAt = now
                };
                dbContext.Callbacks.Add(callbackRow);

                if (!canApply)
                {
                    if (isConflictingTerminal)
                    {
                        var actor = await systemActorProvider.GetAsync(cancellationToken);
                        dbContext.AuditLogEntries.Add(new AuditLogEntry
                        {
                            Id = Guid.NewGuid(),
                            ActorUserId = actor.UserId,
                            ActorType = "SYSTEM",
                            Action = "CallbackOutcomeConflict",
                            EntityType = "Payment",
                            EntityId = payment.Id,
                            Why = "Authenticated TopUpNet callback conflicted with terminal payment state.",
                            OldValue = payment.State,
                            NewValue = JsonSerializer.Serialize(new
                            {
                                CallbackId = callbackRow.Id,
                                Status = statusLabel,
                                ErrorCode = callback.ErrorCode
                            }),
                            At = now
                        });
                        logger.LogWarning("Rejected conflicting TopUpNet callback for terminal payment.");
                    }
                    else
                    {
                        logger.LogInformation("Ignored duplicate TopUpNet callback for already settled payment.");
                    }

                    await CancelPendingRetriesAsync(payment.Id, now, cancellationToken);
                    await dbContext.SaveChangesAsync(cancellationToken);
                    if (transaction is not null)
                    {
                        await transaction.CommitAsync(cancellationToken);
                    }

                    return;
                }

                var fromState = payment.State;
                if (callback.Outcome == NormalizedBillerCallbackOutcome.Succeeded)
                {
                    payment.Complete();
                    payment.AwaitingReconciliation = false;
                    if (!string.IsNullOrWhiteSpace(callback.ProviderReference))
                    {
                        payment.ProviderReference = callback.ProviderReference.Trim();
                    }

                    payment.UpdatedAt = now;
                    AddHistory(payment.Id, fromState, PaymentStates.Completed,
                        callback.ProviderReference, null, now);
                    await dbContext.SaveChangesAsync(cancellationToken);

                    var actor = await systemActorProvider.GetAsync(cancellationToken);
                    using (actorScopes.BeginSystemActor(actor.UserId, actor.Role))
                    {
                        await walletService.ProcessPaymentOutcomeAsync(
                            new PaymentOutcomeRequest(
                                payment.Id,
                                actor.UserId,
                                PaymentOutcome.ConfirmedSuccess,
                                "TopUpNet confirmed the payment."),
                            cancellationToken);
                    }

                    processAgentCommission = payment.AgentId.HasValue;
                }
                else
                {
                    var reason = callback.Message ?? "TopUpNet reported that the payment failed.";
                    payment.Fail(callback.ErrorCode ?? "TOPUPNET_FAILED");
                    payment.RejectionReason = reason;
                    payment.AwaitingReconciliation = false;
                    if (!string.IsNullOrWhiteSpace(callback.ProviderReference))
                    {
                        payment.ProviderReference = callback.ProviderReference.Trim();
                    }

                    payment.UpdatedAt = now;
                    AddHistory(payment.Id, fromState, PaymentStates.Failed,
                        callback.ProviderReference, callback.ErrorCode, now);
                    await dbContext.SaveChangesAsync(cancellationToken);

                    var actor = await systemActorProvider.GetAsync(cancellationToken);
                    using (actorScopes.BeginSystemActor(actor.UserId, actor.Role))
                    {
                        await walletService.ProcessPaymentOutcomeAsync(
                            new PaymentOutcomeRequest(
                                payment.Id,
                                actor.UserId,
                                PaymentOutcome.ConfirmedFailure,
                                reason),
                            cancellationToken);
                    }

                    var failedState = payment.State;
                    payment.Refund();
                    payment.UpdatedAt = timeProvider.GetUtcNow().UtcDateTime;
                    AddHistory(payment.Id, failedState, PaymentStates.Refunded,
                        "Held funds released to the customer.", null, payment.UpdatedAt);
                }

                await CancelPendingRetriesAsync(payment.Id, now, cancellationToken);
                await dbContext.SaveChangesAsync(cancellationToken);
                if (transaction is not null)
                {
                    await transaction.CommitAsync(cancellationToken);
                }
            }
            catch (DbUpdateException exception) when (IsDuplicateCallbackEventViolation(exception))
            {
                if (transaction is not null)
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                }

                dbContext.ChangeTracker.Clear();
                logger.LogInformation("Ignored concurrent duplicate TopUpNet callback event.");
                return;
            }
        }

        // Isolate agent commission processing outside the confirmed payment capture transaction.
        // A commission failure must never roll back a completed customer payment; pending
        // commissions remain durably recoverable by the retry/repair worker.
        if (processAgentCommission)
        {
            await TryProcessAgentCommissionAsync(target.Id, cancellationToken);
        }
    }

    private async Task RecordUnknownReferenceCallbackAsync(
        NormalizedBillerCallback callback,
        CancellationToken cancellationToken)
    {
        using var eventGate = await UnknownCallbackEventGate.AcquireAsync(callback.EventId, cancellationToken);
        await using var transaction = await BeginTransactionAsync(cancellationToken);
        try
        {
            if (await dbContext.Callbacks.AnyAsync(
                    item => item.ProviderEventId == callback.EventId,
                    cancellationToken))
            {
                logger.LogInformation("Ignored duplicate TopUpNet callback event for unknown reference.");
                if (transaction is not null)
                {
                    await transaction.CommitAsync(cancellationToken);
                }

                return;
            }

            var now = timeProvider.GetUtcNow().UtcDateTime;
            var statusLabel = callback.Outcome == NormalizedBillerCallbackOutcome.Succeeded ? "SUCCESS" : "FAILED";
            var callbackRow = new Callback
            {
                Id = Guid.NewGuid(),
                PaymentId = null,
                ProviderEventId = callback.EventId,
                Reference = callback.ClientReference,
                Status = statusLabel,
                Outcome = "UNKNOWN_REFERENCE",
                ReceivedAt = now
            };
            dbContext.Callbacks.Add(callbackRow);

            var actor = await systemActorProvider.GetAsync(cancellationToken);
            dbContext.AuditLogEntries.Add(new AuditLogEntry
            {
                Id = Guid.NewGuid(),
                ActorUserId = actor.UserId,
                ActorType = "SYSTEM",
                Action = "UnknownCallbackReference",
                EntityType = "Callback",
                EntityId = callbackRow.Id,
                Why = "Authenticated TopUpNet callback referenced an unknown payment.",
                OldValue = null,
                NewValue = JsonSerializer.Serialize(new
                {
                    CallbackId = callbackRow.Id,
                    Status = statusLabel,
                    ErrorCode = callback.ErrorCode
                }),
                At = now
            });

            await dbContext.SaveChangesAsync(cancellationToken);
            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }

            logger.LogWarning("Recorded authenticated TopUpNet callback for unknown payment reference.");
        }
        catch (DbUpdateException exception) when (IsDuplicateCallbackEventViolation(exception))
        {
            if (transaction is not null)
            {
                await transaction.RollbackAsync(CancellationToken.None);
            }

            dbContext.ChangeTracker.Clear();
            logger.LogInformation("Ignored concurrent duplicate TopUpNet callback event for unknown reference.");
        }
    }

    private async Task RecordAdapterMismatchCallbackAsync(
        Guid paymentId,
        NormalizedBillerCallback callback,
        CancellationToken cancellationToken)
    {
        using var paymentGate = await PaymentConcurrencyGate.AcquireAsync(paymentId, cancellationToken);
        await using var transaction = await BeginTransactionAsync(cancellationToken);
        try
        {
            if (await dbContext.Callbacks.AnyAsync(
                    item => item.ProviderEventId == callback.EventId,
                    cancellationToken))
            {
                logger.LogInformation("Ignored duplicate TopUpNet callback event.");
                if (transaction is not null)
                {
                    await transaction.CommitAsync(cancellationToken);
                }

                return;
            }

            var now = timeProvider.GetUtcNow().UtcDateTime;
            var statusLabel = callback.Outcome == NormalizedBillerCallbackOutcome.Succeeded ? "SUCCESS" : "FAILED";
            var callbackRow = new Callback
            {
                Id = Guid.NewGuid(),
                PaymentId = paymentId,
                ProviderEventId = callback.EventId,
                Reference = callback.ClientReference,
                Status = statusLabel,
                Outcome = "INVALID_ADAPTER",
                ReceivedAt = now
            };
            dbContext.Callbacks.Add(callbackRow);

            var actor = await systemActorProvider.GetAsync(cancellationToken);
            dbContext.AuditLogEntries.Add(new AuditLogEntry
            {
                Id = Guid.NewGuid(),
                ActorUserId = actor.UserId,
                ActorType = "SYSTEM",
                Action = "CallbackAdapterMismatch",
                EntityType = "Payment",
                EntityId = paymentId,
                Why = "Authenticated TopUpNet callback targeted a payment belonging to a different biller adapter.",
                OldValue = null,
                NewValue = JsonSerializer.Serialize(new
                {
                    CallbackId = callbackRow.Id,
                    Status = statusLabel
                }),
                At = now
            });

            await dbContext.SaveChangesAsync(cancellationToken);
            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }

            logger.LogWarning("Rejected TopUpNet callback targeting a non-TopUpNet payment.");
        }
        catch (DbUpdateException exception) when (IsDuplicateCallbackEventViolation(exception))
        {
            if (transaction is not null)
            {
                await transaction.RollbackAsync(CancellationToken.None);
            }

            dbContext.ChangeTracker.Clear();
            logger.LogInformation("Ignored concurrent duplicate TopUpNet callback event.");
        }
    }

    private async Task TryProcessAgentCommissionAsync(
        Guid paymentId,
        CancellationToken cancellationToken)
    {
        try
        {
            var actor = await systemActorProvider.GetAsync(cancellationToken);
            using (actorScopes.BeginSystemActor(actor.UserId, actor.Role))
            {
                await feesService.ProcessAgentCommissionAsync(paymentId, cancellationToken);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            dbContext.ChangeTracker.Clear();
            logger.LogWarning(
                "Agent commission processing failed after TopUpNet callback settlement ({ExceptionType}); will retry asynchronously.",
                exception.GetType().Name);
        }
    }

    private static bool IsConflictingTerminalOutcome(
        string paymentState,
        NormalizedBillerCallbackOutcome outcome) =>
        (string.Equals(paymentState, PaymentStates.Completed, StringComparison.Ordinal) &&
         outcome == NormalizedBillerCallbackOutcome.Failed) ||
        (paymentState is PaymentStates.Failed or PaymentStates.Refunded or PaymentStates.Rejected &&
         outcome == NormalizedBillerCallbackOutcome.Succeeded);

    private static bool IsDuplicateCallbackEventViolation(DbUpdateException exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqlException { Number: 2601 or 2627 })
            {
                return true;
            }
        }

        return false;
    }

    private async Task CancelPendingRetriesAsync(
        Guid paymentId,
        DateTime now,
        CancellationToken cancellationToken)
    {
        var pending = await dbContext.RetryAttempts
            .Where(attempt => attempt.PaymentId == paymentId && attempt.ExecutedAt == null)
            .ToListAsync(cancellationToken);
        foreach (var attempt in pending)
        {
            attempt.ExecutedAt = now;
            attempt.Result = "RESOLVED_BY_CALLBACK";
        }
    }

    private async Task LockWalletForUpdateAsync(
        Guid walletId,
        CancellationToken cancellationToken)
    {
        if (IsInMemoryProvider())
        {
            return;
        }

        await dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT TOP(1) 1 FROM [WALLETS] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {walletId}",
            cancellationToken);
    }

    private async Task<Payment> LoadPaymentForUpdateAsync(
        Guid paymentId,
        CancellationToken cancellationToken)
    {
        if (IsInMemoryProvider())
        {
            return await dbContext.Payments
                .SingleAsync(payment => payment.Id == paymentId, cancellationToken);
        }

        return await dbContext.Payments
            .FromSqlInterpolated(
                $"SELECT * FROM [PAYMENTS] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {paymentId}")
            .SingleAsync(cancellationToken);
    }

    private async Task<IDbContextTransaction?> BeginTransactionAsync(
        CancellationToken cancellationToken)
    {
        if (IsInMemoryProvider() || dbContext.Database.CurrentTransaction is not null)
        {
            return null;
        }

        return await dbContext.Database.BeginTransactionAsync(
            IsolationLevel.ReadCommitted,
            cancellationToken);
    }

    private bool IsInMemoryProvider() =>
        string.Equals(
            dbContext.Database.ProviderName,
            "Microsoft.EntityFrameworkCore.InMemory",
            StringComparison.Ordinal);

    private void AddHistory(
        Guid paymentId,
        string fromState,
        string toState,
        string? billerResponse,
        string? errorCode,
        DateTime at)
    {
        dbContext.PaymentHistoryEvents.Add(new PaymentHistoryEvent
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
}
