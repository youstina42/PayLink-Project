using System.Text.Json;

var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();
var scenario = app.Configuration["MOCK_SCENARIO"] ?? "success";
var delay = int.TryParse(app.Configuration["MOCK_DELAY_MS"], out var delayMs) ? delayMs : 0;

app.MapGet("/health", () => Results.Ok(new { status = "Healthy" }));
app.MapPost("/api/v1/inquiries", async (HttpContext context) =>
{
    if (!await DelayOrAbort(context, delay, scenario)) return Results.StatusCode(503);
    if (scenario == "malformed") return Results.Text("{", "application/json", statusCode: 200);
    if (scenario == "unexpected") return Results.Json(new { status = "pending" });
    var body = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted);
    var status = scenario == "reject" ? "failed" : "succeeded";
    object response = status == "failed"
        ? new { status, errorCode = "METER_NOT_FOUND", message = "Mock meter rejection" }
        : new { status, providerReference = "eco-" + body.RootElement.GetProperty("meterNumber").GetString(), amountDue = "125.50", currency = "EGP" };
    return Results.Json(response);
});
app.MapPost("/api/v1/payments", async (HttpContext context) =>
{
    if (!await DelayOrAbort(context, delay, scenario)) return Results.StatusCode(503);
    if (scenario == "malformed") return Results.Text("not-json", "application/json", statusCode: 200);
    if (scenario == "unexpected") return Results.Json(new { status = "pending" });
    if (scenario == "ambiguous")
    {
        context.Abort();
        return Results.StatusCode(503);
    }
    if (scenario == "reject")
        return Results.Json(new { status = "failed", errorCode = "INVALID_AMOUNT", message = "Mock rejection" }, statusCode: 422);
    return Results.Json(new { status = "succeeded" });
});
app.Run();

static async Task<bool> DelayOrAbort(HttpContext context, int delay, string scenario)
{
    if (scenario == "timeout") delay = Math.Max(delay, 15_000);
    if (delay > 0) await Task.Delay(delay, context.RequestAborted);
    if (scenario != "connection-failure") return true;
    context.Abort();
    return false;
}
