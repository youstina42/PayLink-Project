using PayLink.Api.Modules.BillerIntegration.Application.DTOs;
using PayLink.Api.Modules.BillerIntegration.Application.Interfaces;
using PayLink.Api.Modules.Payments.Application.DTOs;
using PayLink.Api.Modules.Payments.Application.Interfaces;
using IntegrationBillerAdapter = PayLink.Api.Modules.BillerIntegration.Application.Interfaces.IBillerAdapter;

namespace PayLink.Api.Modules.BillerIntegration.Infrastructure.Adapters;

public sealed class PaymentBillerAdapter(IBillerAdapterFactory adapterFactory)
    : PayLink.Api.Modules.Payments.Application.Interfaces.IBillerAdapter
{
    public bool CanHandle(string adapterKey) =>
        adapterFactory.TryGetAdapter(adapterKey, out _);

    public async Task<BillerDispatchResult> SendAsync(
        BillerDispatchRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        IntegrationBillerAdapter adapter = adapterFactory.GetAdapter(request.AdapterKey);
        var result = await adapter.SubmitPaymentAsync(
            new BillerPaymentRequestDto(
                request.ServiceId,
                request.Reference,
                request.Amount,
                request.Currency,
                request.Inputs,
                request.ProviderReference),
            cancellationToken);

        return MapResult(result);
    }

    public async Task<BillerDispatchResult> QueryStatusAsync(
        BillerDispatchRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        IntegrationBillerAdapter adapter = adapterFactory.GetAdapter(request.AdapterKey);
        var result = await adapter.QueryPaymentStatusAsync(
            new BillerPaymentStatusRequestDto(
                request.ServiceId,
                request.Reference,
                request.Inputs,
                request.ProviderReference),
            cancellationToken);

        return MapResult(result);
    }

    private static BillerDispatchResult MapResult(BillerPaymentResultDto result) =>
        result.Outcome switch
        {
            BillerPaymentOutcome.Succeeded =>
                BillerDispatchResult.Succeeded(result.ProviderReference, result.ErrorMessage),
            BillerPaymentOutcome.Failed =>
                BillerDispatchResult.Failed(
                    result.ErrorCode ?? "BILLER_REFUSED",
                    result.ErrorMessage ?? "The biller refused the payment."),
            BillerPaymentOutcome.Accepted =>
                BillerDispatchResult.Pending(result.ErrorMessage, result.ProviderReference),
            BillerPaymentOutcome.Unknown =>
                BillerDispatchResult.Unknown(
                    result.ErrorCode ?? "BILLER_UNKNOWN",
                    result.ErrorMessage ?? "The biller outcome could not be confirmed."),
            _ => throw new ArgumentOutOfRangeException(
                nameof(result),
                result.Outcome,
                "The biller returned an unsupported payment outcome.")
        };
}
