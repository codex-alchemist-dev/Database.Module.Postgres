using Npgsql;

namespace Cdax.Database.Postgres.Tests.Integration;

public sealed class PostgresMigrationRunnerTests
{
    private const string _createLog = "CREATE TABLE apply_log (seq bigserial PRIMARY KEY, tag text NOT NULL); INSERT INTO apply_log (tag) VALUES ('common/0001');";

    private static readonly string[] _expectedNamespaces = ["common", "linux"];

    private static MigrationFile Logged(string ns, int version, string tag) =>
        new(ns, version, $"step{version}", $"INSERT INTO apply_log (tag) VALUES ('{tag}');");

    [Fact]
    public async Task AppliesCommonFirstThenComponentThenOthers()
    {
        await using var db = await TestDb.CreateAsync("order");
        // Given in a scrambled order: the runner must not depend on the source's ordering.
        var source = new InMemoryMigrationSource(
        [
            Logged("zeta", 1, "zeta/0001"),
            Logged("billing", 2, "billing/0002"),
            new MigrationFile("common", 2, "log2", "INSERT INTO apply_log (tag) VALUES ('common/0002');"),
            Logged("auth", 1, "auth/0001"),
            Logged("billing", 1, "billing/0001"),
            new MigrationFile("common", 1, "create_log", _createLog),
        ]);
        var runner = TestDb.Runner(db.DataSource, componentNamespaces: ["billing"]);

        var result = await runner.MigrateAsync(source, "linux", TestContext.Current.CancellationToken);

        var expected = new[] { "common/0001", "common/0002", "billing/0001", "billing/0002", "auth/0001", "zeta/0001" };
        Assert.Equal(expected, result.Applied.Select(m => $"{m.Namespace}/{m.Version:D4}"));
        Assert.Equal(0, result.AlreadyApplied);
        Assert.Equal(string.Join(",", expected), await TestDb.ScalarAsync<string>(db.DataSource, "SELECT string_agg(tag, ',' ORDER BY seq) FROM apply_log"));
    }

    [Fact]
    public async Task SecondRunAppliesNothing()
    {
        await using var db = await TestDb.CreateAsync("rerun");
        var source = new InMemoryMigrationSource(
        [
            new MigrationFile("common", 1, "create_log", _createLog),
            Logged("common", 2, "common/0002"),
        ]);
        var runner = TestDb.Runner(db.DataSource);

        var first = await runner.MigrateAsync(source, "linux", TestContext.Current.CancellationToken);
        var second = await runner.MigrateAsync(source, "linux", TestContext.Current.CancellationToken);

        Assert.Equal(2, first.Applied.Count);
        Assert.Empty(second.Applied);
        Assert.Equal(2, second.AlreadyApplied);
        Assert.Equal(2, await TestDb.ScalarAsync<long>(db.DataSource, "SELECT count(*) FROM apply_log"));
        Assert.Equal(SchemaState.Current, await runner.GetStateAsync(source, "linux", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task EditedAppliedFileThrowsChecksumException()
    {
        await using var db = await TestDb.CreateAsync("checksum");
        var runner = TestDb.Runner(db.DataSource);
        await runner.MigrateAsync(new InMemoryMigrationSource([new MigrationFile("common", 1, "t", "CREATE TABLE t (id int);")]), "linux", TestContext.Current.CancellationToken);

        var edited = new InMemoryMigrationSource([new MigrationFile("common", 1, "t", "CREATE TABLE t (id int, extra int);")]);

        await Assert.ThrowsAsync<MigrationChecksumException>(() => runner.MigrateAsync(edited, "linux", TestContext.Current.CancellationToken));
        Assert.Equal(1L, await TestDb.ScalarAsync<long>(db.DataSource, "SELECT count(*) FROM schema_migrations"));
    }

    [Fact]
    public async Task EnsureCurrentRefusesAnEditedAppliedFileWithAChecksumException()
    {
        await using var db = await TestDb.CreateAsync("gatechecksum");
        var runner = TestDb.Runner(db.DataSource);
        await runner.MigrateAsync(new InMemoryMigrationSource([new MigrationFile("common", 1, "t", "CREATE TABLE t (id int);")]), "linux", TestContext.Current.CancellationToken);
        var edited = new InMemoryMigrationSource([new MigrationFile("common", 1, "t", "CREATE TABLE t (id int, extra int);")]);

        var ex = await Assert.ThrowsAsync<MigrationChecksumException>(() => runner.EnsureCurrentAsync(edited, "linux", TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<MigrationChecksumException>(() => runner.GetStateAsync(edited, "linux", TestContext.Current.CancellationToken));

        Assert.Contains("common/0001_t", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MigrateGivesUpWithAMigrationExceptionWhenAnotherSessionHoldsTheAdvisoryLock()
    {
        await using var db = await TestDb.CreateAsync("lockwait");
        var postgres = new PostgresMigrationOptions { LockTimeout = TimeSpan.FromMilliseconds(300) };
        var runner = TestDb.Runner(db.DataSource, postgres: postgres);
        await using var holder = await db.DataSource.OpenConnectionAsync(TestContext.Current.CancellationToken);
        await using (var lockCmd = new NpgsqlCommand($"SELECT pg_advisory_lock({postgres.AdvisoryLockKey})", holder))
            await lockCmd.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        var source = new InMemoryMigrationSource([new MigrationFile("common", 1, "t", "CREATE TABLE t (id int);")]);

        var started = System.Diagnostics.Stopwatch.StartNew();
        var ex = await Assert.ThrowsAsync<MigrationException>(() => runner.MigrateAsync(source, "linux", TestContext.Current.CancellationToken));

        Assert.Contains("Gave up", ex.Message, StringComparison.Ordinal);
        Assert.True(started.Elapsed < TimeSpan.FromSeconds(20));
        Assert.False(await TestDb.ScalarAsync<bool>(db.DataSource, "SELECT to_regclass('t') IS NOT NULL"));
    }

    [Fact]
    public async Task MigrateGivesUpWhenAFileCannotGetATableLock()
    {
        await using var db = await TestDb.CreateAsync("tablelock");
        var runner = TestDb.Runner(db.DataSource, postgres: new PostgresMigrationOptions { LockTimeout = TimeSpan.FromMilliseconds(300) });
        var ct = TestContext.Current.CancellationToken;
        await runner.MigrateAsync(new InMemoryMigrationSource([new MigrationFile("common", 1, "t", "CREATE TABLE t (id int);")]), "linux", ct);
        await using var holder = await db.DataSource.OpenConnectionAsync(ct);
        await using var tx = await holder.BeginTransactionAsync(ct);
        await using (var lockCmd = new NpgsqlCommand("LOCK TABLE t IN ACCESS EXCLUSIVE MODE", holder, tx))
            await lockCmd.ExecuteNonQueryAsync(ct);
        var source = new InMemoryMigrationSource(
        [
            new MigrationFile("common", 1, "t", "CREATE TABLE t (id int);"),
            new MigrationFile("common", 2, "alter", "ALTER TABLE t ADD COLUMN extra int;"),
        ]);

        var ex = await Assert.ThrowsAsync<MigrationException>(() => runner.MigrateAsync(source, "linux", ct));

        Assert.Contains("common/0002_alter", ex.Message, StringComparison.Ordinal);
        await tx.RollbackAsync(ct);
        Assert.Equal(SchemaState.Behind, await runner.GetStateAsync(source, "linux", ct));
    }

    [Fact]
    public async Task RecordedFileAheadOfTheBinaryThrowsSchemaVersionException()
    {
        await using var db = await TestDb.CreateAsync("ahead");
        var runner = TestDb.Runner(db.DataSource);
        var newer = new InMemoryMigrationSource(
        [
            new MigrationFile("common", 1, "a", "CREATE TABLE a (id int);"),
            new MigrationFile("common", 2, "b", "CREATE TABLE b (id int);"),
        ]);
        await runner.MigrateAsync(newer, "linux", TestContext.Current.CancellationToken);

        var older = new InMemoryMigrationSource([new MigrationFile("common", 1, "a", "CREATE TABLE a (id int);")]);

        await Assert.ThrowsAsync<SchemaVersionException>(() => runner.MigrateAsync(older, "linux", TestContext.Current.CancellationToken));
        Assert.Equal(SchemaState.Ahead, await runner.GetStateAsync(older, "linux", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task FailingFileRollsBackItsOwnWorkAndKeepsEarlierFiles()
    {
        await using var db = await TestDb.CreateAsync("rollback");
        var runner = TestDb.Runner(db.DataSource);
        var source = new InMemoryMigrationSource(
        [
            new MigrationFile("common", 1, "a", "CREATE TABLE a (id int);"),
            new MigrationFile("common", 2, "broken", "CREATE TABLE partial_t (id int); INSERT INTO missing_table VALUES (1);"),
        ]);

        var ex = await Assert.ThrowsAsync<MigrationException>(() => runner.MigrateAsync(source, "linux", TestContext.Current.CancellationToken));

        Assert.Contains("common/0002_broken", ex.Message, StringComparison.Ordinal);
        Assert.False(await TestDb.ScalarAsync<bool>(db.DataSource, "SELECT to_regclass('partial_t') IS NOT NULL"));
        Assert.True(await TestDb.ScalarAsync<bool>(db.DataSource, "SELECT to_regclass('a') IS NOT NULL"));
        Assert.Equal(1L, await TestDb.ScalarAsync<long>(db.DataSource, "SELECT count(*) FROM schema_migrations"));
        Assert.Equal(SchemaState.Behind, await runner.GetStateAsync(source, "linux", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task NoTransactionFileCreatesIndexConcurrently()
    {
        await using var db = await TestDb.CreateAsync("notx");
        var runner = TestDb.Runner(db.DataSource);
        var source = new InMemoryMigrationSource(
        [
            new MigrationFile("common", 1, "table", "CREATE TABLE idx_t (x int);"),
            new MigrationFile("common", 2, "index", "-- @no-transaction\nCREATE INDEX CONCURRENTLY idx_t_x ON idx_t (x);"),
        ]);

        var result = await runner.MigrateAsync(source, "linux", TestContext.Current.CancellationToken);

        Assert.Equal(2, result.Applied.Count);
        Assert.True(await TestDb.ScalarAsync<bool>(db.DataSource, "SELECT EXISTS (SELECT 1 FROM pg_indexes WHERE indexname = 'idx_t_x')"));
        Assert.Equal(SchemaState.Current, await runner.GetStateAsync(source, "linux", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task OnlyTheMatchingProviderFolderApplies()
    {
        await using var db = await TestDb.CreateAsync("providers");
        var providers = new[] { "linux", "windows" };
        var runner = TestDb.Runner(db.DataSource, providerFolders: providers);
        var source = new InMemoryMigrationSource(
        [
            new MigrationFile("common", 1, "shared", "CREATE TABLE shared_t (id int);"),
            new MigrationFile("linux", 1, "linux_only", "CREATE TABLE linux_only (id int);"),
            new MigrationFile("windows", 1, "windows_only", "CREATE TABLE windows_only (id int);"),
        ]);

        var result = await runner.MigrateAsync(source, "linux", TestContext.Current.CancellationToken);

        Assert.Equal(_expectedNamespaces, result.Applied.Select(m => m.Namespace).Order(StringComparer.Ordinal));
        Assert.True(await TestDb.ScalarAsync<bool>(db.DataSource, "SELECT to_regclass('linux_only') IS NOT NULL"));
        Assert.False(await TestDb.ScalarAsync<bool>(db.DataSource, "SELECT to_regclass('windows_only') IS NOT NULL"));
    }

    [Fact]
    public async Task EnsureCurrentThrowsWhenBehindAndPassesWhenCurrent()
    {
        await using var db = await TestDb.CreateAsync("ensure");
        var runner = TestDb.Runner(db.DataSource);
        var source = new InMemoryMigrationSource([new MigrationFile("common", 1, "a", "CREATE TABLE a (id int);")]);

        var behind = await Assert.ThrowsAsync<SchemaVersionException>(() => runner.EnsureCurrentAsync(source, "linux", TestContext.Current.CancellationToken));
        Assert.Contains("older", behind.Message, StringComparison.Ordinal);

        await runner.MigrateAsync(source, "linux", TestContext.Current.CancellationToken);
        await runner.EnsureCurrentAsync(source, "linux", TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task GetStateReportsBehindCurrentAndAhead()
    {
        await using var db = await TestDb.CreateAsync("state");
        var runner = TestDb.Runner(db.DataSource);
        var one = new MigrationFile("common", 1, "a", "CREATE TABLE a (id int);");
        var two = new MigrationFile("common", 2, "b", "CREATE TABLE b (id int);");
        var three = new MigrationFile("common", 3, "c", "CREATE TABLE c (id int);");

        Assert.Equal(SchemaState.Behind, await runner.GetStateAsync(new InMemoryMigrationSource([one]), "linux", TestContext.Current.CancellationToken));

        await runner.MigrateAsync(new InMemoryMigrationSource([one, two]), "linux", TestContext.Current.CancellationToken);

        Assert.Equal(SchemaState.Current, await runner.GetStateAsync(new InMemoryMigrationSource([one, two]), "linux", TestContext.Current.CancellationToken));
        Assert.Equal(SchemaState.Ahead, await runner.GetStateAsync(new InMemoryMigrationSource([one]), "linux", TestContext.Current.CancellationToken));
        Assert.Equal(SchemaState.Behind, await runner.GetStateAsync(new InMemoryMigrationSource([one, two, three]), "linux", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SessionSettingIsReadableInsideAMigration()
    {
        await using var db = await TestDb.CreateAsync("settings");
        var options = new MigrationOptions { Settings = new Dictionary<string, string> { ["partition_count"] = "4" } };
        var runner = TestDb.Runner(db.DataSource, options);
        var source = new InMemoryMigrationSource(
        [
            new MigrationFile("common", 1, "probe", "CREATE TABLE settings_probe AS SELECT current_setting('cdax.partition_count') AS value;"),
        ]);

        await runner.MigrateAsync(source, "linux", TestContext.Current.CancellationToken);

        Assert.Equal("4", await TestDb.ScalarAsync<string>(db.DataSource, "SELECT value FROM settings_probe"));
    }

    [Fact]
    public async Task FixedSettingCannotChangeAfterTheFirstMigrate()
    {
        await using var db = await TestDb.CreateAsync("fixed");
        var source = new InMemoryMigrationSource(
        [
            new MigrationFile(
                "common",
                1,
                "schema_setting",
                "CREATE TABLE schema_setting (key text PRIMARY KEY, value text); INSERT INTO schema_setting (key, value) VALUES ('x.count', '4');"),
        ]);
        var postgres = new PostgresMigrationOptions
        {
            FixedSettingsTable = "schema_setting",
            FixedSettingKeys = new Dictionary<string, string> { ["count"] = "x.count" },
        };
        var first = TestDb.Runner(db.DataSource, new MigrationOptions { Settings = new Dictionary<string, string> { ["count"] = "4" }, FixedSettings = ["count"] }, postgres);
        await first.MigrateAsync(source, "linux", TestContext.Current.CancellationToken);

        var changed = TestDb.Runner(db.DataSource, new MigrationOptions { Settings = new Dictionary<string, string> { ["count"] = "8" }, FixedSettings = ["count"] }, postgres);

        var ex = await Assert.ThrowsAsync<MigrationException>(() => changed.MigrateAsync(source, "linux", TestContext.Current.CancellationToken));
        Assert.Contains("x.count is 8", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LegacyHistoryTableGainsNamespaceAndKeepsItsRows()
    {
        await using var db = await TestDb.CreateAsync("legacy");
        const string firstSql = "CREATE TABLE a (id int);";
        await using (var create = db.DataSource.CreateCommand(
            """
            CREATE TABLE schema_migrations (
                provider   text        NOT NULL,
                version    integer     NOT NULL,
                name       text        NOT NULL,
                checksum   text        NOT NULL,
                applied_at timestamptz NOT NULL DEFAULT now(),
                PRIMARY KEY (provider, version)
            )
            """))
        {
            await create.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }
        await using (var insert = db.DataSource.CreateCommand("INSERT INTO schema_migrations (provider, version, name, checksum) VALUES ('common', 1, 'a', $1)"))
        {
            insert.Parameters.Add(new NpgsqlParameter { Value = MigrationFile.ComputeChecksum(firstSql) });
            await insert.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }
        var runner = TestDb.Runner(db.DataSource, postgres: new PostgresMigrationOptions { WriteLegacyProviderColumn = true });
        var source = new InMemoryMigrationSource(
        [
            new MigrationFile("common", 1, "a", firstSql),
            new MigrationFile("common", 2, "b", "CREATE TABLE b (id int);"),
        ]);

        var result = await runner.MigrateAsync(source, "linux", TestContext.Current.CancellationToken);

        Assert.Single(result.Applied);
        Assert.Equal(1, result.AlreadyApplied);
        Assert.Equal(2, result.Applied[0].Version);
        Assert.True(await TestDb.ScalarAsync<bool>(db.DataSource, "SELECT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name = 'schema_migrations' AND column_name = 'namespace')"));
        Assert.True(await TestDb.ScalarAsync<bool>(db.DataSource, "SELECT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name = 'schema_migrations' AND column_name = 'provider')"));
        Assert.Equal("common", await TestDb.ScalarAsync<string>(db.DataSource, "SELECT namespace FROM schema_migrations WHERE version = 1"));
        Assert.Equal(
            "PRIMARY KEY (namespace, version)",
            await TestDb.ScalarAsync<string>(db.DataSource, "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid = 'schema_migrations'::regclass AND contype = 'p'"));
        Assert.Equal(SchemaState.Current, await runner.GetStateAsync(source, "linux", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task WriteLegacyProviderColumnCreatesProviderColumnOnNewHistory()
    {
        await using var db = await TestDb.CreateAsync("legacycol");
        var runner = TestDb.Runner(db.DataSource, postgres: new PostgresMigrationOptions { WriteLegacyProviderColumn = true });
        var source = new InMemoryMigrationSource([new MigrationFile("common", 1, "a", "CREATE TABLE a (id int);")]);

        await runner.MigrateAsync(source, "linux", TestContext.Current.CancellationToken);

        Assert.True(await TestDb.ScalarAsync<bool>(db.DataSource, "SELECT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name = 'schema_migrations' AND column_name = 'provider')"));
        Assert.Equal("common", await TestDb.ScalarAsync<string>(db.DataSource, "SELECT provider FROM schema_migrations WHERE version = 1"));
    }

    [Theory]
    [InlineData("CREATE TABLE schema_migrations (id int)")]
    [InlineData("CREATE TABLE schema_migrations (namespace text, version text, name text, checksum text); INSERT INTO schema_migrations VALUES ('common', 'abc', 'a', 'x')")]
    [InlineData("CREATE TABLE schema_migrations (namespace text, version int, name text, checksum text); INSERT INTO schema_migrations VALUES ('common', 1, 'a', NULL)")]
    [InlineData("CREATE TABLE schema_migrations (namespace text, version int, name text, checksum text); INSERT INTO schema_migrations VALUES (NULL, 1, 'a', 'x')")]
    public async Task MalformedHistoryTableIsRefusedWithASchemaVersionException(string malformedHistory)
    {
        await using var db = await TestDb.CreateAsync("badhistory");
        await using (var setup = db.DataSource.CreateCommand(malformedHistory))
            await setup.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        var runner = TestDb.Runner(db.DataSource);
        var source = new InMemoryMigrationSource([new MigrationFile("common", 1, "a", "CREATE TABLE a (id int);")]);

        var migrate = await Assert.ThrowsAsync<SchemaVersionException>(() => runner.MigrateAsync(source, "linux", TestContext.Current.CancellationToken));
        Assert.Contains("schema_migrations", migrate.Message, StringComparison.Ordinal);
        Assert.False(await TestDb.ScalarAsync<bool>(db.DataSource, "SELECT to_regclass('a') IS NOT NULL"));
        // The advisory lock is released, so a second attempt refuses the same way instead of hanging.
        await Assert.ThrowsAsync<SchemaVersionException>(() => runner.MigrateAsync(source, "linux", TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("CREATE TABLE schema_migrations (namespace text, version text, name text, checksum text); INSERT INTO schema_migrations VALUES ('common', 'abc', 'a', 'x')")]
    [InlineData("CREATE TABLE schema_migrations (namespace text, version int, name text, checksum text); INSERT INTO schema_migrations VALUES ('common', 1, 'a', NULL)")]
    public async Task MalformedHistoryTableIsRefusedByTheStateCheck(string malformedHistory)
    {
        await using var db = await TestDb.CreateAsync("badhistorystate");
        await using (var setup = db.DataSource.CreateCommand(malformedHistory))
            await setup.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        var runner = TestDb.Runner(db.DataSource);
        var source = new InMemoryMigrationSource([new MigrationFile("common", 1, "a", "CREATE TABLE a (id int);")]);

        await Assert.ThrowsAsync<SchemaVersionException>(() => runner.GetStateAsync(source, "linux", TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<SchemaVersionException>(() => runner.EnsureCurrentAsync(source, "linux", TestContext.Current.CancellationToken));
    }
}
