namespace PayLink.Api.Modules.Payments.Application.DTOs;

/// <summary>
/// The outcome reported by a biller adapter for one payment dispatch.
/// </summary>
public enum BillerDispatchStatus
{
    /// <summary>The biller accepted and confirmed the payment.</summary>
    Succeeded,

    /// <summary>The biller definitively refused the payment.</summary>
    Failed,

    /// <summary>The outcome is unknown (timeout, transport failure, ambiguous reply).</summary>
    Unknown,

    /// <summary>The payment was accepted for deferred processing (for example a batch biller).</summary>
    Pending
}

/// <summary>
/// Everything an adapter needs to send one payment to a biller. No wallet or
/// database entities are passed across the adapter boundary.
/// </summary>
public sealed record BillerDispatchRequest(
    Guid PaymentId,
    string Reference,
    Guid ServiceId,
    string AdapterKey,
    decimal Amount,
    decimal Total,
    string Currency,
    IReadOnlyDictionary<string, string> Inputs,
    string? ProviderReference = null);

/// <summary>
/// The normalized biller response. Adapters translate protocol-specific replies
/// into this contract so the payment pipeline never depends on a biller format.
/// </summary>
public sealed record BillerDispatchResult(
    BillerDispatchStatus Status,
    string? ProviderReference,
    string? ErrorCode,
    string? Message,
    string? RawResponse)
{
    public bool IsDefinitiveFailure
    {
        get
        {
            if (Status != BillerDispatchStatus.Failed || string.IsNullOrWhiteSpace(ErrorCode))
            {
                return false;
            }

            var normalizedStatusText = $"{ErrorCode} {Message}"
                .Replace("_", string.Empty, StringComparison.Ordinal)
                .Replace("-", string.Empty, StringComparison.Ordinal)
                .Replace(" ", string.Empty, StringComparison.Ordinal)
                .ToUpperInvariant();

            return !normalizedStatusText.Contains("NOTFOUND", StringComparison.Ordinal) &&
                   !normalizedStatusText.Contains("404", StringComparison.Ordinal);
        }
    }

    public static BillerDispatchResult Succeeded(string? providerReference, string? message = null) =>
        new(BillerDispatchStatus.Succeeded, providerReference, null, message, message);

    public static BillerDispatchResult Failed(string errorCode, string message, string? rawResponse = null) =>
        new(BillerDispatchStatus.Failed, null, errorCode, message, rawResponse);

    public static BillerDispatchResult Unknown(string errorCode, string message) =>
        new(BillerDispatchStatus.Unknown, null, errorCode, message, null);

    public static BillerDispatchResult Pending(string? message = null, string? providerReference = null) =>
        new(BillerDispatchStatus.Pending, providerReference, null, message, message);
}
