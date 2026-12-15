namespace PayLink.Api.Modules.BillerIntegration.Application.DTOs;

public enum BillerPaymentOutcome
{
    Succeeded,
    Failed,
    Accepted,
    Unknown
}

public sealed record BillerPaymentRequestDto(
    Guid ServiceId,
    string ClientReference,
    decimal Amount,
    string Currency,
    IReadOnlyDictionary<string, string> CustomerInputs,
    string? ProviderReference = null);

public sealed record BillerPaymentStatusRequestDto(
    Guid ServiceId,
    string ClientReference,
    IReadOnlyDictionary<string, string> CustomerInputs,
    string? ProviderReference = null);

public sealed record BillerPaymentResultDto(
    BillerPaymentOutcome Outcome,
    string? ProviderReference,
    string? ErrorCode,
    string? ErrorMessage);
