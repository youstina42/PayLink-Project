using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PayLink.Api.Data;
using PayLink.Api.Modules.Payments.Application.Configuration;
using PayLink.Api.Modules.Payments.Application.Interfaces;
using PayLink.Api.Modules.Payments.Domain;
using PayLink.Api.Modules.Payments.Domain.Fraud;

namespace PayLink.Api.Modules.Payments.Application.Services.FraudChecks;

/// <summary>
/// Rejects payments that exceed the configured velocity threshold (default: more than
/// five payments within a 60-second window). On breach, the account is temporarily
/// blocked (default: 10 minutes) and an atomic audit log entry is recorded.
/// </summary>
public sealed class VelocityFraudCheck : IFraudCheck
{
    public const string CheckName = "velocity";
    public const string RejectionCode = "velocity_limit_exceeded";
    public const string VelocityBlockSource = "FRAUD_VELOCITY";
    public const int MaxPaymentsPerWindow = 5;
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan BlockDuration = TimeSpan.FromMinutes(10);

    private readonly PayLinkDbContext _dbContext;
    private readonly PaymentsOptions _options;
    private readonly IPaymentSystemActorProvider? _systemActorProvider;

    public VelocityFraudCheck(
        PayLinkDbContext dbContext,
        IOptions<PaymentsOptions>? options = null,
        IPaymentSystemActorProvider? systemActorProvider = null)
    {
        _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
        _options = options?.Value ?? new PaymentsOptions();
        _systemActorProvider = systemActorProvider;
    }

    public string Name => CheckName;

    public async Task EvaluateAsync(PaymentFraudContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        var nowUtc = context.OccurredAtUtc;
        var maxPayments = _options.EffectiveVelocityMaxPaymentsPerWindow;
        var window = _options.VelocityWindow;
        var blockDuration = _options.VelocityBlockDuration;
        var windowStart = nowUtc.Subtract(window);

        var account = await _dbContext.Accounts
            .SingleOrDefaultAsync(item => item.CustomerId == context.CustomerId, cancellationToken)
            ?? throw new InvalidOperationException("The customer account does not exist.");

        // Count eligible recent payments. Rejected payments are excluded (they did
        // not proceed). The current payment is excluded by id to avoid double counting.
        var recentCount = await _dbContext.Payments
            .AsNoTracking()
            .CountAsync(
                payment => payment.CustomerId == context.CustomerId &&
                           payment.Id != context.PaymentId &&
                           payment.CreatedAt >= windowStart &&
                           payment.CreatedAt <= nowUtc &&
                           payment.State != PaymentStates.Rejected,
                cancellationToken);

        if (recentCount < maxPayments)
        {
            return;
        }

        // Threshold exceeded: apply configured temporary block + atomic audit entry, then reject.
        await ApplyVelocityBlockAsync(account, nowUtc, maxPayments, window, blockDuration, cancellationToken);

        throw new FraudCheckRejectedException(
            RejectionCode,
            $"Too many payments were attempted in a short time. The account is temporarily blocked for {(int)Math.Ceiling(blockDuration.TotalMinutes)} minutes.");
    }

    private async Task ApplyVelocityBlockAsync(
        Account account,
        DateTime nowUtc,
        int maxPayments,
        TimeSpan window,
        TimeSpan blockDuration,
        CancellationToken cancellationToken)
    {
        // Do not duplicate an active velocity block; keep the existing one.
        var hasActiveVelocityBlock = await _dbContext.AccountBlocks
            .AnyAsync(
                item => item.AccountId == account.Id &&
                        item.Source == VelocityBlockSource &&
                        item.StartsAt <= nowUtc &&
                        (item.ExpiresAt == null || item.ExpiresAt > nowUtc),
                cancellationToken);

        var oldStatus = account.Status;
        var reason =
            $"Velocity limit exceeded: more than {maxPayments} payments within {(int)window.TotalSeconds} seconds.";
        AccountBlock? createdBlock = null;
        if (!hasActiveVelocityBlock)
        {
            createdBlock = new AccountBlock
            {
                Id = Guid.NewGuid(),
                AccountId = account.Id,
                Reason = reason,
                Source = VelocityBlockSource,
                StartsAt = nowUtc,
                ExpiresAt = nowUtc.Add(blockDuration)
            };
            _dbContext.AccountBlocks.Add(createdBlock);
        }

        // Mark the account as blocked for consistency with existing blocking
        // behavior. This does not remove or overwrite any other block record.
        if (!string.Equals(account.Status, "BLOCKED", StringComparison.OrdinalIgnoreCase))
        {
            account.Status = "BLOCKED";
        }

        if (createdBlock is not null)
        {
            var actorUserId = await ResolveAuditActorUserIdAsync(account.CustomerId, nowUtc, cancellationToken);
            _dbContext.AuditLogEntries.Add(new AuditLogEntry
            {
                Id = Guid.NewGuid(),
                ActorUserId = actorUserId,
                ActorType = "SYSTEM",
                Action = "AccountVelocityBlocked",
                EntityType = "Account",
                EntityId = account.Id,
                Why = reason,
                OldValue = oldStatus,
                NewValue = JsonSerializer.Serialize(new
                {
                    account.Status,
                    BlockId = createdBlock.Id,
                    createdBlock.Source,
                    createdBlock.ExpiresAt
                }),
                At = nowUtc
            });
        }
    }

    private async Task<Guid> ResolveAuditActorUserIdAsync(
        Guid fallbackCustomerUserId,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        if (_systemActorProvider is not null)
        {
            var actor = await _systemActorProvider.GetAsync(cancellationToken);
            return actor.UserId;
        }

        var systemUserId = _options.SystemActorUserId == Guid.Empty
            ? PaymentsOptions.DefaultSystemActorUserId
            : _options.SystemActorUserId;

        var existingSystemUser = await _dbContext.Users
            .AsNoTracking()
            .Where(user => user.Id == systemUserId)
            .Select(user => (Guid?)user.Id)
            .SingleOrDefaultAsync(cancellationToken);

        if (existingSystemUser is { } id)
        {
            return id;
        }

        if (!_dbContext.Database.IsSqlServer())
        {
            _dbContext.Users.Add(new User
            {
                Id = systemUserId,
                Name = "PayLink Payment System",
                Role = "System",
                PasswordHash = "SYSTEM_ACCOUNT_NO_LOGIN",
                CreatedAt = nowUtc
            });
            return systemUserId;
        }

        return fallbackCustomerUserId;
    }
}
