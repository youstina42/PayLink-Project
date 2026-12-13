using PayLink.Api.Modules.BillerIntegration.Application.DTOs;
using PayLink.Api.Modules.BillerIntegration.Application.Interfaces;
using PayLink.Api.Modules.BillerIntegration.Infrastructure.Adapters;
using PayLink.Api.Modules.Payments.Application.DTOs;
using IntegrationBillerAdapter = PayLink.Api.Modules.BillerIntegration.Application.Interfaces.IBillerAdapter;

namespace PayLink.Tests.BillerIntegration.Unit;

public sealed class PaymentBillerAdapterTests
{
    [Fact]
    public async Task Routes_to_live_adapter_with_stable_reference_and_preserves_cancellation()
    {
        var liveAdapter = new StubBillerAdapter(
            "topupnet",
            new BillerPaymentResultDto(
                BillerPaymentOutcome.Accepted,
                "provider-123",
                null,
                null));
        var adapter = new PaymentBillerAdapter(new StubAdapterFactory(liveAdapter));
        using var cancellation = new CancellationTokenSource();
        var request = new BillerDispatchRequest(
            Guid.NewGuid(),
            "PL-STABLE-REFERENCE",
            Guid.NewGuid(),
            "topupnet",
            125m,
            130m,
            "EGP",
            new Dictionary<string, string> { ["phoneNumber"] = "01000000000" });

        var result = await adapter.SendAsync(request, cancellation.Token);

        Assert.True(adapter.CanHandle("topupnet"));
        Assert.False(adapter.CanHandle("unconfigured"));
        Assert.Equal("PL-STABLE-REFERENCE", liveAdapter.LastRequest!.ClientReference);
        Assert.Equal(request.ServiceId, liveAdapter.LastRequest.ServiceId);
        Assert.Equal(request.Amount, liveAdapter.LastRequest.Amount);
        Assert.Equal(request.Currency, liveAdapter.LastRequest.Currency);
        Assert.Equal(request.Inputs, liveAdapter.LastRequest.CustomerInputs);
        Assert.Equal(cancellation.Token, liveAdapter.LastCancellationToken);
        Assert.Equal(BillerDispatchStatus.Pending, result.Status);
    }

    [Theory]
    [InlineData(BillerPaymentOutcome.Succeeded, BillerDispatchStatus.Succeeded)]
    [InlineData(BillerPaymentOutcome.Failed, BillerDispatchStatus.Failed)]
    [InlineData(BillerPaymentOutcome.Unknown, BillerDispatchStatus.Unknown)]
    public async Task Maps_live_biller_outcomes_to_payment_pipeline(
        BillerPaymentOutcome providerOutcome,
        BillerDispatchStatus expectedStatus)
    {
        var liveAdapter = new StubBillerAdapter(
            "electroco",
            new BillerPaymentResultDto(
                providerOutcome,
                "provider-456",
                "PROVIDER_RESULT",
                "Provider response"));
        var adapter = new PaymentBillerAdapter(new StubAdapterFactory(liveAdapter));

        var result = await adapter.SendAsync(NewRequest("electroco"));

        Assert.Equal(expectedStatus, result.Status);
        Assert.Equal("Provider response", result.Message);
        if (providerOutcome == BillerPaymentOutcome.Succeeded)
        {
            Assert.Equal("provider-456", result.ProviderReference);
            Assert.Null(result.ErrorCode);
        }
        else
        {
            Assert.Equal("PROVIDER_RESULT", result.ErrorCode);
        }
    }

    private static BillerDispatchRequest NewRequest(string adapterKey) =>
        new(
            Guid.NewGuid(),
            "PL-REFERENCE",
            Guid.NewGuid(),
            adapterKey,
            50m,
            52m,
            "EGP",
            new Dictionary<string, string>());

    private sealed class StubAdapterFactory(IntegrationBillerAdapter adapter) : IBillerAdapterFactory
    {
        public bool TryGetAdapter(string adapterKey, out IntegrationBillerAdapter? found)
        {
            found = string.Equals(adapterKey, adapter.AdapterKey, StringComparison.Ordinal)
                ? adapter
                : null;
            return found is not null;
        }

        public IntegrationBillerAdapter GetAdapter(string adapterKey) =>
            TryGetAdapter(adapterKey, out var found)
                ? found!
                : throw new KeyNotFoundException();
    }

    private sealed class StubBillerAdapter(
        string adapterKey,
        BillerPaymentResultDto result) : IntegrationBillerAdapter
    {
        public string AdapterKey => adapterKey;

        public BillerPaymentRequestDto? LastRequest { get; private set; }

        public CancellationToken LastCancellationToken { get; private set; }

        public Task<BillerInquiryResultDto> InquireAsync(
            BillerInquiryRequestDto request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<BillerPaymentResultDto> SubmitPaymentAsync(
            BillerPaymentRequestDto request,
            CancellationToken cancellationToken = default)
        {
            LastRequest = request;
            LastCancellationToken = cancellationToken;
            return Task.FromResult(result);
        }
    }
}
