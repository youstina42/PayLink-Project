using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PayLink.Api.Data;

namespace PayLink.Tests.BillerCatalog.Integration;

public sealed class BillerCatalogEndpointsTests
{
    [Fact]
    public async Task Get_billers_filters_status_case_insensitively_and_orders_by_name()
    {
        await using var host = await BillerCatalogTestHost.CreateAsync();
        await host.AddBillerAsync("Zulu", "Active");
        await host.AddBillerAsync("Alpha", "ACTIVE");
        await host.AddBillerAsync("Inactive", "Inactive");

        using var response = await host.Client.GetAsync("/api/billers?status=active");
        using var body = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            ["Alpha", "Zulu"],
            body.RootElement.EnumerateArray()
                .Select(item => item.GetProperty("name").GetString()));
    }

    [Fact]
    public async Task Get_billers_ignores_blank_status_and_returns_empty_for_unknown_status()
    {
        await using var host = await BillerCatalogTestHost.CreateAsync();
        await host.AddBillerAsync("Zulu", "Active");
        await host.AddBillerAsync("Alpha", "Active");
        await host.AddBillerAsync("Inactive", "Inactive");

        foreach (var query in new[] { "", "?status=", "?status=%20%20" })
        {
            using var response = await host.Client.GetAsync($"/api/billers{query}");
            using var body = await ReadJsonAsync(response);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(
                ["Alpha", "Inactive", "Zulu"],
                body.RootElement.EnumerateArray()
                    .Select(item => item.GetProperty("name").GetString()));
        }

        using var invalidResponse = await host.Client.GetAsync("/api/billers?status=Unknown");
        using var invalidBody = await ReadJsonAsync(invalidResponse);

        Assert.Equal(HttpStatusCode.OK, invalidResponse.StatusCode);
        Assert.Empty(invalidBody.RootElement.EnumerateArray());
    }

    [Fact]
    public async Task Get_biller_returns_the_biller_or_the_existing_not_found_response()
    {
        await using var host = await BillerCatalogTestHost.CreateAsync();
        var biller = await host.AddBillerAsync();

        using var foundResponse = await host.Client.GetAsync($"/api/billers/{biller.Id}");
        using var foundBody = await ReadJsonAsync(foundResponse);
        Assert.Equal(HttpStatusCode.OK, foundResponse.StatusCode);
        Assert.Equal(biller.Id.ToString(), foundBody.RootElement.GetProperty("id").GetString());

        using var missingResponse = await host.Client.GetAsync($"/api/billers/{Guid.NewGuid()}");
        using var missingBody = await ReadJsonAsync(missingResponse);
        Assert.Equal(HttpStatusCode.NotFound, missingResponse.StatusCode);
        Assert.Equal("Biller not found.", missingBody.RootElement.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Post_biller_normalizes_fields_and_returns_created_location()
    {
        await using var host = await BillerCatalogTestHost.CreateAsync();
        var request = new
        {
            code = " water ",
            name = " Water ",
            serviceType = " Utility ",
            protocol = " rest ",
            status = " active ",
            adapterKey = " water-adapter "
        };

        using var response = await host.Client.PostAsJsonAsync("/api/billers", request);
        using var body = await ReadJsonAsync(response);
        var id = body.RootElement.GetProperty("id").GetString();

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal($"/api/billers/{id}", response.Headers.Location?.OriginalString);
        Assert.Equal("WATER", body.RootElement.GetProperty("code").GetString());
        Assert.Equal("Water", body.RootElement.GetProperty("name").GetString());
        Assert.Equal("REST", body.RootElement.GetProperty("protocol").GetString());
        Assert.Equal("Active", body.RootElement.GetProperty("status").GetString());
        Assert.Equal("water-adapter", body.RootElement.GetProperty("adapterKey").GetString());

        using var duplicateResponse = await host.Client.PostAsJsonAsync("/api/billers", request);
        using var duplicateBody = await ReadJsonAsync(duplicateResponse);
        Assert.Equal(HttpStatusCode.Conflict, duplicateResponse.StatusCode);
        Assert.Equal("Biller code already exists.", duplicateBody.RootElement.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Post_biller_preserves_required_field_and_protocol_validation_messages()
    {
        await using var host = await BillerCatalogTestHost.CreateAsync();

        using var missingFieldResponse = await host.Client.PostAsJsonAsync(
            "/api/billers",
            new { code = "", name = "Water", serviceType = "Utility", protocol = "REST", status = "Active", adapterKey = "test" });
        using var missingFieldBody = await ReadJsonAsync(missingFieldResponse);
        Assert.Equal(HttpStatusCode.BadRequest, missingFieldResponse.StatusCode);
        Assert.Equal("All biller fields are required.", missingFieldBody.RootElement.GetProperty("message").GetString());

        using var protocolResponse = await host.Client.PostAsJsonAsync(
            "/api/billers",
            new { code = "WATER", name = "Water", serviceType = "Utility", protocol = "HTTP", status = "Active", adapterKey = "test" });
        using var protocolBody = await ReadJsonAsync(protocolResponse);
        Assert.Equal(HttpStatusCode.BadRequest, protocolResponse.StatusCode);
        Assert.Equal("Protocol must be REST, SOAP, or BATCH.", protocolBody.RootElement.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Put_biller_requires_all_fields_and_updates_the_existing_biller()
    {
        await using var host = await BillerCatalogTestHost.CreateAsync();
        var biller = await host.AddBillerAsync();

        using var invalidResponse = await host.Client.PutAsJsonAsync(
            $"/api/billers/{biller.Id}",
            new { code = "", name = "Updated", serviceType = "Utility", protocol = "REST", status = "Active", adapterKey = "test" });
        using var invalidBody = await ReadJsonAsync(invalidResponse);
        Assert.Equal(HttpStatusCode.BadRequest, invalidResponse.StatusCode);
        Assert.Equal("All biller fields are required.", invalidBody.RootElement.GetProperty("message").GetString());

        using var response = await host.Client.PutAsJsonAsync(
            $"/api/billers/{biller.Id}",
            new { code = "updated", name = " Updated ", serviceType = " Utility ", protocol = " soap ", status = " inactive ", adapterKey = " updated-adapter " });
        using var body = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("UPDATED", body.RootElement.GetProperty("code").GetString());
        Assert.Equal("Updated", body.RootElement.GetProperty("name").GetString());
        Assert.Equal("SOAP", body.RootElement.GetProperty("protocol").GetString());
        Assert.Equal("Inactive", body.RootElement.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Patch_biller_updates_only_provided_fields_and_rejects_an_empty_patch()
    {
        await using var host = await BillerCatalogTestHost.CreateAsync();
        var biller = await host.AddBillerAsync(name: "Original", code: "ORIGINAL");

        using var response = await host.Client.PatchAsJsonAsync(
            $"/api/billers/{biller.Id}",
            new { name = " Updated " });
        using var body = await ReadJsonAsync(response);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Updated", body.RootElement.GetProperty("name").GetString());
        Assert.Equal("ORIGINAL", body.RootElement.GetProperty("code").GetString());

        using var emptyResponse = await host.Client.PatchAsJsonAsync(
            $"/api/billers/{biller.Id}",
            new { });
        using var emptyBody = await ReadJsonAsync(emptyResponse);
        Assert.Equal(HttpStatusCode.BadRequest, emptyResponse.StatusCode);
        Assert.Equal("At least one field must be provided.", emptyBody.RootElement.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Post_service_creates_a_service_and_preserves_validation_responses()
    {
        await using var host = await BillerCatalogTestHost.CreateAsync();
        var biller = await host.AddBillerAsync();

        using var response = await host.Client.PostAsJsonAsync(
            $"/api/billers/{biller.Id}/services",
            new { name = " Electricity ", minAmount = 1m, maxAmount = 500m });
        using var body = await ReadJsonAsync(response);
        var serviceId = body.RootElement.GetProperty("id").GetString();
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal($"/api/billers/{biller.Id}/services/{serviceId}", response.Headers.Location?.OriginalString);
        Assert.Equal("Electricity", body.RootElement.GetProperty("name").GetString());

        using var invalidResponse = await host.Client.PostAsJsonAsync(
            $"/api/billers/{biller.Id}/services",
            new { name = "Invalid", minAmount = 10m, maxAmount = 5m });
        using var invalidBody = await ReadJsonAsync(invalidResponse);
        Assert.Equal(HttpStatusCode.BadRequest, invalidResponse.StatusCode);
        Assert.Equal("Invalid minimum or maximum amount.", invalidBody.RootElement.GetProperty("message").GetString());

        var inactiveBiller = await host.AddBillerAsync(status: "Inactive");
        using var inactiveResponse = await host.Client.PostAsJsonAsync(
            $"/api/billers/{inactiveBiller.Id}/services",
            new { name = "Electricity", minAmount = 1m, maxAmount = 500m });
        using var inactiveBody = await ReadJsonAsync(inactiveResponse);
        Assert.Equal(HttpStatusCode.BadRequest, inactiveResponse.StatusCode);
        Assert.Equal("Cannot add a service to an inactive biller.", inactiveBody.RootElement.GetProperty("message").GetString());
    }

    [Theory]
    [InlineData("Electricity")]
    [InlineData("ELECTRICITY")]
    [InlineData(" electricity ")]
    public async Task Post_service_returns_conflict_for_duplicate_name_within_the_same_biller(
        string duplicateName)
    {
        await using var host = await BillerCatalogTestHost.CreateAsync();
        var biller = await host.AddBillerAsync();
        await host.AddServiceAsync(biller.Id, "Electricity");

        using var response = await host.Client.PostAsJsonAsync(
            $"/api/billers/{biller.Id}/services",
            new { name = duplicateName, minAmount = 1m, maxAmount = 100m });
        using var body = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(
            "A service with this name already exists for this biller.",
            body.RootElement.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Post_service_allows_the_same_name_under_different_billers()
    {
        await using var host = await BillerCatalogTestHost.CreateAsync();
        var firstBiller = await host.AddBillerAsync();
        var secondBiller = await host.AddBillerAsync();
        await host.AddServiceAsync(firstBiller.Id, "Electricity");

        using var response = await host.Client.PostAsJsonAsync(
            $"/api/billers/{secondBiller.Id}/services",
            new { name = "Electricity", minAmount = 1m, maxAmount = 100m });
        using var body = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(secondBiller.Id.ToString(), body.RootElement.GetProperty("billerId").GetString());
        Assert.Equal("Electricity", body.RootElement.GetProperty("name").GetString());
    }

    [Fact]
    public async Task Get_services_returns_sorted_results_and_not_found_for_a_missing_biller()
    {
        await using var host = await BillerCatalogTestHost.CreateAsync();
        var biller = await host.AddBillerAsync();
        await host.AddServiceAsync(biller.Id, "Zulu");
        await host.AddServiceAsync(biller.Id, "Alpha");

        using var response = await host.Client.GetAsync($"/api/billers/{biller.Id}/services");
        using var body = await ReadJsonAsync(response);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            ["Alpha", "Zulu"],
            body.RootElement.EnumerateArray()
                .Select(item => item.GetProperty("name").GetString()));

        using var missingResponse = await host.Client.GetAsync($"/api/billers/{Guid.NewGuid()}/services");
        using var missingBody = await ReadJsonAsync(missingResponse);
        Assert.Equal(HttpStatusCode.NotFound, missingResponse.StatusCode);
        Assert.Equal("Biller not found.", missingBody.RootElement.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Get_service_is_scoped_to_the_requested_biller()
    {
        await using var host = await BillerCatalogTestHost.CreateAsync();
        var biller = await host.AddBillerAsync();
        var otherBiller = await host.AddBillerAsync();
        var service = await host.AddServiceAsync(biller.Id);

        using var foundResponse = await host.Client.GetAsync(
            $"/api/billers/{biller.Id}/services/{service.Id}");
        Assert.Equal(HttpStatusCode.OK, foundResponse.StatusCode);

        using var missingResponse = await host.Client.GetAsync(
            $"/api/billers/{otherBiller.Id}/services/{service.Id}");
        using var missingBody = await ReadJsonAsync(missingResponse);
        Assert.Equal(HttpStatusCode.NotFound, missingResponse.StatusCode);
        Assert.Equal("Service not found for this biller.", missingBody.RootElement.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Put_service_updates_values_and_checks_amounts_and_biller_status()
    {
        await using var host = await BillerCatalogTestHost.CreateAsync();
        var biller = await host.AddBillerAsync();
        var service = await host.AddServiceAsync(biller.Id);

        using var response = await host.Client.PutAsJsonAsync(
            $"/api/billers/{biller.Id}/services/{service.Id}",
            new { name = " Updated ", minAmount = 5m, maxAmount = 250m });
        using var body = await ReadJsonAsync(response);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Updated", body.RootElement.GetProperty("name").GetString());
        Assert.Equal(5m, body.RootElement.GetProperty("minAmount").GetDecimal());
        Assert.Equal(250m, body.RootElement.GetProperty("maxAmount").GetDecimal());

        using var invalidResponse = await host.Client.PutAsJsonAsync(
            $"/api/billers/{biller.Id}/services/{service.Id}",
            new { name = "Invalid", minAmount = 10m, maxAmount = 5m });
        using var invalidBody = await ReadJsonAsync(invalidResponse);
        Assert.Equal(HttpStatusCode.BadRequest, invalidResponse.StatusCode);
        Assert.Equal("Invalid minimum or maximum amount.", invalidBody.RootElement.GetProperty("message").GetString());

        await using var dbContext = host.CreateDbContext();
        var persistedBiller = await dbContext.Billers.SingleAsync(item => item.Id == biller.Id);
        persistedBiller.Status = "Inactive";
        await dbContext.SaveChangesAsync();

        using var inactiveResponse = await host.Client.PutAsJsonAsync(
            $"/api/billers/{biller.Id}/services/{service.Id}",
            new { name = "Updated", minAmount = 5m, maxAmount = 250m });
        using var inactiveBody = await ReadJsonAsync(inactiveResponse);
        Assert.Equal(HttpStatusCode.BadRequest, inactiveResponse.StatusCode);
        Assert.Equal("Cannot update services for an inactive biller.", inactiveBody.RootElement.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Put_service_returns_conflict_when_renaming_to_another_service_name()
    {
        await using var host = await BillerCatalogTestHost.CreateAsync();
        var biller = await host.AddBillerAsync();
        var serviceToUpdate = await host.AddServiceAsync(biller.Id, "Water");
        await host.AddServiceAsync(biller.Id, "Electricity");

        using var response = await host.Client.PutAsJsonAsync(
            $"/api/billers/{biller.Id}/services/{serviceToUpdate.Id}",
            new { name = " electricity ", minAmount = 1m, maxAmount = 100m });
        using var body = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(
            "A service with this name already exists for this biller.",
            body.RootElement.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Put_service_succeeds_when_name_is_unchanged()
    {
        await using var host = await BillerCatalogTestHost.CreateAsync();
        var biller = await host.AddBillerAsync();
        var service = await host.AddServiceAsync(biller.Id, "Electricity");

        using var response = await host.Client.PutAsJsonAsync(
            $"/api/billers/{biller.Id}/services/{service.Id}",
            new { name = " Electricity ", minAmount = 5m, maxAmount = 250m });
        using var body = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Electricity", body.RootElement.GetProperty("name").GetString());
    }

    [Fact]
    public async Task Patch_service_status_normalizes_values_and_rejects_invalid_status()
    {
        await using var host = await BillerCatalogTestHost.CreateAsync();
        var biller = await host.AddBillerAsync();
        var service = await host.AddServiceAsync(biller.Id);

        using var invalidResponse = await host.Client.PatchAsJsonAsync(
            $"/api/billers/{biller.Id}/services/{service.Id}",
            new { status = "Paused" });
        using var invalidBody = await ReadJsonAsync(invalidResponse);
        Assert.Equal(HttpStatusCode.BadRequest, invalidResponse.StatusCode);
        Assert.Equal("Status must be Active or Inactive.", invalidBody.RootElement.GetProperty("message").GetString());

        using var response = await host.Client.PatchAsJsonAsync(
            $"/api/billers/{biller.Id}/services/{service.Id}",
            new { status = " inactive " });
        using var body = await ReadJsonAsync(response);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Inactive", body.RootElement.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Post_required_field_creates_field_and_rejects_duplicate_labels()
    {
        await using var host = await BillerCatalogTestHost.CreateAsync();
        var biller = await host.AddBillerAsync();
        var service = await host.AddServiceAsync(biller.Id);
        var request = new { label = " Account number ", type = " Text ", validationRule = " Required " };

        using var response = await host.Client.PostAsJsonAsync(
            $"/api/billers/{biller.Id}/services/{service.Id}/required-fields",
            request);
        using var body = await ReadJsonAsync(response);
        var fieldId = body.RootElement.GetProperty("id").GetString();
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(
            $"/api/billers/{biller.Id}/services/{service.Id}/required-fields/{fieldId}",
            response.Headers.Location?.OriginalString);
        Assert.Equal("Account number", body.RootElement.GetProperty("label").GetString());

        using var duplicateResponse = await host.Client.PostAsJsonAsync(
            $"/api/billers/{biller.Id}/services/{service.Id}/required-fields",
            new { label = "ACCOUNT NUMBER", type = "Text", validationRule = "Required" });
        using var duplicateBody = await ReadJsonAsync(duplicateResponse);
        Assert.Equal(HttpStatusCode.Conflict, duplicateResponse.StatusCode);
        Assert.Equal(
            "A required field with this label already exists for this service.",
            duplicateBody.RootElement.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Required_field_rules_return_controlled_errors_when_malformed_or_out_of_range()
    {
        await using var host = await BillerCatalogTestHost.CreateAsync();
        var biller = await host.AddBillerAsync();
        var service = await host.AddServiceAsync(biller.Id);
        var requiredFieldsPath = $"/api/billers/{biller.Id}/services/{service.Id}/required-fields";

        using var createResponse = await host.Client.PostAsJsonAsync(
            requiredFieldsPath,
            new
            {
                label = "Account",
                type = "Number",
                validationRule = "exactly 2147483648 digits"
            });
        using var createBody = await ReadJsonAsync(createResponse);
        Assert.Equal(HttpStatusCode.BadRequest, createResponse.StatusCode);
        Assert.Equal(
            "ValidationRule contains an unsupported or malformed rule.",
            createBody.RootElement.GetProperty("message").GetString());

        var validField = await host.AddRequiredFieldAsync(
            service.Id,
            label: "Secondary account",
            validationRule: "Required");
        using var updateResponse = await host.Client.PutAsJsonAsync(
            $"{requiredFieldsPath}/{validField.Id}",
            new
            {
                label = validField.Label,
                type = validField.Type,
                validationRule = "exactly 2147483648 digits"
            });
        using var updateBody = await ReadJsonAsync(updateResponse);
        Assert.Equal(HttpStatusCode.BadRequest, updateResponse.StatusCode);
        Assert.Equal(
            "ValidationRule contains an unsupported or malformed rule.",
            updateBody.RootElement.GetProperty("message").GetString());

        var field = await host.AddRequiredFieldAsync(
            service.Id,
            validationRule: "maximum length 999999999999999999999");
        using var validationResponse = await host.Client.PostAsJsonAsync(
            $"/api/billers/{biller.Id}/services/{service.Id}/validate-input",
            new { customerInputs = new Dictionary<string, string> { [field.Label] = "1234" } });
        using var validationBody = await ReadJsonAsync(validationResponse);
        Assert.Equal(HttpStatusCode.BadRequest, validationResponse.StatusCode);
        Assert.Equal(
            "ValidationRule contains an unsupported or malformed rule.",
            validationBody.RootElement.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Get_required_fields_returns_fields_and_checks_service_parent()
    {
        await using var host = await BillerCatalogTestHost.CreateAsync();
        var biller = await host.AddBillerAsync();
        var service = await host.AddServiceAsync(biller.Id);
        await host.AddRequiredFieldAsync(service.Id);

        using var response = await host.Client.GetAsync(
            $"/api/billers/{biller.Id}/services/{service.Id}/required-fields");
        using var body = await ReadJsonAsync(response);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Single(body.RootElement.EnumerateArray());

        using var missingResponse = await host.Client.GetAsync(
            $"/api/billers/{biller.Id}/services/{Guid.NewGuid()}/required-fields");
        using var missingBody = await ReadJsonAsync(missingResponse);
        Assert.Equal(HttpStatusCode.NotFound, missingResponse.StatusCode);
        Assert.Equal("Service not found for this biller.", missingBody.RootElement.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Put_required_field_updates_values_and_rejects_duplicate_labels()
    {
        await using var host = await BillerCatalogTestHost.CreateAsync();
        var biller = await host.AddBillerAsync();
        var service = await host.AddServiceAsync(biller.Id);
        var field = await host.AddRequiredFieldAsync(service.Id);
        var otherField = await host.AddRequiredFieldAsync(service.Id, "Customer name");

        using var response = await host.Client.PutAsJsonAsync(
            $"/api/billers/{biller.Id}/services/{service.Id}/required-fields/{field.Id}",
            new { label = " Account ", type = " Number ", validationRule = " Required Digits only " });
        using var body = await ReadJsonAsync(response);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Account", body.RootElement.GetProperty("label").GetString());
        Assert.Equal("Number", body.RootElement.GetProperty("type").GetString());

        using var duplicateResponse = await host.Client.PutAsJsonAsync(
            $"/api/billers/{biller.Id}/services/{service.Id}/required-fields/{field.Id}",
            new { label = otherField.Label, type = "Text", validationRule = "Required" });
        using var duplicateBody = await ReadJsonAsync(duplicateResponse);
        Assert.Equal(HttpStatusCode.Conflict, duplicateResponse.StatusCode);
        Assert.Equal(
            "A required field with this label already exists for this service.",
            duplicateBody.RootElement.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Delete_required_field_returns_success_message_and_not_found_when_repeated()
    {
        await using var host = await BillerCatalogTestHost.CreateAsync();
        var biller = await host.AddBillerAsync();
        var service = await host.AddServiceAsync(biller.Id);
        var field = await host.AddRequiredFieldAsync(service.Id);
        var path = $"/api/billers/{biller.Id}/services/{service.Id}/required-fields/{field.Id}";

        using var response = await host.Client.DeleteAsync(path);
        using var body = await ReadJsonAsync(response);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Required field deleted successfully.", body.RootElement.GetProperty("message").GetString());

        using var missingResponse = await host.Client.DeleteAsync(path);
        using var missingBody = await ReadJsonAsync(missingResponse);
        Assert.Equal(HttpStatusCode.NotFound, missingResponse.StatusCode);
        Assert.Equal("Required field not found.", missingBody.RootElement.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Validate_input_returns_existing_valid_and_invalid_response_shapes()
    {
        await using var host = await BillerCatalogTestHost.CreateAsync();
        var biller = await host.AddBillerAsync();
        var service = await host.AddServiceAsync(biller.Id);
        await host.AddRequiredFieldAsync(service.Id, "Account", "Number", "Required Digits only exactly 4 digits");
        var path = $"/api/billers/{biller.Id}/services/{service.Id}/validate-input";

        using var validResponse = await host.Client.PostAsJsonAsync(
            path,
            new { customerInputs = new Dictionary<string, string> { ["Account"] = "1234" } });
        using var validBody = await ReadJsonAsync(validResponse);
        Assert.Equal(HttpStatusCode.OK, validResponse.StatusCode);
        Assert.True(validBody.RootElement.GetProperty("valid").GetBoolean());
        Assert.Equal("Customer inputs are valid.", validBody.RootElement.GetProperty("message").GetString());

        using var invalidResponse = await host.Client.PostAsJsonAsync(
            path,
            new { customerInputs = new Dictionary<string, string>() });
        using var invalidBody = await ReadJsonAsync(invalidResponse);
        Assert.Equal(HttpStatusCode.BadRequest, invalidResponse.StatusCode);
        Assert.False(invalidBody.RootElement.GetProperty("valid").GetBoolean());
        Assert.Equal(
            ["Account is required."],
            invalidBody.RootElement.GetProperty("errors").EnumerateArray().Select(item => item.GetString()));
    }

    [Fact]
    public async Task Validate_input_reports_inactive_biller_and_service_messages()
    {
        await using var host = await BillerCatalogTestHost.CreateAsync();
        var inactiveBiller = await host.AddBillerAsync(status: "Inactive");
        var serviceForInactiveBiller = await host.AddServiceAsync(inactiveBiller.Id);
        var billerPath = $"/api/billers/{inactiveBiller.Id}/services/{serviceForInactiveBiller.Id}/validate-input";

        using var inactiveBillerResponse = await host.Client.PostAsJsonAsync(
            billerPath,
            new { customerInputs = new Dictionary<string, string>() });
        using var inactiveBillerBody = await ReadJsonAsync(inactiveBillerResponse);
        Assert.Equal(HttpStatusCode.BadRequest, inactiveBillerResponse.StatusCode);
        Assert.Equal("This biller is currently inactive.", inactiveBillerBody.RootElement.GetProperty("message").GetString());

        var activeBiller = await host.AddBillerAsync();
        var inactiveService = await host.AddServiceAsync(activeBiller.Id, status: "Inactive");
        using var inactiveServiceResponse = await host.Client.PostAsJsonAsync(
            $"/api/billers/{activeBiller.Id}/services/{inactiveService.Id}/validate-input",
            new { customerInputs = new Dictionary<string, string>() });
        using var inactiveServiceBody = await ReadJsonAsync(inactiveServiceResponse);
        Assert.Equal(HttpStatusCode.BadRequest, inactiveServiceResponse.StatusCode);
        Assert.Equal("This service is currently inactive.", inactiveServiceBody.RootElement.GetProperty("message").GetString());
    }

    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync());
}
