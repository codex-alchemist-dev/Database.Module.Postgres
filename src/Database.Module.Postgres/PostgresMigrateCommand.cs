using Npgsql;

namespace Cdax.Database.Postgres;

/// <summary>Logic behind a host's <c>migrate</c> subcommand: runs the migrations and writes a plain summary.</summary>
public static class PostgresMigrateCommand
{
    /// <summary>The provider folder for this OS: <c>windows</c> or <c>linux</c>.</summary>
    public static string CurrentProvider() => OperatingSystem.IsWindows() ? "windows" : "linux";

    /// <summary>Returns 0 on success and 1 when a migration was refused or failed; the reason goes to <paramref name="output"/>.</summary>
    public static async Task<int> RunAsync(
        string connectionString,
        IMigrationSource source,
        string provider,
        TextWriter output,
        Func<NpgsqlDataSource, IMigrationRunner> createRunner,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(createRunner);
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        try
        {
            var result = await createRunner(dataSource).MigrateAsync(source, provider, ct).ConfigureAwait(false);
            foreach (var m in result.Applied)
                await output.WriteLineAsync($"applied {m.Namespace}/{m.Version:D4}_{m.Name}".AsMemory(), ct).ConfigureAwait(false);
            await output.WriteLineAsync($"done: {result.Applied.Count} applied, {result.AlreadyApplied} already applied".AsMemory(), ct).ConfigureAwait(false);
            return 0;
        }
        catch (MigrationException ex)
        {
            await output.WriteLineAsync($"migrate refused: {ex.Message}".AsMemory(), ct).ConfigureAwait(false);
            return 1;
        }
    }
}
