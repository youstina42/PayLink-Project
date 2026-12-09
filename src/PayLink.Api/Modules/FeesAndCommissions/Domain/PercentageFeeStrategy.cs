namespace PayLink.Api.Modules.FeesAndCommissions.Domain;

public sealed class PercentageFeeStrategy : IFeeCalculationStrategy
{
    public FeeRuleType RuleType => FeeRuleType.Percentage;

    public decimal Calculate(FeeCalculationContext context) =>
        throw new NotImplementedException("Percentage fee calculation is not implemented.");
}
