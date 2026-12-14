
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

using PayLink.Api.Modules.Notifications.Application.Interfaces;
using PayLink.Api.Modules.Notifications.Application.Services;
using PayLink.Api.Modules.Notifications.Infrastructure.Providers;
using PayLink.Api.Modules.Notifications.Infrastructure.Background;
using PayLink.Api.Modules.Notifications.Application.DTOs;
using PayLink.Api.Modules.BillerCatalog.DependencyInjection;
using PayLink.Api.Modules.BillerCatalog.Presentation;
using PayLink.Api.Modules.BillerIntegration.DependencyInjection;
using PayLink.Api.Modules.BillerIntegration.Presentation;
using PayLink.Api.Modules.Payments.Application.Configuration;
using PayLink.Api.Modules.Payments.Application.Interfaces;
using PayLink.Api.Modules.Payments.Application.Services;
using PayLink.Api.Modules.Payments.Application.Services.FraudChecks;
using PayLink.Api.Modules.Payments.Infrastructure.Billers;
using PayLink.Api.Modules.Payments.Infrastructure.Background;
using PayLink.Api.Modules.Payments.Infrastructure.Security;

var builder = WebApplication.CreateBuilder(args);
var connectionString = DatabaseConnectionStringConfiguration.GetRequiredConnectionString(builder.Configuration);

builder.Services.AddDbContext<PayLinkDbContext>(options =>
    options.UseSqlServer(connectionString));

builder.Services.AddBillerCatalog();
builder.Services.AddBillerIntegration(builder.Configuration);

builder.Services.AddScoped<IAccountsAndWalletRepository, EfAccountsAndWalletRepository>();
builder.Services.AddScoped<IAccountsAndWalletService, AccountsAndWalletService>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<HttpAccountsAndWalletActorContext>();
builder.Services.AddScoped<PaymentActorContext>(serviceProvider =>
    new PaymentActorContext(serviceProvider.GetRequiredService<HttpAccountsAndWalletActorContext>()));
builder.Services.AddScoped<IAccountsAndWalletActorContext>(serviceProvider =>
    serviceProvider.GetRequiredService<PaymentActorContext>());
builder.Services.AddScoped<IPaymentActorScopeFactory>(serviceProvider =>
    serviceProvider.GetRequiredService<PaymentActorContext>());
builder.Services.AddScoped<IFeesAndCommissionsRepository, EfFeesAndCommissionsRepository>();
builder.Services.AddScoped<IFeesAndCommissionsService, FeesAndCommissionsService>();

// Notifications
builder.Services.AddScoped<INotificationService, NotificationService>();
builder.Services.AddScoped<INotificationSender, SmsNotificationSender>();
builder.Services.AddScoped<INotificationSender, EmailNotificationSender>();
builder.Services.AddScoped<INotificationSender, PushNotificationSender>();
builder.Services.AddHostedService<NotificationWorker>();

builder.Services.AddScoped<IFeeCalculationStrategy, FixedFeeStrategy>();
builder.Services.AddScoped<IFeeCalculationStrategy, PercentageFeeStrategy>();
builder.Services.AddScoped<IFeeCalculationStrategy, TieredFeeStrategy>();
builder.Services.AddScoped<IFeeCalculationStrategy, PromotionalFeeStrategy>();

// Payment fraud checks (Chain of Responsibility). Order is enforced by FraudCheckChain.
builder.Services.AddScoped<IFraudCheck, BlockedAccountFraudCheck>();
builder.Services.AddScoped<IFraudCheck, DailyLimitFraudCheck>();
builder.Services.AddScoped<IFraudCheck, VelocityFraudCheck>();
builder.Services.AddScoped<IFraudCheckChain, FraudCheckChain>();

// Payment processing pipeline (Person 3, Task 1)
builder.Services.Configure<PaymentsOptions>(
    builder.Configuration.GetSection(PaymentsOptions.SectionName));
if (builder.Environment.IsDevelopment())
{
    builder.Services.AddScoped<IBillerAdapter, SimulatedBillerAdapter>();
}
else
{
    builder.Services.AddScoped<IBillerAdapter,
        PayLink.Api.Modules.BillerIntegration.Infrastructure.Adapters.PaymentBillerAdapter>();
}
builder.Services.AddScoped<IBillerAdapterRegistry, BillerAdapterRegistry>();
builder.Services.AddScoped<IPaymentSystemActorProvider, PaymentSystemActorProvider>();
builder.Services.AddScoped<PaymentExecutionPipeline>();
builder.Services.AddScoped<IPaymentExecutionPipeline>(provider =>
    provider.GetRequiredService<PaymentExecutionPipeline>());
builder.Services.AddScoped<IPaymentRetryExecutor>(provider =>
    provider.GetRequiredService<PaymentExecutionPipeline>());
builder.Services.AddScoped<IPaymentProcessingService, PaymentProcessingService>();
builder.Services.AddHostedService<PaymentRetryWorker>();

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

// Create notification
app.MapPost("/api/notifications",
    async (
        CreateNotificationRequest request,
        INotificationService service,
        CancellationToken cancellationToken) =>
    {
        try
        {
            var result = await service.CreateAsync(
                request,
                cancellationToken);

            return Results.Created(
                $"/api/notifications/{result.Id}",
                result);
        }
        catch (ArgumentException exception)
        {
            return Results.BadRequest(new { error = exception.Message });
        }
        catch (InvalidOperationException exception)
        {
            return Results.BadRequest(new { error = exception.Message });
        }
    });

// Get notification by ID
app.MapGet("/api/notifications/{id:guid}",
    async (
        Guid id,
        INotificationService service,
        CancellationToken cancellationToken) =>
    {
        var result = await service.GetByIdAsync(
            id,
            cancellationToken);

        return result == null
            ? Results.NotFound()
            : Results.Ok(result);
    });

// Get customer notifications
app.MapGet("/api/notifications/customer/{customerId:guid}",
    async (
        Guid customerId,
        INotificationService service,
        CancellationToken cancellationToken) =>
    {
        var result = await service.GetByCustomerAsync(
            customerId,
            cancellationToken);

        return Results.Ok(result);
    });

app.MapBillerCatalogEndpoints();
app.MapBillerIntegrationCallbacks();

app.Run();
