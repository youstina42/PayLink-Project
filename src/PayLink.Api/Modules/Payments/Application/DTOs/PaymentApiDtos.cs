namespace PayLink.Api.Modules.Payments.Application.DTOs;

public sealed record CreateBillInquiryRequest(
    Guid CustomerId,
    Guid ServiceId,
    IReadOnlyDictionary<string, string> Inputs);

public sealed record BillInquiryResult(
    Guid InquiryId,
    Guid CustomerId,
    Guid ServiceId,
    decimal AmountDue,
    decimal Fee,
    decimal Total,
    string Currency,
    string? ProviderReference,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset ExpiresAtUtc);

public sealed record PaymentApiResponse(
    Guid PaymentId,
    string Reference,
    Guid CustomerId,
    Guid? AgentId,
    Guid ServiceId,
    Guid? InquiryId,
    decimal Amount,
    decimal Fee,
    decimal Total,
    string State,
    string? ProviderReference,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    IReadOnlyList<PaymentHistoryApiResponse> History,
    IReadOnlyList<PaymentLedgerApiResponse> Ledger);

public sealed record PaymentHistoryApiResponse(
    string FromState,
    string ToState,
    DateTimeOffset AtUtc,
    string? BillerResponse,
    string? ErrorCode);

public sealed record PaymentLedgerApiResponse(
    string Type,
    decimal Amount,
    string Currency,
    string Reason,
    DateTimeOffset AtUtc);
