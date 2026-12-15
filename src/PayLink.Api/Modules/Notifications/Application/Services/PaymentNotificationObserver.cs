using System.Globalization;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using PayLink.Api.Data;
using PayLink.Api.Modules.Notifications.Application.Interfaces;
using PayLink.Api.Modules.Notifications.Domain;
using PayLink.Api.Modules.Payments.Domain;

namespace PayLink.Api.Modules.Notifications.Application.Services;

public sealed class PaymentNotificationObserver
{
    private readonly PayLinkDbContext _db;
    private readonly INotificationQueue _queue;
    private readonly ILogger<PaymentNotificationObserver> _logger;
    private readonly TimeProvider _timeProvider;

    public PaymentNotificationObserver(
        PayLinkDbContext db,
        INotificationQueue queue,
        ILogger<PaymentNotificationObserver> logger,
        TimeProvider? timeProvider = null)
    {
        _db = db;
        _queue = queue;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task ProcessPendingEventsAsync(
        CancellationToken cancellationToken = default)
    {
        var candidateEvents = await (
            from history in _db.PaymentHistoryEvents.AsNoTracking()
            join payment in _db.Payments.AsNoTracking()
                on history.PaymentId equals payment.Id
            join customer in _db.Customers.AsNoTracking()
                on payment.CustomerId equals customer.UserId
            join user in _db.Users.AsNoTracking()
                on customer.UserId equals user.Id
            where (history.ToState == PaymentStates.Completed ||
                   history.ToState == PaymentStates.Failed ||
                   (history.ToState == PaymentStates.Unknown && history.FromState != PaymentStates.Unknown)) &&
                  !_db.Notifications.Any(
                      notification => notification.PaymentHistoryEventId == history.Id)
            orderby history.At, history.SequenceNumber
            select new { History = history, Payment = payment, Customer = customer, User = user })
            .Take(100)
            .ToListAsync(cancellationToken);

        if (candidateEvents.Count == 0)
        {
            return;
        }

        // Order events per payment deterministically via PaymentHistoryOrdering so
        // identical-timestamp transitions never produce contradictory notifications.
        var candidatePaymentIds = candidateEvents.Select(e => e.Payment.Id).Distinct().ToArray();
        var allHistoryForPayments = await _db.PaymentHistoryEvents
            .AsNoTracking()
            .Where(h => candidatePaymentIds.Contains(h.PaymentId))
            .ToListAsync(cancellationToken);

        var orderedHistoryByPayment = allHistoryForPayments
            .GroupBy(h => h.PaymentId)
            .ToDictionary(g => g.Key, g => PaymentHistoryOrdering.Order(g));

        var orderedCandidates = candidateEvents
            .GroupBy(e => e.Payment.Id)
            .SelectMany(group =>
            {
                if (!orderedHistoryByPayment.TryGetValue(group.Key, out var fullOrder))
                {
                    return group.OrderBy(x => x.History.At).ThenBy(x => x.History.SequenceNumber);
                }

                var indexById = fullOrder
                    .Select((evt, idx) => (evt.Id, idx))
                    .ToDictionary(pair => pair.Id, pair => pair.idx);

                return group.OrderBy(x => indexById.GetValueOrDefault(x.History.Id, int.MaxValue));
            })
            .ToList();

        foreach (var paymentEvent in orderedCandidates)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var toState = paymentEvent.History.ToState;
            var isUnknown = string.Equals(toState, PaymentStates.Unknown, StringComparison.Ordinal);

            // Avoid contradictory stale "still processing" notifications once the payment has already settled.
            if (isUnknown && IsPaymentAlreadyTerminal(paymentEvent.Payment, orderedHistoryByPayment))
            {
                continue;
            }

            var isCompleted = string.Equals(toState, PaymentStates.Completed, StringComparison.Ordinal);
            var templateKey = isCompleted
                ? "PaymentCompleted"
                : isUnknown
                    ? "PaymentUnknown"
                    : "PaymentFailedWithReason";

            var values = new Dictionary<string, string>
            {
                ["CustomerName"] = paymentEvent.User.Name,
                ["PaymentReference"] = paymentEvent.Payment.Reference,
                ["Amount"] = paymentEvent.Payment.Amount.ToString(
                    "F2", CultureInfo.InvariantCulture),
                ["Currency"] = "EGP"
            };

            if (!isCompleted && !isUnknown)
            {
                values["Reason"] =
                    paymentEvent.Payment.RejectionReason ??
                    paymentEvent.History.ErrorCode ??
                    "The biller refused the payment.";
            }

            var now = _timeProvider.GetUtcNow().UtcDateTime;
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
                    values,
                    now));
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
                    values,
                    now));
            }

            notifications.Add(CreateNotification(
                paymentEvent.History.Id,
                paymentEvent.Payment.Id,
                paymentEvent.Customer.UserId,
                NotificationChannel.PUSH,
                paymentEvent.Customer.UserId.ToString("D"),
                templateKey,
                values,
                now));

            try
            {
                _db.Notifications.AddRange(notifications);
                await _db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (IsUniqueConstraintViolation(exception))
            {
                // Another worker instance concurrently observed the same PaymentHistoryEventId.
                _db.ChangeTracker.Clear();
                _logger.LogInformation(
                    "Concurrent notification observer already persisted notifications for event {PaymentHistoryEventId}.",
                    paymentEvent.History.Id);
                continue;
            }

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
                        "Could not publish notification {NotificationId} to RabbitMQ; database polling will recover it.",
                        notification.Id);
                }
            }
        }
    }

    private static bool IsPaymentAlreadyTerminal(
        Payment payment,
        IReadOnlyDictionary<Guid, IReadOnlyList<PaymentHistoryEvent>> orderedHistoryByPayment)
    {
        if (payment.State is PaymentStates.Completed or PaymentStates.Failed or PaymentStates.Refunded or PaymentStates.Rejected)
        {
            return true;
        }

        return orderedHistoryByPayment.TryGetValue(payment.Id, out var history) &&
               history.Any(h => h.ToState is PaymentStates.Completed or PaymentStates.Failed or PaymentStates.Refunded);
    }

    private static Notification CreateNotification(
        Guid paymentHistoryEventId,
        Guid paymentId,
        Guid customerId,
        NotificationChannel channel,
        string recipient,
        string templateKey,
        Dictionary<string, string> values,
        DateTime now)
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
            AttemptCount = 0,
            Status = NotificationStatus.PENDING.ToString(),
            CreatedAt = now,
            NextAttemptAt = now
        };
    }

    private static bool IsUniqueConstraintViolation(DbUpdateException exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqlException sqlException && sqlException.Number is 2601 or 2627)
            {
                return true;
            }
        }

        return false;
    }
}
