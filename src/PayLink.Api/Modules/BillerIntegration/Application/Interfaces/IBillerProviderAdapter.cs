using PayLink.Api.Modules.BillerIntegration.Application.DTOs;

namespace PayLink.Api.Modules.BillerIntegration.Application.Interfaces;

public interface IBillerProviderAdapter
{
    string AdapterKey { get; }

    Task<BillerInquiryResultDto> InquireAsync(
        BillerInquiryRequestDto request,
        CancellationToken cancellationToken = default);

    Task<BillerPaymentResultDto> SubmitPaymentAsync(
        BillerPaymentRequestDto request,
        CancellationToken cancellationToken = default);

    Task<BillerPaymentResultDto> QueryPaymentStatusAsync(
        BillerPaymentStatusRequestDto request,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new BillerPaymentResultDto(
            BillerPaymentOutcome.Unknown,
            request.ProviderReference,
            "STATUS_QUERY_NOT_SUPPORTED",
            "This biller adapter does not support payment status queries."));
}
