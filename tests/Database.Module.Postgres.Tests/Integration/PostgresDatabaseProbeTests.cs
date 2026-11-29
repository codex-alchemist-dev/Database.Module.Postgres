namespace Cdax.Database.Postgres.Tests.Integration;

public sealed class PostgresDatabaseProbeTests
{
    [Fact]
    public async Task ProbeReportsTheServerVersionAndBaseCapabilities()
    {
        await using var db = await TestDb.CreateAsync("probe");

        var probed = await PostgresDatabase.ProbeAsync(db.DataSource, ct: TestContext.Current.CancellationToken);

        Assert.Equal("postgres", probed.Provider.Id);
        Assert.False(string.IsNullOrWhiteSpace(probed.Provider.ServerVersion));
        Assert.True(char.IsAsciiDigit(probed.Provider.ServerVersion[0]), probed.Provider.ServerVersion);
        Assert.Equal(PostgresDatabase.BaseCapabilities, probed.Capabilities & PostgresDatabase.BaseCapabilities);
        Assert.True(probed.Capabilities.HasFlag(DatabaseCapabilities.ChangeNotification));
        Assert.NotNull(probed.Notifier);
    }
}
