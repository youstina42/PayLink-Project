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

    public TimeSpan BillerTimeout =>
        TimeSpan.FromSeconds(BillerTimeoutSeconds > 0 ? BillerTimeoutSeconds : 10);
}
