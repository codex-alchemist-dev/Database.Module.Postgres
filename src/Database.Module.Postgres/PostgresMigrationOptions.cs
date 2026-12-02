using System.Text.RegularExpressions;

namespace Cdax.Database.Postgres;

/// <summary>How the Postgres runner names its bookkeeping. Defaults are neutral; a host sets its own names.</summary>
public sealed partial record PostgresMigrationOptions
{
    /// <summary>History table (<c>schema_migrations</c> by default). A plain lowercase identifier.</summary>
    public string HistoryTable { get; init; } = "schema_migrations";

    /// <summary>Session-wide advisory-lock key held for the whole run. Pick one per application so unrelated programs on one server do not queue on each other.</summary>
    public long AdvisoryLockKey { get; init; } = 0x4344_4158_4D49_4752; // "CDAXMIGR"

    /// <summary>Prefix of the session settings migrations read through <c>current_setting</c>: setting <c>partition_count</c> is exposed as <c>{prefix}partition_count</c>. Must end with a dot.</summary>
    public string SessionSettingPrefix { get; init; } = "cdax.";

    /// <summary>Table where fixed settings are recorded by a migration (columns <c>key</c> and <c>value</c>); null skips the check.</summary>
    public string? FixedSettingsTable { get; init; }

    /// <summary>Maps a setting name from <see cref="Cdax.Database.MigrationOptions.FixedSettings"/> to its row key in <see cref="FixedSettingsTable"/>; a setting not listed uses its own name.</summary>
    public IReadOnlyDictionary<string, string> FixedSettingKeys { get; init; } = new Dictionary<string, string>();

    /// <summary>True to keep a <c>provider</c> column in the history table (written equal to the namespace) and to upgrade a history table that predates namespaces, so older builds still read it.</summary>
    public bool WriteLegacyProviderColumn { get; init; }

    /// <summary>How long a run (or a state read) waits for the advisory lock or any table lock before it refuses with a <see cref="MigrationException"/> instead of waiting forever (<c>lock_timeout</c>). 30 seconds by default; <see cref="TimeSpan.Zero"/> disables the bound.</summary>
    public TimeSpan LockTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Throws when a name that is spliced into SQL is not a plain identifier.</summary>
    /// <exception cref="ArgumentException">A name is not a plain lowercase identifier, or the prefix does not end with a dot.</exception>
    public void Validate()
    {
        RequireIdentifier(HistoryTable, nameof(HistoryTable));
        if (FixedSettingsTable is not null)
            RequireIdentifier(FixedSettingsTable, nameof(FixedSettingsTable));
        if (LockTimeout < TimeSpan.Zero)
            throw new ArgumentException("The lock timeout cannot be negative.", nameof(LockTimeout));
        if (!SessionSettingPrefix.EndsWith('.') || !Prefix().IsMatch(SessionSettingPrefix))
            throw new ArgumentException("The session setting prefix is lowercase letters, digits or underscores and ends with a dot.", nameof(SessionSettingPrefix));
    }

    private static void RequireIdentifier(string name, string what)
    {
        if (!Identifier().IsMatch(name))
            throw new ArgumentException($"{what} must be a plain lowercase identifier.", what);
    }

    [GeneratedRegex("^[a-z_][a-z0-9_]{0,62}$")]
    private static partial Regex Identifier();

    [GeneratedRegex(@"^[a-z_][a-z0-9_]*\.$")]
    private static partial Regex Prefix();
}
