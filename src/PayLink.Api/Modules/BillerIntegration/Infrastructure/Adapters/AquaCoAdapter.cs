using System.Globalization;
using System.Text;
using System.Xml.Linq;
using PayLink.Api.Modules.BillerIntegration.Application.DTOs;
using PayLink.Api.Modules.BillerIntegration.Application.Interfaces;

namespace PayLink.Api.Modules.BillerIntegration.Infrastructure.Adapters;

public sealed class AquaCoAdapter(HttpClient httpClient) : IBillerProviderAdapter
{
    private static readonly XNamespace Soap = "http://schemas.xmlsoap.org/soap/envelope/";
    private static readonly XNamespace Aqua = "http://paylink.local/aquaco";
    private static readonly TimeSpan PaymentTimeout = TimeSpan.FromSeconds(10);
    private const string Endpoint = "/soap/billing";

    public string AdapterKey => "aquaco";

    public async Task<BillerInquiryResultDto> InquireAsync(
        BillerInquiryRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var accountNumber = GetInput(request.CustomerInputs, "accountNumber");
        var requestXml = CreateEnvelope(new XElement(Aqua + "InquiryRequest",
            new XElement(Aqua + "AccountNumber", accountNumber),
            new XElement(Aqua + "ServiceCode", request.ServiceId.ToString("D", CultureInfo.InvariantCulture))));

        try
        {
            using var response = await SendAsync(requestXml, "urn:AquaCo/Inquiry", cancellationToken);
            var xml = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return InquiryFailure("AQUACO_HTTP_ERROR", "AquaCo inquiry was unsuccessful.");
            }

            var document = XDocument.Parse(xml);
            if (HasSoapFault(document))
            {
                return InquiryFailure("AQUACO_SOAP_FAULT", "AquaCo could not complete the inquiry.");
            }

            var result = FindResult(document, "InquiryResponse");
            if (result is null || Value(result, "ResultCode") != "00" ||
                string.IsNullOrWhiteSpace(Value(result, "Reference")) ||
                Value(result, "Currency") != "EGP" ||
                !decimal.TryParse(Value(result, "OutstandingAmount"), NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out var amount) || amount < 0m)
            {
                var code = result is null ? "INVALID_RESPONSE" : Value(result, "ResultCode");
                return InquiryFailure(code, "AquaCo inquiry was unsuccessful.");
            }

            return new BillerInquiryResultDto(
                true, amount, "EGP", Value(result, "Reference"), null, null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is HttpRequestException or System.Xml.XmlException or
                                           OperationCanceledException or InvalidOperationException)
        {
            return InquiryFailure("AQUACO_UNAVAILABLE", "AquaCo inquiry could not be completed.");
        }
    }

    public async Task<BillerPaymentResultDto> SubmitPaymentAsync(
        BillerPaymentRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Amount <= 0m)
        {
            return new BillerPaymentResultDto(
                BillerPaymentOutcome.Failed,
                request.ProviderReference,
                "AMT-409",
                "AquaCo payment amount must be greater than zero.");
        }

        var accountNumber = GetInput(request.CustomerInputs, "accountNumber");
        var providerReference = request.ProviderReference ?? request.ClientReference;
        var requestXml = CreateEnvelope(new XElement(Aqua + "PaymentRequest",
            new XElement(Aqua + "AccountNumber", accountNumber),
            new XElement(Aqua + "Reference", providerReference),
            new XElement(Aqua + "Amount", request.Amount.ToString(CultureInfo.InvariantCulture)),
            new XElement(Aqua + "Currency", "EGP")));

        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(PaymentTimeout);

        try
        {
            using var response = await SendAsync(requestXml, "urn:AquaCo/Payment", timeoutSource.Token);
            var xml = await response.Content.ReadAsStringAsync(timeoutSource.Token);
            if ((int)response.StatusCode >= 500)
            {
                return PaymentUnknown("AQUACO_HTTP_ERROR", "AquaCo payment outcome could not be confirmed.");
            }

            var document = XDocument.Parse(xml);
            if (HasSoapFault(document))
            {
                return PaymentUnknown("AQUACO_SOAP_FAULT", "AquaCo payment outcome could not be confirmed.");
            }

            var result = FindResult(document, "PaymentResponse");
            var resultCode = result is null ? null : Value(result, "ResultCode");
            if (resultCode == "00" && response.IsSuccessStatusCode)
            {
                return new BillerPaymentResultDto(
                    BillerPaymentOutcome.Succeeded, Value(result!, "Reference"), null, null);
            }

            var isConfirmedRejectionStatus = response.IsSuccessStatusCode ||
                                             (int)response.StatusCode is >= 400 and < 500;
            if (isConfirmedRejectionStatus &&
                (resultCode is "ACCT-404" or "BILL-410" or "AMT-409"))
            {
                return new BillerPaymentResultDto(
                    BillerPaymentOutcome.Failed,
                    Value(result!, "Reference"),
                    resultCode,
                    Value(result!, "ResultText"));
            }

            return PaymentUnknown(
                resultCode == "SYS-500" ? "SYS-500" : "INVALID_RESPONSE",
                "AquaCo payment outcome could not be confirmed.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return PaymentUnknown("TIMEOUT", "AquaCo payment request timed out.");
        }
        catch (HttpRequestException)
        {
            return PaymentUnknown("AQUACO_UNAVAILABLE", "AquaCo payment outcome could not be confirmed.");
        }
        catch (System.Xml.XmlException)
        {
            return PaymentUnknown("INVALID_RESPONSE", "AquaCo returned an invalid payment response.");
        }
        catch (InvalidOperationException)
        {
            return PaymentUnknown("INVALID_RESPONSE", "AquaCo returned an unexpected payment response.");
        }
    }

    public async Task<BillerPaymentResultDto> QueryPaymentStatusAsync(
        BillerPaymentStatusRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var reference = request.ProviderReference ?? request.ClientReference;
        var elements = new List<XElement>
        {
            new(Aqua + "Reference", reference)
        };
        if (request.CustomerInputs.TryGetValue("accountNumber", out var accountNumber) &&
            !string.IsNullOrWhiteSpace(accountNumber))
        {
            elements.Add(new XElement(Aqua + "AccountNumber", accountNumber));
        }

        var requestXml = CreateEnvelope(new XElement(Aqua + "PaymentStatusRequest", elements));
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(PaymentTimeout);

        try
        {
            using var response = await SendAsync(requestXml, "urn:AquaCo/PaymentStatus", timeoutSource.Token);
            var xml = await response.Content.ReadAsStringAsync(timeoutSource.Token);
            if ((int)response.StatusCode >= 500)
            {
                return PaymentUnknown("AQUACO_HTTP_ERROR", "AquaCo payment status could not be confirmed.");
            }

            var document = XDocument.Parse(xml);
            if (HasSoapFault(document))
            {
                return PaymentUnknown("AQUACO_SOAP_FAULT", "AquaCo payment status could not be confirmed.");
            }

            var result = FindResult(document, "PaymentStatusResponse");
            var resultCode = result is null ? null : Value(result, "ResultCode");
            if (resultCode == "00" && response.IsSuccessStatusCode)
            {
                return new BillerPaymentResultDto(
                    BillerPaymentOutcome.Succeeded,
                    Value(result!, "Reference") ?? reference,
                    null,
                    null);
            }

            if (resultCode == "PENDING" && response.IsSuccessStatusCode)
            {
                return new BillerPaymentResultDto(
                    BillerPaymentOutcome.Accepted,
                    Value(result!, "Reference") ?? reference,
                    "PENDING",
                    Value(result!, "ResultText") ?? "AquaCo payment is still pending.");
            }

            var isConfirmedRejectionStatus = response.IsSuccessStatusCode ||
                                             (int)response.StatusCode is >= 400 and < 500;
            if (isConfirmedRejectionStatus &&
                (resultCode is "ACCT-404" or "BILL-410" or "AMT-409"))
            {
                return new BillerPaymentResultDto(
                    BillerPaymentOutcome.Failed,
                    Value(result!, "Reference"),
                    resultCode,
                    Value(result!, "ResultText"));
            }

            return PaymentUnknown(
                resultCode == "SYS-500" ? "SYS-500" : "INVALID_RESPONSE",
                "AquaCo payment status could not be confirmed.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return PaymentUnknown("TIMEOUT", "AquaCo payment status query timed out.");
        }
        catch (HttpRequestException)
        {
            return PaymentUnknown("AQUACO_UNAVAILABLE", "AquaCo payment status could not be confirmed.");
        }
        catch (System.Xml.XmlException)
        {
            return PaymentUnknown("INVALID_RESPONSE", "AquaCo returned an invalid status response.");
        }
        catch (InvalidOperationException)
        {
            return PaymentUnknown("INVALID_RESPONSE", "AquaCo returned an unexpected status response.");
        }
    }

    private async Task<HttpResponseMessage> SendAsync(
        XDocument envelope,
        string soapAction,
        CancellationToken cancellationToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, Endpoint)
        {
            Content = new StringContent(envelope.ToString(SaveOptions.DisableFormatting), Encoding.UTF8, "text/xml")
        };
        request.Headers.TryAddWithoutValidation("SOAPAction", $"\"{soapAction}\"");
        try
        {
            return await httpClient.SendAsync(request, cancellationToken);
        }
        finally
        {
            request.Dispose();
        }
    }

    private static XDocument CreateEnvelope(XElement operation) => new(
        new XDeclaration("1.0", "utf-8", null),
        new XElement(Soap + "Envelope",
            new XAttribute(XNamespace.Xmlns + "soap", Soap),
            new XElement(Soap + "Body", operation)));

    private static bool HasSoapFault(XDocument document) =>
        GetSoapBody(document)?.Elements(Soap + "Fault").Any() == true;

    private static XElement? FindResult(XDocument document, string responseName) =>
        GetSoapBody(document)?.Elements().FirstOrDefault(element =>
            element.Name == Aqua + responseName);

    private static XElement? GetSoapBody(XDocument document) =>
        document.Root?.Name == Soap + "Envelope"
            ? document.Root.Element(Soap + "Body")
            : null;

    private static string? Value(XElement element, string name) =>
        element.Elements().FirstOrDefault(child => child.Name.LocalName == name)?.Value;

    private static string GetInput(IReadOnlyDictionary<string, string> inputs, string key) =>
        inputs.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value
            : throw new ArgumentException($"Customer input '{key}' is required.", nameof(inputs));

    private static BillerInquiryResultDto InquiryFailure(string? code, string message) =>
        new(false, null, null, null, code, message);

    private static BillerPaymentResultDto PaymentUnknown(string code, string message) =>
        new(BillerPaymentOutcome.Unknown, null, code, message);
}
