using PayLink.Api.Modules.Payments.Application.DTOs;

namespace PayLink.Api.Modules.Payments.Application.Interfaces;

/// <summary>
/// The payment lifecycle entry point (Person 3, Task 1).
/// Only the API surface needed by the idempotency feature is declared for now.
/// </summary>
public interface IPaymentProcessingService
{
    Task<CreatePaymentOutcome> CreatePaymentAsync(
        CreatePaymentRequest request,
        CancellationToken cancellationToken = default);
}
