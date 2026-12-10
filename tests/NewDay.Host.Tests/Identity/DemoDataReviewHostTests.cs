using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Kernel;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Review of PR #510 (#406). M1: a request must not slip a <c>demo</c> source past the gateway's 403 with JSON the
/// guard and the kernel read differently (a duplicated <c>sources</c> or <c>provenance</c> member), on the REST routes
/// and on MCP; a command body with duplicate members is refused 400; a host that does not allow demo data does not
/// offer the <c>demo</c> kind in its contract. Minor 1: the <c>newday-demo-data</c> client's token never carries a scope
/// its person could not hold, and on a Staging host the client does not exist to sign in with. Needs Docker.
/// </summary>
public sealed class DemoDataReviewHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string DemoSource = """{"kind":"demo","id":"projects-company@1/bank"}""";

    private static TenantId Tenant => new(DevTenant.TenantId);

    /// <summary>The duplicated members: each holds a demo source in one copy and none in the other, in both orders.</summary>
    public static TheoryData<string, string> Duplicates() => new()
    {
        { "sources: demo first", "\"provenance\":{\"reason\":\"x\",\"sources\":[" + DemoSource + "],\"sources\":[]}" },
        { "sources: demo last", "\"provenance\":{\"reason\":\"x\",\"sources\":[],\"sources\":[" + DemoSource + "]}" },
        { "provenance: demo first", "\"provenance\":{\"reason\":\"x\",\"sources\":[" + DemoSource + "]},\"provenance\":{\"reason\":\"x\"}" },
        { "provenance: demo last", "\"provenance\":{\"reason\":\"x\"},\"provenance\":{\"reason\":\"x\",\"sources\":[" + DemoSource + "]}" },
    };

    /// <summary>One demo source, no duplicate: the request every route must refuse 403 (the control).</summary>
    private const string SingleDemo = "\"provenance\":{\"reason\":\"x\",\"sources\":[" + DemoSource + "]}";

    [Theory]
    [MemberData(nameof(Duplicates))]
    public async Task M1_a_duplicated_member_cannot_carry_a_demo_source_past_the_gateway(string what, string provenance)
    {
        // The token may create customers, so a request that slipped through would commit: nothing may be audited.
        await using var host = await RefusingHostAsync();
        var token = (await host.SignInWebAsync(DevTenant.Accountant, "openid customer.write")).RequireAccessToken();
        var ids = new List<Guid>();

        // Control: the raw body with one demo source (no duplicate) is well-formed and refused with the code.
        var controlId = Guid.NewGuid();
        ids.Add(controlId);
        using (var single = await host.PostCommandAsync("/commands/customer.create", token, DemoId, WithMember(NewCustomer(controlId), SingleDemo)))
        {
            var text = await single.Content.ReadAsStringAsync(Ct);
            Assert.True(single.StatusCode == HttpStatusCode.Forbidden && text.Contains("\"demo.not-allowed\"", StringComparison.Ordinal), $"The control was not refused 403 demo.not-allowed: {single.StatusCode} {text}");
        }

        foreach (var path in new[] { "/commands/customer.create", "/commands/customer.create/simulate" })
        {
            var id = Guid.NewGuid();
            ids.Add(id);
            using var response = await host.PostCommandAsync(path, token, DemoId, WithMember(NewCustomer(id), provenance));
            await AssertRefusedAsync(response, $"{what} on {path}");
        }

        foreach (var path in new[] { "/plans", "/simulate" })
        {
            var id = Guid.NewGuid();
            ids.Add(id);
            var plan = new JsonObject { ["steps"] = new JsonArray(new JsonObject { ["command"] = "customer.create", ["input"] = NewCustomer(id) }) };
            using var response = await host.PostCommandAsync(path, token, DemoId, WithMember(plan, provenance));
            await AssertRefusedAsync(response, $"{what} on {path}");
        }

        Assert.Empty(await History(host).FindAuditAsync(Tenant, ids, Ct));
    }

    [Theory]
    [MemberData(nameof(Duplicates))]
    public async Task M1_a_duplicated_member_cannot_carry_a_demo_source_past_an_MCP_command_tool(string what, string provenance)
    {
        await using var host = await RefusingHostAsync();
        var token = (await host.SignInMcpAsync(DevTenant.Accountant, "openid customer.write")).RequireAccessToken();
        await using var mcp = await RawMcp.ConnectAsync(host, token);

        // Control: the same raw channel with one demo source is refused with the code, so the channel reaches the tool.
        var controlId = Guid.NewGuid();
        var control = await mcp.CallAsync("customer_create", WithMember(NewCustomer(controlId), SingleDemo));
        Assert.True(control.Contains("demo.not-allowed", StringComparison.Ordinal), "The raw MCP call did not reach the gateway's check: " + control);

        var id = Guid.NewGuid();
        var answer = await mcp.CallAsync("customer_create", WithMember(NewCustomer(id), provenance));

        Assert.True(
            answer.Contains("demo.not-allowed", StringComparison.Ordinal) || RawMcp.IsError(answer),
            $"{what}: the tool did not refuse the call: {answer}");
        Assert.Empty(await History(host).FindAuditAsync(Tenant, [controlId, id], Ct));
    }

    [Fact]
    public async Task M1_a_command_body_with_a_duplicate_member_is_refused_400_and_commits_nothing()
    {
        // On a host that allows demo data, so the refusal is the duplicate itself.
        await using var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: SalesModules());
        var token = (await host.SignInWebAsync(DevTenant.Accountant, "openid customer.write")).RequireAccessToken();
        var id = Guid.NewGuid();
        var body = WithMember(NewCustomer(id), "\"name\":\"Another Name OÜ\",\"provenance\":{\"reason\":\"A customer\"}");

        using var response = await host.PostCommandAsync("/commands/customer.create", token, DemoId, body);

        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"Expected 400 for a duplicate member; got {response.StatusCode}: {text}");
        Assert.Empty(await History(host).FindAuditAsync(Tenant, [id], Ct));

        // Control: the same raw body without the duplicate is not refused 400 (it reaches the kernel).
        var control = WithMember(NewCustomer(Guid.NewGuid()), "\"provenance\":{\"reason\":\"A customer\"}");
        using var reached = await host.PostCommandAsync("/commands/customer.create", token, DemoId, control);
        Assert.True(reached.StatusCode != HttpStatusCode.BadRequest, $"The control was refused 400: {await reached.Content.ReadAsStringAsync(Ct)}");
    }

    [Fact]
    public async Task M1_a_host_that_does_not_allow_demo_data_does_not_offer_the_demo_source_kind_in_its_contract()
    {
        await using (var allowed = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: SalesModules()))
        {
            Assert.Contains("demo", await SourceKindsAsync(allowed));
        }

        await using var refusing = await RefusingHostAsync();
        var kinds = await SourceKindsAsync(refusing);
        Assert.Contains("customer", kinds);
        Assert.DoesNotContain("demo", kinds);

        // The tenant's contracts (behind a token) do not list it either.
        var token = (await refusing.SignInWebAsync(DevTenant.Accountant, "openid customer.write")).RequireAccessToken();
        using var contracts = await refusing.GetAsync(ContractEndpoints.ContractsPath, token);
        var text = await contracts.Content.ReadAsStringAsync(Ct);
        Assert.True(contracts.StatusCode == HttpStatusCode.OK, $"GET {ContractEndpoints.ContractsPath}: {contracts.StatusCode} {text}");
        Assert.All(KindLists(JsonNode.Parse(text)), list => Assert.DoesNotContain("demo", list));
    }

    [Fact]
    public async Task Minor1_the_demo_client_s_token_never_carries_a_scope_its_person_could_not_hold()
    {
        await using var host = await IdentityTestHost.StartOnDatabaseAsync(
            await postgres.CreateDatabaseAsync(), modules: [.. global::NewDay.Server.Distribution.Modules()], settings: ["ExchangeRates:UseFixed=true"]);
        var all = "openid offline_access " + string.Join(' ', ScopeCatalog.Default.Scopes.Select(s => s.Name));

        // What accountant@dev can hold: the scopes of the commands GET /me/commands gives the person with every scope asked.
        var person = (await host.SignInWebAsync(DevTenant.Accountant, all)).RequireAccessToken();
        var commands = Assert.IsType<JsonArray>((await OkAsync(host, ReadPaths.MyCommands, person, DemoId))["commands"]).Select(c => (string)c!).ToArray();
        var names = ScopeCatalog.Default.Scopes.Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
        var holdable = commands.Select(c => names.Contains(c) ? c : ScopeCatalog.Default.ScopeFor(c)).OfType<string>().ToHashSet(StringComparer.Ordinal);
        Assert.Contains(NewDayScopes.CustomerWrite, holdable);
        Assert.DoesNotContain(NewDayScopes.IdentityAdmin, holdable);

        var request = new AuthorizeRequest(DevTenant.DemoDataClientId, IdentityTestHost.NewMcpRedirect(), all);
        var outcome = await OAuthFlow.AuthorizeAsync(new TestBrowser(host.Client), request, DevTenant.Accountant, consent: "accept");
        var tokens = await OAuthFlow.RedeemCodeAsync(host.Client, request, outcome.Code ?? throw new InvalidOperationException(outcome.ToString()));
        _ = tokens.RequireAccessToken();

        var granted = tokens.Scopes.Where(s => s is not ("openid" or "offline_access")).ToArray();
        Assert.Contains(NewDayScopes.CustomerWrite, granted);
        Assert.All(granted, s => Assert.True(holdable.Contains(s), $"The demo client's token carries {s}, which accountant@dev cannot hold (token scopes: {tokens.Scope})."));
    }

    [Fact]
    public async Task Minor1_on_a_Staging_host_the_demo_client_gets_no_code()
    {
        const string password = "Test-Only-Admin-Pw-7c2a";
        await using var host = await ConfiguredHost.StartAsync(
        [
            "--environment=Staging",
            $"--ConnectionStrings:{NewDayHost.DatabaseName}={await postgres.CreateDatabaseAsync()}",
            .. TestKeys.A.ToArgs(),
            $"--Secrets:identity-dev-password-admin={password}",
            "--Identity:DevPasswordSignIn=true",
            "--Seed:DemoData=true",
            "--ExchangeRates:UseFixed=true",
        ], ConfiguredHost.Https);

        // Control: the web client signs admin@dev in with the password on the same host.
        _ = (await PasswordFlow.SignInWebAsync(host, DevTenant.Admin, password, "openid customer.write")).RequireAccessToken();

        // The demo client's authorization request is refused outright: no sign-in page, no consent, no code.
        var request = new AuthorizeRequest(DevTenant.DemoDataClientId, IdentityTestHost.NewMcpRedirect(), "openid customer.write");
        using var response = await new TestBrowser(host.Client).GetAsync(request.Url());
        var location = response.Headers.Location?.ToString() ?? "";
        Assert.True(
            (int)response.StatusCode is >= 400 and < 500 && !location.Contains("code=", StringComparison.Ordinal),
            $"The demo client's authorization request on Staging was not refused: {response.StatusCode} to {location}");
    }

    private async Task<IdentityTestHost> RefusingHostAsync() =>
        await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: SalesModules(), services: s => s.AddSingleton(new DemoDataAllowance(false)));

    private static JsonObject NewCustomer(Guid commandId) => new()
    {
        ["commandId"] = commandId,
        ["customerId"] = Guid.NewGuid(),
        ["name"] = "Saare Kala OÜ",
        ["postingGroup"] = "DOMESTIC",
        ["vatTreatment"] = "domestic",
    };

    /// <summary>The object's JSON with <paramref name="members"/> (raw, possibly duplicating a member) added at the end.</summary>
    private static string WithMember(JsonObject body, string members)
    {
        var json = body.ToJsonString();
        return string.Concat(json.AsSpan(0, json.Length - 1), ",", members, "}");
    }

    private static async Task AssertRefusedAsync(HttpResponseMessage response, string what)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        var refused = response.StatusCode == HttpStatusCode.BadRequest
            || (response.StatusCode == HttpStatusCode.Forbidden && body.Contains("\"demo.not-allowed\"", StringComparison.Ordinal));
        Assert.True(refused, $"{what}: expected 403 demo.not-allowed or 400; got {response.StatusCode}: {body}");
    }

    private static IKernelHistory History(IdentityTestHost host) => Assert.IsAssignableFrom<IKernelHistory>(host.App.Services.GetRequiredService<IKernel>());

    /// <summary>The provenance source kinds the host's OpenAPI document offers.</summary>
    private static async Task<string[]> SourceKindsAsync(IdentityTestHost host)
    {
        using var response = await host.GetAsync(ContractEndpoints.OpenApiPath, accessToken: null);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"GET {ContractEndpoints.OpenApiPath}: {response.StatusCode}");
        var kinds = JsonNode.Parse(text)?["components"]?["schemas"]?["Provenance"]?["properties"]?["sources"]?["items"]?["properties"]?["kind"]?["enum"] as JsonArray;
        Assert.True(kinds is not null, "The OpenAPI document has no enum of provenance source kinds.");
        return [.. kinds!.Select(k => (string)k!)];
    }

    /// <summary>Every array of strings that lists source kinds (it holds both <c>customer</c> and <c>contact</c>).</summary>
    private static IEnumerable<string[]> KindLists(JsonNode? node)
    {
        switch (node)
        {
            case JsonArray array:
                var strings = array.OfType<JsonValue>().Where(v => v.TryGetValue<string>(out _)).Select(v => v.GetValue<string>()).ToArray();
                if (strings.Contains("customer") && strings.Contains("contact"))
                {
                    yield return strings;
                }

                foreach (var list in array.SelectMany(KindLists))
                {
                    yield return list;
                }

                break;
            case JsonObject obj:
                foreach (var list in obj.Select(p => p.Value).SelectMany(KindLists))
                {
                    yield return list;
                }

                break;
        }
    }

    /// <summary>
    /// MCP over raw JSON-RPC (streamable HTTP), so a tool call can carry JSON a client library would never write
    /// (duplicate members). Initializes, sends <c>notifications/initialized</c>, then calls tools.
    /// </summary>
    private sealed class RawMcp : IAsyncDisposable
    {
        private readonly HttpClient _http;
        private readonly string _token;
        private string? _session;
        private int _id = 1;

        private RawMcp(HttpClient http, string token)
        {
            _http = http;
            _token = token;
        }

        public static async Task<RawMcp> ConnectAsync(IdentityTestHost host, string token)
        {
            var mcp = new RawMcp(host.App.GetTestClient(), token);
            var init = await mcp.PostAsync("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test","version":"1.0"}}}""");
            Assert.True(init.Contains("\"result\"", StringComparison.Ordinal), "MCP initialize failed: " + init);
            _ = await mcp.PostAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
            return mcp;
        }

        /// <summary>An HTTP 400, a JSON-RPC error, or a tool result marked as an error.</summary>
        public static bool IsError(string answer) =>
            answer.StartsWith("HTTP 400 ", StringComparison.Ordinal) || answer.Contains("\"error\":", StringComparison.Ordinal) || answer.Contains("\"isError\":true", StringComparison.Ordinal);

        /// <summary>Calls <paramref name="tool"/> with <paramref name="arguments"/> as raw JSON; returns the answer as text.</summary>
        public Task<string> CallAsync(string tool, string arguments) =>
            PostAsync(string.Concat($$"""{"jsonrpc":"2.0","id":{{++_id}},"method":"tools/call","params":{"name":"{{tool}}","arguments":""", arguments, "}}"));

        public ValueTask DisposeAsync()
        {
            _http.Dispose();
            return ValueTask.CompletedTask;
        }

        private async Task<string> PostAsync(string json)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, ContractEndpoints.McpPath) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
            request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DemoId);
            if (_session is not null)
            {
                request.Headers.TryAddWithoutValidation("Mcp-Session-Id", _session);
            }

            using var response = await _http.SendAsync(request, Ct);
            if (response.Headers.TryGetValues("Mcp-Session-Id", out var values))
            {
                _session ??= values.FirstOrDefault();
            }

            var text = await response.Content.ReadAsStringAsync(Ct);
            return $"HTTP {(int)response.StatusCode} {text}";
        }
    }
}
