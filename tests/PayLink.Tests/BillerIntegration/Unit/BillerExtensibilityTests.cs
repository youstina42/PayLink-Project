using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PayLink.Api.Modules.BillerIntegration.Application.DTOs;
using PayLink.Api.Modules.BillerIntegration.Application.Interfaces;
using PayLink.Api.Modules.BillerIntegration.DependencyInjection;
using PayLink.Api.Modules.BillerIntegration.Infrastructure.Adapters;
using PayLink.Api.Modules.Payments.Application.DTOs;
using IntegrationBillerAdapter = PayLink.Api.Modules.BillerIntegration.Application.Interfaces.IBillerAdapter;

namespace PayLink.Tests.BillerIntegration.Unit;

public sealed class BillerExtensibilityTests
{
    [Fact]
    public async Task New_biller_integration_and_configuration_are_routed_without_existing_module_changes()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["DOTNET_ENVIRONMENT"] = "Development",
                ["BillerIntegration:ElectroCo:BaseUrl"] = "http://electroco.test",
                ["BillerIntegration:ElectroCo:SigningSecret"] = "northstar-test-electroco-secret-2026",
                ["BillerIntegration:AquaCo:BaseUrl"] = "http://aquaco.test",
                ["BillerIntegration:TopUpNet:BaseUrl"] = "http://topupnet.test",
                ["BillerIntegration:TopUpNet:CallbackUrl"] = "http://paylink.test/callback",
                ["BillerIntegration:Northstar:BaseUrl"] = "http://northstar.test"
            })
            .Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddBillerIntegration(configuration);

        // This is the only registration a separately developed biller integration adds.
        services.AddScoped<NorthstarAdapter>();
        services.AddScoped<IntegrationBillerAdapter>(
            provider => provider.GetRequiredService<NorthstarAdapter>());

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var factory = scope.ServiceProvider.GetRequiredService<IBillerAdapterFactory>();
        var northstar = scope.ServiceProvider.GetRequiredService<NorthstarAdapter>();
        var paymentAdapter = new PaymentBillerAdapter(factory);

        Assert.Same(northstar, factory.GetAdapter("northstar"));
        Assert.Equal("http://northstar.test", northstar.ConfiguredBaseUrl);
        Assert.True(paymentAdapter.CanHandle("northstar"));

        var result = await paymentAdapter.SendAsync(new BillerDispatchRequest(
            Guid.NewGuid(),
            "PL-NORTHSTAR-REFERENCE",
            Guid.NewGuid(),
            "northstar",
            25m,
            27m,
            "EGP",
            new Dictionary<string, string>()));

        Assert.Equal(BillerDispatchStatus.Succeeded, result.Status);
        Assert.Equal("northstar-provider-reference", result.ProviderReference);
        Assert.Equal("PL-NORTHSTAR-REFERENCE", northstar.LastClientReference);
    }

    private sealed class NorthstarAdapter(IConfiguration configuration) : IntegrationBillerAdapter
    {
        public string AdapterKey => "northstar";

        public string ConfiguredBaseUrl =>
            configuration["BillerIntegration:Northstar:BaseUrl"]!;

        public string? LastClientReference { get; private set; }

        public Task<BillerInquiryResultDto> InquireAsync(
            BillerInquiryRequestDto request,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new BillerInquiryResultDto(
                true,
                25m,
                "EGP",
                "northstar-inquiry-reference",
                null,
                null));

        public Task<BillerPaymentResultDto> SubmitPaymentAsync(
            BillerPaymentRequestDto request,
            CancellationToken cancellationToken = default)
        {
            LastClientReference = request.ClientReference;
            return Task.FromResult(new BillerPaymentResultDto(
                BillerPaymentOutcome.Succeeded,
                "northstar-provider-reference",
                null,
                null));
        }
    }
}
