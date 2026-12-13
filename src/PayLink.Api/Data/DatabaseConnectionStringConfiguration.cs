using Microsoft.Extensions.Configuration;

namespace PayLink.Api.Data;

public static class DatabaseConnectionStringConfiguration
{
    public const string Key = "ConnectionStrings:DefaultConnection";

    public static string GetRequiredConnectionString(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var connectionString = configuration.GetConnectionString("DefaultConnection");
        return !string.IsNullOrWhiteSpace(connectionString)
            ? connectionString
            : throw new InvalidOperationException($"Required configuration '{Key}' is missing.");
    }
}
