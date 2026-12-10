namespace PayLink.Api.Modules.Payments.Application.DTOs;

/// <summary>
/// A request from a customer (or API client) to start a payment.
/// The <see cref="IdempotencyKey"/> identifies the logical request: sending the
/// same key again must return the original result instead of charging twice.
///
/// A payment is either inquiry based (bill payments) or direct (for example a
/// mobile top-up). When <see cref="InquiryId"/> is supplied, the biller inputs are
/// read from the persisted inquiry; <see cref="BillerInputs"/> then only has to
/// confirm them. For direct payments <see cref="BillerInputs"/> carries the inputs
/// (for example a phone number) and is what makes the request identity unique.
/// </summary>
public sealed record CreatePaymentRequest(
    Guid CustomerId,
    Guid ServiceId,
    decimal Amount,
    string IdempotencyKey,
    Guid? AgentId = null,
    Guid? InquiryId = null,
    IReadOnlyDictionary<string, string>? BillerInputs = null);

/// <summary>
/// The immutable result of a payment request as returned to the caller.
/// Equality of two <see cref="PaymentResult"/> values means the caller received
/// exactly the same payment, reference and amounts.
/// </summary>
public sealed record PaymentResult(
    Guid PaymentId,
    string Reference,
    string State,
    decimal Amount,
    decimal Fee,
    decimal Total);

/// <summary>
/// Wraps the payment result with whether this call replayed an earlier request.
/// <see cref="IsReplay"/> is false for the request that created the payment and
/// true for every subsequent request carrying the same idempotency key.
/// </summary>
public sealed record CreatePaymentOutcome(
    PaymentResult Payment,
    bool IsReplay);
