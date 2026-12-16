using Microsoft.EntityFrameworkCore;
using PayLink.Api.Data;

namespace PayLink.Api.Modules.Reports.Application;

public sealed class DailyTotalsReportService(PayLinkDbContext dbContext)
{
    public async Task<DailyTotalsReport> GetAsync(
        Guid actorUserId,
        DateOnly date,
        CancellationToken cancellationToken)
    {
        if (actorUserId == Guid.Empty)
        {
            throw new UnauthorizedAccessException("An authenticated administrator is required.");
        }

        var isAdministrator = await dbContext.Users
            .AsNoTracking()
            .AnyAsync(
                user => user.Id == actorUserId &&
                        user.Role == "Admin",
                cancellationToken);
        if (!isAdministrator)
        {
            throw new UnauthorizedAccessException("An authenticated administrator is required.");
        }

        var startUtc = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var endUtc = startUtc.AddDays(1);
        var payments = dbContext.Payments
            .AsNoTracking()
            .Where(payment => payment.CreatedAt >= startUtc && payment.CreatedAt < endUtc);

        var totalPayments = await payments.CountAsync(cancellationToken);
        var successfulPayments = await payments.CountAsync(
            payment => payment.State == "Completed",
            cancellationToken);
        var failedStates = new[] { "Failed", "Rejected", "Refunded" };
        var failedPayments = await payments.CountAsync(
            payment => failedStates.Contains(payment.State),
            cancellationToken);

        var refundedCompletedPayments =
            from ledger in dbContext.LedgerEntries.AsNoTracking()
            where ledger.Type == "REFUND" && ledger.PaymentId != null
            select ledger.PaymentId!.Value;
        var earnedFees = await payments
            .Where(payment =>
                payment.State == "Completed" &&
                !refundedCompletedPayments.Contains(payment.Id))
            .SumAsync(payment => (decimal?)payment.Fee, cancellationToken) ?? 0m;

        var paidCommissions =
            from commission in dbContext.AgentCommissions.AsNoTracking()
            join ledger in dbContext.LedgerEntries.AsNoTracking()
                on commission.LedgerEntryId equals (Guid?)ledger.Id
            join payment in dbContext.Payments.AsNoTracking()
                on commission.PaymentId equals payment.Id
            where ledger.Type == "COMMISSION" &&
                  ledger.PaymentId == payment.Id &&
                  payment.AgentId == commission.AgentId &&
                  ledger.CreatedAt >= startUtc &&
                  ledger.CreatedAt < endUtc
            select ledger.Amount;
        var totalCommissions = await paidCommissions
            .SumAsync(amount => (decimal?)amount, cancellationToken) ?? 0m;

        var failedByBiller =
            await (from payment in payments
                   join service in dbContext.BillerServices.AsNoTracking()
                       on payment.ServiceId equals service.Id
                   join biller in dbContext.Billers.AsNoTracking()
                       on service.BillerId equals biller.Id
                   where failedStates.Contains(payment.State)
                   group payment by new { biller.Code, biller.Name } into failures
                   orderby failures.Key.Code
                   select new BillerFailureTotal(
                       failures.Key.Code,
                       failures.Key.Name,
                       failures.Count()))
                .ToArrayAsync(cancellationToken);

        return new DailyTotalsReport(
            date,
            totalPayments,
            successfulPayments,
            failedPayments,
            earnedFees,
            totalCommissions,
            failedByBiller);
    }
}

public sealed record DailyTotalsReport(
    DateOnly Date,
    int TotalPayments,
    int SuccessfulPayments,
    int FailedPayments,
    decimal TotalEarnedServiceFees,
    decimal TotalCommissionsPaid,
    IReadOnlyList<BillerFailureTotal> FailuresByBiller);

public sealed record BillerFailureTotal(string BillerCode, string BillerName, int Count);
