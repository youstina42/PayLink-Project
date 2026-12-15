using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using PayLink.Api.Modules.BillerIntegration.Application.DTOs;
using PayLink.Api.Modules.BillerIntegration.Application.Interfaces;

namespace PayLink.Api.Modules.BillerIntegration.Infrastructure.Callbacks;

public sealed class TopUpNetCallbackProcessor(
    IConfiguration configuration,
    ITopUpNetCallbackHandoff handoff,
    TimeProvider timeProvider,
    ILogger<TopUpNetCallbackProcessor> logger) : IBillerCallbackProcessor
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private const long AllowedClockSkewSeconds = 300;

    public async Task<BillerCallbackProcessingResult> ProcessAsync(
        BillerCallbackProcessingRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var timestampHeader = request.Timestamp;
        var signatureHeader = request.Signature;
        var exactRequestBody = request.RawBody;
        var secret = configuration["BillerIntegration:TopUpNet:CallbackSecret"];
        if (string.IsNullOrWhiteSpace(secret))
        {
            logger.LogWarning("TopUpNet callback rejected: callback secret is not configured.");
            return BillerCallbackProcessingResult.Unavailable;
        }

        if (!long.TryParse(timestampHeader, NumberStyles.None, CultureInfo.InvariantCulture, out var timestamp) ||
            string.IsNullOrEmpty(signatureHeader) ||
            signatureHeader.Length != 64 ||
            signatureHeader.Any(character => !(character is >= '0' and <= '9' or >= 'a' and <= 'f')))
        {
            logger.LogWarning("TopUpNet callback rejected: invalid timestamp or signature header format.");
            return BillerCallbackProcessingResult.Invalid;
        }

        var now = timeProvider.GetUtcNow().ToUnixTimeSeconds();
        if (timestamp < now - AllowedClockSkewSeconds ||
            timestamp > now + AllowedClockSkewSeconds)
        {
            logger.LogWarning("TopUpNet callback rejected: timestamp outside allowed replay window.");
            return BillerCallbackProcessingResult.Invalid;
        }

        var timestampPrefix = Encoding.ASCII.GetBytes(timestampHeader + ".");
        var signedContent = new byte[timestampPrefix.Length + exactRequestBody.Length];
        Buffer.BlockCopy(timestampPrefix, 0, signedContent, 0, timestampPrefix.Length);
        Buffer.BlockCopy(exactRequestBody, 0, signedContent, timestampPrefix.Length, exactRequestBody.Length);

        byte[] suppliedSignature;
        try
        {
            suppliedSignature = Convert.FromHexString(signatureHeader);
        }
        catch (FormatException)
        {
            logger.LogWarning("TopUpNet callback rejected: signature header could not be decoded.");
            return BillerCallbackProcessingResult.Invalid;
        }

        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var expectedSignature = hmac.ComputeHash(signedContent);
        if (!CryptographicOperations.FixedTimeEquals(expectedSignature, suppliedSignature))
        {
            logger.LogWarning("TopUpNet callback rejected: HMAC signature verification failed.");
            return BillerCallbackProcessingResult.Invalid;
        }

        CallbackPayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<CallbackPayload>(exactRequestBody, JsonOptions);
        }
        catch (JsonException)
        {
            logger.LogWarning("TopUpNet callback rejected: payload JSON could not be parsed.");
            return BillerCallbackProcessingResult.Invalid;
        }

        if (payload is null ||
            string.IsNullOrWhiteSpace(payload.EventId) ||
            string.IsNullOrWhiteSpace(payload.ClientReference) ||
            string.IsNullOrWhiteSpace(payload.ProviderReference) ||
            !TryParseOffsetTimestamp(payload.OccurredAt, out var occurredAt))
        {
            logger.LogWarning("TopUpNet callback rejected: required payload fields are missing or invalid.");
            return BillerCallbackProcessingResult.Invalid;
        }

        var outcome = payload.Status switch
        {
            "success" => NormalizedBillerCallbackOutcome.Succeeded,
            "failed" => NormalizedBillerCallbackOutcome.Failed,
            _ => (NormalizedBillerCallbackOutcome?)null
        };
        if (outcome is null)
        {
            logger.LogWarning("TopUpNet callback rejected: unsupported callback status.");
            return BillerCallbackProcessingResult.Invalid;
        }
        if (outcome == NormalizedBillerCallbackOutcome.Failed &&
            string.IsNullOrWhiteSpace(payload.ErrorCode))
        {
            logger.LogWarning("TopUpNet callback rejected: failed callback missing error code.");
            return BillerCallbackProcessingResult.Invalid;
        }

        var normalized = new NormalizedBillerCallback(
            payload.EventId,
            payload.ClientReference,
            payload.ProviderReference,
            outcome.Value,
            payload.ErrorCode,
            payload.Message,
            occurredAt.ToUniversalTime());

        try
        {
            await handoff.HandoffAsync(normalized, cancellationToken);
            return BillerCallbackProcessingResult.Processed;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(
                "TopUpNet callback handoff failed during {Operation}; exception type {ExceptionType}.",
                nameof(ITopUpNetCallbackHandoff.HandoffAsync),
                exception.GetType().Name);
            return BillerCallbackProcessingResult.Unavailable;
        }
    }

    private sealed record CallbackPayload(
        string? EventId,
        string? ClientReference,
        string? ProviderReference,
        string? Status,
        string? OccurredAt,
        string? ErrorCode,
        string? Message);

    private static bool TryParseOffsetTimestamp(string? value, out DateTimeOffset timestamp)
    {
        timestamp = default;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var hasTimezone = value.EndsWith('Z') ||
            System.Text.RegularExpressions.Regex.IsMatch(value, @"[+-]\d{2}:\d{2}$",
                System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        return hasTimezone && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture,
            DateTimeStyles.None, out timestamp);
    }
}
