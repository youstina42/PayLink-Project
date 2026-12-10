using PayLink.Api.Data;
using PayLink.Api.Modules.Payments.Application.DTOs;
using PayLink.Api.Modules.Payments.Application.Interfaces;

namespace PayLink.Api.Modules.Payments.Application.Services;

/// <summary>
/// TDD RED phase: this class exists only so the idempotency tests compile.
/// The constructor shows the intended seams (the idempotency store and the
/// payment execution pipeline) but every behaviour is deliberately unimplemented.
///
/// Responsibility split approved for the GREEN step:
///   - this service owns the idempotency key, payment creation and the replay path;
///   - <see cref="IPaymentExecutionPipeline"/> owns all fraud, fee, wallet and
///     biller work and is invoked exactly once per new payment.
/// </summary>
public sealed class PaymentProcessingService : IPaymentProcessingService
{
    private readonly PayLinkDbContext _dbContext;
    private readonly IPaymentExecutionPipeline _executionPipeline;

    public PaymentProcessingService(
        PayLinkDbContext dbContext,
        IPaymentExecutionPipeline executionPipeline)
    {
        _dbContext = dbContext;
        _executionPipeline = executionPipeline;
    }

    public Task<CreatePaymentOutcome> CreatePaymentAsync(
        CreatePaymentRequest request,
        CancellationToken cancellationToken = default)
    {
        _ = _dbContext;
        _ = _executionPipeline;
        throw new NotImplementedException(
            "CreatePaymentAsync is not implemented yet (US-20 idempotent payment handling).");
    }
}
