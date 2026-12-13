using System.Net;
using System.Text;
using System.Xml.Linq;
using PayLink.Api.Modules.BillerIntegration.Application.DTOs;
using PayLink.Api.Modules.BillerIntegration.Infrastructure.Adapters;

namespace PayLink.Tests.BillerIntegration.Unit;

public sealed class AquaCoAdapterTests
{
    private static readonly XNamespace Soap = "http://schemas.xmlsoap.org/soap/envelope/";
    private static readonly XNamespace Aqua = "http://paylink.local/aquaco";

    [Fact]
    public async Task Inquiry_maps_xml_fields_and_parses_success()
    {
        var handler = new FakeHandler((request, _) =>
        {
            Assert.Equal("/soap/billing", request.RequestUri!.AbsolutePath);
            Assert.Equal("\"urn:AquaCo/Inquiry\"", request.Headers.GetValues("SOAPAction").Single());
            var xml = XDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            var operation = xml.Descendants(Aqua + "InquiryRequest").Single();
            Assert.Equal("account-9", operation.Element(Aqua + "AccountNumber")!.Value);
            Assert.Equal("11111111-1111-1111-1111-111111111111", operation.Element(Aqua + "ServiceCode")!.Value);
            return Task.FromResult(XmlResponse(HttpStatusCode.OK, Response("InquiryResponse", "00", inquiry: true)));
        });

        var result = await Create(handler).InquireAsync(Inquiry());

        Assert.True(result.IsSuccessful);
        Assert.Equal(75.25m, result.AmountDue);
        Assert.Equal("aqua-ref", result.ProviderReference);
        Assert.Equal("EGP", result.Currency);
    }

    [Fact]
    public async Task Payment_maps_xml_fields_and_parses_success()
    {
        var handler = new FakeHandler((request, _) =>
        {
            Assert.Equal("\"urn:AquaCo/Payment\"", request.Headers.GetValues("SOAPAction").Single());
            var xml = XDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            var operation = xml.Descendants(Aqua + "PaymentRequest").Single();
            Assert.Equal("account-9", operation.Element(Aqua + "AccountNumber")!.Value);
            Assert.Equal("aqua-ref", operation.Element(Aqua + "Reference")!.Value);
            Assert.Equal("75.25", operation.Element(Aqua + "Amount")!.Value);
            Assert.Equal("EGP", operation.Element(Aqua + "Currency")!.Value);
            return Task.FromResult(XmlResponse(HttpStatusCode.OK, Response("PaymentResponse", "00")));
        });

        var result = await Create(handler).SubmitPaymentAsync(Payment());

        Assert.Equal(BillerPaymentOutcome.Succeeded, result.Outcome);
    }

    [Theory]
    [InlineData("ACCT-404")]
    [InlineData("BILL-410")]
    [InlineData("AMT-409")]
    public async Task Documented_payment_rejections_map_to_failed(string resultCode)
    {
        var result = await Create(Respond(HttpStatusCode.OK, Response("PaymentResponse", resultCode)))
            .SubmitPaymentAsync(Payment());

        Assert.Equal(BillerPaymentOutcome.Failed, result.Outcome);
        Assert.Equal(resultCode, result.ErrorCode);
    }

    [Fact]
    public async Task Explicit_provider_rejection_in_client_error_response_maps_to_failed()
    {
        var result = await Create(Respond(HttpStatusCode.UnprocessableEntity,
                Response("PaymentResponse", "AMT-409")))
            .SubmitPaymentAsync(Payment());

        Assert.Equal(BillerPaymentOutcome.Failed, result.Outcome);
        Assert.Equal("AMT-409", result.ErrorCode);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task Non_positive_payment_amount_maps_to_confirmed_local_rejection(decimal amount)
    {
        var request = Payment() with { Amount = amount };
        var result = await Create(new FakeHandler((_, _) =>
                throw new InvalidOperationException("Provider should not be called.")))
            .SubmitPaymentAsync(request);

        Assert.Equal(BillerPaymentOutcome.Failed, result.Outcome);
        Assert.Equal("AMT-409", result.ErrorCode);
    }

    [Fact]
    public async Task Provider_system_error_maps_to_unknown()
    {
        var result = await Create(Respond(HttpStatusCode.OK, Response("PaymentResponse", "SYS-500")))
            .SubmitPaymentAsync(Payment());

        Assert.Equal(BillerPaymentOutcome.Unknown, result.Outcome);
        Assert.Equal("SYS-500", result.ErrorCode);
    }

    [Theory]
    [InlineData("ACCT-404")]
    [InlineData("BILL-410")]
    [InlineData("AMT-409")]
    [InlineData("SYS-500")]
    public async Task Documented_inquiry_error_codes_are_unsuccessful(string resultCode)
    {
        var result = await Create(Respond(HttpStatusCode.OK, Response("InquiryResponse", resultCode, inquiry: true)))
            .InquireAsync(Inquiry());

        Assert.False(result.IsSuccessful);
        Assert.Equal(resultCode, result.ErrorCode);
    }

    [Fact]
    public async Task Malformed_xml_maps_to_unknown()
    {
        var result = await Create(Respond(HttpStatusCode.OK, "<broken"))
            .SubmitPaymentAsync(Payment());

        Assert.Equal(BillerPaymentOutcome.Unknown, result.Outcome);
    }

    [Fact]
    public async Task Soap_fault_maps_to_unknown_without_exposing_fault_text()
    {
        var fault = new XDocument(new XElement(Soap + "Envelope", new XElement(Soap + "Body",
            new XElement(Soap + "Fault", new XElement("faultstring", "sensitive upstream detail"))))).ToString();
        var result = await Create(Respond(HttpStatusCode.OK, fault)).SubmitPaymentAsync(Payment());

        Assert.Equal(BillerPaymentOutcome.Unknown, result.Outcome);
        Assert.DoesNotContain("sensitive upstream detail", result.ErrorMessage);
    }

    [Fact]
    public async Task Non_success_http_payment_maps_to_unknown()
    {
        var result = await Create(Respond(HttpStatusCode.InternalServerError,
                Response("PaymentResponse", "ACCT-404")))
            .SubmitPaymentAsync(Payment());

        Assert.Equal(BillerPaymentOutcome.Unknown, result.Outcome);
    }

    [Fact]
    public async Task Payment_timeout_maps_to_unknown()
    {
        var handler = new FakeHandler(async (_, token) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            throw new InvalidOperationException();
        });

        var result = await Create(handler).SubmitPaymentAsync(Payment());

        Assert.Equal(BillerPaymentOutcome.Unknown, result.Outcome);
        Assert.Equal("TIMEOUT", result.ErrorCode);
    }

    [Fact]
    public async Task Caller_cancellation_propagates()
    {
        using var source = new CancellationTokenSource();
        var handler = new FakeHandler((_, token) =>
        {
            source.Cancel();
            return Task.FromCanceled<HttpResponseMessage>(token);
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Create(handler).SubmitPaymentAsync(Payment(), source.Token));
    }

    [Fact]
    public async Task Payment_connection_failure_maps_to_unknown()
    {
        var result = await Create(new FakeHandler((_, _) => throw new HttpRequestException("lost connection")))
            .SubmitPaymentAsync(Payment());

        Assert.Equal(BillerPaymentOutcome.Unknown, result.Outcome);
    }

    private static AquaCoAdapter Create(FakeHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("http://aquaco.test") });

    private static FakeHandler Respond(HttpStatusCode status, string body) =>
        new((_, _) => Task.FromResult(XmlResponse(status, body)));

    private static HttpResponseMessage XmlResponse(HttpStatusCode status, string body) => new(status)
    {
        Content = new StringContent(body, Encoding.UTF8, "text/xml")
    };

    private static string Response(string name, string code, bool inquiry = false)
    {
        var response = new XElement(Aqua + name,
            new XElement(Aqua + "ResultCode", code),
            new XElement(Aqua + "ResultText", code == "00" ? "Approved" : "Rejected"),
            new XElement(Aqua + "Reference", "aqua-ref"));
        if (inquiry)
        {
            response.Add(new XElement(Aqua + "OutstandingAmount", "75.25"));
            response.Add(new XElement(Aqua + "Currency", "EGP"));
        }

        return new XDocument(new XElement(Soap + "Envelope", new XElement(Soap + "Body", response))).ToString();
    }

    private static BillerInquiryRequestDto Inquiry() => new(
        Guid.Parse("11111111-1111-1111-1111-111111111111"),
        new Dictionary<string, string> { ["accountNumber"] = "account-9" });

    private static BillerPaymentRequestDto Payment() => new(
        Guid.Parse("11111111-1111-1111-1111-111111111111"), "client-9", 75.25m, "EGP",
        new Dictionary<string, string> { ["accountNumber"] = "account-9" }, "aqua-ref");

    private sealed class FakeHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            send(request, token);
    }
}
