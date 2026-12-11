using PayLink.Api.Modules.Payments.Application.Interfaces;
using PayLink.Api.Modules.Payments.Domain.Fraud;

namespace PayLink.Api.Modules.Payments.Application.Services.FraudChecks;

/// <summary>
/// Default Chain of Responsibility runner for payment fraud checks.
///
/// Order is explicit (not dependent on DI enumeration order):
///   1. Blocked account  - hard stop; also catches active temporary velocity blocks.
///   2. Velocity         - detects rapid-fire attempts and applies a 10-minute block.
///   3. Daily limit      - enforces verification-level daily amount caps.
///
/// A rejected check throws <see cref="FraudCheckRejectedException"/>, which stops
/// the chain and prevents the payment from proceeding.
/// </summary>
public sealed class FraudCheckChain : IFraudCheckChain
{
    private static readonly string[] OrderedNames =
    [
        BlockedAccountFraudCheck.CheckName,
        VelocityFraudCheck.CheckName,
        DailyLimitFraudCheck.CheckName
    ];

    private readonly IReadOnlyList<IFraudCheck> _checks;

    public FraudCheckChain(IEnumerable<IFraudCheck> checks)
    {
        ArgumentNullException.ThrowIfNull(checks);

        var byName = checks.ToDictionary(check => check.Name, StringComparer.Ordinal);
        var missing = OrderedNames.Where(name => !byName.ContainsKey(name)).ToArray();
        if (missing.Length > 0)
        {
            throw new InvalidOperationException(
                $"The fraud check chain is missing required check(s): {string.Join(", ", missing)}.");
        }

        // Keep only the known checks, in the defined order. This makes the chain
        // deterministic even if extra checks are registered later.
        _checks = OrderedNames.Select(name => byName[name]).ToArray();
    }

    public async Task EvaluateAsync(PaymentFraudContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        foreach (var check in _checks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await check.EvaluateAsync(context, cancellationToken);
        }
    }
}
