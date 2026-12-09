namespace PayLink.Api.Modules.FeesAndCommissions.Domain;

public sealed class FixedFeeStrategy : IFeeCalculationStrategy
{
    public FeeRuleType RuleType => FeeRuleType.Fixed;

    public void ValidateConfiguration(FeeRuleConfiguration configuration)
    {
        FeeConfigurationValidation.RequireType(configuration, RuleType);
        if (FeeConfigurationValidation.ParseTiers(configuration.Tiers).Count != 0 ||
            configuration.MinimumFee != 0m)
        {
            throw new ArgumentException(
                "Fixed fee rules cannot define tiers or a minimum fee.",
                nameof(configuration));
        }
    }

    public decimal Calculate(FeeCalculationContext context)
    {
        FeeConfigurationValidation.ValidatePaymentAmount(context.PaymentAmount);
        ValidateConfiguration(context.Rule);
        return FeeConfigurationValidation.RoundMoney(context.Rule.Value);
    }
}
