using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PayLink.Api.Modules.BillerIntegration.Application.DTOs;
using PayLink.Api.Modules.BillerIntegration.Application.Interfaces;
using PayLink.Api.Modules.BillerIntegration.Infrastructure.Callbacks;

namespace PayLink.Tests.BillerIntegration.Unit;

public sealed class TopUpNetCallbackProcessorTests
{
    private const string Secret = "unit-test-callback-secret";

    [Theory]
    [InlineData("success", NormalizedBillerCallbackOutcome.Succeeded)]
    [InlineData("failed", NormalizedBillerCallbackOutcome.Failed)]
    public async Task Valid_callback_authenticates_and_normalizes(string status, NormalizedBillerCallbackOutcome expected)
    {
        var handoff = new RecordingHandoff();
        var processor = Create(handoff, DateTimeOffset.FromUnixTimeSeconds(1_800_000_000));
        var timestamp = "1800000000";
        var body = Encoding.UTF8.GetBytes(CallbackJson(status));

        var result = await ProcessAsync(processor, timestamp, Signature(timestamp, body), body);

        Assert.Equal(BillerCallbackProcessingResult.Processed, result);
        Assert.NotNull(handoff.Received);
        Assert.Equal(expected, handoff.Received!.Outcome);
        Assert.Equal("event-1", handoff.Received.EventId);
        Assert.Equal("client-1", handoff.Received.ClientReference);
        Assert.Equal("provider-1", handoff.Received.ProviderReference);
        Assert.Equal(status == "failed" ? "MOCK_FAILED" : null, handoff.Received.ErrorCode);
        Assert.Equal(status == "failed" ? "Mock top-up failed" : null, handoff.Received.Message);
        Assert.Equal(
            DateTimeOffset.Parse("2026-12-11T12:00:00Z", CultureInfo.InvariantCulture),
            handoff.Received.OccurredAt);
    }

    [Theory]
    [InlineData("2026-12-11T12:00:00Z", "2026-12-11T12:00:00+00:00")]
    [InlineData("2026-12-11T15:30:00+03:30", "2026-12-11T12:00:00+00:00")]
    [InlineData("2026-12-11T07:00:00-05:00", "2026-12-11T12:00:00+00:00")]
    public async Task Explicit_timezone_timestamp_is_accepted_and_normalized_to_utc(
        string occurredAt, string expectedUtc)
    {
        var handoff = new RecordingHandoff();
        var processor = Create(handoff, DateTimeOffset.FromUnixTimeSeconds(1_800_000_000));
        const string timestamp = "1800000000";
        var body = Encoding.UTF8.GetBytes(CallbackJson("success", occurredAt));

        var result = await ProcessAsync(processor, timestamp, Signature(timestamp, body), body);

        Assert.Equal(BillerCallbackProcessingResult.Processed, result);
        Assert.Equal(DateTimeOffset.Parse(expectedUtc, CultureInfo.InvariantCulture), handoff.Received!.OccurredAt);
    }

    [Theory]
    [InlineData("2026-12-11T12:00:00")]
    [InlineData("not-a-dateZ")]
    [InlineData("2026-13-40T12:00:00Z")]
    public async Task Timestamp_without_valid_explicit_timezone_is_rejected(string occurredAt)
    {
        var handoff = new RecordingHandoff();
        var processor = Create(handoff, DateTimeOffset.FromUnixTimeSeconds(1_800_000_000));
        const string timestamp = "1800000000";
        var body = Encoding.UTF8.GetBytes(CallbackJson("success", occurredAt));

        var result = await ProcessAsync(processor, timestamp, Signature(timestamp, body), body);

        Assert.Equal(BillerCallbackProcessingResult.Invalid, result);
        Assert.Null(handoff.Received);
    }

    [Theory]
    [InlineData("not-json")]
    [InlineData("""{"eventId":"","clientReference":"client-1","providerReference":"provider-1","status":"success","occurredAt":"2026-12-11T12:00:00Z"}""")]
    [InlineData("""{"eventId":"event-1","clientReference":"","providerReference":"provider-1","status":"success","occurredAt":"2026-12-11T12:00:00Z"}""")]
    [InlineData("""{"eventId":"event-1","clientReference":"client-1","providerReference":"","status":"success","occurredAt":"2026-12-11T12:00:00Z"}""")]
    [InlineData("""{"eventId":"event-1","clientReference":"client-1","providerReference":"provider-1","status":"failed","occurredAt":"2026-12-11T12:00:00Z","errorCode":null}""")]
    public async Task Missing_or_malformed_required_payload_fields_are_rejected(string json)
    {
        var handoff = new RecordingHandoff();
        var processor = Create(handoff, DateTimeOffset.FromUnixTimeSeconds(1_800_000_000));
        const string timestamp = "1800000000";
        var body = Encoding.UTF8.GetBytes(json);

        var result = await ProcessAsync(processor, timestamp, Signature(timestamp, body), body);

        Assert.Equal(BillerCallbackProcessingResult.Invalid, result);
        Assert.Null(handoff.Received);
    }

    [Fact]
    public async Task Signature_is_over_exact_raw_body()
    {
        var processor = Create(new RecordingHandoff(), DateTimeOffset.FromUnixTimeSeconds(1_800_000_000));
        var timestamp = "1800000000";
        var signedBody = Encoding.UTF8.GetBytes(CallbackJson("success"));
        var changedBody = Encoding.UTF8.GetBytes(CallbackJson("success") + " ");

        var result = await ProcessAsync(processor, timestamp, Signature(timestamp, signedBody), changedBody);

        Assert.Equal(BillerCallbackProcessingResult.Invalid, result);
    }

    [Theory]
    [InlineData(300, true)]
    [InlineData(-300, true)]
    [InlineData(301, false)]
    [InlineData(-301, false)]
    public async Task Timestamp_window_is_enforced(int offset, bool accepted)
    {
        const long now = 1_800_000_000;
        var processor = Create(new RecordingHandoff(), DateTimeOffset.FromUnixTimeSeconds(now));
        var timestamp = (now + offset).ToString(CultureInfo.InvariantCulture);
        var body = Encoding.UTF8.GetBytes(CallbackJson("success"));

        var result = await ProcessAsync(processor, timestamp, Signature(timestamp, body), body);

        Assert.Equal(accepted ? BillerCallbackProcessingResult.Processed : BillerCallbackProcessingResult.Invalid, result);
    }

    [Fact]
    public async Task Invalid_signature_is_rejected()
    {
        var processor = Create(new RecordingHandoff(), DateTimeOffset.FromUnixTimeSeconds(1_800_000_000));
        var body = Encoding.UTF8.GetBytes(CallbackJson("success"));

        var result = await ProcessAsync(processor, "1800000000", new string('0', 64), body);

        Assert.Equal(BillerCallbackProcessingResult.Invalid, result);
    }

    [Fact]
    public async Task Missing_timestamp_header_is_rejected()
    {
        var handoff = new RecordingHandoff();
        var processor = Create(handoff, DateTimeOffset.FromUnixTimeSeconds(1_800_000_000));
        const string timestamp = "1800000000";
        var body = Encoding.UTF8.GetBytes(CallbackJson("success"));

        var result = await ProcessAsync(processor, null, Signature(timestamp, body), body);

        Assert.Equal(BillerCallbackProcessingResult.Invalid, result);
        Assert.Null(handoff.Received);
    }

    [Fact]
    public async Task Missing_signature_header_is_rejected()
    {
        var handoff = new RecordingHandoff();
        var processor = Create(handoff, DateTimeOffset.FromUnixTimeSeconds(1_800_000_000));
        var body = Encoding.UTF8.GetBytes(CallbackJson("success"));

        var result = await ProcessAsync(processor, "1800000000", null, body);

        Assert.Equal(BillerCallbackProcessingResult.Invalid, result);
        Assert.Null(handoff.Received);
    }

    [Fact]
    public async Task Invalid_signature_formats_are_rejected()
    {
        var handoff = new RecordingHandoff();
        var processor = Create(handoff, DateTimeOffset.FromUnixTimeSeconds(1_800_000_000));
        const string timestamp = "1800000000";
        var body = Encoding.UTF8.GetBytes(CallbackJson("success"));
        var signatures = new[] { "", "not-hex", new string('A', 64), new string('a', 63) };

        foreach (var signature in signatures)
        {
            var result = await ProcessAsync(processor, timestamp, signature, body);
            Assert.Equal(BillerCallbackProcessingResult.Invalid, result);
        }

        Assert.Null(handoff.Received);
    }

    [Fact]
    public async Task Non_unix_timestamp_is_rejected()
    {
        var processor = Create(new RecordingHandoff(), DateTimeOffset.FromUnixTimeSeconds(1_800_000_000));
        var body = Encoding.UTF8.GetBytes(CallbackJson("success"));

        var result = await ProcessAsync(processor, "tomorrow", new string('a', 64), body);

        Assert.Equal(BillerCallbackProcessingResult.Invalid, result);
    }

    [Fact]
    public async Task Unsupported_callback_status_is_rejected()
    {
        var processor = Create(new RecordingHandoff(), DateTimeOffset.FromUnixTimeSeconds(1_800_000_000));
        var timestamp = "1800000000";
        var body = Encoding.UTF8.GetBytes(CallbackJson("pending"));

        var result = await ProcessAsync(processor, timestamp, Signature(timestamp, body), body);

        Assert.Equal(BillerCallbackProcessingResult.Invalid, result);
    }

    [Fact]
    public async Task Authenticated_malformed_payload_is_rejected()
    {
        var processor = Create(new RecordingHandoff(), DateTimeOffset.FromUnixTimeSeconds(1_800_000_000));
        var timestamp = "1800000000";
        var body = Encoding.UTF8.GetBytes("not-json");

        var result = await ProcessAsync(processor, timestamp, Signature(timestamp, body), body);

        Assert.Equal(BillerCallbackProcessingResult.Invalid, result);
    }

    [Fact]
    public async Task Missing_secret_returns_temporary_failure()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection().Build();
        IBillerCallbackProcessor processor = new TopUpNetCallbackProcessor(configuration, new RecordingHandoff(),
            new FixedTimeProvider(DateTimeOffset.FromUnixTimeSeconds(1_800_000_000)),
            NullLogger<TopUpNetCallbackProcessor>.Instance);

        var result = await ProcessAsync(processor, "1800000000", new string('0', 64), []);

        Assert.Equal(BillerCallbackProcessingResult.Unavailable, result);
    }

    [Fact]
    public async Task Handoff_failure_returns_temporary_failure()
    {
        var logger = new RecordingLogger<TopUpNetCallbackProcessor>();
        const string callbackSecret = "callback-secret-that-must-not-be-logged";
        const string eventId = "sensitive-event-id";
        const string clientReference = "sensitive-client-reference";
        const string providerReference = "sensitive-provider-reference";
        const string callbackMessage = "sensitive-customer-message";
        const string exceptionMessage = "sensitive-exception-detail";
        var handoff = new RecordingHandoff(throwOnHandoff: true, exceptionMessage: exceptionMessage);
        var processor = Create(
            handoff,
            DateTimeOffset.FromUnixTimeSeconds(1_800_000_000),
            logger,
            callbackSecret);
        var timestamp = "1800000000";
        var body = Encoding.UTF8.GetBytes(
            $$"""{"eventId":"{{eventId}}","clientReference":"{{clientReference}}","providerReference":"{{providerReference}}","status":"success","occurredAt":"2026-12-11T12:00:00Z","message":"{{callbackMessage}}"}""");
        var signature = Signature(timestamp, body, callbackSecret);

        var result = await ProcessAsync(processor, timestamp, signature, body);

        Assert.Equal(BillerCallbackProcessingResult.Unavailable, result);
        var log = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Error, log.Level);
        Assert.Contains("TopUpNet callback handoff failed", log.Message);
        Assert.Contains(nameof(ITopUpNetCallbackHandoff.HandoffAsync), log.Message);
        Assert.Contains(nameof(InvalidOperationException), log.Message);
        Assert.DoesNotContain(callbackSecret, log.Message);
        Assert.DoesNotContain(signature, log.Message);
        Assert.DoesNotContain(timestamp, log.Message);
        Assert.DoesNotContain(eventId, log.Message);
        Assert.DoesNotContain(clientReference, log.Message);
        Assert.DoesNotContain(providerReference, log.Message);
        Assert.DoesNotContain(callbackMessage, log.Message);
        Assert.DoesNotContain(exceptionMessage, log.Message);
        Assert.DoesNotContain(Encoding.UTF8.GetString(body), log.Message);
    }

    [Fact]
    public async Task Caller_cancellation_propagates_to_handoff_and_is_not_mapped_to_a_result()
    {
        using var cancellation = new CancellationTokenSource();
        var handoff = new BlockingHandoff();
        var processor = Create(handoff, DateTimeOffset.FromUnixTimeSeconds(1_800_000_000));
        const string timestamp = "1800000000";
        var body = Encoding.UTF8.GetBytes(CallbackJson("success"));
        var processing = ProcessAsync(processor, timestamp, Signature(timestamp, body), body, cancellation.Token);

        await handoff.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        handoff.Release();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await processing);
        Assert.Equal(cancellation.Token, handoff.ReceivedCancellationToken);
        Assert.True(handoff.ReceivedCancellationToken.IsCancellationRequested);
    }

    private static IBillerCallbackProcessor Create(
        ITopUpNetCallbackHandoff handoff,
        DateTimeOffset now,
        ILogger<TopUpNetCallbackProcessor>? logger = null,
        string secret = Secret)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["BillerIntegration:TopUpNet:CallbackSecret"] = secret }).Build();
        return new TopUpNetCallbackProcessor(
            configuration,
            handoff,
            new FixedTimeProvider(now),
            logger ?? NullLogger<TopUpNetCallbackProcessor>.Instance);
    }

    private static Task<BillerCallbackProcessingResult> ProcessAsync(
        IBillerCallbackProcessor processor,
        string? timestamp,
        string? signature,
        byte[] rawBody,
        CancellationToken cancellationToken = default) =>
        processor.ProcessAsync(
            new BillerCallbackProcessingRequest(timestamp, signature, rawBody),
            cancellationToken);

    private static string CallbackJson(string status, string occurredAt = "2026-12-11T12:00:00Z") =>
        status == "failed"
            ? $$"""{"eventId":"event-1","clientReference":"client-1","providerReference":"provider-1","status":"failed","occurredAt":"{{occurredAt}}","errorCode":"MOCK_FAILED","message":"Mock top-up failed"}"""
            : $$"""{"eventId":"event-1","clientReference":"client-1","providerReference":"provider-1","status":"{{status}}","occurredAt":"{{occurredAt}}","errorCode":null,"message":null}""";

    private static string Signature(string timestamp, byte[] body, string secret = Secret)
    {
        var prefix = Encoding.ASCII.GetBytes(timestamp + ".");
        var bytes = prefix.Concat(body).ToArray();
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        return Convert.ToHexString(hmac.ComputeHash(bytes)).ToLowerInvariant();
    }

    private sealed class RecordingHandoff(
        bool throwOnHandoff = false,
        string exceptionMessage = "No receiver.") : ITopUpNetCallbackHandoff
    {
        public NormalizedBillerCallback? Received { get; private set; }

        public Task HandoffAsync(NormalizedBillerCallback callback, CancellationToken cancellationToken = default)
        {
            if (throwOnHandoff) throw new InvalidOperationException(exceptionMessage);
            Received = callback;
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }

    private sealed class BlockingHandoff : ITopUpNetCallbackHandoff
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationToken ReceivedCancellationToken { get; private set; }
        private readonly TaskCompletionSource _completion =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task HandoffAsync(
            NormalizedBillerCallback callback,
            CancellationToken cancellationToken = default)
        {
            ReceivedCancellationToken = cancellationToken;
            Entered.TrySetResult();
            using var registration = cancellationToken.Register(
                () => _completion.TrySetCanceled(cancellationToken));
            await _completion.Task;
        }

        public void Release() => _completion.TrySetResult();
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
