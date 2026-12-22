using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NewDay.Contracts.Tests.Toy;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Kernel.Testing;

namespace NewDay.Contracts.Tests;

/// <summary>Starts the real host under TestServer, the way tests/NewDay.Host.Tests does, with the toy module.</summary>
public static class ToyHost
{
    /// <summary>The test's cancellation token.</summary>
    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The toy contracts, generated fresh.</summary>
    public static ContractSet ToyContracts() => ContractSet.Generate(ModuleCatalog.Build([new ToyModule()]));

    /// <summary>A kernel with the toy module, the invoice series "INV-0001…" and account A-1 already open.</summary>
    public static InMemoryKernel ToyKernel() =>
        new InMemoryKernel(new ToyModule())
            .DefineNumberSeries(new NumberSeriesDefinition(ToyModule.InvoiceSeries, "INV-", 4))
            .Seed(ToyModule.Account("A-1"), new AccountOpened("A-1", "Alice", AccountKind.Current));

    /// <summary>Starts the host with the toy module; <paramref name="kernel"/> null means no kernel is registered.</summary>
    public static async Task<WebApplication> StartAsync(IKernel? kernel, Action<IServiceCollection>? services = null, string environment = "Testing")
    {
        var builder = NewDayHost.CreateBuilder(["--environment=" + environment], [new ToyModule()]);
        builder.WebHost.UseTestServer();
        if (kernel is not null)
        {
            builder.Services.AddSingleton<IKernel>(kernel);
        }

        services?.Invoke(builder.Services);
        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        return app;
    }

    /// <summary>POSTs a JSON body.</summary>
    public static Task<HttpResponseMessage> PostAsync(HttpClient client, string path, JsonNode body) => PostRawAsync(client, path, body.ToJsonString());

    /// <summary>POSTs raw text as application/json.</summary>
    public static async Task<HttpResponseMessage> PostRawAsync(HttpClient client, string path, string body)
    {
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        return await client.PostAsync(path, content, Ct);
    }

    /// <summary>The body as a JSON object.</summary>
    public static async Task<JsonObject> BodyAsync(HttpResponseMessage response) =>
        JsonRead.Obj(JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct)));

    /// <summary>The body read as the wire record <see cref="CommandResult"/>.</summary>
    public static async Task<CommandResult> ResultAsync(HttpResponseMessage response) =>
        JsonSerializer.Deserialize<CommandResult>(await response.Content.ReadAsStringAsync(Ct), ContractJson.Options)
        ?? throw new InvalidOperationException("The response body is JSON null.");

    /// <summary>The single error of an <see cref="ErrorResponse"/> body.</summary>
    public static async Task<TypedError> SingleErrorAsync(HttpResponseMessage response)
    {
        var body = JsonSerializer.Deserialize<ErrorResponse>(await response.Content.ReadAsStringAsync(Ct), ContractJson.Options);
        Assert.NotNull(body);
        return Assert.Single(body.Errors);
    }

    /// <summary>Canonical text of a wire value, for comparing a simulation with an execution.</summary>
    public static string Wire(object value) => JsonSerializer.Serialize(value, ContractJson.Options);
}

/// <summary>Toy command payloads as JSON, the way an external client would send them.</summary>
public static class Payloads
{
    /// <summary>The reason the tests give where one is needed (agents, commands marked [RequiresReason]; #368).</summary>
    public const string Reason = NewDay.Kernel.Testing.TestContexts.Reason;

    /// <summary>The payload with <c>provenance.reason</c> set (REST body, MCP arguments or plan), for an agent or a marked command.</summary>
    public static JsonObject Because(JsonObject payload, string reason = Reason)
    {
        payload["provenance"] = new JsonObject { ["reason"] = reason };
        return payload;
    }

    public static JsonObject Deposit(Guid id, string accountNo, decimal amount) =>
        new() { ["commandId"] = id, ["accountNo"] = accountNo, ["amount"] = amount };

    public static JsonObject OpenAccount(Guid id, string accountNo, string name) =>
        new() { ["commandId"] = id, ["accountNo"] = accountNo, ["name"] = name, ["kind"] = "savings-plus" };

    /// <summary>2 × 50.00 + 1.5 × 33.33 = 149.995, rounded to 150.00 EUR.</summary>
    public static JsonObject Invoice(Guid id, string accountNo) =>
        new()
        {
            ["commandId"] = id,
            ["accountNo"] = accountNo,
            ["invoiceDate"] = "2026-11-30",
            ["lines"] = new JsonArray(
                new JsonObject { ["description"] = "Consulting", ["quantity"] = 2m, ["unitPrice"] = 50.00m },
                new JsonObject { ["description"] = "Travel", ["quantity"] = 1.5m, ["unitPrice"] = 33.33m }),
        };

    public static JsonObject Step(string command, JsonObject input) => new() { ["command"] = command, ["input"] = input };

    public static JsonObject Plan(params JsonObject[] steps)
    {
        var array = new JsonArray();
        foreach (var step in steps)
        {
            array.Add((JsonNode)step);
        }

        return new JsonObject { ["steps"] = array };
    }
}

/// <summary>Small JSON accessors that fail the test with a clear message instead of a null reference.</summary>
public static class JsonRead
{
    public static JsonObject Obj(JsonNode? node) => Assert.IsType<JsonObject>(node);

    public static JsonArray Arr(JsonNode? node) => Assert.IsType<JsonArray>(node);

    public static string Str(JsonNode? node)
    {
        Assert.NotNull(node);
        return node.GetValue<string>();
    }

    public static bool Bool(JsonNode? node)
    {
        Assert.NotNull(node);
        return node.GetValue<bool>();
    }

    /// <summary>A JSON number as decimal, whatever CLR type backs the node.</summary>
    public static decimal Num(JsonNode? node)
    {
        Assert.NotNull(node);
        return decimal.Parse(node.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture);
    }

    public static string[] Strings(JsonNode? array) => Arr(array).Select(Str).ToArray();

    /// <summary>The JSON Schema "type" as a list: "string" gives ["string"], ["string","null"] stays.</summary>
    public static string[] Types(JsonNode? type) => type switch
    {
        JsonArray array => array.Select(Str).ToArray(),
        JsonValue value => [value.GetValue<string>()],
        _ => [],
    };

    /// <summary>Property names of an object node, sorted ordinally.</summary>
    public static string[] Keys(JsonNode? node) => Obj(node).Select(p => p.Key).Order(StringComparer.Ordinal).ToArray();

    /// <summary>The codes of the "errors" array of a CommandResult or ErrorResponse object.</summary>
    public static string[] ErrorCodes(JsonObject body) => Arr(body["errors"]).Select(e => Str(Obj(e)["code"])).ToArray();
}

/// <summary>One call the spy kernel received.</summary>
public sealed record SpyCall(ExecutionMode Mode, CommandContext Context, CommandPlan Plan);

/// <summary>Wraps a kernel and records every call, to see what context the API gave the kernel.</summary>
public sealed class SpyKernel(IKernel inner) : IKernel
{
    private readonly ConcurrentQueue<SpyCall> _calls = new();

    public IReadOnlyList<SpyCall> Calls => [.. _calls];

    public Task<ExecutionResult> SimulateAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default)
    {
        _calls.Enqueue(new SpyCall(ExecutionMode.Simulate, context, plan));
        return inner.SimulateAsync(context, plan, cancellationToken);
    }

    public Task<ExecutionResult> ExecuteAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default)
    {
        _calls.Enqueue(new SpyCall(ExecutionMode.Execute, context, plan));
        return inner.ExecuteAsync(context, plan, cancellationToken);
    }
}

/// <summary>An identity stand-in: returns whatever caller the test wants per surface and records the surfaces asked.</summary>
public sealed class FakeCallerContext(Func<ApiSurface, Caller?> resolve) : ICallerContext
{
    private readonly ConcurrentQueue<ApiSurface> _surfaces = new();

    public static readonly TenantId Tenant = new(new Guid("00000000-0000-0000-0000-00000000f0a1"));

    public static readonly CompanyId Company = new(new Guid("00000000-0000-0000-0000-00000000f0c1"));

    public IReadOnlyList<ApiSurface> Surfaces => [.. _surfaces];

    /// <summary>An agent "agent-7" acting for person "person-3" over MCP; the person themself over REST.</summary>
    public static FakeCallerContext AgentForPerson() => new(surface => surface == ApiSurface.Mcp
        ? new Caller(new CommandContext(Tenant, Company, new Actor("agent-7", ActorKind.Agent)), Scopes("toy.accounting"), "person-3")
        : new Caller(new CommandContext(Tenant, Company, new Actor("person-3", ActorKind.Person)), Scopes("toy.accounting")));

    /// <summary>Nobody is signed in.</summary>
    public static FakeCallerContext Anonymous() => new(_ => null);

    public static HashSet<string> Scopes(params string[] scopes) => new(scopes, StringComparer.Ordinal);

    public ValueTask<Caller?> ResolveAsync(HttpContext http, ApiSurface surface, CancellationToken cancellationToken)
    {
        _surfaces.Enqueue(surface);
        return ValueTask.FromResult(resolve(surface));
    }
}

/// <summary>A scope policy that allows only the listed commands and refuses the rest with "auth.missing-scope".</summary>
public sealed class AllowOnlyPolicy(IReadOnlyCollection<string> allowed) : ICommandAccessPolicy
{
    public const string Code = "auth.missing-scope";

    public static TypedError Refusal(string command) =>
        new(Code, $"The caller lacks the scope for {command}.", rule: "scope:" + command);

    public TypedError? Check(Caller caller, CommandContract command) =>
        allowed.Contains(command.Name, StringComparer.Ordinal) ? null : Refusal(command.Name);
}

/// <summary>A tenant overlay that replaces the static contracts with another set.</summary>
public sealed class ReplacingOverlay(ContractSet replacement) : ITenantContractOverlay
{
    public ValueTask<ContractSet> ApplyAsync(Caller caller, ContractSet contracts, CancellationToken cancellationToken) =>
        ValueTask.FromResult(replacement);
}

/// <summary>A host environment with a chosen name.</summary>
public sealed class FakeHostEnvironment(string environmentName) : IHostEnvironment
{
    public string EnvironmentName { get; set; } = environmentName;

    public string ApplicationName { get; set; } = "NewDay.Contracts.Tests";

    public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

    public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
}

/// <summary>A real MCP client (official C# SDK, Streamable HTTP) connected to the test server.</summary>
public sealed class McpTestClient : IAsyncDisposable
{
    // One log per host: the server's warnings and errors and its MCP SDK's information, for a failed connection (#394).
    private static readonly ConditionalWeakTable<WebApplication, ConnectionLog> s_logs = new();

    // The transport owns the TestServer HttpClient and disposes it.
    private readonly HttpClientTransport _transport;
    private readonly ILoggerFactory _clientLogs;

    private McpTestClient(HttpClientTransport transport, McpClient client, ILoggerFactory clientLogs)
    {
        _transport = transport;
        Client = client;
        _clientLogs = clientLogs;
    }

    /// <summary>The most entries of the host's and the client's log a failed connection shows: the latest ones.</summary>
    public const int FailureLogEntries = 200;

    public McpClient Client { get; }

    /// <summary>
    /// The options the test clients connect with (#394). The SDK opens a connection with server/discover (protocol
    /// revision 2026-07-28) and by default gives up on it after 5 s (<see cref="McpClientOptions.DiscoverProbeTimeout"/>),
    /// taking the server for one that needs the older initialize handshake. Our server answers server/discover, but a
    /// cold host under a loaded test run could take longer than 5 s to answer the first request. The SDK's fallback then
    /// connected on the older revision, or failed the connection: "Streamable HTTP POST response completed without a
    /// reply to request with ID: 1" when the probe was cancelled while its answer was being read (TestServer fails the
    /// cancelled read with an IOException, which the SDK takes for a dropped stream), or "The MCP-Protocol-Version header
    /// value '2026-07-28' does not match body params.protocolVersion value '2025-11-25'" when the answer was read just
    /// after the timeout (the fallback's initialize request kept the newer revision's header). Without the probe timeout
    /// the client waits for the answer, within the SDK's initialization timeout (60 s).
    /// </summary>
    public static McpClientOptions Options() => new() { DiscoverProbeTimeout = Timeout.InfiniteTimeSpan };

    /// <summary>Connects a client to the host's MCP endpoint.</summary>
    /// <param name="app">The host, started under TestServer.</param>
    /// <param name="options">The client's options; <see cref="Options"/> when null.</param>
    public static async Task<McpTestClient> ConnectAsync(WebApplication app, McpClientOptions? options = null)
    {
        var log = s_logs.GetValue(app, static host =>
        {
            var hostLog = new ConnectionLog();
            host.Services.GetRequiredService<ILoggerFactory>().AddProvider(hostLog);
            return hostLog;
        });
        var since = log.Mark;
        var clientLogs = new LoggerFactory([log]);
        var http = app.GetTestClient();
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = new Uri(http.BaseAddress!, ContractEndpoints.McpPath),
                TransportMode = HttpTransportMode.StreamableHttp,
            },
            http,
            clientLogs,
            ownsHttpClient: true);
        try
        {
            var client = await McpClient.CreateAsync(transport, options ?? Options(), clientLogs, ToyHost.Ct);
            return new McpTestClient(transport, client, clientLogs);
        }
        catch (Exception e)
        {
            await transport.DisposeAsync();
            clientLogs.Dispose();
            if (e is OperationCanceledException && ToyHost.Ct.IsCancellationRequested)
            {
                throw;
            }

            throw new InvalidOperationException(
                $"The MCP test client could not connect: {e.Message}{Environment.NewLine}"
                + $"The host's and the client's log since the connection began (at most the last {FailureLogEntries} entries):{Environment.NewLine}{log.Since(since)}",
                e);
        }
    }

    public async Task<Tool[]> ListToolsAsync() =>
        [.. (await Client.ListToolsAsync(new ListToolsRequestParams(), ToyHost.Ct)).Tools];

    /// <summary>Calls a tool with the members of <paramref name="arguments"/> as its arguments.</summary>
    public async Task<CallToolResult> CallAsync(string tool, JsonObject arguments)
    {
        var args = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (name, value) in arguments)
        {
            args[name] = JsonSerializer.SerializeToElement(value);
        }

        return await Client.CallToolAsync(tool, args, null, null, ToyHost.Ct);
    }

    /// <summary>The structured content as a JSON object (fails when there is none).</summary>
    public static JsonObject Structured(CallToolResult result) =>
        JsonRead.Obj(JsonSerializer.SerializeToNode(result.StructuredContent));

    /// <summary>The structured content read as a <see cref="CommandResult"/>.</summary>
    public static CommandResult Result(CallToolResult result) =>
        JsonSerializer.Deserialize<CommandResult>(Structured(result), ContractJson.Options)
        ?? throw new InvalidOperationException("The structured content is JSON null.");

    /// <summary>The text blocks, for failure messages.</summary>
    public static string Text(CallToolResult result) =>
        string.Join(Environment.NewLine, result.Content.OfType<TextContentBlock>().Select(b => b.Text));

    public async ValueTask DisposeAsync()
    {
        await Client.DisposeAsync();
        await _transport.DisposeAsync();
        _clientLogs.Dispose();
    }

    /// <summary>
    /// Warnings and errors, with their exceptions, and the MCP SDK's information: the client's (the SDK logs a failed
    /// connection) and the host's (what the server made of the request). One per host, so a failed connection shows only
    /// what was logged since it began (<see cref="Mark"/>, <see cref="Since"/>), and only the latest entries are kept.
    /// </summary>
    private sealed class ConnectionLog : ILoggerProvider
    {
        private readonly ConcurrentQueue<(long Number, string Text)> _entries = new();
        private long _logged;

        /// <summary>The number the next entry gets.</summary>
        public long Mark => Interlocked.Read(ref _logged);

        public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

        /// <summary>The kept entries numbered from <paramref name="mark"/> on, oldest first.</summary>
        public string Since(long mark) =>
            string.Join(Environment.NewLine, _entries.Where(e => e.Number >= mark).OrderBy(e => e.Number).Select(e => e.Text));

        public void Dispose()
        {
        }

        private void Add(string text)
        {
            _entries.Enqueue((Interlocked.Increment(ref _logged) - 1, text));
            while (_entries.Count > FailureLogEntries && _entries.TryDequeue(out _))
            {
            }
        }

        private sealed class Logger(ConnectionLog log, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) =>
                logLevel >= LogLevel.Warning
                || (logLevel >= LogLevel.Information && category.StartsWith("ModelContextProtocol", StringComparison.Ordinal));

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (!IsEnabled(logLevel))
                {
                    return;
                }

                // TestServer has no request body size limit to apply; routing warns so on every request.
                var message = formatter(state, exception);
                if (!message.Contains("IHttpMaxRequestBodySizeFeature", StringComparison.Ordinal))
                {
                    log.Add(string.Create(
                        CultureInfo.InvariantCulture,
                        $"{DateTimeOffset.UtcNow:HH:mm:ss.fff} {logLevel} {category}: {message}{(exception is null ? string.Empty : Environment.NewLine + exception)}"));
                }
            }
        }
    }
}
