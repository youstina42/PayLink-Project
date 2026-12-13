using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using PayLink.Api.Modules.BillerIntegration.Application.DTOs;
using PayLink.Api.Modules.BillerIntegration.Application.Interfaces;

namespace PayLink.Api.Modules.BillerIntegration.Infrastructure.Adapters;

public sealed class ElectroCoAdapter(HttpClient httpClient) : IBillerAdapter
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

        var meterNumber = GetMeterNumber(request.CustomerInputs);
        var payload = new InquiryRequest(meterNumber, request.ServiceId.ToString(), "EGP");

        try
        {
            using var response = await httpClient.PostAsJsonAsync(
                "/api/v1/inquiries", payload, JsonOptions, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            var result = JsonSerializer.Deserialize<InquiryResponse>(body, JsonOptions);

            if (result is null)
            {
                return InquiryFailure("INVALID_RESPONSE", "ElectroCo returned an empty response.");
            }

            if (string.Equals(result.Status, "succeeded", StringComparison.Ordinal) &&
                response.IsSuccessStatusCode &&
                !string.IsNullOrWhiteSpace(result.ProviderReference) &&
                string.Equals(result.Currency, "EGP", StringComparison.Ordinal) &&
                decimal.TryParse(
                    result.AmountDue,
                    NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture,
                    out var amount) &&
                amount >= 0m)
            {
                return new BillerInquiryResultDto(true, amount, result.Currency, result.ProviderReference, null, null);
            }

            return InquiryFailure(result.ErrorCode, result.Message ?? "ElectroCo inquiry was unsuccessful.");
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

        var payload = new PaymentRequest(
            request.ClientReference,
            request.ProviderReference,
            GetMeterNumber(request.CustomerInputs),
            request.ServiceId.ToString(),
            request.Amount.ToString(CultureInfo.InvariantCulture),
            "EGP");

        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(PaymentTimeout);

        try
        {
            using var response = await httpClient.PostAsJsonAsync(
                "/api/v1/payments", payload, JsonOptions, timeoutSource.Token);
            var body = await response.Content.ReadAsStringAsync(timeoutSource.Token);
            var result = JsonSerializer.Deserialize<PaymentResponse>(body, JsonOptions);

            if (result is null)
            {
                return PaymentUnknown("INVALID_RESPONSE", "ElectroCo returned an empty payment response.");
            }

            if (!response.IsSuccessStatusCode)
            {
                return PaymentUnknown("AMBIGUOUS_RESPONSE", "ElectroCo payment outcome could not be confirmed.");
            }

            if (string.Equals(result.Status, "succeeded", StringComparison.Ordinal))
            {
                return new BillerPaymentResultDto(BillerPaymentOutcome.Succeeded, null, null, null);
            }

            if (string.Equals(result.Status, "failed", StringComparison.Ordinal) &&
                !string.IsNullOrWhiteSpace(result.ErrorCode) &&
                ConfirmedRejectionCodes.Contains(result.ErrorCode))
            {
                return new BillerPaymentResultDto(
                    BillerPaymentOutcome.Failed, null, result.ErrorCode, result.Message);
            }

            return PaymentUnknown("AMBIGUOUS_RESPONSE", "ElectroCo payment outcome could not be confirmed.");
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

    private static string GetMeterNumber(IReadOnlyDictionary<string, string> customerInputs) =>
        customerInputs.TryGetValue("meterNumber", out var meterNumber)
            ? meterNumber
            : throw new ArgumentException("Customer input 'meterNumber' is required.", nameof(customerInputs));

    private static BillerInquiryResultDto InquiryFailure(string? code, string message) =>
        new(false, null, null, null, code, message);

    private static BillerPaymentResultDto PaymentUnknown(string code, string message) =>
        new(BillerPaymentOutcome.Unknown, null, code, message);

    private sealed record InquiryRequest(
        [property: JsonPropertyName("meterNumber")] string MeterNumber,
        [property: JsonPropertyName("serviceId")] string ServiceId,
        [property: JsonPropertyName("currency")] string Currency);

    private sealed record PaymentRequest(
        [property: JsonPropertyName("clientReference")] string ClientReference,
        [property: JsonPropertyName("providerReference")] string? ProviderReference,
        [property: JsonPropertyName("meterNumber")] string MeterNumber,
        [property: JsonPropertyName("serviceId")] string ServiceId,
        [property: JsonPropertyName("amount")] string Amount,
        [property: JsonPropertyName("currency")] string Currency);

    private sealed record InquiryResponse(
        string? Status,
        string? ProviderReference,
        string? AmountDue,
        string? Currency,
        string? ErrorCode,
        string? Message);

    private sealed record PaymentResponse(string? Status, string? ErrorCode, string? Message);
}
