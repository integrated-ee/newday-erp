using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Kernel;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// <b>Decision 23 (approved by Villem on 7 Dec 2026)</b>, DD91 (docs/specs/demo-data.md 1.4, 1.5, 9.9, decision 23; #583): the dev
/// identity seed gives the demo agent client <c>newday-demo-data</c> the seven order commands, and an agent seeded with
/// D1's ceiling is brought up to date in place. Item, location, stock-document and production commands stay off the
/// ceiling and are refused <c>auth.missing-scope</c> over the gateway (erratum E16). Every test of the seed change is here,
/// so this class can be dropped or adjusted in one place if Villem decides otherwise. Needs Docker.
/// </summary>
public sealed class Decision23DemoAgentSeedTests(Postgres postgres) : IClassFixture<Postgres>
{
    /// <summary>The seven order commands of decision 23.</summary>
    private static readonly string[] OrderCommands =
    [
        "purchase.create-order", "purchase.issue-order", "purchase.post-receipt", "sales.create-order", "sales.release-order",
        "sales.post-shipment", "sales.post-invoice",
    ];

    /// <summary>
    /// D1's ceiling, the demo agent's seeded list on main 23ea3a50 (1.4's agent row with <c>crm.*</c>), written out here so
    /// the test does not depend on the list the seed keeps in <c>EarlierDemoDataAgentSeeds</c>.
    /// </summary>
    private static readonly string[] D1Ceiling =
    [
        "customer.create", "vendor.create", "vendor.request-bank-account-change", "contact.create", "contact.link-party", "crm.*",
        "sales.create-quote", "sales.issue-quote", "sales.accept-quote", "sales.decline-quote", "sales.expire-quote",
        "project.create", "project.update", "project.complete-milestone", "project.invoice-time-and-expenses",
        "project.invoice-billing-plan", "project.post-wip", "project-entry.record-time", "project-entry.record-expense",
        "contract.create", "contract.run-billing", "purchase.post-invoice", "bank-statement.import",
        "payment.record-received", "payment.record-made", "bank-entry.post-to-account", "settlement.write-off",
        "revaluation.post",
    ];

    /// <summary>Commands decision 23 keeps off the ceiling (DD91 names these three).</summary>
    private static readonly string[] OffCeiling = ["stock.post-transfer", "item.create", "production.release-order"];

    [Fact]
    public async Task DD91_in_Testing_the_seeded_ceiling_is_D1_s_list_and_the_seven_order_commands()
    {
        // [SCENARIO] DD91, Testing host.
        await using var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync());
        var commands = await CeilingAsync(host.App.Services);
        Assert.Equal(D1Ceiling.Concat(OrderCommands).Order(StringComparer.Ordinal), commands.Order(StringComparer.Ordinal));
        Assert.All(OffCeiling, c => Assert.DoesNotContain(c, commands));
        Assert.DoesNotContain("journal.post", commands);
        Assert.DoesNotContain("vat.file-return", commands);
    }

    [Fact]
    public async Task DD91_in_Development_the_seeded_ceiling_has_the_seven_order_commands()
    {
        // [SCENARIO] DD91, Development host.
        await using var host = await EntraHost.StartAsync(postgres, null, environment: "Development");
        var commands = await CeilingAsync(host.App.Services);
        Assert.All(OrderCommands, c => Assert.Contains(c, commands));
        Assert.All(OffCeiling, c => Assert.DoesNotContain(c, commands));
    }

    [Fact]
    public async Task DD91_a_database_seeded_before_D2_is_updated_in_place_and_a_second_start_adds_nothing()
    {
        // [SCENARIO] DD91: a database whose demo agent holds D1's ceiling (seeded before D2). The seed's next run widens it to
        // the new list (IsEarlierDemoDataSeed); the principal keeps its id, owner and client.
        var database = await postgres.CreateDatabaseAsync();
        await using (var before = await IdentityTestHost.StartOnDatabaseAsync(database))
        {
            await SetCeilingAsync(before.App.Services, D1Ceiling);
        }

        await using (var after = await IdentityTestHost.StartOnDatabaseAsync(database))
        {
            var commands = await CeilingAsync(after.App.Services);
            Assert.Equal(D1Ceiling.Concat(OrderCommands).Order(StringComparer.Ordinal), commands.Order(StringComparer.Ordinal));
            var agent = await AgentAsync(after.App.Services);
            Assert.Equal((DevTenant.DemoDataClientId, DevTenant.AccountantPersonId, true), (agent.ClientId, agent.OwnerPersonId, agent.Active));
        }

        await using var again = await IdentityTestHost.StartOnDatabaseAsync(database);
        Assert.Equal(D1Ceiling.Concat(OrderCommands).Order(StringComparer.Ordinal), (await CeilingAsync(again.App.Services)).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task DD91_a_ceiling_an_admin_changed_is_kept()
    {
        // 1.5 and the seed's rule (internal-commands IC21): only an earlier seed is updated; a list an admin chose is not.
        var database = await postgres.CreateDatabaseAsync();
        string[] chosen = [.. D1Ceiling.Where(c => c != "revaluation.post")];
        await using (var before = await IdentityTestHost.StartOnDatabaseAsync(database))
        {
            await SetCeilingAsync(before.App.Services, chosen);
        }

        await using var after = await IdentityTestHost.StartOnDatabaseAsync(database);
        Assert.Equal(chosen.Order(StringComparer.Ordinal), (await CeilingAsync(after.App.Services)).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task DD91_over_the_gateway_stock_item_and_production_commands_are_refused_missing_scope_and_order_commands_pass_access()
    {
        // [SCENARIO] DD91: the client's scopes follow its owner's reach (E16); the accountant holds no stock, item or
        // production scope, so the token never holds one and the scope check refuses first.
        await using var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: [.. global::NewDay.Server.Distribution.Modules()]);
        var scopes = string.Join(' ', OffCeiling.Concat(OrderCommands).Select(c => ScopeCatalog.Default.ScopeFor(c) ?? throw new InvalidOperationException("No scope for " + c)).Distinct());
        var request = new AuthorizeRequest(DevTenant.DemoDataClientId, IdentityTestHost.NewMcpRedirect(), "openid " + scopes);
        var outcome = await OAuthFlow.AuthorizeAsync(new TestBrowser(host.Client), request, DevTenant.Accountant, consent: "accept");
        var token = (await OAuthFlow.RedeemCodeAsync(host.Client, request, outcome.Code ?? throw new InvalidOperationException(outcome.ToString()))).RequireAccessToken();

        foreach (var command in OffCeiling)
        {
            using var response = await host.PostCommandAsync("/commands/" + command, token, DemoId, Body());
            var body = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{command}: expected 403, got {response.StatusCode}: {body}");
            var code = (JsonNode.Parse(body)?["errors"] as JsonArray)?[0]?["code"]?.GetValue<string>();
            Assert.True(code == AccessErrorCodes.MissingScope, $"{command}: expected {AccessErrorCodes.MissingScope}, got {code}");
        }

        foreach (var command in OrderCommands)
        {
            using var response = await host.PostCommandAsync("/commands/" + command, token, DemoId, Body());
            var body = await response.Content.ReadAsStringAsync(Ct);
            Assert.DoesNotContain(AccessErrorCodes.NotPermitted, body, StringComparison.Ordinal);
            Assert.DoesNotContain(AccessErrorCodes.MissingScope, body, StringComparison.Ordinal);
        }
    }

    private static string Body() => new JsonObject { ["commandId"] = Guid.NewGuid(), ["provenance"] = new JsonObject { ["reason"] = "Ceiling test" } }.ToJsonString();

    private static async Task<AgentPrincipalRecord> AgentAsync(IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        return await db.AgentPrincipals.AsNoTracking().SingleAsync(a => a.Id == DevTenant.DemoDataAgentId, Ct);
    }

    private static async Task<IReadOnlyList<string>> CeilingAsync(IServiceProvider services) => (await AgentAsync(services)).Commands;

    private static async Task SetCeilingAsync(IServiceProvider services, IReadOnlyList<string> commands)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var agent = await db.AgentPrincipals.SingleAsync(a => a.Id == DevTenant.DemoDataAgentId, Ct);
        agent.Commands = [.. commands];
        await db.SaveChangesAsync(Ct);
    }
}
