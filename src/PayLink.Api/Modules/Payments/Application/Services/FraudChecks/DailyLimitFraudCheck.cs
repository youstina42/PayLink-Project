using Microsoft.EntityFrameworkCore;
using PayLink.Api.Data;
using PayLink.Api.Modules.AccountsAndWallet.Domain;
using PayLink.Api.Modules.Payments.Application.Interfaces;
using PayLink.Api.Modules.Payments.Domain;
using PayLink.Api.Modules.Payments.Domain.Fraud;

namespace PayLink.Api.Modules.Payments.Application.Services.FraudChecks;

/// <summary>
/// Enforces the daily payment amount limit for the customer's verification level.
///
/// Rules follow the existing Accounts &amp; Wallet convention:
///   - daily window is the UTC calendar day of the payment timestamp (CreatedAt/OccurredAtUtc),
///     matching the existing limit validation which uses UTC day boundaries;
///   - payments in state Rejected are excluded; all other persisted states count as
///     eligible attempts/commitments;
///   - the current payment is excluded by id so it is never counted twice;
///   - an amount that reaches the limit exactly is allowed.
/// </summary>
public sealed class DailyLimitFraudCheck : IFraudCheck
{
    public const string CheckName = "daily-limit";
    public const string RejectionCode = "daily_limit_exceeded";

    private readonly PayLinkDbContext _dbContext;

    public DailyLimitFraudCheck(PayLinkDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public string Name => CheckName;

    public async Task EvaluateAsync(PaymentFraudContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        var customer = await _dbContext.Customers
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.UserId == context.CustomerId, cancellationToken)
            ?? throw new InvalidOperationException("The customer does not exist.");

        var verificationLevel = ParseVerificationLevel(customer.VerificationLevel);

        var rule = await _dbContext.LimitRules
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.VerificationLevel == verificationLevel.ToString(), cancellationToken)
            ?? throw new InvalidOperationException(
                $"No payment limit rule is configured for {verificationLevel} accounts.");

        var dayStartUtc = context.OccurredAtUtc.Date;
        var dayEndUtc = dayStartUtc.AddDays(1);

        // Consistent with AccountsAndWalletService: in-flight (Initiated, FundsHeld,
        // SentToBiller), Unknown, and Completed payments consume/reserve daily limit
        // capacity; Rejected, Failed, and Refunded payments do not. Exclude current payment.
        var dailyTotal = await _dbContext.Payments
            .AsNoTracking()
            .Where(item => item.CustomerId == context.CustomerId &&
                           item.CreatedAt >= dayStartUtc &&
                           item.CreatedAt < dayEndUtc &&
                           item.State != PaymentStates.Rejected &&
                           item.State != PaymentStates.Failed &&
                           item.State != PaymentStates.Refunded &&
                           item.Id != context.PaymentId)
            .SumAsync(item => (decimal?)item.Amount, cancellationToken) ?? 0m;

        if (dailyTotal + context.Amount > rule.DailyLimit)
        {
            throw new FraudCheckRejectedException(
                RejectionCode,
                $"The payment exceeds the configured daily limit for {verificationLevel} accounts.");
        }
    }

    private static VerificationLevel ParseVerificationLevel(string value)
    {
        if (Enum.TryParse<VerificationLevel>(value, ignoreCase: true, out var level) &&
            Enum.IsDefined(level))
        {
            return level;
        }

        throw new InvalidOperationException($"Unknown verification level '{value}'.");
    }
}
