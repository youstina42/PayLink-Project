using System.Data;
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
            select new { candidate.Id, biller.AdapterKey })
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException("The callback payment reference was not found.");

        if (!string.Equals(target.AdapterKey, "topupnet", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The callback reference does not belong to TopUpNet.");
        }

        using var paymentGate = await PaymentConcurrencyGate.AcquireAsync(target.Id, cancellationToken);
        await using var transaction = await BeginTransactionAsync(cancellationToken);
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
        var canApply = payment.State is PaymentStates.SentToBiller or PaymentStates.Unknown;
        var callbackRow = new Callback
        {
            Id = Guid.NewGuid(),
            PaymentId = payment.Id,
            ProviderEventId = callback.EventId,
            Reference = payment.Reference,
            Status = callback.Outcome == NormalizedBillerCallbackOutcome.Succeeded ? "SUCCESS" : "FAILED",
            Outcome = canApply
                ? callback.Outcome == NormalizedBillerCallbackOutcome.Succeeded
                    ? "APPLIED_SUCCESS"
                    : "APPLIED_FAILURE"
                : "IGNORED_TERMINAL",
            ReceivedAt = now
        };
        dbContext.Callbacks.Add(callbackRow);

        if (!canApply)
        {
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

                await feesService.ProcessAgentCommissionAsync(payment.Id, cancellationToken);
            }
        }
        else
        {
            var reason = callback.Message ?? "TopUpNet reported that the payment failed.";
            payment.Fail(callback.ErrorCode ?? "TOPUPNET_FAILED");
            payment.RejectionReason = reason;
            payment.AwaitingReconciliation = false;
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
            IsolationLevel.Serializable,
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
