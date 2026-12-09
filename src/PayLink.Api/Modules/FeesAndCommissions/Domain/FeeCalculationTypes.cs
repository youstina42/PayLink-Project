using System.Text.Json;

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

public sealed record FeeTier(decimal? UpTo, decimal Fee);

public interface IFeeCalculationStrategy
{
    FeeRuleType RuleType { get; }

    void ValidateConfiguration(FeeRuleConfiguration configuration);

    decimal Calculate(FeeCalculationContext context);
}

internal static class FeeConfigurationValidation
{
    public static void ValidateMoney(decimal amount, string parameterName)
    {
        if (amount < 0m || decimal.Round(amount, 2) != amount)
        {
            throw new ArgumentOutOfRangeException(
                parameterName,
                "Monetary values must be nonnegative and have no more than two decimal places.");
        }
    }

    public static void ValidatePaymentAmount(decimal amount)
    {
        if (amount <= 0m || decimal.Round(amount, 2) != amount)
        {
            throw new ArgumentOutOfRangeException(
                nameof(amount),
                "Payment amount must be positive and have no more than two decimal places.");
        }
    }

    public static decimal RoundMoney(decimal amount) =>
        decimal.Round(amount, 2, MidpointRounding.AwayFromZero);

    public static void RequireType(FeeRuleConfiguration configuration, FeeRuleType expectedType)
    {
        if (configuration.Type != expectedType)
        {
            throw new ArgumentException($"A {expectedType} fee rule is required.", nameof(configuration));
        }

        ValidateMoney(configuration.Value, nameof(configuration.Value));
        ValidateMoney(configuration.MinimumFee, nameof(configuration.MinimumFee));
    }

    public static IReadOnlyList<FeeTier> ParseTiers(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new ArgumentException("Tier configuration is required.", nameof(json));
        }

        try
        {
            return JsonSerializer.Deserialize<List<FeeTier>>(
                       json,
                       new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                   ?? throw new ArgumentException("Tier configuration cannot be null.", nameof(json));
        }
        catch (JsonException exception)
        {
            throw new ArgumentException("Tier configuration must be valid JSON.", nameof(json), exception);
        }
    }
}
