namespace PayLink.Api.Modules.BillerIntegration.Application.DTOs;

public sealed record BillerInquiryRequestDto(
    Guid ServiceId,
    IReadOnlyDictionary<string, string> CustomerInputs);

public sealed record BillerInquiryResultDto(
    bool IsSuccessful,
    decimal? AmountDue,
    string? Currency,
    string? ProviderReference,
    string? ErrorCode,
    string? ErrorMessage);
