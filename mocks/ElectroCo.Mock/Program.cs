using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();
var scenario = app.Configuration["MOCK_SCENARIO"] ?? "success";
var delay = int.TryParse(app.Configuration["MOCK_DELAY_MS"], out var delayMs) ? delayMs : 0;
var signingSecret = app.Configuration["SIGNING_SECRET"];
if (string.IsNullOrWhiteSpace(signingSecret))
    throw new InvalidOperationException("SIGNING_SECRET is required.");

app.MapGet("/health", () => Results.Ok(new { status = "Healthy" }));
app.MapPost("/api/v2/inquiries", async (HttpContext context) =>
{
    var rawBody = await ReadVerifiedBody(context, signingSecret);
    if (rawBody is null) return Results.Unauthorized();
    if (!await DelayOrAbort(context, delay, scenario)) return Results.StatusCode(503);
    if (scenario == "malformed") return Results.Text("{", "application/json", statusCode: 200);
    if (scenario == "unexpected") return Results.Json(new { inquiryStatus = "PENDING" });
    using var body = JsonDocument.Parse(rawBody);
    var status = scenario == "reject" ? "FAILED" : "SUCCESS";
    object response = status == "FAILED"
        ? new { inquiryStatus = status, errorCode = "METER_NOT_FOUND", errorMessage = "Mock meter rejection" }
        : new { inquiryStatus = status, providerReference = "ECO-" + body.RootElement.GetProperty("meterId").GetString(), amountDueInPiasters = 12550L, currencyCode = "EGP" };
    return Results.Json(response);
});
app.MapPost("/api/v2/payments", async (HttpContext context) =>
{
    var rawBody = await ReadVerifiedBody(context, signingSecret);
    if (rawBody is null) return Results.Unauthorized();
    if (!await DelayOrAbort(context, delay, scenario)) return Results.StatusCode(503);
    if (scenario == "malformed") return Results.Text("not-json", "application/json", statusCode: 200);
    if (scenario == "unexpected") return Results.Json(new { paymentStatus = "PENDING" });
    using var body = JsonDocument.Parse(rawBody);
    var root = body.RootElement;
    if (!root.TryGetProperty("clientReference", out var clientReference) ||
        clientReference.ValueKind != JsonValueKind.String ||
        !root.TryGetProperty("meterId", out var meterId) || meterId.ValueKind != JsonValueKind.String ||
        !root.TryGetProperty("serviceIdentifier", out var serviceIdentifier) || serviceIdentifier.ValueKind != JsonValueKind.String ||
        !root.TryGetProperty("amountInPiasters", out var amount) || !amount.TryGetInt64(out _) ||
        !root.TryGetProperty("currencyCode", out var currency) || currency.ValueKind != JsonValueKind.String ||
        currency.GetString() != "EGP")
        return Results.BadRequest(new { errorCode = "INVALID_REQUEST" });
    if (scenario == "ambiguous")
    {
        context.Abort();
        return Results.StatusCode(503);
    }
    if (scenario == "unknown")
        return Results.Json(new { paymentStatus = "UNKNOWN", errorCode = "PROCESSING_UNCERTAIN", errorMessage = "Payment result could not be confirmed." });
    if (scenario == "reject")
        return Results.Json(new { paymentStatus = "FAILED", errorCode = "INVALID_AMOUNT", errorMessage = "The payment amount is invalid." });
    return Results.Json(new { paymentStatus = "SUCCEEDED", providerTransactionId = "ECO-TXN-123" });
});
app.MapPost("/api/v2/payments/status", async (HttpContext context) =>
{
    var rawBody = await ReadVerifiedBody(context, signingSecret);
    if (rawBody is null) return Results.Unauthorized();
    if (!await DelayOrAbort(context, delay, scenario)) return Results.StatusCode(503);
    if (scenario == "malformed") return Results.Text("not-json", "application/json", statusCode: 200);
    if (scenario == "unexpected") return Results.Json(new { paymentStatus = "OTHER" });
    using var body = JsonDocument.Parse(rawBody);
    var root = body.RootElement;
    if (!root.TryGetProperty("clientReference", out var clientReference) ||
        clientReference.ValueKind != JsonValueKind.String ||
        string.IsNullOrWhiteSpace(clientReference.GetString()))
        return Results.BadRequest(new { errorCode = "INVALID_REQUEST" });
    if (scenario == "ambiguous")
    {
        context.Abort();
        return Results.StatusCode(503);
    }
    if (scenario == "pending")
        return Results.Json(new { paymentStatus = "PENDING", providerTransactionId = "ECO-TXN-" + clientReference.GetString() });
    if (scenario == "unknown")
        return Results.Json(new { paymentStatus = "UNKNOWN", errorCode = "PROCESSING_UNCERTAIN", errorMessage = "Payment status could not be confirmed." });
    if (scenario == "reject")
        return Results.Json(new { paymentStatus = "FAILED", errorCode = "INVALID_AMOUNT", errorMessage = "The payment amount is invalid." });
    return Results.Json(new { paymentStatus = "SUCCEEDED", providerTransactionId = "ECO-TXN-" + clientReference.GetString() });
});
app.Run();

static async Task<byte[]?> ReadVerifiedBody(HttpContext context, string secret)
{
    var signature = context.Request.Headers["X-Signature"].ToString();
    if (signature.Length != 64 || signature.Any(c => !(c is >= '0' and <= '9' or >= 'a' and <= 'f')))
        return null;
    byte[] supplied;
    try { supplied = Convert.FromHexString(signature); }
    catch (FormatException) { return null; }
    using var buffer = new MemoryStream();
    await context.Request.Body.CopyToAsync(buffer, context.RequestAborted);
    var bytes = buffer.ToArray();
    var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), bytes);
    return CryptographicOperations.FixedTimeEquals(expected, supplied) ? bytes : null;
}

static async Task<bool> DelayOrAbort(HttpContext context, int delay, string scenario)
{
    if (scenario == "timeout") delay = Math.Max(delay, 15_000);
    if (delay > 0) await Task.Delay(delay, context.RequestAborted);
    if (scenario != "connection-failure") return true;
    context.Abort();
    return false;
}
