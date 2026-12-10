using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using PayLink.Api.Data;

namespace PayLink.Person1.Api.Tests;

internal sealed class Person1SqlServerDatabase : IAsyncDisposable
{
    public const string ConnectionStringEnvironmentVariable = "PAYLINK_TEST_SQLSERVER";

    private readonly string _adminConnectionString;
    private readonly string _databaseName;
    private readonly DbContextOptions<PayLinkDbContext> _options;
    private bool _created;

    private Person1SqlServerDatabase(string connectionString)
    {
        var supplied = new SqlConnectionStringBuilder(connectionString);
        if (string.IsNullOrWhiteSpace(supplied.DataSource) ||
            !string.IsNullOrWhiteSpace(supplied.AttachDBFilename))
        {
            throw new InvalidOperationException(
                $"{ConnectionStringEnvironmentVariable} must identify a SQL Server, not an attached database file.");
        }

        _databaseName = $"PayLinkPerson1Test_{Guid.NewGuid():N}";
        var admin = new SqlConnectionStringBuilder(connectionString)
        {
            InitialCatalog = "master",
            ConnectTimeout = 15
        };
        _adminConnectionString = admin.ConnectionString;

        var test = new SqlConnectionStringBuilder(connectionString)
        {
            InitialCatalog = _databaseName,
            ConnectTimeout = 15
        };
        _options = new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseSqlServer(test.ConnectionString, sql => sql.CommandTimeout(20))
            .Options;
        Context = new PayLinkDbContext(_options);
    }

    public PayLinkDbContext Context { get; }

    public PayLinkDbContext CreateContext() => new(_options);

    public static async Task<Person1SqlServerDatabase> CreateAsync(CancellationToken cancellationToken)
    {
        var connectionString = Environment.GetEnvironmentVariable(ConnectionStringEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                $"Set {ConnectionStringEnvironmentVariable} to a SQL Server connection string with permission to create and drop isolated test databases.");
        }

        var database = new Person1SqlServerDatabase(connectionString);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(90));
            await using (var connection = new SqlConnection(database._adminConnectionString))
            {
                await connection.OpenAsync(timeout.Token);
                await using var command = connection.CreateCommand();
                command.CommandTimeout = 15;
                command.CommandText = $"CREATE DATABASE [{database._databaseName}];";
                await command.ExecuteNonQueryAsync(timeout.Token);
                database._created = true;
            }

            await database.Context.Database.MigrateAsync(timeout.Token);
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
        if (!_created || !_databaseName.StartsWith("PayLinkPerson1Test_", StringComparison.Ordinal))
        {
            return;
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var connection = new SqlConnection(_adminConnectionString);
        await connection.OpenAsync(timeout.Token);
        await using var command = connection.CreateCommand();
        command.CommandTimeout = 15;
        command.CommandText =
            $"ALTER DATABASE [{_databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{_databaseName}];";
        await command.ExecuteNonQueryAsync(timeout.Token);
        _created = false;
    }
}
