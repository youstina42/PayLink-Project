namespace PayLink.Api.Modules.FeesAndCommissions.Domain;

public sealed class TieredFeeStrategy : IFeeCalculationStrategy
{
    public FeeRuleType RuleType => FeeRuleType.Tiered;

    public void ValidateConfiguration(FeeRuleConfiguration configuration)
    {
        _ = GetValidatedTiers(configuration);
    }

    public decimal Calculate(FeeCalculationContext context)
    {
        FeeConfigurationValidation.ValidatePaymentAmount(context.PaymentAmount);
        var tiers = GetValidatedTiers(context.Rule);
        var tier = tiers.First(item => item.UpTo is null || context.PaymentAmount <= item.UpTo.Value);
        return FeeConfigurationValidation.RoundMoney(tier.Fee);
    }

    private IReadOnlyList<FeeTier> GetValidatedTiers(FeeRuleConfiguration configuration)
    {
        FeeConfigurationValidation.RequireType(configuration, RuleType);
        if (configuration.Value != 0m || configuration.MinimumFee != 0m)
        {
            throw new ArgumentException(
                "Tiered fee rules must specify fees in the tier list, not in Value or MinimumFee.",
                nameof(configuration));
        }

        var tiers = FeeConfigurationValidation.ParseTiers(configuration.Tiers);
        if (tiers.Count < 2 || tiers[^1].UpTo is not null)
        {
            throw new ArgumentException(
                "Tier configuration must have increasing bounded tiers and a final open-ended tier.",
                nameof(configuration));
        }

        decimal? previousBoundary = null;
        for (var index = 0; index < tiers.Count; index++)
        {
            var tier = tiers[index];
            FeeConfigurationValidation.ValidateMoney(tier.Fee, nameof(configuration.Tiers));
            if (index < tiers.Count - 1)
            {
                if (tier.UpTo is { } boundary)
                {
                    FeeConfigurationValidation.ValidateMoney(
                        boundary,
                        nameof(configuration.Tiers));
                }

                if (tier.UpTo is null || tier.UpTo <= (previousBoundary ?? 0m))
                {
                    throw new ArgumentException(
                        "Tier boundaries must be positive and strictly increasing.",
                        nameof(configuration.Tiers));
                }

                previousBoundary = tier.UpTo;
            }
        }

        return tiers;
    }
}
