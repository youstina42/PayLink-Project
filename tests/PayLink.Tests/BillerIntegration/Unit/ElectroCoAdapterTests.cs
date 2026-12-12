using System.Net;
using System.Text;
using System.Text.Json;
using PayLink.Api.Modules.BillerIntegration.Application.DTOs;
using PayLink.Api.Modules.BillerIntegration.Infrastructure.Adapters;

namespace PayLink.Tests.BillerIntegration.Unit;

public sealed class ElectroCoAdapterTests
{
    [Fact]
    public async Task Inquiry_success_maps_response_and_request()
    {
        var handler = new FakeHandler((request, _) =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("https://electroco.test/api/v1/inquiries", request.RequestUri!.ToString());
            using var json = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            Assert.Equal("M-123", json.RootElement.GetProperty("meterNumber").GetString());
            Assert.Equal("11111111-1111-1111-1111-111111111111", json.RootElement.GetProperty("serviceId").GetString());
            Assert.Equal("EGP", json.RootElement.GetProperty("currency").GetString());

            return Task.FromResult(JsonResponse(HttpStatusCode.OK,
                """{"status":"succeeded","providerReference":"provider-1","amountDue":"125.50","currency":"EGP"}"""));
        });

        var result = await CreateAdapter(handler).InquireAsync(InquiryRequest());

        Assert.True(result.IsSuccessful);
        Assert.Equal(125.50m, result.AmountDue);
        Assert.Equal("EGP", result.Currency);
        Assert.Equal("provider-1", result.ProviderReference);
    }

    [Fact]
    public async Task Inquiry_rejection_maps_to_unsuccessful_result()
    {
        var adapter = CreateAdapter(RespondWith(HttpStatusCode.BadRequest,
            """{"status":"failed","errorCode":"METER_NOT_FOUND","message":"Unknown meter"}"""));

        var result = await adapter.InquireAsync(InquiryRequest());

        Assert.False(result.IsSuccessful);
        Assert.Equal("METER_NOT_FOUND", result.ErrorCode);
        Assert.Equal("Unknown meter", result.ErrorMessage);
        Assert.Null(result.AmountDue);
    }

    [Fact]
    public async Task Inquiry_timeout_maps_to_unavailable_result()
    {
        var handler = new FakeHandler(async (_, cancellationToken) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("The controlled request should only finish by cancellation.");
        });
        using var httpClient = new HttpClient(handler)
        {
            BaseAddress = new Uri("https://electroco.test"),
            Timeout = TimeSpan.FromMilliseconds(50)
        };
        var adapter = new ElectroCoAdapter(httpClient);

        var result = await adapter.InquireAsync(InquiryRequest());

        Assert.False(result.IsSuccessful);
        Assert.Equal("ELECTROCO_UNAVAILABLE", result.ErrorCode);
    }

    [Theory]
    [InlineData("""{"status":"succeeded","amountDue":"1.00","currency":"EGP"}""")]
    [InlineData("""{"status":"succeeded","providerReference":"ref-1","amountDue":"1.00"}""")]
    [InlineData("""{"status":"succeeded","providerReference":"ref-1","amountDue":"1.00","currency":"egp"}""")]
    [InlineData("""{"status":"succeeded","providerReference":"ref-1","amountDue":"abc","currency":"EGP"}""")]
    [InlineData("""{"status":"succeeded","providerReference":"ref-1","amountDue":"-0.01","currency":"EGP"}""")]
    public async Task Inquiry_with_missing_or_invalid_success_fields_is_unsuccessful(string responseBody)
    {
        var adapter = CreateAdapter(RespondWith(HttpStatusCode.OK, responseBody));

        var result = await adapter.InquireAsync(InquiryRequest());

        Assert.False(result.IsSuccessful);
        Assert.Null(result.AmountDue);
    }

    [Fact]
    public async Task Payment_success_maps_response_and_decimal_string_request()
    {
        var handler = new FakeHandler((request, _) =>
        {
            Assert.Equal("https://electroco.test/api/v1/payments", request.RequestUri!.ToString());
            using var json = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            var body = json.RootElement;
            Assert.Equal("client-1", body.GetProperty("clientReference").GetString());
            Assert.Equal("provider-1", body.GetProperty("providerReference").GetString());
            Assert.Equal("M-123", body.GetProperty("meterNumber").GetString());
            Assert.Equal("11111111-1111-1111-1111-111111111111", body.GetProperty("serviceId").GetString());
            Assert.Equal("1234.50", body.GetProperty("amount").GetString());
            Assert.Equal("EGP", body.GetProperty("currency").GetString());
            return Task.FromResult(JsonResponse(HttpStatusCode.OK, """{"status":"succeeded"}"""));
        });

        var result = await CreateAdapter(handler).SubmitPaymentAsync(PaymentRequest());

        Assert.Equal(BillerPaymentOutcome.Succeeded, result.Outcome);
    }

    [Theory]
    [InlineData("METER_NOT_FOUND")]
    [InlineData("BILL_ALREADY_SETTLED")]
    [InlineData("INVALID_AMOUNT")]
    [InlineData("SERVICE_UNAVAILABLE")]
    public async Task Confirmed_payment_rejection_maps_to_failed(string errorCode)
    {
        var adapter = CreateAdapter(RespondWith(HttpStatusCode.OK,
            $$"""{"status":"failed","errorCode":"{{errorCode}}","message":"Rejected"}"""));

        var result = await adapter.SubmitPaymentAsync(PaymentRequest());

        Assert.Equal(BillerPaymentOutcome.Failed, result.Outcome);
        Assert.Equal(errorCode, result.ErrorCode);
        Assert.Equal("Rejected", result.ErrorMessage);
    }

    [Fact]
    public async Task Unknown_payment_rejection_code_maps_to_unknown()
    {
        var adapter = CreateAdapter(RespondWith(HttpStatusCode.BadRequest,
            """{"status":"failed","errorCode":"NEW_CODE","message":"Rejected"}"""));

        var result = await adapter.SubmitPaymentAsync(PaymentRequest());

        Assert.Equal(BillerPaymentOutcome.Unknown, result.Outcome);
        Assert.Equal("AMBIGUOUS_RESPONSE", result.ErrorCode);
    }

    [Fact]
    public async Task Approved_rejection_code_on_server_error_maps_to_unknown()
    {
        var adapter = CreateAdapter(RespondWith(HttpStatusCode.InternalServerError,
            """{"status":"failed","errorCode":"METER_NOT_FOUND","message":"Rejected"}"""));

        var result = await adapter.SubmitPaymentAsync(PaymentRequest());

        Assert.Equal(BillerPaymentOutcome.Unknown, result.Outcome);
        Assert.Equal("AMBIGUOUS_RESPONSE", result.ErrorCode);
    }

    [Fact]
    public async Task Provider_timeout_maps_to_unknown()
    {
        var handler = new FakeHandler(async (_, cancellationToken) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("The controlled request should only finish by cancellation.");
        });

        var result = await CreateAdapter(handler).SubmitPaymentAsync(PaymentRequest());

        Assert.Equal(BillerPaymentOutcome.Unknown, result.Outcome);
        Assert.Equal("TIMEOUT", result.ErrorCode);
    }

    [Fact]
    public async Task Payment_connection_failure_maps_to_unknown()
    {
        var handler = new FakeHandler((_, _) => throw new HttpRequestException("Connection dropped"));

        var result = await CreateAdapter(handler).SubmitPaymentAsync(PaymentRequest());

        Assert.Equal(BillerPaymentOutcome.Unknown, result.Outcome);
        Assert.Equal("CONNECTION_FAILURE", result.ErrorCode);
    }

    [Fact]
    public async Task Malformed_payment_json_maps_to_unknown()
    {
        var adapter = CreateAdapter(RespondWith(HttpStatusCode.OK, "not-json"));

        var result = await adapter.SubmitPaymentAsync(PaymentRequest());

        Assert.Equal(BillerPaymentOutcome.Unknown, result.Outcome);
        Assert.Equal("INVALID_RESPONSE", result.ErrorCode);
    }

    [Fact]
    public async Task Unexpected_payment_response_maps_to_unknown()
    {
        var adapter = CreateAdapter(RespondWith(HttpStatusCode.InternalServerError,
            """{"status":"pending"}"""));

        var result = await adapter.SubmitPaymentAsync(PaymentRequest());

        Assert.Equal(BillerPaymentOutcome.Unknown, result.Outcome);
        Assert.Equal("AMBIGUOUS_RESPONSE", result.ErrorCode);
    }

    [Fact]
    public async Task Caller_cancellation_is_propagated()
    {
        using var cancellation = new CancellationTokenSource();
        var handler = new FakeHandler((_, token) =>
        {
            cancellation.Cancel();
            return Task.FromCanceled<HttpResponseMessage>(token);
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CreateAdapter(handler).SubmitPaymentAsync(PaymentRequest(), cancellation.Token));
    }

    [Fact]
    public async Task Caller_cancellation_while_reading_response_is_propagated()
    {
        using var cancellation = new CancellationTokenSource();
        var content = new BlockingContent();
        var handler = new FakeHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = content
        }));

        var payment = CreateAdapter(handler).SubmitPaymentAsync(PaymentRequest(), cancellation.Token);
        await content.ReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => payment);
    }

    private static ElectroCoAdapter CreateAdapter(FakeHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://electroco.test") });

    private static FakeHandler RespondWith(HttpStatusCode statusCode, string content) =>
        new((_, _) => Task.FromResult(JsonResponse(statusCode, content)));

    private static HttpResponseMessage JsonResponse(HttpStatusCode statusCode, string content) => new(statusCode)
    {
        Content = new StringContent(content, Encoding.UTF8, "application/json")
    };

    private static BillerInquiryRequestDto InquiryRequest() => new(
        Guid.Parse("11111111-1111-1111-1111-111111111111"),
        new Dictionary<string, string> { ["meterNumber"] = "M-123" });

    private static BillerPaymentRequestDto PaymentRequest() => new(
        Guid.Parse("11111111-1111-1111-1111-111111111111"),
        "client-1",
        1234.50m,
        "EGP",
        new Dictionary<string, string> { ["meterNumber"] = "M-123" },
        "provider-1");

    private sealed class FakeHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) => send(request, cancellationToken);
    }

    private sealed class BlockingContent : HttpContent
    {
        public TaskCompletionSource<bool> ReadStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(
            Stream stream,
            System.Net.TransportContext? context,
            CancellationToken cancellationToken)
        {
            ReadStarted.TrySetResult(true);
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
