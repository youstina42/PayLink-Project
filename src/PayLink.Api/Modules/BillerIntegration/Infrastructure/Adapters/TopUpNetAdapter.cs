using System.Net.Http.Json;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using PayLink.Api.Modules.BillerIntegration.Application.DTOs;
using PayLink.Api.Modules.BillerIntegration.Application.Interfaces;

namespace PayLink.Api.Modules.BillerIntegration.Infrastructure.Adapters;

public sealed class TopUpNetAdapter(HttpClient httpClient, string callbackUrl) : IBillerProviderAdapter
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan PaymentTimeout = TimeSpan.FromSeconds(10);

    public string AdapterKey => "topupnet";

    public Task<BillerInquiryResultDto> InquireAsync(
        BillerInquiryRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Task.FromResult(new BillerInquiryResultDto(
            false, null, null, null, "INQUIRY_NOT_SUPPORTED", "TopUpNet does not support bill inquiries."));
    }

    public async Task<BillerPaymentResultDto> SubmitPaymentAsync(
        BillerPaymentRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.CustomerInputs.TryGetValue("phoneNumber", out var phoneNumber) ||
            string.IsNullOrWhiteSpace(phoneNumber))
        {
            throw new ArgumentException("Customer input 'phoneNumber' is required.", nameof(request));
        }

        var payload = new TopUpRequest(
            request.ClientReference,
            phoneNumber,
            request.Amount.ToString("F2", CultureInfo.InvariantCulture),
            request.Currency,
            callbackUrl);

        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(PaymentTimeout);

        try
        {
            using var response = await httpClient.PostAsJsonAsync(
                "/api/v1/topups", payload, JsonOptions, timeoutSource.Token);
            var body = await response.Content.ReadAsStringAsync(timeoutSource.Token);
            var result = JsonSerializer.Deserialize<TopUpResponse>(body, JsonOptions);

            if (response.StatusCode == System.Net.HttpStatusCode.Accepted &&
                result is not null &&
                string.Equals(result.Status, "accepted", StringComparison.Ordinal) &&
                string.Equals(result.ClientReference, request.ClientReference, StringComparison.Ordinal) &&
                !string.IsNullOrWhiteSpace(result.ProviderReference))
            {
                return new BillerPaymentResultDto(
                    BillerPaymentOutcome.Accepted, result.ProviderReference, null, null);
            }

            return Unknown("AMBIGUOUS_RESPONSE", "TopUpNet did not confirm an accepted request.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return Unknown("TIMEOUT", "TopUpNet response timed out; outcome is not confirmed.");
        }
        catch (HttpRequestException)
        {
            return Unknown("CONNECTION_FAILURE", "TopUpNet outcome could not be confirmed.");
        }
        catch (JsonException)
        {
            return Unknown("INVALID_RESPONSE", "TopUpNet returned an invalid response.");
        }
    }

    public async Task<BillerPaymentResultDto> QueryPaymentStatusAsync(
        BillerPaymentStatusRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(PaymentTimeout);

        try
        {
            var path = $"/api/v1/topups/{Uri.EscapeDataString(request.ClientReference)}";
            using var response = await httpClient.GetAsync(path, timeoutSource.Token);
            if (!response.IsSuccessStatusCode)
            {
                return Unknown("AMBIGUOUS_RESPONSE", "TopUpNet payment status could not be confirmed.");
            }

            var body = await response.Content.ReadAsStringAsync(timeoutSource.Token);
            var result = JsonSerializer.Deserialize<TopUpStatusResponse>(body, JsonOptions);
            if (result is null ||
                !string.Equals(result.ClientReference, request.ClientReference, StringComparison.Ordinal))
            {
                return Unknown("INVALID_RESPONSE", "TopUpNet returned an invalid status response.");
            }

            if (string.Equals(result.Status, "succeeded", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(result.Status, "success", StringComparison.OrdinalIgnoreCase))
            {
                return new BillerPaymentResultDto(
                    BillerPaymentOutcome.Succeeded,
                    result.ProviderReference ?? request.ProviderReference,
                    null,
                    result.Message);
            }

            if (string.Equals(result.Status, "failed", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(result.ErrorCode))
            {
                return new BillerPaymentResultDto(
                    BillerPaymentOutcome.Failed,
                    result.ProviderReference ?? request.ProviderReference,
                    result.ErrorCode,
                    result.Message ?? "TopUpNet reported that the payment failed.");
            }

            if (string.Equals(result.Status, "pending", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(result.Status, "accepted", StringComparison.OrdinalIgnoreCase))
            {
                return new BillerPaymentResultDto(
                    BillerPaymentOutcome.Accepted,
                    result.ProviderReference ?? request.ProviderReference,
                    null,
                    result.Message ?? "TopUpNet top-up is still processing.");
            }

            return Unknown("AMBIGUOUS_RESPONSE", "TopUpNet payment status could not be confirmed.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return Unknown("TIMEOUT", "TopUpNet status query timed out; outcome is not confirmed.");
        }
        catch (HttpRequestException)
        {
            return Unknown("CONNECTION_FAILURE", "TopUpNet status could not be confirmed.");
        }
        catch (JsonException)
        {
            return Unknown("INVALID_RESPONSE", "TopUpNet returned an invalid status response.");
        }
    }

    private static BillerPaymentResultDto Unknown(string code, string message) =>
        new(BillerPaymentOutcome.Unknown, null, code, message);

    private sealed record TopUpRequest(
        [property: JsonPropertyName("clientReference")] string ClientReference,
        [property: JsonPropertyName("phoneNumber")] string PhoneNumber,
        [property: JsonPropertyName("amount")] string Amount,
        [property: JsonPropertyName("currency")] string Currency,
        [property: JsonPropertyName("callbackUrl")] string CallbackUrl);

    private sealed record TopUpResponse(string? Status, string? ClientReference, string? ProviderReference);

    private sealed record TopUpStatusResponse(
        string? Status,
        string? ClientReference,
        string? ProviderReference,
        string? ErrorCode,
        string? Message);
}
