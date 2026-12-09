using PayLink.Api.Modules.FeesAndCommissions.Domain;

namespace PayLink.Api.Modules.FeesAndCommissions.Application.DTOs;

public sealed record FeeCalculationRequest(
    Guid ServiceId,
    decimal PaymentAmount,
    DateTime AtUtc);

public sealed record FeeCalculationResult(
    Guid ServiceId,
    decimal PaymentAmount,
    decimal Fee,
    string Currency,
    Guid FeeRuleId,
    Guid? PromotionId);

public sealed record UpdateFeeRuleRequest(
    Guid FeeRuleId,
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
