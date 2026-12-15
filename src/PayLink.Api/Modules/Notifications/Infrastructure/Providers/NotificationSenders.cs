using Microsoft.Extensions.Logging;
using PayLink.Api.Modules.Notifications.Application.Interfaces;
using PayLink.Api.Modules.Notifications.Domain;

namespace PayLink.Api.Modules.Notifications.Infrastructure.Providers;

public sealed class SmsNotificationSender : INotificationSender
{
    private readonly ILogger<SmsNotificationSender> _logger;

    public SmsNotificationSender(ILogger<SmsNotificationSender> logger)
    {
        _logger = logger;
    }

    public NotificationChannel Channel => NotificationChannel.SMS;

    public Task SendAsync(
        string recipient,
        string message,
        CancellationToken cancellationToken = default) =>
        SendAsync(recipient, message, string.Empty, cancellationToken);

    public Task SendAsync(
        string recipient,
        string message,
        string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        _logger.LogInformation(
            "SMS notification simulated (idempotencyKey={IdempotencyKey}, length={Length}).",
            idempotencyKey,
            message.Length);

        return Task.CompletedTask;
    }
}

public sealed class EmailNotificationSender : INotificationSender
{
    private readonly ILogger<EmailNotificationSender> _logger;

    public EmailNotificationSender(ILogger<EmailNotificationSender> logger)
    {
        _logger = logger;
    }

    public NotificationChannel Channel => NotificationChannel.EMAIL;

    public Task SendAsync(
        string recipient,
        string message,
        CancellationToken cancellationToken = default) =>
        SendAsync(recipient, message, string.Empty, cancellationToken);

    public Task SendAsync(
        string recipient,
        string message,
        string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        _logger.LogInformation(
            "Email notification simulated (idempotencyKey={IdempotencyKey}, length={Length}).",
            idempotencyKey,
            message.Length);

        return Task.CompletedTask;
    }
}

public sealed class PushNotificationSender : INotificationSender
{
    private readonly ILogger<PushNotificationSender> _logger;

    public PushNotificationSender(ILogger<PushNotificationSender> logger)
    {
        _logger = logger;
    }

    public NotificationChannel Channel => NotificationChannel.PUSH;

    public Task SendAsync(
        string recipient,
        string message,
        CancellationToken cancellationToken = default) =>
        SendAsync(recipient, message, string.Empty, cancellationToken);

    public Task SendAsync(
        string recipient,
        string message,
        string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        _logger.LogInformation(
            "Push notification simulated (idempotencyKey={IdempotencyKey}, length={Length}).",
            idempotencyKey,
            message.Length);

        return Task.CompletedTask;
    }
}
