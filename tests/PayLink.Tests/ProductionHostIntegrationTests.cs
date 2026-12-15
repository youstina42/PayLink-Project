using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using PayLink.Api.Data;
using PayLink.Api.Modules.Authentication.Application;
using PayLink.Api.Modules.BillerCatalog.Application.DTOs;
using PayLink.Api.Modules.BillerIntegration.Infrastructure.Adapters;
using PayLink.Api.Modules.FeesAndCommissions.Application.Configuration;
using PayLink.Api.Modules.FeesAndCommissions.Application.Services;
using PayLink.Api.Modules.FeesAndCommissions.Domain;
using PayLink.Api.Modules.Notifications.Application.Interfaces;
using PayLink.Api.Modules.Notifications.Infrastructure.Background;
using PayLink.Api.Modules.Payments.Infrastructure.Background;
using PayLink.Api.Modules.Payments.Infrastructure.Billers;
using PaymentBillerAdapterInterface = PayLink.Api.Modules.Payments.Application.Interfaces.IBillerAdapter;

namespace PayLink.Tests;

public sealed class ProductionHostIntegrationTests
{
    private const string TestJwtSigningKey = "ProductionHost-Test-Jwt-Signing-Key-32Bytes!";
    private const string TestElectroCoSecret = "ProductionHost-Test-ElectroCo-Secret-2026";
    private const string TestTopUpNetSecret = "ProductionHost-Test-TopUpNet-Secret-2026";

    [Fact]
    public async Task Production_host_registers_fees_and_commissions_endpoints_with_jwt_authorization()
    {
        await using var host = await ProductionTestHost.StartAsync();

        var customerId = await host.SeedUserAsync("Fee Customer", "Customer", "Password123!");
        var adminId = await host.SeedUserAsync("Fee Admin", "Admin", "AdminPass123!");
        var (billerId, serviceId, feeRuleId) = await host.SeedActiveServiceWithFixedFeeAsync(5.00m);

        // Anonymous fee quote request must be rejected with 401.
        var anonQuote = await host.Client.PostAsJsonAsync(
            "/api/fees/quotes",
            new { serviceId, paymentAmount = 100.00m });
        Assert.Equal(HttpStatusCode.Unauthorized, anonQuote.StatusCode);

        // Customer obtains a real JWT via /api/auth/token and requests a fee quote.
        var customerToken = await host.AuthenticateAsync(customerId, "Password123!");
        using var customerClient = host.CreateAuthenticatedClient(customerToken);
        var quoteResponse = await customerClient.PostAsJsonAsync(
            "/api/fees/quotes",
            new { serviceId, paymentAmount = 100.00m });
        Assert.Equal(HttpStatusCode.OK, quoteResponse.StatusCode);
        using var quoteDoc = JsonDocument.Parse(await quoteResponse.Content.ReadAsStringAsync());
        Assert.Equal(5.00m, quoteDoc.RootElement.GetProperty("fee").GetDecimal());
        Assert.Equal(feeRuleId, quoteDoc.RootElement.GetProperty("feeRuleId").GetGuid());

        // Customer cannot mutate fee rules (403 Forbidden).
        var customerUpdate = await customerClient.PutAsJsonAsync(
            $"/api/admin/fees/rules/{feeRuleId}",
            new { type = "Fixed", value = 8.00m, minimumFee = 0m, tiers = "[]", reason = "Unauthorized attempt" });
        Assert.Equal(HttpStatusCode.Forbidden, customerUpdate.StatusCode);

        // Admin can mutate fee rules via the registered production endpoint.
        var adminToken = await host.AuthenticateAsync(adminId, "AdminPass123!");
        using var adminClient = host.CreateAuthenticatedClient(adminToken);
        var adminUpdate = await adminClient.PutAsJsonAsync(
            $"/api/admin/fees/rules/{feeRuleId}",
            new { type = "Fixed", value = 7.50m, minimumFee = 0m, tiers = "[]", reason = "Approved tariff adjustment" });
        Assert.Equal(HttpStatusCode.OK, adminUpdate.StatusCode);

        var updatedQuote = await customerClient.PostAsJsonAsync(
            "/api/fees/quotes",
            new { serviceId, paymentAmount = 100.00m });
        Assert.Equal(HttpStatusCode.OK, updatedQuote.StatusCode);
        using var updatedDoc = JsonDocument.Parse(await updatedQuote.Content.ReadAsStringAsync());
        Assert.Equal(7.50m, updatedDoc.RootElement.GetProperty("fee").GetDecimal());

        Assert.NotEqual(Guid.Empty, billerId);
    }

    [Fact]
    public async Task Production_host_enforces_biller_catalog_admin_rbac_and_customer_active_filtering()
    {
        await using var host = await ProductionTestHost.StartAsync();

        var customerId = await host.SeedUserAsync("Catalog Customer", "Customer", "Password123!");
        var adminId = await host.SeedUserAsync("Catalog Admin", "Admin", "AdminPass123!");

        var createPayload = new CreateBillerRequest
        {
            Code = "ELEC-PROD",
            Name = "ElectroCo Production",
            ServiceType = "Electricity",
            Protocol = "REST",
            Status = "Inactive",
            AdapterKey = "ElectroCo",
            Services =
            [
                new CreateBillerServiceRequest
                {
                    Name = "Residential Bill",
                    MinAmount = 10m,
                    MaxAmount = 5000m
                }
            ]
        };

        // Anonymous mutation -> 401
        var anonCreate = await host.Client.PostAsJsonAsync("/api/billers", createPayload);
        Assert.Equal(HttpStatusCode.Unauthorized, anonCreate.StatusCode);

        // Customer mutation & admin listing -> 403
        var customerToken = await host.AuthenticateAsync(customerId, "Password123!");
        using var customerClient = host.CreateAuthenticatedClient(customerToken);
        var customerCreate = await customerClient.PostAsJsonAsync("/api/billers", createPayload);
        Assert.Equal(HttpStatusCode.Forbidden, customerCreate.StatusCode);
        var customerAdminList = await customerClient.GetAsync("/api/admin/billers");
        Assert.Equal(HttpStatusCode.Forbidden, customerAdminList.StatusCode);

        // Admin creates an Inactive biller and lists it via /api/admin/billers.
        var adminToken = await host.AuthenticateAsync(adminId, "AdminPass123!");
        using var adminClient = host.CreateAuthenticatedClient(adminToken);
        var adminCreate = await adminClient.PostAsJsonAsync("/api/billers", createPayload);
        Assert.Equal(HttpStatusCode.Created, adminCreate.StatusCode);
        var created = await adminCreate.Content.ReadFromJsonAsync<BillerDto>();
        Assert.NotNull(created);
        Assert.Equal("Inactive", created!.Status);
        Assert.Equal("electroco", created.AdapterKey);

        // Customer-facing GET /api/billers must NOT return disabled billers.
        var publicBillers = await host.Client.GetFromJsonAsync<BillerDto[]>("/api/billers");
        Assert.NotNull(publicBillers);
        Assert.DoesNotContain(publicBillers!, item => item.Id == created.Id);

        // Admin listing returns the disabled biller.
        var adminBillers = await adminClient.GetFromJsonAsync<BillerDto[]>("/api/admin/billers");
        Assert.NotNull(adminBillers);
        Assert.Contains(adminBillers!, item => item.Id == created.Id && item.Status == "Inactive");
    }

    [Fact]
    public async Task Production_host_applies_configured_cors_allowlist_and_blocks_untrusted_origins()
    {
        await using var devHost = await ProductionTestHost.StartAsync(environmentName: "Development");

        // Local Vite frontend origin (localhost:5173) is allowed in Development.
        using var allowedRequest = new HttpRequestMessage(HttpMethod.Get, "/health");
        allowedRequest.Headers.Add("Origin", "http://localhost:5173");
        var allowedResponse = await devHost.Client.SendAsync(allowedRequest);
        Assert.Equal(HttpStatusCode.OK, allowedResponse.StatusCode);
        Assert.True(allowedResponse.Headers.TryGetValues("Access-Control-Allow-Origin", out var allowedOrigins));
        Assert.Equal("http://localhost:5173", Assert.Single(allowedOrigins));

        // Untrusted origin receives no Access-Control-Allow-Origin header.
        using var untrustedRequest = new HttpRequestMessage(HttpMethod.Get, "/health");
        untrustedRequest.Headers.Add("Origin", "https://evil.example.com");
        var untrustedResponse = await devHost.Client.SendAsync(untrustedRequest);
        Assert.Equal(HttpStatusCode.OK, untrustedResponse.StatusCode);
        Assert.False(untrustedResponse.Headers.Contains("Access-Control-Allow-Origin"));

        // Production with empty Cors:AllowedOrigins denies localhost:5173 by default.
        await using var prodHost = await ProductionTestHost.StartAsync(environmentName: "Production");
        using var prodOriginRequest = new HttpRequestMessage(HttpMethod.Get, "/health");
        prodOriginRequest.Headers.Add("Origin", "http://localhost:5173");
        var prodOriginResponse = await prodHost.Client.SendAsync(prodOriginRequest);
        Assert.Equal(HttpStatusCode.OK, prodOriginResponse.StatusCode);
        Assert.False(prodOriginResponse.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task Production_host_returns_problem_details_without_leaking_internal_exception_details()
    {
        const string secretInternalMessage = "Sensitive database schema failure details - must not leak";

        await using var host = await ProductionTestHost.StartAsync(
            environmentName: "Production",
            configureEndpoints: app =>
            {
                app.MapGet("/test-unhandled-exception", (Func<IResult>)(() =>
                    throw new InvalidOperationException(secretInternalMessage)));
            });

        var response = await host.Client.GetAsync("/test-unhandled-exception");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain(secretInternalMessage, body, StringComparison.Ordinal);

        using var document = JsonDocument.Parse(body);
        Assert.Equal(500, document.RootElement.GetProperty("status").GetInt32());
        Assert.Equal("Internal server error", document.RootElement.GetProperty("title").GetString());
        Assert.Equal(
            "An unexpected error occurred while processing the request.",
            document.RootElement.GetProperty("detail").GetString());

        // Malformed JSON payloads must remain 400 Bad Request (never 500) without leaking internals.
        using var malformedContent = new StringContent("{ invalid json", System.Text.Encoding.UTF8, "application/json");
        var badRequestResponse = await host.Client.PostAsync("/api/auth/token", malformedContent);
        Assert.Equal(HttpStatusCode.BadRequest, badRequestResponse.StatusCode);
        var badRequestBody = await badRequestResponse.Content.ReadAsStringAsync();
        Assert.DoesNotContain("JsonException", badRequestBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Production_host_binds_and_validates_fee_and_provisioning_options()
    {
        await using var host = await ProductionTestHost.StartAsync(
            configurationOverrides: new Dictionary<string, string?>
            {
                ["FeesAndCommissions:AgentCommissionRatePercent"] = "25",
                ["FeesAndCommissions:InitialFeeRules:ElectricityFixedFee"] = "3.75"
            });

        using var scope = host.Services.CreateScope();
        var feeOptions = scope.ServiceProvider.GetRequiredService<IOptions<FeesAndCommissionsOptions>>().Value;
        Assert.Equal(25m, feeOptions.AgentCommissionRatePercent);

        var provisioningOptions = scope.ServiceProvider.GetRequiredService<IOptions<InitialFeeRuleProvisioningOptions>>().Value;
        Assert.Equal(3.75m, provisioningOptions.ElectricityFixedFee);

        var provisioner = scope.ServiceProvider.GetRequiredService<InitialFeeRuleProvisioner>();
        Assert.NotNull(provisioner);
    }

    [Fact]
    public async Task Production_host_rejects_invalid_agent_commission_rate_on_startup()
    {
        await Assert.ThrowsAsync<OptionsValidationException>(async () =>
        {
            await using var host = await ProductionTestHost.StartAsync(
                configurationOverrides: new Dictionary<string, string?>
                {
                    ["FeesAndCommissions:AgentCommissionRatePercent"] = "150"
                });
        });
    }

    [Fact]
    public async Task Production_host_registers_real_biller_adapter_by_default_and_restricts_simulated_adapter()
    {
        // Default in Development: real PaymentBillerAdapter.
        await using (var devDefault = await ProductionTestHost.StartAsync(environmentName: "Development"))
        {
            using var scope = devDefault.Services.CreateScope();
            var adapters = scope.ServiceProvider.GetServices<PaymentBillerAdapterInterface>().ToArray();
            var adapter = Assert.Single(adapters);
            Assert.IsType<PaymentBillerAdapter>(adapter);
        }

        // Explicit opt-in in Development: SimulatedBillerAdapter allowed.
        await using (var devSimulated = await ProductionTestHost.StartAsync(
            environmentName: "Development",
            configurationOverrides: new Dictionary<string, string?>
            {
                ["Payments:UseSimulatedBillerAdapter"] = "true"
            }))
        {
            using var scope = devSimulated.Services.CreateScope();
            var adapters = scope.ServiceProvider.GetServices<PaymentBillerAdapterInterface>().ToArray();
            var adapter = Assert.Single(adapters);
            Assert.IsType<SimulatedBillerAdapter>(adapter);
        }

        // Production ALWAYS uses real PaymentBillerAdapter even if flag is set.
        await using (var prodForced = await ProductionTestHost.StartAsync(
            environmentName: "Production",
            configurationOverrides: new Dictionary<string, string?>
            {
                ["Payments:UseSimulatedBillerAdapter"] = "true"
            }))
        {
            using var scope = prodForced.Services.CreateScope();
            var adapters = scope.ServiceProvider.GetServices<PaymentBillerAdapterInterface>().ToArray();
            var adapter = Assert.Single(adapters);
            Assert.IsType<PaymentBillerAdapter>(adapter);
        }
    }

    [Fact]
    public async Task Production_host_exposes_openapi_in_development_and_hides_it_in_production()
    {
        await using (var devHost = await ProductionTestHost.StartAsync(environmentName: "Development"))
        {
            var devOpenApi = await devHost.Client.GetAsync("/openapi/v1.json");
            Assert.Equal(HttpStatusCode.OK, devOpenApi.StatusCode);
            var content = await devOpenApi.Content.ReadAsStringAsync();
            Assert.Contains("/api/fees/quotes", content, StringComparison.Ordinal);
            Assert.Contains("/api/admin/billers", content, StringComparison.Ordinal);
        }

        await using (var prodHost = await ProductionTestHost.StartAsync(environmentName: "Production"))
        {
            var prodOpenApi = await prodHost.Client.GetAsync("/openapi/v1.json");
            Assert.Equal(HttpStatusCode.NotFound, prodOpenApi.StatusCode);
        }
    }

    private sealed class ProductionTestHost : IAsyncDisposable
    {
        private readonly WebApplication _app;

        private ProductionTestHost(WebApplication app, HttpClient client)
        {
            _app = app;
            Client = client;
        }

        public HttpClient Client { get; }

        public IServiceProvider Services => _app.Services;

        public static async Task<ProductionTestHost> StartAsync(
            string environmentName = "Development",
            Dictionary<string, string?>? configurationOverrides = null,
            Action<WebApplication>? configureEndpoints = null)
        {
            var databaseName = $"ProductionHost-{Guid.NewGuid():N}";
            var baseConfig = new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] =
                    "Server=(localdb)\\mssqllocaldb;Database=PayLinkTestPlaceholder;Trusted_Connection=True;",
                ["Authentication:Jwt:Issuer"] = "PayLink.Tests",
                ["Authentication:Jwt:Audience"] = "PayLink.Tests",
                ["Authentication:Jwt:SigningKey"] = TestJwtSigningKey,
                ["Authentication:Jwt:AccessTokenMinutes"] = "60",
                ["BillerIntegration:ElectroCo:SigningSecret"] = TestElectroCoSecret,
                ["BillerIntegration:TopUpNet:CallbackSecret"] = TestTopUpNetSecret,
                ["BillerIntegration:TopUpNet:CallbackUrl"] = "http://localhost:8080/api/biller-callbacks/topupnet"
            };

            if (configurationOverrides is not null)
            {
                foreach (var pair in configurationOverrides)
                {
                    baseConfig[pair.Key] = pair.Value;
                }
            }

            var app = Program.BuildApplication(
                ["--environment", environmentName, "--contentRoot", AppContext.BaseDirectory],
                configureBuilder: builder =>
                {
                    builder.WebHost.UseTestServer();
                    builder.Configuration.AddInMemoryCollection(baseConfig);
                },
                configureServices: services =>
                {
                    // Swap SQL Server DbContext for isolated EF InMemory database so the real Program.cs
                    // DI graph, middleware, CORS, auth, and endpoints execute without external infrastructure.
                    services.RemoveAll<DbContextOptions<PayLinkDbContext>>();
                    services.RemoveAll<IDbContextOptionsConfiguration<PayLinkDbContext>>();
                    services.RemoveAll<PayLinkDbContext>();
                    services.AddDbContext<PayLinkDbContext>(options =>
                        options.UseInMemoryDatabase(databaseName));

                    // Replace RabbitMQ queue and remove only background polling workers while keeping
                    // ValidateOptionsHostedService intact so ValidateOnStart() is genuinely tested.
                    services.RemoveAll<INotificationQueue>();
                    services.AddSingleton<INotificationQueue, NoOpNotificationQueue>();
                    for (var i = services.Count - 1; i >= 0; i--)
                    {
                        var implementationType = services[i].ImplementationType;
                        if (implementationType == typeof(NotificationWorker) ||
                            implementationType == typeof(PaymentRetryWorker))
                        {
                            services.RemoveAt(i);
                        }
                    }
                },
                configureEndpoints: configureEndpoints);

            try
            {
                await app.StartAsync();
                return new ProductionTestHost(app, app.GetTestClient());
            }
            catch
            {
                await app.DisposeAsync();
                throw;
            }
        }

        public HttpClient CreateAuthenticatedClient(string token)
        {
            var client = _app.GetTestClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return client;
        }

        public async Task<Guid> SeedUserAsync(string name, string role, string password)
        {
            using var scope = _app.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<PayLinkDbContext>();
            var hasher = new PasswordHasher<User>();
            var user = new User
            {
                Id = Guid.NewGuid(),
                Name = name,
                Role = role,
                CreatedAt = DateTime.UtcNow
            };
            user.PasswordHash = hasher.HashPassword(user, password);
            db.Users.Add(user);
            await db.SaveChangesAsync();
            return user.Id;
        }

        public async Task<(Guid BillerId, Guid ServiceId, Guid FeeRuleId)> SeedActiveServiceWithFixedFeeAsync(
            decimal fixedFeeAmount)
        {
            using var scope = _app.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<PayLinkDbContext>();
            var billerId = Guid.NewGuid();
            var serviceId = Guid.NewGuid();
            var feeRuleId = Guid.NewGuid();

            db.Billers.Add(new Biller
            {
                Id = billerId,
                Code = $"FEE-{billerId:N}"[..16].ToUpperInvariant(),
                Name = $"Fee Test Biller {billerId:N}",
                ServiceType = "Utility",
                Protocol = "REST",
                Status = "Active",
                AdapterKey = "electroco"
            });

            db.BillerServices.Add(new BillerService
            {
                Id = serviceId,
                BillerId = billerId,
                Name = "Standard Utility Payment",
                MinAmount = 1m,
                MaxAmount = 10000m,
                Status = "Active"
            });

            db.FeeRules.Add(new FeeRule
            {
                Id = feeRuleId,
                ServiceId = serviceId,
                Type = nameof(FeeRuleType.Fixed),
                Value = fixedFeeAmount,
                MinFee = 0m,
                Tiers = "[]"
            });

            await db.SaveChangesAsync();
            return (billerId, serviceId, feeRuleId);
        }

        public async Task<string> AuthenticateAsync(Guid userId, string password)
        {
            var response = await Client.PostAsJsonAsync(
                "/api/auth/token",
                new { userId, password });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            var payload = await response.Content.ReadFromJsonAsync<AccessTokenResponse>();
            Assert.NotNull(payload);
            return payload!.AccessToken;
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }

    private sealed class NoOpNotificationQueue : INotificationQueue
    {
        public Task PublishAsync(Guid notificationId, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task ConsumeAsync(Func<Guid, Task> handler, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }
}
