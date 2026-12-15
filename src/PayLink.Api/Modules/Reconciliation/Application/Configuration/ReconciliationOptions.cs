namespace PayLink.Api.Modules.Reconciliation.Application.Configuration;

public sealed class ReconciliationOptions
{
    public const string SectionName = "Reconciliation";

    public bool Enabled { get; set; } = true;
    public int DailyRunHourUtc { get; set; } = 2;
    public int PollIntervalSeconds { get; set; } = 60;
    public int MaxJobRetries { get; set; } = 3;
    public int[] RetryDelayMinutes { get; set; } = [5, 15, 30];
    public int ClaimLeaseMinutes { get; set; } = 5;
    public string SettlementDirectory { get; set; } = string.Empty;
    public long MaxSettlementFileBytes { get; set; } = 5 * 1024 * 1024;
    public int MaxSettlementRows { get; set; } = 100_000;

    public TimeSpan GetRetryDelay(int attemptNumber)
    {
        if (RetryDelayMinutes is null || RetryDelayMinutes.Length == 0)
        {
            return TimeSpan.FromMinutes(Math.Pow(2, Math.Max(0, attemptNumber - 1)) * 5);
        }

        var index = Math.Clamp(attemptNumber - 1, 0, RetryDelayMinutes.Length - 1);
        return TimeSpan.FromMinutes(Math.Max(1, RetryDelayMinutes[index]));
    }
}
