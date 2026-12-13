using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PayLink.Api.Data;
using PayLink.Api.Modules.BillerCatalog.DependencyInjection;
using PayLink.Api.Modules.BillerCatalog.Presentation;

namespace PayLink.Tests.BillerCatalog.Integration;

internal sealed class BillerCatalogTestHost : IAsyncDisposable
{
    private readonly WebApplication _application;
    private readonly DbContextOptions<PayLinkDbContext> _dbContextOptions;

    private BillerCatalogTestHost(
        WebApplication application,
        DbContextOptions<PayLinkDbContext> dbContextOptions)
    {
        _application = application;
        _dbContextOptions = dbContextOptions;
        Client = application.GetTestClient();
    }

    public HttpClient Client { get; }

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

        builder.Services.AddBillerCatalog();

        var application = builder.Build();
        application.MapBillerCatalogEndpoints();

        try
        {
            await application.StartAsync();
            return new BillerCatalogTestHost(application, dbContextOptions);
        }
        catch
        {
            await application.DisposeAsync();
            throw;
        }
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
        await _application.DisposeAsync();
    }
}
