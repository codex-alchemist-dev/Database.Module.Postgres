using System.Text.RegularExpressions;
using Npgsql;

namespace Cdax.Database.Postgres;

/// <summary>
/// <see cref="IChangeNotifier"/> over <c>NOTIFY</c> and <c>LISTEN</c>. Messages are hints (a notification can be missed during a reconnect), so
/// subscribers re-read the data. Channel names are plain lowercase identifiers; a payload is limited by the server (8000 bytes by default).
/// </summary>
public sealed partial class PostgresChangeNotifier(NpgsqlDataSource dataSource) : IChangeNotifier
{
    private readonly NpgsqlDataSource _dataSource = dataSource ?? throw new ArgumentNullException(nameof(dataSource));

    /// <inheritdoc />
    public async Task PublishAsync(string channel, string payload, CancellationToken ct = default)
    {
        RequireChannel(channel);
        ArgumentNullException.ThrowIfNull(payload);
        await using var cmd = _dataSource.CreateCommand("SELECT pg_notify($1, $2)");
        cmd.Parameters.Add(new NpgsqlParameter { Value = channel });
        cmd.Parameters.Add(new NpgsqlParameter { Value = payload });
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IAsyncDisposable> SubscribeAsync(string channel, Func<string, CancellationToken, Task> onMessage, CancellationToken ct = default)
    {
        RequireChannel(channel);
        ArgumentNullException.ThrowIfNull(onMessage);
        var conn = await _dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        var subscription = new Subscription(conn);
        try
        {
            conn.Notification += (_, e) =>
            {
                if (e.Channel == channel)
                    _ = subscription.DispatchAsync(onMessage, e.Payload);
            };
            await using var listen = new NpgsqlCommand($"LISTEN {channel}", conn);
            await listen.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            subscription.StartWaiting();
            return subscription;
        }
        catch
        {
            await subscription.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static void RequireChannel(string channel)
    {
        if (!Channel().IsMatch(channel ?? ""))
            throw new ArgumentException("A channel is a plain lowercase identifier.", nameof(channel));
    }

    [GeneratedRegex("^[a-z_][a-z0-9_]{0,62}$")]
    private static partial Regex Channel();

    private sealed class Subscription(NpgsqlConnection conn) : IAsyncDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private Task _wait = Task.CompletedTask;

        public void StartWaiting() => _wait = Task.Run(async () =>
        {
            try
            {
                while (!_stop.IsCancellationRequested)
                    await conn.WaitAsync(_stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (NpgsqlException)
            {
                // The connection dropped; the subscriber treats notifications as hints and re-reads.
            }
        });

        public async Task DispatchAsync(Func<string, CancellationToken, Task> onMessage, string payload)
        {
            try
            {
                await onMessage(payload, _stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync().ConfigureAwait(false);
            await _wait.ConfigureAwait(false);
            await conn.DisposeAsync().ConfigureAwait(false);
            _stop.Dispose();
        }
    }
}
