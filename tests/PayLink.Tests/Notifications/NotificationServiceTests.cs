using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using PayLink.Api.Data;
using PayLink.Api.Modules.Notifications.Application.DTOs;
using PayLink.Api.Modules.Notifications.Application.Interfaces;
using PayLink.Api.Modules.Notifications.Application.Services;
using PayLink.Api.Modules.Notifications.Domain;

namespace PayLink.Tests.Notifications;

public sealed class NotificationServiceTests
{
    [Fact]
    public async Task Sms_email_and_push_notifications_are_delivered()
    {
        var options = new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        await using var db = new PayLinkDbContext(options);
        var paymentId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        db.Payments.Add(new Payment
        {
            Id = paymentId,
            CustomerId = customerId,
            Reference = "PL-CHANNELS",
            ServiceId = Guid.NewGuid(),
            Amount = 10m,
            State = "Completed"
        });
        await db.SaveChangesAsync();

        var senders = new[]
        {
            new RecordingSender(NotificationChannel.SMS),
            new RecordingSender(NotificationChannel.EMAIL),
            new RecordingSender(NotificationChannel.PUSH)
        };
        var service = new NotificationService(db, senders);

        foreach (var channel in Enum.GetValues<NotificationChannel>())
        {
            await service.CreateAsync(new CreateNotificationRequest(
                paymentId,
                customerId,
                channel,
                $"{channel.ToString().ToLowerInvariant()}-recipient",
                "PaymentCompleted",
                TemplateValues("PL-CHANNELS")));
        }

        await service.ProcessPendingAsync();

        var notifications = await db.Notifications
            .AsNoTracking()
            .ToListAsync();

        Assert.Equal(3, notifications.Count);
        Assert.All(notifications, notification =>
            Assert.Equal(
                NotificationStatus.DELIVERED.ToString(),
                notification.Status));
        Assert.All(senders, sender => Assert.Single(sender.Messages));
    }

    [Fact]
    public void Payment_completed_template_renders_all_values()
    {
        var message = NotificationTemplates.Render(
            "PaymentCompleted",
            new Dictionary<string, string>
            {
                ["CustomerName"] = "Mona",
                ["PaymentReference"] = "PL-1",
                ["Amount"] = "100.00",
                ["Currency"] = "EGP"
            });

        Assert.Contains("Mona", message);
        Assert.Contains("PL-1", message);
        Assert.Contains("100.00 EGP", message);
        Assert.Contains("completed successfully", message);
    }

    [Fact]
    public async Task Failed_delivery_is_marked_undelivered_after_three_retries()
    {
        var options = new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        await using var db = new PayLinkDbContext(options);

        var paymentId = Guid.NewGuid();
        var customerId = Guid.NewGuid();

        db.Payments.Add(new Payment
        {
            Id = paymentId,
            CustomerId = customerId,
            Reference = "PL-RETRY",
            ServiceId = Guid.NewGuid(),
            Amount = 10m,
            Total = 10m,
            State = "Completed",
            CreatedAt = DateTime.UtcNow
        });

        await db.SaveChangesAsync();

        var service = new NotificationService(
            db,
            [new FailingSmsSender()],
            logger: NullLogger<NotificationService>.Instance);

        var created = await service.CreateAsync(
            new CreateNotificationRequest(
                paymentId,
                customerId,
                NotificationChannel.SMS,
                "+201000000000",
                "PaymentCompleted",
                new Dictionary<string, string>
                {
                    ["CustomerName"] = "Mona",
                    ["PaymentReference"] = "PL-RETRY",
                    ["Amount"] = "10.00",
                    ["Currency"] = "EGP"
                }));

        for (var attempt = 0; attempt < 4; attempt++)
        {
            var row = await db.Notifications
                .SingleAsync(x => x.Id == created.Id);

            row.NextAttemptAt = DateTime.UtcNow.AddSeconds(-1);

            await db.SaveChangesAsync();

            await service.ProcessPendingAsync();
        }

        var final = await db.Notifications
            .AsNoTracking()
            .SingleAsync(x => x.Id == created.Id);

        Assert.Equal(3, final.RetryCount);

        Assert.Equal(
            NotificationStatus.UNDELIVERED.ToString(),
            final.Status);

        Assert.Null(final.NextAttemptAt);
    }

    [Fact]
    public async Task Notification_is_delivered_if_a_retry_succeeds()
    {
        var options = new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        await using var db = new PayLinkDbContext(options);
        var paymentId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        db.Payments.Add(new Payment
        {
            Id = paymentId,
            CustomerId = customerId,
            Reference = "PL-RECOVER",
            ServiceId = Guid.NewGuid(),
            Amount = 10m,
            State = "Completed"
        });
        await db.SaveChangesAsync();

        var sender = new FailOnceSmsSender();
        var service = new NotificationService(db, [sender]);
        var created = await service.CreateAsync(new CreateNotificationRequest(
            paymentId,
            customerId,
            NotificationChannel.SMS,
            "+201000000000",
            "PaymentCompleted",
            TemplateValues("PL-RECOVER")));

        await service.ProcessPendingAsync();
        Assert.Equal(
            "Completed",
            await db.Payments
                .Where(x => x.Id == paymentId)
                .Select(x => x.State)
                .SingleAsync());

        var pending = await db.Notifications.SingleAsync(x => x.Id == created.Id);
        pending.NextAttemptAt = DateTime.UtcNow.AddSeconds(-1);
        await db.SaveChangesAsync();

        await service.ProcessPendingAsync();

        var delivered = await db.Notifications
            .AsNoTracking()
            .SingleAsync(x => x.Id == created.Id);
        Assert.Equal(1, delivered.RetryCount);
        Assert.Equal(NotificationStatus.DELIVERED.ToString(), delivered.Status);
        Assert.Equal(2, sender.Attempts);
    }

    private static Dictionary<string, string> TemplateValues(string reference) =>
        new()
        {
            ["CustomerName"] = "Mona",
            ["PaymentReference"] = reference,
            ["Amount"] = "10.00",
            ["Currency"] = "EGP"
        };

    private sealed class FailingSmsSender : INotificationSender
    {
        public NotificationChannel Channel =>
            NotificationChannel.SMS;

        public Task SendAsync(
            string recipient,
            string message,
            CancellationToken cancellationToken = default)
        {
            throw new InvalidOperationException(
                "SMS provider is unavailable.");
        }
    }

    private sealed class FailOnceSmsSender : INotificationSender
    {
        public NotificationChannel Channel => NotificationChannel.SMS;
        public int Attempts { get; private set; }

        public Task SendAsync(
            string recipient,
            string message,
            CancellationToken cancellationToken = default)
        {
            Attempts++;
            if (Attempts == 1)
            {
                throw new InvalidOperationException("Temporary SMS outage.");
            }

            return Task.CompletedTask;
        }
    }

    private sealed class RecordingSender(NotificationChannel channel) : INotificationSender
    {
        public NotificationChannel Channel { get; } = channel;
        public List<string> Messages { get; } = [];

        public Task SendAsync(
            string recipient,
            string message,
            CancellationToken cancellationToken = default)
        {
            Messages.Add(message);
            return Task.CompletedTask;
        }
    }
}
