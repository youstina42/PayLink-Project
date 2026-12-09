namespace PayLink.Api.Modules.FeesAndCommissions.Domain;

public sealed class TieredFeeStrategy : IFeeCalculationStrategy
{
    public FeeRuleType RuleType => FeeRuleType.Tiered;

    public decimal Calculate(FeeCalculationContext context) =>
        throw new NotImplementedException("Tiered fee calculation is not implemented.");
}
