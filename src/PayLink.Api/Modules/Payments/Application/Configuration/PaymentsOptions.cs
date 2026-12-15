namespace PayLink.Api.Modules.Payments.Application.Configuration;

/// <summary>
/// Runtime settings for the payment execution pipeline.
///
/// <see cref="SystemActorUserId"/> identifies the persisted service account the
/// pipeline uses for the privileged wallet operations (hold, capture, release)
/// and for the agent commission. The account is created on first use when it does
/// not exist and must have the <c>System</c> role.
/// </summary>
public sealed class PaymentsOptions
{
    public const string SectionName = "Payments";

    /// <summary>
    /// Stable identifier for the built-in payment-processing service account.
    /// </summary>
    public static readonly Guid DefaultSystemActorUserId =
        Guid.Parse("f1e2d3c4-b5a6-4978-8a9b-0c1d2e3f4a5b");

    /// <summary>
    /// How long a single synchronous biller dispatch may take before the payment
    /// is treated as Unknown.
    /// </summary>
    public int BillerTimeoutSeconds { get; set; } = 10;

    /// <summary>
    /// Persisted user used as the trusted payment-processing actor.
    /// </summary>
    public Guid SystemActorUserId { get; set; } = DefaultSystemActorUserId;

    /// <summary>
    /// Explicit opt-in for the in-process simulated biller adapter in Development or Testing only.
    /// Ignored in Production; the real <c>PaymentBillerAdapter</c> is registered by default.
    /// </summary>
    public bool UseSimulatedBillerAdapter { get; set; }

    /// <summary>
    /// Maximum number of status-query retry attempts for an Unknown payment before
    /// marking it as awaiting reconciliation. Defaults to 3.
    /// </summary>
    public int MaxRetryAttempts { get; set; } = 3;

    /// <summary>
    /// Delay schedule in minutes for status-query retries of Unknown payments.
    /// Defaults to 1, 5, and 15 minutes per the PayLink specification.
    /// </summary>
    public int[] RetryDelayMinutes { get; set; } = [1, 5, 15];

    /// <summary>
    /// Maximum number of eligible payments allowed within <see cref="VelocityWindowSeconds"/>
    /// before the next payment triggers a temporary velocity block. Defaults to 5.
    /// </summary>
    public int VelocityMaxPaymentsPerWindow { get; set; } = 5;

    /// <summary>
    /// Sliding velocity evaluation window in seconds. Defaults to 60 seconds.
    /// </summary>
    public int VelocityWindowSeconds { get; set; } = 60;

    /// <summary>
    /// Duration of the automatic temporary account block when the velocity threshold
    /// is exceeded, in minutes. Defaults to 10 minutes.
    /// </summary>
    public int VelocityBlockDurationMinutes { get; set; } = 10;

    public TimeSpan BillerTimeout =>
        TimeSpan.FromSeconds(BillerTimeoutSeconds > 0 ? BillerTimeoutSeconds : 10);

    public int EffectiveMaxRetryAttempts =>
        MaxRetryAttempts > 0 ? MaxRetryAttempts : 3;

    public IReadOnlyList<TimeSpan> GetRetryDelays()
    {
        var maxAttempts = EffectiveMaxRetryAttempts;
        var configured = RetryDelayMinutes?
            .Where(minutes => minutes > 0)
            .Select(minutes => TimeSpan.FromMinutes(minutes))
            .ToArray() ?? [];

        if (configured.Length == 0)
        {
            configured =
            [
                TimeSpan.FromMinutes(1),
                TimeSpan.FromMinutes(5),
                TimeSpan.FromMinutes(15)
            ];
        }

        var delays = new TimeSpan[maxAttempts];
        for (var index = 0; index < maxAttempts; index++)
        {
            delays[index] = index < configured.Length
                ? configured[index]
                : configured[^1];
        }

        return delays;
    }

    public int EffectiveVelocityMaxPaymentsPerWindow =>
        VelocityMaxPaymentsPerWindow > 0 ? VelocityMaxPaymentsPerWindow : 5;

    public TimeSpan VelocityWindow =>
        TimeSpan.FromSeconds(VelocityWindowSeconds > 0 ? VelocityWindowSeconds : 60);

    public TimeSpan VelocityBlockDuration =>
        TimeSpan.FromMinutes(VelocityBlockDurationMinutes > 0 ? VelocityBlockDurationMinutes : 10);
}
