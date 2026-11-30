namespace Cdax.Database.Postgres.Tests.Unit;

public sealed class PostgresMigrationOptionsTests
{
    [Fact]
    public void DefaultsValidate()
    {
        new PostgresMigrationOptions().Validate();
    }

    [Theory]
    [InlineData("Schema_Migrations")]
    [InlineData("schema migrations")]
    [InlineData("1schema")]
    [InlineData("public.schema_migrations")]
    [InlineData("")]
    public void HistoryTableMustBePlainLowercaseIdentifier(string name)
    {
        var options = new PostgresMigrationOptions { HistoryTable = name };

        var ex = Assert.Throws<ArgumentException>(() => options.Validate());
        Assert.Equal("HistoryTable", ex.ParamName);
    }

    [Fact]
    public void LockTimeoutDefaultsTo30SecondsAndRejectsNegative()
    {
        Assert.Equal(TimeSpan.FromSeconds(30), new PostgresMigrationOptions().LockTimeout);
        new PostgresMigrationOptions { LockTimeout = TimeSpan.Zero }.Validate();

        var ex = Assert.Throws<ArgumentException>(() => new PostgresMigrationOptions { LockTimeout = TimeSpan.FromSeconds(-1) }.Validate());
        Assert.Equal("LockTimeout", ex.ParamName);
    }

    [Theory]
    [InlineData("cdax")]
    [InlineData("cdax-")]
    [InlineData("")]
    public void SessionSettingPrefixMustEndWithDot(string prefix)
    {
        var options = new PostgresMigrationOptions { SessionSettingPrefix = prefix };

        var ex = Assert.Throws<ArgumentException>(() => options.Validate());
        Assert.Equal("SessionSettingPrefix", ex.ParamName);
    }

    [Fact]
    public void SessionSettingPrefixRejectsUppercase()
    {
        var options = new PostgresMigrationOptions { SessionSettingPrefix = "CDAX." };

        Assert.Throws<ArgumentException>(() => options.Validate());
    }

    [Fact]
    public void FixedSettingsTableMustBePlainIdentifierWhenSet()
    {
        var options = new PostgresMigrationOptions { FixedSettingsTable = "fixed settings" };

        var ex = Assert.Throws<ArgumentException>(() => options.Validate());
        Assert.Equal("FixedSettingsTable", ex.ParamName);
    }

    [Fact]
    public void NullFixedSettingsTableIsAllowed()
    {
        new PostgresMigrationOptions { FixedSettingsTable = null }.Validate();
    }
}
