using System.IdentityModel.Tokens.Jwt;
using System.Net.Http.Headers;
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
using PayLink.Api.Modules.AccountsAndWallet.Application.Interfaces;
using PayLink.Api.Modules.AccountsAndWallet.Infrastructure.Security;
using PayLink.Api.Modules.Authentication.Application;
using PayLink.Api.Modules.Authentication.Infrastructure;
using PayLink.Api.Modules.BillerCatalog.DependencyInjection;
using PayLink.Api.Modules.BillerCatalog.Presentation;

namespace PayLink.Tests.BillerCatalog.Integration;

internal sealed class BillerCatalogTestHost : IAsyncDisposable
{
    private const string SigningKey = "biller-catalog-test-jwt-signing-key-32-bytes";
    private const string DefaultPassword = "CatalogTestPassword123!";

    private readonly WebApplication _application;
    private readonly DbContextOptions<PayLinkDbContext> _dbContextOptions;

    private BillerCatalogTestHost(
        WebApplication application,
        DbContextOptions<PayLinkDbContext> dbContextOptions,
        Guid adminUserId,
        Guid customerUserId,
        Guid supportUserId)
    {
        _application = application;
        _dbContextOptions = dbContextOptions;
        AdminUserId = adminUserId;
        CustomerUserId = customerUserId;
        SupportUserId = supportUserId;

        Client = CreateClientWithToken(CreateJwt(adminUserId, "Admin"));
        AnonymousClient = application.GetTestClient();
        CustomerClient = CreateClientWithToken(CreateJwt(customerUserId, "Customer"));
        SupportClient = CreateClientWithToken(CreateJwt(supportUserId, "Support"));
    }

    public HttpClient Client { get; }

    public HttpClient AnonymousClient { get; }

    public HttpClient CustomerClient { get; }

    public HttpClient SupportClient { get; }

    public Guid AdminUserId { get; }

    public Guid CustomerUserId { get; }

    public Guid SupportUserId { get; }

    public static async Task<BillerCatalogTestHost> CreateAsync(
        string? sqlServerConnectionString = null)
    {
        DbContextOptions<PayLinkDbContext> dbContextOptions;

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();

        if (string.IsNullOrWhiteSpace(sqlServerConnectionString))
        {
            var databaseName = $"BillerCatalogTests-{Guid.NewGuid():N}";
            dbContextOptions = new DbContextOptionsBuilder<PayLinkDbContext>()
                .UseInMemoryDatabase(databaseName)
                .Options;
            builder.Services.AddDbContext<PayLinkDbContext>(options =>
                options.UseInMemoryDatabase(databaseName));
        }
        else
        {
            dbContextOptions = new DbContextOptionsBuilder<PayLinkDbContext>()
                .UseSqlServer(sqlServerConnectionString)
                .Options;
            builder.Services.AddDbContext<PayLinkDbContext>(options =>
                options.UseSqlServer(sqlServerConnectionString));
        }

        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped<IAccountsAndWalletActorContext, HttpAccountsAndWalletActorContext>();
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddPayLinkJwtAuthentication(new JwtTokenOptions
        {
            SigningKey = SigningKey
        });
        builder.Services.AddBillerCatalog();

        var application = builder.Build();
        application.UseAuthentication();
        application.UseAuthorization();
        application.MapBillerCatalogEndpoints();

        try
        {
            await application.StartAsync();

            var adminId = Guid.NewGuid();
            var customerId = Guid.NewGuid();
            var supportId = Guid.NewGuid();

            await using (var dbContext = new PayLinkDbContext(dbContextOptions))
            {
                var hasher = new PasswordHasher<User>();
                dbContext.Users.AddRange(
                    CreateUser(hasher, adminId, "Catalog Admin", "Admin"),
                    CreateUser(hasher, customerId, "Catalog Customer", "Customer"),
                    CreateUser(hasher, supportId, "Catalog Support", "Support"));
                await dbContext.SaveChangesAsync();
            }

            return new BillerCatalogTestHost(
                application,
                dbContextOptions,
                adminId,
                customerId,
                supportId);
        }
        catch
        {
            await application.DisposeAsync();
            throw;
        }
    }

    public HttpClient CreateClientWithToken(string jwt)
    {
        var client = _application.GetTestClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", jwt);
        return client;
    }

    public string CreateJwt(Guid userId, string role)
    {
        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, userId.ToString("D")),
            new Claim("sub", userId.ToString("D")),
            new Claim(ClaimTypes.Name, role),
            new Claim(ClaimTypes.Role, role)
        };
        var credentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(SigningKey)),
            SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(
            issuer: "PayLink",
            audience: "PayLink.Api",
            claims: claims,
            notBefore: DateTime.UtcNow.AddMinutes(-1),
            expires: DateTime.UtcNow.AddMinutes(15),
            signingCredentials: credentials);
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    public PayLinkDbContext CreateDbContext() => new(_dbContextOptions);

    public async Task<Biller> AddBillerAsync(
        string name = "Test biller",
        string status = "Active",
        string? code = null)
    {
        var biller = new Biller
        {
            Id = Guid.NewGuid(),
            Code = code ?? $"TEST-{Guid.NewGuid():N}",
            Name = name,
            ServiceType = "Utility",
            Protocol = "REST",
            Status = status,
            AdapterKey = "test-adapter"
        };

        await using var dbContext = CreateDbContext();
        dbContext.Billers.Add(biller);
        await dbContext.SaveChangesAsync();
        return biller;
    }

    public async Task<BillerService> AddServiceAsync(
        Guid billerId,
        string name = "Test service",
        string status = "Active",
        decimal minAmount = 1m,
        decimal maxAmount = 1000m)
    {
        var service = new BillerService
        {
            Id = Guid.NewGuid(),
            BillerId = billerId,
            Name = name,
            MinAmount = minAmount,
            MaxAmount = maxAmount,
            Status = status
        };

        await using var dbContext = CreateDbContext();
        dbContext.BillerServices.Add(service);
        await dbContext.SaveChangesAsync();
        return service;
    }

    public async Task<RequiredField> AddRequiredFieldAsync(
        Guid serviceId,
        string label = "Account number",
        string type = "Text",
        string validationRule = "Required")
    {
        var field = new RequiredField
        {
            Id = Guid.NewGuid(),
            ServiceId = serviceId,
            Label = label,
            Type = type,
            ValidationRule = validationRule
        };

        await using var dbContext = CreateDbContext();
        dbContext.RequiredFields.Add(field);
        await dbContext.SaveChangesAsync();
        return field;
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        AnonymousClient.Dispose();
        CustomerClient.Dispose();
        SupportClient.Dispose();
        await _application.DisposeAsync();
    }

    private static User CreateUser(
        PasswordHasher<User> hasher,
        Guid userId,
        string name,
        string role)
    {
        var user = new User
        {
            Id = userId,
            Name = name,
            Role = role,
            CreatedAt = DateTime.UtcNow
        };
        user.PasswordHash = hasher.HashPassword(user, DefaultPassword);
        return user;
    }
}
