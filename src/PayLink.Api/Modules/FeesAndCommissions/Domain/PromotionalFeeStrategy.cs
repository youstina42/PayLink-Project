namespace PayLink.Api.Modules.FeesAndCommissions.Domain;

public sealed class PromotionalFeeStrategy : IFeeCalculationStrategy
{
    public FeeRuleType RuleType => FeeRuleType.Promotional;

    public decimal Calculate(FeeCalculationContext context) =>
        throw new NotImplementedException("Promotional fee calculation is not implemented.");
}
