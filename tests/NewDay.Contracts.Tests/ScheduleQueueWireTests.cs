using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Contracts.Tests.JsonRead;
using static NewDay.Contracts.Tests.ScheduleQueueWorld;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec currencies §8.4 X81, X85, X86 and §8.3 X79 (#740, #741) on the real host under TestServer with the in-memory
/// kernel and every shipped module (no Docker). Readers as in agent-redaction: P (a person, REST), G (an agent acting
/// for P, MCP), P-MCP (P's own token on MCP). <c>GET /queue</c> and MCP <c>get_queue</c> give the same schedule items
/// (mcp-parity MP16); the record, the run list and the run stream's history give agents the stored errors only, never a
/// stored message (decision 3).
/// </summary>
public sealed class ScheduleQueueWireTests
{
    private static CancellationToken Ct => ToyHost.Ct;

    private const string FeedTitle = "Schedule ECB exchange rates did not run: The exchange rate source could not be read. Try again later.";
    private const string BillTitle = "Schedule Bill CT-M did not run: The customer is blocked.";
    private const string OldText = "customer.blocked (customerId): Customer Mari Maasikas is blocked: no new invoices.";

    private static readonly IReadOnlyList<IModule> Modules = global::NewDay.Server.Distribution.Modules();

    /// <summary>
    /// True when the host registers <see cref="ScheduleQueueSource"/> without a database too (decision 8 places it next to
    /// the schedule worker, which runs only with one); then the tests use the host's, else they add one, so either way
    /// exactly one source serves.
    /// </summary>
    private static async Task<bool> HostRegistersTheSourceAsync(InMemoryKernel kernel)
    {
        var probe = NewDayHost.CreateBuilder(["--environment=Testing"], [.. Modules]);
        probe.WebHost.UseTestServer();
        probe.Services.AddSingleton<IKernel>(kernel);
        await using var app = probe.Build();
        return app.Services.GetServices<IQueueSource>().OfType<ScheduleQueueSource>().Any();
    }

    private static async Task<(WebApplication App, HttpClient Client)> StartAsync(ScheduleQueueWorld world)
    {
        var registered = await HostRegistersTheSourceAsync(world.Kernel);
        var builder = NewDayHost.CreateBuilder(["--environment=Testing"], [.. Modules]);
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IKernel>(world.Kernel);
        builder.Services.AddSingleton<ICallerContext, ReaderCallerContext>();
        if (!registered)
        {
            builder.Services.AddSingleton<IQueueSource>(world.Source);
        }

        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        return (app, app.GetTestClient());
    }

    private sealed record Rest(HttpStatusCode Status, JsonNode? Body, string? Redacted, string Text);

    private static async Task<Rest> GetAsync(HttpClient client, string path, string reader)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.TryAddWithoutValidation(ReaderCallerContext.Header, reader);
        using var response = await client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{reader} GET {path}: {(int)response.StatusCode} {text}");
        var redacted = response.Headers.TryGetValues("X-Redacted-Fields", out var values) ? string.Join(",", values) : null;
        return new Rest(response.StatusCode, JsonNode.Parse(text), redacted, text);
    }

    private static async Task<McpClient> McpAsync(WebApplication app, string reader)
    {
        var http = app.GetTestClient();
        http.DefaultRequestHeaders.Add(ReaderCallerContext.Header, reader);
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions { Endpoint = new Uri(http.BaseAddress!, ContractEndpoints.McpPath), TransportMode = HttpTransportMode.StreamableHttp },
            http,
            NullLoggerFactory.Instance,
            ownsHttpClient: true);
        return await McpClient.CreateAsync(transport, McpTestClient.Options(), null, Ct);
    }

    private static async Task<JsonObject> CallAsync(McpClient mcp, string tool, JsonObject arguments)
    {
        var args = arguments.ToDictionary(kv => kv.Key, kv => (object?)JsonSerializer.SerializeToElement(kv.Value), StringComparer.Ordinal);
        var result = await mcp.CallToolAsync(tool, args, null, null, Ct);
        var text = string.Concat(result.Content.OfType<TextContentBlock>().Select(b => b.Text));
        Assert.False(result.IsError == true, $"{tool} must answer; got {text}");
        return Obj(JsonSerializer.SerializeToNode(result.StructuredContent));
    }

    private static JsonObject[] ScheduleItems(JsonNode? items) =>
        [.. Arr(items).Select(Obj).Where(i => Str(i["id"]).StartsWith("schedule:", StringComparison.Ordinal))];

    private static void AssertItem(JsonObject item, string id, string title, string command, DateTimeOffset createdAt)
    {
        Assert.Equal((id, title, command, "waiting"), (Str(item["id"]), Str(item["title"]), Str(item["command"]), Str(item["status"])));
        Assert.Equal(("system", "Scheduler"), (Str(Obj(item["actor"])["kind"]), Str(Obj(item["actor"])["name"])));
        Assert.Equal(createdAt, DateTimeOffset.Parse(Str(item["createdAt"]), System.Globalization.CultureInfo.InvariantCulture));
    }

    // ==== X81 ===================================================================================================================

    [Fact]
    public async Task X81_GET_queue_and_MCP_get_queue_for_P_and_for_the_agent_give_the_same_one_item()
    {
        var world = Build();
        var (app, client) = await StartAsync(world);
        await using var _ = app;
        using var __ = client;
        Assert.Empty(ScheduleItems((await GetAsync(client, "/queue", "P")).Body));

        world.Input.Refuse(Ecb, FeedUnavailable);
        world.TickAt(Nov(10, 16, 0, 30));

        var rest = await GetAsync(client, "/queue", "P");
        var item = Assert.Single(ScheduleItems(rest.Body));
        AssertItem(item, "schedule:ecb-rates", FeedTitle, "schedule.update", Nov(10, 16));

        await using var pMcp = await McpAsync(app, "PMCP");
        await using var gMcp = await McpAsync(app, "G");
        var asP = await CallAsync(pMcp, "get_queue", []);
        var asG = await CallAsync(gMcp, "get_queue", []);
        Assert.True(JsonNode.DeepEquals(rest.Body, asP["items"]), $"P's MCP answer must equal REST's.\nREST {rest.Text}\nMCP  {asP.ToJsonString()}");
        Assert.True(JsonNode.DeepEquals(rest.Body, asG["items"]), $"The agent's MCP answer must equal P's REST answer.\nREST {rest.Text}\nMCP  {asG.ToJsonString()}");
    }

    // ==== X85 ===================================================================================================================

    [Fact]
    public async Task X85_the_queue_lists_the_schedule_items_newest_first_and_not_another_companys()
    {
        var world = Build();
        world.Given(As(P, B), EcbSchedule());
        world.Input.Refuse(Ecb, FeedUnavailable).Refuse(Bill, CustomerBlocked);
        world.TickAt(Nov(10, 16, 0, 30));
        world.TickAt(Nov(11, 4, 0, 30));
        var (app, client) = await StartAsync(world);
        await using var _ = app;
        using var __ = client;

        var items = ScheduleItems((await GetAsync(client, "/queue", "P")).Body);

        Assert.Equal(2, items.Length);
        AssertItem(items[0], "schedule:bill-ct-m", BillTitle, "customer.update", Nov(11, 4));
        AssertItem(items[1], "schedule:ecb-rates", FeedTitle, "schedule.update", Nov(10, 16));
    }

    // ==== X86 ===================================================================================================================

    [Fact]
    public async Task X86_an_old_records_item_is_titled_from_the_catalogue_for_P_and_for_the_agent()
    {
        var world = Build();
        world.Kernel.Seed(Schedules.Runs(A, Bill), OldBillRefusal());
        var (app, client) = await StartAsync(world);
        await using var _ = app;
        using var __ = client;

        var rest = await GetAsync(client, "/queue", "P");
        await using var gMcp = await McpAsync(app, "G");
        var asG = await CallAsync(gMcp, "get_queue", []);

        AssertItem(Assert.Single(ScheduleItems(rest.Body)), "schedule:bill-ct-m", BillTitle, "customer.update", Nov(11, 4));
        Assert.True(JsonNode.DeepEquals(rest.Body, asG["items"]), $"The agent's answer must equal P's.\nREST {rest.Text}\nMCP  {asG.ToJsonString()}");
        Assert.DoesNotContain(MariMaasikas, rest.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(MariMaasikas, asG.ToJsonString(), StringComparison.Ordinal);
    }

    // ==== X79 ===================================================================================================================

    /// <summary>X75's new refusal of <c>ecb-rates</c> and X78's old record of <c>bill-ct-m</c> (folded as after a rebuild).</summary>
    private static ScheduleQueueWorld X79World()
    {
        var world = Build();
        world.Kernel.Seed(Schedules.Runs(A, Bill), OldBillRefusal());
        world.Input.Refuse(Ecb, FeedUnavailable);
        world.TickAt(Nov(11, 16, 0, 30));
        return world;
    }

    private static readonly JsonObject OldStored = new()
    {
        ["code"] = "customer.blocked",
        ["field"] = "customerId",
        ["rule"] = "customer-not-blocked",
        ["args"] = null,
        ["suggestedCommand"] = "customer.update",
    };

    private static readonly JsonObject NewStored = new()
    {
        ["code"] = "currency.source-unavailable",
        ["field"] = "steps[0].arguments.source",
        ["rule"] = "source-available",
        ["args"] = null,
        ["suggestedCommand"] = null,
    };

    /// <summary>A stored error as JSON, compared without the members a writer may leave out while null.</summary>
    private static JsonObject Comparable(JsonNode? stored)
    {
        var copy = Obj(stored).DeepClone().AsObject();
        foreach (var key in copy.Where(p => p.Value is null).Select(p => p.Key).ToArray())
        {
            copy.Remove(key);
        }

        return copy;
    }

    private static void AssertStored(JsonObject expected, JsonNode? actualList)
    {
        var actual = Assert.Single(Arr(actualList));
        Assert.True(JsonNode.DeepEquals(Comparable(expected), Comparable(actual)), $"Stored error: expected {expected.ToJsonString()}, got {actual?.ToJsonString()}");
    }

    [Fact]
    public async Task X79_P_reads_the_old_records_text_and_both_schedules_stored_errors_on_REST()
    {
        var (app, client) = await StartAsync(X79World());
        await using var _ = app;
        using var __ = client;

        var bill = Obj(Obj((await GetAsync(client, "/records/schedule/bill-ct-m", "P")).Body)["values"]);
        var ecb = Obj(Obj((await GetAsync(client, "/records/schedule/ecb-rates", "P")).Body)["values"]);

        Assert.Equal(OldText, Str(bill["lastErrors"]));
        AssertStored(OldStored, bill["lastStoredErrors"]);
        Assert.Equal("currency.source-unavailable (steps[0].arguments.source)", Str(ecb["lastErrors"]));
        AssertStored(NewStored, ecb["lastStoredErrors"]);
    }

    [Fact]
    public async Task X79_the_agent_gets_the_schedule_records_with_the_text_members_null_and_redacted_and_the_stored_errors()
    {
        var (app, client) = await StartAsync(X79World());
        await using var _ = app;
        using var __ = client;
        await using var mcp = await McpAsync(app, "G");

        foreach (var (code, expected) in new[] { (Bill, OldStored), (Ecb, NewStored) })
        {
            var rest = Obj((await GetAsync(client, $"/records/schedule/{code}", "G")).Body);
            var tool = await CallAsync(mcp, "get_record", new JsonObject { ["entity"] = "schedule", ["id"] = code });
            foreach (var (answer, via) in new[] { (rest, "REST"), (tool, "MCP") })
            {
                var values = Obj(answer["values"]);
                Assert.True(values.ContainsKey("lastErrors") && values["lastErrors"] is null, $"{via} {code}: lastErrors is kept and null for the agent.");
                Assert.Contains("lastErrors", Strings(answer["redacted"]));
                AssertStored(expected, values["lastStoredErrors"]);
                Assert.DoesNotContain(MariMaasikas, answer.ToJsonString(), StringComparison.Ordinal);
                Assert.DoesNotContain("Unblock the customer", answer.ToJsonString(), StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public async Task X79_the_agent_gets_the_run_list_with_errors_null_and_redacted_and_the_stored_errors()
    {
        var (app, client) = await StartAsync(X79World());
        await using var _ = app;
        using var __ = client;
        await using var mcp = await McpAsync(app, "G");

        var rest = await GetAsync(client, "/queries/schedule.run-list", "G");
        var tool = await CallAsync(mcp, "query", new JsonObject { ["name"] = "schedule.run-list" });

        Assert.Contains("errors", rest.Redacted?.Split(',', StringSplitOptions.TrimEntries) ?? []);
        Assert.Contains("errors", Strings(tool["redacted"]));
        foreach (var rows in new[] { Arr(rest.Body), Arr(tool["items"]) })
        {
            var refused = rows.Select(Obj).Where(r => Str(r["outcome"]) == "refused").ToArray();
            Assert.Equal(2, refused.Length);
            Assert.All(refused, r => Assert.True(r.ContainsKey("errors") && r["errors"] is null, "errors is kept and null for the agent."));
            AssertStored(OldStored, refused.Single(r => Str(r["schedule"]) == Bill)["storedErrors"]);
            AssertStored(NewStored, refused.Single(r => Str(r["schedule"]) == Ecb)["storedErrors"]);
        }

        Assert.DoesNotContain(MariMaasikas, rest.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(MariMaasikas, tool.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task X79_the_agent_reads_the_run_streams_history_and_the_activity_log_without_the_old_message_or_reason()
    {
        var (app, client) = await StartAsync(X79World());
        await using var _ = app;
        using var __ = client;
        await using var mcp = await McpAsync(app, "G");
        var key = Schedules.Runs(A, Bill).Key;

        var p = await GetAsync(client, $"/history/{Schedules.RunCategory}/{Uri.EscapeDataString(key)}", "P");
        var g = await GetAsync(client, $"/history/{Schedules.RunCategory}/{Uri.EscapeDataString(key)}", "G");
        var history = await CallAsync(mcp, "get_history", new JsonObject { ["category"] = Schedules.RunCategory, ["key"] = key });
        var activity = await CallAsync(mcp, "query", new JsonObject { ["name"] = "activity.list", ["limit"] = 500 });

        Assert.Contains(MariMaasikas, p.Text, StringComparison.Ordinal);
        foreach (var (text, what) in new[] { (g.Text, "REST history"), (history.ToJsonString(), "MCP get_history"), (activity.ToJsonString(), "MCP activity.list") })
        {
            Assert.DoesNotContain(MariMaasikas, text, StringComparison.Ordinal);
            Assert.DoesNotContain("Unblock the customer", text, StringComparison.Ordinal);
        }

        // Codes, fields and rules are given.
        Assert.Contains("customer.blocked", g.Text, StringComparison.Ordinal);
        Assert.Contains("customer-not-blocked", g.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task X92_reading_the_queue_over_REST_and_MCP_writes_nothing()
    {
        var world = X79World();
        var (app, client) = await StartAsync(world);
        await using var _ = app;
        using var __ = client;
        var before = Written(world);

        await GetAsync(client, "/queue", "P");
        await using var mcp = await McpAsync(app, "G");
        await CallAsync(mcp, "get_queue", []);

        Assert.Equal(before, Written(world));
    }

    private static string Written(ScheduleQueueWorld world) =>
        string.Join(";", world.Kernel.Streams().OrderBy(s => s.Key.ToString(), StringComparer.Ordinal).Select(s => $"{s.Key}@{s.Value.Version}"))
        + "|" + world.Kernel.Log.Count + "|" + world.Kernel.Audit.Count;
}
