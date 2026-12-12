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
            ["BillerIntegration:ElectroCo:BaseUrl"] = "http://electroco-mock:5101",
            ["BillerIntegration:AquaCo:BaseUrl"] = "http://aquaco-mock:5102",
            ["BillerIntegration:TopUpNet:BaseUrl"] = "http://topupnet-mock:5103",
            ["BillerIntegration:TopUpNet:CallbackUrl"] = "http://paylink-api:8080/api/biller-callbacks/topupnet",
            ["BillerIntegration:TopUpNet:CallbackSecret"] = "test-secret"
        }).Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddSingleton<TimeProvider>(TimeProvider.System);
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
        services.AddBillerIntegration(configuration);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var exception = Assert.Throws<InvalidOperationException>(() =>
            scope.ServiceProvider.GetRequiredService<IBillerAdapterFactory>());

        Assert.Contains("BillerIntegration:ElectroCo:BaseUrl", exception.Message);
    }

    [Fact]
    public async Task Default_callback_handoff_is_registered_and_fails_closed()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["DOTNET_ENVIRONMENT"] = "Development",
            ["BillerIntegration:ElectroCo:BaseUrl"] = "http://electroco-mock:5101",
            ["BillerIntegration:AquaCo:BaseUrl"] = "http://aquaco-mock:5102",
            ["BillerIntegration:TopUpNet:BaseUrl"] = "http://topupnet-mock:5103",
            ["BillerIntegration:TopUpNet:CallbackUrl"] = "http://paylink-api:8080/api/biller-callbacks/topupnet",
            ["BillerIntegration:TopUpNet:CallbackSecret"] = "test-secret"
        }).Build();
        var services = new ServiceCollection();
        services.AddBillerIntegration(configuration);

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var handoff = scope.ServiceProvider.GetRequiredService<ITopUpNetCallbackHandoff>();
        var callback = new NormalizedBillerCallback(
            "event-1",
            "client-1",
            "provider-1",
            NormalizedBillerCallbackOutcome.Succeeded,
            null,
            null,
            DateTimeOffset.UtcNow);

        Assert.IsType<UnavailableTopUpNetCallbackHandoff>(handoff);
        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await handoff.HandoffAsync(callback));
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
}
