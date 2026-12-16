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
            new FeeCalculationRequest(service.ServiceId, 120m));

        Assert.Equal(expectedFee, result.Fee);
        Assert.Equal("EGP", result.Currency);
    }

    [Theory]
    [InlineData(100, 1.50)]
    [InlineData(20, 1.00)]
    public async Task Mobile_top_up_uses_percentage_fee_and_minimum(decimal amount, decimal expectedFee)
    {
        await using var fixture = await FeesAndCommissionsTestFixture.CreateAsync();

        var result = await fixture.Service.CalculateFeeAsync(
            new FeeCalculationRequest(fixture.Mobile.ServiceId, amount));

        Assert.Equal(expectedFee, result.Fee);
    }

    [Fact]
    public async Task Percentage_fee_rounds_midpoints_away_from_zero()
    {
        await using var fixture = await FeesAndCommissionsTestFixture.CreateAsync();
        await fixture.Service.UpdateFeeRuleAsync(new UpdateFeeRuleRequest(
            fixture.Mobile.FeeRuleId,
            fixture.AdminId,
            FeeRuleType.Percentage,
            0.5m,
            0m,
            "[]",
            "Rounding test configuration"));

        var result = await fixture.Service.CalculateFeeAsync(
            new FeeCalculationRequest(fixture.Mobile.ServiceId, 1m));

        Assert.Equal(0.01m, result.Fee);
    }

    [Theory]
    [InlineData(199, 2)]
    [InlineData(200, 2)]
    [InlineData(200.01, 4)]
    public async Task Internet_fee_uses_configured_tier_boundary(decimal amount, decimal expectedFee)
    {
        await using var fixture = await FeesAndCommissionsTestFixture.CreateAsync();

        var result = await fixture.Service.CalculateFeeAsync(
            new FeeCalculationRequest(fixture.Internet.ServiceId, amount));

        Assert.Equal(expectedFee, result.Fee);
    }

    [Fact]
    public async Task Active_applicable_promotion_waives_the_fee()
    {
        await using var fixture = await FeesAndCommissionsTestFixture.CreateAsync();
        var day = fixture.Today;
        await fixture.AddPromotionAsync(fixture.Electricity.BillerId, day.AddDays(-1), day.AddDays(1));

        var result = await fixture.Service.CalculateFeeAsync(
            new FeeCalculationRequest(fixture.Electricity.ServiceId, 120m));

        Assert.Equal(0m, result.Fee);
        Assert.NotNull(result.PromotionId);
    }

    [Fact]
    public void Promotional_strategy_requires_an_applicable_promotion_and_returns_zero_fee()
    {
        var strategy = new PromotionalFeeStrategy();
        var fixedRule = new FeeRuleConfiguration(FeeRuleType.Fixed, 2.50m, 0m, "[]");
        var context = new FeeCalculationContext(120m, fixedRule, PromotionApplies: true);

        Assert.Equal(FeeRuleType.Promotional, strategy.RuleType);
        strategy.ValidateConfiguration(fixedRule);
        Assert.Equal(0m, strategy.Calculate(context));
        Assert.Throws<InvalidOperationException>(() =>
            strategy.Calculate(context with { PromotionApplies = false }));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            strategy.Calculate(context with { PaymentAmount = 0m }));
        Assert.Throws<ArgumentException>(() => strategy.ValidateConfiguration(
            fixedRule with { Type = FeeRuleType.Promotional }));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public async Task Expired_and_future_promotions_do_not_apply(int dayOffset)
    {
        await using var fixture = await FeesAndCommissionsTestFixture.CreateAsync();
        var day = fixture.Today;
        var start = dayOffset < 0 ? day.AddDays(-3) : day.AddDays(2);
        var end = dayOffset < 0 ? day.AddDays(-2) : day.AddDays(3);
        await fixture.AddPromotionAsync(fixture.Electricity.BillerId, start, end);

        var result = await fixture.Service.CalculateFeeAsync(
            new FeeCalculationRequest(fixture.Electricity.ServiceId, 120m));

        Assert.Equal(2.50m, result.Fee);
        Assert.Null(result.PromotionId);
    }

    [Fact]
    public async Task Promotion_for_another_biller_does_not_apply()
    {
        await using var fixture = await FeesAndCommissionsTestFixture.CreateAsync();
        var day = fixture.Today;
        await fixture.AddPromotionAsync(fixture.Water.BillerId, day, day);

        var result = await fixture.Service.CalculateFeeAsync(
            new FeeCalculationRequest(fixture.Electricity.ServiceId, 120m));

        Assert.Equal(2.50m, result.Fee);
        Assert.Null(result.PromotionId);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task Promotion_start_and_end_dates_are_inclusive(int boundary)
    {
        await using var fixture = await FeesAndCommissionsTestFixture.CreateAsync();
        var day = fixture.Today;
        var start = boundary == 0 ? day : day.AddDays(-1);
        var end = boundary == 1 ? day : day.AddDays(1);
        await fixture.AddPromotionAsync(fixture.Electricity.BillerId, start, end);

        var result = await fixture.Service.CalculateFeeAsync(
            new FeeCalculationRequest(fixture.Electricity.ServiceId, 120m));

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
        Assert.Equal(1m, (await fixture.DbContext.Payments.SingleAsync(item => item.Id == payment.Id))
            .CommissionAmount);
        var commissionEntry = await fixture.DbContext.LedgerEntries
            .Where(item => item.Type == "COMMISSION" && item.PaymentId == payment.Id)
            .SingleAsync();
        Assert.Equal(fixture.AgentWalletId, commissionEntry.WalletId);
        Assert.Equal(1m, commissionEntry.Amount);
        Assert.Equal(result.LedgerEntryId, commissionEntry.Id);
        Assert.Single(await fixture.DbContext.AgentCommissions
            .Where(item => item.PaymentId == payment.Id)
            .ToListAsync());
        var commissionAudit = await fixture.DbContext.AuditLogEntries
            .Where(item => item.EntityId == commissionEntry.Id)
            .SingleAsync();
        Assert.Equal(fixture.AdminId, commissionAudit.ActorUserId);
        Assert.Equal("AgentCommissionCredited", commissionAudit.Action);
    }

    [Fact]
    public async Task Zero_fee_payment_earns_zero_commission()
    {
        await using var fixture = await FeesAndCommissionsTestFixture.CreateAsync();
        var payment = await fixture.CreatePaymentAsync(agentId: fixture.AgentId, fee: 0m);

        var result = await fixture.Service.ProcessAgentCommissionAsync(payment.Id);

        Assert.NotNull(result);
        Assert.Equal(0m, result.Commission);
        Assert.Empty(await fixture.DbContext.LedgerEntries
            .Where(item => item.Type == "COMMISSION" && item.PaymentId == payment.Id)
            .ToListAsync());
        Assert.Single(await fixture.DbContext.AgentCommissions
            .Where(item => item.PaymentId == payment.Id && item.Amount == 0m)
            .ToListAsync());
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
            new FeeCalculationRequest(fixture.Electricity.ServiceId, 120m));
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
                new FeeCalculationRequest(fixture.Electricity.ServiceId, amount)));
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

        await Assert.ThrowsAnyAsync<ArgumentException>(() => fixture.Service.UpdateFeeRuleAsync(request));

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

    [Fact]
    public async Task Spoofed_administrator_identity_is_rejected()
    {
        await using var fixture = await FeesAndCommissionsTestFixture.CreateAsync();
        var request = new UpdateFeeRuleRequest(
            fixture.Electricity.FeeRuleId,
            fixture.CustomerId,
            FeeRuleType.Fixed,
            3m,
            0m,
            "[]",
            "Spoofed actor attempt");

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            fixture.Service.UpdateFeeRuleAsync(request));
    }

    [Fact]
    public async Task Anonymous_user_cannot_update_fee_rule()
    {
        await using var fixture = await FeesAndCommissionsTestFixture.CreateAsync();
        fixture.ActorContext.SignOut();
        var request = new UpdateFeeRuleRequest(
            fixture.Electricity.FeeRuleId,
            fixture.AdminId,
            FeeRuleType.Fixed,
            3m,
            0m,
            "[]",
            "Anonymous update attempt");

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            fixture.Service.UpdateFeeRuleAsync(request));
    }

    [Fact]
    public async Task Missing_fee_rule_is_rejected()
    {
        await using var fixture = await FeesAndCommissionsTestFixture.CreateAsync();
        var feeRule = await fixture.DbContext.FeeRules
            .SingleAsync(item => item.Id == fixture.Electricity.FeeRuleId);
        fixture.DbContext.FeeRules.Remove(feeRule);
        await fixture.DbContext.SaveChangesAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Service.CalculateFeeAsync(
                new FeeCalculationRequest(fixture.Electricity.ServiceId, 120m)));
    }

    [Fact]
    public async Task Inactive_service_is_rejected()
    {
        await using var fixture = await FeesAndCommissionsTestFixture.CreateAsync();
        var service = await fixture.DbContext.BillerServices
            .SingleAsync(item => item.Id == fixture.Electricity.ServiceId);
        service.Status = "DISABLED";
        await fixture.DbContext.SaveChangesAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Service.CalculateFeeAsync(
                new FeeCalculationRequest(fixture.Electricity.ServiceId, 120m)));
    }

    [Fact]
    public async Task Invalid_persisted_fee_rule_is_rejected()
    {
        await using var fixture = await FeesAndCommissionsTestFixture.CreateAsync();
        var rule = await fixture.DbContext.FeeRules
            .SingleAsync(item => item.Id == fixture.Electricity.FeeRuleId);
        rule.Type = "Promotional";
        await fixture.DbContext.SaveChangesAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Service.CalculateFeeAsync(
                new FeeCalculationRequest(fixture.Electricity.ServiceId, 120m)));
    }

    [Fact]
    public async Task Ambiguous_fee_rules_are_rejected()
    {
        await using var fixture = await FeesAndCommissionsTestFixture.CreateAsync();
        fixture.DbContext.FeeRules.Add(new FeeRule
        {
            Id = Guid.NewGuid(),
            ServiceId = fixture.Electricity.ServiceId,
            Type = "Fixed",
            Value = 3m,
            MinFee = 0m,
            Tiers = "[]"
        });
        await fixture.DbContext.SaveChangesAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Service.CalculateFeeAsync(
                new FeeCalculationRequest(fixture.Electricity.ServiceId, 120m)));
    }

    [Fact]
    public async Task Multiple_active_promotions_are_rejected_as_ambiguous()
    {
        await using var fixture = await FeesAndCommissionsTestFixture.CreateAsync();
        var day = fixture.Today;
        await fixture.AddPromotionAsync(fixture.Electricity.BillerId, day.AddDays(-1), day.AddDays(1));
        await fixture.AddPromotionAsync(fixture.Electricity.BillerId, day, day.AddDays(2));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Service.CalculateFeeAsync(
                new FeeCalculationRequest(fixture.Electricity.ServiceId, 120m)));
    }

    [Theory]
    [InlineData("[{\"upTo\":200,\"fee\":2}]")]
    [InlineData("[{\"upTo\":200,\"fee\":2},{\"upTo\":100,\"fee\":3},{\"upTo\":null,\"fee\":4}]")]
    [InlineData("[{\"upTo\":200,\"fee\":-2},{\"upTo\":null,\"fee\":4}]")]
    [InlineData("[{\"upTo\":null,\"fee\":2},{\"upTo\":200,\"fee\":4}]")]
    public async Task Invalid_tier_boundaries_and_fees_are_rejected(string tiers)
    {
        await using var fixture = await FeesAndCommissionsTestFixture.CreateAsync();
        var request = new UpdateFeeRuleRequest(
            fixture.Internet.FeeRuleId,
            fixture.AdminId,
            FeeRuleType.Tiered,
            0m,
            0m,
            tiers,
            "Invalid tier test");

        await Assert.ThrowsAnyAsync<ArgumentException>(() =>
            fixture.Service.UpdateFeeRuleAsync(request));

        Assert.Equal("Tiered", (await fixture.DbContext.FeeRules
            .SingleAsync(item => item.Id == fixture.Internet.FeeRuleId)).Type);
    }

    [Fact]
    public async Task Promotional_fee_rule_cannot_bypass_promotion_eligibility()
    {
        await using var fixture = await FeesAndCommissionsTestFixture.CreateAsync();
        var request = new UpdateFeeRuleRequest(
            fixture.Electricity.FeeRuleId,
            fixture.AdminId,
            FeeRuleType.Promotional,
            0m,
            0m,
            "[]",
            "Invalid unrestricted promotion");

        await Assert.ThrowsAnyAsync<ArgumentException>(() =>
            fixture.Service.UpdateFeeRuleAsync(request));
    }

    [Fact]
    public async Task Provisioning_creates_a_rule_once_and_never_overwrites_admin_changes()
    {
        await using var fixture = await FeesAndCommissionsTestFixture.CreateAsync();
        var original = await fixture.DbContext.FeeRules
            .SingleAsync(item => item.Id == fixture.Electricity.FeeRuleId);
        fixture.DbContext.FeeRules.Remove(original);
        await fixture.DbContext.SaveChangesAsync();
        var provisioningRequest = new FeeRuleProvisioningRequest(
            fixture.Electricity.ServiceId,
            FeeRuleType.Fixed,
            2.50m,
            0m,
            "[]");

        var provisioned = await fixture.Service.ProvisionFeeRuleIfMissingAsync(provisioningRequest);
        await fixture.Service.UpdateFeeRuleAsync(new UpdateFeeRuleRequest(
            provisioned.FeeRuleId,
            fixture.AdminId,
            FeeRuleType.Fixed,
            3m,
            0m,
            "[]",
            "Administrator configuration"));
        var repeatedProvisioning = await fixture.Service.ProvisionFeeRuleIfMissingAsync(provisioningRequest);

        Assert.Equal(provisioned.FeeRuleId, repeatedProvisioning.FeeRuleId);
        Assert.Equal(3m, (await fixture.DbContext.FeeRules
            .SingleAsync(item => item.Id == provisioned.FeeRuleId)).Value);
    }

    [Fact]
    public async Task Quote_is_read_only_and_uses_server_time()
    {
        await using var fixture = await FeesAndCommissionsTestFixture.CreateAsync();
        var quote = await fixture.Service.CalculateFeeQuoteAsync(
            new FeeCalculationRequest(fixture.Electricity.ServiceId, 120m));

        Assert.Equal(fixture.CurrentTimeUtc, quote.QuotedAtUtc);
        Assert.Equal(2.50m, quote.Fee);
        Assert.Equal("EGP", quote.Currency);
    }

    [Fact]
    public async Task Commission_processing_requires_a_trusted_actor()
    {
        await using var fixture = await FeesAndCommissionsTestFixture.CreateAsync();
        var payment = await fixture.CreatePaymentAsync(agentId: fixture.AgentId);
        fixture.ActorContext.Authenticate(fixture.CustomerId, "Customer");

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            fixture.Service.ProcessAgentCommissionAsync(payment.Id));
    }

    [Fact]
    public async Task Commission_uses_the_persisted_payment_fee_not_the_current_fee_rule()
    {
        await using var fixture = await FeesAndCommissionsTestFixture.CreateAsync();
        var payment = await fixture.CreatePaymentAsync(agentId: fixture.AgentId, fee: 2.50m);
        await fixture.Service.UpdateFeeRuleAsync(new UpdateFeeRuleRequest(
            fixture.Electricity.FeeRuleId,
            fixture.AdminId,
            FeeRuleType.Fixed,
            9m,
            0m,
            "[]",
            "Changed future fee"));

        var commission = await fixture.Service.ProcessAgentCommissionAsync(payment.Id);

        Assert.NotNull(commission);
        Assert.Equal(2.50m, commission.Fee);
        Assert.Equal(1m, commission.Commission);
    }
}
