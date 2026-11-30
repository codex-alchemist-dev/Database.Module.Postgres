# Cdax.Database.Postgres

The PostgreSQL provider for `Cdax.Database`. It implements the provider-neutral contracts (`IDatabase`,
`IMigrationRunner`, `IChangeNotifier`, `ISqlDialect`) on Npgsql.

## What it provides

- `PostgresDatabase`: the `IDatabase` for a server, with a server probe (`ProbeAsync`) that reads the version and
  the `vector` extension.
- `PostgresMigrationRunner`: applies versioned SQL files. History is keyed by `(namespace, version)`. Each file runs in
  its own transaction (unless it starts with `-- @no-transaction`), a session advisory lock covers the whole run, and
  every applied file is checksum-checked. The runner is forward-only.
- Session settings: values from `MigrationOptions.Settings` are visible to migrations through `current_setting`, and
  fixed settings are recorded by the first run and refused when they change later.
- `PostgresChangeNotifier`: publish and subscribe over `NOTIFY` and `LISTEN`. Messages are hints; subscribers re-read.
- `PostgresDialect`: identifier quoting and `$n` placeholders.
- `PostgresMigrateCommand`: the logic behind a host's `migrate` subcommand. It returns 0 when the migration ran (or
  nothing was pending) and 1 when a migration was refused or failed.

Planning (order of namespaces, provider folders, the diff against history) lives in `Cdax.Database`
(`MigrationPlanner`). This package only talks to the server.

## How to wire it

```csharp
using Cdax.Database;
using Cdax.Database.Postgres;
using Npgsql;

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
var result = await database.Migrations.MigrateAsync(source, PostgresMigrateCommand.CurrentProvider());
```

- Create one `NpgsqlDataSource` per process and dispose it at shutdown. `PostgresDatabase` does not own it.
- `source` is an `IMigrationSource`, for example `new EmbeddedMigrationSource(typeof(Program).Assembly)` for SQL files
  embedded as `Sql/{namespace}/NNNN_name.sql`.
- `componentNamespaces` apply after the shared `common` namespace, in the order given (dependencies first). Other
  namespaces apply last, in name order.
- `providerFolders` are folders such as `linux` or `windows` that apply only on the matching host.
- Use `EnsureCurrentAsync` at startup to refuse to run against a schema that is behind or ahead of the binary, or one
  whose applied files were edited (`MigrationChecksumException`, as `MigrateAsync` does). It never runs DDL.

## Options

`PostgresMigrationOptions` names the bookkeeping. Every name spliced into SQL is validated; a bad name throws
`ArgumentException` when the runner is created.

| Option | Default | Meaning |
| --- | --- | --- |
| `HistoryTable` | `schema_migrations` | History table. A plain lowercase identifier. |
| `AdvisoryLockKey` | `0x4344_4158_4D49_4752` (`CDAXMIGR`) | Session advisory-lock key held for the whole run. Pick one per application. |
| `LockTimeout` | 30 seconds | How long a run waits for the advisory lock or any table lock (`lock_timeout`) before it throws `MigrationException` instead of hanging. `TimeSpan.Zero` disables the bound. Also applies to the history read in `GetStateAsync`. |
| `SessionSettingPrefix` | `cdax.` | Prefix of session settings. Setting `partition_count` is read as `current_setting('cdax.partition_count')`. Must end with a dot. |
| `FixedSettingsTable` | `null` | Table where a migration records fixed settings (columns `key` and `value`). `null` skips the check. |
| `FixedSettingKeys` | empty | Maps a fixed setting name to its row key in `FixedSettingsTable`. Unlisted settings use their own name. |
| `WriteLegacyProviderColumn` | `false` | Keeps a `provider` column (written equal to the namespace) and upgrades a history table that predates namespaces, so older builds still read it. |

`MigrationOptions` (from `Cdax.Database`) carries `Settings` and `FixedSettings`. A fixed setting that changes after
its first migrate makes the run throw `MigrationException`.

## Migration files

- Name: `NNNN_name.sql`, numbered per namespace. Two files in one namespace may not share a number.
- A file that must run outside a transaction (for example `CREATE INDEX CONCURRENTLY`) starts with
  `-- @no-transaction` on its first line and holds a single statement.
- Never edit a file after it has run. The checksum guard throws `MigrationChecksumException`; add a new file instead.

## Test kit

`Cdax.Database.Postgres.Testing` gives tests a migrated Postgres without re-running migrations per test.

- `CDAX_TEST_PG`: a connection string for an existing server (for example
  `Host=localhost;Port=5432;Username=postgres`). When it is set, the test kit uses that server. When it is not set,
  the kit starts a Testcontainers container. On Linux a missing server fails the test run. On Windows, where hosted
  runners cannot run Linux containers, tests that need a server are skipped when none is reachable.
- `CDAX_TEST_PG_IMAGE`: the container image used when `CDAX_TEST_PG` is not set. Default `pgvector/pgvector:pg18`.
- `PgTemplate.UseMigrator(Func<string, Task>)`: registers how the per-run template database is migrated. Call it
  once, before the first fixture starts. The template is cloned for each test class.
- `PgFixture`: clones the template into one database per test class. Declare it as a fixture:

  ```csharp
  public sealed class SampleDb : PgFixture, IAsyncLifetime;
  ```

  Then use `IClassFixture<SampleDb>` and read `DataSource` or `ConnectionString`.
- `PgTestDatabase.CreateAsync(prefix, migrate, ct)`: a fresh database per test, created from `template0` and migrated by
  the delegate you pass. Disposing it drops the database.
- `PgRoles.EnsureNoLoginRoleAsync`: creates a cluster-wide `NOLOGIN` role once, tolerating a concurrent create.

## Scope rule

Npgsql is referenced only by this module, its test kit (`Cdax.Database.Postgres.Testing`), and per-feature `*.Postgres`
store projects. Other code uses the provider-neutral `IDatabase` and `DbDataSource`.

## Tested Postgres versions

- PostgreSQL 17 and 18: supported; the default test image is `pgvector/pgvector:pg18`.
- PostgreSQL 19 (beta): advisory only. A failure there does not block a release.

Status: the suite was run locally against PostgreSQL 16. The 17, 18 and 19 runs are not yet wired into CI.

## Tests

```
dotnet run --project tests/Database.Module.Postgres.Tests -c Release
```

Set `CDAX_TEST_PG` to a server connection string to run the integration tests against it.
