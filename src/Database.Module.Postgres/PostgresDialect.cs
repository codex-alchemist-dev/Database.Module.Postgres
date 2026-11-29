using System.Globalization;

namespace Cdax.Database.Postgres;

/// <summary>The PostgreSQL SQL dialect.</summary>
public sealed class PostgresDialect : ISqlDialect
{
    /// <summary>The shared instance.</summary>
    public static PostgresDialect Instance { get; } = new();

    /// <inheritdoc />
    public string CurrentTimestampExpression => "now()";

    /// <inheritdoc />
    public string QuoteIdentifier(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        return "\"" + name.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    /// <inheritdoc />
    public string Placeholder(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        return "$" + (index + 1).ToString(CultureInfo.InvariantCulture);
    }
}
