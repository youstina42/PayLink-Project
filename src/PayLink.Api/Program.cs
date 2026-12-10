
using Microsoft.EntityFrameworkCore;
using PayLink.Api.Data;
using PayLink.Api.Modules.AccountsAndWallet.Application.Interfaces;
using PayLink.Api.Modules.AccountsAndWallet.Application.Services;
using PayLink.Api.Modules.AccountsAndWallet.Infrastructure.Persistence;
using PayLink.Api.Modules.AccountsAndWallet.Infrastructure.Security;
using PayLink.Api.Modules.FeesAndCommissions.Application.Interfaces;
using PayLink.Api.Modules.FeesAndCommissions.Application.Services;
using PayLink.Api.Modules.FeesAndCommissions.Domain;
using PayLink.Api.Modules.FeesAndCommissions.Infrastructure.Persistence;
using PayLink.Api.Modules.BillerCatalog.DependencyInjection;
using PayLink.Api.Modules.BillerCatalog.Presentation;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDbContext<PayLinkDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection")));

builder.Services.AddBillerCatalog();

builder.Services.AddScoped<IAccountsAndWalletRepository, EfAccountsAndWalletRepository>();
builder.Services.AddScoped<IAccountsAndWalletService, AccountsAndWalletService>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<IAccountsAndWalletActorContext, HttpAccountsAndWalletActorContext>();
builder.Services.AddScoped<IFeesAndCommissionsRepository, EfFeesAndCommissionsRepository>();
builder.Services.AddScoped<IFeesAndCommissionsService, FeesAndCommissionsService>();
builder.Services.AddScoped<IFeeCalculationStrategy, FixedFeeStrategy>();
builder.Services.AddScoped<IFeeCalculationStrategy, PercentageFeeStrategy>();
builder.Services.AddScoped<IFeeCalculationStrategy, TieredFeeStrategy>();
builder.Services.AddScoped<IFeeCalculationStrategy, PromotionalFeeStrategy>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddOpenApi();

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var dbContext = scope.ServiceProvider.GetRequiredService<PayLinkDbContext>();

    await dbContext.Database.MigrateAsync();
}

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.MapGet("/health", async (PayLinkDbContext dbContext) =>
{
    try
    {
        await dbContext.Database.CanConnectAsync();
        return Results.Ok(new { status = "Healthy", database = "Connected" });
    }
    catch
    {
        return Results.StatusCode(503);
    }
});

app.MapBillerCatalogEndpoints();

app.Run();
