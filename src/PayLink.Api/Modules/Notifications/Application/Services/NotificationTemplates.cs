namespace PayLink.Api.Modules.Notifications.Application.Services;

public static class NotificationTemplates
{
    private static readonly IReadOnlyDictionary<string, string> Templates =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["PaymentCompleted"] =
                "Hello {CustomerName}, your payment {PaymentReference} of {Amount} {Currency} was completed successfully.",

            ["PaymentFailed"] =
                "Hello {CustomerName}, your payment {PaymentReference} of {Amount} {Currency} has failed.",

            ["PaymentFailedWithReason"] =
                "Hello {CustomerName}, your payment {PaymentReference} of {Amount} {Currency} has failed. Reason: {Reason}.",

            ["PaymentPending"] =
                "Hello {CustomerName}, your payment {PaymentReference} is pending.",

            ["PaymentUnknown"] =
                "Hello {CustomerName}, your payment {PaymentReference} of {Amount} {Currency} is still being processed. Your funds remain safely held while we confirm the outcome."
        };

    public static string Render(
        string templateKey,
        Dictionary<string, string> values)
    {
        if (!Templates.TryGetValue(templateKey, out var template))
        {
            throw new ArgumentException(
                $"Template '{templateKey}' does not exist.",
                nameof(templateKey));
        }

        foreach (var value in values)
        {
            template = template.Replace(
                "{" + value.Key + "}",
                value.Value ?? string.Empty,
                StringComparison.OrdinalIgnoreCase);
        }

        var unresolved = System.Text.RegularExpressions.Regex.Match(
            template, @"\{[^{}]+\}");

        if (unresolved.Success)
        {
            throw new ArgumentException(
                $"Template value '{unresolved.Value}' was not provided.",
                nameof(values));
        }

        return template;
    }
}
