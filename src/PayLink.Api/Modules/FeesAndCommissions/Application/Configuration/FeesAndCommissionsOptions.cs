namespace PayLink.Api.Modules.FeesAndCommissions.Application.Configuration;

public sealed class FeesAndCommissionsOptions
{
    public const string SectionName = "FeesAndCommissions";

    /// <summary>
    /// Agent commission percentage from 0 to 100. The default preserves the existing 40% rate.
    /// </summary>
    public decimal AgentCommissionRatePercent { get; set; } = 40m;

    public void Validate()
    {
        if (AgentCommissionRatePercent is < 0m or > 100m)
        {
            throw new ArgumentOutOfRangeException(
                nameof(AgentCommissionRatePercent),
                "The agent commission rate must be between zero and one hundred percent.");
        }
    }
}
