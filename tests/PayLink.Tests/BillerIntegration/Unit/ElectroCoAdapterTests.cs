using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PayLink.Api.Modules.BillerIntegration.Application.DTOs;
using PayLink.Api.Modules.BillerIntegration.Infrastructure.Adapters;

namespace PayLink.Tests.BillerIntegration.Unit;

public sealed class ElectroCoAdapterTests
{
    private const string Secret = "electroco-unit-test-secret";

    [Fact]
    public async Task Inquiry_posts_signed_v2_request_and_converts_piasters()
    {
        var handler = new FakeHandler(async (request, _) =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("https://electroco.test/api/v2/inquiries", request.RequestUri!.ToString());
            var bytes = await request.Content!.ReadAsByteArrayAsync();
            Assert.Equal(Sign(bytes), request.Headers.GetValues("X-Signature").Single());
            using var json = JsonDocument.Parse(bytes);
            Assert.Equal("M-123", json.RootElement.GetProperty("meterId").GetString());
            Assert.Equal("11111111-1111-1111-1111-111111111111", json.RootElement.GetProperty("serviceIdentifier").GetString());
            Assert.Equal("EGP", json.RootElement.GetProperty("currencyCode").GetString());
            Assert.False(json.RootElement.TryGetProperty("meterNumber", out var legacyMeterNumber));
            return JsonResponse(HttpStatusCode.OK,
                """{"inquiryStatus":"SUCCESS","providerReference":"ECO-12345","amountDueInPiasters":12550,"currencyCode":"EGP"}""");
        });

        var result = await CreateAdapter(handler).InquireAsync(InquiryRequest());
        Assert.True(result.IsSuccessful);
        Assert.Equal(125.50m, result.AmountDue);
        Assert.Equal("ECO-12345", result.ProviderReference);
    }

    [Fact]
    public async Task Payment_posts_signed_v2_request_with_integer_piasters_and_guid()
    {
        var handler = new FakeHandler(async (request, _) =>
        {
            Assert.Equal("https://electroco.test/api/v2/payments", request.RequestUri!.ToString());
            var bytes = await request.Content!.ReadAsByteArrayAsync();
            Assert.Equal(Sign(bytes), request.Headers.GetValues("X-Signature").Single());
            using var json = JsonDocument.Parse(bytes);
            var body = json.RootElement;
            Assert.Equal("client-1", body.GetProperty("clientReference").GetString());
            Assert.Equal("ECO-12345", body.GetProperty("providerReference").GetString());
            Assert.Equal("M-123", body.GetProperty("meterId").GetString());
            Assert.Equal("11111111-1111-1111-1111-111111111111", body.GetProperty("serviceIdentifier").GetString());
            Assert.Equal(123475, body.GetProperty("amountInPiasters").GetInt64());
            Assert.Equal("EGP", body.GetProperty("currencyCode").GetString());
            return JsonResponse(HttpStatusCode.OK,
                """{"paymentStatus":"SUCCEEDED","providerTransactionId":"ECO-TXN-123"}""");
        });

        var result = await CreateAdapter(handler).SubmitPaymentAsync(PaymentRequest(1234.75m));
        Assert.Equal(BillerPaymentOutcome.Succeeded, result.Outcome);
        Assert.Equal("ECO-TXN-123", result.ProviderReference);
    }

    [Theory]
    [InlineData(10.00, 1000)]
    [InlineData(25.50, 2550)]
    [InlineData(0.00, 0)]
    public async Task Converts_exact_egp_amounts_to_piasters(decimal egp, long expected)
    {
        var handler = new FakeHandler(async (request, _) =>
        {
            using var json = JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync());
            Assert.Equal(expected, json.RootElement.GetProperty("amountInPiasters").GetInt64());
            return JsonResponse(HttpStatusCode.OK, """{"paymentStatus":"SUCCEEDED","providerTransactionId":"id"}""");
        });
        Assert.Equal(BillerPaymentOutcome.Succeeded,
            (await CreateAdapter(handler).SubmitPaymentAsync(PaymentRequest(egp))).Outcome);
    }

    [Theory]
    [InlineData(-1.00)]
    [InlineData(1.001)]
    public async Task Rejects_invalid_amount_without_sending(decimal amount)
    {
        var handler = new FakeHandler((_, _) => throw new InvalidOperationException("Request must not be sent."));
        var result = await CreateAdapter(handler).SubmitPaymentAsync(PaymentRequest(amount));
        Assert.Equal(BillerPaymentOutcome.Failed, result.Outcome);
        Assert.Equal("INVALID_AMOUNT", result.ErrorCode);
    }

    [Fact]
    public async Task Rejects_amount_conversion_overflow_without_sending()
    {
        var handler = new FakeHandler((_, _) => throw new InvalidOperationException("Request must not be sent."));
        var result = await CreateAdapter(handler).SubmitPaymentAsync(PaymentRequest(1000000000000000000000000000m));
        Assert.Equal(BillerPaymentOutcome.Failed, result.Outcome);
        Assert.Equal("INVALID_AMOUNT", result.ErrorCode);
    }

    [Fact]
    public async Task Inquiry_rejects_negative_or_unrepresentable_piaster_amount()
    {
        var adapter = CreateAdapter(RespondWith(HttpStatusCode.OK,
            """{"inquiryStatus":"SUCCESS","providerReference":"ref","amountDueInPiasters":-1,"currencyCode":"EGP"}"""));
        var result = await adapter.InquireAsync(InquiryRequest());
        Assert.False(result.IsSuccessful);
        Assert.Null(result.AmountDue);
    }

    [Fact]
    public async Task Inquiry_rejection_maps_provider_error()
    {
        var adapter = CreateAdapter(RespondWith(HttpStatusCode.BadRequest,
            """{"inquiryStatus":"FAILED","errorCode":"METER_NOT_FOUND","errorMessage":"Unknown meter"}"""));
        var result = await adapter.InquireAsync(InquiryRequest());
        Assert.False(result.IsSuccessful);
        Assert.Equal("METER_NOT_FOUND", result.ErrorCode);
        Assert.Equal("Unknown meter", result.ErrorMessage);
        Assert.Null(result.AmountDue);
    }

    [Theory]
    [InlineData("""{"inquiryStatus":"SUCCESS","amountDueInPiasters":100,"currencyCode":"EGP"}""")]
    [InlineData("""{"inquiryStatus":"SUCCESS","providerReference":"ref","amountDueInPiasters":100}""")]
    [InlineData("""{"inquiryStatus":"SUCCESS","providerReference":"ref","amountDueInPiasters":-1,"currencyCode":"EGP"}""")]
    [InlineData("""{"inquiryStatus":"PENDING","providerReference":"ref","amountDueInPiasters":100,"currencyCode":"EGP"}""")]
    public async Task Invalid_inquiry_success_fields_map_to_failure(string body)
    {
        var result = await CreateAdapter(RespondWith(HttpStatusCode.OK, body)).InquireAsync(InquiryRequest());
        Assert.False(result.IsSuccessful);
        Assert.Null(result.AmountDue);
    }

    [Fact]
    public async Task Inquiry_timeout_maps_to_unavailable_and_caller_cancellation_propagates()
    {
        var timeoutHandler = new FakeHandler(async (_, token) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            throw new InvalidOperationException();
        });
        using var client = new HttpClient(timeoutHandler)
        {
            BaseAddress = new Uri("https://electroco.test"),
            Timeout = TimeSpan.FromMilliseconds(50)
        };
        var result = await new ElectroCoAdapter(client, new ElectroCoOptions { SigningSecret = Secret })
            .InquireAsync(InquiryRequest());
        Assert.False(result.IsSuccessful);
        Assert.Equal("ELECTROCO_UNAVAILABLE", result.ErrorCode);

        using var cancellation = new CancellationTokenSource();
        var callerCancelHandler = new FakeHandler((_, token) =>
        {
            cancellation.Cancel();
            return Task.FromCanceled<HttpResponseMessage>(token);
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CreateAdapter(callerCancelHandler).InquireAsync(InquiryRequest(), cancellation.Token));
    }

    [Theory]
    [InlineData("METER_NOT_FOUND")]
    [InlineData("BILL_ALREADY_SETTLED")]
    [InlineData("INVALID_AMOUNT")]
    [InlineData("SERVICE_UNAVAILABLE")]
    public async Task Recognized_failure_codes_map_to_failed(string code)
    {
        var adapter = CreateAdapter(RespondWith(HttpStatusCode.OK,
            $$"""{"paymentStatus":"FAILED","errorCode":"{{code}}","errorMessage":"Rejected"}"""));
        var result = await adapter.SubmitPaymentAsync(PaymentRequest(2m));
        Assert.Equal(BillerPaymentOutcome.Failed, result.Outcome);
        Assert.Equal(code, result.ErrorCode);
    }

    [Theory]
    [InlineData("""{"paymentStatus":"UNKNOWN","errorCode":"PROCESSING_UNCERTAIN","errorMessage":"uncertain"}""")]
    [InlineData("""{"paymentStatus":"FAILED","errorCode":"NEW_CODE","errorMessage":"unknown rejection"}""")]
    public async Task Uncertain_or_unrecognized_payment_results_map_to_unknown(string json)
    {
        var result = await CreateAdapter(RespondWith(HttpStatusCode.OK, json))
            .SubmitPaymentAsync(PaymentRequest(2m));
        Assert.Equal(BillerPaymentOutcome.Unknown, result.Outcome);
    }

    [Fact]
    public async Task Non_success_http_response_remains_unknown_even_with_rejection_code()
    {
        var result = await CreateAdapter(RespondWith(HttpStatusCode.InternalServerError,
            """{"paymentStatus":"FAILED","errorCode":"METER_NOT_FOUND"}"""))
            .SubmitPaymentAsync(PaymentRequest(2m));
        Assert.Equal(BillerPaymentOutcome.Unknown, result.Outcome);
    }

    [Fact]
    public async Task Provider_timeout_maps_to_unknown_and_caller_cancellation_propagates()
    {
        var handler = new FakeHandler(async (_, token) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            throw new InvalidOperationException();
        });
        var result = await CreateAdapter(handler).SubmitPaymentAsync(PaymentRequest(2m));
        Assert.Equal(BillerPaymentOutcome.Unknown, result.Outcome);
        Assert.Equal("TIMEOUT", result.ErrorCode);

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CreateAdapter(handler).SubmitPaymentAsync(PaymentRequest(2m), cancellation.Token));
    }

    [Fact]
    public async Task Payment_connection_failure_and_malformed_response_map_to_unknown()
    {
        var failedConnection = new FakeHandler((_, _) => throw new HttpRequestException("Connection dropped"));
        var connectionResult = await CreateAdapter(failedConnection).SubmitPaymentAsync(PaymentRequest(2m));
        Assert.Equal(BillerPaymentOutcome.Unknown, connectionResult.Outcome);
        Assert.Equal("CONNECTION_FAILURE", connectionResult.ErrorCode);

        var malformedResult = await CreateAdapter(RespondWith(HttpStatusCode.OK, "not-json"))
            .SubmitPaymentAsync(PaymentRequest(2m));
        Assert.Equal("INVALID_RESPONSE", malformedResult.ErrorCode);
    }

    [Fact]
    public async Task Caller_cancellation_while_reading_payment_response_propagates()
    {
        using var cancellation = new CancellationTokenSource();
        var content = new BlockingContent();
        var handler = new FakeHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = content
        }));
        var payment = CreateAdapter(handler).SubmitPaymentAsync(PaymentRequest(2m), cancellation.Token);
        await content.ReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => payment);
    }

    [Fact]
    public void Different_body_produces_different_signature()
    {
        Assert.NotEqual(Sign(Encoding.UTF8.GetBytes("{}")), Sign(Encoding.UTF8.GetBytes("{ }")));
    }

    private static ElectroCoAdapter CreateAdapter(FakeHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://electroco.test") },
            new ElectroCoOptions { SigningSecret = Secret });

    private static FakeHandler RespondWith(HttpStatusCode code, string body) =>
        new((_, _) => Task.FromResult(JsonResponse(code, body)));

    private static HttpResponseMessage JsonResponse(HttpStatusCode code, string body) => new(code)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json")
    };

    private static string Sign(byte[] bytes) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(Secret), bytes));

    private static BillerInquiryRequestDto InquiryRequest() => new(
        Guid.Parse("11111111-1111-1111-1111-111111111111"),
        new Dictionary<string, string> { ["meterNumber"] = "M-123" });

    private static BillerPaymentRequestDto PaymentRequest(decimal amount) => new(
        Guid.Parse("11111111-1111-1111-1111-111111111111"), "client-1", amount, "EGP",
        new Dictionary<string, string> { ["meterNumber"] = "M-123" }, "ECO-12345");

    private sealed class FakeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            send(request, token);
    }

    private sealed class BlockingContent : HttpContent
    {
        public TaskCompletionSource<bool> ReadStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(
            Stream stream, System.Net.TransportContext? context, CancellationToken cancellationToken)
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
