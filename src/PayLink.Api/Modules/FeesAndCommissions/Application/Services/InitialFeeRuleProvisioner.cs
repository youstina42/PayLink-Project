using System.Text.Json;
using Microsoft.Extensions.Options;
using PayLink.Api.Modules.FeesAndCommissions.Application.Configuration;
using PayLink.Api.Modules.FeesAndCommissions.Application.DTOs;
using PayLink.Api.Modules.FeesAndCommissions.Application.Interfaces;
using PayLink.Api.Modules.FeesAndCommissions.Domain;

namespace PayLink.Api.Modules.FeesAndCommissions.Application.Services;

/// <summary>Seeds missing rules for service IDs supplied by the persisted biller catalog.</summary>
/// <remarks>
/// Each rule is committed by the existing provisioning service independently. If a later rule fails,
/// rerun provisioning with the same IDs: persisted rules are preserved and only missing rules are added.
/// </remarks>
public sealed class InitialFeeRuleProvisioner
{
    private const string EmptyTiers = "[]";
    private readonly IFeesAndCommissionsService _service;
    private readonly IOptions<InitialFeeRuleProvisioningOptions> _options;

    public InitialFeeRuleProvisioner(
        IFeesAndCommissionsService service,
        IOptions<InitialFeeRuleProvisioningOptions> options)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    public async Task<IReadOnlyList<FeeRuleDto>> ProvisionAsync(
        CancellationToken cancellationToken = default)
    {
        var requests = CreateRequests(_options.Value);
        ValidateRequests(requests);

        var provisioned = new List<FeeRuleDto>(requests.Count);
        foreach (var request in requests)
        {
            provisioned.Add(await _service.ProvisionFeeRuleIfMissingAsync(request, cancellationToken));
        }

        return provisioned.AsReadOnly();
    }

    private static IReadOnlyList<FeeRuleProvisioningRequest> CreateRequests(
        InitialFeeRuleProvisioningOptions options)
    {
        var internetTiers = JsonSerializer.Serialize(new[]
        {
            new FeeTier(options.InternetTierBoundary, options.InternetFeeThroughBoundary),
            new FeeTier(null, options.InternetFeeAboveBoundary)
        });

        return
        [
            new FeeRuleProvisioningRequest(
                options.ElectricityServiceId,
                FeeRuleType.Fixed,
                options.ElectricityFixedFee,
                0m,
                EmptyTiers),
            new FeeRuleProvisioningRequest(
                options.WaterServiceId,
                FeeRuleType.Fixed,
                options.WaterFixedFee,
                0m,
                EmptyTiers),
            new FeeRuleProvisioningRequest(
                options.MobileTopUpServiceId,
                FeeRuleType.Percentage,
                options.MobileTopUpPercentage,
                options.MobileTopUpMinimumFee,
                EmptyTiers),
            new FeeRuleProvisioningRequest(
                options.InternetServiceId,
                FeeRuleType.Tiered,
                0m,
                0m,
                internetTiers)
        ];
    }

    private static void ValidateRequests(IReadOnlyList<FeeRuleProvisioningRequest> requests)
    {
        if (requests.Any(request => request.ServiceId == Guid.Empty))
        {
            throw new OptionsValidationException(
                InitialFeeRuleProvisioningOptions.SectionName,
                typeof(InitialFeeRuleProvisioningOptions),
                ["Every initial rule must reference a persisted biller service ID."]);
        }

        if (requests.Select(request => request.ServiceId).Distinct().Count() != requests.Count)
        {
            throw new OptionsValidationException(
                InitialFeeRuleProvisioningOptions.SectionName,
                typeof(InitialFeeRuleProvisioningOptions),
                ["Each initial rule must target a distinct biller service ID."]);
        }

        var strategies = new Dictionary<FeeRuleType, IFeeCalculationStrategy>
        {
            [FeeRuleType.Fixed] = new FixedFeeStrategy(),
            [FeeRuleType.Percentage] = new PercentageFeeStrategy(),
            [FeeRuleType.Tiered] = new TieredFeeStrategy()
        };

        foreach (var request in requests)
        {
            strategies[request.Type].ValidateConfiguration(new FeeRuleConfiguration(
                request.Type,
                request.Value,
                request.MinimumFee,
                request.Tiers));
        }
    }
}
