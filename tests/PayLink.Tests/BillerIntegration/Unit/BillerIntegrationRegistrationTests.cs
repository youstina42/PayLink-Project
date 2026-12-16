using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PayLink.Api.Modules.BillerIntegration.Application.Interfaces;
using PayLink.Api.Modules.BillerIntegration.Application.DTOs;
using PayLink.Api.Modules.BillerIntegration.DependencyInjection;
using PayLink.Api.Modules.BillerIntegration.Infrastructure.Callbacks;

namespace PayLink.Tests.BillerIntegration.Unit;

public sealed class BillerIntegrationRegistrationTests
{
    [Fact]
    public void Factory_resolves_all_registered_provider_adapters_by_exact_key()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["DOTNET_ENVIRONMENT"] = "Development",
            ["BillerIntegration:TopUpNet:CallbackSecret"] = "test-production-callback-secret",
            ["BillerIntegration:ElectroCo:BaseUrl"] = "http://electroco-mock:5101",
            ["BillerIntegration:ElectroCo:SigningSecret"] = "registration-test-electroco-signing-secret-32bytes",
            ["BillerIntegration:AquaCo:BaseUrl"] = "http://aquaco-mock:5102",
            ["BillerIntegration:TopUpNet:BaseUrl"] = "http://topupnet-mock:5103",
            ["BillerIntegration:TopUpNet:CallbackUrl"] = "http://paylink-api:8080/api/biller-callbacks/topupnet"
        }).Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddSingleton<TimeProvider>(TimeProvider.System);
        services.AddScoped<ITopUpNetCallbackHandoff, UnavailableTopUpNetCallbackHandoff>();
        services.AddBillerIntegration(configuration);

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var factory = scope.ServiceProvider.GetRequiredService<IBillerAdapterFactory>();
        var callbackProcessor = scope.ServiceProvider.GetRequiredService<IBillerCallbackProcessor>();

        Assert.Equal("electroco", factory.GetAdapter("electroco").AdapterKey);
        Assert.Equal("aquaco", factory.GetAdapter("aquaco").AdapterKey);
        Assert.Equal("topupnet", factory.GetAdapter("topupnet").AdapterKey);
        Assert.IsType<TopUpNetCallbackProcessor>(callbackProcessor);
    }

    [Fact]
    public void Missing_provider_url_throws_clear_configuration_error()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["DOTNET_ENVIRONMENT"] = "Development" }).Build();
        var services = new ServiceCollection();
        var exception = Assert.Throws<InvalidOperationException>(() => services.AddBillerIntegration(configuration));

        Assert.Contains("BillerIntegration:ElectroCo:BaseUrl", exception.Message);
    }

    [Fact]
    public void Missing_electroco_signing_secret_throws_clear_configuration_error()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["DOTNET_ENVIRONMENT"] = "Development",
            ["BillerIntegration:ElectroCo:BaseUrl"] = "http://electroco-mock:5101"
        }).Build();

        var exception = Assert.Throws<InvalidOperationException>(() =>
            new ServiceCollection().AddBillerIntegration(configuration));

        Assert.Contains("BillerIntegration:ElectroCo:SigningSecret", exception.Message);
    }

    [Fact]
    public void Weak_electroco_signing_secret_is_rejected_without_echoing_it()
    {
        const string weakSecret = "weak-test-secret";
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["DOTNET_ENVIRONMENT"] = "Development",
            ["BillerIntegration:ElectroCo:BaseUrl"] = "http://electroco-mock:5101",
            ["BillerIntegration:ElectroCo:SigningSecret"] = weakSecret
        }).Build();

        var exception = Assert.Throws<InvalidOperationException>(() =>
            new ServiceCollection().AddBillerIntegration(configuration));

        Assert.Contains("at least 32 UTF-8 bytes", exception.Message);
        Assert.DoesNotContain(weakSecret, exception.Message);
    }

    [Fact]
    public void Production_rejects_the_documented_development_electroco_secret()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["DOTNET_ENVIRONMENT"] = "Production",
            ["BillerIntegration:TopUpNet:CallbackSecret"] = "test-production-callback-secret-32",
            ["BillerIntegration:ElectroCo:BaseUrl"] = "http://electroco.test",
            ["BillerIntegration:ElectroCo:SigningSecret"] = "local-electroco-v2-development-secret"
        }).Build();

        var exception = Assert.Throws<InvalidOperationException>(() =>
            new ServiceCollection().AddBillerIntegration(configuration));

        Assert.Contains("protected ElectroCo signing secret", exception.Message);
        Assert.DoesNotContain("local-electroco-v2-development-secret", exception.Message);
    }

    [Fact]
    public void Default_callback_handoff_is_registered()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["DOTNET_ENVIRONMENT"] = "Development",
            ["BillerIntegration:ElectroCo:BaseUrl"] = "http://electroco-mock:5101",
            ["BillerIntegration:ElectroCo:SigningSecret"] = "registration-test-electroco-signing-secret-32bytes",
            ["BillerIntegration:AquaCo:BaseUrl"] = "http://aquaco-mock:5102",
            ["BillerIntegration:TopUpNet:BaseUrl"] = "http://topupnet-mock:5103",
            ["BillerIntegration:TopUpNet:CallbackUrl"] = "http://paylink-api:8080/api/biller-callbacks/topupnet",
            ["BillerIntegration:TopUpNet:CallbackSecret"] = "test-secret"
        }).Build();
        var services = new ServiceCollection();
        services.AddBillerIntegration(configuration);

        var registration = Assert.Single(
            services,
            descriptor => descriptor.ServiceType == typeof(ITopUpNetCallbackHandoff));
        Assert.Equal(typeof(TopUpNetCallbackHandoff), registration.ImplementationType);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("local-topupnet-mock-secret")]
    public void Production_requires_a_non_development_callback_secret(string? secret)
    {
        var values = new Dictionary<string, string?>
        {
            ["DOTNET_ENVIRONMENT"] = "Production",
            ["BillerIntegration:TopUpNet:CallbackSecret"] = secret
        };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection();

        var exception = Assert.Throws<InvalidOperationException>(() =>
            services.AddBillerIntegration(configuration));

        Assert.Contains("Production requires a non-empty externally configured value", exception.Message);
        Assert.DoesNotContain("local-topupnet-mock-secret", exception.Message);
    }

    [Theory]
    [InlineData("short")]
    [InlineData("1234567890123456789012345678901")]
    public void Production_rejects_short_callback_hmac_secrets(string secret)
    {
        var configuration = CreateProductionConfiguration(secret);

        var exception = Assert.Throws<InvalidOperationException>(() =>
            new ServiceCollection().AddBillerIntegration(configuration));

        Assert.Contains("at least 32 UTF-8 bytes", exception.Message);
        Assert.DoesNotContain(secret, exception.Message);
    }

    [Fact]
    public void Production_accepts_callback_hmac_secret_of_at_least_32_utf8_bytes()
    {
        const string callbackSecret = "b9f1d7f44d2145ccb9f1d7f44d2145cc";
        var configuration = CreateProductionConfiguration(callbackSecret);

        new ServiceCollection().AddBillerIntegration(configuration);
    }

    private static IConfiguration CreateProductionConfiguration(string callbackSecret) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["DOTNET_ENVIRONMENT"] = "Production",
            ["BillerIntegration:TopUpNet:CallbackSecret"] = callbackSecret,
            ["BillerIntegration:ElectroCo:BaseUrl"] = "https://electroco.test",
            ["BillerIntegration:ElectroCo:SigningSecret"] = "production-test-electroco-signing-secret-32bytes",
            ["BillerIntegration:AquaCo:BaseUrl"] = "https://aquaco.test",
            ["BillerIntegration:TopUpNet:BaseUrl"] = "https://topupnet.test",
            ["BillerIntegration:TopUpNet:CallbackUrl"] = "https://paylink.test/api/biller-callbacks/topupnet"
        }).Build();
}
