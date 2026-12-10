
using PayLink.Api.Modules.Notifications.Domain;

namespace PayLink.Api.Modules.Notifications.Application.DTOs;

public sealed record CreateNotificationRequest(
    Guid PaymentId,
    Guid CustomerId,
    NotificationChannel Channel,
    string Recipient,
    string TemplateKey,
    Dictionary<string, string> Values);

public sealed record NotificationResponse(
    Guid Id,
    Guid PaymentId,
    Guid CustomerId,
    string Channel,
    string Recipient,
    string Message,
    int RetryCount,
    string Status,
    DateTime CreatedAt,
    DateTime? DeliveredAt,
    string? LastError);
