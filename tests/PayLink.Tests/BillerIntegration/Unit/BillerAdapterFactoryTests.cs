using PayLink.Api.Modules.BillerIntegration.Application.DTOs;
using PayLink.Api.Modules.BillerIntegration.Application.Interfaces;
using PayLink.Api.Modules.BillerIntegration.Infrastructure.Adapters;

namespace PayLink.Tests.BillerIntegration.Unit;

public sealed class BillerAdapterFactoryTests
{
    [Fact]
    public void Get_adapter_returns_the_registered_adapter()
    {
        var adapter = new FakeBillerAdapter("electroco");
        var factory = new BillerAdapterFactory([adapter]);

        Assert.Same(adapter, factory.GetAdapter("electroco"));
    }

    [Fact]
    public void Get_adapter_resolves_multiple_adapters_by_exact_key()
    {
        var firstAdapter = new FakeBillerAdapter("electroco");
        var secondAdapter = new FakeBillerAdapter("aquaco");
        var factory = new BillerAdapterFactory([firstAdapter, secondAdapter]);

        Assert.Same(firstAdapter, factory.GetAdapter("electroco"));
        Assert.Same(secondAdapter, factory.GetAdapter("aquaco"));
    }

    [Fact]
    public void Get_adapter_resolves_adapter_keys_case_insensitively_and_ignores_surrounding_whitespace()
    {
        var adapter = new FakeBillerAdapter("electroco");
        var factory = new BillerAdapterFactory([adapter]);

        Assert.Same(adapter, factory.GetAdapter("ELECTROCO"));
        Assert.Same(adapter, factory.GetAdapter(" ElectroCo "));
        Assert.True(factory.TryGetAdapter("ELECTROCO", out var resolved));
        Assert.Same(adapter, resolved);
    }

    [Fact]
    public void Get_adapter_throws_for_an_unknown_key()
    {
        var factory = new BillerAdapterFactory([new FakeBillerAdapter("electroco")]);

        var exception = Assert.Throws<KeyNotFoundException>(() => factory.GetAdapter("unknown"));

        Assert.Contains("unknown", exception.Message);
    }

    [Fact]
    public void Constructor_rejects_duplicate_adapter_keys_including_case_insensitive_duplicates()
    {
        var adapters = new[]
        {
            new FakeBillerAdapter("electroco"),
            new FakeBillerAdapter("ELECTROCO")
        };

        var exception = Assert.Throws<InvalidOperationException>(() =>
            new BillerAdapterFactory(adapters));

        Assert.Contains("ELECTROCO", exception.Message);
    }

    private sealed class FakeBillerAdapter(string adapterKey) : IBillerProviderAdapter
    {
        public string AdapterKey { get; } = adapterKey;

        public Task<BillerInquiryResultDto> InquireAsync(
            BillerInquiryRequestDto request,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new BillerInquiryResultDto(
                true, 0m, "EGP", null, null, null));

        public Task<BillerPaymentResultDto> SubmitPaymentAsync(
            BillerPaymentRequestDto request,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new BillerPaymentResultDto(
                BillerPaymentOutcome.Unknown, null, null, null));
    }
}
