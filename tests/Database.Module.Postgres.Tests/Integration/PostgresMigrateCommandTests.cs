using Cdax.Database;

namespace Cdax.Database.Postgres.Tests.Integration;

public sealed class PostgresMigrateCommandTests
{
    [Fact]
    public async Task SuccessfulRunReturnsZeroAndSummarises()
    {
        await using var db = await TestDb.CreateAsync("cmd_ok");
        var source = new InMemoryMigrationSource([new MigrationFile("common", 1, "a", "CREATE TABLE a (id int);")]);
        using var output = new StringWriter();

        var code = await PostgresMigrateCommand.RunAsync(db.ConnectionString, source, "linux", output, ds => new PostgresMigrationRunner(ds), TestContext.Current.CancellationToken);

        Assert.Equal(0, code);
        var text = output.ToString();
        Assert.Contains("applied common/0001_a", text, StringComparison.Ordinal);
        Assert.Contains("done: 1 applied", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RefusedMigrationReturnsOne()
    {
        await using var db = await TestDb.CreateAsync("cmd_refused");
        var newer = new InMemoryMigrationSource(
        [
            new MigrationFile("common", 1, "a", "CREATE TABLE a (id int);"),
            new MigrationFile("common", 2, "b", "CREATE TABLE b (id int);"),
        ]);
        var older = new InMemoryMigrationSource([new MigrationFile("common", 1, "a", "CREATE TABLE a (id int);")]);
        using var first = new StringWriter();
        Assert.Equal(0, await PostgresMigrateCommand.RunAsync(db.ConnectionString, newer, "linux", first, ds => new PostgresMigrationRunner(ds), TestContext.Current.CancellationToken));

        using var output = new StringWriter();

        var code = await PostgresMigrateCommand.RunAsync(db.ConnectionString, older, "linux", output, ds => new PostgresMigrationRunner(ds), TestContext.Current.CancellationToken);

        Assert.Equal(1, code);
        Assert.Contains("migrate refused", output.ToString(), StringComparison.Ordinal);
    }
}
