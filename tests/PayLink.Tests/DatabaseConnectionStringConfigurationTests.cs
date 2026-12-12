using Microsoft.Extensions.Configuration;
using PayLink.Api.Data;

namespace PayLink.Tests;

public sealed class DatabaseConnectionStringConfigurationTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Missing_or_whitespace_connection_string_throws_with_configuration_key(string? value)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [DatabaseConnectionStringConfiguration.Key] = value
            })
            .Build();

        var exception = Assert.Throws<InvalidOperationException>(() =>
            DatabaseConnectionStringConfiguration.GetRequiredConnectionString(configuration));

        Assert.Contains(DatabaseConnectionStringConfiguration.Key, exception.Message);
    }

    [Fact]
    public void Valid_connection_string_is_returned_without_connecting_to_database()
    {
        const string expected = "Server=example;Database=PayLink;";
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [DatabaseConnectionStringConfiguration.Key] = expected
            })
            .Build();

        var actual = DatabaseConnectionStringConfiguration.GetRequiredConnectionString(configuration);

        Assert.Equal(expected, actual);
    }
}
