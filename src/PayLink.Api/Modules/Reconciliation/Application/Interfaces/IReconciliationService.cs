using PayLink.Api.Modules.Reconciliation.Application.DTOs;

namespace PayLink.Api.Modules.Reconciliation.Application.Interfaces;

public interface IReconciliationService
{
    Task<ImportSettlementResult> ImportAsync(
        Guid billerId,
        DateOnly fileDate,
        Stream csvStream,
        CancellationToken cancellationToken = default);

    Task<ReconciliationReportResponse?> GetReportAsync(
        Guid reportId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ReconciliationDifferenceResponse>>
        GetOpenDifferencesAsync(
            CancellationToken cancellationToken = default);

    Task<bool> ResolveDifferenceAsync(
        Guid differenceId,
        CancellationToken cancellationToken = default);
}
