using PayLink.Api.Modules.BillerIntegration.Application.DTOs;

namespace PayLink.Api.Modules.BillerIntegration.Application.Interfaces;

/// <summary>Person 3 implements this boundary to apply authenticated provider callbacks.</summary>
public interface ITopUpNetCallbackHandoff
{
    Task HandoffAsync(NormalizedBillerCallback callback, CancellationToken cancellationToken = default);
}
