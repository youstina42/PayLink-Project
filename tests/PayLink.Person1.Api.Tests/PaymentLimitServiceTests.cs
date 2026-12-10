using Microsoft.EntityFrameworkCore;
using PayLink.Api.Data;
using PayLink.Api.Modules.AccountsAndWallet.Application.DTOs;
using PayLink.Api.Modules.AccountsAndWallet.Application.Interfaces;
using PayLink.Api.Modules.AccountsAndWallet.Application.Services;
using PayLink.Api.Modules.AccountsAndWallet.Domain;
using PayLink.Api.Modules.AccountsAndWallet.Infrastructure.Persistence;

namespace PayLink.Person1.Api.Tests;

public sealed class PaymentLimitServiceTests
{
    [Fact]
    public async Task Updated_limits_are_used_by_subsequent_payment_validation()
    {
        await using var fixture = await CreateFixtureAsync();
        await fixture.Service.UpdatePaymentLimitRuleAsync(new UpdatePaymentLimitRuleRequest(
            VerificationLevel.Basic,
            fixture.AdminId,
            10m,
            250m,
            20m,
            "Update Basic payment limits"));

        await fixture.Service.ValidatePaymentAsync(new PaymentLimitCheckRequest(fixture.CustomerId, 10m));

        var singleLimit = await Assert.ThrowsAsync<PaymentLimitExceededException>(() =>
            fixture.Service.ValidatePaymentAsync(new PaymentLimitCheckRequest(fixture.CustomerId, 5m)));
        var dailyLimit = await Assert.ThrowsAsync<PaymentLimitExceededException>(() =>
            fixture.Service.ValidatePaymentAsync(new PaymentLimitCheckRequest(fixture.CustomerId, 21m)));

        Assert.Equal("single-payment", singleLimit.LimitName);
        Assert.Equal("daily", dailyLimit.LimitName);
        var verifiedRule = await fixture.DbContext.LimitRules
            .SingleAsync(item => item.VerificationLevel == VerificationLevel.Verified.ToString());
        Assert.Equal(5m, verifiedRule.MinPayment);
        Assert.Equal(10000m, verifiedRule.MaxPayment);
        Assert.Equal(30000m, verifiedRule.DailyLimit);
    }

    [Theory]
    [InlineData(-1, 100, 100)]
    [InlineData(5, 100.001, 100)]
    [InlineData(101, 100, 200)]
    [InlineData(10, 100, 9)]
    public async Task Invalid_limit_values_are_rejected_without_persisting_changes(
        decimal minPayment,
        decimal maxPayment,
        decimal dailyLimit)
    {
        await using var fixture = await CreateFixtureAsync();

        await Assert.ThrowsAnyAsync<ArgumentException>(() =>
            fixture.Service.UpdatePaymentLimitRuleAsync(new UpdatePaymentLimitRuleRequest(
                VerificationLevel.Basic,
                fixture.AdminId,
                minPayment,
                maxPayment,
                dailyLimit,
                "Invalid limit configuration")));

        var basicRule = await fixture.DbContext.LimitRules
            .SingleAsync(item => item.VerificationLevel == VerificationLevel.Basic.ToString());
        Assert.Equal(5m, basicRule.MinPayment);
        Assert.Equal(10000m, basicRule.MaxPayment);
        Assert.Equal(5000m, basicRule.DailyLimit);
        Assert.Empty(await fixture.DbContext.AuditLogEntries.ToListAsync());
    }

    private static async Task<Fixture> CreateFixtureAsync()
    {
        var dbContext = new PayLinkDbContext(new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseInMemoryDatabase($"PaymentLimitService-{Guid.NewGuid():N}")
            .Options);
        var adminId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var accountId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        dbContext.Users.Add(new User
        {
            Id = adminId,
            Name = "Limit test administrator",
            Role = "Admin",
            PasswordHash = "test-only",
            CreatedAt = now
        });
        dbContext.Customers.Add(new Customer
        {
            UserId = customerId,
            VerificationLevel = VerificationLevel.Basic.ToString(),
            RegisteredAt = now
        });
        dbContext.Accounts.Add(new Account
        {
            Id = accountId,
            CustomerId = customerId,
            Status = "ACTIVE"
        });
        dbContext.LimitRules.AddRange(
            new LimitRule
            {
                Id = Guid.NewGuid(),
                VerificationLevel = VerificationLevel.Basic.ToString(),
                MinPayment = 5m,
                MaxPayment = 10000m,
                DailyLimit = 5000m
            },
            new LimitRule
            {
                Id = Guid.NewGuid(),
                VerificationLevel = VerificationLevel.Verified.ToString(),
                MinPayment = 5m,
                MaxPayment = 10000m,
                DailyLimit = 30000m
            });
        await dbContext.SaveChangesAsync();

        var actorContext = new TestActorContext(adminId);
        var service = new AccountsAndWalletService(
            new EfAccountsAndWalletRepository(dbContext),
            actorContext);
        return new Fixture(dbContext, service, adminId, customerId);
    }

    private sealed record Fixture(
        PayLinkDbContext DbContext,
        AccountsAndWalletService Service,
        Guid AdminId,
        Guid CustomerId) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => DbContext.DisposeAsync();
    }

    private sealed class TestActorContext(Guid adminId) : IAccountsAndWalletActorContext
    {
        public Guid? UserId => adminId;

        public string? Role => "Admin";

        public bool IsAuthenticated => true;
    }
}
