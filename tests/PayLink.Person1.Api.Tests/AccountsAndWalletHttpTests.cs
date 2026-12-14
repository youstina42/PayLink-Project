using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using PayLink.Api.Data;
using PayLink.Api.Modules.AccountsAndWallet.Presentation;

namespace PayLink.Person1.Api.Tests;

public sealed class AccountsAndWalletHttpTests
{
    [Fact]
    public async Task Registration_is_anonymous_idempotency_conflicts_are_http_conflicts()
    {
        await using var host = await Person1ApiTestHost.StartAsync();
        var body = new RegisterCustomerApiRequest
        {
            Name = "HTTP registered customer",
            Password = "safe-test-password",
            Currency = "EGP",
            RegistrationOperationId = Guid.NewGuid(),
            MobileNumber = "+201000000001"
        };

        using var created = await host.SendAsync(
            HttpMethod.Post,
            "/api/accounts/customers",
            body: body);
        Assert.DoesNotContain(body.Password, await created.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.DoesNotContain(body.Password, host.LoggedMessages, StringComparison.Ordinal);
        var response = await created.Content.ReadFromJsonAsync<CustomerRegistrationApiResponse>();
        using var duplicate = await host.SendAsync(
            HttpMethod.Post,
            "/api/accounts/customers",
            body: body);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.NotNull(created.Headers.Location);
        Assert.Equal("Basic", response!.VerificationLevel);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        var persistedMobile = await host.ReadDatabaseAsync(db => db.Customers
            .Where(item => item.UserId == response.CustomerId)
            .Select(item => item.MobileNumber)
            .SingleAsync());
        Assert.Equal("+201000000001", persistedMobile);
    }

    [Fact]
    public async Task Required_request_fields_reject_whitespace_and_return_validation_details()
    {
        await using var host = await Person1ApiTestHost.StartAsync();
        using var missingBody = await host.Client.PostAsync("/api/accounts/customers", content: null);
        using var nullBody = await host.Client.PostAsync(
            "/api/accounts/customers",
            new StringContent("null", Encoding.UTF8, "application/json"));
        using var response = await host.SendAsync(
            HttpMethod.Post,
            "/api/accounts/customers",
            body: new RegisterCustomerApiRequest
            {
                Name = "  \t ",
                Password = "safe-test-password",
                Currency = "EGP",
                RegistrationOperationId = Guid.NewGuid(),
                MobileNumber = "+201000000001"
            });
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, missingBody.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, nullBody.StatusCode);
        Assert.Equal("application/problem+json", missingBody.Content.Headers.ContentType!.MediaType);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType!.MediaType);
        Assert.Contains("\"Name\"", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Registration_without_a_mobile_number_is_rejected()
    {
        await using var host = await Person1ApiTestHost.StartAsync();
        using var response = await host.SendAsync(
            HttpMethod.Post,
            "/api/accounts/customers",
            body: new
            {
                Name = "HTTP customer without mobile",
                Password = "safe-test-password",
                Currency = "EGP",
                RegistrationOperationId = Guid.NewGuid()
            });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Customer_can_update_their_mobile_number_but_not_another_customers()
    {
        await using var host = await Person1ApiTestHost.StartAsync();
        using var update = await host.SendAsync(
            HttpMethod.Put,
            $"/api/accounts/customers/{host.CustomerId}/mobile-number",
            host.CustomerId,
            "Customer",
            new UpdateCustomerMobileNumberApiRequest { MobileNumber = "+201234567890" });

        var persistedMobile = await host.ReadDatabaseAsync(db => db.Customers
            .Where(item => item.UserId == host.CustomerId)
            .Select(item => item.MobileNumber)
            .SingleAsync());
        using var crossCustomer = await host.SendAsync(
            HttpMethod.Put,
            $"/api/accounts/customers/{host.CustomerId}/mobile-number",
            host.OtherCustomerId,
            "Customer",
            new UpdateCustomerMobileNumberApiRequest { MobileNumber = "+201098765432" });

        Assert.Equal(HttpStatusCode.NoContent, update.StatusCode);
        Assert.Equal("+201234567890", persistedMobile);
        Assert.Equal(HttpStatusCode.Forbidden, crossCustomer.StatusCode);
    }

    [Fact]
    public async Task Protected_requests_reject_anonymous_and_malformed_actor_claims()
    {
        await using var host = await Person1ApiTestHost.StartAsync();
        using var anonymous = await host.SendAsync(
            HttpMethod.Get,
            $"/api/accounts/customers/{host.CustomerId}/wallet");
        using var malformedActor = await host.SendAsync(
            HttpMethod.Get,
            $"/api/accounts/customers/{host.CustomerId}/wallet",
            userId: "not-a-guid",
            role: "Customer");
        using var inconsistentClaims = host.CreateRequest(
            HttpMethod.Get,
            $"/api/accounts/customers/{host.CustomerId}",
            host.CustomerId.ToString(),
            "Customer");
        inconsistentClaims.Headers.Add(
            Person1TestAuthenticationHandler.SubjectHeader,
            host.OtherCustomerId.ToString());
        using var inconsistentActorContext = await host.Client.SendAsync(inconsistentClaims);
        using var anonymousDocument = JsonDocument.Parse(await anonymous.Content.ReadAsStringAsync());
        using var malformedDocument = JsonDocument.Parse(await malformedActor.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, malformedActor.StatusCode);
        Assert.Equal(401, anonymousDocument.RootElement.GetProperty("status").GetInt32());
        Assert.Equal(401, malformedDocument.RootElement.GetProperty("status").GetInt32());
        Assert.Equal(HttpStatusCode.Unauthorized, inconsistentActorContext.StatusCode);
        Assert.Equal("application/problem+json", anonymous.Content.Headers.ContentType!.MediaType);
    }

    [Fact]
    public async Task Customer_reads_return_information_balance_and_history_but_reject_other_owners()
    {
        await using var host = await Person1ApiTestHost.StartAsync();
        using var information = await host.SendAsync(
            HttpMethod.Get,
            $"/api/accounts/customers/{host.CustomerId}",
            host.CustomerId,
            "Customer");
        using var crossCustomer = await host.SendAsync(
            HttpMethod.Get,
            $"/api/accounts/customers/{host.CustomerId}/wallet",
            host.OtherCustomerId,
            "Customer");
        using var balanceResponse = await host.SendAsync(
            HttpMethod.Get,
            $"/api/accounts/customers/{host.CustomerId}/wallet",
            host.CustomerId,
            "Customer");
        using var historyResponse = await host.SendAsync(
            HttpMethod.Get,
            $"/api/accounts/customers/{host.CustomerId}/wallet/transactions",
            host.CustomerId,
            "Customer");
        var customer = await information.Content.ReadFromJsonAsync<CustomerInformationApiResponse>();
        var balance = await balanceResponse.Content.ReadFromJsonAsync<WalletBalanceApiResponse>();
        var history = await historyResponse.Content.ReadFromJsonAsync<WalletTransactionApiResponse[]>();

        Assert.Equal(HttpStatusCode.OK, information.StatusCode);
        Assert.Equal(host.CustomerId, customer!.CustomerId);
        Assert.Equal(HttpStatusCode.Forbidden, crossCustomer.StatusCode);
        Assert.Equal(
            "application/problem+json",
            crossCustomer.Content.Headers.ContentType!.MediaType);
        Assert.Equal(HttpStatusCode.OK, balanceResponse.StatusCode);
        Assert.Equal(100m, balance!.AvailableBalance);
        Assert.Equal(0m, balance.HeldBalance);
        Assert.Equal(HttpStatusCode.OK, historyResponse.StatusCode);
        Assert.Contains(history!, item => item.Type == "Credit" && item.Amount == 100m);
    }

    [Fact]
    public async Task Unexpected_invalid_operation_is_not_misreported_as_a_business_conflict()
    {
        await using var host = await Person1ApiTestHost.StartAsync();
        await host.ReadDatabaseAsync(async db =>
        {
            var account = await db.Accounts.SingleAsync(item => item.CustomerId == host.CustomerId);
            db.Accounts.Remove(account);
            await db.SaveChangesAsync();
            return true;
        });

        using var response = await host.SendAsync(
            HttpMethod.Get,
            $"/api/accounts/customers/{host.CustomerId}",
            host.CustomerId,
            "Customer");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Contains("Internal server error", body, StringComparison.Ordinal);
        Assert.DoesNotContain("customer account data is incomplete", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("customer account data is incomplete", host.LoggedMessages, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Privileged_account_operations_use_claim_identity_and_persisted_role()
    {
        await using var host = await Person1ApiTestHost.StartAsync();
        using var customerRolePolicy = await host.SendAsync(
            HttpMethod.Post,
            $"/api/accounts/customers/{host.CustomerId}/block",
            host.CustomerId,
            "Customer",
            new BlockAccountApiRequest { Reason = "Customer cannot block accounts" });
        using var forgedAdminClaim = await host.SendAsync(
            HttpMethod.Post,
            $"/api/accounts/customers/{host.CustomerId}/block",
            host.NonAdminId,
            "Admin",
            new
            {
                reason = "The persisted user is not an administrator",
                actorUserId = host.AdminId
            });
        using var upgraded = await host.SendAsync(
            HttpMethod.Put,
            $"/api/accounts/customers/{host.CustomerId}/verification",
            host.SupportId,
            "Support",
            new { reason = "Identity review complete", actorUserId = host.NonAdminId });
        var response = await upgraded.Content.ReadFromJsonAsync<CustomerInformationApiResponse>();

        Assert.Equal(HttpStatusCode.Forbidden, customerRolePolicy.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, forgedAdminClaim.StatusCode);
        Assert.Equal(
            "application/problem+json",
            customerRolePolicy.Content.Headers.ContentType!.MediaType);
        Assert.Equal(HttpStatusCode.OK, upgraded.StatusCode);
        Assert.Equal("Verified", response!.VerificationLevel);
    }

    [Fact]
    public async Task Block_unblock_and_refund_request_approval_work_over_http()
    {
        await using var host = await Person1ApiTestHost.StartAsync();
        using var blocked = await host.SendAsync(
            HttpMethod.Post,
            $"/api/accounts/customers/{host.CustomerId}/block",
            host.SupportId,
            "Support",
            new BlockAccountApiRequest { Reason = "Support review" });
        using var duplicateBlock = await host.SendAsync(
            HttpMethod.Post,
            $"/api/accounts/customers/{host.CustomerId}/block",
            host.SupportId,
            "Support",
            new BlockAccountApiRequest { Reason = "Duplicate block attempt" });
        using var unblocked = await host.SendAsync(
            HttpMethod.Post,
            $"/api/accounts/customers/{host.CustomerId}/unblock",
            host.SupportId,
            "Support",
            new ReasonApiRequest { Reason = "Review completed" });
        using var refundRequest = await host.SendAsync(
            HttpMethod.Post,
            $"/api/accounts/customers/{host.CustomerId}/refund-requests",
            host.CustomerId,
            "Customer",
            new RefundRequestApiRequest
            {
                PaymentId = host.CompletedPaymentId,
                Reason = "Request refund for completed payment"
            });
        var refund = await refundRequest.Content.ReadFromJsonAsync<RefundApiResponse>();
        using var customerApproval = await host.SendAsync(
            HttpMethod.Post,
            $"/api/accounts/admin/refund-requests/{refund!.RefundRequestId}/approval",
            host.CustomerId,
            "Customer",
            new ApproveRefundApiRequest { Reason = "Not an approver" });
        using var approved = await host.SendAsync(
            HttpMethod.Post,
            $"/api/accounts/admin/refund-requests/{refund.RefundRequestId}/approval",
            host.AdminId,
            "Admin",
            new ApproveRefundApiRequest { Reason = "Approved after review" });
        var approval = await approved.Content.ReadFromJsonAsync<RefundApiResponse>();

        Assert.Equal(HttpStatusCode.OK, blocked.StatusCode);
        Assert.True((await blocked.Content.ReadFromJsonAsync<AccountStatusApiResponse>())!.IsBlocked);
        Assert.Equal(HttpStatusCode.Conflict, duplicateBlock.StatusCode);
        Assert.Equal("application/problem+json", duplicateBlock.Content.Headers.ContentType!.MediaType);
        Assert.Equal(HttpStatusCode.OK, unblocked.StatusCode);
        Assert.False((await unblocked.Content.ReadFromJsonAsync<AccountStatusApiResponse>())!.IsBlocked);
        Assert.Equal(HttpStatusCode.Accepted, refundRequest.StatusCode);
        Assert.Null(refundRequest.Headers.Location);
        Assert.Equal("Pending", refund!.Status);
        Assert.Equal(HttpStatusCode.Forbidden, customerApproval.StatusCode);
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        Assert.Equal("Approved", approval!.Status);
        Assert.Equal(host.AdminId, approval.ApprovedBy);
    }

    [Fact]
    public async Task Simulated_card_top_up_checks_owner_amount_and_duplicate_operation()
    {
        await using var host = await Person1ApiTestHost.StartAsync();
        var path = $"/api/accounts/customers/{host.CustomerId}/simulated-card-top-ups";
        var operationId = Guid.NewGuid();
        var body = new SimulatedCardTopUpApiRequest
        {
            Amount = 25m,
            Currency = "EGP",
            Reason = "Development simulation",
            OperationId = operationId
        };
        using var invalidAmount = await host.SendAsync(
            HttpMethod.Post,
            path,
            host.CustomerId,
            "Customer",
            body with { Amount = 0m, OperationId = Guid.NewGuid() });
        using var crossCustomer = await host.SendAsync(
            HttpMethod.Post,
            $"/api/accounts/customers/{host.OtherCustomerId}/simulated-card-top-ups",
            host.CustomerId,
            "Customer",
            body);
        using var first = await host.SendAsync(HttpMethod.Post, path, host.CustomerId, "Customer", body);
        using var duplicate = await host.SendAsync(HttpMethod.Post, path, host.CustomerId, "Customer", body);
        var firstResult = await first.Content.ReadFromJsonAsync<SimulatedCardTopUpApiResponse>();
        var duplicateResult = await duplicate.Content.ReadFromJsonAsync<SimulatedCardTopUpApiResponse>();

        Assert.Equal(HttpStatusCode.BadRequest, invalidAmount.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, crossCustomer.StatusCode);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.True(firstResult!.IsSimulated);
        Assert.Contains("no real card charge", firstResult.Notice, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(HttpStatusCode.OK, duplicate.StatusCode);
        Assert.Equal(firstResult.Transaction.Id, duplicateResult!.Transaction.Id);
    }

    [Fact]
    public async Task Agent_cash_top_up_uses_authenticated_agent_and_requires_persisted_agent_record()
    {
        await using var host = await Person1ApiTestHost.StartAsync();
        var path = $"/api/accounts/customers/{host.CustomerId}/agent-cash-top-ups";
        var operationId = Guid.NewGuid();
        var body = new
        {
            amount = 12m,
            currency = "EGP",
            reason = "Cash received at agent location",
            operationId,
            agentId = host.NonAdminId,
            actorUserId = host.NonAdminId
        };
        using var customerAttempt = await host.SendAsync(
            HttpMethod.Post,
            path,
            host.CustomerId,
            "Customer",
            body);
        using var unregisteredAgent = await host.SendAsync(
            HttpMethod.Post,
            path,
            host.AgentWithoutProfileId,
            "Agent",
            body);
        using var agentTopUp = await host.SendAsync(
            HttpMethod.Post,
            path,
            host.AgentId,
            "Agent",
            body);
        var transaction = await agentTopUp.Content.ReadFromJsonAsync<WalletTransactionApiResponse>();
        var topUp = await host.ReadDatabaseAsync(db => db.TopUps.SingleAsync(item => item.Id == operationId));

        Assert.Equal(HttpStatusCode.Forbidden, customerAttempt.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unregisteredAgent.StatusCode);
        Assert.Equal(HttpStatusCode.OK, agentTopUp.StatusCode);
        Assert.Equal("Credit", transaction!.Type);
        Assert.Equal(host.AgentId, topUp.AgentId);
    }

    [Fact]
    public async Task Malformed_json_body_returns_bad_request()
    {
        await using var host = await Person1ApiTestHost.StartAsync();
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/accounts/customers/{host.CustomerId}/simulated-card-top-ups")
        {
            Content = new StringContent("{malformed", Encoding.UTF8, "application/json")
        };
        request.Headers.Add(Person1TestAuthenticationHandler.UserHeader, host.CustomerId.ToString());
        request.Headers.Add(Person1TestAuthenticationHandler.RoleHeader, "Customer");

        using var response = await host.Client.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType!.MediaType);
        using var document = JsonDocument.Parse(body);
        Assert.Equal(400, document.RootElement.GetProperty("status").GetInt32());
    }

    [Fact]
    public async Task Simulated_card_top_up_route_is_absent_in_production()
    {
        await using var host = await Person1ApiTestHost.StartAsync(Environments.Production);
        using var response = await host.SendAsync(
            HttpMethod.Post,
            $"/api/accounts/customers/{host.CustomerId}/simulated-card-top-ups",
            host.CustomerId,
            "Customer",
            new SimulatedCardTopUpApiRequest
            {
                Amount = 10m,
                Currency = "EGP",
                Reason = "Must not be mapped in Production",
                OperationId = Guid.NewGuid()
            });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Payment_limits_are_admin_only_persisted_and_audited()
    {
        await using var host = await Person1ApiTestHost.StartAsync();
        using var anonymousRead = await host.SendAsync(
            HttpMethod.Get,
            "/api/accounts/admin/payment-limits");
        using var customerRead = await host.SendAsync(
            HttpMethod.Get,
            "/api/accounts/admin/payment-limits",
            host.CustomerId,
            "Customer");
        using var forgedAdmin = await host.SendAsync(
            HttpMethod.Put,
            "/api/accounts/admin/payment-limits/Basic",
            host.NonAdminId,
            "Admin",
            new UpdatePaymentLimitRuleApiRequest
            {
                MinPayment = 5m,
                MaxPayment = 500m,
                DailyLimit = 1000m,
                Reason = "The persisted user is not an administrator"
            });
        using var read = await host.SendAsync(
            HttpMethod.Get,
            "/api/accounts/admin/payment-limits",
            host.AdminId,
            "Admin");
        var initialRules = await read.Content.ReadFromJsonAsync<PaymentLimitRuleApiResponse[]>();

        using var updated = await host.SendAsync(
            HttpMethod.Put,
            "/api/accounts/admin/payment-limits/Basic",
            host.AdminId,
            "Admin",
            new UpdatePaymentLimitRuleApiRequest
            {
                MinPayment = 10m,
                MaxPayment = 250m,
                DailyLimit = 800m,
                Reason = "Approved limit revision"
            });
        var updatedRule = await updated.Content.ReadFromJsonAsync<PaymentLimitRuleApiResponse>();
        var persisted = await host.ReadDatabaseAsync(async db =>
        {
            var rule = await db.LimitRules.SingleAsync(item => item.Id == updatedRule!.Id);
            var audit = await db.AuditLogEntries.SingleAsync(item => item.EntityId == rule.Id);
            return (rule, audit);
        });

        using var invalidPrecision = await host.SendAsync(
            HttpMethod.Put,
            "/api/accounts/admin/payment-limits/Basic",
            host.AdminId,
            "Admin",
            new UpdatePaymentLimitRuleApiRequest
            {
                MinPayment = 10.001m,
                MaxPayment = 250m,
                DailyLimit = 800m,
                Reason = "Invalid precision"
            });
        using var reversedBounds = await host.SendAsync(
            HttpMethod.Put,
            "/api/accounts/admin/payment-limits/Verified",
            host.AdminId,
            "Admin",
            new UpdatePaymentLimitRuleApiRequest
            {
                MinPayment = 250m,
                MaxPayment = 200m,
                DailyLimit = 800m,
                Reason = "Minimum exceeds maximum"
            });

        Assert.Equal(HttpStatusCode.Unauthorized, anonymousRead.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, customerRead.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, forgedAdmin.StatusCode);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal(2, initialRules!.Length);
        Assert.Contains(initialRules, item => item.VerificationLevel == "Basic" &&
                                               item.DailyLimit == 5000m);
        Assert.Contains(initialRules, item => item.VerificationLevel == "Verified" &&
                                               item.DailyLimit == 30000m);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.Equal(250m, updatedRule!.MaxPayment);
        Assert.Equal(10m, persisted.rule.MinPayment);
        Assert.Equal(250m, persisted.rule.MaxPayment);
        Assert.Equal(800m, persisted.rule.DailyLimit);
        Assert.Equal(host.AdminId, persisted.audit.ActorUserId);
        Assert.Equal("PaymentLimitRuleUpdated", persisted.audit.Action);
        Assert.Equal("Approved limit revision", persisted.audit.Why);
        Assert.NotNull(persisted.audit.OldValue);
        Assert.NotNull(persisted.audit.NewValue);
        Assert.Equal(HttpStatusCode.BadRequest, invalidPrecision.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, reversedBounds.StatusCode);
    }

    [Fact]
    public async Task Public_routes_do_not_expose_internal_financial_operations()
    {
        await using var host = await Person1ApiTestHost.StartAsync();
        var internalPaths = new[]
        {
            "/api/accounts/wallet/credits",
            "/api/accounts/wallet/holds",
            "/api/accounts/wallet/releases",
            "/api/accounts/wallet/captures",
            "/api/accounts/payment-outcomes",
            "/api/fees/commissions"
        };

        foreach (var path in internalPaths)
        {
            using var response = await host.SendAsync(
                HttpMethod.Post,
                path,
                host.AdminId,
                "Admin",
                new { amount = 1m });
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
    }
}
