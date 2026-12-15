using PayLink.Api.Modules.FeesAndCommissions.Domain;

namespace PayLink.Api.Modules.FeesAndCommissions.Application.DTOs;

public sealed record FeeCalculationRequest(
    Guid ServiceId,
    decimal PaymentAmount);

public sealed record FeeCalculationResult(
    Guid ServiceId,
    decimal PaymentAmount,
    decimal Fee,
    string Currency,
    Guid FeeRuleId,
    Guid? PromotionId);

public sealed record FeeQuoteResult(
    Guid ServiceId,
    decimal PaymentAmount,
    decimal Fee,
    string Currency,
    Guid FeeRuleId,
    Guid? PromotionId,
    DateTime QuotedAtUtc);

public sealed record UpdateFeeRuleRequest(
    Guid FeeRuleId,
    Guid ActorUserId,
    FeeRuleType Type,
    decimal Value,
    decimal MinimumFee,
    string Tiers,
    string Reason);

public sealed record FeeRuleProvisioningRequest(
    Guid ServiceId,
    FeeRuleType Type,
    decimal Value,
    decimal MinimumFee,
    string Tiers);

public sealed record CreateFeeRuleRequest(
    Guid ServiceId,
    Guid ActorUserId,
    FeeRuleType Type,
    decimal Value,
    decimal MinimumFee,
    string Tiers,
    string Reason);

public sealed record FeeRuleDto(
    Guid FeeRuleId,
    Guid ServiceId,
    FeeRuleType Type,
    decimal Value,
    decimal MinimumFee,
    string Tiers);

public sealed record AgentCommissionResult(
    Guid PaymentId,
    Guid AgentId,
    decimal Fee,
    decimal Commission,
    Guid? LedgerEntryId);

public sealed record PromotionDto(
    Guid PromotionId,
    Guid BillerId,
    DateOnly StartDate,
    DateOnly EndDate);

public sealed record CreatePromotionRequest(
    Guid BillerId,
    Guid ActorUserId,
    DateOnly StartDate,
    DateOnly EndDate,
    string Reason);

public sealed record UpdatePromotionRequest(
    Guid PromotionId,
    Guid ActorUserId,
    DateOnly StartDate,
    DateOnly EndDate,
    string Reason);
