using Cdax.Database.Postgres.Testing;
using Npgsql;

namespace Cdax.Database.Postgres.Tests;

/// <summary>
/// Per-test databases from the test kit. No server reachable on Windows skips the test; on Linux the failure is kept,
/// because a silent skip there would hide a broken database setup.
/// </summary>
internal static class TestDb
{
    public static async Task<PgTestDatabase> CreateAsync(string prefix)
    {
        try
        {
            return await PgTestDatabase.CreateAsync(prefix, static (_, _) => Task.CompletedTask, CancellationToken.None).ConfigureAwait(false);
        }
        catch (PgUnavailableException ex) when (OperatingSystem.IsWindows())
        {
            Assert.Skip($"No PostgreSQL server is reachable on Windows: {ex.Message}");
            throw;
        }
    }

    public static PostgresMigrationRunner Runner(
        NpgsqlDataSource dataSource,
        MigrationOptions? options = null,
        PostgresMigrationOptions? postgres = null,
        IEnumerable<string>? componentNamespaces = null,
        IEnumerable<string>? providerFolders = null) =>
        new(dataSource, options, postgres, componentNamespaces, providerFolders);

    public static async Task<T> ScalarAsync<T>(NpgsqlDataSource dataSource, string sql)
    {
        await using var cmd = dataSource.CreateCommand(sql);
        return (T)(await cmd.ExecuteScalarAsync().ConfigureAwait(false))!;
    }
}
