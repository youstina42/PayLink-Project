namespace PayLink.Api.Modules.FeesAndCommissions.Domain;

public sealed class FixedFeeStrategy : IFeeCalculationStrategy
{
    public FeeRuleType RuleType => FeeRuleType.Fixed;

    public decimal Calculate(FeeCalculationContext context) =>
        throw new NotImplementedException("Fixed fee calculation is not implemented.");
}
