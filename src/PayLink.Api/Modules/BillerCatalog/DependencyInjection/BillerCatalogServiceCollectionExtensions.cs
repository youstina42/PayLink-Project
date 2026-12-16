using Microsoft.Extensions.DependencyInjection;
using PayLink.Api.Modules.BillerCatalog.Application.Interfaces;
using PayLink.Api.Modules.BillerCatalog.Application.Services;
using PayLink.Api.Modules.BillerCatalog.Application.Validators;
using PayLink.Api.Modules.BillerCatalog.Infrastructure.Persistence;

namespace PayLink.Api.Modules.BillerCatalog.DependencyInjection;

public static class BillerCatalogServiceCollectionExtensions
{
    public static IServiceCollection AddBillerCatalog(this IServiceCollection services)
    {
        services.AddScoped<IBillerCatalogService, BillerCatalogService>();
        services.AddScoped<IBillerCatalogRepository, BillerCatalogRepository>();
        services.AddScoped<CustomerInputValidator>();
        services.AddScoped<ICustomerInputValidator>(provider =>
            provider.GetRequiredService<CustomerInputValidator>());

        return services;
    }
}
