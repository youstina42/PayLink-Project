
namespace PayLink.Api.Modules.Notifications.Application.Services;

public static class NotificationTemplates
{
    private static readonly Dictionary<string, string> Templates = new()
    {
        ["PaymentCompleted"] =
            "Hello {CustomerName}, your payment {PaymentReference} " +
            "of {Amount} {Currency} was completed successfully.",

        ["PaymentFailed"] =
            "Hello {CustomerName}, your payment {PaymentReference} " +
            "of {Amount} {Currency} has failed.",

        ["PaymentFailedWithReason"] =
            "Hello {CustomerName}, your payment {PaymentReference} " +
            "of {Amount} {Currency} has failed. Reason: {Reason}.",

        ["PaymentPending"] =
            "Hello {CustomerName}, your payment {PaymentReference} is pending."
    };

    public static string Render(
        string templateKey,
        Dictionary<string, string> values)
    {
        if (!Templates.TryGetValue(templateKey, out var template))
        {
            throw new ArgumentException(
                $"Template '{templateKey}' does not exist.");
        }

        foreach (var value in values)
        {
            template = template.Replace(
                "{" + value.Key + "}",
                value.Value,
                StringComparison.OrdinalIgnoreCase);
        }

        return template;
    }
}
