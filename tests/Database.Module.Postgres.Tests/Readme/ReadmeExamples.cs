using Cdax.Database;
using Cdax.Database.Postgres;
using Cdax.Database.Postgres.Testing;
using Npgsql;

namespace Cdax.Database.Postgres.Tests.Readme;

// The code below is the README sample, kept compiling here. Keep the two in step.

/// <summary>Test fixture from the README: one cloned database per test class.</summary>
public sealed class SampleDb : PgFixture, IAsyncLifetime;

/// <summary>The wiring from the README's "How to wire it" section.</summary>
public static class ReadmeSample
{
    public static async Task<MigrationResult> MigrateAsync(string connectionString, IMigrationSource source)
    {
        var dataSource = NpgsqlDataSource.Create(connectionString);

        var options = new MigrationOptions
        {
            Settings = new Dictionary<string, string> { ["partition_count"] = "4" },
            FixedSettings = ["partition_count"],
        };
        var postgresOptions = new PostgresMigrationOptions
        {
            HistoryTable = "schema_migrations",
            FixedSettingsTable = "schema_setting",
            FixedSettingKeys = new Dictionary<string, string> { ["partition_count"] = "partition_count" },
        };
        string[] componentNamespaces = ["billing"];
        string[] providerFolders = ["linux", "windows"];

        var database = new PostgresDatabase(dataSource, new PostgresMigrationRunner(dataSource, options, postgresOptions, componentNamespaces, providerFolders));
        return await database.Migrations.MigrateAsync(source, PostgresMigrateCommand.CurrentProvider());
    }
}
