using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;

namespace NewDay.Contracts.Tests;

/// <summary>
/// #394: the MCP test client's connection does not depend on how fast the host answers. Under a loaded test run a cold
/// host answered the client's first request (server/discover) after the SDK's 5 s probe timeout, and the SDK's
/// fallback to the older initialize handshake failed the connection or connected on the older protocol revision.
/// </summary>
public sealed partial class McpTestClientTests
{
    /// <summary>
    /// The latest revision of the MCP SDK (2.3.1), the one it prefers and probes with server/discover (the SDK's internal
    /// <c>McpProtocolVersions.July2026ProtocolVersion</c>).
    /// </summary>
    private const string LatestRevision = "2026-07-28";

    /// <summary>The last revision with the initialize handshake (the SDK's <c>McpProtocolVersions.November2025ProtocolVersion</c>).</summary>
    private const string InitializeRevision = "2025-11-25";

    [Fact]
    public async Task A_host_slower_to_answer_than_the_SDK_s_discovery_probe_is_connected_on_the_same_revision_as_a_fast_one()
    {
        // The host holds the first MCP request it gets a second longer than the SDK's default probe (5 s in 2.3.1), so
        // a client with the default would give up on server/discover and fall back.
        var defaults = new McpClientOptions();
        var probe = defaults.DiscoverProbeTimeout;
        Assert.NotEqual(Timeout.InfiniteTimeSpan, probe);
        Assert.True(probe > TimeSpan.Zero, $"The SDK's default discover probe timeout is {probe}.");
        var hold = probe + TimeSpan.FromSeconds(1);
        Assert.True(hold < defaults.InitializationTimeout, $"A hold of {hold} would outlast the SDK's initialization timeout ({defaults.InitializationTimeout}).");
        var slowFirst = new FirstMcpRequestHeld(hold);
        await using var app = await ToyHost.StartAsync(ToyHost.ToyKernel(), services => services.AddSingleton<IStartupFilter>(slowFirst));

        await using var slow = await McpTestClient.ConnectAsync(app);
        await using var fast = await McpTestClient.ConnectAsync(app);

        Assert.Equal(LatestRevision, fast.Client.NegotiatedProtocolVersion);
        Assert.Equal(fast.Client.NegotiatedProtocolVersion, slow.Client.NegotiatedProtocolVersion);
        Assert.NotEmpty(await slow.ListToolsAsync());
        Assert.Equal(1, slowFirst.Held);
    }

    [Fact]
    public async Task A_client_that_asks_for_the_initialize_handshake_revision_connects_on_it_and_lists_the_same_tools()
    {
        // A client that pins 2025-11-25 (an older SDK, or one that cannot do server/discover) sends no probe and opens
        // with the initialize handshake; the stateless server serves it the same tools as a client on the latest revision.
        await using var app = await ToyHost.StartAsync(ToyHost.ToyKernel());

        await using var older = await McpTestClient.ConnectAsync(app, new McpClientOptions { ProtocolVersion = InitializeRevision });
        await using var latest = await McpTestClient.ConnectAsync(app);

        Assert.Equal(InitializeRevision, older.Client.NegotiatedProtocolVersion);
        Assert.Equal(LatestRevision, latest.Client.NegotiatedProtocolVersion);
        var tools = await older.ListToolsAsync();
        Assert.NotEmpty(tools);
        Assert.Equal(
            (await latest.ListToolsAsync()).Select(t => t.Name).Order(StringComparer.Ordinal),
            tools.Select(t => t.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_failed_connection_shows_only_the_log_since_it_began_and_at_most_its_latest_entries()
    {
        // The log is the host's, kept for the host's whole life; a failed connection shows what was logged while it
        // tried, at most the latest McpTestClient.FailureLogEntries entries, not everything since the host started.
        var refused = new McpRequestsRefused { EntriesPerRequest = 5 };
        await using var app = await ToyHost.StartAsync(ToyHost.ToyKernel(), services => services.AddSingleton<IStartupFilter>(refused));

        var first = Entries(await Assert.ThrowsAsync<InvalidOperationException>(() => McpTestClient.ConnectAsync(app)));
        var second = Entries(await Assert.ThrowsAsync<InvalidOperationException>(() => McpTestClient.ConnectAsync(app)));

        Assert.NotEmpty(first);
        Assert.NotEmpty(second);
        Assert.Empty(first.Intersect(second));

        refused.EntriesPerRequest = McpTestClient.FailureLogEntries + 50;
        var third = Entries(await Assert.ThrowsAsync<InvalidOperationException>(() => McpTestClient.ConnectAsync(app)));

        Assert.InRange(third.Length, 1, McpTestClient.FailureLogEntries);
        Assert.Contains(refused.Logged, third);
        Assert.Empty(third.Intersect(second));
    }

    /// <summary>The numbers of the refused-request entries a failed connection's message shows.</summary>
    private static int[] Entries(InvalidOperationException failure) =>
    [
        .. failure.Message.Split(Environment.NewLine)
            .Select(line => line.IndexOf(McpRequestsRefused.Entry, StringComparison.Ordinal) is var at and >= 0
                ? int.Parse(line.AsSpan(at + McpRequestsRefused.Entry.Length, 5), System.Globalization.CultureInfo.InvariantCulture)
                : -1)
            .Where(number => number >= 0),
    ];

    /// <summary>Holds the first POST to the MCP endpoint before the host sees it.</summary>
    private sealed class FirstMcpRequestHeld(TimeSpan delay) : IStartupFilter
    {
        private int _requests;
        private int _held;

        public int Held => Volatile.Read(ref _held);

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, nextMiddleware) =>
            {
                if (HttpMethods.IsPost(context.Request.Method)
                    && context.Request.Path == ContractEndpoints.McpPath
                    && Interlocked.Increment(ref _requests) == 1)
                {
                    Interlocked.Increment(ref _held);
                    await Task.Delay(delay, context.RequestAborted);
                }

                await nextMiddleware(context);
            });
            next(app);
        };
    }

    /// <summary>Answers every POST to the MCP endpoint with 500, after logging numbered warnings on the host.</summary>
    private sealed class McpRequestsRefused : IStartupFilter
    {
        /// <summary>What each entry's message starts with, before its five-digit number.</summary>
        public const string Entry = "Refused request entry ";

        private int _logged;
        private volatile int _entriesPerRequest;

        public int EntriesPerRequest
        {
            get => _entriesPerRequest;
            set => _entriesPerRequest = value;
        }

        /// <summary>The number of the last entry logged.</summary>
        public int Logged => Volatile.Read(ref _logged);

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, nextMiddleware) =>
            {
                if (HttpMethods.IsPost(context.Request.Method) && context.Request.Path == ContractEndpoints.McpPath)
                {
                    var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger<McpRequestsRefused>();
                    for (var i = 0; i < EntriesPerRequest; i++)
                    {
                        Log.Refused(logger, Interlocked.Increment(ref _logged));
                    }

                    context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                    return;
                }

                await nextMiddleware(context);
            });
            next(app);
        };
    }

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Warning, Message = McpRequestsRefused.Entry + "{Number:D5}")]
        public static partial void Refused(ILogger logger, int number);
    }
}
