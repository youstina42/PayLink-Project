using PayLink.Api.Modules.FeesAndCommissions.Application.DTOs;

namespace PayLink.Api.Modules.FeesAndCommissions.Application.Interfaces;

public interface IFeesAndCommissionsService
{
    Task<FeeCalculationResult> CalculateFeeAsync(
        FeeCalculationRequest request,
        CancellationToken cancellationToken = default);

    Task<FeeRuleDto> UpdateFeeRuleAsync(
        UpdateFeeRuleRequest request,
        CancellationToken cancellationToken = default);

    Task<AgentCommissionResult?> ProcessAgentCommissionAsync(
        Guid paymentId,
        CancellationToken cancellationToken = default);
}
