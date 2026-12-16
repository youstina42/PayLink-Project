using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using PayLink.Api.Modules.BillerIntegration.Application.DTOs;
using PayLink.Api.Modules.BillerIntegration.Application.Interfaces;

namespace PayLink.Api.Modules.BillerIntegration.Infrastructure.Adapters;

public sealed class ElectroCoAdapter(HttpClient httpClient, ElectroCoOptions options) : IBillerProviderAdapter
{
    private static readonly TimeSpan PaymentTimeout = TimeSpan.FromSeconds(10);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly HashSet<string> ConfirmedRejectionCodes = new(StringComparer.Ordinal)
    {
        "METER_NOT_FOUND",
        "BILL_ALREADY_SETTLED",
        "INVALID_AMOUNT",
        "SERVICE_UNAVAILABLE"
    };

    public string AdapterKey => "electroco";

    public async Task<BillerInquiryResultDto> InquireAsync(
        BillerInquiryRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var payload = new InquiryRequest(GetMeterNumber(request.CustomerInputs), request.ServiceId.ToString(), "EGP");
        try
        {
            using var response = await SendSignedAsync("/api/v2/inquiries", payload, cancellationToken);
            var result = await response.Content.ReadFromJsonAsync<InquiryResponse>(JsonOptions, cancellationToken);
            if (result is null)
                return InquiryFailure("INVALID_RESPONSE", "ElectroCo returned an empty response.");

            if (response.IsSuccessStatusCode && result.InquiryStatus == "SUCCESS" &&
                !string.IsNullOrWhiteSpace(result.ProviderReference) && result.CurrencyCode == "EGP" &&
                result.AmountDueInPiasters >= 0 && TryPiastersToEgp(result.AmountDueInPiasters, out var amount))
            {
                return new BillerInquiryResultDto(true, amount, result.CurrencyCode,
                    result.ProviderReference, null, null);
            }

            return InquiryFailure(result.ErrorCode, result.ErrorMessage ?? "ElectroCo inquiry was unsuccessful.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or OperationCanceledException)
        {
            return InquiryFailure("ELECTROCO_UNAVAILABLE", "ElectroCo inquiry could not be completed.");
        }
    }

    public async Task<BillerPaymentResultDto> SubmitPaymentAsync(
        BillerPaymentRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!TryEgpToPiasters(request.Amount, out var amountInPiasters))
            return new BillerPaymentResultDto(
                BillerPaymentOutcome.Failed,
                null,
                "INVALID_AMOUNT",
                "Payment amount must be representable in whole piasters.");

        var payload = new PaymentRequest(request.ClientReference, request.ProviderReference,
            GetMeterNumber(request.CustomerInputs), request.ServiceId.ToString(), amountInPiasters, "EGP");
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(PaymentTimeout);

        try
        {
            using var response = await SendSignedAsync("/api/v2/payments", payload, timeoutSource.Token);
            var result = await response.Content.ReadFromJsonAsync<PaymentResponse>(JsonOptions, timeoutSource.Token);
            if (result is null)
                return PaymentUnknown("INVALID_RESPONSE", "ElectroCo returned an empty payment response.");

            if (!response.IsSuccessStatusCode)
                return PaymentUnknown("AMBIGUOUS_RESPONSE", "ElectroCo payment outcome could not be confirmed.");

            if (result.PaymentStatus == "SUCCEEDED")
                return new BillerPaymentResultDto(BillerPaymentOutcome.Succeeded,
                    result.ProviderTransactionId, null, null);

            if (result.PaymentStatus == "FAILED" && result.ErrorCode is not null &&
                ConfirmedRejectionCodes.Contains(result.ErrorCode))
                return new BillerPaymentResultDto(BillerPaymentOutcome.Failed, null,
                    result.ErrorCode, result.ErrorMessage);

            return PaymentUnknown(result.ErrorCode ?? "AMBIGUOUS_RESPONSE",
                result.ErrorMessage ?? "ElectroCo payment outcome could not be confirmed.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return PaymentUnknown("TIMEOUT", "ElectroCo payment request timed out.");
        }
        catch (HttpRequestException)
        {
            return PaymentUnknown("CONNECTION_FAILURE", "ElectroCo payment outcome could not be confirmed.");
        }
        catch (JsonException)
        {
            return PaymentUnknown("INVALID_RESPONSE", "ElectroCo returned an invalid payment response.");
        }
    }

    public async Task<BillerPaymentResultDto> QueryPaymentStatusAsync(
        BillerPaymentStatusRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var payload = new PaymentStatusRequest(request.ClientReference, request.ProviderReference);
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(PaymentTimeout);

        try
        {
            using var response = await SendSignedAsync("/api/v2/payments/status", payload, timeoutSource.Token);
            var result = await response.Content.ReadFromJsonAsync<PaymentResponse>(JsonOptions, timeoutSource.Token);
            if (result is null)
                return PaymentUnknown("INVALID_RESPONSE", "ElectroCo returned an empty status response.");

            if (!response.IsSuccessStatusCode)
                return PaymentUnknown("AMBIGUOUS_RESPONSE", "ElectroCo payment status could not be confirmed.");

            if (result.PaymentStatus == "SUCCEEDED")
                return new BillerPaymentResultDto(BillerPaymentOutcome.Succeeded,
                    result.ProviderTransactionId ?? request.ProviderReference, null, null);

            if (result.PaymentStatus is "PENDING" or "PROCESSING")
                return new BillerPaymentResultDto(BillerPaymentOutcome.Accepted,
                    result.ProviderTransactionId ?? request.ProviderReference,
                    result.ErrorCode,
                    result.ErrorMessage ?? "ElectroCo payment is still pending.");

            if (result.PaymentStatus == "FAILED" && result.ErrorCode is not null &&
                ConfirmedRejectionCodes.Contains(result.ErrorCode))
                return new BillerPaymentResultDto(BillerPaymentOutcome.Failed, null,
                    result.ErrorCode, result.ErrorMessage);

            return PaymentUnknown(result.ErrorCode ?? "AMBIGUOUS_RESPONSE",
                result.ErrorMessage ?? "ElectroCo payment status could not be confirmed.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return PaymentUnknown("TIMEOUT", "ElectroCo payment status query timed out.");
        }
        catch (HttpRequestException)
        {
            return PaymentUnknown("CONNECTION_FAILURE", "ElectroCo payment status could not be confirmed.");
        }
        catch (JsonException)
        {
            return PaymentUnknown("INVALID_RESPONSE", "ElectroCo returned an invalid status response.");
        }
    }

    private async Task<HttpResponseMessage> SendSignedAsync<T>(string path, T payload, CancellationToken cancellationToken)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions);
        var signature = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(options.SigningSecret), body));
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new ByteArrayContent(body)
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Add("X-Signature", signature);
        return await httpClient.SendAsync(request, cancellationToken);
    }

    internal static bool TryEgpToPiasters(decimal egp, out long piasters)
    {
        piasters = 0;
        if (egp < 0m) return false;
        try
        {
            var scaled = egp * 100m;
            if (scaled != decimal.Truncate(scaled) || scaled > long.MaxValue) return false;
            piasters = decimal.ToInt64(scaled);
            return true;
        }
        catch (OverflowException)
        {
            return false;
        }
    }

    private static bool TryPiastersToEgp(long piasters, out decimal egp)
    {
        egp = 0m;
        if (piasters < 0) return false;
        try { egp = piasters / 100m; return true; }
        catch (OverflowException) { return false; }
    }

    private static string GetMeterNumber(IReadOnlyDictionary<string, string> customerInputs) =>
        customerInputs.TryGetValue("meterNumber", out var meterNumber)
            ? meterNumber
            : throw new ArgumentException("Customer input 'meterNumber' is required.", nameof(customerInputs));

    private static BillerInquiryResultDto InquiryFailure(string? code, string message) =>
        new(false, null, null, null, code, message);

    private static BillerPaymentResultDto PaymentUnknown(string code, string message) =>
        new(BillerPaymentOutcome.Unknown, null, code, message);

    private sealed record InquiryRequest(
        [property: JsonPropertyName("meterId")] string MeterId,
        [property: JsonPropertyName("serviceIdentifier")] string ServiceIdentifier,
        [property: JsonPropertyName("currencyCode")] string CurrencyCode);

    private sealed record PaymentRequest(
        [property: JsonPropertyName("clientReference")] string ClientReference,
        [property: JsonPropertyName("providerReference")] string? ProviderReference,
        [property: JsonPropertyName("meterId")] string MeterId,
        [property: JsonPropertyName("serviceIdentifier")] string ServiceIdentifier,
        [property: JsonPropertyName("amountInPiasters")] long AmountInPiasters,
        [property: JsonPropertyName("currencyCode")] string CurrencyCode);

    private sealed record PaymentStatusRequest(
        [property: JsonPropertyName("clientReference")] string ClientReference,
        [property: JsonPropertyName("providerReference")] string? ProviderReference);

    private sealed record InquiryResponse(string? InquiryStatus, string? ProviderReference,
        long AmountDueInPiasters, string? CurrencyCode, string? ErrorCode, string? ErrorMessage);
    private sealed record PaymentResponse(string? PaymentStatus, string? ProviderTransactionId,
        string? ErrorCode, string? ErrorMessage);
}

public sealed class ElectroCoOptions
{
    public string SigningSecret { get; init; } = string.Empty;
}
