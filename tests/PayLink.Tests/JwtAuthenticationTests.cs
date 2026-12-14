using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PayLink.Api.Data;
using PayLink.Api.Modules.Authentication.Application;
using PayLink.Api.Modules.Authentication.Infrastructure;
using PayLink.Api.Modules.Authentication.Presentation;
using PayLink.Api.Modules.Reconciliation.Application.Interfaces;
using PayLink.Api.Modules.Reconciliation.Application.Services;
using PayLink.Api.Modules.Reconciliation.Presentation;

namespace PayLink.Tests;

public sealed class JwtAuthenticationTests
{
    private const string Password = "correct-horse-battery-staple";
    private const string TestSigningKey =
        "test-jwt-signing-key-with-at-least-32-bytes";

    [Fact]
    public async Task Login_issues_token_and_reconciliation_requires_support_role()
    {
        var supportId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var databaseName = Guid.NewGuid().ToString();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddDbContext<PayLinkDbContext>(options =>
            options.UseInMemoryDatabase(databaseName));
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddPayLinkJwtAuthentication(new JwtTokenOptions
        {
            SigningKey = TestSigningKey
        });
        builder.Services.AddScoped<JwtTokenService>();
        builder.Services.AddScoped<IReconciliationService, ReconciliationService>();

        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapAuthenticationEndpoints();
        app.MapReconciliationEndpoints();
        await app.StartAsync();

        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PayLinkDbContext>();
            var hasher = new PasswordHasher<User>();
            var support = new User
            {
                Id = supportId,
                Name = "Support",
                Role = "Support",
                CreatedAt = DateTime.UtcNow
            };
            support.PasswordHash = hasher.HashPassword(support, Password);
            var customer = new User
            {
                Id = customerId,
                Name = "Customer",
                Role = "Customer",
                CreatedAt = DateTime.UtcNow
            };
            customer.PasswordHash = hasher.HashPassword(customer, Password);
            db.Users.AddRange(support, customer);
            await db.SaveChangesAsync();
        }

        using var client = app.GetTestClient();
        using var anonymousResponse = await client.GetAsync(
            "/api/reconciliation/differences/open");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousResponse.StatusCode);

        using var invalidLogin = await client.PostAsJsonAsync(
            "/api/auth/token",
            new CreateAccessTokenRequest(supportId, "wrong-password"));
        Assert.Equal(HttpStatusCode.Unauthorized, invalidLogin.StatusCode);

        var supportToken = await GetTokenAsync(client, supportId);
        using var supportRequest = new HttpRequestMessage(
            HttpMethod.Get, "/api/reconciliation/differences/open");
        supportRequest.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", supportToken);
        using var supportResponse = await client.SendAsync(supportRequest);
        Assert.Equal(HttpStatusCode.OK, supportResponse.StatusCode);

        var customerToken = await GetTokenAsync(client, customerId);
        using var customerRequest = new HttpRequestMessage(
            HttpMethod.Get, "/api/reconciliation/differences/open");
        customerRequest.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", customerToken);
        using var customerResponse = await client.SendAsync(customerRequest);
        Assert.Equal(HttpStatusCode.Forbidden, customerResponse.StatusCode);
    }

    private static async Task<string> GetTokenAsync(
        HttpClient client,
        Guid userId)
    {
        using var response = await client.PostAsJsonAsync(
            "/api/auth/token",
            new CreateAccessTokenRequest(userId, Password));
        response.EnsureSuccessStatusCode();

        var token = await response.Content.ReadFromJsonAsync<AccessTokenResponse>();
        Assert.NotNull(token);
        Assert.Equal("Bearer", token.TokenType);
        return token.AccessToken;
    }
}
