using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using PayLink.Api.Data;
using PayLink.Api.Modules.FeesAndCommissions.Presentation;

namespace PayLink.Person1.Api.Tests;

public sealed class FeesAndCommissionsHttpTests
{
    [Fact]
    public async Task Fee_quote_requires_authentication_and_uses_configured_rule()
    {
        await using var host = await Person1ApiTestHost.StartAsync();
        var body = new FeeQuoteApiRequest
        {
            ServiceId = host.ServiceId,
            PaymentAmount = 100m
        };
        using var anonymous = await host.SendAsync(HttpMethod.Post, "/api/fees/quotes", body: body);
        using var malformedActor = await host.SendAsync(
            HttpMethod.Post,
            "/api/fees/quotes",
            userId: "not-a-guid",
            role: "Customer",
            body: body);
        using var quote = await host.SendAsync(
            HttpMethod.Post,
            "/api/fees/quotes",
            host.CustomerId,
            "Customer",
            body);
        using var conflictingClaims = host.CreateRequest(
            HttpMethod.Post,
            "/api/fees/quotes",
            host.CustomerId.ToString(),
            "Customer",
            body);
        conflictingClaims.Headers.Add(
            Person1TestAuthenticationHandler.SubjectHeader,
            host.AdminId.ToString());
        using var rejectedConflictingClaims = await host.Client.SendAsync(conflictingClaims);
        var result = await quote.Content.ReadFromJsonAsync<FeeQuoteApiResponse>();

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, malformedActor.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, rejectedConflictingClaims.StatusCode);
        var unauthorizedBody = await malformedActor.Content.ReadAsStringAsync();
        Assert.Contains("authenticated user identifier", unauthorizedBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("administrator", unauthorizedBody, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("application/problem+json", anonymous.Content.Headers.ContentType!.MediaType);
        Assert.Equal(HttpStatusCode.OK, quote.StatusCode);
        Assert.Equal(host.ServiceId, result!.ServiceId);
        Assert.Equal(2m, result.Fee);
        Assert.Equal(TimeSpan.Zero, result.QuotedAtUtc.Offset);
    }

    [Fact]
    public async Task Fee_quote_maps_invalid_amount_and_missing_rule_to_http_errors()
    {
        await using var host = await Person1ApiTestHost.StartAsync();
        using var invalidAmount = await host.SendAsync(
            HttpMethod.Post,
            "/api/fees/quotes",
            host.CustomerId,
            "Customer",
            new FeeQuoteApiRequest
            {
                ServiceId = host.ServiceId,
                PaymentAmount = 0m
            });
        using var missingRule = await host.SendAsync(
            HttpMethod.Post,
            "/api/fees/quotes",
            host.CustomerId,
            "Customer",
            new FeeQuoteApiRequest
            {
                ServiceId = host.MissingRuleServiceId,
                PaymentAmount = 100m
            });

        Assert.Equal(HttpStatusCode.BadRequest, invalidAmount.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missingRule.StatusCode);
    }

    [Fact]
    public async Task Fee_rule_update_is_admin_only_claim_derived_and_persisted_for_later_quotes()
    {
        await using var host = await Person1ApiTestHost.StartAsync();
        var path = $"/api/admin/fees/rules/{host.FeeRuleId}";
        var body = new
        {
            type = "Fixed",
            value = 3.75m,
            minimumFee = 0m,
            tiers = "[]",
            reason = "API administrator update",
            actorUserId = host.NonAdminId,
            feeRuleId = host.NonAdminId
        };
        using var customerUpdate = await host.SendAsync(
            HttpMethod.Put,
            path,
            host.CustomerId,
            "Customer",
            body);
        using var update = await host.SendAsync(
            HttpMethod.Put,
            path,
            host.AdminId,
            "Admin",
            body);
        var response = await update.Content.ReadFromJsonAsync<FeeRuleApiResponse>();
        var persisted = await host.ReadDatabaseAsync(db =>
            db.FeeRules.AsNoTracking().SingleAsync(rule => rule.Id == host.FeeRuleId));
        using var quote = await host.SendAsync(
            HttpMethod.Post,
            "/api/fees/quotes",
            host.CustomerId,
            "Customer",
            new FeeQuoteApiRequest
            {
                ServiceId = host.ServiceId,
                PaymentAmount = 100m
            });
        var quoteResult = await quote.Content.ReadFromJsonAsync<FeeQuoteApiResponse>();

        Assert.Equal(HttpStatusCode.Forbidden, customerUpdate.StatusCode);
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        Assert.Equal(host.FeeRuleId, response!.FeeRuleId);
        Assert.Equal("Fixed", response.Type);
        Assert.Equal(3.75m, persisted.Value);
        Assert.Equal(3.75m, quoteResult!.Fee);
    }

    [Fact]
    public async Task Admin_role_claim_conflicting_with_persisted_identity_is_forbidden()
    {
        await using var host = await Person1ApiTestHost.StartAsync();
        using var response = await host.SendAsync(
            HttpMethod.Put,
            $"/api/admin/fees/rules/{host.FeeRuleId}",
            host.NonAdminId,
            "Admin",
            new
            {
                type = "Fixed",
                value = 99m,
                minimumFee = 0m,
                tiers = "[]",
                reason = "Claim role is not the persisted role"
            });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var feeValue = await host.ReadDatabaseAsync(db =>
            db.FeeRules.Where(rule => rule.Id == host.FeeRuleId)
                .Select(rule => rule.Value)
                .SingleAsync());
        Assert.Equal(2m, feeValue);
    }

    [Fact]
    public async Task Required_fee_rule_fields_reject_whitespace_before_service_execution()
    {
        await using var host = await Person1ApiTestHost.StartAsync();
        using var response = await host.SendAsync(
            HttpMethod.Put,
            $"/api/admin/fees/rules/{host.FeeRuleId}",
            host.AdminId,
            "Admin",
            new
            {
                type = "Fixed",
                value = 3m,
                minimumFee = 0m,
                tiers = "[]",
                reason = "  \t "
            });
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType!.MediaType);
        Assert.Contains("\"Reason\"", body, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("Promotional")]
    [InlineData("0")]
    public async Task Fee_rule_update_rejects_unsupported_type_values_and_preserves_rule(
        string type)
    {
        await using var host = await Person1ApiTestHost.StartAsync();
        using var response = await host.SendAsync(
            HttpMethod.Put,
            $"/api/admin/fees/rules/{host.FeeRuleId}",
            host.AdminId,
            "Admin",
            new
            {
                type,
                value = 0m,
                minimumFee = 0m,
                tiers = "[]",
                reason = "Promotions are managed as date periods"
            });
        var persistedValue = await host.ReadDatabaseAsync(db => db.FeeRules
            .Where(item => item.Id == host.FeeRuleId)
            .Select(item => item.Value)
            .SingleAsync());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(2m, persistedValue);
    }

    [Fact]
    public async Task Promotion_periods_are_admin_only_non_overlapping_audited_and_affect_quotes()
    {
        await using var host = await Person1ApiTestHost.StartAsync();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var activePeriod = new CreatePromotionApiRequest
        {
            BillerId = host.BillerId,
            StartDate = today.AddDays(-1),
            EndDate = today.AddDays(1),
            Reason = "Approved promotional campaign"
        };
        using var customerAttempt = await host.SendAsync(
            HttpMethod.Post,
            "/api/admin/fees/promotions",
            host.CustomerId,
            "Customer",
            activePeriod);
        using var forgedAdmin = await host.SendAsync(
            HttpMethod.Post,
            "/api/admin/fees/promotions",
            host.NonAdminId,
            "Admin",
            activePeriod);
        using var invalidDates = await host.SendAsync(
            HttpMethod.Post,
            "/api/admin/fees/promotions",
            host.AdminId,
            "Admin",
            activePeriod with
            {
                StartDate = today.AddDays(1),
                EndDate = today,
                Reason = "End precedes start"
            });
        using var unknownBiller = await host.SendAsync(
            HttpMethod.Post,
            "/api/admin/fees/promotions",
            host.AdminId,
            "Admin",
            activePeriod with { BillerId = Guid.NewGuid() });
        using var created = await host.SendAsync(
            HttpMethod.Post,
            "/api/admin/fees/promotions",
            host.AdminId,
            "Admin",
            activePeriod);
        var promotion = await created.Content.ReadFromJsonAsync<PromotionApiResponse>();

        using var quoteDuringPromotion = await host.SendAsync(
            HttpMethod.Post,
            "/api/fees/quotes",
            host.CustomerId,
            "Customer",
            new FeeQuoteApiRequest { ServiceId = host.ServiceId, PaymentAmount = 100m });
        var promotedQuote = await quoteDuringPromotion.Content.ReadFromJsonAsync<FeeQuoteApiResponse>();
        using var overlap = await host.SendAsync(
            HttpMethod.Post,
            "/api/admin/fees/promotions",
            host.AdminId,
            "Admin",
            activePeriod with
            {
                StartDate = today,
                EndDate = today,
                Reason = "Overlapping period"
            });
        using var getById = await host.SendAsync(
            HttpMethod.Get,
            $"/api/admin/fees/promotions/{promotion!.PromotionId}",
            host.AdminId,
            "Admin");
        using var list = await host.SendAsync(
            HttpMethod.Get,
            $"/api/admin/fees/promotions?billerId={host.BillerId}",
            host.AdminId,
            "Admin");
        using var updated = await host.SendAsync(
            HttpMethod.Put,
            $"/api/admin/fees/promotions/{promotion.PromotionId}",
            host.AdminId,
            "Admin",
            new UpdatePromotionApiRequest
            {
                StartDate = today.AddDays(-5),
                EndDate = today.AddDays(-4),
                Reason = "Campaign ended"
            });
        using var quoteAfterPromotion = await host.SendAsync(
            HttpMethod.Post,
            "/api/fees/quotes",
            host.CustomerId,
            "Customer",
            new FeeQuoteApiRequest { ServiceId = host.ServiceId, PaymentAmount = 100m });
        var normalQuote = await quoteAfterPromotion.Content.ReadFromJsonAsync<FeeQuoteApiResponse>();
        var audits = await host.ReadDatabaseAsync(db => db.AuditLogEntries
            .Where(item => item.EntityId == promotion.PromotionId)
            .OrderBy(item => item.Action)
            .ToArrayAsync());

        Assert.Equal(HttpStatusCode.Forbidden, customerAttempt.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, forgedAdmin.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, invalidDates.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknownBiller.StatusCode);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.EndsWith(
            $"/api/admin/fees/promotions/{promotion.PromotionId}",
            created.Headers.Location!.OriginalString,
            StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, quoteDuringPromotion.StatusCode);
        Assert.Equal(0m, promotedQuote!.Fee);
        Assert.Equal(promotion.PromotionId, promotedQuote.PromotionId);
        Assert.Equal(HttpStatusCode.Conflict, overlap.StatusCode);
        Assert.Equal(HttpStatusCode.OK, getById.StatusCode);
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.Single((await list.Content.ReadFromJsonAsync<PromotionApiResponse[]>())!);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.Equal(HttpStatusCode.OK, quoteAfterPromotion.StatusCode);
        Assert.Equal(2m, normalQuote!.Fee);
        Assert.Null(normalQuote.PromotionId);
        Assert.Collection(
            audits,
            item =>
            {
                Assert.Equal("PromotionCreated", item.Action);
                Assert.Equal(host.AdminId, item.ActorUserId);
                Assert.Equal("Approved promotional campaign", item.Why);
                Assert.NotNull(item.NewValue);
            },
            item =>
            {
                Assert.Equal("PromotionUpdated", item.Action);
                Assert.Equal(host.AdminId, item.ActorUserId);
                Assert.Equal("Campaign ended", item.Why);
                Assert.NotNull(item.OldValue);
                Assert.NotNull(item.NewValue);
            });
    }

    [Fact]
    public async Task Unexpected_service_errors_return_generic_problem_details()
    {
        await using var host = await Person1ApiTestHost.StartAsync(throwFromFeeQuote: true);
        using var response = await host.SendAsync(
            HttpMethod.Post,
            "/api/fees/quotes",
            host.CustomerId,
            "Customer",
            new FeeQuoteApiRequest
            {
                ServiceId = host.ServiceId,
                PaymentAmount = 100m
            });
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType!.MediaType);
        Assert.DoesNotContain("Sensitive database implementation detail", body, StringComparison.Ordinal);
        Assert.Contains("Internal server error", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Sensitive database implementation detail", host.LoggedMessages, StringComparison.Ordinal);
    }
}
