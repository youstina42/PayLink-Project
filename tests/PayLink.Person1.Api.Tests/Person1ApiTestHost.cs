using System.Security.Claims;
using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PayLink.Api.Data;
using PayLink.Api.Modules.AccountsAndWallet.Application.Interfaces;
using PayLink.Api.Modules.AccountsAndWallet.Application.Services;
using PayLink.Api.Modules.AccountsAndWallet.Domain;
using PayLink.Api.Modules.AccountsAndWallet.Infrastructure.Persistence;
using PayLink.Api.Modules.AccountsAndWallet.Infrastructure.Security;
using PayLink.Api.Modules.AccountsAndWallet.Presentation;
using PayLink.Api.Modules.FeesAndCommissions.Application.DTOs;
using PayLink.Api.Modules.FeesAndCommissions.Application.Configuration;
using PayLink.Api.Modules.FeesAndCommissions.Application.Interfaces;
using PayLink.Api.Modules.FeesAndCommissions.Application.Services;
using PayLink.Api.Modules.FeesAndCommissions.Domain;
using PayLink.Api.Modules.FeesAndCommissions.Infrastructure.Persistence;
using PayLink.Api.Modules.FeesAndCommissions.Presentation;

namespace PayLink.Person1.Api.Tests;

internal sealed class Person1ApiTestHost : IAsyncDisposable
{
    private readonly WebApplication _application;
    private readonly CapturingLoggerProvider _capturedLogs;

    private Person1ApiTestHost(WebApplication application, CapturingLoggerProvider capturedLogs)
    {
        _application = application;
        _capturedLogs = capturedLogs;
        var addresses = application.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()?.Addresses;
        var address = addresses?.SingleOrDefault()
            ?? throw new InvalidOperationException("The test host did not publish its loopback address.");
        Client = new HttpClient
        {
            BaseAddress = new Uri(address),
            Timeout = TimeSpan.FromSeconds(10)
        };
    }

    public HttpClient Client { get; }

    public Guid CustomerId { get; private set; }

    public Guid OtherCustomerId { get; private set; }

    public Guid AdminId { get; private set; }

    public Guid NonAdminId { get; private set; }

    public Guid SupportId { get; private set; }

    public Guid AgentId { get; private set; }

    public Guid AgentWithoutProfileId { get; private set; }

    public Guid CompletedPaymentId { get; private set; }

    public Guid BillerId { get; private set; }

    public Guid ServiceId { get; private set; }

    public Guid FeeRuleId { get; private set; }

    public Guid MissingRuleServiceId { get; private set; }

    public string EnvironmentName => _application.Environment.EnvironmentName;

    public string LoggedMessages => string.Join(Environment.NewLine, _capturedLogs.Messages);

    public static async Task<Person1ApiTestHost> StartAsync(
        string environmentName = "Testing",
        bool throwFromFeeQuote = false)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = environmentName
        });
        var databaseName = $"Person1Api-{Guid.NewGuid():N}";
        builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");
        var capturedLogs = new CapturingLoggerProvider();
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(capturedLogs);
        builder.Services.AddDbContext<PayLinkDbContext>(options =>
            options.UseInMemoryDatabase(databaseName));

        builder.Services.AddScoped<IAccountsAndWalletRepository, EfAccountsAndWalletRepository>();
        builder.Services.AddScoped<IAccountsAndWalletService, AccountsAndWalletService>();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped<IAccountsAndWalletActorContext, HttpAccountsAndWalletActorContext>();
        builder.Services.AddScoped<IFeesAndCommissionsRepository, EfFeesAndCommissionsRepository>();
        builder.Services.AddScoped<IFeesAndCommissionsService, FeesAndCommissionsService>();
        builder.Services.Configure<FeesAndCommissionsOptions>(_ => { });
        builder.Services.AddScoped<IFeeCalculationStrategy, FixedFeeStrategy>();
        builder.Services.AddScoped<IFeeCalculationStrategy, PercentageFeeStrategy>();
        builder.Services.AddScoped<IFeeCalculationStrategy, TieredFeeStrategy>();
        builder.Services.AddScoped<IFeeCalculationStrategy, PromotionalFeeStrategy>();
        builder.Services.AddSingleton(TimeProvider.System);

        if (throwFromFeeQuote)
        {
            builder.Services.AddScoped<IFeesAndCommissionsService, ThrowingFeesAndCommissionsService>();
        }

        builder.Services.AddAuthentication(options =>
            {
                options.DefaultAuthenticateScheme = Person1TestAuthenticationHandler.SchemeName;
                options.DefaultChallengeScheme = Person1TestAuthenticationHandler.SchemeName;
            })
            .AddScheme<AuthenticationSchemeOptions, Person1TestAuthenticationHandler>(
                Person1TestAuthenticationHandler.SchemeName,
                _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddProblemDetails();
        builder.Services.AddOpenApi();

        var application = builder.Build();
        application.UseStatusCodePages();
        application.UseAuthentication();
        application.UseAuthorization();
        application.MapAccountsAndWalletEndpoints();
        application.MapFeesAndCommissionsEndpoints();
        application.MapOpenApi();

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await application.StartAsync(timeout.Token);
            var host = new Person1ApiTestHost(application, capturedLogs);
            await host.SeedAsync();
            return host;
        }
        catch
        {
            await application.DisposeAsync();
            throw;
        }
    }

    public HttpRequestMessage CreateRequest(
        HttpMethod method,
        string path,
        string? userId = null,
        string? role = null,
        object? body = null)
    {
        var request = new HttpRequestMessage(method, path);
        if (userId is not null)
        {
            request.Headers.Add(Person1TestAuthenticationHandler.UserHeader, userId);
            request.Headers.Add(Person1TestAuthenticationHandler.RoleHeader, role ?? string.Empty);
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return request;
    }

    public Task<HttpResponseMessage> SendAsync(
        HttpMethod method,
        string path,
        string? userId = null,
        string? role = null,
        object? body = null,
        CancellationToken cancellationToken = default) =>
        Client.SendAsync(CreateRequest(method, path, userId, role, body), cancellationToken);

    public Task<HttpResponseMessage> SendAsync(
        HttpMethod method,
        string path,
        Guid userId,
        string role,
        object? body = null,
        CancellationToken cancellationToken = default) =>
        SendAsync(method, path, userId.ToString(), role, body, cancellationToken);

    public bool HasAuthorizationMetadata(string route, string method) =>
        FindEndpoint(route, method)?.Metadata.GetOrderedMetadata<IAuthorizeData>().Count > 0 == true;

    public bool AllowsAnonymous(string route, string method) =>
        FindEndpoint(route, method)?.Metadata.GetMetadata<IAllowAnonymous>() is not null;

    public string? RequiredRoles(string route, string method) =>
        FindEndpoint(route, method)?.Metadata.GetOrderedMetadata<IAuthorizeData>()
            .Select(metadata => metadata.Roles)
            .FirstOrDefault(roles => roles is not null);

    public async Task<TResult> ReadDatabaseAsync<TResult>(
        Func<PayLinkDbContext, Task<TResult>> read)
    {
        await using var scope = _application.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<PayLinkDbContext>();
        return await read(dbContext);
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await _application.StopAsync(timeout.Token);
        }
        finally
        {
            await _application.DisposeAsync();
        }
    }

    private RouteEndpoint? FindEndpoint(string route, string method) =>
        ((IEndpointRouteBuilder)_application).DataSources
            .SelectMany(dataSource => dataSource.Endpoints)
            .OfType<RouteEndpoint>()
            .FirstOrDefault(endpoint =>
                string.Equals(endpoint.RoutePattern.RawText, route, StringComparison.Ordinal) &&
                endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains(
                    method,
                    StringComparer.OrdinalIgnoreCase) == true);

    private async Task SeedAsync()
    {
        await using var scope = _application.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<PayLinkDbContext>();

        CustomerId = Guid.NewGuid();
        OtherCustomerId = Guid.NewGuid();
        AdminId = Guid.NewGuid();
        NonAdminId = Guid.NewGuid();
        SupportId = Guid.NewGuid();
        AgentId = Guid.NewGuid();
        AgentWithoutProfileId = Guid.NewGuid();
        var agentWalletId = Guid.NewGuid();
        var customerWalletId = Guid.NewGuid();
        var otherWalletId = Guid.NewGuid();
        var accountId = Guid.NewGuid();
        var otherAccountId = Guid.NewGuid();
        var now = DateTime.UtcNow;

        dbContext.Users.AddRange(
            CreateUser(CustomerId, "Customer", now),
            CreateUser(OtherCustomerId, "Customer", now),
            CreateUser(AdminId, "Admin", now),
            CreateUser(NonAdminId, "Customer", now),
            CreateUser(SupportId, "Support", now),
            CreateUser(AgentId, "Agent", now),
            CreateUser(AgentWithoutProfileId, "Agent", now));
        dbContext.Customers.AddRange(
            new Customer
            {
                UserId = CustomerId,
                VerificationLevel = VerificationLevel.Basic.ToString(),
                RegisteredAt = now
            },
            new Customer
            {
                UserId = OtherCustomerId,
                VerificationLevel = VerificationLevel.Basic.ToString(),
                RegisteredAt = now
            });
        dbContext.Accounts.AddRange(
            new Account { Id = accountId, CustomerId = CustomerId, Status = "ACTIVE" },
            new Account { Id = otherAccountId, CustomerId = OtherCustomerId, Status = "ACTIVE" });
        dbContext.Wallets.AddRange(
            new Wallet
            {
                Id = customerWalletId,
                OwnerUserId = CustomerId,
                OwnerType = "CUSTOMER",
                Currency = "EGP"
            },
            new Wallet
            {
                Id = otherWalletId,
                OwnerUserId = OtherCustomerId,
                OwnerType = "CUSTOMER",
                Currency = "EGP"
            },
            new Wallet
            {
                Id = agentWalletId,
                OwnerUserId = AgentId,
                OwnerType = "AGENT",
                Currency = "EGP"
            });
        dbContext.Agents.Add(new Agent { UserId = AgentId, ShopName = "Test agent shop" });
        dbContext.LimitRules.AddRange(
            new LimitRule
            {
                Id = Guid.NewGuid(),
                VerificationLevel = "Basic",
                MinPayment = 5m,
                MaxPayment = 10000m,
                DailyLimit = 5000m
            },
            new LimitRule
            {
                Id = Guid.NewGuid(),
                VerificationLevel = "Verified",
                MinPayment = 5m,
                MaxPayment = 10000m,
                DailyLimit = 30000m
            });

        BillerId = Guid.NewGuid();
        ServiceId = Guid.NewGuid();
        FeeRuleId = Guid.NewGuid();
        MissingRuleServiceId = Guid.NewGuid();
        var missingRuleBillerId = Guid.NewGuid();
        CompletedPaymentId = Guid.NewGuid();
        dbContext.Billers.AddRange(
            new Biller
            {
                Id = BillerId,
                Code = $"API-{Guid.NewGuid():N}",
                Name = "API test biller",
                ServiceType = "Utility",
                Protocol = "REST",
                Status = "ACTIVE",
                AdapterKey = "test"
            },
            new Biller
            {
                Id = missingRuleBillerId,
                Code = $"API-{Guid.NewGuid():N}",
                Name = "Missing rule API test biller",
                ServiceType = "Utility",
                Protocol = "REST",
                Status = "ACTIVE",
                AdapterKey = "test"
            });
        dbContext.BillerServices.AddRange(
            new BillerService
            {
                Id = ServiceId,
                BillerId = BillerId,
                Name = "API test service",
                MinAmount = 1m,
                MaxAmount = 10000m,
                Status = "ACTIVE"
            },
            new BillerService
            {
                Id = MissingRuleServiceId,
                BillerId = missingRuleBillerId,
                Name = "Service without fee rule",
                MinAmount = 1m,
                MaxAmount = 10000m,
                Status = "ACTIVE"
            });
        dbContext.FeeRules.Add(new FeeRule
        {
            Id = FeeRuleId,
            ServiceId = ServiceId,
            Type = FeeRuleType.Fixed.ToString(),
            Value = 2m,
            MinFee = 0m,
            Tiers = "[]"
        });
        dbContext.Payments.Add(new Payment
        {
            Id = CompletedPaymentId,
            Reference = $"API-{Guid.NewGuid():N}",
            CustomerId = CustomerId,
            ServiceId = ServiceId,
            Amount = 100m,
            Fee = 2m,
            Total = 102m,
            CommissionAmount = 0m,
            State = "Completed",
            MinAmountSnapshot = 1m,
            MaxAmountSnapshot = 10000m,
            CreatedAt = now,
            UpdatedAt = now
        });
        dbContext.LedgerEntries.Add(new LedgerEntry
        {
            Id = Guid.NewGuid(),
            WalletId = customerWalletId,
            Type = "CREDIT",
            Amount = 100m,
            Currency = "EGP",
            Reason = "Isolated API test opening balance",
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync();
    }

    private static User CreateUser(Guid id, string role, DateTime createdAt) =>
        new()
        {
            Id = id,
            Name = $"API {role} {id:N}",
            Role = role,
            PasswordHash = "test-only-hash",
            CreatedAt = createdAt
        };
}

internal sealed class CapturingLoggerProvider : ILoggerProvider
{
    private readonly ConcurrentQueue<string> _messages = new();

    public IReadOnlyCollection<string> Messages => _messages.ToArray();

    public ILogger CreateLogger(string categoryName) => new CapturingLogger(_messages);

    public void Dispose()
    {
    }

    private sealed class CapturingLogger(ConcurrentQueue<string> messages) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull =>
            null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            var message = formatter(state, exception);
            if (exception is not null)
            {
                message = $"{message} {exception}";
            }

            messages.Enqueue(message);
        }
    }
}

internal sealed class Person1TestAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "Person1ApiTest";
    public const string UserHeader = "X-Test-User";
    public const string RoleHeader = "X-Test-Role";
    public const string SubjectHeader = "X-Test-Subject";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var userId = Request.Headers[UserHeader].FirstOrDefault();
        if (userId is null)
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var role = Request.Headers[RoleHeader].FirstOrDefault() ?? string.Empty;
        var subject = Request.Headers[SubjectHeader].FirstOrDefault() ?? userId;
        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, userId),
            new Claim("sub", subject),
            new Claim(ClaimTypes.Role, role),
            new Claim("role", role)
        };
        var identity = new ClaimsIdentity(claims, SchemeName);
        return Task.FromResult(AuthenticateResult.Success(
            new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
    }
}

internal sealed class ThrowingFeesAndCommissionsService : IFeesAndCommissionsService
{
    public Task<FeeCalculationResult> CalculateFeeAsync(
        FeeCalculationRequest request,
        CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("Sensitive database implementation detail.");

    public Task<FeeQuoteResult> CalculateFeeQuoteAsync(
        FeeCalculationRequest request,
        CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("Sensitive database implementation detail.");

    public Task<FeeRuleDto> ProvisionFeeRuleIfMissingAsync(
        FeeRuleProvisioningRequest request,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<FeeRuleDto>> GetFeeRulesAsync(
        Guid actorUserId,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<FeeRuleDto?> GetFeeRuleAsync(
        Guid feeRuleId,
        Guid actorUserId,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<FeeRuleDto> CreateFeeRuleAsync(
        CreateFeeRuleRequest request,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<FeeRuleDto> UpdateFeeRuleAsync(
        UpdateFeeRuleRequest request,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<PromotionDto>> GetPromotionsAsync(
        Guid actorUserId,
        Guid? billerId = null,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<PromotionDto?> GetPromotionAsync(
        Guid promotionId,
        Guid actorUserId,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<PromotionDto> CreatePromotionAsync(
        CreatePromotionRequest request,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<PromotionDto> UpdatePromotionAsync(
        UpdatePromotionRequest request,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<AgentCommissionResult?> ProcessAgentCommissionAsync(
        Guid paymentId,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
}
