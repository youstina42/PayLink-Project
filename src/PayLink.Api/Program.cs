using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi.Models;
using PayLink.Api.Data;
using PayLink.Api.Modules.AccountsAndWallet.Application.Interfaces;
using PayLink.Api.Modules.AccountsAndWallet.Application.Services;
using PayLink.Api.Modules.AccountsAndWallet.Infrastructure.Persistence;
using PayLink.Api.Modules.AccountsAndWallet.Infrastructure.Security;
using PayLink.Api.Modules.AccountsAndWallet.Presentation;
using PayLink.Api.Modules.Authentication.Application;
using PayLink.Api.Modules.Authentication.Infrastructure;
using PayLink.Api.Modules.Authentication.Presentation;
using PayLink.Api.Modules.BillerCatalog.DependencyInjection;
using PayLink.Api.Modules.BillerCatalog.Presentation;
using PayLink.Api.Modules.BillerIntegration.DependencyInjection;
using PayLink.Api.Modules.BillerIntegration.Presentation;
using PayLink.Api.Modules.FeesAndCommissions.Application.Configuration;
using PayLink.Api.Modules.FeesAndCommissions.Application.Interfaces;
using PayLink.Api.Modules.FeesAndCommissions.Application.Services;
using PayLink.Api.Modules.FeesAndCommissions.Domain;
using PayLink.Api.Modules.FeesAndCommissions.Infrastructure.Persistence;
using PayLink.Api.Modules.FeesAndCommissions.Presentation;
using PayLink.Api.Modules.Notifications.Application.Configuration;
using PayLink.Api.Modules.Notifications.Application.Interfaces;
using PayLink.Api.Modules.Notifications.Application.Services;
using PayLink.Api.Modules.Notifications.Infrastructure.Background;
using PayLink.Api.Modules.Notifications.Infrastructure.Messaging;
using PayLink.Api.Modules.Notifications.Infrastructure.Providers;
using PayLink.Api.Modules.Notifications.Presentation;
using PayLink.Api.Modules.Payments.Application.Configuration;
using PayLink.Api.Modules.Payments.Application.Interfaces;
using PayLink.Api.Modules.Payments.Application.Services;
using PayLink.Api.Modules.Payments.Application.Services.FraudChecks;
using PayLink.Api.Modules.Payments.Infrastructure.Background;
using PayLink.Api.Modules.Payments.Infrastructure.Billers;
using PayLink.Api.Modules.Payments.Infrastructure.Security;
using PayLink.Api.Modules.Payments.Presentation;
using PayLink.Api.Modules.Reconciliation.Application.Configuration;
using PayLink.Api.Modules.Reconciliation.Application.Interfaces;
using PayLink.Api.Modules.Reconciliation.Application.Services;
using PayLink.Api.Modules.Reconciliation.Infrastructure;
using PayLink.Api.Modules.Reconciliation.Infrastructure.Background;
using PayLink.Api.Modules.Reconciliation.Infrastructure.Messaging;
using PayLink.Api.Modules.Reconciliation.Presentation;
using PayLink.Api.Modules.Reports.Application;
using PayLink.Api.Modules.Reports.Presentation;

var app = Program.BuildApplication(args);

await Program.InitializeDatabaseAsync(app);

await app.RunAsync();

public partial class Program
{
    internal static WebApplication BuildApplication(
        string[] args,
        Action<WebApplicationBuilder>? configureBuilder = null,
        Action<IServiceCollection>? configureServices = null,
        Action<WebApplication>? configureEndpoints = null)
    {
        var builder = WebApplication.CreateBuilder(args);
        configureBuilder?.Invoke(builder);

        var connectionString = DatabaseConnectionStringConfiguration.GetRequiredConnectionString(builder.Configuration);
        var jwtOptions = builder.Configuration
            .GetSection(JwtTokenOptions.SectionName)
            .Get<JwtTokenOptions>() ?? new JwtTokenOptions();

        builder.Services.AddDbContext<PayLinkDbContext>(options =>
            options.UseSqlServer(connectionString));
        builder.Services.AddPayLinkJwtAuthentication(jwtOptions);
        builder.Services.AddScoped<JwtTokenService>();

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
        builder.Services.AddOptions<FeesAndCommissionsOptions>()
            .Bind(builder.Configuration.GetSection(FeesAndCommissionsOptions.SectionName))
            .Validate(
                options =>
                {
                    try
                    {
                        options.Validate();
                        return true;
                    }
                    catch (ArgumentOutOfRangeException)
                    {
                        return false;
                    }
                },
                "The agent commission rate must be between zero and one hundred percent.")
            .ValidateOnStart();
        builder.Services.Configure<InitialFeeRuleProvisioningOptions>(
            builder.Configuration.GetSection(InitialFeeRuleProvisioningOptions.SectionName));
        builder.Services.AddScoped<IFeesAndCommissionsService, FeesAndCommissionsService>();
        builder.Services.AddScoped<InitialFeeRuleProvisioner>();

        // Notifications
        builder.Services.Configure<NotificationsOptions>(
            builder.Configuration.GetSection(NotificationsOptions.SectionName));
        builder.Services.AddScoped<INotificationService, NotificationService>();
        builder.Services.AddSingleton<INotificationQueue, RabbitMqNotificationQueue>();
        builder.Services.AddScoped<PaymentNotificationObserver>();
        builder.Services.AddScoped<INotificationSender, SmsNotificationSender>();
        builder.Services.AddScoped<INotificationSender, EmailNotificationSender>();
        builder.Services.AddScoped<INotificationSender, PushNotificationSender>();
        builder.Services.AddHostedService<NotificationWorker>();

        builder.Services.AddScoped<IFeeCalculationStrategy, FixedFeeStrategy>();
        builder.Services.AddScoped<IFeeCalculationStrategy, PercentageFeeStrategy>();
        builder.Services.AddScoped<IFeeCalculationStrategy, TieredFeeStrategy>();
        builder.Services.AddScoped<IFeeCalculationStrategy, PromotionalFeeStrategy>();

        // Reconciliation
        builder.Services.Configure<ReconciliationOptions>(
            builder.Configuration.GetSection(ReconciliationOptions.SectionName));
        builder.Services.AddScoped<IPaymentReconciliationSettlementService,
            PaymentReconciliationSettlementService>();
        builder.Services.AddSingleton<ISettlementFileSource,
            FileSystemSettlementFileSource>();
        builder.Services.AddScoped<IReconciliationService,
            ReconciliationService>();
        builder.Services.AddScoped<DailyReconciliationJobService>();
        // RabbitMQ messaging
        builder.Services.AddSingleton<IReconciliationQueue,
            RabbitMqReconciliationQueue>();
        // Daily scheduler publishes reconciliation requests
        builder.Services.AddHostedService<DailyReconciliationWorker>();
        // Queue consumer processes reconciliation requests
        builder.Services.AddHostedService<ReconciliationQueueWorker>();


        // Payment fraud checks (Chain of Responsibility). Order is enforced by FraudCheckChain.
        builder.Services.AddScoped<IFraudCheck, BlockedAccountFraudCheck>();
        builder.Services.AddScoped<IFraudCheck, DailyLimitFraudCheck>();
        builder.Services.AddScoped<IFraudCheck, VelocityFraudCheck>();
        builder.Services.AddScoped<IFraudCheckChain, FraudCheckChain>();

        // Payment processing pipeline (Person 3, Task 1)
        builder.Services.Configure<PaymentsOptions>(
            builder.Configuration.GetSection(PaymentsOptions.SectionName));
        var useSimulatedBillerAdapter =
            (builder.Environment.IsDevelopment() || builder.Environment.IsEnvironment("Testing")) &&
            builder.Configuration.GetValue<bool>("Payments:UseSimulatedBillerAdapter");
        if (useSimulatedBillerAdapter)
        {
            builder.Services.AddScoped<IPaymentBillerAdapter, SimulatedBillerAdapter>();
        }
        else
        {
            builder.Services.AddScoped<IPaymentBillerAdapter,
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
        builder.Services.AddScoped<BillInquiryService>();
        builder.Services.AddScoped<DailyTotalsReportService>();
        builder.Services.AddHostedService<PaymentRetryWorker>();

        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddProblemDetails();

        var allowedCorsOrigins = builder.Configuration
            .GetSection("Cors:AllowedOrigins")
            .Get<string[]>()?
            .Where(origin => !string.IsNullOrWhiteSpace(origin))
            .Select(origin => origin.Trim().TrimEnd('/'))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray() ?? [];

        builder.Services.AddCors(options =>
        {
            options.AddPolicy("PayLinkFrontend", policy =>
            {
                if (allowedCorsOrigins.Length > 0)
                {
                    policy.WithOrigins(allowedCorsOrigins)
                        .AllowAnyHeader()
                        .AllowAnyMethod();
                }
            });
        });

        builder.Services.AddOpenApi(options =>
        {
            options.AddDocumentTransformer((document, _, _) =>
            {
                document.Components ??= new OpenApiComponents();
                document.Components.SecuritySchemes["Bearer"] = new OpenApiSecurityScheme
                {
                    Type = SecuritySchemeType.Http,
                    Scheme = "bearer",
                    BearerFormat = "JWT",
                    Description = "PayLink access token"
                };
                return Task.CompletedTask;
            });
            options.AddOperationTransformer((operation, context, _) =>
            {
                if (context.Description.ActionDescriptor.EndpointMetadata.OfType<IAuthorizeData>().Any())
                {
                    operation.Security ??= [];
                    operation.Security.Add(new OpenApiSecurityRequirement
                    {
                        [new OpenApiSecurityScheme
                        {
                            Reference = new OpenApiReference
                            {
                                Type = ReferenceType.SecurityScheme,
                                Id = "Bearer"
                            }
                        }] = Array.Empty<string>()
                    });
                }

                return Task.CompletedTask;
            });
        });
        configureServices?.Invoke(builder.Services);

        var app = builder.Build();

        app.UseExceptionHandler(exceptionHandlerApp =>
        {
            exceptionHandlerApp.Run(async context =>
            {
                var exception = context.Features.Get<IExceptionHandlerFeature>()?.Error;
                var problemDetailsService = context.RequestServices.GetRequiredService<IProblemDetailsService>();
                if (exception is BadHttpRequestException badHttpRequestException)
                {
                    var statusCode = badHttpRequestException.StatusCode is >= 400 and < 500
                        ? badHttpRequestException.StatusCode
                        : StatusCodes.Status400BadRequest;
                    context.Response.StatusCode = statusCode;
                    await problemDetailsService.WriteAsync(new ProblemDetailsContext
                    {
                        HttpContext = context,
                        ProblemDetails =
                        {
                            Status = statusCode,
                            Title = "Invalid request",
                            Detail = "The request payload could not be parsed.",
                            Instance = context.Request.Path
                        }
                    });
                    return;
                }

                context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                await problemDetailsService.WriteAsync(new ProblemDetailsContext
                {
                    HttpContext = context,
                    ProblemDetails =
                    {
                        Status = StatusCodes.Status500InternalServerError,
                        Title = "Internal server error",
                        Detail = "An unexpected error occurred while processing the request.",
                        Instance = context.Request.Path
                    }
                });
            });
        });

        if (app.Environment.IsDevelopment())
        {
            app.MapOpenApi();
        }

        app.UseCors("PayLinkFrontend");
        app.UseAuthentication();
        app.UseAuthorization();


        app.MapGet("/health", async (PayLinkDbContext dbContext) =>
        {
            try
            {
                var canConnect = await dbContext.Database.CanConnectAsync();

                if (!canConnect)
                {
                    return Results.StatusCode(503);
                }

                return Results.Ok(new
                {
                    status = "Healthy",
                    database = "Connected"
                });
            }
            catch
            {
                return Results.StatusCode(503);
            }
        });


        app.MapNotificationsEndpoints();
        app.MapAuthenticationEndpoints();
        app.MapPaymentEndpoints();
        app.MapReconciliationEndpoints();
        app.MapAccountsAndWalletEndpoints();
        app.MapFeesAndCommissionsEndpoints();
        app.MapDailyTotalsReportEndpoints();

        app.MapBillerCatalogEndpoints();
        app.MapBillerIntegrationCallbacks();
        configureEndpoints?.Invoke(app);

        return app;
    }

    internal static async Task InitializeDatabaseAsync(WebApplication app)
    {
        using var scope = app.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<PayLinkDbContext>();

        if (dbContext.Database.IsRelational())
        {
            await dbContext.Database.MigrateAsync();
        }
    }
}
