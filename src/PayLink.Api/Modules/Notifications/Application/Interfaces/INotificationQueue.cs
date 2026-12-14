namespace PayLink.Api.Modules.Notifications.Application.Interfaces;

public interface INotificationQueue
{
    Task PublishAsync(Guid notificationId, CancellationToken cancellationToken = default);
    Task ConsumeAsync(Func<Guid, Task> handler, CancellationToken cancellationToken = default);
}
