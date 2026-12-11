using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Localization.EE;
using static NewDay.Host.Tests.Identity.ReadSurface;
using static NewDay.Host.Tests.McpUploadKit;

namespace NewDay.Host.Tests;

/// <summary>
/// docs/specs/reservation-due-date-numbering-rules.md decision 26 (Villem, 9 Dec 2026, #549) on the real host with
/// identity and the PostgreSQL kernel (needs Docker): RDN96's <c>GET /me/commands</c> and MCP tool list for P and G, and the
/// transport of RDN97 (REST <c>POST /commands/number-series.define</c> and the MCP command tool), RDN98 (REST and MCP),
/// RDN100 (MCP <c>simulate</c>) and RDN102 (MCP <c>execute_plan</c>). P is the dev admin on the web app; G is P's MCP agent
/// with <c>setup.admin</c>; both act in the demo company with the Estonian pack. The kernel's behaviour on every path is
/// NewDay.Modules.Orders.Tests' NumberingPersonTests.
/// </summary>
public sealed class NumberingDefineHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string Define = "number-series.define";

    private const string DefineTool = "number_series_define";

    private const string NeedsPerson = "number-series.needs-person";

    private const string Scopes = "openid setup.admin";

    private static TenantId Tenant => new(DevTenant.TenantId);

    private sealed record World(IdentityTestHost Host, PostgresKernel Kernel, string P, string G) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    private async Task<World> StartAsync()
    {
        var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: [.. global::NewDay.Server.Distribution.Modules()]);
        try
        {
            var kernel = KernelOf(host);
            await GivenAsync(kernel, Demo, EstonianDemoCompany.Plan(Demo, 2026));
            var p = (await host.SignInWebAsync(DevTenant.Admin, Scopes)).RequireAccessToken();
            var g = (await host.SignInMcpAsync(DevTenant.Admin, Scopes)).RequireAccessToken();
            return new World(host, kernel, p, g);
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    private static JsonObject DefineInput(Guid commandId, string code, string prefix, long lastSequence = 0) => new()
    {
        ["commandId"] = commandId,
        ["code"] = code,
        ["prefix"] = prefix,
        ["width"] = 0,
        ["lastSequence"] = lastSequence,
    };

    private static async Task<string[]> MyCommandsAsync(IdentityTestHost host, string token) =>
        [.. Arr(Obj(await OkAsync(host, ReadPaths.MyCommands, token, DemoId))["commands"]).Select(n => Str(n)!)];

    private static async Task<HttpResponseMessage> PostAsync(IdentityTestHost host, string token, string path, JsonObject body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DemoId);
        return await host.Client.SendAsync(request, Ct);
    }

    private static async Task<bool> DefinedAsync(PostgresKernel kernel, string code) =>
        (await kernel.GetStateAsync(Tenant, NumberSeries.Definition(new CompanyId(Demo), code), Ct))?.State is not null;

    private static TypedError[] Errors(JsonObject structured) =>
        JsonSerializer.Deserialize<TypedError[]>(structured["errors"], ContractJson.Options) ?? [];

    [Fact]
    public async Task RDN96_the_person_and_the_agent_may_run_define_and_neither_may_run_index_prefixes()
    {
        // [SCENARIO] RDN96: "GET /me/commands for P and for G ... Both P's and G's commands include it.
        // number-series.index-prefixes is still offered on none of them." G's MCP tool list offers the define's tool.
        await using var w = await StartAsync();

        var person = await MyCommandsAsync(w.Host, w.P);
        var agent = await MyCommandsAsync(w.Host, w.G);
        await using var mcp = await ConnectAsync(w.Host.App, w.G, DemoId);
        var tools = await ToolNamesAsync(mcp);

        Assert.Contains(Define, person);
        Assert.Contains(Define, agent);
        Assert.DoesNotContain("number-series.index-prefixes", person);
        Assert.DoesNotContain("number-series.index-prefixes", agent);
        Assert.Contains(DefineTool, tools);
        Assert.DoesNotContain("number_series_index_prefixes", tools);
    }

    [Fact]
    public async Task RDN97_RDN98_over_rest_the_agent_defines_a_plain_base_and_is_refused_a_member()
    {
        // [SCENARIO] RDN97 (REST POST /commands/number-series.define): defined, the audit names G on behalf of P.
        // [SCENARIO] RDN98 over REST: the member is refused number-series.needs-person (field code) and nothing is defined.
        await using var w = await StartAsync();
        var plainId = Guid.NewGuid();
        var memberId = Guid.NewGuid();

        using var plain = await PostAsync(w.Host, w.G, "/commands/" + Define, Because(DefineInput(plainId, "RC", "RC-")));
        var plainText = await plain.Content.ReadAsStringAsync(Ct);
        Assert.True(plain.StatusCode == HttpStatusCode.OK, plainText);
        var committed = JsonSerializer.Deserialize<CommandResult>(plainText, ContractJson.Options)!;
        Assert.True(committed.Committed && committed.Succeeded, plainText);
        using var member = await PostAsync(w.Host, w.G, "/commands/" + Define, Because(DefineInput(memberId, "SI.2026", "SI-2026-")));
        var memberText = await member.Content.ReadAsStringAsync(Ct);

        Assert.True(await DefinedAsync(w.Kernel, "RC"));
        var audit = Assert.Single(await w.Kernel.FindAuditAsync(Tenant, [plainId], Ct));
        Assert.Equal((ActorKind.Agent, ActorKind.Person, DevTenant.AdminPersonId.ToString("D")), (audit.Actor.Kind, audit.OnBehalfOf?.Kind, audit.OnBehalfOf?.Id));
        Assert.True(member.StatusCode == HttpStatusCode.UnprocessableEntity, memberText);
        var refused = JsonSerializer.Deserialize<CommandResult>(memberText, ContractJson.Options)!;
        var error = Assert.Single(refused.Errors);
        Assert.Equal((NeedsPerson, "code", "person-required"), (error.Code, error.Field, error.Rule));
        Assert.False(await DefinedAsync(w.Kernel, "SI.2026"));
        Assert.Empty(await w.Kernel.FindAuditAsync(Tenant, [memberId], Ct));
    }

    [Fact]
    public async Task RDN97_RDN98_RDN100_RDN102_over_mcp_the_agent_defines_a_base_is_refused_a_member_simulates_with_the_warning_and_a_plan_is_refused_whole()
    {
        // [SCENARIO] RDN97 (MCP execute through the command tool); RDN98 over MCP; RDN100 over MCP simulate (the person's
        // result plus the warning); RDN102 over MCP execute_plan (refused at step 1; RC2 of step 0 is not defined either).
        await using var w = await StartAsync();
        await using var mcp = await ConnectAsync(w.Host.App, w.G, DemoId);

        var plain = await CallAsync(mcp, DefineTool, Because(DefineInput(Guid.NewGuid(), "RC", "RC-")));
        Assert.False(plain.IsError == true, Text(plain));
        Assert.True(await DefinedAsync(w.Kernel, "RC"));

        var member = await CallAsync(mcp, DefineTool, Because(DefineInput(Guid.NewGuid(), "SI.2026", "SI-2026-")));
        Assert.True(member.IsError == true, "The member define must be refused: " + Text(member));
        var memberError = Assert.Single(Errors(Structured(member)));
        Assert.Equal((NeedsPerson, "code", "person-required"), (memberError.Code, memberError.Field, memberError.Rule));
        Assert.False(await DefinedAsync(w.Kernel, "SI.2026"));

        var simulated = await CallAsync(mcp, MetaTools.Simulate, Because(new JsonObject
        {
            ["steps"] = new JsonArray(new JsonObject { ["command"] = Define, ["input"] = DefineInput(Guid.NewGuid(), "SI.2026", "SI-2026-") }),
        }));
        Assert.False(simulated.IsError == true, "The agent's simulation must succeed: " + Text(simulated));
        var preview = JsonSerializer.Deserialize<CommandResult>(JsonSerializer.SerializeToNode(simulated.StructuredContent), ContractJson.Options)!;
        Assert.True(preview.Succeeded, Text(simulated));
        var warning = Assert.Single(preview.Steps).Warnings[^1];
        Assert.Equal((NeedsPerson, "code", "person-required"), (warning.Code, warning.Field, warning.Rule));
        Assert.False(await DefinedAsync(w.Kernel, "SI.2026"));

        var plan = await CallAsync(mcp, MetaTools.ExecutePlan, Because(new JsonObject
        {
            ["steps"] = new JsonArray(
                new JsonObject { ["command"] = Define, ["input"] = DefineInput(Guid.NewGuid(), "RC2", "RC2-") },
                new JsonObject { ["command"] = Define, ["input"] = DefineInput(Guid.NewGuid(), "SI.2026", "SI-2026-") }),
        }));
        Assert.True(plan.IsError == true, "The plan must be refused: " + Text(plan));
        var planError = Assert.Single(Errors(Structured(plan)));
        Assert.Equal((NeedsPerson, "code"), (planError.Code, planError.Field));
        Assert.False(await DefinedAsync(w.Kernel, "RC2"));
        Assert.False(await DefinedAsync(w.Kernel, "SI.2026"));
    }
}
