using PayLink.Api.Modules.BillerIntegration.Application.DTOs;

namespace PayLink.Api.Modules.BillerIntegration.Application.Interfaces;

public interface IBillerAdapter
{
    string AdapterKey { get; }

    Task<BillerInquiryResultDto> InquireAsync(
        BillerInquiryRequestDto request,
        CancellationToken cancellationToken = default);

    Task<BillerPaymentResultDto> SubmitPaymentAsync(
        BillerPaymentRequestDto request,
        CancellationToken cancellationToken = default);
}
