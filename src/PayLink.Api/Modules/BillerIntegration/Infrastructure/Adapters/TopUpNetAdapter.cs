using System.Net.Http.Json;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using PayLink.Api.Modules.BillerIntegration.Application.DTOs;
using PayLink.Api.Modules.BillerIntegration.Application.Interfaces;

namespace PayLink.Api.Modules.BillerIntegration.Infrastructure.Adapters;

public sealed class TopUpNetAdapter(HttpClient httpClient, string callbackUrl) : IBillerAdapter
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

    private static BillerPaymentResultDto Unknown(string code, string message) =>
        new(BillerPaymentOutcome.Unknown, null, code, message);

    private sealed record TopUpRequest(
        [property: JsonPropertyName("clientReference")] string ClientReference,
        [property: JsonPropertyName("phoneNumber")] string PhoneNumber,
        [property: JsonPropertyName("amount")] string Amount,
        [property: JsonPropertyName("currency")] string Currency,
        [property: JsonPropertyName("callbackUrl")] string CallbackUrl);

    private sealed record TopUpResponse(string? Status, string? ClientReference, string? ProviderReference);
}
