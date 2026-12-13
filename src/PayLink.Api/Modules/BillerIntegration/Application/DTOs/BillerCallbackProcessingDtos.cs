namespace PayLink.Api.Modules.BillerIntegration.Application.DTOs;

public sealed record BillerCallbackProcessingRequest(
    string? Timestamp,
    string? Signature,
    byte[] RawBody);

public enum BillerCallbackProcessingResult
{
    Processed,
    Invalid,
    Unavailable
}
