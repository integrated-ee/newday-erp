using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Modules.Inventory;
using Npgsql;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// #481 (Villem, 4 Dec 2026, decisions log #194): the seeded Bookkeeping permission set gains <c>cost.adjust</c>, because
/// cost adjustment is accounting work that changes value only, never quantity. The warehouse roles keep <c>stock.*</c>.
/// The dev MCP agent's allow-list is Bookkeeping without <c>payment-file.*</c>, so it gains <c>cost.adjust</c> too
/// (intended: cost adjustment is routine accounting work an agent may do). An existing dev database gains the pattern on
/// the next start by the identity I49 merge. The shipped distribution runs on the real host with identity and the
/// PostgreSQL kernel. Each test has its own database. Needs Docker.
/// </summary>
public sealed class BookkeepingCostAdjustTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string F = "FILTER";
    private const string Shop = "SHOP";

    private static readonly TenantId Dev = new(DevTenant.TenantId);

    private static DateOnly Nov(int day) => new(2026, 11, day);

    /// <summary>The access refusals (as ui-permissions U63): a command refused with one of these is one the caller may not run.</summary>
    private static readonly HashSet<string> AccessCodes = new(StringComparer.Ordinal)
    {
        AccessErrorCodes.MissingScope,
        AccessErrorCodes.NotPermitted,
        AccessErrorCodes.UnknownCommand,
        AccessErrorCodes.InternalCommand,
        AccessErrorCodes.NoMembership,
    };

    private static IModule[] Shipped() => [.. global::NewDay.Server.Distribution.Modules()];

    private async Task<IdentityTestHost> StartAsync(string? database = null) =>
        await IdentityTestHost.StartOnDatabaseAsync(database ?? await postgres.CreateDatabaseAsync(), modules: Shipped());

    private static async Task<T?> StateAsync<T>(IdentityTestHost host, StreamId record)
        where T : class =>
        (await Assert.IsAssignableFrom<IStateStore>(host.App.Services.GetRequiredService<IKernel>()).GetStateAsync(Dev, record, Ct))?.State as T;

    private static async Task<List<string>> BookkeepingAsync(IdentityTestHost host) =>
        [.. (await StateAsync<PermissionSetState>(host, IdentityStreams.PermissionSet("Bookkeeping"))
            ?? throw new InvalidOperationException("The dev seed must define Bookkeeping.")).Commands];

    private static async Task<IReadOnlyList<StoredRecordVersion>> VersionsAsync(IdentityTestHost host, StreamId record) =>
        await Assert.IsAssignableFrom<IKernelHistory>(host.App.Services.GetRequiredService<IKernel>()).ReadRecordVersionsAsync(Dev, record, Ct);

    private static async Task<List<string>> AgentCommandsAsync(IdentityTestHost host)
    {
        List<string>? commands = null;
        await host.UpdateIdentityAsync(async db =>
        {
            IQueryable<AgentPrincipalRecord> agents = db.AgentPrincipals;
            commands = [.. (await agents.SingleAsync(a => a.Id == DevTenant.McpAgentId, Ct)).Commands];
        });
        return commands ?? throw new InvalidOperationException("The dev seed must register the MCP agent.");
    }

    /// <summary>Every shipped public command whose name starts with <paramref name="prefix"/>.</summary>
    private static string[] ShippedCommands(string prefix)
    {
        var catalog = ModuleCatalog.Build(Shipped());
        return [.. catalog.Commands.Values.Where(c => c.StartsWith(prefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal)];
    }

    private static async Task<string[]> MyCommandsAsync(IdentityTestHost host, string token)
    {
        var body = Obj(await OkAsync(host, ReadPaths.MyCommands, token, DemoId));
        return [.. Arr(body["commands"]).Select(n => Str(n) ?? throw new InvalidOperationException("A command name must be text."))];
    }

    /// <summary>POSTs a command over REST in the demo company (with a reason, which agents need); returns the status and the raw body.</summary>
    private static async Task<(HttpStatusCode Status, string Body)> SendAsync(IdentityTestHost host, string token, string path, JsonObject body)
    {
        body["provenance"] ??= new JsonObject { ["reason"] = Reason };
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DemoId);
        using var response = await host.Client.SendAsync(request, Ct);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    /// <summary>The access refusal code of a 403 answer, or null when access let the command through.</summary>
    private static string? AccessRefusal(HttpStatusCode status, string body)
    {
        if (status != HttpStatusCode.Forbidden)
        {
            return null;
        }

        var root = JsonNode.Parse(body);
        var codes = root?["errors"] is JsonArray errors ? errors.Select(e => (string?)e?["code"]) : [(string?)root?["code"]];
        return codes.FirstOrDefault(code => code is not null && AccessCodes.Contains(code)) ?? "403 without an access code: " + body;
    }

    private static JsonObject AdjustBody(Guid commandId) =>
        new() { ["commandId"] = commandId, ["itemNo"] = F, ["locationCode"] = Shop };

    private static JsonObject CloseNovember() =>
        new() { ["commandId"] = Guid.NewGuid(), ["start"] = "2026-11-01" };

    // ---- 1. The accountant clears the cost.pending close blocker herself --------------------------------------------

    [Fact]
    public async Task COST51_the_accountant_runs_the_cost_adjust_the_close_blocker_names_and_the_period_then_closes()
    {
        // [SCENARIO] Costing COST50/COST51 with persons on the real host: the costing worker is held off (another
        // instance holds its lease, as COST75), so FILTER/SHOP has cost pending. The close is refused with cost.pending
        // suggesting cost.adjust; the accountant (role Accountant = Bookkeeping) runs that command herself, and the
        // period then closes. period.close is setup.admin (not Bookkeeping), so the admin closes.
        var database = await postgres.CreateDatabaseAsync();
        var key = BitConverter.ToInt64(SHA256.HashData(Encoding.UTF8.GetBytes("newday.subscriber:inventory.costing")), 0);
        await using var source = NpgsqlDataSource.Create(database);
        await using var holder = await source.OpenConnectionAsync(Ct);
        await using (var take = new NpgsqlCommand("SELECT pg_advisory_lock($1)", holder) { Parameters = { new() { Value = key } } })
        {
            await take.ExecuteScalarAsync(Ct);
        }

        await using var host = await StartAsync(database);
        var kernel = KernelOf(host);
        await GivenAsync(kernel, Demo, CompanyPlan(Demo, "Demo OÜ", "12345678"));
        await GivenAsync(
            kernel,
            Demo,
            new CreateItem(Guid.NewGuid(), F, "Filter", "PCS", "GOODS", ItemTracking.None, CostingMethod.Fifo),
            new CreateLocation(Guid.NewGuid(), Shop, "Shop"),
            new PostStockReceipt(Guid.NewGuid(), Nov(2), Shop, [new StockReceiptLine(F, 10m, 2.00m)]),
            new PostStockReceipt(Guid.NewGuid(), Nov(3), Shop, [new StockReceiptLine(F, 10m, 3.00m)]),
            new PostStockIssue(Guid.NewGuid(), Nov(4), Shop, [new StockIssueLine(F, 15m)]));

        var admin = (await host.SignInWebAsync(DevTenant.Admin, "openid setup.admin cost.adjust")).RequireAccessToken();
        var accountantToken = await host.SignInWebAsync(DevTenant.Accountant, "openid cost.adjust");

        // The blocker: refused, cost.pending for FILTER/SHOP, suggesting cost.adjust.
        var (closeStatus, closeBody) = await SendAsync(host, admin, "/commands/period.close", CloseNovember());
        Assert.True(closeStatus == HttpStatusCode.UnprocessableEntity, $"The close must be refused while cost is pending; got {(int)closeStatus}: {closeBody}");
        var refused = JsonSerializer.Deserialize<CommandResult>(closeBody, ContractJson.Options)!;
        Assert.False(refused.Committed);
        var blocker = Assert.Single(refused.Errors, e => e.Code == "cost.pending");
        // Nothing is costed yet: the first pending version is the 2 Nov receipt, version 1.
        Assert.Equal((F, Shop, "1", "2026-11-02"), (blocker.Args!["item"], blocker.Args["location"], blocker.Args["version"], blocker.Args["date"]));
        Assert.Equal("cost.adjust", blocker.Suggestion?.Command);

        // The accountant's token carries the command's scope, and her role allows it (no access refusal).
        Assert.Contains(NewDayScopes.CostAdjust, accountantToken.Scopes);
        var accountant = accountantToken.RequireAccessToken();
        Assert.Contains("cost.adjust", await MyCommandsAsync(host, accountant));

        // She runs the suggested cost.adjust until the close no longer names cost.pending. A batch costs one posting
        // date (costing COST1), so the three dates take three batches: 1-1, 2-2 and 3-3 (as COST75).
        var adjustIds = new List<Guid>();
        CommandResult? closed = null;
        for (var round = 0; round < 5 && closed is null; round++)
        {
            var (status, body) = await SendAsync(host, admin, "/commands/period.close", CloseNovember());
            if (status == HttpStatusCode.OK)
            {
                closed = JsonSerializer.Deserialize<CommandResult>(body, ContractJson.Options)!;
                break;
            }

            Assert.True(status == HttpStatusCode.UnprocessableEntity, $"The close must commit or be refused; got {(int)status}: {body}");
            var pending = Assert.Single(JsonSerializer.Deserialize<CommandResult>(body, ContractJson.Options)!.Errors, e => e.Code == "cost.pending");
            Assert.Equal(("cost.adjust", F, Shop), (pending.Suggestion?.Command, pending.Args!["item"], pending.Args["location"]));

            var adjustId = Guid.NewGuid();
            var (adjustStatus, adjustBody) = await SendAsync(host, accountant, "/commands/cost.adjust", AdjustBody(adjustId));
            Assert.Null(AccessRefusal(adjustStatus, adjustBody));
            Assert.True(adjustStatus == HttpStatusCode.OK, $"The accountant's cost.adjust must commit; got {(int)adjustStatus}: {adjustBody}");
            Assert.True(JsonSerializer.Deserialize<CommandResult>(adjustBody, ContractJson.Options)!.Committed, adjustBody);
            adjustIds.Add(adjustId);
        }

        // The blocker is gone: the close commits.
        Assert.True(closed?.Committed == true, "The close must commit once the accountant has adjusted the pending cost.");

        // It was all the accountant's work (the worker is held off): three batches, each audited with her as the actor,
        // costed through version 3, and CA-1 on 4 Nov with 1500 +2.50 (as COST10/COST75).
        Assert.Equal(3, adjustIds.Count);
        var cost = (await kernel.GetStateAsync(Dev, InventoryStreams.Cost(new CompanyId(Demo), F, Shop), Ct))?.State as CostState;
        Assert.Equal(3L, cost?.Position);
        var applied = (await kernel.ReadLogAsync(Ct)).Where(e => e.Event is CostApplied).ToArray();
        Assert.Equal(new[] { (1L, 1L), (2L, 2L), (3L, 3L) }, applied.Select(e => (((CostApplied)e.Event).FromVersion, ((CostApplied)e.Event).ToVersion)));
        Assert.Equal(adjustIds.Order(), applied.Select(e => e.CommandId).Order());
        var audit = await kernel.FindAuditAsync(Dev, [.. adjustIds], Ct);
        Assert.Equal(3, audit.Count);
        Assert.All(audit, a => Assert.Equal(("cost.adjust", new Actor(DevTenant.AccountantPersonId.ToString("D"), ActorKind.Person)), (a.CommandName, a.Actor)));
        var ca = Assert.Single(await kernel.ReadJournalAsync(Ct), e => e.Entry.DocumentNo?.StartsWith("CA-", StringComparison.Ordinal) == true);
        Assert.Equal(("CA-1", Nov(4)), (ca.Entry.DocumentNo, ca.Entry.PostingDate));
        Assert.Equal(2.50m, ca.Entry.Lines.Single(l => l.Account == "1500").Amount.Amount);

        await using (var release = new NpgsqlCommand("SELECT pg_advisory_unlock($1)", holder) { Parameters = { new() { Value = key } } })
        {
            await release.ExecuteScalarAsync(Ct);
        }
    }

    // ---- 2. Bookkeeping gains cost.adjust, exactly, and still no stock.* ----------------------------------------------

    [Fact]
    public async Task The_seeded_bookkeeping_set_has_cost_adjust_once_as_an_exact_name_at_the_end_and_no_stock_or_inventory_pattern()
    {
        await using var host = await StartAsync();
        var bookkeeping = await BookkeepingAsync(host);

        Assert.Single(bookkeeping, p => p == "cost.adjust");
        // Last: an upgraded database (I49 appends the seeded patterns it lacks) ends up in the same order as a new one.
        Assert.Equal("cost.adjust", bookkeeping[^1]);
        // An exact name like its neighbours (IC10's reason): a future cost.* command must not reach the accountant unasked.
        Assert.DoesNotContain(bookkeeping, p => p is "cost.*" or "*");

        // The warehouse keeps stock documents and inventory setup: no pattern reaches a stock.* or inventory.setup command.
        var stock = ShippedCommands("stock.");
        Assert.Contains("stock.post-receipt", stock); // guards the check below against an empty list
        Assert.DoesNotContain(bookkeeping, p => CommandPattern.Overlaps(p, "stock.*"));
        Assert.DoesNotContain(stock, c => bookkeeping.Any(p => CommandPattern.Matches(p, c)));
        Assert.DoesNotContain(ScopeCatalog.Default.CommandsOf(NewDayScopes.InventorySetup), c => bookkeeping.Any(p => CommandPattern.Overlaps(p, c)));

        // And cost.adjust is the one cost-adjustment scope, owned by nothing else.
        Assert.Equal(NewDayScopes.CostAdjust, ScopeCatalog.Default.ScopeFor("cost.adjust"));
    }

    [Fact]
    public async Task The_accountant_gets_the_cost_adjust_scope_but_not_stock_post_or_inventory_setup()
    {
        await using var host = await StartAsync();

        var token = await host.SignInWebAsync(DevTenant.Accountant, $"openid {NewDayScopes.CostAdjust} {NewDayScopes.StockPost} {NewDayScopes.InventorySetup} {NewDayScopes.SalesPost}");

        Assert.Contains(NewDayScopes.SalesPost, token.Scopes); // control: the sign-in works and grants her scopes
        Assert.Contains(NewDayScopes.CostAdjust, token.Scopes);
        Assert.DoesNotContain(NewDayScopes.StockPost, token.Scopes);
        Assert.DoesNotContain(NewDayScopes.InventorySetup, token.Scopes);

        var commands = await MyCommandsAsync(host, token.RequireAccessToken());
        Assert.Contains("cost.adjust", commands);
        Assert.DoesNotContain(commands, c => c.StartsWith("stock.", StringComparison.Ordinal));

        // The server refuses her a stock document on access (she has no stock.post), whatever the role says.
        var (status, body) = await SendAsync(host, token.RequireAccessToken(), "/commands/stock.post-receipt/simulate", new JsonObject());
        Assert.Equal(AccessErrorCodes.MissingScope, AccessRefusal(status, body));
    }

    // ---- 3. The dev MCP agent: allow-list = Bookkeeping without payment-file.*, so it has cost.adjust -------------

    [Fact]
    public async Task The_dev_agents_allow_list_is_bookkeeping_without_payment_files_and_includes_cost_adjust()
    {
        await using var host = await StartAsync();
        var bookkeeping = await BookkeepingAsync(host);
        var agent = await AgentCommandsAsync(host);

        // Intended (orchestrator, #481): cost adjustment is routine accounting work the agent may do.
        Assert.Contains("cost.adjust", agent);
        Assert.Equal([.. bookkeeping.Where(p => p != "payment-file.*")], agent);
        Assert.DoesNotContain("payment-file.*", agent);
        Assert.DoesNotContain(agent, p => CommandPattern.Overlaps(p, "stock.*"));
    }

    [Fact]
    public async Task The_dev_agent_acting_for_the_accountant_gets_cost_adjust_and_is_not_refused_on_access()
    {
        await using var host = await StartAsync();

        var token = await host.SignInMcpAsync(DevTenant.Accountant, $"openid {NewDayScopes.CostAdjust} {NewDayScopes.StockPost} {NewDayScopes.SalesPost}");

        // Requested ∩ the agent's own list ∩ its owner's role.
        Assert.Contains(NewDayScopes.SalesPost, token.Scopes); // control
        Assert.Contains(NewDayScopes.CostAdjust, token.Scopes);
        Assert.DoesNotContain(NewDayScopes.StockPost, token.Scopes);
        Assert.Contains("cost.adjust", await MyCommandsAsync(host, token.RequireAccessToken()));

        var (status, body) = await SendAsync(host, token.RequireAccessToken(), "/commands/cost.adjust/simulate", AdjustBody(Guid.NewGuid()));
        Assert.Null(AccessRefusal(status, body));
    }

    // ---- 4. An existing dev database gains cost.adjust on the next start (identity I49) -----------------------------

    [Fact]
    public async Task I49_a_dev_database_seeded_before_481_gains_cost_adjust_on_restart_and_keeps_its_patterns()
    {
        // [SCENARIO] A database whose Bookkeeping set is the seed before #481 (no cost.adjust), with a pattern an admin
        // added. The next start saves one new version by the seed: the existing patterns in their order, then cost.adjust.
        // A second restart saves nothing.
        var database = await postgres.CreateDatabaseAsync();
        var record = IdentityStreams.PermissionSet("Bookkeeping");
        List<string> before481;
        int versionsBefore;
        await using (var first = await StartAsync(database))
        {
            before481 = [.. (await BookkeepingAsync(first)).Where(p => p != "cost.adjust"), "tax.*"];
            var context = new CommandContext(Dev, new CompanyId(Guid.Empty), new Actor("test-admin", ActorKind.System));
            var changed = await first.App.Services.GetRequiredService<IKernel>().ExecuteAsync(context, new DefinePermissionSet(Guid.NewGuid(), "Bookkeeping", before481), Ct);
            Assert.True(changed.Committed && changed.Succeeded, $"Test setup must redefine Bookkeeping; got {KernelJson.Canonical(changed.Errors)}");
            versionsBefore = (await VersionsAsync(first, record)).Count;
        }

        await using (var second = await StartAsync(database))
        {
            Assert.Equal([.. before481, "cost.adjust"], await BookkeepingAsync(second));
            var versions = await VersionsAsync(second, record);
            Assert.Equal(versionsBefore + 1, versions.Count);
            var audit = Assert.Single(await Assert.IsAssignableFrom<IKernelHistory>(second.App.Services.GetRequiredService<IKernel>()).FindAuditAsync(Dev, [versions[^1].CommandId], Ct));
            Assert.Equal((new Actor("seed", ActorKind.System), "identity.define-permission-set"), (audit.Actor, audit.CommandName));

            // The accountant's token now reaches it.
            var accountant = await second.SignInWebAsync(DevTenant.Accountant, $"openid {NewDayScopes.CostAdjust}");
            Assert.Contains(NewDayScopes.CostAdjust, accountant.Scopes);
        }

        await using var third = await StartAsync(database);
        Assert.Equal(versionsBefore + 1, (await VersionsAsync(third, record)).Count);
    }
}
