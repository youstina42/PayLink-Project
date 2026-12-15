using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using PayLink.Api.Data;
using PayLink.Api.Modules.Notifications.Application.Interfaces;
using PayLink.Api.Modules.Notifications.Domain;

namespace PayLink.Api.Modules.Notifications.Application.Services;

public sealed class PaymentNotificationObserver
{
    private readonly PayLinkDbContext _db;
    private readonly INotificationQueue _queue;
    private readonly ILogger<PaymentNotificationObserver> _logger;

    public PaymentNotificationObserver(
        PayLinkDbContext db,
        INotificationQueue queue,
        ILogger<PaymentNotificationObserver> logger)
    {
        _db = db;
        _queue = queue;
        _logger = logger;
    }

    public async Task ProcessPendingEventsAsync(
        CancellationToken cancellationToken = default)
    {
        var events = await (
            from history in _db.PaymentHistoryEvents.AsNoTracking()
            join payment in _db.Payments.AsNoTracking()
                on history.PaymentId equals payment.Id
            join customer in _db.Customers.AsNoTracking()
                on payment.CustomerId equals customer.UserId
            join user in _db.Users.AsNoTracking()
                on customer.UserId equals user.Id
            where (history.ToState == "Completed" || history.ToState == "Failed") &&
                  !_db.Notifications.Any(
                      notification => notification.PaymentHistoryEventId == history.Id)
            orderby history.At, history.SequenceNumber
            select new { History = history, Payment = payment, Customer = customer, User = user })
            .Take(100)
            .ToListAsync(cancellationToken);

        foreach (var paymentEvent in events)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var completed = paymentEvent.History.ToState == "Completed";
            var templateKey = completed
                ? "PaymentCompleted"
                : "PaymentFailedWithReason";
            var values = new Dictionary<string, string>
            {
                ["CustomerName"] = paymentEvent.User.Name,
                ["PaymentReference"] = paymentEvent.Payment.Reference,
                ["Amount"] = paymentEvent.Payment.Amount.ToString(
                    "F2", CultureInfo.InvariantCulture),
                ["Currency"] = "EGP"
            };

            if (!completed)
            {
                values["Reason"] =
                    paymentEvent.Payment.RejectionReason ??
                    paymentEvent.History.ErrorCode ??
                    "The biller refused the payment.";
            }

            var notifications = new List<Notification>();
            if (!string.IsNullOrWhiteSpace(paymentEvent.Customer.MobileNumber))
            {
                notifications.Add(CreateNotification(
                    paymentEvent.History.Id,
                    paymentEvent.Payment.Id,
                    paymentEvent.Customer.UserId,
                    NotificationChannel.SMS,
                    paymentEvent.Customer.MobileNumber,
                    templateKey,
                    values));
            }
            else
            {
                _logger.LogWarning(
                    "No SMS notification was created for payment {PaymentId}: customer mobile number is missing.",
                    paymentEvent.Payment.Id);
            }

            if (!string.IsNullOrWhiteSpace(paymentEvent.Customer.EmailAddress))
            {
                notifications.Add(CreateNotification(
                    paymentEvent.History.Id,
                    paymentEvent.Payment.Id,
                    paymentEvent.Customer.UserId,
                    NotificationChannel.EMAIL,
                    paymentEvent.Customer.EmailAddress,
                    templateKey,
                    values));
            }

            notifications.Add(CreateNotification(
                paymentEvent.History.Id,
                paymentEvent.Payment.Id,
                paymentEvent.Customer.UserId,
                NotificationChannel.PUSH,
                paymentEvent.Customer.UserId.ToString("D"),
                templateKey,
                values));

            _db.Notifications.AddRange(notifications);
            await _db.SaveChangesAsync(cancellationToken);

            foreach (var notification in notifications)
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
                        "Could not publish notification {NotificationId}; database polling will retry it.",
                        notification.Id);
                }
            }
        }
    }

    private static Notification CreateNotification(
        Guid paymentHistoryEventId,
        Guid paymentId,
        Guid customerId,
        NotificationChannel channel,
        string recipient,
        string templateKey,
        Dictionary<string, string> values)
    {
        return new Notification
        {
            Id = Guid.NewGuid(),
            PaymentHistoryEventId = paymentHistoryEventId,
            PaymentId = paymentId,
            CustomerId = customerId,
            ChannelCode = (int)channel,
            Channel = channel.ToString(),
            Recipient = recipient,
            TemplateKey = templateKey,
            Message = NotificationTemplates.Render(templateKey, values),
            RetryCount = 0,
            Status = NotificationStatus.PENDING.ToString(),
            CreatedAt = DateTime.UtcNow,
            NextAttemptAt = DateTime.UtcNow
        };
    }
}
