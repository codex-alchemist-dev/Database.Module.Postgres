using Cdax.Database;

namespace Cdax.Database.Postgres.Tests.Readme;

public sealed class ReadmeExampleTests
{
    [Fact]
    public async Task ReadmeWiringMigratesAFreshDatabase()
    {
        await using var db = await TestDb.CreateAsync("readme");
        var source = new InMemoryMigrationSource(
        [
            new MigrationFile("common", 1, "schema_setting", "CREATE TABLE schema_setting (key text PRIMARY KEY, value text); INSERT INTO schema_setting VALUES ('partition_count', '4');"),
        ]);

        var result = await ReadmeSample.MigrateAsync(db.ConnectionString, source);

        Assert.Single(result.Applied);
        Assert.Equal(0, result.AlreadyApplied);
    }
}
