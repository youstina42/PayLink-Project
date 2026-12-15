using Microsoft.EntityFrameworkCore;
using PayLink.Api.Data;

namespace PayLink.Api.Modules.AccountsAndWallet.Domain;

/// <summary>
/// Shared account-blocking and daily-limit eligibility rules used consistently across
/// Accounts and Wallet and Payment Processing fraud checks.
/// </summary>
public static class AccountBlockRules
{
    /// <summary>
    /// Evaluates whether an account is currently blocked at <paramref name="nowUtc"/>.
    /// Active blocks (permanent or unexpired temporary) always block. When status is
    /// non-ACTIVE with no active block, the account stays blocked unless the most recent
    /// persisted block is an expired temporary block (preventing a historical expired
    /// temporary block from weakening a subsequent manual block).
    /// </summary>
    public static async Task<bool> IsBlockedAsync(
        IQueryable<AccountBlock> accountBlocks,
        Account account,
        DateTime nowUtc,
        CancellationToken cancellationToken = default)
    {
        var blocks = accountBlocks.Where(item => item.AccountId == account.Id);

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

        var latestBlock = await blocks
            .OrderByDescending(item => item.StartsAt)
            .ThenByDescending(item => item.ExpiresAt)
            .FirstOrDefaultAsync(cancellationToken);

        return latestBlock is null || latestBlock.ExpiresAt is null || latestBlock.ExpiresAt > nowUtc;
    }

    /// <summary>
    /// Payment states that do NOT consume daily payment limit capacity:
    /// Rejected (blocked/refused pre-dispatch), Failed, and Refunded (biller refused
    /// and funds released). Initiated, FundsHeld, SentToBiller, Unknown, and Completed
    /// all reserve or consume daily limit capacity.
    /// </summary>
    public static bool CountsTowardDailyLimit(string state) =>
        !string.Equals(state, "Rejected", StringComparison.OrdinalIgnoreCase) &&
        !string.Equals(state, "Failed", StringComparison.OrdinalIgnoreCase) &&
        !string.Equals(state, "Refunded", StringComparison.OrdinalIgnoreCase);
}
