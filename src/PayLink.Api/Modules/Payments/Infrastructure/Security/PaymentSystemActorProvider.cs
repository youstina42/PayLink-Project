using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PayLink.Api.Data;
using PayLink.Api.Modules.Payments.Application.Configuration;
using PayLink.Api.Modules.Payments.Application.Interfaces;

namespace PayLink.Api.Modules.Payments.Infrastructure.Security;

/// <summary>
/// Supplies the persisted service account used for privileged payment operations.
/// A real <c>System</c> user is used when one already exists. Otherwise a single
/// deterministic account is created once, which keeps automated capture, release
/// and commission working without fabricating a new privileged identity per
/// payment.
/// </summary>
public sealed class PaymentSystemActorProvider : IPaymentSystemActorProvider
{
    private const string SystemRole = "System";
    private const string SystemActorName = "PayLink Payment Processor";

    private readonly PayLinkDbContext _dbContext;
    private readonly PaymentsOptions _options;
    private readonly TimeProvider _timeProvider;

    public PaymentSystemActorProvider(
        PayLinkDbContext dbContext,
        IOptions<PaymentsOptions> options,
        TimeProvider timeProvider)
    {
        _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public async Task<PaymentSystemActor> GetAsync(CancellationToken cancellationToken = default)
    {
        var configuredId = _options.SystemActorUserId == Guid.Empty
            ? PaymentsOptions.DefaultSystemActorUserId
            : _options.SystemActorUserId;

        var configured = await _dbContext.Users
            .AsNoTracking()
            .SingleOrDefaultAsync(user => user.Id == configuredId, cancellationToken);

        if (configured is not null)
        {
            if (IsSystemRole(configured.Role))
            {
                return new PaymentSystemActor(configured.Id, configured.Role);
            }

            var existingSystem = await FindExistingSystemUserAsync(configuredId, cancellationToken);
            if (existingSystem is not null)
            {
                return existingSystem;
            }

            throw new InvalidOperationException(
                "The configured payment system actor exists but does not have the System role.");
        }

        var systemUser = await FindExistingSystemUserAsync(configuredId, cancellationToken);
        if (systemUser is not null)
        {
            return systemUser;
        }

        var actor = new User
        {
            Id = configuredId,
            Name = SystemActorName,
            Role = SystemRole,
            PasswordHash = string.Empty,
            CreatedAt = _timeProvider.GetUtcNow().UtcDateTime
        };

        _dbContext.Users.Add(actor);
        try
        {
            await _dbContext.SaveChangesAsync(cancellationToken);
            return new PaymentSystemActor(actor.Id, actor.Role);
        }
        catch (Exception exception) when (exception is DbUpdateException or ArgumentException)
        {
            // Another request created the service account first, or the configured
            // identifier is already taken. Detach the failed insert and re-read it.
            _dbContext.Entry(actor).State = EntityState.Detached;

            var reloaded = await _dbContext.Users
                .AsNoTracking()
                .SingleOrDefaultAsync(user => user.Id == configuredId, cancellationToken);

            if (reloaded is not null && IsSystemRole(reloaded.Role))
            {
                return new PaymentSystemActor(reloaded.Id, reloaded.Role);
            }

            var racedSystemUser = await FindExistingSystemUserAsync(configuredId, cancellationToken);
            if (racedSystemUser is not null)
            {
                return racedSystemUser;
            }

            throw new InvalidOperationException(
                "The payment system actor could not be created.",
                exception);
        }
    }

    private async Task<PaymentSystemActor?> FindExistingSystemUserAsync(
        Guid excludedUserId,
        CancellationToken cancellationToken)
    {
        var user = await _dbContext.Users
            .AsNoTracking()
            .Where(candidate => candidate.Id != excludedUserId && candidate.Role == SystemRole)
            .OrderBy(candidate => candidate.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        return user is null ? null : new PaymentSystemActor(user.Id, user.Role);
    }

    private static bool IsSystemRole(string? role) =>
        string.Equals(role, SystemRole, StringComparison.OrdinalIgnoreCase);
}
