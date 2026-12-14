using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using PayLink.Api.Data;
using PayLink.Api.Modules.Notifications.Application.Services;
using PayLink.Api.Modules.Notifications.Application.Interfaces;

namespace PayLink.Tests.Notifications;

public sealed class PaymentNotificationObserverTests
{
    [Theory]
    [InlineData("Completed", "PaymentCompleted")]
    [InlineData("Failed", "PaymentFailedWithReason")]
    public async Task Terminal_payment_event_queues_notifications_once(
        string toState,
        string expectedTemplate)
    {
        var options = new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        await using var db = new PayLinkDbContext(options);
        var customerId = Guid.NewGuid();
        var paymentId = Guid.NewGuid();
        var eventId = Guid.NewGuid();

        db.Users.Add(new User
        {
            Id = customerId,
            Name = "Mona",
            Role = "Customer"
        });
        db.Customers.Add(new Customer
        {
            UserId = customerId,
            MobileNumber = "+201000000000",
            EmailAddress = "mona@example.test"
        });
        db.Payments.Add(new Payment
        {
            Id = paymentId,
            CustomerId = customerId,
            Reference = "PL-OBSERVER",
            ServiceId = Guid.NewGuid(),
            Amount = 25m,
            State = toState == "Failed" ? "Refunded" : toState,
            RejectionReason = toState == "Failed" ? "Biller unavailable" : null
        });
        db.PaymentHistoryEvents.Add(new PaymentHistoryEvent
        {
            Id = eventId,
            PaymentId = paymentId,
            FromState = "SentToBiller",
            ToState = toState,
            At = DateTime.UtcNow
        });
        await db.SaveChangesAsync();

        var queue = new RecordingNotificationQueue();
        var observer = new PaymentNotificationObserver(
            db, queue, NullLogger<PaymentNotificationObserver>.Instance);

        await observer.ProcessPendingEventsAsync();
        await observer.ProcessPendingEventsAsync();

        var notifications = await db.Notifications
            .AsNoTracking()
            .Where(item => item.PaymentHistoryEventId == eventId)
            .ToListAsync();

        Assert.Equal(3, notifications.Count);
        Assert.Contains(notifications, item => item.Channel == "SMS");
        Assert.Contains(notifications, item =>
            item.Channel == "EMAIL" &&
            item.Recipient == "mona@example.test");
        Assert.Contains(notifications, item => item.Channel == "PUSH");
        Assert.All(notifications, item => Assert.Equal(expectedTemplate, item.TemplateKey));
        Assert.Equal(3, queue.PublishedIds.Count);
    }

    private sealed class RecordingNotificationQueue : INotificationQueue
    {
        public List<Guid> PublishedIds { get; } = [];

        public Task PublishAsync(
            Guid notificationId,
            CancellationToken cancellationToken = default)
        {
            PublishedIds.Add(notificationId);
            return Task.CompletedTask;
        }

        public Task ConsumeAsync(
            Func<Guid, Task> handler,
            CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }
}
