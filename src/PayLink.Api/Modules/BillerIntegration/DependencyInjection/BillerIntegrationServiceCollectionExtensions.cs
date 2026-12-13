using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PayLink.Api.Modules.BillerIntegration.Application.Interfaces;
using PayLink.Api.Modules.BillerIntegration.Infrastructure.Adapters;
using PayLink.Api.Modules.BillerIntegration.Infrastructure.Callbacks;

namespace PayLink.Api.Modules.BillerIntegration.DependencyInjection;

public static class BillerIntegrationServiceCollectionExtensions
{
    public static IServiceCollection AddBillerIntegration(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        ValidateProductionCallbackSecret(configuration);

        services.AddHttpClient<ElectroCoAdapter>(client =>
        {
            client.BaseAddress = ReadBaseAddress(configuration, "ElectroCo");
        });
        services.AddTransient<IBillerAdapter>(provider =>
            provider.GetRequiredService<ElectroCoAdapter>());

        services.AddHttpClient<AquaCoAdapter>(client =>
            client.BaseAddress = ReadBaseAddress(configuration, "AquaCo"));
        services.AddTransient<IBillerAdapter>(provider =>
            provider.GetRequiredService<AquaCoAdapter>());

        services.AddHttpClient("TopUpNet", client =>
            client.BaseAddress = ReadBaseAddress(configuration, "TopUpNet"));
        services.AddTransient<IBillerAdapter>(provider =>
            new TopUpNetAdapter(
                provider.GetRequiredService<IHttpClientFactory>().CreateClient("TopUpNet"),
                ReadCallbackUrl(configuration)));

        services.AddScoped<IBillerAdapterFactory, BillerAdapterFactory>();
        services.AddScoped<IBillerCallbackProcessor, TopUpNetCallbackProcessor>();
        services.TryAddScoped<ITopUpNetCallbackHandoff, UnavailableTopUpNetCallbackHandoff>();

        return services;
    }

    private static Uri ReadBaseAddress(IConfiguration configuration, string provider)
    {
        var key = $"BillerIntegration:{provider}:BaseUrl";
        var value = ReadRequired(configuration, key);
        if (!Uri.TryCreate(value, UriKind.Absolute, out var address) ||
            (address.Scheme != Uri.UriSchemeHttp && address.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException($"Configuration '{key}' must be an absolute HTTP(S) URL.");
        }

        return address;
    }

    private static string ReadRequired(IConfiguration configuration, string key) =>
        !string.IsNullOrWhiteSpace(configuration[key])
            ? configuration[key]!
            : throw new InvalidOperationException($"Required configuration '{key}' is missing.");

    private static string ReadCallbackUrl(IConfiguration configuration)
    {
        const string key = "BillerIntegration:TopUpNet:CallbackUrl";
        var value = ReadRequired(configuration, key);
        if (!Uri.TryCreate(value, UriKind.Absolute, out var address) ||
            (address.Scheme != Uri.UriSchemeHttp && address.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException($"Configuration '{key}' must be an absolute HTTP(S) URL.");
        }

        return address.ToString();
    }

    private static void ValidateProductionCallbackSecret(IConfiguration configuration)
    {
        var environment = configuration["DOTNET_ENVIRONMENT"] ??
            configuration["ASPNETCORE_ENVIRONMENT"] ?? "Production";
        if (!string.Equals(environment, "Production", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        const string key = "BillerIntegration:TopUpNet:CallbackSecret";
        var secret = configuration[key];
        if (string.IsNullOrWhiteSpace(secret) ||
            string.Equals(secret, "local-topupnet-mock-secret", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Production requires a non-empty externally configured value for '{key}'.");
        }
    }
}
