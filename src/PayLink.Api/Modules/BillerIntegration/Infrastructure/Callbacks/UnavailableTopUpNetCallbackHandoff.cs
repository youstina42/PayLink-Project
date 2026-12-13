using PayLink.Api.Modules.BillerIntegration.Application.DTOs;
using PayLink.Api.Modules.BillerIntegration.Application.Interfaces;

namespace PayLink.Api.Modules.BillerIntegration.Infrastructure.Callbacks;

public sealed class UnavailableTopUpNetCallbackHandoff : ITopUpNetCallbackHandoff
{
    public Task HandoffAsync(NormalizedBillerCallback callback, CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("TopUpNet callback handoff is not configured.");
}
