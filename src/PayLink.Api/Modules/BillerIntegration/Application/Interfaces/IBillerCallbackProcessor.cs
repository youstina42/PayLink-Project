using PayLink.Api.Modules.BillerIntegration.Application.DTOs;

namespace PayLink.Api.Modules.BillerIntegration.Application.Interfaces;

public interface IBillerCallbackProcessor
{
    Task<BillerCallbackProcessingResult> ProcessAsync(
        BillerCallbackProcessingRequest request,
        CancellationToken cancellationToken = default);
}
