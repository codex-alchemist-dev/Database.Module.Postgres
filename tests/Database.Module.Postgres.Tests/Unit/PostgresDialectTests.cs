namespace Cdax.Database.Postgres.Tests.Unit;

public sealed class PostgresDialectTests
{
    [Fact]
    public void QuoteIdentifierDoublesEmbeddedQuotes()
    {
        Assert.Equal("\"my\"\"table\"", PostgresDialect.Instance.QuoteIdentifier("my\"table"));
    }

    [Fact]
    public void QuoteIdentifierWrapsPlainNames()
    {
        Assert.Equal("\"schema_migrations\"", PostgresDialect.Instance.QuoteIdentifier("schema_migrations"));
    }

    [Fact]
    public void QuoteIdentifierRejectsEmptyName()
    {
        Assert.Throws<ArgumentException>(() => PostgresDialect.Instance.QuoteIdentifier(""));
    }

    [Theory]
    [InlineData(0, "$1")]
    [InlineData(1, "$2")]
    [InlineData(9, "$10")]
    public void PlaceholderIsOneBasedFromZeroBasedIndex(int index, string expected)
    {
        Assert.Equal(expected, PostgresDialect.Instance.Placeholder(index));
    }

    [Fact]
    public void PlaceholderRejectsNegativeIndex()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => PostgresDialect.Instance.Placeholder(-1));
    }

    [Fact]
    public void CurrentTimestampIsNow()
    {
        Assert.Equal("now()", PostgresDialect.Instance.CurrentTimestampExpression);
    }
}
