using System.Text;
using Microsoft.EntityFrameworkCore;
using PayLink.Api.Data;
using PayLink.Api.Modules.Reconciliation.Application.Services;

namespace PayLink.Tests.Reconciliation;

public sealed class ReconciliationServiceTests
{
    [Fact]
    public async Task HardCase7_Failed_settlement_matches_failed_payment_while_other_differences_are_reported()
    {
        var options = new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        await using var db = new PayLinkDbContext(options);

        var billerId = Guid.NewGuid();
        var serviceId = Guid.NewGuid();

        db.Billers.Add(new Biller
        {
            Id = billerId,
            Code = "TEST",
            Name = "Test Biller"
        });

        db.BillerServices.Add(new BillerService
        {
            Id = serviceId,
            BillerId = billerId,
            Name = "Electricity"
        });

        db.Payments.AddRange(new Payment
        {
            Id = Guid.NewGuid(),
            Reference = "PL-100",
            CustomerId = Guid.NewGuid(),
            ServiceId = serviceId,
            Amount = 100m,
            Total = 105m,
            State = "Completed",
            CreatedAt = new DateTime(
                2026, 12, 14, 10, 0, 0, DateTimeKind.Utc)
        },
        new Payment
        {
            Id = Guid.NewGuid(),
            Reference = "PL-FAILED-MATCH",
            CustomerId = Guid.NewGuid(),
            ServiceId = serviceId,
            Amount = 20m,
            Total = 20m,
            State = "Failed",
            CreatedAt = new DateTime(
                2026, 12, 14, 11, 0, 0, DateTimeKind.Utc)
        });

        await db.SaveChangesAsync();

        var csv =
            "Reference,Amount,Status\n" +
            "PL-100,99.00,Failed\n" +
            "PL-FAILED-MATCH,20.00,Failed\n" +
            "UNKNOWN-1,10.00,Paid";

        await using var stream = new MemoryStream(
            Encoding.UTF8.GetBytes(csv));

        var service = new ReconciliationService(db);

        var result = await service.ImportAsync(
            billerId,
            new DateOnly(2026, 12, 14),
            stream);

        Assert.Equal(3, result.TotalRecords);
        Assert.Equal(1, result.MatchedRecords);
        Assert.Equal(2, result.DifferenceCount);

        var report = await service.GetReportAsync(result.ReportId);

        Assert.NotNull(report);
        Assert.False(report.NoDifferences);

        Assert.Contains(
            report.Differences,
            x => x.DifferenceType == "STATUS_AND_AMOUNT_MISMATCH");

        Assert.Contains(
            report.Differences,
            x => x.DifferenceType == "PAYMENT_NOT_FOUND");
        Assert.DoesNotContain(
            report.Differences,
            x => x.Reference == "PL-FAILED-MATCH");
    }

    [Fact]
    public async Task Import_flags_paylink_payment_missing_from_settlement_file()
    {
        var options = new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        await using var db = new PayLinkDbContext(options);

        var billerId = Guid.NewGuid();
        var serviceId = Guid.NewGuid();

        db.Billers.Add(new Biller
        {
            Id = billerId,
            Code = "TEST",
            Name = "Test Biller"
        });

        db.BillerServices.Add(new BillerService
        {
            Id = serviceId,
            BillerId = billerId,
            Name = "Water"
        });

        db.Payments.Add(new Payment
        {
            Id = Guid.NewGuid(),
            Reference = "PL-MISSING",
            CustomerId = Guid.NewGuid(),
            ServiceId = serviceId,
            Amount = 50m,
            Total = 55m,
            State = "Completed",
            CreatedAt = new DateTime(
                2026, 12, 14, 10, 0, 0, DateTimeKind.Utc)
        });

        await db.SaveChangesAsync();

        await using var stream = new MemoryStream(
            Encoding.UTF8.GetBytes(
                "Reference,Amount,Status\nOTHER-REF,10.00,Paid"));

        var service = new ReconciliationService(db);

        var result = await service.ImportAsync(
            billerId,
            new DateOnly(2026, 12, 14),
            stream);

        var report = await service.GetReportAsync(result.ReportId);

        Assert.NotNull(report);

        Assert.Contains(
            report.Differences,
            x => x.DifferenceType == "MISSING_FROM_SETTLEMENT");
    }

    [Fact]
    public async Task Import_uses_the_latest_persisted_payment_history_event_status()
    {
        var options = new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        await using var db = new PayLinkDbContext(options);
        var billerId = Guid.NewGuid();
        var serviceId = Guid.NewGuid();
        var paymentId = Guid.NewGuid();
        var fileDate = new DateOnly(2026, 12, 14);

        db.Billers.Add(new Biller
        {
            Id = billerId,
            Code = "TEST",
            Name = "Test Biller"
        });
        db.BillerServices.Add(new BillerService
        {
            Id = serviceId,
            BillerId = billerId,
            Name = "Electricity"
        });
        db.Payments.Add(new Payment
        {
            Id = paymentId,
            Reference = "PL-EVENT-STATUS",
            CustomerId = Guid.NewGuid(),
            ServiceId = serviceId,
            Amount = 20m,
            State = "Completed",
            CreatedAt = fileDate.ToDateTime(
                TimeOnly.FromTimeSpan(TimeSpan.FromHours(11)),
                DateTimeKind.Utc)
        });
        db.PaymentHistoryEvents.Add(new PaymentHistoryEvent
        {
            Id = Guid.NewGuid(),
            PaymentId = paymentId,
            FromState = "SentToBiller",
            ToState = "Failed",
            At = fileDate.ToDateTime(
                TimeOnly.FromTimeSpan(TimeSpan.FromHours(11)),
                DateTimeKind.Utc)
        });
        await db.SaveChangesAsync();

        await using var csv = new MemoryStream(Encoding.UTF8.GetBytes(
            "Reference,Amount,Status\nPL-EVENT-STATUS,20.00,Failed"));
        var service = new ReconciliationService(db);

        var result = await service.ImportAsync(billerId, fileDate, csv);

        Assert.Equal(1, result.MatchedRecords);
        Assert.Equal(0, result.DifferenceCount);
    }
}
