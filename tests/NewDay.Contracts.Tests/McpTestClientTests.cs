using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace NewDay.Contracts.Tests;

/// <summary>
/// #394: the MCP test client's connection does not depend on how fast the host answers. Under a loaded test run a cold
/// host answered the client's first request (server/discover) after the SDK's 5 s probe timeout, and the SDK's
/// fallback to the older initialize handshake failed the connection or connected on the older protocol revision.
/// </summary>
public sealed class McpTestClientTests
{
    [Fact]
    public async Task A_host_slower_to_answer_than_the_SDK_s_discovery_probe_is_connected_on_the_same_revision_as_a_fast_one()
    {
        // The host holds the first MCP request it gets for 6 s, longer than the SDK's default probe of 5 s.
        var slowFirst = new FirstMcpRequestHeld(TimeSpan.FromSeconds(6));
        await using var app = await ToyHost.StartAsync(ToyHost.ToyKernel(), services => services.AddSingleton<IStartupFilter>(slowFirst));

        await using var slow = await McpTestClient.ConnectAsync(app);
        await using var fast = await McpTestClient.ConnectAsync(app);

        Assert.NotNull(fast.Client.NegotiatedProtocolVersion);
        Assert.Equal(fast.Client.NegotiatedProtocolVersion, slow.Client.NegotiatedProtocolVersion);
        Assert.NotEmpty(await slow.ListToolsAsync());
        Assert.Equal(1, slowFirst.Held);
    }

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
}
