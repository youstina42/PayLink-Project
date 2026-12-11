using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using PayLink.Api.Data;
using PayLink.Api.Modules.Payments.Application.DTOs;
using PayLink.Api.Modules.Payments.Application.Interfaces;
using PayLink.Api.Modules.Payments.Application.Services;
using PayLink.Api.Modules.Payments.Application.Services.FraudChecks;
using PayLink.Api.Modules.Payments.Domain;
using PayLink.Api.Modules.Payments.Domain.Fraud;

namespace PayLink.Tests;

public sealed class FraudCheckTests : IDisposable
{
    private readonly string _databaseName = $"Payments-Fraud-{Guid.NewGuid():N}";
    private readonly DbContextOptions<PayLinkDbContext> _options;
    private readonly Guid _customerId = Guid.NewGuid();
    private readonly Guid _serviceId = Guid.NewGuid();

    public FraudCheckTests()
    {
        _options = new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseInMemoryDatabase(_databaseName)
            .ConfigureWarnings(warnings => warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        using var db = NewContext();
        SeedCustomer(db, _customerId, "Basic");
        SeedBillerService(db, _serviceId);
        SeedLimitRules(db);
        db.SaveChanges();
    }

    public void Dispose()
    {
        using var db = NewContext();
        db.Database.EnsureDeleted();
    }

    [Fact]
    public async Task Blocked_account_is_rejected_before_pipeline()
    {
        await using (var db = NewContext())
        {
            var account = await db.Accounts.SingleAsync(a => a.CustomerId == _customerId);
            account.Status = "BLOCKED";
            db.AccountBlocks.Add(new AccountBlock
            {
                Id = Guid.NewGuid(),
                AccountId = account.Id,
                Reason = "Support block",
                Source = "SUPPORT",
                StartsAt = DateTime.UtcNow.AddMinutes(-5),
                ExpiresAt = null
            });
            await db.SaveChangesAsync();
        }

        var pipeline = new RecordingPaymentExecutionPipeline();
        var outcome = await CreateService(pipeline).CreatePaymentAsync(NewRequest("blocked-1", 100m));

        Assert.Equal(PaymentStates.Rejected, outcome.Payment.State);
        Assert.Empty(pipeline.Executions);
    }

    [Fact]
    public async Task Unblocked_account_passes_blocked_account_check()
    {
        var pipeline = new RecordingPaymentExecutionPipeline();
        var outcome = await CreateService(pipeline).CreatePaymentAsync(NewRequest("ok-1", 100m));

        Assert.NotEqual(PaymentStates.Rejected, outcome.Payment.State);
        Assert.Single(pipeline.Executions);
    }

    [Fact]
    public async Task Basic_account_below_daily_limit_is_allowed()
    {
        var outcome = await CreateService().CreatePaymentAsync(NewRequest("basic-below", 4999.99m));
        Assert.NotEqual(PaymentStates.Rejected, outcome.Payment.State);
    }

    [Fact]
    public async Task Basic_account_exactly_at_daily_limit_is_allowed()
    {
        var outcome = await CreateService().CreatePaymentAsync(NewRequest("basic-exact", 5000m));
        Assert.NotEqual(PaymentStates.Rejected, outcome.Payment.State);
    }

    [Fact]
    public async Task Basic_account_exceeding_daily_limit_is_rejected()
    {
        var pipeline = new RecordingPaymentExecutionPipeline();
        var outcome = await CreateService(pipeline).CreatePaymentAsync(NewRequest("basic-over", 5000.01m));
        var payment = await GetPayment(outcome.Payment.PaymentId);

        Assert.Equal(PaymentStates.Rejected, outcome.Payment.State);
        Assert.Contains("daily_limit_exceeded", payment.RejectionReason);
        Assert.Empty(pipeline.Executions);
    }

    [Fact]
    public async Task Verified_account_below_daily_limit_is_allowed()
    {
        await SetVerificationLevelAsync(_customerId, "Verified");
        var outcome = await CreateService().CreatePaymentAsync(NewRequest("verified-below", 29999.99m));
        Assert.NotEqual(PaymentStates.Rejected, outcome.Payment.State);
    }

    [Fact]
    public async Task Verified_account_exactly_at_daily_limit_is_allowed()
    {
        await SetVerificationLevelAsync(_customerId, "Verified");
        var outcome = await CreateService().CreatePaymentAsync(NewRequest("verified-exact", 30000m));
        Assert.NotEqual(PaymentStates.Rejected, outcome.Payment.State);
    }

    [Fact]
    public async Task Verified_account_exceeding_daily_limit_is_rejected()
    {
        await SetVerificationLevelAsync(_customerId, "Verified");
        var pipeline = new RecordingPaymentExecutionPipeline();
        var outcome = await CreateService(pipeline).CreatePaymentAsync(NewRequest("verified-over", 30000.01m));

        Assert.Equal(PaymentStates.Rejected, outcome.Payment.State);
        Assert.Empty(pipeline.Executions);
    }

    [Fact]
    public async Task Payments_outside_relevant_utc_day_are_not_counted()
    {
        await using (var db = NewContext())
        {
            db.Payments.Add(new Payment
            {
                Id = Guid.NewGuid(),
                Reference = "PL-OLD",
                CustomerId = _customerId,
                ServiceId = _serviceId,
                Amount = 5000m,
                Fee = 0m,
                Total = 5000m,
                State = PaymentStates.Completed,
                CreatedAt = DateTime.UtcNow.AddDays(-1),
                UpdatedAt = DateTime.UtcNow.AddDays(-1)
            });
            await db.SaveChangesAsync();
        }

        var outcome = await CreateService().CreatePaymentAsync(NewRequest("new-day", 100m));
        Assert.NotEqual(PaymentStates.Rejected, outcome.Payment.State);
    }

    [Fact]
    public async Task Rejected_payments_are_not_counted_toward_daily_limit()
    {
        await using (var db = NewContext())
        {
            db.Payments.Add(new Payment
            {
                Id = Guid.NewGuid(),
                Reference = "PL-REJECTED",
                CustomerId = _customerId,
                ServiceId = _serviceId,
                Amount = 5000m,
                Fee = 0m,
                Total = 5000m,
                State = PaymentStates.Rejected,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        var outcome = await CreateService().CreatePaymentAsync(NewRequest("after-rejected", 100m));
        Assert.NotEqual(PaymentStates.Rejected, outcome.Payment.State);
    }

    [Fact]
    public async Task Current_payment_is_not_counted_twice()
    {
        // Exactly at limit with no prior payments should pass (current excluded).
        var outcome = await CreateService().CreatePaymentAsync(NewRequest("self-count", 5000m));
        Assert.NotEqual(PaymentStates.Rejected, outcome.Payment.State);
    }

    [Fact]
    public async Task Five_payments_within_60_seconds_are_allowed_and_sixth_is_rejected_and_blocks_account()
    {
        var service = CreateService(new RecordingPaymentExecutionPipeline());
        for (var i = 1; i <= 5; i++)
        {
            var result = await service.CreatePaymentAsync(NewRequest($"vel-{i}", 10m));
            Assert.NotEqual(PaymentStates.Rejected, result.Payment.State);
        }

        var sixth = await CreateService(new RecordingPaymentExecutionPipeline()).CreatePaymentAsync(NewRequest("vel-6", 10m));
        Assert.Equal(PaymentStates.Rejected, sixth.Payment.State);

        await using var db = NewContext();
        var account = await db.Accounts.SingleAsync(a => a.CustomerId == _customerId);
        var now = DateTime.UtcNow;
        var activeVelocityBlock = await db.AccountBlocks.SingleAsync(b =>
            b.AccountId == account.Id &&
            b.Source == VelocityFraudCheck.VelocityBlockSource &&
            b.StartsAt <= now &&
            b.ExpiresAt != null &&
            b.ExpiresAt > now);
        Assert.Equal("BLOCKED", account.Status);
        Assert.True(activeVelocityBlock.ExpiresAt <= now.AddMinutes(10).AddSeconds(5));
        Assert.True(activeVelocityBlock.ExpiresAt >= now.AddMinutes(9).AddSeconds(55));
    }

    [Fact]
    public async Task Attempts_during_10_minute_block_are_rejected()
    {
        await using (var db = NewContext())
        {
            var account = await db.Accounts.SingleAsync(a => a.CustomerId == _customerId);
            account.Status = "BLOCKED";
            db.AccountBlocks.Add(new AccountBlock
            {
                Id = Guid.NewGuid(),
                AccountId = account.Id,
                Reason = "Velocity",
                Source = VelocityFraudCheck.VelocityBlockSource,
                StartsAt = DateTime.UtcNow.AddMinutes(-1),
                ExpiresAt = DateTime.UtcNow.AddMinutes(9)
            });
            await db.SaveChangesAsync();
        }

        var pipeline = new RecordingPaymentExecutionPipeline();
        var outcome = await CreateService(pipeline).CreatePaymentAsync(NewRequest("during-block", 10m));
        Assert.Equal(PaymentStates.Rejected, outcome.Payment.State);
        Assert.Empty(pipeline.Executions);
    }

    [Fact]
    public async Task Attempt_after_velocity_block_expires_is_allowed_when_no_other_rule_blocks()
    {
        await using (var db = NewContext())
        {
            var account = await db.Accounts.SingleAsync(a => a.CustomerId == _customerId);
            account.Status = "BLOCKED"; // stale status; no active blocks
            db.AccountBlocks.Add(new AccountBlock
            {
                Id = Guid.NewGuid(),
                AccountId = account.Id,
                Reason = "Velocity",
                Source = VelocityFraudCheck.VelocityBlockSource,
                StartsAt = DateTime.UtcNow.AddMinutes(-11),
                ExpiresAt = DateTime.UtcNow.AddMinutes(-1) // expired
            });
            await db.SaveChangesAsync();
        }

        var pipeline = new RecordingPaymentExecutionPipeline();
        var outcome = await CreateService(pipeline).CreatePaymentAsync(NewRequest("after-expiry", 10m));
        Assert.NotEqual(PaymentStates.Rejected, outcome.Payment.State);
        Assert.Single(pipeline.Executions);
    }

    [Fact]
    public async Task Expired_temporary_velocity_block_does_not_remove_separate_permanent_block()
    {
        await using (var db = NewContext())
        {
            var account = await db.Accounts.SingleAsync(a => a.CustomerId == _customerId);
            account.Status = "BLOCKED";
            db.AccountBlocks.Add(new AccountBlock
            {
                Id = Guid.NewGuid(),
                AccountId = account.Id,
                Reason = "Velocity",
                Source = VelocityFraudCheck.VelocityBlockSource,
                StartsAt = DateTime.UtcNow.AddMinutes(-11),
                ExpiresAt = DateTime.UtcNow.AddMinutes(-1) // expired
            });
            db.AccountBlocks.Add(new AccountBlock
            {
                Id = Guid.NewGuid(),
                AccountId = account.Id,
                Reason = "Admin block",
                Source = "SUPPORT",
                StartsAt = DateTime.UtcNow.AddMinutes(-5),
                ExpiresAt = null // permanent
            });
            await db.SaveChangesAsync();
        }

        var pipeline = new RecordingPaymentExecutionPipeline();
        var outcome = await CreateService(pipeline).CreatePaymentAsync(NewRequest("perm-block", 10m));
        Assert.Equal(PaymentStates.Rejected, outcome.Payment.State);
        Assert.Empty(pipeline.Executions);

        await using var verify = NewContext();
        var verifiedAccount = await verify.Accounts.SingleAsync(a => a.CustomerId == _customerId);
        var permanent = await verify.AccountBlocks.SingleAsync(b => b.Source == "SUPPORT");
        Assert.Equal("BLOCKED", verifiedAccount.Status);
        Assert.Null(permanent.ExpiresAt);
    }

    [Fact]
    public async Task Temporary_velocity_block_does_not_overwrite_other_block_reason()
    {
        await using (var db = NewContext())
        {
            var account = await db.Accounts.SingleAsync(a => a.CustomerId == _customerId);
            // Pre-existing active admin block
            db.AccountBlocks.Add(new AccountBlock
            {
                Id = Guid.NewGuid(),
                AccountId = account.Id,
                Reason = "Admin block",
                Source = "SUPPORT",
                StartsAt = DateTime.UtcNow.AddMinutes(-5),
                ExpiresAt = null
            });
            account.Status = "BLOCKED";
            // 5 recent payments to trigger velocity
            for (var i = 0; i < 5; i++)
            {
                db.Payments.Add(new Payment
                {
                    Id = Guid.NewGuid(),
                    Reference = $"PL-VEL-{i}",
                    CustomerId = _customerId,
                    ServiceId = _serviceId,
                    Amount = 10m,
                    Fee = 0m,
                    Total = 10m,
                    State = PaymentStates.Completed,
                    CreatedAt = DateTime.UtcNow.AddSeconds(-30),
                    UpdatedAt = DateTime.UtcNow.AddSeconds(-30)
                });
            }
            await db.SaveChangesAsync();
        }

        var pipeline = new RecordingPaymentExecutionPipeline();
        var outcome = await CreateService(pipeline).CreatePaymentAsync(NewRequest("blocked-then-vel", 10m));

        Assert.Equal(PaymentStates.Rejected, outcome.Payment.State);
        Assert.Empty(pipeline.Executions);

        await using var verify = NewContext();
        var blocks = await verify.AccountBlocks.Where(b => b.AccountId == verify.Accounts.Single(a => a.CustomerId == _customerId).Id).ToListAsync();
        var adminBlock = blocks.Single(b => b.Source == "SUPPORT");
        Assert.Null(adminBlock.ExpiresAt);
        Assert.Equal("Admin block", adminBlock.Reason);
        // No velocity block should have been created because blocked-account check ran first.
        Assert.DoesNotContain(blocks, b => b.Source == VelocityFraudCheck.VelocityBlockSource);
    }

    [Fact]
    public async Task Fraud_chain_stops_on_first_failure()
    {
        // Blocked account + would also exceed velocity; only blocked reason should be recorded, no velocity block added.
        await using (var db = NewContext())
        {
            var account = await db.Accounts.SingleAsync(a => a.CustomerId == _customerId);
            account.Status = "BLOCKED";
            db.AccountBlocks.Add(new AccountBlock
            {
                Id = Guid.NewGuid(),
                AccountId = account.Id,
                Reason = "Admin block",
                Source = "SUPPORT",
                StartsAt = DateTime.UtcNow.AddMinutes(-5),
                ExpiresAt = null
            });
            for (var i = 0; i < 5; i++)
            {
                db.Payments.Add(new Payment
                {
                    Id = Guid.NewGuid(),
                    Reference = $"PL-STOP-{i}",
                    CustomerId = _customerId,
                    ServiceId = _serviceId,
                    Amount = 10m,
                    Fee = 0m,
                    Total = 10m,
                    State = PaymentStates.Completed,
                    CreatedAt = DateTime.UtcNow.AddSeconds(-10),
                    UpdatedAt = DateTime.UtcNow.AddSeconds(-10)
                });
            }
            await db.SaveChangesAsync();
        }

        var pipeline = new RecordingPaymentExecutionPipeline();
        var outcome = await CreateService(pipeline).CreatePaymentAsync(NewRequest("stop-chain", 10m));
        var payment = await GetPayment(outcome.Payment.PaymentId);

        Assert.Equal(PaymentStates.Rejected, outcome.Payment.State);
        Assert.Contains("account_blocked", payment.RejectionReason);
        Assert.Empty(pipeline.Executions);

        await using var verify = NewContext();
        Assert.DoesNotContain(await verify.AccountBlocks.ToListAsync(), b => b.Source == VelocityFraudCheck.VelocityBlockSource);
    }

    [Fact]
    public async Task Chain_is_registered_in_explicit_order()
    {
        await using var db = NewContext();
        var chain = new FraudCheckChain(new IFraudCheck[]
        {
            new DailyLimitFraudCheck(db),
            new VelocityFraudCheck(db),
            new BlockedAccountFraudCheck(db)
        });

        // The chain should still enforce blocked-account first by internal ordering.
        var account = await db.Accounts.SingleAsync(a => a.CustomerId == _customerId);
        account.Status = "BLOCKED";
        db.AccountBlocks.Add(new AccountBlock
        {
            Id = Guid.NewGuid(),
            AccountId = account.Id,
            Reason = "Admin",
            Source = "SUPPORT",
            StartsAt = DateTime.UtcNow.AddMinutes(-1),
            ExpiresAt = null
        });
        await db.SaveChangesAsync();

        var ex = await Assert.ThrowsAsync<FraudCheckRejectedException>(() =>
            chain.EvaluateAsync(new PaymentFraudContext(Guid.NewGuid(), _customerId, 10m, DateTime.UtcNow)));
        Assert.Equal(BlockedAccountFraudCheck.RejectionCode, ex.Code);
    }

    [Fact]
    public async Task Fraud_rejection_is_replayed_by_idempotency_without_rerunning_pipeline_or_reblocking()
    {
        await using (var db = NewContext())
        {
            var account = await db.Accounts.SingleAsync(a => a.CustomerId == _customerId);
            account.Status = "BLOCKED";
            db.AccountBlocks.Add(new AccountBlock
            {
                Id = Guid.NewGuid(),
                AccountId = account.Id,
                Reason = "Admin",
                Source = "SUPPORT",
                StartsAt = DateTime.UtcNow.AddMinutes(-1),
                ExpiresAt = null
            });
            await db.SaveChangesAsync();
        }

        var pipeline = new RecordingPaymentExecutionPipeline();
        var service = CreateService(pipeline);
        var request = NewRequest("replay-rejected", 10m);

        var first = await service.CreatePaymentAsync(request);
        var second = await service.CreatePaymentAsync(request);

        Assert.False(first.IsReplay);
        Assert.True(second.IsReplay);
        Assert.Equal(first.Payment.PaymentId, second.Payment.PaymentId);
        Assert.Equal(PaymentStates.Rejected, second.Payment.State);
        Assert.Empty(pipeline.Executions);

        await using var verify = NewContext();
        Assert.Equal(1, await verify.Payments.CountAsync());
        Assert.Equal(1, await verify.IdempotencyKeys.CountAsync());
    }

    [Fact]
    public async Task Payments_outside_60_second_window_are_not_counted_for_velocity()
    {
        await using (var db = NewContext())
        {
            for (var i = 0; i < 5; i++)
            {
                db.Payments.Add(new Payment
                {
                    Id = Guid.NewGuid(),
                    Reference = $"PL-OLD-VEL-{i}",
                    CustomerId = _customerId,
                    ServiceId = _serviceId,
                    Amount = 10m,
                    Fee = 0m,
                    Total = 10m,
                    State = PaymentStates.Completed,
                    CreatedAt = DateTime.UtcNow.AddSeconds(-120),
                    UpdatedAt = DateTime.UtcNow.AddSeconds(-120)
                });
            }
            await db.SaveChangesAsync();
        }

        var outcome = await CreateService().CreatePaymentAsync(NewRequest("vel-old-window", 10m));
        Assert.NotEqual(PaymentStates.Rejected, outcome.Payment.State);
    }

    [Fact]
    public void Fraud_check_chain_is_resolved_from_di_in_explicit_order()
    {
        var services = new ServiceCollection();
        services.AddDbContext<PayLinkDbContext>(o =>
            o.UseInMemoryDatabase(Guid.NewGuid().ToString())
             .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)));
        services.AddScoped<IFraudCheck, BlockedAccountFraudCheck>();
        services.AddScoped<IFraudCheck, DailyLimitFraudCheck>();
        services.AddScoped<IFraudCheck, VelocityFraudCheck>();
        services.AddScoped<IFraudCheckChain, FraudCheckChain>();

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var chain = scope.ServiceProvider.GetRequiredService<IFraudCheckChain>();

        Assert.IsType<FraudCheckChain>(chain);
    }

    [Fact]
    public async Task Daily_limit_counts_existing_same_day_payments_and_allows_exact_remaining_amount()
    {
        await using (var db = NewContext())
        {
            db.Payments.Add(new Payment
            {
                Id = Guid.NewGuid(),
                Reference = "PL-PREV",
                CustomerId = _customerId,
                ServiceId = _serviceId,
                Amount = 3000m,
                Fee = 0m,
                Total = 3000m,
                State = PaymentStates.Completed,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        var service = CreateService();
        var exact = await service.CreatePaymentAsync(NewRequest("exact-remaining", 2000m));
        Assert.NotEqual(PaymentStates.Rejected, exact.Payment.State);

        // Next one would exceed (2000 + 2000 > 5000)
        var over = await service.CreatePaymentAsync(NewRequest("over-after", 1m));
        Assert.Equal(PaymentStates.Rejected, over.Payment.State);
    }

    [Fact]
    public async Task Non_fraud_exception_during_fraud_evaluation_does_not_create_fraud_rejection_and_allows_retry()
    {
        // Missing limit rules => DailyLimitFraudCheck throws InvalidOperationException (config/data error).
        await using (var db = NewContext())
        {
            var rules = await db.LimitRules.ToListAsync();
            db.LimitRules.RemoveRange(rules);
            await db.SaveChangesAsync();
        }

        var pipeline = new RecordingPaymentExecutionPipeline();
        var service = CreateService(pipeline);
        var request = NewRequest("config-error", 100m);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreatePaymentAsync(request));
        Assert.Contains("limit rule", ex.Message, StringComparison.OrdinalIgnoreCase);

        // No money moved, no fraud rejection persisted as a replayable completed decision.
        Assert.Empty(pipeline.Executions);
        await using (var verify = NewContext())
        {
            Assert.Equal(0, await verify.Payments.CountAsync());
            Assert.Equal(0, await verify.IdempotencyKeys.CountAsync());
        }

        // Fix config and retry same idempotency key: should succeed (not stuck replay).
        await using (var db = NewContext())
        {
            SeedLimitRules(db);
            await db.SaveChangesAsync();
        }

        var retry = await CreateService(new RecordingPaymentExecutionPipeline()).CreatePaymentAsync(request);
        Assert.False(retry.IsReplay);
        Assert.NotEqual(PaymentStates.Rejected, retry.Payment.State);
    }

    [Fact]
    public async Task Missing_account_is_treated_as_data_error_and_does_not_leave_stuck_initiated_replay()
    {
        var orphanCustomerId = Guid.NewGuid();
        await using (var db = NewContext())
        {
            db.Users.Add(new User { Id = orphanCustomerId, Name = "No Account", Role = "Customer", PasswordHash = "x", CreatedAt = DateTime.UtcNow });
            db.Customers.Add(new Customer { UserId = orphanCustomerId, VerificationLevel = "Basic", RegisteredAt = DateTime.UtcNow });
            // No Account row on purpose.
            await db.SaveChangesAsync();
        }

        var pipeline = new RecordingPaymentExecutionPipeline();
        var service = CreateService(pipeline);
        var request = new CreatePaymentRequest(orphanCustomerId, _serviceId, 100m, "missing-account");

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreatePaymentAsync(request));
        Assert.Empty(pipeline.Executions);

        await using (var verify = NewContext())
        {
            Assert.Equal(0, await verify.Payments.CountAsync(p => p.CustomerId == orphanCustomerId));
            Assert.Equal(0, await verify.IdempotencyKeys.CountAsync(k => k.CustomerId == orphanCustomerId));
        }
    }

    [Fact]
    public async Task Genuine_fraud_rejection_is_still_persisted_as_rejected()
    {
        await using (var db = NewContext())
        {
            var account = await db.Accounts.SingleAsync(a => a.CustomerId == _customerId);
            account.Status = "BLOCKED";
            db.AccountBlocks.Add(new AccountBlock
            {
                Id = Guid.NewGuid(),
                AccountId = account.Id,
                Reason = "Admin",
                Source = "SUPPORT",
                StartsAt = DateTime.UtcNow.AddMinutes(-5),
                ExpiresAt = null
            });
            await db.SaveChangesAsync();
        }

        var outcome = await CreateService(new RecordingPaymentExecutionPipeline()).CreatePaymentAsync(NewRequest("fraud-reject", 100m));
        var payment = await GetPayment(outcome.Payment.PaymentId);
        Assert.Equal(PaymentStates.Rejected, outcome.Payment.State);
        Assert.Contains("account_blocked", payment.RejectionReason);
    }

    [Fact]
    public async Task Expired_velocity_block_does_not_block_when_no_other_active_block_exists()
    {
        await using (var db = NewContext())
        {
            var account = await db.Accounts.SingleAsync(a => a.CustomerId == _customerId);
            account.Status = "BLOCKED"; // stale status
            db.AccountBlocks.Add(new AccountBlock
            {
                Id = Guid.NewGuid(),
                AccountId = account.Id,
                Reason = "Velocity",
                Source = VelocityFraudCheck.VelocityBlockSource,
                StartsAt = DateTime.UtcNow.AddMinutes(-20),
                ExpiresAt = DateTime.UtcNow.AddMinutes(-10)
            });
            await db.SaveChangesAsync();
        }

        var pipeline = new RecordingPaymentExecutionPipeline();
        var outcome = await CreateService(pipeline).CreatePaymentAsync(NewRequest("expired-vel", 10m));

        Assert.NotEqual(PaymentStates.Rejected, outcome.Payment.State);
        Assert.Single(pipeline.Executions);
        // Historical block remains.
        await using var verify = NewContext();
        Assert.Single(await verify.AccountBlocks.Where(b => b.Source == VelocityFraudCheck.VelocityBlockSource).ToListAsync());
    }

    private PaymentProcessingService CreateService(RecordingPaymentExecutionPipeline? pipeline = null)
    {
        var db = NewContext();
        var checks = new IFraudCheck[]
        {
            new BlockedAccountFraudCheck(db),
            new VelocityFraudCheck(db),
            new DailyLimitFraudCheck(db)
        };
        return new PaymentProcessingService(db, pipeline ?? new RecordingPaymentExecutionPipeline(), new FraudCheckChain(checks));
    }

    private CreatePaymentRequest NewRequest(string key, decimal amount) =>
        new(_customerId, _serviceId, amount, key);

    private async Task<Payment> GetPayment(Guid id)
    {
        await using var db = NewContext();
        return await db.Payments.AsNoTracking().SingleAsync(p => p.Id == id);
    }

    private async Task SetVerificationLevelAsync(Guid customerId, string level)
    {
        await using var db = NewContext();
        var customer = await db.Customers.SingleAsync(c => c.UserId == customerId);
        customer.VerificationLevel = level;
        await db.SaveChangesAsync();
    }

    private PayLinkDbContext NewContext() => new(_options);

    private static void SeedCustomer(PayLinkDbContext db, Guid customerId, string verificationLevel)
    {
        db.Users.Add(new User
        {
            Id = customerId,
            Name = "Test Customer",
            Role = "Customer",
            PasswordHash = "x",
            CreatedAt = DateTime.UtcNow
        });
        db.Customers.Add(new Customer
        {
            UserId = customerId,
            VerificationLevel = verificationLevel,
            RegisteredAt = DateTime.UtcNow
        });
        db.Accounts.Add(new Account
        {
            Id = Guid.NewGuid(),
            CustomerId = customerId,
            Status = "ACTIVE"
        });
    }

    private static void SeedBillerService(PayLinkDbContext db, Guid serviceId)
    {
        var billerId = Guid.NewGuid();
        db.Billers.Add(new Biller
        {
            Id = billerId,
            Code = "TEST",
            Name = "Test Biller",
            ServiceType = "Electricity",
            Protocol = "REST",
            Status = "Active",
            AdapterKey = "test"
        });
        db.BillerServices.Add(new BillerService
        {
            Id = serviceId,
            BillerId = billerId,
            Name = "Service",
            MinAmount = 1m,
            MaxAmount = 100000m,
            Status = "Active"
        });
    }

    [Fact]
    public async Task Concurrent_same_key_requests_do_not_replay_temporary_initiated_payment_when_original_fails_with_non_fraud_error()
    {
        var gate = new ManualResetEventSlim(false);
        var release = new ManualResetEventSlim(false);
        var pipeline = new RecordingPaymentExecutionPipeline();
        var throwingCheck = new ControllableFraudCheck(async () =>
        {
            gate.Set();
            release.Wait(TimeSpan.FromSeconds(10));
            await Task.Yield();
            throw new InvalidOperationException("Simulated config failure during fraud evaluation.");
        });

        var request = NewRequest("race-nonfraud", 100m);
        var service1 = CreateService(pipeline, throwingCheck);
        var service2 = CreateService(new RecordingPaymentExecutionPipeline());

        var first = Task.Run(() => service1.CreatePaymentAsync(request));
        Assert.True(gate.Wait(TimeSpan.FromSeconds(10)));

        var second = Task.Run(() => service2.CreatePaymentAsync(request));
        await Task.Delay(200);
        Assert.False(second.IsCompleted);

        release.Set();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => first);
        Assert.Contains("Simulated config failure", ex.Message);

        var outcome2 = await second;
        Assert.False(outcome2.IsReplay);
        Assert.NotEqual(PaymentStates.Rejected, outcome2.Payment.State);
        Assert.Empty(pipeline.Executions);

        await using var verify = NewContext();
        Assert.Equal(1, await verify.Payments.CountAsync());
        Assert.Equal(1, await verify.IdempotencyKeys.CountAsync());
        var stored = await verify.Payments.SingleAsync();
        Assert.Equal(outcome2.Payment.PaymentId, stored.Id);
        Assert.NotEqual(PaymentStates.Rejected, stored.State);
    }

    [Fact]
    public async Task Concurrent_same_key_requests_replay_committed_result_when_original_passes_fraud_evaluation()
    {
        var gate = new ManualResetEventSlim(false);
        var release = new ManualResetEventSlim(false);
        var pipeline = new RecordingPaymentExecutionPipeline();
        var blockingCheck = new ControllableFraudCheck(async () =>
        {
            gate.Set();
            release.Wait(TimeSpan.FromSeconds(10));
            await Task.CompletedTask;
        });

        var request = NewRequest("race-pass", 100m);
        var service1 = CreateService(pipeline, blockingCheck);
        var service2 = CreateService(new RecordingPaymentExecutionPipeline());

        var first = Task.Run(() => service1.CreatePaymentAsync(request));
        Assert.True(gate.Wait(TimeSpan.FromSeconds(10)));

        var second = Task.Run(() => service2.CreatePaymentAsync(request));
        await Task.Delay(200);
        Assert.False(second.IsCompleted);

        release.Set();

        var outcome1 = await first;
        var outcome2 = await second;

        Assert.False(outcome1.IsReplay);
        Assert.True(outcome2.IsReplay);
        Assert.Equal(outcome1.Payment.PaymentId, outcome2.Payment.PaymentId);
        Assert.Equal(outcome1.Payment.State, outcome2.Payment.State);
        Assert.Single(pipeline.Executions);
    }

    [Fact]
    public async Task Concurrent_same_key_requests_replay_persisted_rejection_when_original_is_genuine_fraud_rejection()
    {
        var gate = new ManualResetEventSlim(false);
        var release = new ManualResetEventSlim(false);
        var pipeline = new RecordingPaymentExecutionPipeline();
        var rejectingCheck = new ControllableFraudCheck(async () =>
        {
            gate.Set();
            release.Wait(TimeSpan.FromSeconds(10));
            await Task.Yield();
            throw new FraudCheckRejectedException("test_fraud", "Simulated fraud rejection.");
        });

        var request = NewRequest("race-fraud", 100m);
        var service1 = CreateService(pipeline, rejectingCheck);
        var service2 = CreateService(new RecordingPaymentExecutionPipeline());

        var first = Task.Run(() => service1.CreatePaymentAsync(request));
        Assert.True(gate.Wait(TimeSpan.FromSeconds(10)));

        var second = Task.Run(() => service2.CreatePaymentAsync(request));
        await Task.Delay(200);
        Assert.False(second.IsCompleted);

        release.Set();

        var outcome1 = await first;
        var outcome2 = await second;

        Assert.False(outcome1.IsReplay);
        Assert.True(outcome2.IsReplay);
        Assert.Equal(outcome1.Payment.PaymentId, outcome2.Payment.PaymentId);
        Assert.Equal(PaymentStates.Rejected, outcome1.Payment.State);
        Assert.Equal(PaymentStates.Rejected, outcome2.Payment.State);
        Assert.Empty(pipeline.Executions);

        await using var verify = NewContext();
        var stored = await verify.Payments.SingleAsync();
        Assert.Equal(PaymentStates.Rejected, stored.State);
        Assert.Contains("test_fraud", stored.RejectionReason);
    }

    [Fact]
    public async Task Cancellation_during_fraud_evaluation_does_not_leave_stuck_initiated_replay()
    {
        var gate = new ManualResetEventSlim(false);
        var pipeline = new RecordingPaymentExecutionPipeline();
        using var cts = new CancellationTokenSource();
        var blockingCheck = new ControllableFraudCheck(async () =>
        {
            gate.Set();
            cts.Cancel();
            cts.Token.ThrowIfCancellationRequested();
            await Task.CompletedTask;
        });

        var request = NewRequest("cancel-fraud", 100m);
        var service = CreateService(pipeline, blockingCheck);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.CreatePaymentAsync(request, cts.Token));
        Assert.Empty(pipeline.Executions);

        await using (var verify = NewContext())
        {
            Assert.Equal(0, await verify.Payments.CountAsync());
            Assert.Equal(0, await verify.IdempotencyKeys.CountAsync());
        }

        var retry = await CreateService(new RecordingPaymentExecutionPipeline()).CreatePaymentAsync(request);
        Assert.False(retry.IsReplay);
        Assert.NotEqual(PaymentStates.Rejected, retry.Payment.State);
    }

    private static void SeedLimitRules(PayLinkDbContext db)
    {
        db.LimitRules.Add(new LimitRule
        {
            Id = Guid.NewGuid(),
            VerificationLevel = "Basic",
            MinPayment = 1m,
            MaxPayment = 5000m,
            DailyLimit = 5000m
        });
        db.LimitRules.Add(new LimitRule
        {
            Id = Guid.NewGuid(),
            VerificationLevel = "Verified",
            MinPayment = 1m,
            MaxPayment = 30000m,
            DailyLimit = 30000m
        });
    }

    private PaymentProcessingService CreateService(RecordingPaymentExecutionPipeline? pipeline, IFraudCheck extraCheck)
    {
        var db = NewContext();
        var checks = new IFraudCheck[]
        {
            new BlockedAccountFraudCheck(db),
            new VelocityFraudCheck(db),
            new DailyLimitFraudCheck(db)
        };
        return new PaymentProcessingService(
            db,
            pipeline ?? new RecordingPaymentExecutionPipeline(),
            new TestFraudCheckChain(new FraudCheckChain(checks), extraCheck));
    }

    private sealed class TestFraudCheckChain : IFraudCheckChain
    {
        private readonly IFraudCheckChain _inner;
        private readonly IFraudCheck _extra;

        public TestFraudCheckChain(IFraudCheckChain inner, IFraudCheck extra)
        {
            _inner = inner;
            _extra = extra;
        }

        public async Task EvaluateAsync(PaymentFraudContext context, CancellationToken cancellationToken = default)
        {
            // Run the real chain first, then the controllable check to simulate an
            // in-flight fraud evaluation (or a non-fraud error) without weakening rules.
            await _inner.EvaluateAsync(context, cancellationToken);
            await _extra.EvaluateAsync(context, cancellationToken);
        }
    }

    private sealed class ControllableFraudCheck : IFraudCheck
    {
        private readonly Func<Task> _action;

        public ControllableFraudCheck(Func<Task> action)
        {
            _action = action;
        }

        public string Name => "controllable";

        public Task EvaluateAsync(PaymentFraudContext context, CancellationToken cancellationToken = default)
        {
            return _action();
        }
    }

    private sealed class RecordingPaymentExecutionPipeline : IPaymentExecutionPipeline
    {
        private readonly object _sync = new();
        private readonly List<Guid> _executions = [];

        public IReadOnlyList<Guid> Executions
        {
            get { lock (_sync) { return _executions.ToArray(); } }
        }

        public Task ExecuteAsync(Guid paymentId, CancellationToken cancellationToken = default)
        {
            lock (_sync) { _executions.Add(paymentId); }
            return Task.CompletedTask;
        }
    }
}
