using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Text;
using PayLink.Api.Modules.BillerIntegration.Application.Interfaces;
using PayLink.Api.Modules.BillerIntegration.Infrastructure.Adapters;
using PayLink.Api.Modules.BillerIntegration.Infrastructure.Callbacks;

namespace PayLink.Api.Modules.BillerIntegration.DependencyInjection;

public static class BillerIntegrationServiceCollectionExtensions
{
    private const int MinimumElectroCoSigningSecretBytes = 32;
    private const int MinimumTopUpNetCallbackSecretBytes = 32;

    public static IServiceCollection AddBillerIntegration(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        ValidateProductionCallbackSecret(configuration);

        var electroCoBaseAddress = ReadBaseAddress(configuration, "ElectroCo");
        var electroCoSecret = ReadRequired(configuration, "BillerIntegration:ElectroCo:SigningSecret");
        ValidateElectroCoSigningSecret(configuration, electroCoSecret);
        services.AddSingleton(new ElectroCoOptions { SigningSecret = electroCoSecret });
        services.AddHttpClient<ElectroCoAdapter>(client =>
        {
            client.BaseAddress = electroCoBaseAddress;
        });
        services.AddTransient<IBillerProviderAdapter>(provider =>
            provider.GetRequiredService<ElectroCoAdapter>());

        services.AddHttpClient<AquaCoAdapter>(client =>
            client.BaseAddress = ReadBaseAddress(configuration, "AquaCo"));
        services.AddTransient<IBillerProviderAdapter>(provider =>
            provider.GetRequiredService<AquaCoAdapter>());

        services.AddHttpClient("TopUpNet", client =>
            client.BaseAddress = ReadBaseAddress(configuration, "TopUpNet"));
        services.AddTransient<IBillerProviderAdapter>(provider =>
            new TopUpNetAdapter(
                provider.GetRequiredService<IHttpClientFactory>().CreateClient("TopUpNet"),
                ReadCallbackUrl(configuration)));

        services.AddScoped<IBillerAdapterFactory, BillerAdapterFactory>();
        services.AddScoped<IBillerCallbackProcessor, TopUpNetCallbackProcessor>();
        services.TryAddScoped<ITopUpNetCallbackHandoff, TopUpNetCallbackHandoff>();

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

        if (Encoding.UTF8.GetByteCount(secret) < MinimumTopUpNetCallbackSecretBytes)
        {
            throw new InvalidOperationException(
                $"Production configuration '{key}' must contain at least {MinimumTopUpNetCallbackSecretBytes} UTF-8 bytes.");
        }
    }

    private static void ValidateElectroCoSigningSecret(
        IConfiguration configuration,
        string secret)
    {
        if (Encoding.UTF8.GetByteCount(secret) < MinimumElectroCoSigningSecretBytes)
        {
            throw new InvalidOperationException(
                $"Configuration 'BillerIntegration:ElectroCo:SigningSecret' must contain at least {MinimumElectroCoSigningSecretBytes} UTF-8 bytes.");
        }

        var environment = configuration["DOTNET_ENVIRONMENT"] ??
            configuration["ASPNETCORE_ENVIRONMENT"] ?? "Production";
        if (string.Equals(environment, "Production", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(secret, "local-electroco-v2-development-secret", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "Production requires a protected ElectroCo signing secret; the documented development secret is not allowed.");
        }
    }
}
