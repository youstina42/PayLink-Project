using Microsoft.EntityFrameworkCore;
using PayLink.Api.Data;
using PayLink.Api.Modules.FeesAndCommissions.Application.DTOs;
using PayLink.Api.Modules.FeesAndCommissions.Domain;

namespace PayLink.Tests;

public sealed class FeesAndCommissionsServiceTests
{
    [Theory]
    [InlineData(true, 2.50)]
    [InlineData(false, 2.50)]
    public async Task Electricity_and_water_use_configured_fixed_fees(bool electricity, decimal expectedFee)
    {
        await using var fixture = await FeesAndCommissionsTestFixture.CreateAsync();
        var service = electricity ? fixture.Electricity : fixture.Water;

        var result = await fixture.Service.CalculateFeeAsync(
            new FeeCalculationRequest(service.ServiceId, 120m, DateTime.UtcNow));

        Assert.Equal(expectedFee, result.Fee);
    }

    [Theory]
    [InlineData(100, 1.50)]
    [InlineData(20, 1.00)]
    public async Task Mobile_top_up_uses_percentage_fee_and_minimum(decimal amount, decimal expectedFee)
    {
        await using var fixture = await FeesAndCommissionsTestFixture.CreateAsync();

        var result = await fixture.Service.CalculateFeeAsync(
            new FeeCalculationRequest(fixture.Mobile.ServiceId, amount, DateTime.UtcNow));

        Assert.Equal(expectedFee, result.Fee);
    }

    [Theory]
    [InlineData(199, 2)]
    [InlineData(200, 2)]
    [InlineData(200.01, 4)]
    public async Task Internet_fee_uses_configured_tier_boundary(decimal amount, decimal expectedFee)
    {
        await using var fixture = await FeesAndCommissionsTestFixture.CreateAsync();

        var result = await fixture.Service.CalculateFeeAsync(
            new FeeCalculationRequest(fixture.Internet.ServiceId, amount, DateTime.UtcNow));

        Assert.Equal(expectedFee, result.Fee);
    }

    [Fact]
    public async Task Active_applicable_promotion_waives_the_fee()
    {
        await using var fixture = await FeesAndCommissionsTestFixture.CreateAsync();
        var day = DateOnly.FromDateTime(DateTime.UtcNow);
        await fixture.AddPromotionAsync(fixture.Electricity.BillerId, day.AddDays(-1), day.AddDays(1));

        var result = await fixture.Service.CalculateFeeAsync(
            new FeeCalculationRequest(
                fixture.Electricity.ServiceId, 120m, day.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Utc)));

        Assert.Equal(0m, result.Fee);
        Assert.NotNull(result.PromotionId);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public async Task Expired_and_future_promotions_do_not_apply(int dayOffset)
    {
        await using var fixture = await FeesAndCommissionsTestFixture.CreateAsync();
        var day = DateOnly.FromDateTime(DateTime.UtcNow);
        var start = dayOffset < 0 ? day.AddDays(-3) : day.AddDays(2);
        var end = dayOffset < 0 ? day.AddDays(-2) : day.AddDays(3);
        await fixture.AddPromotionAsync(fixture.Electricity.BillerId, start, end);

        var result = await fixture.Service.CalculateFeeAsync(
            new FeeCalculationRequest(
                fixture.Electricity.ServiceId, 120m, day.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Utc)));

        Assert.Equal(2.50m, result.Fee);
        Assert.Null(result.PromotionId);
    }

    [Fact]
    public async Task Promotion_for_another_biller_does_not_apply()
    {
        await using var fixture = await FeesAndCommissionsTestFixture.CreateAsync();
        var day = DateOnly.FromDateTime(DateTime.UtcNow);
        await fixture.AddPromotionAsync(fixture.Water.BillerId, day, day);

        var result = await fixture.Service.CalculateFeeAsync(
            new FeeCalculationRequest(
                fixture.Electricity.ServiceId, 120m, day.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Utc)));

        Assert.Equal(2.50m, result.Fee);
        Assert.Null(result.PromotionId);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task Promotion_start_and_end_dates_are_inclusive(int boundary)
    {
        await using var fixture = await FeesAndCommissionsTestFixture.CreateAsync();
        var day = DateOnly.FromDateTime(DateTime.UtcNow);
        var start = boundary == 0 ? day : day.AddDays(-1);
        var end = boundary == 1 ? day : day.AddDays(1);
        await fixture.AddPromotionAsync(fixture.Electricity.BillerId, start, end);

        var result = await fixture.Service.CalculateFeeAsync(
            new FeeCalculationRequest(
                fixture.Electricity.ServiceId, 120m, day.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Utc)));

        Assert.Equal(0m, result.Fee);
    }

    [Fact]
    public async Task Completed_agent_payment_earns_forty_percent_of_its_fee()
    {
        await using var fixture = await FeesAndCommissionsTestFixture.CreateAsync();
        var payment = await fixture.CreatePaymentAsync(agentId: fixture.AgentId);

        var result = await fixture.Service.ProcessAgentCommissionAsync(payment.Id);

        Assert.NotNull(result);
        Assert.Equal(payment.Fee, result.Fee);
        Assert.Equal(1.00m, result.Commission);
        Assert.Single(await fixture.DbContext.LedgerEntries
            .Where(item => item.Type == "COMMISSION" && item.PaymentId == payment.Id)
            .ToListAsync());
    }

    [Fact]
    public async Task Zero_fee_payment_earns_zero_commission()
    {
        await using var fixture = await FeesAndCommissionsTestFixture.CreateAsync();
        var payment = await fixture.CreatePaymentAsync(agentId: fixture.AgentId, fee: 0m);

        var result = await fixture.Service.ProcessAgentCommissionAsync(payment.Id);

        Assert.NotNull(result);
        Assert.Equal(0m, result.Commission);
    }

    [Fact]
    public async Task Customer_payment_does_not_generate_agent_commission()
    {
        await using var fixture = await FeesAndCommissionsTestFixture.CreateAsync();
        var payment = await fixture.CreatePaymentAsync();

        var result = await fixture.Service.ProcessAgentCommissionAsync(payment.Id);

        Assert.Null(result);
        Assert.Empty(await fixture.DbContext.LedgerEntries
            .Where(item => item.Type == "COMMISSION" && item.PaymentId == payment.Id)
            .ToListAsync());
    }

    [Theory]
    [InlineData("Failed")]
    [InlineData("Rejected")]
    [InlineData("Unknown")]
    public async Task Non_completed_agent_payment_does_not_earn_commission(string state)
    {
        await using var fixture = await FeesAndCommissionsTestFixture.CreateAsync();
        var payment = await fixture.CreatePaymentAsync(state, agentId: fixture.AgentId);

        var result = await fixture.Service.ProcessAgentCommissionAsync(payment.Id);

        Assert.Null(result);
        Assert.Empty(await fixture.DbContext.LedgerEntries
            .Where(item => item.Type == "COMMISSION" && item.PaymentId == payment.Id)
            .ToListAsync());
    }

    [Fact]
    public async Task Reprocessing_a_completed_payment_does_not_duplicate_commission()
    {
        await using var fixture = await FeesAndCommissionsTestFixture.CreateAsync();
        var payment = await fixture.CreatePaymentAsync(agentId: fixture.AgentId);

        await fixture.Service.ProcessAgentCommissionAsync(payment.Id);
        await fixture.Service.ProcessAgentCommissionAsync(payment.Id);

        Assert.Single(await fixture.DbContext.LedgerEntries
            .Where(item => item.Type == "COMMISSION" && item.PaymentId == payment.Id)
            .ToListAsync());
    }

    [Fact]
    public async Task Updated_persisted_fee_rule_applies_to_new_calculations_without_changing_existing_payment()
    {
        await using var fixture = await FeesAndCommissionsTestFixture.CreateAsync();
        var existingPayment = await fixture.CreatePaymentAsync(fee: 2.50m);
        var request = new UpdateFeeRuleRequest(
            fixture.Electricity.FeeRuleId,
            fixture.AdminId,
            FeeRuleType.Fixed,
            3.00m,
            0m,
            "[]",
            "Administrative fee adjustment");

        await fixture.Service.UpdateFeeRuleAsync(request);
        var nextCalculation = await fixture.Service.CalculateFeeAsync(
            new FeeCalculationRequest(fixture.Electricity.ServiceId, 120m, DateTime.UtcNow));
        var persistedRule = await fixture.DbContext.FeeRules
            .SingleAsync(item => item.Id == fixture.Electricity.FeeRuleId);
        var unchangedPayment = await fixture.DbContext.Payments
            .SingleAsync(item => item.Id == existingPayment.Id);

        Assert.Equal(3m, nextCalculation.Fee);
        Assert.Equal(3m, persistedRule.Value);
        Assert.Equal(2.50m, unchangedPayment.Fee);
        Assert.Equal(102.50m, unchangedPayment.Total);
    }

    [Fact]
    public async Task Non_admin_cannot_update_fee_rule()
    {
        await using var fixture = await FeesAndCommissionsTestFixture.CreateAsync();
        fixture.ActorContext.Authenticate(fixture.CustomerId, "Customer");
        var request = new UpdateFeeRuleRequest(
            fixture.Electricity.FeeRuleId,
            fixture.CustomerId,
            FeeRuleType.Fixed,
            3m,
            0m,
            "[]",
            "Unauthorized update");

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            fixture.Service.UpdateFeeRuleAsync(request));

        Assert.Equal(2.50m, (await fixture.DbContext.FeeRules
            .SingleAsync(item => item.Id == fixture.Electricity.FeeRuleId)).Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task Invalid_payment_amount_is_rejected(decimal amount)
    {
        await using var fixture = await FeesAndCommissionsTestFixture.CreateAsync();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            fixture.Service.CalculateFeeAsync(
                new FeeCalculationRequest(fixture.Electricity.ServiceId, amount, DateTime.UtcNow)));
    }

    [Theory]
    [InlineData(-1, 0, "[]")]
    [InlineData(1, -1, "[]")]
    [InlineData(1, 0, "not-json")]
    public async Task Invalid_fee_configuration_is_rejected(
        decimal value,
        decimal minimumFee,
        string tiers)
    {
        await using var fixture = await FeesAndCommissionsTestFixture.CreateAsync();
        var request = new UpdateFeeRuleRequest(
            fixture.Electricity.FeeRuleId,
            fixture.AdminId,
            FeeRuleType.Fixed,
            value,
            minimumFee,
            tiers,
            "Invalid configuration attempt");

        await Assert.ThrowsAsync<ArgumentException>(() => fixture.Service.UpdateFeeRuleAsync(request));

        Assert.Equal(2.50m, (await fixture.DbContext.FeeRules
            .SingleAsync(item => item.Id == fixture.Electricity.FeeRuleId)).Value);
    }

    [Fact]
    public async Task Fee_rule_update_is_audited()
    {
        await using var fixture = await FeesAndCommissionsTestFixture.CreateAsync();
        var request = new UpdateFeeRuleRequest(
            fixture.Electricity.FeeRuleId,
            fixture.AdminId,
            FeeRuleType.Fixed,
            3m,
            0m,
            "[]",
            "Approved change request");

        await fixture.Service.UpdateFeeRuleAsync(request);

        var audit = await fixture.DbContext.AuditLogEntries
            .SingleAsync(item => item.EntityId == fixture.Electricity.FeeRuleId);
        Assert.Equal(fixture.AdminId, audit.ActorUserId);
        Assert.Equal("FeeRuleUpdated", audit.Action);
        Assert.Equal("Approved change request", audit.Why);
    }
}
