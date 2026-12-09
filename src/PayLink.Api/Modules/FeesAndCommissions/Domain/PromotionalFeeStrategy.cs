namespace PayLink.Api.Modules.FeesAndCommissions.Domain;

public sealed class PromotionalFeeStrategy : IFeeCalculationStrategy
{
    public FeeRuleType RuleType => FeeRuleType.Promotional;

    public void ValidateConfiguration(FeeRuleConfiguration configuration)
    {
        if (configuration.Type == FeeRuleType.Promotional)
        {
            throw new ArgumentException(
                "Promotional fee rules must be represented by an applicable Promotion, not a FeeRule.",
                nameof(configuration));
        }
    }

    public decimal Calculate(FeeCalculationContext context)
    {
        FeeConfigurationValidation.ValidatePaymentAmount(context.PaymentAmount);
        if (!context.PromotionApplies)
        {
            throw new InvalidOperationException("The promotional strategy requires an applicable promotion.");
        }

        return 0m;
    }
}
