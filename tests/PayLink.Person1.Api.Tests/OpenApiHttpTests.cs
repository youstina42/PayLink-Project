using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Hosting;

namespace PayLink.Person1.Api.Tests;

public sealed class OpenApiHttpTests
{
    [Fact]
    public async Task Generated_openapi_contains_all_twenty_one_mapped_operations_and_their_contracts()
    {
        await using var host = await Person1ApiTestHost.StartAsync();
        using var response = await host.Client.GetAsync("/openapi/v1.json");
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;
        var paths = root.GetProperty("paths");
        var operations = new (string Path, string Method, string OperationId)[]
        {
            ("/api/accounts/customers", "post", "RegisterCustomer"),
            ("/api/accounts/customers/{customerId}", "get", "GetCustomer"),
            ("/api/accounts/customers/{customerId}/mobile-number", "put", "UpdateCustomerMobileNumber"),
            ("/api/accounts/customers/{customerId}/email-address", "put", "UpdateCustomerEmailAddress"),
            ("/api/accounts/customers/{customerId}/wallet", "get", "GetWalletBalance"),
            ("/api/accounts/customers/{customerId}/wallet/transactions", "get", "GetWalletTransactionHistory"),
            ("/api/accounts/customers/{customerId}/verification", "put", "UpgradeCustomerVerification"),
            ("/api/accounts/customers/{customerId}/block", "post", "BlockCustomerAccount"),
            ("/api/accounts/customers/{customerId}/unblock", "post", "UnblockCustomerAccount"),
            ("/api/accounts/customers/{customerId}/refund-requests", "post", "RequestRefund"),
            ("/api/accounts/admin/refund-requests/{refundRequestId}/approval", "post", "ApproveRefund"),
            ("/api/accounts/customers/{customerId}/simulated-card-top-ups", "post", "SimulatedCardTopUp"),
            ("/api/accounts/customers/{customerId}/agent-cash-top-ups", "post", "AgentCashTopUp"),
            ("/api/fees/quotes", "post", "CalculateFeeQuote"),
            ("/api/admin/fees/rules/{feeRuleId}", "put", "UpdateFeeRule"),
            ("/api/accounts/admin/payment-limits", "get", "GetPaymentLimitRules"),
            ("/api/accounts/admin/payment-limits/{verificationLevel}", "put", "UpdatePaymentLimitRule"),
            ("/api/admin/fees/promotions", "get", "GetPromotions"),
            ("/api/admin/fees/promotions", "post", "CreatePromotion"),
            ("/api/admin/fees/promotions/{promotionId}", "get", "GetPromotion"),
            ("/api/admin/fees/promotions/{promotionId}", "put", "UpdatePromotion"),
            ("/api/admin/fees/rules", "get", "GetFeeRules"),
            ("/api/admin/fees/rules", "post", "CreateFeeRule"),
            ("/api/admin/fees/rules/{feeRuleId}", "get", "GetFeeRule"),
            ("/api/admin/customers", "get", "GetAdministrativeCustomers"),
            ("/api/admin/audit-logs", "get", "GetAdministrativeAuditLogs"),
            ("/api/accounts/customers/{customerId}/refund-requests", "get", "GetCustomerRefundRequests"),
            ("/api/accounts/admin/refund-requests", "get", "GetStaffRefundRequests"),
            ("/api/accounts/refund-requests/{refundRequestId}", "get", "GetRefundRequest"),
            ("/api/accounts/admin/refund-requests/{refundRequestId}/rejection", "post", "RejectRefund")
        };
        var operationIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (path, method, operationId) in operations)
        {
            var operation = paths.GetProperty(path).GetProperty(method);
            Assert.Equal(operationId, operation.GetProperty("operationId").GetString());
            Assert.True(operationIds.Add(operationId), $"Duplicate operation ID: {operationId}");
        }

        var generatedOperationCount = paths.EnumerateObject()
            .SelectMany(path => path.Value.EnumerateObject())
            .Count(property => property.Name is "get" or "post" or "put" or "delete" or "patch");
        Assert.Equal(30, generatedOperationCount);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var registration = paths.GetProperty("/api/accounts/customers").GetProperty("post");
        Assert.True(registration.GetProperty("requestBody").GetProperty("required").GetBoolean());
        Assert.Equal("RegisterCustomerApiRequest", GetSchemaReference(registration, "requestBody"));
        Assert.True(registration.GetProperty("responses").TryGetProperty("201", out _));
        Assert.True(registration.GetProperty("responses").TryGetProperty("400", out _));
        Assert.False(registration.GetProperty("responses").TryGetProperty("401", out _));

        var cardTopUp = paths.GetProperty(
                "/api/accounts/customers/{customerId}/simulated-card-top-ups")
            .GetProperty("post");
        Assert.Equal("SimulatedCardTopUpApiRequest", GetSchemaReference(cardTopUp, "requestBody"));
        Assert.True(cardTopUp.GetProperty("responses").TryGetProperty("401", out _));
        Assert.True(cardTopUp.GetProperty("responses").TryGetProperty("403", out _));

        var promotionCreate = paths.GetProperty("/api/admin/fees/promotions").GetProperty("post");
        Assert.Equal("CreatePromotionApiRequest", GetSchemaReference(promotionCreate, "requestBody"));
        Assert.True(promotionCreate.GetProperty("responses").TryGetProperty("201", out _));
        Assert.True(promotionCreate.GetProperty("responses").TryGetProperty("409", out _));

        var promotionId = paths.GetProperty("/api/admin/fees/promotions/{promotionId}")
            .GetProperty("put")
            .GetProperty("parameters")
            .EnumerateArray()
            .Single(parameter => parameter.GetProperty("name").GetString() == "promotionId");
        Assert.True(promotionId.GetProperty("required").GetBoolean());
        Assert.Equal("path", promotionId.GetProperty("in").GetString());

        var schemas = root.GetProperty("components").GetProperty("schemas");
        Assert.Contains(
            schemas.GetProperty("RegisterCustomerApiRequest").GetProperty("required")
                .EnumerateArray()
                .Select(value => value.GetString()),
            value => value == "name");
        Assert.Contains(
            schemas.GetProperty("RegisterCustomerApiRequest").GetProperty("required")
                .EnumerateArray()
                .Select(value => value.GetString()),
            value => value == "mobileNumber");
        Assert.Contains(
            schemas.GetProperty("CreatePromotionApiRequest").GetProperty("required")
                .EnumerateArray()
                .Select(value => value.GetString()),
            value => value == "startDate");
        Assert.False(root.GetProperty("components").TryGetProperty("securitySchemes", out _));
    }

    [Fact]
    public async Task Generated_openapi_describes_person_one_routes_schemas_and_responses()
    {
        await using var host = await Person1ApiTestHost.StartAsync();
        using var response = await host.Client.GetAsync("/openapi/v1.json");
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;
        var paths = root.GetProperty("paths");
        var registration = paths.GetProperty("/api/accounts/customers").GetProperty("post");
        var updateMobileNumber = paths
            .GetProperty("/api/accounts/customers/{customerId}/mobile-number")
            .GetProperty("put");
        var refundRequest = paths.GetProperty(
                "/api/accounts/customers/{customerId}/refund-requests")
            .GetProperty("post");
        var quote = paths.GetProperty("/api/fees/quotes").GetProperty("post");
        var update = paths.GetProperty("/api/admin/fees/rules/{feeRuleId}").GetProperty("put");
        var limits = paths.GetProperty("/api/accounts/admin/payment-limits");
        var promotions = paths.GetProperty("/api/admin/fees/promotions");
        var components = root.GetProperty("components").GetProperty("schemas");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("RegisterCustomer", registration.GetProperty("operationId").GetString());
        Assert.Equal("UpdateCustomerMobileNumber", updateMobileNumber.GetProperty("operationId").GetString());
        Assert.True(updateMobileNumber.GetProperty("responses").TryGetProperty("204", out _));
        Assert.True(updateMobileNumber.GetProperty("responses").TryGetProperty("403", out _));
        Assert.True(registration.GetProperty("responses").TryGetProperty("201", out _));
        var registrationBadRequest = registration.GetProperty("responses").GetProperty("400");
        Assert.True(registrationBadRequest.GetProperty("content")
            .TryGetProperty("application/problem+json", out _));
        Assert.True(registration.GetProperty("responses").TryGetProperty("500", out _));
        var acceptedRefund = refundRequest.GetProperty("responses").GetProperty("202");
        Assert.True(acceptedRefund.GetProperty("content").TryGetProperty("application/json", out _));
        Assert.False(refundRequest.GetProperty("responses").TryGetProperty("201", out _));
        Assert.Equal("CalculateFeeQuote", quote.GetProperty("operationId").GetString());
        Assert.Equal("GetPaymentLimitRules", limits.GetProperty("get").GetProperty("operationId").GetString());
        Assert.Equal("UpdatePaymentLimitRule",
            paths.GetProperty("/api/accounts/admin/payment-limits/{verificationLevel}")
                .GetProperty("put")
                .GetProperty("operationId")
                .GetString());
        Assert.True(limits.GetProperty("get").GetProperty("responses").TryGetProperty("200", out _));
        Assert.Equal("CreatePromotion", promotions.GetProperty("post").GetProperty("operationId").GetString());
        Assert.True(promotions.GetProperty("post").GetProperty("responses").TryGetProperty("201", out _));
        Assert.Equal("GetPromotion",
            paths.GetProperty("/api/admin/fees/promotions/{promotionId}")
                .GetProperty("get")
                .GetProperty("operationId")
                .GetString());
        Assert.Equal("UpdatePromotion",
            paths.GetProperty("/api/admin/fees/promotions/{promotionId}")
                .GetProperty("put")
                .GetProperty("operationId")
                .GetString());
        var unauthorized = quote.GetProperty("responses").GetProperty("401");
        Assert.True(unauthorized.GetProperty("content")
            .TryGetProperty("application/problem+json", out _));
        Assert.True(update.GetProperty("responses").GetProperty("403").GetProperty("content")
            .TryGetProperty("application/problem+json", out _));
        Assert.True(components.TryGetProperty("RegisterCustomerApiRequest", out _));
        Assert.True(components.TryGetProperty("CustomerRegistrationApiResponse", out _));
        Assert.True(components.TryGetProperty("FeeQuoteApiResponse", out _));
        Assert.True(components.TryGetProperty("PaymentLimitRuleApiResponse", out _));
        Assert.True(components.TryGetProperty("CreatePromotionApiRequest", out _));
        Assert.True(components.TryGetProperty("PromotionApiResponse", out _));
        Assert.False(paths.TryGetProperty("/api/fees/commissions", out _));
        Assert.True(host.AllowsAnonymous("/api/accounts/customers", "POST"));
        Assert.True(host.HasAuthorizationMetadata(
            "/api/accounts/customers/{customerId:guid}/mobile-number",
            "PUT"));
        Assert.True(host.HasAuthorizationMetadata("/api/fees/quotes", "POST"));
        Assert.True(host.HasAuthorizationMetadata(
            "/api/admin/fees/rules/{feeRuleId:guid}",
            "PUT"));
        Assert.True(host.HasAuthorizationMetadata(
            "/api/accounts/admin/payment-limits",
            "GET"));
        Assert.True(host.HasAuthorizationMetadata(
            "/api/admin/fees/promotions",
            "POST"));
        Assert.False(root.GetProperty("components").TryGetProperty("securitySchemes", out _));
    }

    [Fact]
    public async Task Openapi_card_top_up_path_is_present_only_in_nonproduction_mapping()
    {
        await using var testHost = await Person1ApiTestHost.StartAsync();
        using var testDocumentResponse = await testHost.Client.GetAsync("/openapi/v1.json");
        using var testDocument = JsonDocument.Parse(await testDocumentResponse.Content.ReadAsStringAsync());
        var testPaths = testDocument.RootElement.GetProperty("paths");
        Assert.True(testPaths.TryGetProperty(
            "/api/accounts/customers/{customerId}/simulated-card-top-ups",
            out _));

        await using var productionHost = await Person1ApiTestHost.StartAsync(Environments.Production);
        using var productionDocumentResponse = await productionHost.Client.GetAsync("/openapi/v1.json");
        using var productionDocument = JsonDocument.Parse(
            await productionDocumentResponse.Content.ReadAsStringAsync());
        var productionPaths = productionDocument.RootElement.GetProperty("paths");

        Assert.False(productionPaths.TryGetProperty(
            "/api/accounts/customers/{customerId}/simulated-card-top-ups",
            out _));
    }

    private static string? GetSchemaReference(JsonElement operation, string bodyOrResponse)
    {
        var schema = bodyOrResponse == "requestBody"
            ? operation.GetProperty("requestBody")
                .GetProperty("content")
                .GetProperty("application/json")
                .GetProperty("schema")
            : operation.GetProperty("responses")
                .GetProperty(bodyOrResponse)
                .GetProperty("content")
                .GetProperty("application/json")
                .GetProperty("schema");

        return schema.TryGetProperty("$ref", out var reference)
            ? reference.GetString()?.Split('/').Last()
            : null;
    }
}
