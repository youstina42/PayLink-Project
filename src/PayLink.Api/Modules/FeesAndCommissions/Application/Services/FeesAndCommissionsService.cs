using PayLink.Api.Modules.AccountsAndWallet.Application.Interfaces;
using PayLink.Api.Modules.FeesAndCommissions.Application.DTOs;
using PayLink.Api.Modules.FeesAndCommissions.Application.Interfaces;
using PayLink.Api.Modules.FeesAndCommissions.Domain;

namespace PayLink.Api.Modules.FeesAndCommissions.Application.Services;

public sealed class FeesAndCommissionsService : IFeesAndCommissionsService
{
    public FeesAndCommissionsService(
        IFeesAndCommissionsRepository repository,
        IAccountsAndWalletActorContext actorContext,
        IEnumerable<IFeeCalculationStrategy> strategies)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(actorContext);
        ArgumentNullException.ThrowIfNull(strategies);
    }

    public Task<FeeCalculationResult> CalculateFeeAsync(
        FeeCalculationRequest request,
        CancellationToken cancellationToken = default) =>
        throw new NotImplementedException("Fee calculation is not implemented.");

    public Task<FeeRuleDto> UpdateFeeRuleAsync(
        UpdateFeeRuleRequest request,
        CancellationToken cancellationToken = default) =>
        throw new NotImplementedException("Fee-rule administration is not implemented.");

    public Task<AgentCommissionResult?> ProcessAgentCommissionAsync(
        Guid paymentId,
        CancellationToken cancellationToken = default) =>
        throw new NotImplementedException("Agent commission processing is not implemented.");
}
