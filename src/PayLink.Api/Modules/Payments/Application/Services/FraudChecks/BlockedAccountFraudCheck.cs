using Microsoft.EntityFrameworkCore;
using PayLink.Api.Data;
using PayLink.Api.Modules.Payments.Application.Interfaces;
using PayLink.Api.Modules.Payments.Domain.Fraud;

namespace PayLink.Api.Modules.Payments.Application.Services.FraudChecks;

/// <summary>
/// Rejects payments for accounts that are currently blocked. This includes both
/// administrative/permanent blocks and temporary blocks (for example the 10-minute
/// velocity block), because any active block must prevent payment processing.
/// </summary>
public sealed class BlockedAccountFraudCheck : IFraudCheck
{
    public const string CheckName = "blocked-account";
    public const string RejectionCode = "account_blocked";

    private readonly PayLinkDbContext _dbContext;

    public BlockedAccountFraudCheck(PayLinkDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public string Name => CheckName;

    public async Task EvaluateAsync(PaymentFraudContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        var account = await _dbContext.Accounts
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.CustomerId == context.CustomerId, cancellationToken)
            ?? throw new InvalidOperationException("The customer account does not exist.");

        if (await IsBlockedAsync(account, context.OccurredAtUtc, cancellationToken))
        {
            throw new FraudCheckRejectedException(
                RejectionCode,
                "The customer account is blocked.");
        }
    }

    private async Task<bool> IsBlockedAsync(Account account, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var blocks = _dbContext.AccountBlocks
            .AsNoTracking()
            .Where(item => item.AccountId == account.Id);

        // Any active block (permanent or temporary) blocks payments.
        if (await blocks.AnyAsync(
                item => item.StartsAt <= nowUtc && (item.ExpiresAt == null || item.ExpiresAt > nowUtc),
                cancellationToken))
        {
            return true;
        }

        if (string.Equals(account.Status, "ACTIVE", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Status is not ACTIVE and there is no active block: treat as blocked unless
        // the status is stale after an expired temporary block (existing convention).
        return !await blocks.AnyAsync(
            item => item.ExpiresAt != null && item.ExpiresAt <= nowUtc,
            cancellationToken);
    }
}
