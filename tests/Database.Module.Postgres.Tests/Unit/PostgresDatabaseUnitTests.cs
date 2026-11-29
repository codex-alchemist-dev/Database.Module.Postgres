using Npgsql;

namespace Cdax.Database.Postgres.Tests.Unit;

public sealed class PostgresDatabaseUnitTests
{
    [Fact]
    public async Task BaseCapabilitiesAreTheFixedPostgresSet()
    {
        var expected = DatabaseCapabilities.Transactions | DatabaseCapabilities.AdvisoryLocks | DatabaseCapabilities.ChangeNotification |
                       DatabaseCapabilities.FullTextSearch | DatabaseCapabilities.HashPartitioning | DatabaseCapabilities.JsonDocuments;
        Assert.Equal(PostgresDatabase.BaseCapabilities, expected);

        await using var dataSource = NpgsqlDataSource.Create("Host=localhost;Port=1");
        var database = new PostgresDatabase(dataSource);

        Assert.Equal(expected, database.Capabilities);
        Assert.False(database.Capabilities.HasFlag(DatabaseCapabilities.VectorSearch));
    }

    [Fact]
    public async Task ExtraCapabilitiesAreAddedToTheBaseSet()
    {
        await using var dataSource = NpgsqlDataSource.Create("Host=localhost;Port=1");
        var database = new PostgresDatabase(dataSource, capabilities: DatabaseCapabilities.VectorSearch);

        Assert.True(database.Capabilities.HasFlag(DatabaseCapabilities.VectorSearch));
        Assert.Equal(PostgresDatabase.BaseCapabilities | DatabaseCapabilities.VectorSearch, database.Capabilities);
    }

    [Fact]
    public async Task ProviderIdIsPostgresAndNotifierIsPresent()
    {
        await using var dataSource = NpgsqlDataSource.Create("Host=localhost;Port=1");
        var database = new PostgresDatabase(dataSource);

        Assert.Equal("postgres", database.Provider.Id);
        Assert.Equal("", database.Provider.ServerVersion);
        Assert.NotNull(database.Notifier);
        Assert.IsType<PostgresDialect>(database.Dialect);
    }
}
