using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddHttpClient();
var app = builder.Build();
var scenario = app.Configuration["MOCK_SCENARIO"] ?? "success";
var callbackUrl = app.Configuration["PAYLINK_CALLBACK_URL"] ?? "http://paylink-api:8080/api/biller-callbacks/topupnet";
var callbackSecret = app.Configuration["CALLBACK_SECRET"] ?? throw new InvalidOperationException("CALLBACK_SECRET is required.");
var delay = int.TryParse(app.Configuration["MOCK_DELAY_MS"], out var delayMs) ? delayMs : 0;
var events = new ConcurrentDictionary<string, StoredCallback>();

app.MapGet("/health", () => Results.Ok(new { status = "Healthy" }));
app.MapPost("/api/v1/topups", async (HttpContext context, IHttpClientFactory clients) =>
{
    if (scenario == "timeout") await Task.Delay(Math.Max(delay, 15_000), context.RequestAborted);
    else if (delay > 0) await Task.Delay(delay, context.RequestAborted);
    if (scenario == "connection-failure")
    {
        context.Abort();
        return Results.StatusCode(503);
    }
    if (scenario == "malformed") return Results.Text("{", "application/json", statusCode: 202);
    if (scenario == "unexpected") return Results.Json(new { status = "pending" }, statusCode: 200);
    if (scenario == "reject") return Results.Json(new { status = "failed", errorCode = "MOCK_REJECTED", message = "Mock rejection" }, statusCode: 422);

    var body = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted);
    var clientReference = body.RootElement.GetProperty("clientReference").GetString()!;
    var amountToken = body.RootElement.GetProperty("amount");
    if (amountToken.ValueKind != JsonValueKind.String ||
        !decimal.TryParse(amountToken.GetString(), NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out _))
        return Results.BadRequest();
    var requestedCallbackUrl = body.RootElement.GetProperty("callbackUrl").GetString();
    if (string.IsNullOrWhiteSpace(requestedCallbackUrl) ||
        !Uri.TryCreate(requestedCallbackUrl, UriKind.Absolute, out _) ||
        !string.Equals(requestedCallbackUrl, callbackUrl, StringComparison.Ordinal))
        return Results.BadRequest();
    var providerReference = "topup-" + clientReference;
    var callbackStatus = app.Configuration["CALLBACK_STATUS"] ?? "success";
    var callbackEvent = new
    {
        eventId = app.Configuration["CALLBACK_EVENT_ID"] ?? $"topup-event-{clientReference}",
        clientReference,
        providerReference,
        status = callbackStatus,
        occurredAt = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
        errorCode = callbackStatus == "failed" ? "MOCK_FAILED" : null,
        message = callbackStatus == "failed" ? "Mock top-up failed" : "Mock top-up succeeded"
    };
    var storedCallback = new StoredCallback(
        callbackEvent,
        requestedCallbackUrl,
        providerReference,
        callbackStatus == "failed" ? "failed" : "succeeded",
        callbackStatus == "failed" ? "MOCK_FAILED" : null,
        callbackStatus == "failed" ? "Mock top-up failed" : "Mock top-up succeeded");
    events[clientReference] = storedCallback;
    _ = Task.Run(async () =>
    {
        using var client = clients.CreateClient();
        var delivery = await DeliverCallbackAsync(client, requestedCallbackUrl, callbackSecret,
            callbackEvent,
            int.TryParse(app.Configuration["CALLBACK_REPEAT_COUNT"], out var repeats) ? Math.Max(1, repeats) : 1,
            int.TryParse(app.Configuration["CALLBACK_DELAY_MS"], out var callbackDelay) ? callbackDelay : 250);
        storedCallback.Completion.TrySetResult(delivery);
    });
    return Results.Json(new { status = "accepted", clientReference, providerReference }, statusCode: 202);
});
app.MapGet("/api/v1/topups/{clientReference}", async (string clientReference, HttpContext context) =>
{
    if (scenario == "timeout") await Task.Delay(Math.Max(delay, 15_000), context.RequestAborted);
    else if (delay > 0) await Task.Delay(delay, context.RequestAborted);
    if (scenario == "connection-failure")
    {
        context.Abort();
        return Results.StatusCode(503);
    }
    if (scenario == "malformed") return Results.Text("{", "application/json", statusCode: 200);
    if (!events.TryGetValue(clientReference, out var stored))
        return Results.NotFound();
    if (scenario == "pending")
    {
        return Results.Json(new
        {
            status = "pending",
            clientReference,
            providerReference = stored.ProviderReference,
            errorCode = (string?)null,
            message = "Mock top-up is still processing"
        });
    }
    return Results.Json(new
    {
        status = stored.FinalStatus,
        clientReference,
        providerReference = stored.ProviderReference,
        errorCode = stored.ErrorCode,
        message = stored.Message
    });
});
app.MapGet("/mock/callbacks/{clientReference}/status", (string clientReference) =>
{
    if (!events.TryGetValue(clientReference, out var callback)) return Results.NotFound();
    if (!callback.Completion.Task.IsCompleted)
        return Results.Accepted(value: new { state = "pending" });

    var delivery = callback.Completion.Task.GetAwaiter().GetResult();
    return Results.Ok(new
    {
        state = "completed",
        responseStatusCodes = delivery.ResponseStatusCodes,
        failureType = delivery.FailureType
    });
});
app.MapPost("/mock/callbacks/{clientReference}", async (string clientReference, IHttpClientFactory clients) =>
{
    if (!events.TryGetValue(clientReference, out var callback)) return Results.NotFound();
    var repeats = int.TryParse(app.Configuration["CALLBACK_REPEAT_COUNT"], out var count) ? Math.Max(1, count) : 1;
    using var client = clients.CreateClient();
    var delivery = await DeliverCallbackAsync(client, callback.CallbackUrl, callbackSecret, callback.Payload, repeats, 0);
    return Results.Ok(new
    {
        attempted = repeats,
        responseStatusCodes = delivery.ResponseStatusCodes,
        failureType = delivery.FailureType
    });
});
app.Run();

static async Task<CallbackDeliveryResult> DeliverCallbackAsync(
    HttpClient client,
    string callbackUrl,
    string secret,
    object payload,
    int repeats,
    int delayMs)
{
    var rawBody = JsonSerializer.SerializeToUtf8Bytes(payload);
    var responseStatusCodes = new List<int>();
    for (var index = 0; index < repeats; index++)
    {
        if (delayMs > 0) await Task.Delay(delayMs);
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var prefix = Encoding.ASCII.GetBytes(timestamp + ".");
        var signed = new byte[prefix.Length + rawBody.Length];
        Buffer.BlockCopy(prefix, 0, signed, 0, prefix.Length);
        Buffer.BlockCopy(rawBody, 0, signed, prefix.Length, rawBody.Length);
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var signature = Convert.ToHexString(hmac.ComputeHash(signed)).ToLowerInvariant();
        using var request = new HttpRequestMessage(HttpMethod.Post, callbackUrl)
        {
            Content = new ByteArrayContent(rawBody)
        };
        request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        request.Headers.Add("X-TopUpNet-Timestamp", timestamp);
        request.Headers.Add("X-TopUpNet-Signature", signature);
        try
        {
            using var response = await client.SendAsync(request);
            responseStatusCodes.Add((int)response.StatusCode);
        }
        catch (HttpRequestException exception)
        {
            return new CallbackDeliveryResult(responseStatusCodes, exception.GetType().Name);
        }
        catch (TaskCanceledException exception)
        {
            return new CallbackDeliveryResult(responseStatusCodes, exception.GetType().Name);
        }
    }

    return new CallbackDeliveryResult(responseStatusCodes, null);
}

sealed class StoredCallback(
    object payload,
    string callbackUrl,
    string providerReference,
    string finalStatus,
    string? errorCode,
    string? message)
{
    public object Payload { get; } = payload;
    public string CallbackUrl { get; } = callbackUrl;
    public string ProviderReference { get; } = providerReference;
    public string FinalStatus { get; } = finalStatus;
    public string? ErrorCode { get; } = errorCode;
    public string? Message { get; } = message;
    public TaskCompletionSource<CallbackDeliveryResult> Completion { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
}

sealed record CallbackDeliveryResult(IReadOnlyList<int> ResponseStatusCodes, string? FailureType);
