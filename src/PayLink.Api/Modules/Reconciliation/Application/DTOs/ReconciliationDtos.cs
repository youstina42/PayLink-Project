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
    bool Resolved,
    Guid? ResolvedByUserId = null,
    DateTime? ResolvedAt = null,
    string? ResolutionDecision = null,
    string? ResolutionReason = null);

public sealed record ReconciliationDifferenceDetailResponse(
    Guid Id,
    Guid ReportId,
    Guid SettlementFileId,
    Guid BillerId,
    DateOnly ReportDate,
    Guid? PaymentId,
    string Reference,
    string DifferenceType,
    string SettlementStatus,
    string PayLinkStatus,
    decimal? SettlementAmount,
    decimal? PayLinkAmount,
    string Details,
    string? EvidenceJson,
    bool Resolved,
    Guid? ResolvedByUserId,
    DateTime? ResolvedAt,
    string? ResolutionDecision,
    string? ResolutionReason);

public sealed record ReconciliationReportResponse(
    Guid Id,
    Guid SettlementFileId,
    DateOnly ReportDate,
    DateTime GeneratedAt,
    int TotalSettlementRecords,
    int MatchedRecords,
    int DifferenceCount,
    bool NoDifferences,
    IReadOnlyList<ReconciliationDifferenceResponse> Differences,
    Guid? BillerId = null,
    int RevisionNumber = 1,
    bool IsAuthoritativeFinal = false,
    int ResolvedUnknownCount = 0,
    bool IsProcessed = true);

public sealed record ReconciliationReportSummaryResponse(
    Guid Id,
    Guid SettlementFileId,
    Guid BillerId,
    string BillerCode,
    string BillerName,
    DateOnly ReportDate,
    DateTime GeneratedAt,
    int RevisionNumber,
    bool IsAuthoritativeFinal,
    int TotalSettlementRecords,
    int MatchedRecords,
    int ResolvedUnknownCount,
    int DifferenceCount,
    int OpenDifferenceCount,
    bool NoDifferences,
    bool IsProcessed = true);

public sealed record PagedResult<T>(
    IReadOnlyList<T> Items,
    int Page,
    int PageSize,
    int TotalCount);

public sealed record ImportSettlementResult(
    Guid SettlementFileId,
    Guid ReportId,
    int TotalRecords,
    int MatchedRecords,
    int DifferenceCount,
    bool IsDuplicateReplay = false,
    int RevisionNumber = 1,
    int ResolvedUnknownCount = 0,
    bool ReconciliationProcessed = true,
    bool ProcessingComplete = true);

public sealed record ResolveDifferenceRequest(
    string Reason,
    string? Decision = null);

public sealed record ReconciliationReportQuery(
    Guid? BillerId = null,
    DateOnly? FromDate = null,
    DateOnly? ToDate = null,
    bool? HasDifferences = null,
    int Page = 1,
    int PageSize = 20);

public sealed record ReconciliationDifferenceQuery(
    bool? Resolved = null,
    string? DifferenceType = null,
    int Page = 1,
    int PageSize = 50);

public sealed record DailyReconciliationRunSummary(
    DateOnly ReportDate,
    int BillersChecked,
    int ReportsGenerated,
    int FilesUnavailable,
    int Failures);

public sealed class SettlementFileTooLargeException(string message) : Exception(message);

public sealed class ReconciliationConflictException(string message) : Exception(message);
