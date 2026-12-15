using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using PayLink.Api.Modules.BillerIntegration.Application.DTOs;
using PayLink.Api.Modules.BillerIntegration.Infrastructure.Adapters;

namespace PayLink.Tests.BillerIntegration.Integration;

public sealed class DockerProviderIntegrationTests
{
    [DockerProviderIntegrationFact]
    public async Task ElectroCo_mock_handles_real_http_inquiry_and_payment()
    {
        using var client = CreateClient("PAYLINK_ELECTROCO_URL", "http://localhost:5101");
        var signingSecret = Environment.GetEnvironmentVariable("PAYLINK_ELECTROCO_SIGNING_SECRET")
            ?? Environment.GetEnvironmentVariable("ELECTROCO_SIGNING_SECRET");
        Assert.False(
            string.IsNullOrWhiteSpace(signingSecret),
            "Set PAYLINK_ELECTROCO_SIGNING_SECRET (or ELECTROCO_SIGNING_SECRET) to run ElectroCo Docker provider integration tests.");

        var adapter = new ElectroCoAdapter(client, new ElectroCoOptions
        {
            SigningSecret = signingSecret
        });
        var serviceId = Guid.Parse("11111111-1111-1111-1111-111111111111");

        var inquiry = await adapter.InquireAsync(new BillerInquiryRequestDto(
            serviceId,
            new Dictionary<string, string> { ["meterNumber"] = "M-HTTP-1" }));
        var payment = await adapter.SubmitPaymentAsync(new BillerPaymentRequestDto(
            serviceId,
            "electro-http-" + Guid.NewGuid().ToString("N"),
            25.00m,
            "EGP",
            new Dictionary<string, string> { ["meterNumber"] = "M-HTTP-1" }));
        var status = await adapter.QueryPaymentStatusAsync(new BillerPaymentStatusRequestDto(
            serviceId,
            "electro-status-" + Guid.NewGuid().ToString("N"),
            new Dictionary<string, string> { ["meterNumber"] = "M-HTTP-1" },
            payment.ProviderReference));

        Assert.True(inquiry.IsSuccessful);
        Assert.Equal(125.50m, inquiry.AmountDue);
        Assert.Equal(BillerPaymentOutcome.Succeeded, payment.Outcome);
        Assert.Equal(BillerPaymentOutcome.Succeeded, status.Outcome);

        using var invalidRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v2/inquiries")
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json")
        };
        invalidRequest.Headers.Add("X-Signature", new string('0', 64));
        using var rejected = await client.SendAsync(invalidRequest);
        Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);

        using var invalidPayment = new HttpRequestMessage(HttpMethod.Post, "/api/v2/payments")
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json")
        };
        invalidPayment.Headers.Add("X-Signature", new string('0', 64));
        using var rejectedPayment = await client.SendAsync(invalidPayment);
        Assert.Equal(HttpStatusCode.Unauthorized, rejectedPayment.StatusCode);

        var signatureForOriginalBody = Convert.ToHexStringLower(HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(signingSecret), Encoding.UTF8.GetBytes("{}")));
        using var modifiedBody = new HttpRequestMessage(HttpMethod.Post, "/api/v2/inquiries")
        {
            Content = new StringContent("{ }", Encoding.UTF8, "application/json")
        };
        modifiedBody.Headers.Add("X-Signature", signatureForOriginalBody);
        using var rejectedModifiedBody = await client.SendAsync(modifiedBody);
        Assert.Equal(HttpStatusCode.Unauthorized, rejectedModifiedBody.StatusCode);
    }

    [DockerProviderIntegrationFact]
    public async Task AquaCo_mock_enforces_the_inquired_outstanding_amount_over_real_http()
    {
        using var client = CreateClient("PAYLINK_AQUACO_URL", "http://localhost:5102");
        var adapter = new AquaCoAdapter(client);
        var serviceId = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var inputs = new Dictionary<string, string> { ["accountNumber"] = "ACCOUNT-HTTP-1" };
        var inquiry = await adapter.InquireAsync(new BillerInquiryRequestDto(serviceId, inputs));
        var withinBill = await adapter.SubmitPaymentAsync(new BillerPaymentRequestDto(
            serviceId, "aqua-http-in", 75.00m, "EGP", inputs, inquiry.ProviderReference));
        var status = await adapter.QueryPaymentStatusAsync(new BillerPaymentStatusRequestDto(
            serviceId, "aqua-http-in", inputs, withinBill.ProviderReference));
        var aboveBill = await adapter.SubmitPaymentAsync(new BillerPaymentRequestDto(
            serviceId, "aqua-http-over", 75.01m, "EGP", inputs, inquiry.ProviderReference));

        Assert.True(inquiry.IsSuccessful);
        Assert.Equal(75.00m, inquiry.AmountDue);
        Assert.Equal(BillerPaymentOutcome.Succeeded, withinBill.Outcome);
        Assert.Equal(BillerPaymentOutcome.Succeeded, status.Outcome);
        Assert.Equal(BillerPaymentOutcome.Failed, aboveBill.Outcome);
        Assert.Equal("AMT-409", aboveBill.ErrorCode);
    }

    [DockerProviderIntegrationTheory]
    [InlineData("25.00", "00")]
    [InlineData("75.00", "00")]
    [InlineData("75.01", "AMT-409")]
    [InlineData("0", "AMT-409")]
    [InlineData("-1", "AMT-409")]
    [InlineData(null, "AMT-409")]
    [InlineData("not-a-number", "AMT-409")]
    public async Task AquaCo_mock_validates_payment_amounts_over_real_http(
        string? amount,
        string expectedResultCode)
    {
        using var client = CreateClient("PAYLINK_AQUACO_URL", "http://localhost:5102");
        var soap = XNamespace.Get("http://schemas.xmlsoap.org/soap/envelope/");
        var aqua = XNamespace.Get("http://paylink.local/aquaco");
        var payment = new XElement(aqua + "PaymentRequest",
            new XElement(aqua + "AccountNumber", "ACCOUNT-HTTP-1"),
            new XElement(aqua + "ServiceCode", "11111111-1111-1111-1111-111111111111"),
            amount is null ? null : new XElement(aqua + "Amount", amount),
            new XElement(aqua + "Currency", "EGP"));
        var xml = new XDocument(new XElement(soap + "Envelope", new XElement(soap + "Body", payment)));
        using var request = new HttpRequestMessage(HttpMethod.Post, "/soap/billing")
        {
            Content = new StringContent(xml.ToString())
        };
        request.Content.Headers.ContentType =
            new System.Net.Http.Headers.MediaTypeHeaderValue("text/xml");
        request.Headers.Add("SOAPAction", "\"urn:AquaCo/Payment\"");

        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var result = XDocument.Parse(await response.Content.ReadAsStringAsync())
            .Descendants(aqua + "ResultCode")
            .Single()
            .Value;

        Assert.Equal(expectedResultCode, result);
    }

    [DockerProviderIntegrationFact]
    public async Task TopUpNet_mock_unknown_payment_callback_is_recorded_and_acknowledged()
    {
        var callbackUrl = Environment.GetEnvironmentVariable("PAYLINK_TOPUPNET_CALLBACK_URL")
            ?? "http://paylink-api:8080/api/biller-callbacks/topupnet";
        using var mockClient = CreateClient("PAYLINK_TOPUPNET_URL", "http://localhost:5103");
        var adapter = new TopUpNetAdapter(mockClient, callbackUrl);
        var clientReference = "topup-http-" + Guid.NewGuid().ToString("N");
        var result = await adapter.SubmitPaymentAsync(new BillerPaymentRequestDto(
            Guid.Parse("11111111-1111-1111-1111-111111111111"),
            clientReference,
            50.00m,
            "EGP",
            new Dictionary<string, string> { ["phoneNumber"] = "01000000000" }));
        var status = await adapter.QueryPaymentStatusAsync(new BillerPaymentStatusRequestDto(
            Guid.Parse("11111111-1111-1111-1111-111111111111"),
            clientReference,
            new Dictionary<string, string> { ["phoneNumber"] = "01000000000" },
            result.ProviderReference));

        Assert.Equal(BillerPaymentOutcome.Accepted, result.Outcome);
        Assert.False(string.IsNullOrWhiteSpace(result.ProviderReference));
        Assert.Equal(BillerPaymentOutcome.Succeeded, status.Outcome);

        using var deliveryResponse = await WaitForCallbackDeliveryAsync(mockClient, clientReference);
        Assert.Equal("completed", deliveryResponse.RootElement.GetProperty("state").GetString());
        var responseStatusCodes = deliveryResponse.RootElement.GetProperty("responseStatusCodes");
        Assert.NotEmpty(responseStatusCodes.EnumerateArray());
        Assert.All(
            responseStatusCodes.EnumerateArray(),
            statusCode => Assert.Equal((int)HttpStatusCode.OK, statusCode.GetInt32()));
    }

    private static async Task<JsonDocument> WaitForCallbackDeliveryAsync(HttpClient client, string clientReference)
    {
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(15);
        while (DateTimeOffset.UtcNow < deadline)
        {
            using var response = await client.GetAsync(
                $"/mock/callbacks/{Uri.EscapeDataString(clientReference)}/status");
            if (response.StatusCode == HttpStatusCode.OK)
                return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());

            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            await Task.Delay(TimeSpan.FromMilliseconds(50));
        }

        throw new TimeoutException("TopUpNet mock callback delivery did not complete within 15 seconds.");
    }

    private static HttpClient CreateClient(string environmentVariable, string defaultBaseAddress)
    {
        var baseAddress = Environment.GetEnvironmentVariable(environmentVariable) ?? defaultBaseAddress;
        return new HttpClient { BaseAddress = new Uri(baseAddress, UriKind.Absolute) };
    }
}

public sealed class DockerProviderIntegrationFactAttribute : FactAttribute
{
    public DockerProviderIntegrationFactAttribute()
    {
        DockerProviderIntegrationAttribute.ApplySkip(this);
    }
}

public sealed class DockerProviderIntegrationTheoryAttribute : TheoryAttribute
{
    public DockerProviderIntegrationTheoryAttribute()
    {
        DockerProviderIntegrationAttribute.ApplySkip(this);
    }
}

internal static class DockerProviderIntegrationAttribute
{
    public static void ApplySkip(FactAttribute attribute)
    {
        if (!string.Equals(
                Environment.GetEnvironmentVariable("PAYLINK_PROVIDER_INTEGRATION_TESTS"),
                "1",
                StringComparison.Ordinal))
        {
            attribute.Skip =
                "Set PAYLINK_PROVIDER_INTEGRATION_TESTS=1 when provider mocks and API are running in Docker.";
        }
    }
}
