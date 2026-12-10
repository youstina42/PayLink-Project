namespace PayLink.Api.Modules.FeesAndCommissions.Application.Configuration;

/// <summary>Configurable catalog targets and initial fee values.</summary>
public sealed class InitialFeeRuleProvisioningOptions
{
    public const string SectionName = "FeesAndCommissions:InitialFeeRules";

    public Guid ElectricityServiceId { get; set; }

    public Guid WaterServiceId { get; set; }

    public Guid MobileTopUpServiceId { get; set; }

    public Guid InternetServiceId { get; set; }

    public decimal ElectricityFixedFee { get; set; } = 2.50m;

    public decimal WaterFixedFee { get; set; } = 2.50m;

    public decimal MobileTopUpPercentage { get; set; } = 1.5m;

    public decimal MobileTopUpMinimumFee { get; set; } = 1m;

    public decimal InternetTierBoundary { get; set; } = 200m;

    public decimal InternetFeeThroughBoundary { get; set; } = 2m;

    public decimal InternetFeeAboveBoundary { get; set; } = 4m;
}
