using Xunit;

namespace PayLink.Tests;

[AttributeUsage(AttributeTargets.Method)]
internal sealed class SqlServerIntegrationFactAttribute : FactAttribute
{
    public SqlServerIntegrationFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(
                IsolatedSqlServerDatabase.ConnectionStringEnvironmentVariable)))
        {
            Skip =
                $"Set {IsolatedSqlServerDatabase.ConnectionStringEnvironmentVariable} to a SQL Server connection string with permission to create and drop databases.";
        }
    }
}
