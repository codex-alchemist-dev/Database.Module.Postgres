using Npgsql;

namespace Cdax.Database.Postgres.Tests.Unit;

public sealed class PostgresMigrationRunnerConstructorTests
{
    [Fact]
    public void RejectsNullDataSource()
    {
        Assert.Throws<ArgumentNullException>(() => new PostgresMigrationRunner(null!));
    }

    [Theory]
    [InlineData("Bad-Name")]
    [InlineData("Upper")]
    [InlineData("1digit")]
    [InlineData("has space")]
    public void RejectsBadSettingNames(string name)
    {
        using var dataSource = NpgsqlDataSource.Create("Host=localhost;Port=1");
        var options = new MigrationOptions { Settings = new Dictionary<string, string> { [name] = "1" } };

        var ex = Assert.Throws<ArgumentException>(() => new PostgresMigrationRunner(dataSource, options));
        Assert.Equal("options", ex.ParamName);
    }

    [Fact]
    public void AcceptsPlainLowercaseSettingNames()
    {
        using var dataSource = NpgsqlDataSource.Create("Host=localhost;Port=1");
        var options = new MigrationOptions { Settings = new Dictionary<string, string> { ["partition_count"] = "4", ["x2"] = "y" } };

        var runner = new PostgresMigrationRunner(dataSource, options);
        Assert.NotNull(runner);
    }

    [Fact]
    public void RejectsInvalidBookkeepingNames()
    {
        using var dataSource = NpgsqlDataSource.Create("Host=localhost;Port=1");

        Assert.Throws<ArgumentException>(() => new PostgresMigrationRunner(dataSource, postgres: new PostgresMigrationOptions { HistoryTable = "bad name" }));
    }
}
