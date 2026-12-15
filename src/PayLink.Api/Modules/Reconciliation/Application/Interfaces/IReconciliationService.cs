using PayLink.Api.Modules.Reconciliation.Application.DTOs;

namespace PayLink.Api.Modules.Reconciliation.Application.Interfaces;

public interface IReconciliationService
{
    Task<ImportSettlementResult> ImportAsync(
        Guid billerId,
        DateOnly fileDate,
        Stream csvStream,
        CancellationToken cancellationToken = default);

    Task<ImportSettlementResult> ImportAsync(
        Guid billerId,
        DateOnly fileDate,
        Stream csvStream,
        bool isAuthoritativeFinal,
        Guid? actorUserId = null,
        CancellationToken cancellationToken = default);

    Task<ReconciliationReportResponse?> GetReportAsync(
        Guid reportId,
        CancellationToken cancellationToken = default);

    Task<PagedResult<ReconciliationReportSummaryResponse>> ListReportsAsync(
        ReconciliationReportQuery query,
        CancellationToken cancellationToken = default);

    Task<PagedResult<ReconciliationDifferenceResponse>?> ListReportDifferencesAsync(
        Guid reportId,
        ReconciliationDifferenceQuery query,
        CancellationToken cancellationToken = default);

    Task<ReconciliationDifferenceDetailResponse?> GetDifferenceByIdAsync(
        Guid differenceId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ReconciliationDifferenceResponse>> GetOpenDifferencesAsync(
        CancellationToken cancellationToken = default);

    Task<ReconciliationDifferenceDetailResponse?> ResolveDifferenceAsync(
        Guid differenceId,
        Guid actorUserId,
        ResolveDifferenceRequest request,
        CancellationToken cancellationToken = default);
}
