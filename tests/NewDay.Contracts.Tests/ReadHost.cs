using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Contracts.Tests.JsonRead;
using static NewDay.Contracts.Tests.ToyHost;

namespace NewDay.Contracts.Tests;

/// <summary>The host over a kernel a test fills itself, read over REST and MCP by whoever <see cref="Reader"/> is at that moment. No Docker.</summary>
internal sealed class ReadHost : IAsyncDisposable
{
    private readonly WebApplication _app;

    private ReadHost(WebApplication app, Caller reader)
    {
        _app = app;
        Client = app.GetTestClient();
        Reader = reader;
    }

    /// <summary>Who calls, over either surface.</summary>
    public Caller Reader { get; set; }

    public HttpClient Client { get; }

    /// <param name="kernel">The kernel; it may know a module that the host no longer has.</param>
    /// <param name="modules">The modules the host is started with.</param>
    /// <param name="reader">Who calls first.</param>
    /// <param name="reads">Who may read what; everybody everything when null.</param>
    public static async Task<ReadHost> StartAsync(InMemoryKernel kernel, IModule[] modules, Caller reader, IReadAccessPolicy? reads = null)
    {
        ReadHost? host = null;
        var builder = NewDayHost.CreateBuilder(["--environment=Testing"], modules);
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IKernel>(kernel);
        builder.Services.AddSingleton<ICallerContext>(new FakeCallerContext(_ => host!.Reader));
        if (reads is not null)
        {
            builder.Services.AddSingleton(reads);
        }

        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        return host = new ReadHost(app, reader);
    }

    /// <summary>The body of a read over REST, which must succeed.</summary>
    public async Task<JsonObject> GetAsync(string path)
    {
        using var response = await Client.GetAsync(new Uri(path, UriKind.Relative), Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {text}");
        return Obj(JsonNode.Parse(text));
    }

    /// <summary>The answer of an MCP tool, which must succeed. MCP sends it twice, as data and as text: both say the same.</summary>
    public async Task<JsonObject> CallAsync(string tool, JsonObject arguments)
    {
        await using var mcp = await McpTestClient.ConnectAsync(_app);
        var result = await mcp.CallAsync(tool, arguments);
        var text = McpTestClient.Text(result);
        Assert.False(result.IsError == true, text);
        var answer = McpTestClient.Structured(result);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(text), answer), text);
        return answer;
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await _app.DisposeAsync();
    }
}
