using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using PayLink.Api.Data;
using PayLink.Api.Modules.Notifications.Application.DTOs;
using PayLink.Api.Modules.Notifications.Application.Interfaces;
using PayLink.Api.Modules.Notifications.Domain;

namespace PayLink.Api.Modules.Notifications.Application.Services;

public sealed class NotificationService : INotificationService
{
    private const int MaxRetries = 3;

    private readonly PayLinkDbContext _dbContext;
    private readonly IEnumerable<INotificationSender> _senders;
    private readonly INotificationQueue? _queue;
    private readonly ILogger<NotificationService> _logger;

    public NotificationService(
        PayLinkDbContext dbContext,
        IEnumerable<INotificationSender> senders,
        INotificationQueue? queue = null,
        ILogger<NotificationService>? logger = null)
    {
        _dbContext = dbContext;
        _senders = senders;
        _queue = queue;
        _logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<NotificationService>.Instance;
    }

    public async Task<NotificationResponse> CreateAsync(
        CreateNotificationRequest request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.Recipient))
            throw new ArgumentException("Recipient is required.");

        if (!Enum.IsDefined(request.Channel))
            throw new ArgumentException("Invalid notification channel.");

        var paymentExists = await _dbContext.Payments.AnyAsync(
            p => p.Id == request.PaymentId &&
                 p.CustomerId == request.CustomerId,
            cancellationToken);

        if (!paymentExists)
            throw new InvalidOperationException(
                "Payment does not exist or does not belong to this customer.");

        var message = NotificationTemplates.Render(
            request.TemplateKey,
            request.Values);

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
            Status = NotificationStatus.PENDING.ToString(),
            CreatedAt = DateTime.UtcNow,
            NextAttemptAt = DateTime.UtcNow
        };

        _dbContext.Notifications.Add(notification);
        await _dbContext.SaveChangesAsync(cancellationToken);

        // SQL is the durable source of truth. RabbitMQ is a wake-up queue.
        // If RabbitMQ is unavailable, the background worker still finds this row.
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
                _logger.LogWarning(exception,
                    "Could not publish notification {NotificationId} to RabbitMQ; database polling will retry it.",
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
        var now = DateTime.UtcNow;

        var pendingNotifications = await _dbContext.Notifications
            .Where(n =>
                n.Status == NotificationStatus.PENDING.ToString() &&
                (n.NextAttemptAt == null || n.NextAttemptAt <= now))
            .OrderBy(n => n.CreatedAt)
            .Take(50)
            .ToListAsync(cancellationToken);

        foreach (var notification in pendingNotifications)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                if (!Enum.TryParse<NotificationChannel>(
                    notification.Channel, true, out var channel))
                {
                    throw new InvalidOperationException(
                        "Unsupported notification channel.");
                }

                var sender = _senders.FirstOrDefault(s => s.Channel == channel);

                if (sender == null)
                    throw new InvalidOperationException(
                        $"No sender registered for {channel}.");

                await sender.SendAsync(
                    notification.Recipient,
                    notification.Message,
                    cancellationToken);

                notification.Status =
                    NotificationStatus.DELIVERED.ToString();

                notification.DeliveredAt = DateTime.UtcNow;
                notification.NextAttemptAt = null;
                notification.LastError = null;
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                notification.LastError = exception.Message;

                if (notification.RetryCount < MaxRetries)
                {
                    notification.RetryCount++;

                    var delayMinutes = Math.Pow(
                        2, notification.RetryCount - 1);

                    notification.NextAttemptAt =
                        DateTime.UtcNow.AddMinutes(delayMinutes);

                    notification.Status =
                        NotificationStatus.PENDING.ToString();
                }
                else
                {
                    notification.Status =
                        NotificationStatus.UNDELIVERED.ToString();

                    notification.NextAttemptAt = null;
                }
            }

            await _dbContext.SaveChangesAsync(cancellationToken);
        }
    }

    private static NotificationResponse ToResponse(
        Notification notification)
    {
        return new NotificationResponse(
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
}
