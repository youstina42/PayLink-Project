using Xunit;

namespace PayLink.Tests;

[AttributeUsage(AttributeTargets.Method)]
internal sealed class SqlServerIntegrationFactAttribute : FactAttribute
{
    public SqlServerIntegrationFactAttribute()
    {
        SqlServerIntegrationAttribute.ApplySkip(this);
    }
}

[AttributeUsage(AttributeTargets.Method)]
internal sealed class SqlServerIntegrationTheoryAttribute : TheoryAttribute
{
    public SqlServerIntegrationTheoryAttribute()
    {
        SqlServerIntegrationAttribute.ApplySkip(this);
    }
}

internal static class SqlServerIntegrationAttribute
{
    public static void ApplySkip(FactAttribute attribute)
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(
                IsolatedSqlServerDatabase.ConnectionStringEnvironmentVariable)))
        {
            attribute.Skip =
                $"Set {IsolatedSqlServerDatabase.ConnectionStringEnvironmentVariable} to a SQL Server connection string with permission to create and drop databases.";
        }
    }
}
