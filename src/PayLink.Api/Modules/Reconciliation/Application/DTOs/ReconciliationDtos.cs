namespace PayLink.Api.Modules.Reconciliation.Application.DTOs;

public sealed record ReconciliationDifferenceResponse(
    Guid Id,
    Guid? PaymentId,
    string Reference,
    string DifferenceType,
    string SettlementStatus,
    string PayLinkStatus,
    decimal? SettlementAmount,
    decimal? PayLinkAmount,
    string Details,
    bool Resolved);

public sealed record ReconciliationReportResponse(
    Guid Id,
    Guid SettlementFileId,
    DateOnly ReportDate,
    DateTime GeneratedAt,
    int TotalSettlementRecords,
    int MatchedRecords,
    int DifferenceCount,
    bool NoDifferences,
    IReadOnlyList<ReconciliationDifferenceResponse> Differences);

public sealed record ImportSettlementResult(
    Guid SettlementFileId,
    Guid ReportId,
    int TotalRecords,
    int MatchedRecords,
    int DifferenceCount);
