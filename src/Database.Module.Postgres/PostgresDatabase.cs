using System.Data.Common;
using Npgsql;

namespace Cdax.Database.Postgres;

/// <summary>
/// The PostgreSQL <see cref="IDatabase"/>. Owns nothing: the caller creates and disposes the <see cref="NpgsqlDataSource"/>
/// (one per process), and this type wraps it.
/// </summary>
public sealed class PostgresDatabase : IDatabase
{
    /// <summary>The provider id and migration provider folder name.</summary>
    public const string ProviderId = "postgres";

    private readonly NpgsqlDataSource _dataSource;

    /// <summary>Wraps a data source.</summary>
    /// <param name="dataSource">The shared data source.</param>
    /// <param name="migrations">The migration runner; a default one (neutral names, no components) when null.</param>
    /// <param name="serverVersion">Server version text, or empty when not probed (see <see cref="ProbeAsync"/>).</param>
    /// <param name="capabilities">Extra capabilities the server has (for example <see cref="DatabaseCapabilities.VectorSearch"/> when the extension is installed).</param>
    public PostgresDatabase(
        NpgsqlDataSource dataSource,
        IMigrationRunner? migrations = null,
        string serverVersion = "",
        DatabaseCapabilities capabilities = DatabaseCapabilities.None)
    {
        _dataSource = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
        Provider = new DatabaseProviderInfo(ProviderId, serverVersion);
        Capabilities = BaseCapabilities | capabilities;
        Migrations = migrations ?? new PostgresMigrationRunner(dataSource);
        Notifier = new PostgresChangeNotifier(dataSource);
    }

    /// <summary>What every PostgreSQL server provides.</summary>
    public const DatabaseCapabilities BaseCapabilities =
        DatabaseCapabilities.Transactions | DatabaseCapabilities.AdvisoryLocks | DatabaseCapabilities.ChangeNotification |
        DatabaseCapabilities.FullTextSearch | DatabaseCapabilities.HashPartitioning | DatabaseCapabilities.JsonDocuments;

    /// <summary>The underlying Npgsql data source, for code inside provider modules that needs Npgsql types.</summary>
    public NpgsqlDataSource Npgsql => _dataSource;

    /// <inheritdoc />
    public DbDataSource DataSource => _dataSource;

    /// <inheritdoc />
    public DatabaseProviderInfo Provider { get; }

    /// <inheritdoc />
    public DatabaseCapabilities Capabilities { get; }

    /// <inheritdoc />
    public ISqlDialect Dialect => PostgresDialect.Instance;

    /// <inheritdoc />
    public IMigrationRunner Migrations { get; }

    /// <inheritdoc />
    public IChangeNotifier? Notifier { get; }

    /// <summary>
    /// Connects once and reads the server version and whether the <c>vector</c> extension is installed, then returns a database that reports both.
    /// </summary>
    public static async Task<PostgresDatabase> ProbeAsync(NpgsqlDataSource dataSource, IMigrationRunner? migrations = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        await using var conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        var caps = DatabaseCapabilities.None;
        await using (var cmd = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM pg_extension WHERE extname = 'vector')", conn))
        {
            if ((bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!)
                caps |= DatabaseCapabilities.VectorSearch;
        }

        return new PostgresDatabase(dataSource, migrations, conn.PostgreSqlVersion.ToString(), caps);
    }
}
