namespace PayLink.Api.Modules.FeesAndCommissions.Domain;

public enum FeeRuleType
{
    Fixed,
    Percentage,
    Tiered,
    Promotional
}

public sealed record FeeRuleConfiguration(
    FeeRuleType Type,
    decimal Value,
    decimal MinimumFee,
    string Tiers);

public sealed record FeeCalculationContext(
    decimal PaymentAmount,
    FeeRuleConfiguration Rule,
    bool PromotionApplies);

public interface IFeeCalculationStrategy
{
    FeeRuleType RuleType { get; }

    decimal Calculate(FeeCalculationContext context);
}
