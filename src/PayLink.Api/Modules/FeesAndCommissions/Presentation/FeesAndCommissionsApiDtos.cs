using System.ComponentModel.DataAnnotations;

namespace PayLink.Api.Modules.FeesAndCommissions.Presentation;

/// <summary>Input for calculating an authenticated fee quote.</summary>
public sealed record FeeQuoteApiRequest
{
    /// <summary>Existing biller service identifier.</summary>
    public required Guid ServiceId { get; init; }

    /// <summary>Positive payment amount, with at most two fractional digits.</summary>
    public required decimal PaymentAmount { get; init; }
}

/// <summary>Input for updating an existing fee rule.</summary>
public sealed record UpdateFeeRuleApiRequest
{
    /// <summary>Fee calculation type: Fixed, Percentage, or Tiered. Promotions use persisted date periods.</summary>
    [Required]
    public required string Type { get; init; }

    /// <summary>Configured fee value, interpreted according to the rule type.</summary>
    public required decimal Value { get; init; }

    /// <summary>Minimum fee for percentage rules; zero for other supported rules.</summary>
    public required decimal MinimumFee { get; init; }

    /// <summary>JSON tier definitions; use an empty JSON array when tiers are not applicable.</summary>
    [Required]
    public required string Tiers { get; init; }

    /// <summary>Reason recorded in the administrator audit log.</summary>
    [Required]
    public required string Reason { get; init; }
}

/// <summary>Fee calculation quote returned to the caller.</summary>
public sealed record FeeQuoteApiResponse(
    Guid ServiceId,
    decimal PaymentAmount,
    decimal Fee,
    string Currency,
    Guid FeeRuleId,
    Guid? PromotionId,
    DateTimeOffset QuotedAtUtc);

/// <summary>Persisted fee rule returned after an administrator update.</summary>
public sealed record FeeRuleApiResponse(
    Guid FeeRuleId,
    Guid ServiceId,
    string Type,
    decimal Value,
    decimal MinimumFee,
    string Tiers);

/// <summary>Input for creating a fee rule for an existing active service.</summary>
public sealed record CreateFeeRuleApiRequest
{
    /// <summary>Existing biller service identifier.</summary>
    public required Guid ServiceId { get; init; }

    /// <summary>Fee calculation type: Fixed, Percentage, or Tiered.</summary>
    [Required]
    public required string Type { get; init; }

    /// <summary>Configured fee value, interpreted according to the rule type.</summary>
    public required decimal Value { get; init; }

    /// <summary>Minimum fee for percentage rules; zero for other supported rules.</summary>
    public required decimal MinimumFee { get; init; }

    /// <summary>JSON tier definitions; use an empty JSON array when not applicable.</summary>
    [Required]
    public required string Tiers { get; init; }

    /// <summary>Reason recorded in the administrator audit log.</summary>
    [Required]
    public required string Reason { get; init; }
}

/// <summary>Request body for creating a biller promotion period.</summary>
public sealed record CreatePromotionApiRequest
{
    /// <summary>Existing biller identifier.</summary>
    public required Guid BillerId { get; init; }

    /// <summary>Inclusive first day of the zero-fee period.</summary>
    public required DateOnly StartDate { get; init; }

    /// <summary>Inclusive final day of the zero-fee period.</summary>
    public required DateOnly EndDate { get; init; }

    /// <summary>Reason recorded in the administrator audit log.</summary>
    [Required]
    public required string Reason { get; init; }
}

/// <summary>Request body for changing a promotion's inclusive date period.</summary>
public sealed record UpdatePromotionApiRequest
{
    /// <summary>Inclusive first day of the zero-fee period.</summary>
    public required DateOnly StartDate { get; init; }

    /// <summary>Inclusive final day of the zero-fee period.</summary>
    public required DateOnly EndDate { get; init; }

    /// <summary>Reason recorded in the administrator audit log.</summary>
    [Required]
    public required string Reason { get; init; }
}

/// <summary>Persisted biller promotion period.</summary>
public sealed record PromotionApiResponse(
    Guid PromotionId,
    Guid BillerId,
    DateOnly StartDate,
    DateOnly EndDate);
