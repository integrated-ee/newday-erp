using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using NewDay.Kernel;
using NewDay.Modules.EInvoicing;
using Npgsql;

namespace NewDay.Host.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, decisions 11 and 12 as decided on 22 Dec 2026 from the review of #899, on the real host:
/// a worker whose lease connection is cut stops calling (ES29l, ES29l1), and nothing the server logs holds a secret (ES29u).
/// </summary>
public sealed partial class EInvoiceChannelSeamHostTests
{
    /// <summary>The name of the send subscriber, whose lease decides who may call.</summary>
    private const string SendSubscriber = "e-invoicing.send";

    [Fact]
    public async Task ES29l_a_worker_whose_lease_connection_was_cut_calls_nobody_until_it_holds_the_lease_again()
    {
        // [SCENARIO] ES29l: SI-1 waits when the connection is cut. This test takes the lease, as another server would. Then SI-1
        // becomes due and SI-2 is requested: a row and an event.
        var server = await ServerAsync();
        var company = await CompanyAsync(server, Fake);
        await InvoiceAsync(server, company, send: true);
        var channel = new Operator(Fake);
        channel.Out["SI-1"] = true;
        await using var app = await StartedAsync(server, [channel]);
        await UntilAsync(async () => (await RowsAsync(server)).Count == 1, "SI-1 waiting", server);
        await using var source = NpgsqlDataSource.Create(server.Database);
        await using var other = await source.OpenConnectionAsync(Ct);
        await using var take = new NpgsqlCommand("SELECT pg_advisory_lock($1)", other) { Parameters = { new() { Value = SubscriberLease.KeyOf(SendSubscriber) } }, CommandTimeout = 60 };
        var taken = take.ExecuteScalarAsync(Ct);
        await UntilAsync(async () => await WaitingForLeaseAsync(source), "this test in the queue for the lease", server);

        await CutLeaseAsync(source);
        await taken.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        channel.Out.Clear();
        var before = channel.Tried.Count;
        await InvoiceAsync(server, company, send: true);
        for (var i = 0; i < 40; i++)
        {
            server.Clock.Now += TimeSpan.FromSeconds(10);
            await Task.Delay(TimeSpan.FromMilliseconds(200), Ct);
        }

        Assert.Equal(before, channel.Tried.Count);

        await using (var release = new NpgsqlCommand("SELECT pg_advisory_unlock($1)", other) { Parameters = { new() { Value = SubscriberLease.KeyOf(SendSubscriber) } } })
        {
            Assert.Equal(true, await release.ExecuteScalarAsync(Ct));
        }

        await UntilAsync(async () => await SentAsync(server, company, 2), "SI-1 and SI-2 sent once the lease is free", server, tick: true);
        Assert.Equal(["SI-1", "SI-2"], channel.Tried.Skip(before).Order(StringComparer.Ordinal));
        Assert.Empty(await RowsAsync(server));
    }

    [Fact]
    public async Task ES29l1_two_servers_send_every_document_once_after_the_lease_was_cut()
    {
        // [SCENARIO] ES29l1: one operator, slow enough for two servers that both believe they hold the lease to call it with the
        // same document. Nothing is under way when the connection is cut, so not even the message key has to help.
        var server = await ServerAsync();
        var company = await CompanyAsync(server, Fake);
        await InvoiceAsync(server, company, send: true);
        var channel = new Operator(Fake) { Takes = TimeSpan.FromMilliseconds(400) };
        await using var first = await StartedAsync(server, [channel]);
        await using var second = await StartedAsync(server, [channel]);
        await UntilAsync(async () => await SentAsync(server, company, 1), "SI-1 sent", server);

        await using var source = NpgsqlDataSource.Create(server.Database);
        await CutLeaseAsync(source);
        for (var i = 2; i <= 7; i++)
        {
            await InvoiceAsync(server, company, send: true);
        }

        await UntilAsync(async () => await SentAsync(server, company, 7), "SI-1 to SI-7 sent", server);
        await Task.Delay(TimeSpan.FromSeconds(3), Ct); // a second server that is behind would send them again now
        Assert.Equal(Enumerable.Range(1, 7).Select(i => $"SI-{i}"), channel.Tried.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ES29u_nothing_the_server_logs_holds_a_secret(bool unreachable)
    {
        // [SCENARIO] ES29u: also what the subscriber's loop and the poll cycle log of an error that reaches them.
        const string Leaky = "login failed: password=hunter2-x access_token=t0k3n-y Authorization: Bearer b34r3r-z";
        Exception Fault() => unreachable
            ? new EInvoiceChannelUnavailableException(Leaky, new HttpRequestException(Leaky))
            : new InvalidOperationException(Leaky, new HttpRequestException(Leaky));
        var server = await ServerAsync() with { Logs = new EverythingLogged() };
        var company = await CompanyAsync(server, Fake);
        await InvoiceAsync(server, company, send: true);
        var register = new RegisterOperator(Fake) { Fault = Fault, ListFault = Fault };
        await using (var app = await StartedAsync(server, [register]))
        {
            await UntilAsync(() => Task.FromResult(register.Tried.Count >= 2 && register.Lists >= 1), "two sends and a listing that failed", server, tick: true);
            await UntilAsync(async () => (await CopyAsync(server, register)).ErrorCode is not null, "the failed sync recorded", server);
        }

        var logged = server.Logs.Text;
        Assert.Contains(unreachable ? "login failed" : nameof(InvalidOperationException), logged, StringComparison.Ordinal);
        Assert.All(["hunter2-x", "t0k3n-y", "b34r3r-z"], secret => Assert.DoesNotContain(secret, logged, StringComparison.Ordinal));
        Assert.All(["hunter2-x", "t0k3n-y", "b34r3r-z"], secret => Assert.DoesNotContain(secret, RowsText().GetAwaiter().GetResult(), StringComparison.Ordinal));

        async Task<string> RowsText() => string.Join('\n', (await RowsAsync(server)).Select(r => r.LastError)) + (await CopyAsync(server, register)).ErrorMessage;
    }

    /// <summary>SI-1 to SI-n are all sent.</summary>
    private static async Task<bool> SentAsync(Server server, CompanyId company, int documents)
    {
        for (var i = documents; i >= 1; i--)
        {
            if ((await OutboundAsync(server, company, $"SI-{i}"))?.Status != OutboundEInvoiceStatus.Sent)
            {
                return false;
            }
        }

        return true;
    }

    private const string LeaseLocks = """
        FROM pg_locks WHERE locktype = 'advisory' AND database = (SELECT oid FROM pg_database WHERE datname = current_database())
        AND ((classid::bigint << 32) | objid::bigint) = $1 AND pid <> pg_backend_pid()
        """;

    /// <summary>Ends the connection that holds the send subscriber's lease, as a network fault or a database failover does.</summary>
    private static async Task CutLeaseAsync(NpgsqlDataSource source)
    {
        await using var cut = source.CreateCommand("SELECT count(pg_terminate_backend(pid)) " + LeaseLocks + " AND granted");
        cut.Parameters.Add(new() { Value = SubscriberLease.KeyOf(SendSubscriber) });
        Assert.Equal(1L, await cut.ExecuteScalarAsync(Ct)); // Test setup: exactly one server held it.
    }

    private static async Task<bool> WaitingForLeaseAsync(NpgsqlDataSource source)
    {
        await using var waiting = source.CreateCommand("SELECT count(*) " + LeaseLocks + " AND NOT granted");
        waiting.Parameters.Add(new() { Value = SubscriberLease.KeyOf(SendSubscriber) });
        return (long)(await waiting.ExecuteScalarAsync(Ct))! == 1;
    }

    /// <summary>Keeps everything that is logged as a text sink would write it: the message, its values and the exception with its inner ones.</summary>
    private sealed class EverythingLogged : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> _lines = new();

        public string Text => string.Join('\n', _lines);

        public ILogger CreateLogger(string categoryName) => new Logger(_lines, categoryName);

        public void Dispose()
        {
        }

        private sealed class Logger(ConcurrentQueue<string> lines, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                ArgumentNullException.ThrowIfNull(formatter);
                var values = state as IReadOnlyList<KeyValuePair<string, object?>> ?? [];
                lines.Enqueue($"{logLevel} {category}: {formatter(state, exception)} {string.Join(' ', values.Select(v => v.Value))} {exception}");
            }
        }
    }
}
