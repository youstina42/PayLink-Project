using System.Net;
using System.Text.Json;
using PayLink.Api.Modules.BillerIntegration.Application.DTOs;
using PayLink.Api.Modules.BillerIntegration.Infrastructure.Adapters;

namespace PayLink.Tests.BillerIntegration.Unit;

public sealed class TopUpNetAdapterTests
{
    [Fact]
    public async Task Accepted_response_maps_to_accepted_and_request_matches_contract()
    {
        var handler = new FakeHandler((request, _) =>
        {
            Assert.Equal("https://topup.test/api/v1/topups", request.RequestUri!.ToString());
            using var json = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            var body = json.RootElement;
            Assert.Equal("client-1", body.GetProperty("clientReference").GetString());
            Assert.Equal("01000000000", body.GetProperty("phoneNumber").GetString());
            var amount = body.GetProperty("amount");
            Assert.Equal(JsonValueKind.String, amount.ValueKind);
            Assert.Equal("123.50", amount.GetString());
            Assert.Equal("EGP", body.GetProperty("currency").GetString());
            Assert.Equal("http://paylink-api:8080/api/biller-callbacks/topupnet", body.GetProperty("callbackUrl").GetString());
            return Task.FromResult(JsonResponse(HttpStatusCode.Accepted,
                """{"status":"accepted","clientReference":"client-1","providerReference":"provider-1"}"""));
        });

        var result = await Create(handler).SubmitPaymentAsync(Request());

        Assert.Equal(BillerPaymentOutcome.Accepted, result.Outcome);
        Assert.Equal("provider-1", result.ProviderReference);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, """{"status":"accepted","clientReference":"client-1","providerReference":"p1"}""")]
    [InlineData(HttpStatusCode.Accepted, "not-json")]
    [InlineData(HttpStatusCode.Accepted, """{"status":"pending","clientReference":"client-1","providerReference":"p1"}""")]
    [InlineData(HttpStatusCode.Accepted, """{"status":"accepted","clientReference":"other","providerReference":"p1"}""")]
    [InlineData(HttpStatusCode.Accepted, """{"status":"accepted","clientReference":"client-1","providerReference":""}""")]
    public async Task Unexpected_or_malformed_response_maps_to_unknown(HttpStatusCode status, string body)
    {
        var result = await Create(Respond(status, body)).SubmitPaymentAsync(Request());

        Assert.Equal(BillerPaymentOutcome.Unknown, result.Outcome);
    }

    [Fact]
    public async Task Transport_failure_maps_to_unknown()
    {
        var result = await Create(new FakeHandler((_, _) => throw new HttpRequestException()))
            .SubmitPaymentAsync(Request());

        Assert.Equal(BillerPaymentOutcome.Unknown, result.Outcome);
    }

    [Fact]
    public async Task Initial_request_timeout_maps_to_unknown()
    {
        var handler = new FakeHandler(async (_, token) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            throw new InvalidOperationException();
        });

        var result = await Create(handler).SubmitPaymentAsync(Request());

        Assert.Equal(BillerPaymentOutcome.Unknown, result.Outcome);
        Assert.Equal("TIMEOUT", result.ErrorCode);
    }

    [Fact]
    public async Task Rejection_response_without_approved_response_contract_maps_to_unknown()
    {
        var result = await Create(Respond(HttpStatusCode.UnprocessableEntity,
                """{"status":"failed","errorCode":"MOCK_REJECTED"}"""))
            .SubmitPaymentAsync(Request());

        Assert.Equal(BillerPaymentOutcome.Unknown, result.Outcome);
    }

    [Fact]
    public async Task Inquiry_is_reported_as_unsupported()
    {
        var result = await Create(Respond(HttpStatusCode.Accepted, "{}"))
            .InquireAsync(new BillerInquiryRequestDto(Guid.NewGuid(), new Dictionary<string, string>()));

        Assert.False(result.IsSuccessful);
        Assert.Equal("INQUIRY_NOT_SUPPORTED", result.ErrorCode);
    }

    private static TopUpNetAdapter Create(FakeHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://topup.test") },
            "http://paylink-api:8080/api/biller-callbacks/topupnet");

    private static FakeHandler Respond(HttpStatusCode status, string body) =>
        new((_, _) => Task.FromResult(JsonResponse(status, body)));

    private static HttpResponseMessage JsonResponse(HttpStatusCode status, string body) => new(status)
    {
        Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json")
    };

    private static BillerPaymentRequestDto Request() => new(
        Guid.Parse("11111111-1111-1111-1111-111111111111"), "client-1", 123.5m, "EGP",
        new Dictionary<string, string> { ["phoneNumber"] = "01000000000" });

    private sealed class FakeHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            send(request, token);
    }
}
