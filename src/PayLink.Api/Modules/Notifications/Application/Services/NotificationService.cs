using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PayLink.Api.Data;
using PayLink.Api.Modules.Notifications.Application.Configuration;
using PayLink.Api.Modules.Notifications.Application.DTOs;
using PayLink.Api.Modules.Notifications.Application.Interfaces;
using PayLink.Api.Modules.Notifications.Domain;
using PayLink.Api.Modules.Payments.Infrastructure;

namespace PayLink.Api.Modules.Notifications.Application.Services;

public sealed class NotificationService : INotificationService
{
    private static readonly KeyedConcurrencyGate<Guid> InMemoryClaimGate = new();

    private readonly PayLinkDbContext _dbContext;
    private readonly IEnumerable<INotificationSender> _senders;
    private readonly INotificationQueue? _queue;
    private readonly ILogger<NotificationService> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly NotificationsOptions _options;
    private readonly string _workerOwner;

    public NotificationService(
        PayLinkDbContext dbContext,
        IEnumerable<INotificationSender> senders,
        INotificationQueue? queue = null,
        ILogger<NotificationService>? logger = null,
        TimeProvider? timeProvider = null,
        IOptions<NotificationsOptions>? options = null)
    {
        _dbContext = dbContext;
        _senders = senders;
        _queue = queue;
        _logger = logger ?? NullLogger<NotificationService>.Instance;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _options = options?.Value ?? new NotificationsOptions();
        _workerOwner = $"notif-{Guid.NewGuid():N}";
    }

    public async Task<NotificationResponse> CreateAsync(
        CreateNotificationRequest request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.Recipient))
        {
            throw new ArgumentException("Recipient is required.");
        }

        if (!Enum.IsDefined(request.Channel))
        {
            throw new ArgumentException("Invalid notification channel.");
        }

        var paymentExists = await _dbContext.Payments.AnyAsync(
            p => p.Id == request.PaymentId &&
                 p.CustomerId == request.CustomerId,
            cancellationToken);

        if (!paymentExists)
        {
            throw new InvalidOperationException(
                "Payment does not exist or does not belong to this customer.");
        }

        var message = NotificationTemplates.Render(
            request.TemplateKey,
            request.Values);

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var notification = new Notification
        {
            Id = Guid.NewGuid(),
            PaymentId = request.PaymentId,
            CustomerId = request.CustomerId,
            ChannelCode = (int)request.Channel,
            Channel = request.Channel.ToString(),
            Recipient = request.Recipient,
            TemplateKey = request.TemplateKey,
            Message = message,
            RetryCount = 0,
            AttemptCount = 0,
            Status = NotificationStatus.PENDING.ToString(),
            CreatedAt = now,
            NextAttemptAt = now
        };

        _dbContext.Notifications.Add(notification);
        await _dbContext.SaveChangesAsync(cancellationToken);

        // SQL is the durable source of truth. RabbitMQ is a wake-up queue.
        // If RabbitMQ is unavailable, the background worker still recovers this row.
        if (_queue is not null)
        {
            try
            {
                await _queue.PublishAsync(notification.Id, cancellationToken);
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                _logger.LogWarning(
                    exception,
                    "Could not publish notification {NotificationId} to RabbitMQ; database polling will recover it.",
                    notification.Id);
            }
        }

        return ToResponse(notification);
    }

    public async Task<NotificationResponse> CreateForCustomerAsync(
        Guid authenticatedCustomerId,
        CreateNotificationRequest request,
        CancellationToken cancellationToken = default)
    {
        if (authenticatedCustomerId == Guid.Empty ||
            request.CustomerId != authenticatedCustomerId)
        {
            throw new UnauthorizedAccessException(
                "Customers can only create notifications for their own account.");
        }

        var customer = await _dbContext.Customers
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.UserId == authenticatedCustomerId,
                cancellationToken);

        var allowedRecipient = customer is null
            ? null
            : request.Channel switch
            {
                NotificationChannel.SMS => customer.MobileNumber,
                NotificationChannel.EMAIL => customer.EmailAddress,
                NotificationChannel.PUSH => authenticatedCustomerId.ToString("D"),
                _ => null
            };

        if (string.IsNullOrWhiteSpace(allowedRecipient) ||
            !string.Equals(
                allowedRecipient,
                request.Recipient,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                "The recipient must match the customer's registered contact for this channel.");
        }

        return await CreateAsync(request, cancellationToken);
    }

    public async Task<NotificationResponse?> GetByIdAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        var notification = await _dbContext.Notifications
            .AsNoTracking()
            .FirstOrDefaultAsync(n => n.Id == id, cancellationToken);

        return notification == null ? null : ToResponse(notification);
    }

    public async Task<IReadOnlyList<NotificationResponse>> GetByCustomerAsync(
        Guid customerId,
        CancellationToken cancellationToken = default)
    {
        var notifications = await _dbContext.Notifications
            .AsNoTracking()
            .Where(n => n.CustomerId == customerId)
            .OrderByDescending(n => n.CreatedAt)
            .ToListAsync(cancellationToken);

        return notifications.Select(ToResponse).ToList();
    }

    public async Task ProcessPendingAsync(
        CancellationToken cancellationToken = default)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var batchSize = Math.Clamp(_options.BatchSize, 1, 500);
        var pendingStatus = NotificationStatus.PENDING.ToString();
        var processingStatus = NotificationStatus.PROCESSING.ToString();

        var dueIds = await _dbContext.Notifications
            .AsNoTracking()
            .Where(n =>
                (n.Status == pendingStatus && (n.NextAttemptAt == null || n.NextAttemptAt <= now)) ||
                (n.Status == processingStatus && n.ClaimedUntil != null && n.ClaimedUntil <= now))
            .OrderBy(n => n.CreatedAt)
            .Select(n => n.Id)
            .Take(batchSize)
            .ToListAsync(cancellationToken);

        foreach (var notificationId in dueIds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await ProcessNotificationByIdAsync(notificationId, cancellationToken);
        }
    }

    public async Task<bool> ProcessNotificationByIdAsync(
        Guid notificationId,
        CancellationToken cancellationToken = default)
    {
        // Step 1: Atomically claim the notification row with a bounded lease so multiple
        // workers never send the same notification simultaneously (no DB transaction held open
        // while calling external notification providers).
        var claimed = await TryClaimNotificationAsync(notificationId, cancellationToken);
        if (claimed is null)
        {
            return false;
        }

        // Step 2: Execute external provider I/O outside any database transaction.
        Exception? deliveryFailure = null;
        try
        {
            if (!Enum.TryParse<NotificationChannel>(claimed.Channel, true, out var channel))
            {
                throw new InvalidOperationException("Unsupported notification channel.");
            }

            var sender = _senders.FirstOrDefault(s => s.Channel == channel)
                ?? throw new InvalidOperationException($"No sender registered for {channel}.");

            await sender.SendAsync(
                claimed.Recipient,
                claimed.Message,
                claimed.Id.ToString("D"),
                cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Release lease back to PENDING on graceful shutdown without burning a retry attempt.
            await ReleaseAbortedClaimAsync(claimed.Id, CancellationToken.None);
            throw;
        }
        catch (Exception exception)
        {
            deliveryFailure = exception;
        }

        // Step 3: Durably record delivery outcome and release the worker claim.
        await RecordDeliveryOutcomeAsync(claimed.Id, deliveryFailure, cancellationToken);
        return true;
    }

    private async Task<Notification?> TryClaimNotificationAsync(
        Guid notificationId,
        CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var leaseUntil = now.AddSeconds(Math.Max(10, _options.ClaimLeaseSeconds));
        var pendingStatus = NotificationStatus.PENDING.ToString();
        var processingStatus = NotificationStatus.PROCESSING.ToString();

        if (_dbContext.Database.IsRelational())
        {
            var rowsAffected = await _dbContext.Notifications
                .Where(n =>
                    n.Id == notificationId &&
                    ((n.Status == pendingStatus && (n.NextAttemptAt == null || n.NextAttemptAt <= now)) ||
                     (n.Status == processingStatus && n.ClaimedUntil != null && n.ClaimedUntil <= now)))
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(n => n.Status, processingStatus)
                        .SetProperty(n => n.ClaimOwner, _workerOwner)
                        .SetProperty(n => n.ClaimedUntil, leaseUntil),
                    cancellationToken);

            if (rowsAffected != 1)
            {
                return null;
            }

            return await _dbContext.Notifications
                .AsNoTracking()
                .SingleOrDefaultAsync(n => n.Id == notificationId, cancellationToken);
        }

        using var _ = await InMemoryClaimGate.AcquireAsync(notificationId, cancellationToken);
        var entity = await _dbContext.Notifications
            .SingleOrDefaultAsync(n => n.Id == notificationId, cancellationToken);
        if (entity is null)
        {
            return null;
        }

        var isClaimable =
            (entity.Status == pendingStatus && (entity.NextAttemptAt is null || entity.NextAttemptAt <= now)) ||
            (entity.Status == processingStatus && entity.ClaimedUntil is not null && entity.ClaimedUntil <= now);

        if (!isClaimable)
        {
            return null;
        }

        entity.Status = processingStatus;
        entity.ClaimOwner = _workerOwner;
        entity.ClaimedUntil = leaseUntil;
        await _dbContext.SaveChangesAsync(cancellationToken);

        return new Notification
        {
            Id = entity.Id,
            PaymentId = entity.PaymentId,
            CustomerId = entity.CustomerId,
            Channel = entity.Channel,
            Recipient = entity.Recipient,
            Message = entity.Message,
            RetryCount = entity.RetryCount,
            AttemptCount = entity.AttemptCount
        };
    }

    private async Task RecordDeliveryOutcomeAsync(
        Guid notificationId,
        Exception? deliveryFailure,
        CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var maxRetries = Math.Max(0, _options.MaxRetries);

        var entity = await _dbContext.Notifications
            .SingleOrDefaultAsync(n => n.Id == notificationId && n.ClaimOwner == _workerOwner, cancellationToken);
        if (entity is null)
        {
            _logger.LogWarning(
                "Notification {NotificationId} claim owned by {WorkerOwner} expired or was reassigned before outcome persistence.",
                notificationId,
                _workerOwner);
            return;
        }

        entity.AttemptCount++;
        entity.ClaimOwner = null;
        entity.ClaimedUntil = null;

        if (deliveryFailure is null)
        {
            entity.Status = NotificationStatus.DELIVERED.ToString();
            entity.DeliveredAt = now;
            entity.NextAttemptAt = null;
            entity.LastError = null;
        }
        else
        {
            entity.LastError = SanitizeError(deliveryFailure);
            if (entity.RetryCount < maxRetries)
            {
                entity.RetryCount++;
                var delay = _options.GetRetryDelay(entity.RetryCount);
                entity.NextAttemptAt = now.Add(delay);
                entity.Status = NotificationStatus.PENDING.ToString();

                _logger.LogWarning(
                    "Notification {NotificationId} ({Channel}) delivery attempt {AttemptCount} failed; scheduled retry {RetryCount}/{MaxRetries} at {NextAttemptAt:O}.",
                    entity.Id,
                    entity.Channel,
                    entity.AttemptCount,
                    entity.RetryCount,
                    maxRetries,
                    entity.NextAttemptAt);
            }
            else
            {
                entity.Status = NotificationStatus.UNDELIVERED.ToString();
                entity.NextAttemptAt = null;

                _logger.LogError(
                    "Notification {NotificationId} ({Channel}) for payment {PaymentId} exhausted all {MaxRetries} retries after {AttemptCount} attempts and is marked UNDELIVERED.",
                    entity.Id,
                    entity.Channel,
                    entity.PaymentId,
                    maxRetries,
                    entity.AttemptCount);
            }
        }

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task ReleaseAbortedClaimAsync(
        Guid notificationId,
        CancellationToken cancellationToken)
    {
        try
        {
            if (_dbContext.Database.IsRelational())
            {
                await _dbContext.Notifications
                    .Where(n => n.Id == notificationId && n.ClaimOwner == _workerOwner)
                    .ExecuteUpdateAsync(
                        setters => setters
                            .SetProperty(n => n.Status, NotificationStatus.PENDING.ToString())
                            .SetProperty(n => n.ClaimOwner, (string?)null)
                            .SetProperty(n => n.ClaimedUntil, (DateTime?)null),
                        cancellationToken);
                return;
            }

            var entity = await _dbContext.Notifications
                .SingleOrDefaultAsync(n => n.Id == notificationId && n.ClaimOwner == _workerOwner, cancellationToken);
            if (entity is not null)
            {
                entity.Status = NotificationStatus.PENDING.ToString();
                entity.ClaimOwner = null;
                entity.ClaimedUntil = null;
                await _dbContext.SaveChangesAsync(cancellationToken);
            }
        }
        catch (Exception exception)
        {
            _logger.LogWarning(
                exception,
                "Could not release aborted claim for notification {NotificationId}; lease timeout will recover it.",
                notificationId);
        }
    }

    private static string SanitizeError(Exception exception)
    {
        var message = string.IsNullOrWhiteSpace(exception.Message)
            ? exception.GetType().Name
            : exception.Message.Trim();
        return message.Length <= 500 ? message : message[..500];
    }

    private static NotificationResponse ToResponse(Notification notification) =>
        new(
            notification.Id,
            notification.PaymentId,
            notification.CustomerId,
            notification.Channel,
            notification.Recipient,
            notification.Message,
            notification.RetryCount,
            notification.Status,
            notification.CreatedAt,
            notification.DeliveredAt,
            notification.LastError);
}
