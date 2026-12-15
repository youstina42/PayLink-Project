using PayLink.Api.Modules.Notifications.Domain;

namespace PayLink.Api.Modules.Notifications.Application.Interfaces;

public interface INotificationSender
{
    NotificationChannel Channel { get; }

    Task SendAsync(
        string recipient,
        string message,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Sends a notification with a deterministic provider idempotency key (the persisted Notification ID).
    /// External providers that support idempotency keys override this method to deduplicate at-least-once
    /// deliveries across broker retries or worker crashes; providers without native idempotency support
    /// fall back to <see cref="SendAsync(string, string, CancellationToken)"/>.
    /// </summary>
    Task SendAsync(
        string recipient,
        string message,
        string idempotencyKey,
        CancellationToken cancellationToken = default) =>
        SendAsync(recipient, message, cancellationToken);
}
