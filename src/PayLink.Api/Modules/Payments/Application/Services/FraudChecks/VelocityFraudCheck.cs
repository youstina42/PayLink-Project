using Microsoft.EntityFrameworkCore;
using PayLink.Api.Data;
using PayLink.Api.Modules.Payments.Application.Interfaces;
using PayLink.Api.Modules.Payments.Domain;
using PayLink.Api.Modules.Payments.Domain.Fraud;

namespace PayLink.Api.Modules.Payments.Application.Services.FraudChecks;

/// <summary>
/// Rejects payments that exceed the velocity threshold: more than five payments
/// within a 60-second window. On breach, the account is blocked for 10 minutes
/// (temporary AccountBlock with an expiry) so further attempts are rejected until
/// the block expires, unless another rule also blocks the account.
/// </summary>
public sealed class VelocityFraudCheck : IFraudCheck
{
    public const string CheckName = "velocity";
    public const string RejectionCode = "velocity_limit_exceeded";
    public const string VelocityBlockSource = "FRAUD_VELOCITY";
    public const int MaxPaymentsPerWindow = 5;
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan BlockDuration = TimeSpan.FromMinutes(10);

    private readonly PayLinkDbContext _dbContext;

    public VelocityFraudCheck(PayLinkDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public string Name => CheckName;

    public async Task EvaluateAsync(PaymentFraudContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        var nowUtc = context.OccurredAtUtc;
        var windowStart = nowUtc.Subtract(Window);

        var account = await _dbContext.Accounts
            .SingleOrDefaultAsync(item => item.CustomerId == context.CustomerId, cancellationToken)
            ?? throw new InvalidOperationException("The customer account does not exist.");

        // Count eligible recent payments. Rejected payments are excluded (they did
        // not proceed). The current payment is excluded by id to avoid double counting.
        var recentCount = await _dbContext.Payments
            .AsNoTracking()
            .CountAsync(
                payment => payment.CustomerId == context.CustomerId &&
                           payment.Id != context.PaymentId &&
                           payment.CreatedAt >= windowStart &&
                           payment.CreatedAt <= nowUtc &&
                           payment.State != PaymentStates.Rejected,
                cancellationToken);

        if (recentCount < MaxPaymentsPerWindow)
        {
            return;
        }

        // Threshold exceeded: this is the 6th (or later) eligible payment within
        // the 60-second window. Apply a 10-minute temporary block, then reject.
        await ApplyVelocityBlockAsync(account, nowUtc, cancellationToken);

        throw new FraudCheckRejectedException(
            RejectionCode,
            "Too many payments were attempted in a short time. The account is temporarily blocked for 10 minutes.");
    }

    private async Task ApplyVelocityBlockAsync(Account account, DateTime nowUtc, CancellationToken cancellationToken)
    {
        // Do not duplicate an active velocity block; keep the existing one.
        var hasActiveVelocityBlock = await _dbContext.AccountBlocks
            .AnyAsync(
                item => item.AccountId == account.Id &&
                        item.Source == VelocityBlockSource &&
                        item.StartsAt <= nowUtc &&
                        (item.ExpiresAt == null || item.ExpiresAt > nowUtc),
                cancellationToken);

        if (!hasActiveVelocityBlock)
        {
            _dbContext.AccountBlocks.Add(new AccountBlock
            {
                Id = Guid.NewGuid(),
                AccountId = account.Id,
                Reason = "Velocity limit exceeded: more than five payments within 60 seconds.",
                Source = VelocityBlockSource,
                StartsAt = nowUtc,
                ExpiresAt = nowUtc.Add(BlockDuration)
            });
        }

        // Mark the account as blocked for consistency with existing blocking
        // behavior. This does not remove or overwrite any other block record.
        if (!string.Equals(account.Status, "BLOCKED", StringComparison.OrdinalIgnoreCase))
        {
            account.Status = "BLOCKED";
        }
    }
}
