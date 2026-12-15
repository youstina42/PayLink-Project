using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using PayLink.Api.Data;

namespace PayLink.Tests;

internal sealed record CustomerFixture(Guid UserId, Guid AccountId, Guid WalletId);

internal sealed record AgentFixture(Guid UserId);

internal sealed record PaymentFixture(Guid Id);

internal sealed record FundsHoldFixture(Guid Id);

internal static class AccountsAndWalletTestData
{
    public static Task<CustomerFixture> CreateCustomerAsync(PayLinkDbContext dbContext) =>
        CreateCustomerAsync(dbContext, customerTableHasMobileNumber: true);

    public static Task<CustomerFixture> CreateCustomerForPreMobileNumberSchemaAsync(
        PayLinkDbContext dbContext) =>
        CreateCustomerAsync(dbContext, customerTableHasMobileNumber: false);

    private static async Task<CustomerFixture> CreateCustomerAsync(
        PayLinkDbContext dbContext,
        bool customerTableHasMobileNumber)
    {
        var userId = Guid.NewGuid();
        var accountId = Guid.NewGuid();
        var walletId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        const string verificationLevel = "Basic";

        dbContext.Users.Add(new User
        {
            Id = userId,
            Name = "Test customer",
            Role = "Customer",
            PasswordHash = "test-hash",
            CreatedAt = now
        });
        if (customerTableHasMobileNumber)
        {
            dbContext.Customers.Add(new Customer
            {
                UserId = userId,
                VerificationLevel = verificationLevel,
                RegisteredAt = now
            });
        }
        else
        {
            await dbContext.SaveChangesAsync();
            await dbContext.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO [CUSTOMERS] ([UserId], [VerificationLevel], [RegisteredAt]) VALUES ({userId}, {verificationLevel}, {now})");
        }

        dbContext.Accounts.Add(new Account
        {
            Id = accountId,
            CustomerId = userId,
            Status = "ACTIVE"
        });
        dbContext.Wallets.Add(new Wallet
        {
            Id = walletId,
            OwnerUserId = userId,
            OwnerType = "CUSTOMER",
            Currency = "EGP"
        });
        if (!await dbContext.LimitRules.AnyAsync(item => item.VerificationLevel == "Basic"))
        {
            dbContext.LimitRules.Add(new LimitRule
            {
                Id = Guid.NewGuid(),
                VerificationLevel = verificationLevel,
                MinPayment = 5m,
                MaxPayment = 10000m,
                DailyLimit = 5000m
            });
        }

        if (!await dbContext.LimitRules.AnyAsync(item => item.VerificationLevel == "Verified"))
        {
            dbContext.LimitRules.Add(new LimitRule
            {
                Id = Guid.NewGuid(),
                VerificationLevel = "Verified",
                MinPayment = 5m,
                MaxPayment = 10000m,
                DailyLimit = 30000m
            });
        }

        await dbContext.SaveChangesAsync();
        return new CustomerFixture(userId, accountId, walletId);
    }

    public static async Task<Guid> CreateSupportActorAsync(PayLinkDbContext dbContext)
    {
        var userId = Guid.NewGuid();
        dbContext.Users.Add(new User
        {
            Id = userId,
            Name = "Test support employee",
            Role = "Support",
            PasswordHash = "test-hash",
            CreatedAt = DateTime.UtcNow
        });
        await dbContext.SaveChangesAsync();
        return userId;
    }

    public static async Task<AgentFixture> CreateAgentAsync(PayLinkDbContext dbContext)
    {
        var userId = Guid.NewGuid();
        dbContext.Users.Add(new User
        {
            Id = userId,
            Name = "Test agent",
            Role = "Agent",
            PasswordHash = "test-hash",
            CreatedAt = DateTime.UtcNow
        });
        dbContext.Agents.Add(new Agent
        {
            UserId = userId,
            ShopName = "Test shop"
        });

        await dbContext.SaveChangesAsync();
        return new AgentFixture(userId);
    }

    public static async Task<PaymentFixture> CreatePaymentAsync(
        PayLinkDbContext dbContext,
        Guid customerId,
        string state,
        decimal total = 40m)
    {
        var billerId = Guid.NewGuid();
        var serviceId = Guid.NewGuid();
        var paymentId = Guid.NewGuid();
        var now = DateTime.UtcNow;

        dbContext.Billers.Add(new Biller
        {
            Id = billerId,
            Code = $"TEST-{Guid.NewGuid():N}",
            Name = $"Test biller {Guid.NewGuid():N}",
            ServiceType = "Utility",
            Protocol = "REST",
            Status = "ACTIVE",
            AdapterKey = "test"
        });
        dbContext.BillerServices.Add(new BillerService
        {
            Id = serviceId,
            BillerId = billerId,
            Name = "Test service",
            MinAmount = 1m,
            MaxAmount = 10000m,
            Status = "ACTIVE"
        });
        dbContext.Payments.Add(new Payment
        {
            Id = paymentId,
            Reference = $"TEST-{Guid.NewGuid():N}",
            CustomerId = customerId,
            ServiceId = serviceId,
            Amount = total,
            Fee = 0m,
            Total = total,
            CommissionAmount = 0m,
            State = state,
            MinAmountSnapshot = 1m,
            MaxAmountSnapshot = 10000m,
            CreatedAt = now,
            UpdatedAt = now
        });

        await dbContext.SaveChangesAsync();
        return new PaymentFixture(paymentId);
    }

    public static async Task<PaymentFixture> CreatePaymentForPreBatch2SchemaAsync(
        PayLinkDbContext dbContext,
        Guid customerId,
        string state,
        decimal amount = 100m,
        decimal fee = 0m,
        decimal commissionAmount = 0m,
        Guid? agentId = null)
    {
        var billerId = Guid.NewGuid();
        var serviceId = Guid.NewGuid();
        var paymentId = Guid.NewGuid();
        var reference = $"TEST-{Guid.NewGuid():N}";
        var total = amount + fee;
        var now = DateTime.UtcNow;

        dbContext.Billers.Add(new Biller
        {
            Id = billerId,
            Code = $"TEST-{Guid.NewGuid():N}",
            Name = $"Test biller {Guid.NewGuid():N}",
            ServiceType = "Utility",
            Protocol = "REST",
            Status = "ACTIVE",
            AdapterKey = "test"
        });
        dbContext.BillerServices.Add(new BillerService
        {
            Id = serviceId,
            BillerId = billerId,
            Name = "Test service",
            MinAmount = 1m,
            MaxAmount = 10000m,
            Status = "ACTIVE"
        });
        await dbContext.SaveChangesAsync();

        // Seed only the 18 columns that existed on [PAYMENTS] prior to Batch 2
        // (migration 20261208213040_AccountsAndWalletRegistrationAndLimits).
        var agentIdParam = new SqlParameter("@agentId", SqlDbType.UniqueIdentifier)
        {
            Value = (object?)agentId ?? DBNull.Value
        };
        await dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO [PAYMENTS] (
                [Id], [Reference], [CustomerId], [AgentId], [ServiceId], [InquiryId], [BatchFileId],
                [Amount], [Fee], [Total], [CommissionAmount], [State], [RejectionReason],
                [AwaitingReconciliation], [MinAmountSnapshot], [MaxAmountSnapshot], [CreatedAt], [UpdatedAt])
            VALUES (
                {paymentId}, {reference}, {customerId}, {agentIdParam}, {serviceId}, NULL, NULL,
                {amount}, {fee}, {total}, {commissionAmount}, {state}, NULL,
                0, 1.00, 10000.00, {now}, {now})
            """);

        return new PaymentFixture(paymentId);
    }

    public static async Task AddCreditAsync(
        PayLinkDbContext dbContext,
        Guid walletId,
        decimal amount,
        Guid? actorUserId = null)
    {
        dbContext.LedgerEntries.Add(new LedgerEntry
        {
            Id = Guid.NewGuid(),
            WalletId = walletId,
            Type = "CREDIT",
            Amount = amount,
            Currency = "EGP",
            Reason = "Test fixture credit",
            CreatedAt = DateTime.UtcNow
        });
        await dbContext.SaveChangesAsync();
    }

    public static async Task<FundsHoldFixture> CreateActiveHoldAsync(
        PayLinkDbContext dbContext,
        Guid walletId,
        Guid paymentId,
        decimal amount)
    {
        var holdId = Guid.NewGuid();
        dbContext.FundsHolds.Add(new FundsHold
        {
            Id = holdId,
            WalletId = walletId,
            PaymentId = paymentId,
            Amount = amount,
            Status = "ACTIVE",
            CreatedAt = DateTime.UtcNow
        });
        await dbContext.SaveChangesAsync();

        dbContext.LedgerEntries.Add(new LedgerEntry
        {
            Id = Guid.NewGuid(),
            WalletId = walletId,
            PaymentId = paymentId,
            HoldId = holdId,
            Type = "HOLD",
            Amount = amount,
            Currency = "EGP",
            Reason = "Test fixture hold",
            CreatedAt = DateTime.UtcNow
        });
        await dbContext.SaveChangesAsync();
        return new FundsHoldFixture(holdId);
    }

    public static async Task<RefundRequest> CreatePendingRefundAsync(
        PayLinkDbContext dbContext,
        Guid paymentId,
        Guid customerId)
    {
        var refund = new RefundRequest
        {
            Id = Guid.NewGuid(),
            PaymentId = paymentId,
            RequestedBy = customerId,
            Status = "PENDING",
            Reason = "Test refund request"
        };
        dbContext.RefundRequests.Add(refund);
        await dbContext.SaveChangesAsync();
        return refund;
    }
}
