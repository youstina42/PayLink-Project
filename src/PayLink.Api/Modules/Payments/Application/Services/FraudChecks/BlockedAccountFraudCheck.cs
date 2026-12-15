using Microsoft.EntityFrameworkCore;
using PayLink.Api.Data;
using PayLink.Api.Modules.AccountsAndWallet.Domain;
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

        if (await AccountBlockRules.IsBlockedAsync(
                _dbContext.AccountBlocks.AsNoTracking(),
                account,
                context.OccurredAtUtc,
                cancellationToken))
        {
            throw new FraudCheckRejectedException(
                RejectionCode,
                "The customer account is blocked.");
        }
    }
}
