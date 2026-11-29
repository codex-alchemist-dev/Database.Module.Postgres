namespace Cdax.Database.Postgres.Tests.Integration;

public sealed class PostgresChangeNotifierTests
{
    [Fact]
    public async Task PublishReachesTheSubscriber()
    {
        await using var db = await TestDb.CreateAsync("notify");
        var notifier = new PostgresChangeNotifier(db.DataSource);
        var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var subscription = await notifier.SubscribeAsync("cdax_ping", (payload, _) =>
        {
            received.TrySetResult(payload);
            return Task.CompletedTask;
        }, TestContext.Current.CancellationToken);

        await notifier.PublishAsync("cdax_ping", "hello", TestContext.Current.CancellationToken);

        Assert.Equal("hello", await received.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task DisposeStopsDelivery()
    {
        await using var db = await TestDb.CreateAsync("notify_stop");
        var notifier = new PostgresChangeNotifier(db.DataSource);
        var delivered = new List<string>();
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var subscription = await notifier.SubscribeAsync("cdax_stop", (payload, _) =>
        {
            lock (delivered)
                delivered.Add(payload);
            first.TrySetResult();
            return Task.CompletedTask;
        }, TestContext.Current.CancellationToken);

        await notifier.PublishAsync("cdax_stop", "before", TestContext.Current.CancellationToken);
        await first.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await subscription.DisposeAsync();

        await notifier.PublishAsync("cdax_stop", "after", TestContext.Current.CancellationToken);
        await Task.Delay(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);

        lock (delivered)
            Assert.Equal(["before"], delivered);
    }
}
