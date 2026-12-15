using PayLink.Api.Modules.Notifications.Application.DTOs;

namespace PayLink.Api.Modules.Notifications.Application.Interfaces;

public interface INotificationService
{
    Task<NotificationResponse> CreateAsync(
        CreateNotificationRequest request,
        CancellationToken cancellationToken = default);

    Task<NotificationResponse> CreateForCustomerAsync(
        Guid authenticatedCustomerId,
        CreateNotificationRequest request,
        CancellationToken cancellationToken = default);

    Task<NotificationResponse?> GetByIdAsync(
        Guid id,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<NotificationResponse>> GetByCustomerAsync(
        Guid customerId,
        CancellationToken cancellationToken = default);

    Task ProcessPendingAsync(
        CancellationToken cancellationToken = default);

    Task<bool> ProcessNotificationByIdAsync(
        Guid notificationId,
        CancellationToken cancellationToken = default);
}
