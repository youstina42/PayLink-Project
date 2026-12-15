namespace PayLink.Api.Modules.Notifications.Domain;

public enum NotificationChannel
{
    SMS,
    EMAIL,
    PUSH
}

public enum NotificationStatus
{
    PENDING,
    PROCESSING,
    DELIVERED,
    UNDELIVERED
}
