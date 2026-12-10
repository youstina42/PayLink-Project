
using PayLink.Api.Modules.Notifications.Domain;

namespace PayLink.Api.Modules.Notifications.Application.Interfaces;

public interface INotificationSender
{
    NotificationChannel Channel { get; }

    Task SendAsync(
        string recipient,
        string message,
        CancellationToken cancellationToken = default);
}
