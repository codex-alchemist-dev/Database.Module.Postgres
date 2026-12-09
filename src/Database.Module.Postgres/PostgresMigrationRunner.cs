using System.Globalization;
using Npgsql;

namespace Cdax.Database.Postgres;

/// <summary>
/// Applies versioned SQL to PostgreSQL. History is keyed by <c>(namespace, version)</c>. One transaction per file (except files marked
/// <c>-- @no-transaction</c>), a session advisory lock for the whole run, and a checksum guard on every applied file. Forward-only.
/// Planning (order, provider folders, diff) is <see cref="MigrationPlanner"/>; this class only talks to the server.
/// </summary>
public sealed class PostgresMigrationRunner : IMigrationRunner
{
    private readonly NpgsqlDataSource _dataSource;
    private readonly MigrationOptions _options;
    private readonly PostgresMigrationOptions _postgres;
    private readonly IReadOnlyList<string> _componentNamespaces;
    private readonly IReadOnlySet<string> _providerFolders;
    private readonly HashSet<string> _skipped;

    /// <summary>Creates a runner.</summary>
    /// <param name="dataSource">The server to migrate.</param>
    /// <param name="options">Settings migrations read while they run.</param>
    /// <param name="postgres">Bookkeeping names; defaults when null.</param>
    /// <param name="componentNamespaces">Component namespaces in dependency order; applied after the shared one.</param>
    /// <param name="providerFolders">Folder names that apply only for the matching host (for example <c>linux</c>, <c>windows</c>).</param>
    /// <param name="skippedNamespaces">Namespaces of switched-off components; their files are not applied.</param>
    public PostgresMigrationRunner(
        NpgsqlDataSource dataSource,
        MigrationOptions? options = null,
        PostgresMigrationOptions? postgres = null,
        IEnumerable<string>? componentNamespaces = null,
        IEnumerable<string>? providerFolders = null,
        IEnumerable<string>? skippedNamespaces = null)
    {
        _dataSource = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
        _options = options ?? new MigrationOptions();
        _postgres = postgres ?? new PostgresMigrationOptions();
        _postgres.Validate();
        _componentNamespaces = [.. componentNamespaces ?? []];
        _providerFolders = new HashSet<string>(providerFolders ?? [], StringComparer.Ordinal);
        _skipped = new HashSet<string>(skippedNamespaces ?? [], StringComparer.Ordinal);
        foreach (var name in _options.Settings.Keys)
        {
            if (!SettingName.IsValid(name))
                throw new ArgumentException($"Setting name '{name}' must be lowercase letters, digits or underscores.", nameof(options));
        }
    }

    /// <inheritdoc />
    public async Task<MigrationResult> MigrateAsync(IMigrationSource source, string provider, CancellationToken ct = default)
    {
        var plan = MigrationPlanner.Plan(source, provider, _providerFolders, _componentNamespaces, _skipped);
        await using var conn = await _dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        try
        {
            await SetSessionOptionAsync(conn, "lock_timeout", LockTimeoutMs(), ct).ConfigureAwait(false);
            await ExecAsync(conn, null, $"SELECT pg_advisory_lock({_postgres.AdvisoryLockKey.ToString(CultureInfo.InvariantCulture)})", ct).ConfigureAwait(false);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.LockNotAvailable)
        {
            throw LockTimedOut(ex);
        }

        try
        {
            IReadOnlyList<MigrationFile> pending;
            try
            {
                await ExecAsync(conn, null, CreateHistorySql(), ct).ConfigureAwait(false);
                if (_postgres.WriteLegacyProviderColumn)
                    await ExecAsync(conn, null, HistoryUpgradeSql(), ct).ConfigureAwait(false);
                var history = await ReadHistoryAsync(conn, ct).ConfigureAwait(false);
                pending = MigrationPlanner.Diff(plan, history, throwIfAhead: true, _skipped);
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.LockNotAvailable)
            {
                throw LockTimedOut(ex);
            }
            catch (Exception ex) when (IsHistoryShapeError(ex))
            {
                throw HistoryUnusable(ex);
            }

            await CheckFixedSettingsAsync(conn, ct).ConfigureAwait(false);
            foreach (var (name, value) in _options.Settings)
                await SetSessionOptionAsync(conn, _postgres.SessionSettingPrefix + name, value, ct).ConfigureAwait(false);

            var applied = new List<AppliedMigration>();
            foreach (var file in pending)
            {
                await ApplyAsync(conn, file, ct).ConfigureAwait(false);
                applied.Add(new AppliedMigration(file.Namespace, file.Version, file.Name));
            }

            return new MigrationResult(applied, plan.Count - pending.Count);
        }
        finally
        {
            // Cleanup must never replace the real failure (a killed backend makes every call here throw).
            try
            {
                foreach (var name in _options.Settings.Keys)
                    await SetSessionOptionAsync(conn, _postgres.SessionSettingPrefix + name, "", CancellationToken.None).ConfigureAwait(false);
                await SetSessionOptionAsync(conn, "lock_timeout", "0", CancellationToken.None).ConfigureAwait(false);
                await ExecAsync(conn, null, $"SELECT pg_advisory_unlock({_postgres.AdvisoryLockKey.ToString(CultureInfo.InvariantCulture)})", CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException or IOException)
            {
                // The session is gone, so the advisory lock went with it.
            }
        }
    }

    private string LockTimeoutMs() => ((long)_postgres.LockTimeout.TotalMilliseconds).ToString(CultureInfo.InvariantCulture);

    private MigrationException LockTimedOut(PostgresException ex) => new(
        $"Gave up after {_postgres.LockTimeout.TotalSeconds:0.###}s waiting for a database lock; another session holds the migration lock or locks {_postgres.HistoryTable}. Stop it and run migrate again.",
        ex);

    /// <summary>
    /// What a history table with the wrong columns, types or constraints produces: a server error for a missing column or a bad
    /// cast, or a driver cast error when a column that should never be null is (null namespace, name or checksum).
    /// </summary>
    private static bool IsHistoryShapeError(Exception ex) => ex switch
    {
        PostgresException pg => pg.SqlState is PostgresErrorCodes.UndefinedColumn or PostgresErrorCodes.InvalidTextRepresentation
            or PostgresErrorCodes.DatatypeMismatch or PostgresErrorCodes.UndefinedObject or PostgresErrorCodes.DuplicateObject
            or PostgresErrorCodes.CannotCoerce or PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.NotNullViolation
            or PostgresErrorCodes.UndefinedTable,
        InvalidCastException => true,
        _ => false,
    };

    private SchemaVersionException HistoryUnusable(Exception ex) => new(
        $"The migration history table {_postgres.HistoryTable} is not in the expected shape ({(ex as PostgresException)?.SqlState ?? ex.GetType().Name}); restore it from a backup or fix it by hand. Nothing was changed.");

    /// <inheritdoc />
    public async Task<SchemaState> GetStateAsync(IMigrationSource source, string provider, CancellationToken ct = default)
    {
        var plan = MigrationPlanner.Plan(source, provider, _providerFolders, _componentNamespaces, _skipped);
        await using var conn = await _dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        if (!await HistoryExistsAsync(conn, ct).ConfigureAwait(false))
            return SchemaState.Behind;
        // A history table from before namespaces is upgraded by MigrateAsync, never here (this method changes nothing).
        if (!await HistoryHasNamespaceAsync(conn, ct).ConfigureAwait(false))
            return SchemaState.Behind;
        Dictionary<(string Namespace, int Version), string> history;
        try
        {
            await SetSessionOptionAsync(conn, "lock_timeout", LockTimeoutMs(), ct).ConfigureAwait(false);
            history = await ReadHistoryAsync(conn, ct).ConfigureAwait(false);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.LockNotAvailable)
        {
            throw LockTimedOut(ex);
        }
        catch (Exception ex) when (IsHistoryShapeError(ex))
        {
            throw HistoryUnusable(ex);
        }

        // An edited file is refused here as it is by migrate: a schema built from different SQL is not "this build's schema".
        foreach (var file in plan)
        {
            if (!_skipped.Contains(file.Namespace) && history.TryGetValue((file.Namespace, file.Version), out var recorded) && recorded != file.Checksum)
                throw new MigrationChecksumException(
                    $"Applied migration {file.Namespace}/{file.Version:D4}_{file.Name} was edited after it ran (recorded {Short(recorded)}, now {Short(file.Checksum)}). Add a new file instead.");
        }

        return MigrationPlanner.State(plan, history, _skipped);
    }

    private static string Short(string checksum) => checksum.Length <= 12 ? checksum : checksum[..12];

    /// <inheritdoc />
    public async Task EnsureCurrentAsync(IMigrationSource source, string provider, CancellationToken ct = default)
    {
        var state = await GetStateAsync(source, provider, ct).ConfigureAwait(false);
        if (state != SchemaState.Current)
            throw new SchemaVersionException(state == SchemaState.Ahead
                ? "The database schema is newer than this build; run a newer build."
                : "The database schema is older than this build; run 'migrate' (after a backup).");
    }

    private string CreateHistorySql() => _postgres.WriteLegacyProviderColumn
        ? $"""
          CREATE TABLE IF NOT EXISTS {_postgres.HistoryTable} (
              provider   text        NOT NULL,
              namespace  text        NOT NULL DEFAULT 'common',
              version    integer     NOT NULL,
              name       text        NOT NULL,
              checksum   text        NOT NULL,
              applied_at timestamptz NOT NULL DEFAULT now(),
              PRIMARY KEY (namespace, version)
          )
          """
        : $"""
          CREATE TABLE IF NOT EXISTS {_postgres.HistoryTable} (
              namespace  text        NOT NULL DEFAULT 'common',
              version    integer     NOT NULL,
              name       text        NOT NULL,
              checksum   text        NOT NULL,
              applied_at timestamptz NOT NULL DEFAULT now(),
              PRIMARY KEY (namespace, version)
          )
          """;

    /// <summary>
    /// Additive, idempotent upgrade of a history table that predates namespaces. Existing rows keep their version, name and checksum;
    /// they become namespace <c>common</c>, or their provider folder when that is not <c>common</c>. Safe to run on every migrate.
    /// </summary>
    private string HistoryUpgradeSql() => $"""
        ALTER TABLE {_postgres.HistoryTable} ADD COLUMN IF NOT EXISTS namespace text NOT NULL DEFAULT 'common';
        UPDATE {_postgres.HistoryTable} SET namespace = provider WHERE namespace = 'common' AND provider <> 'common';
        DO $$
        BEGIN
            IF NOT EXISTS (
                SELECT 1 FROM pg_constraint
                WHERE conrelid = '{_postgres.HistoryTable}'::regclass AND contype = 'p'
                  AND pg_get_constraintdef(oid) = 'PRIMARY KEY (namespace, version)') THEN
                ALTER TABLE {_postgres.HistoryTable} DROP CONSTRAINT {_postgres.HistoryTable}_pkey;
                ALTER TABLE {_postgres.HistoryTable} ADD CONSTRAINT {_postgres.HistoryTable}_pkey PRIMARY KEY (namespace, version);
            END IF;
        END
        $$
        """;

    /// <summary>Refuses a run whose fixed settings differ from what the first migration recorded.</summary>
    private async Task CheckFixedSettingsAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        var table = _postgres.FixedSettingsTable;
        if (table is null || _options.FixedSettings.Count == 0)
            return;
        await using var exists = new NpgsqlCommand("SELECT to_regclass($1) IS NOT NULL", conn) { Parameters = { new() { Value = table } } };
        if (!(bool)(await exists.ExecuteScalarAsync(ct).ConfigureAwait(false))!)
            return;
        foreach (var name in _options.FixedSettings)
        {
            if (!_options.Settings.TryGetValue(name, out var wanted))
                continue;
            var key = _postgres.FixedSettingKeys.TryGetValue(name, out var mapped) ? mapped : name;
            await using var cmd = new NpgsqlCommand($"SELECT value FROM {table} WHERE key = $1", conn) { Parameters = { new() { Value = key } } };
            if (await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is string recorded && recorded != wanted)
                throw new MigrationException(
                    $"{key} is {wanted} but this database was created with {recorded}. The value is fixed at the first migrate; changing it needs a planned data move.");
        }
    }

    private static async Task SetSessionOptionAsync(NpgsqlConnection conn, string name, string value, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("SELECT set_config($1, $2, false)", conn)
        {
            Parameters = { new() { Value = name }, new() { Value = value } },
        };
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private async Task ApplyAsync(NpgsqlConnection conn, MigrationFile file, CancellationToken ct)
    {
        var insert = _postgres.WriteLegacyProviderColumn
            ? $"INSERT INTO {_postgres.HistoryTable} (provider, namespace, version, name, checksum) VALUES ($1, $2, $3, $4, $5)"
            : $"INSERT INTO {_postgres.HistoryTable} (namespace, version, name, checksum) VALUES ($1, $2, $3, $4)";
        NpgsqlTransaction? tx = file.NoTransaction ? null : await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        try
        {
            await ExecAsync(conn, tx, file.Sql, ct).ConfigureAwait(false);
            await using var cmd = new NpgsqlCommand(insert, conn, tx);
            if (_postgres.WriteLegacyProviderColumn)
                cmd.Parameters.Add(new NpgsqlParameter { Value = file.Namespace });
            cmd.Parameters.Add(new NpgsqlParameter { Value = file.Namespace });
            cmd.Parameters.Add(new NpgsqlParameter { Value = file.Version });
            cmd.Parameters.Add(new NpgsqlParameter { Value = file.Name });
            cmd.Parameters.Add(new NpgsqlParameter { Value = file.Checksum });
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            if (tx is not null)
                await tx.CommitAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            if (tx is not null)
            {
                try
                {
                    await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception rollbackFailure) when (rollbackFailure is NpgsqlException or InvalidOperationException or IOException)
                {
                    // The session died (killed backend); the server already rolled the transaction back.
                }
            }

            throw new MigrationException(
                $"Migration {file.Namespace}/{file.Version:D4}_{file.Name} failed; the database stays at the last good version: {ex.Message}", ex);
        }
        finally
        {
            if (tx is not null)
                await tx.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task<bool> HistoryExistsAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("SELECT to_regclass($1) IS NOT NULL", conn) { Parameters = { new() { Value = _postgres.HistoryTable } } };
        return (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
    }

    private async Task<bool> HistoryHasNamespaceAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            "SELECT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = $1 AND column_name = 'namespace')",
            conn)
        { Parameters = { new() { Value = _postgres.HistoryTable } } };
        return (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
    }

    private async Task<Dictionary<(string Namespace, int Version), string>> ReadHistoryAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        var history = new Dictionary<(string, int), string>();
        await using var cmd = new NpgsqlCommand($"SELECT namespace, version, checksum FROM {_postgres.HistoryTable}", conn);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            history[(reader.GetString(0), reader.GetInt32(1))] = reader.GetString(2);
        return history;
    }

    private static async Task ExecAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, string sql, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}

internal static class SettingName
{
    public static bool IsValid(string name) =>
        name.Length > 0 && char.IsAsciiLetterLower(name[0]) && name.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_');
}
