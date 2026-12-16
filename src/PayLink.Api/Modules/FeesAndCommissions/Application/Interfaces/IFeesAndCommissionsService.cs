using PayLink.Api.Modules.FeesAndCommissions.Application.DTOs;

namespace PayLink.Api.Modules.FeesAndCommissions.Application.Interfaces;

public interface IFeesAndCommissionsService
{
    Task<FeeCalculationResult> CalculateFeeAsync(
        FeeCalculationRequest request,
        CancellationToken cancellationToken = default);

    Task<FeeQuoteResult> CalculateFeeQuoteAsync(
        FeeCalculationRequest request,
        CancellationToken cancellationToken = default);

    Task<FeeRuleDto> ProvisionFeeRuleIfMissingAsync(
        FeeRuleProvisioningRequest request,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<FeeRuleDto>> GetFeeRulesAsync(
        Guid actorUserId,
        CancellationToken cancellationToken = default);

    Task<FeeRuleDto?> GetFeeRuleAsync(
        Guid feeRuleId,
        Guid actorUserId,
        CancellationToken cancellationToken = default);

    Task<FeeRuleDto> CreateFeeRuleAsync(
        CreateFeeRuleRequest request,
        CancellationToken cancellationToken = default);

    Task<FeeRuleDto> UpdateFeeRuleAsync(
        UpdateFeeRuleRequest request,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PromotionDto>> GetPromotionsAsync(
        Guid actorUserId,
        Guid? billerId = null,
        CancellationToken cancellationToken = default);

    Task<PromotionDto?> GetPromotionAsync(
        Guid promotionId,
        Guid actorUserId,
        CancellationToken cancellationToken = default);

    Task<PromotionDto> CreatePromotionAsync(
        CreatePromotionRequest request,
        CancellationToken cancellationToken = default);

    Task<PromotionDto> UpdatePromotionAsync(
        UpdatePromotionRequest request,
        CancellationToken cancellationToken = default);

    Task<AgentCommissionResult?> ProcessAgentCommissionAsync(
        Guid paymentId,
        CancellationToken cancellationToken = default);
}
