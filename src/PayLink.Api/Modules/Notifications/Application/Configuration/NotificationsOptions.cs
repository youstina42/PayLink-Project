namespace PayLink.Api.Modules.Notifications.Application.Configuration;

public sealed class NotificationsOptions
{
    public const string SectionName = "Notifications";

    /// <summary>
    /// Number of retry attempts after the initial failed delivery attempt.
    /// Project brief (Hard Case 5 / US-44): 3 retries before marking UNDELIVERED.
    /// </summary>
    public int MaxRetries { get; set; } = 3;

    /// <summary>
    /// Retry backoff delays in minutes for retry 1, 2, 3...
    /// </summary>
    public int[] RetryDelayMinutes { get; set; } = [1, 2, 4];

    /// <summary>
    /// Duration (seconds) a worker owns a PROCESSING lease before an abandoned claim can be recovered.
    /// </summary>
    public int ClaimLeaseSeconds { get; set; } = 120;

    /// <summary>
    /// Polling interval (seconds) for SQL recovery of missed or retry-due notifications.
    /// </summary>
    public int PollIntervalSeconds { get; set; } = 10;

    /// <summary>
    /// Maximum number of due notifications claimed per polling sweep.
    /// </summary>
    public int BatchSize { get; set; } = 50;

    /// <summary>
    /// Maximum transient consumer retries before routing a failing RabbitMQ delivery to the dead-letter queue.
    /// </summary>
    public int RabbitMqConsumerMaxTransientRetries { get; set; } = 3;

    public TimeSpan GetRetryDelay(int retryNumber)
    {
        if (RetryDelayMinutes is null || RetryDelayMinutes.Length == 0)
        {
            return TimeSpan.FromMinutes(Math.Pow(2, Math.Max(0, retryNumber - 1)));
        }

        var index = Math.Clamp(retryNumber - 1, 0, RetryDelayMinutes.Length - 1);
        return TimeSpan.FromMinutes(Math.Max(1, RetryDelayMinutes[index]));
    }
}
