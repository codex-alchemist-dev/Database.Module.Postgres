namespace Cdax.Database.Postgres.Tests.Unit;

public sealed class PostgresChangeNotifierValidationTests
{
    // Channel names are validated before any connection is opened, so no server is needed.
    private static readonly PostgresChangeNotifier _notifier = new(Npgsql.NpgsqlDataSource.Create("Host=localhost;Port=1"));

    [Theory]
    [InlineData("Bad-Channel")]
    [InlineData("UpperCase")]
    [InlineData("1starts_with_digit")]
    [InlineData("has space")]
    [InlineData("")]
    public async Task PublishRejectsBadChannelNames(string channel)
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _notifier.PublishAsync(channel, "payload", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task PublishRejectsChannelLongerThan63Characters()
    {
        var channel = "a" + new string('b', 63);
        await Assert.ThrowsAsync<ArgumentException>(() => _notifier.PublishAsync(channel, "payload", TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("Bad-Channel")]
    [InlineData("")]
    public async Task SubscribeRejectsBadChannelNames(string channel)
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _notifier.SubscribeAsync(channel, static (_, _) => Task.CompletedTask, TestContext.Current.CancellationToken));
    }
}
