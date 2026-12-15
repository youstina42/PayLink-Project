using System.Globalization;
using System.Xml.Linq;

var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();
var scenario = app.Configuration["MOCK_SCENARIO"] ?? "success";
var delay = int.TryParse(app.Configuration["MOCK_DELAY_MS"], out var delayMs) ? delayMs : 0;
const decimal OutstandingAmount = 75.00m;
XNamespace soap = "http://schemas.xmlsoap.org/soap/envelope/";
XNamespace aqua = "http://paylink.local/aquaco";

app.MapGet("/health", () => Results.Ok(new { status = "Healthy" }));
app.MapPost("/soap/billing", async (HttpContext context) =>
{
    if (delay > 0 || scenario == "timeout") await Task.Delay(scenario == "timeout" ? 15_000 : delay, context.RequestAborted);
    if (scenario == "connection-failure")
    {
        context.Abort();
        return Results.StatusCode(503);
    }
    var document = await XDocument.LoadAsync(context.Request.Body, LoadOptions.None, context.RequestAborted);
    var action = context.Request.Headers["SOAPAction"].ToString().Trim('"');
    var inquiry = action == "urn:AquaCo/Inquiry";
    var statusQuery = action == "urn:AquaCo/PaymentStatus";
    var operationName = inquiry
        ? "InquiryRequest"
        : statusQuery
            ? "PaymentStatusRequest"
            : "PaymentRequest";
    if (!document.Descendants().Any(element => element.Name.LocalName == operationName))
        return Results.BadRequest();
    if (scenario == "malformed") return Results.Text("<soap:Envelope", "text/xml", statusCode: 200);
    if (scenario == "fault")
    {
        var fault = new XDocument(new XElement(soap + "Envelope", new XElement(soap + "Body",
            new XElement(soap + "Fault", new XElement("faultcode", "soap:Server"), new XElement("faultstring", "Mock fault")))));
        return Results.Text(fault.ToString(SaveOptions.DisableFormatting), "text/xml", statusCode: 500);
    }

    var requestedReference = document.Descendants()
        .FirstOrDefault(element => element.Name.LocalName == "Reference")?.Value;
    var requestedAmount = document.Descendants()
        .FirstOrDefault(element => element.Name.LocalName == "Amount")?.Value;
    var hasValidAmount = decimal.TryParse(
            requestedAmount,
            NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture,
            out var amount);
    var invalidPaymentAmount = !inquiry && !statusQuery && (!hasValidAmount || amount <= 0);
    var exceedsOutstandingAmount = !inquiry && !statusQuery && hasValidAmount && amount > OutstandingAmount;
    var code = scenario switch
    {
        "account-rejected" => "ACCT-404",
        "bill-rejected" => "BILL-410",
        "amount-rejected" => "AMT-409",
        "system-error" => "SYS-500",
        "pending" when statusQuery => "PENDING",
        "unexpected" => "X-999",
        _ when invalidPaymentAmount || exceedsOutstandingAmount => "AMT-409",
        _ => "00"
    };
    var operation = inquiry
        ? "InquiryResponse"
        : statusQuery
            ? "PaymentStatusResponse"
            : "PaymentResponse";
    var result = new XElement(aqua + operation,
        new XElement(aqua + "ResultCode", code),
        new XElement(aqua + "ResultText", code == "00" ? "Approved" : code == "PENDING" ? "Pending" : "Mock rejection"),
        new XElement(aqua + "Reference", string.IsNullOrWhiteSpace(requestedReference) ? "aqua-ref-1" : requestedReference));
    if (inquiry)
    {
        result.Add(new XElement(aqua + "OutstandingAmount", OutstandingAmount.ToString("F2", CultureInfo.InvariantCulture)));
        result.Add(new XElement(aqua + "Currency", "EGP"));
    }
    var response = new XDocument(new XElement(soap + "Envelope", new XElement(soap + "Body", result)));
    return Results.Text(response.ToString(SaveOptions.DisableFormatting), "text/xml");
});
app.Run();
