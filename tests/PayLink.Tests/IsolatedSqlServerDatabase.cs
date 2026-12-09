using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using PayLink.Api.Data;

namespace PayLink.Tests;

internal sealed class IsolatedSqlServerDatabase : IAsyncDisposable
{
    public const string ConnectionStringEnvironmentVariable = "PAYLINK_TEST_SQLSERVER";

    private readonly string _adminConnectionString;
    private readonly string _databaseName;
    private readonly DbContextOptions<PayLinkDbContext> _options;
    private bool _created;

    private IsolatedSqlServerDatabase(string connectionString)
    {
        var suppliedBuilder = new SqlConnectionStringBuilder(connectionString);
        if (string.IsNullOrWhiteSpace(suppliedBuilder.DataSource) ||
            !string.IsNullOrWhiteSpace(suppliedBuilder.AttachDBFilename))
        {
            throw new InvalidOperationException(
                $"{ConnectionStringEnvironmentVariable} must identify a SQL Server, not an attached database file.");
        }

        _databaseName = $"PayLinkTest_{Guid.NewGuid():N}";
        var adminBuilder = new SqlConnectionStringBuilder(connectionString)
        {
            InitialCatalog = "master"
        };
        _adminConnectionString = adminBuilder.ConnectionString;

        var testBuilder = new SqlConnectionStringBuilder(connectionString)
        {
            InitialCatalog = _databaseName
        };
        _options = new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseSqlServer(testBuilder.ConnectionString)
            .Options;

        Context = new PayLinkDbContext(_options);
    }

    public PayLinkDbContext Context { get; }

    public PayLinkDbContext CreateContext() => new(_options);

    public static async Task<IsolatedSqlServerDatabase> CreateAsync(string? targetMigration = null)
    {
        var connectionString = Environment.GetEnvironmentVariable(ConnectionStringEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                $"Set {ConnectionStringEnvironmentVariable} to a SQL Server connection string with permission to create and drop databases.");
        }

        var database = new IsolatedSqlServerDatabase(connectionString);
        try
        {
            await using (var connection = new SqlConnection(database._adminConnectionString))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = $"CREATE DATABASE [{database._databaseName}];";
                await command.ExecuteNonQueryAsync();
                database._created = true;
            }

            await database.Context.Database.MigrateAsync(targetMigration);
            return database;
        }
        catch
        {
            await database.DisposeAsync();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await Context.DisposeAsync();
        if (!_created || !_databaseName.StartsWith("PayLinkTest_", StringComparison.Ordinal))
        {
            return;
        }

        await using var connection = new SqlConnection(_adminConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText =
            $"ALTER DATABASE [{_databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{_databaseName}];";
        await command.ExecuteNonQueryAsync();
        _created = false;
    }
}
