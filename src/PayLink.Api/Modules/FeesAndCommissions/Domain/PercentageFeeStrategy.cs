namespace PayLink.Api.Modules.FeesAndCommissions.Domain;

public sealed class PercentageFeeStrategy : IFeeCalculationStrategy
{
    public FeeRuleType RuleType => FeeRuleType.Percentage;

    public void ValidateConfiguration(FeeRuleConfiguration configuration)
    {
        FeeConfigurationValidation.RequireType(configuration, RuleType);
        if (configuration.Value > 100m)
        {
            throw new ArgumentOutOfRangeException(
                nameof(configuration),
                "Percentage fee configuration must be between zero and one hundred.");
        }

        if (FeeConfigurationValidation.ParseTiers(configuration.Tiers).Count != 0)
        {
            throw new ArgumentException("Percentage fee rules cannot define tiers.", nameof(configuration));
        }
    }

    public decimal Calculate(FeeCalculationContext context)
    {
        FeeConfigurationValidation.ValidatePaymentAmount(context.PaymentAmount);
        ValidateConfiguration(context.Rule);
        var percentageFee = context.PaymentAmount * (context.Rule.Value / 100m);
        return FeeConfigurationValidation.RoundMoney(Math.Max(percentageFee, context.Rule.MinimumFee));
    }
}
