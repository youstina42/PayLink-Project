namespace PayLink.Api.Modules.BillerIntegration.Application.DTOs;

public enum NormalizedBillerCallbackOutcome
{
    Succeeded,
    Failed
}

public sealed record NormalizedBillerCallback(
    string EventId,
    string ClientReference,
    string ProviderReference,
    NormalizedBillerCallbackOutcome Outcome,
    string? ErrorCode,
    string? Message,
    DateTimeOffset OccurredAt);
