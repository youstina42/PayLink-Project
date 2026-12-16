using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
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
    private const string AlternateSigningKey =
        "different-jwt-signing-key-with-at-least-32-bytes";

    [Fact]
    public async Task Login_issues_token_and_reconciliation_requires_support_role()
    {
        var supportId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        await using var app = await CreateAppAsync();

        await SeedUsersAsync(app.Services, hasher =>
        [
            CreateHashedUser(hasher, supportId, "Support", "Support", Password),
            CreateHashedUser(hasher, customerId, "Customer", "Customer", Password)
        ]);

        using var client = app.GetTestClient();
        using var anonymousResponse = await client.GetAsync(
            "/api/reconciliation/differences/open");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousResponse.StatusCode);

        using var invalidLogin = await client.PostAsJsonAsync(
            "/api/auth/token",
            new CreateAccessTokenRequest(supportId, "wrong-password"));
        Assert.Equal(HttpStatusCode.Unauthorized, invalidLogin.StatusCode);

        var supportToken = await GetTokenAsync(client, supportId);
        using var supportResponse = await SendAuthorizedGetAsync(
            client, "/api/reconciliation/differences/open", supportToken);
        Assert.Equal(HttpStatusCode.OK, supportResponse.StatusCode);

        var customerToken = await GetTokenAsync(client, customerId);
        using var customerResponse = await SendAuthorizedGetAsync(
            client, "/api/reconciliation/differences/open", customerToken);
        Assert.Equal(HttpStatusCode.Forbidden, customerResponse.StatusCode);
    }

    [Fact]
    public async Task System_service_accounts_cannot_obtain_login_tokens_even_with_valid_password_hash()
    {
        var systemUserId = Guid.NewGuid();
        await using var app = await CreateAppAsync();

        await SeedUsersAsync(app.Services, hasher =>
        [
            CreateHashedUser(hasher, systemUserId, "PayLink Payment Processor", "System", Password)
        ]);

        using var client = app.GetTestClient();
        using var response = await client.PostAsJsonAsync(
            "/api/auth/token",
            new CreateAccessTokenRequest(systemUserId, Password));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-valid-base64!!!")]
    [InlineData("plain-text-password")]
    public async Task Empty_or_malformed_password_hashes_return_unauthorized_instead_of_server_error(
        string storedHash)
    {
        var userId = Guid.NewGuid();
        await using var app = await CreateAppAsync();

        await SeedUsersAsync(app.Services, _ =>
        [
            new User
            {
                Id = userId,
                Name = "Legacy User",
                Role = "Customer",
                PasswordHash = storedHash,
                CreatedAt = DateTime.UtcNow
            }
        ]);

        using var client = app.GetTestClient();
        using var response = await client.PostAsJsonAsync(
            "/api/auth/token",
            new CreateAccessTokenRequest(userId, Password));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Unknown_user_and_missing_credentials_are_rejected()
    {
        await using var app = await CreateAppAsync();
        using var client = app.GetTestClient();

        using var unknownUserResponse = await client.PostAsJsonAsync(
            "/api/auth/token",
            new CreateAccessTokenRequest(Guid.NewGuid(), Password));
        Assert.Equal(HttpStatusCode.Unauthorized, unknownUserResponse.StatusCode);

        using var emptyIdResponse = await client.PostAsJsonAsync(
            "/api/auth/token",
            new CreateAccessTokenRequest(Guid.Empty, Password));
        Assert.Equal(HttpStatusCode.BadRequest, emptyIdResponse.StatusCode);

        using var blankPasswordResponse = await client.PostAsJsonAsync(
            "/api/auth/token",
            new CreateAccessTokenRequest(Guid.NewGuid(), "   "));
        Assert.Equal(HttpStatusCode.BadRequest, blankPasswordResponse.StatusCode);
    }

    [Fact]
    public async Task Email_and_mobile_login_are_normalized_and_me_returns_persisted_profile()
    {
        var userId = Guid.NewGuid();
        await using var app = await CreateAppAsync();
        await SeedUsersAsync(app.Services, hasher =>
        [
            CreateHashedUser(hasher, userId, "Identifier Customer", "Customer", Password)
        ]);
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PayLinkDbContext>();
            db.Customers.Add(new Customer
            {
                UserId = userId,
                VerificationLevel = "Basic",
                MobileNumber = "+12025550123",
                EmailAddress = "person@example.com",
                RegisteredAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        using var client = app.GetTestClient();
        foreach (var login in new[]
                 {
                     new CreateAccessTokenRequest(null, Password, " PERSON@EXAMPLE.COM "),
                     new CreateAccessTokenRequest(null, Password, null, "+1 (202) 555-0123")
                 })
        {
            using var response = await client.PostAsJsonAsync("/api/auth/token", login);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var token = await response.Content.ReadFromJsonAsync<AccessTokenResponse>();
            Assert.NotNull(token);
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token!.AccessToken);
            using var me = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, me.StatusCode);
            var profile = await me.Content.ReadFromJsonAsync<CurrentUserResponse>();
            Assert.NotNull(profile);
            Assert.Equal(userId, profile!.UserId);
            Assert.Equal("+12025550123", profile.MobileNumber);
            Assert.Equal("person@example.com", profile.EmailAddress);
        }
    }

    [Fact]
    public async Task Login_with_duplicate_normalized_email_identity_is_rejected()
    {
        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        await using var app = await CreateAppAsync();
        await SeedUsersAsync(app.Services, hasher =>
        [
            CreateHashedUser(hasher, firstId, "First Customer", "Customer", Password),
            CreateHashedUser(hasher, secondId, "Second Customer", "Customer", Password)
        ]);
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PayLinkDbContext>();
            db.Customers.AddRange(
                new Customer
                {
                    UserId = firstId,
                    VerificationLevel = "Basic",
                    EmailAddress = "person@example.com",
                    RegisteredAt = DateTime.UtcNow
                },
                new Customer
                {
                    UserId = secondId,
                    VerificationLevel = "Basic",
                    EmailAddress = "PERSON@example.com",
                    RegisteredAt = DateTime.UtcNow
                });
            await db.SaveChangesAsync();
        }

        using var client = app.GetTestClient();
        using var response = await client.PostAsJsonAsync(
            "/api/auth/token",
            new CreateAccessTokenRequest(null, Password, "person@example.com"));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Expired_tokens_and_tokens_with_invalid_signatures_are_rejected()
    {
        var supportId = Guid.NewGuid();
        await using var app = await CreateAppAsync();
        using var client = app.GetTestClient();

        var expiredToken = CreateJwt(
            supportId,
            "Support",
            TestSigningKey,
            notBefore: DateTime.UtcNow.AddHours(-2),
            expires: DateTime.UtcNow.AddHours(-1));
        using var expiredResponse = await SendAuthorizedGetAsync(
            client, "/api/reconciliation/differences/open", expiredToken);
        Assert.Equal(HttpStatusCode.Unauthorized, expiredResponse.StatusCode);

        var wrongSignatureToken = CreateJwt(
            supportId,
            "Support",
            AlternateSigningKey,
            notBefore: DateTime.UtcNow.AddMinutes(-1),
            expires: DateTime.UtcNow.AddMinutes(10));
        using var wrongSignatureResponse = await SendAuthorizedGetAsync(
            client, "/api/reconciliation/differences/open", wrongSignatureToken);
        Assert.Equal(HttpStatusCode.Unauthorized, wrongSignatureResponse.StatusCode);

        using var malformedResponse = await SendAuthorizedGetAsync(
            client, "/api/reconciliation/differences/open", "not.a.valid.jwt");
        Assert.Equal(HttpStatusCode.Unauthorized, malformedResponse.StatusCode);
    }

    private static async Task<WebApplication> CreateAppAsync()
    {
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

        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapAuthenticationEndpoints();
        app.MapReconciliationEndpoints();
        await app.StartAsync();
        return app;
    }

    private static async Task SeedUsersAsync(
        IServiceProvider services,
        Func<PasswordHasher<User>, IEnumerable<User>> createUsers)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PayLinkDbContext>();
        var hasher = new PasswordHasher<User>();
        db.Users.AddRange(createUsers(hasher));
        await db.SaveChangesAsync();
    }

    private static User CreateHashedUser(
        PasswordHasher<User> hasher,
        Guid userId,
        string name,
        string role,
        string password)
    {
        var user = new User
        {
            Id = userId,
            Name = name,
            Role = role,
            CreatedAt = DateTime.UtcNow
        };
        user.PasswordHash = hasher.HashPassword(user, password);
        return user;
    }

    private static string CreateJwt(
        Guid userId,
        string role,
        string signingKey,
        DateTime notBefore,
        DateTime expires)
    {
        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, userId.ToString("D")),
            new Claim("sub", userId.ToString("D")),
            new Claim(ClaimTypes.Name, role),
            new Claim(ClaimTypes.Role, role)
        };
        var credentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey)),
            SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(
            issuer: "PayLink",
            audience: "PayLink.Api",
            claims: claims,
            notBefore: notBefore,
            expires: expires,
            signingCredentials: credentials);
        return new JwtSecurityTokenHandler().WriteToken(token);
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

    private static async Task<HttpResponseMessage> SendAuthorizedGetAsync(
        HttpClient client,
        string path,
        string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }
}
