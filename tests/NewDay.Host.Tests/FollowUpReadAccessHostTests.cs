using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Modules.SalesAssistant;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests;

/// <summary>
/// Who sees which follow-ups on the real host (docs/specs/sales-assistant.md decision 4, SA76-SA78; review of #743, M4),
/// with every shipped module, identity and the PostgreSQL kernel (needs Docker). Two open follow-ups: the accountant's
/// (customer A) and the admin's (customer B). The accountant with a token without <c>crm.manage</c> is the salesperson
/// (SA73's Mart: asking for another salesperson's rows still gives only their own), with it the sales manager (SA74's
/// Juhan), and the dev MCP agent acting for the accountant is SA78's agent. The same filtering holds for
/// <c>POST /follow-ups/preview</c>, which needs <c>crm.write</c>.
/// </summary>
public sealed class FollowUpReadAccessHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private static readonly Guid CustomerA = new("00000000-0000-4000-8000-0000000058a1");
    private static readonly Guid CustomerB = new("00000000-0000-4000-8000-0000000058b2");
    private static readonly string Accountant = DevTenant.AccountantPersonId.ToString("D");
    private static readonly string Admin = DevTenant.AdminPersonId.ToString("D");

    private const string Salesperson = "openid " + NewDayScopes.CrmWrite;
    private const string SalesManager = "openid " + NewDayScopes.CrmWrite + " " + NewDayScopes.CrmManage;

    private async Task<IdentityTestHost> StartAsync()
    {
        var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: [.. global::NewDay.Server.Distribution.Modules()]);
        try
        {
            var kernel = KernelOf(host);
            await GivenAsync(kernel, Demo, CompanyPlan(Demo, "Demo OÜ", "12345678"));
            await GivenAsync(kernel, Demo, Customer(CustomerA, "Aasa OÜ", "10000058"), Customer(CustomerB, "Bee AS", "10000059"));

            // The settings are a person's command with a reason (SA9, SA12).
            var admin = Seed(Demo) with { Actor = new Actor(Admin, ActorKind.Person), Provenance = new Provenance("Turn the sales assistant on for the read test") };
            var settings = await kernel.ExecuteAsync(admin, CommandPlan.Of(new SetFollowUpSettings(Guid.NewGuid(), FollowUpDefaults.Settings with { Enabled = true })), Ct);
            Assert.True(settings.Committed, KernelJson.Canonical(settings.Errors));

            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            FollowUpSignal Rhythm(Guid customer, string owner) => new(
                new FollowUpTarget(TargetKind.Customer, customer),
                FollowUpKind.OrderRhythm,
                null,
                null,
                owner,
                51,
                new FollowUpFacts(LastOrderOn: today.AddDays(-24), UsualIntervalDays: 9, Basis: RhythmBasis.Orders));
            await GivenAsync(kernel, Demo, new RecordFollowUps(Guid.NewGuid(), today, [Rhythm(CustomerA, Accountant), Rhythm(CustomerB, Admin)], FollowUpDefaults.BuiltInSource));
            return host;
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    private static async Task<string?[]> ListOwnersAsync(IdentityTestHost host, string token, string query = "") =>
        Column(await OkAsync(host, "/queries/follow-up.list" + query, token, DemoId), "ownerId");

    [Fact]
    public async Task SA73_a_salesperson_asking_for_another_salespersons_rows_still_gets_only_their_own()
    {
        await using var host = await StartAsync();
        var mart = (await host.SignInWebAsync(DevTenant.Accountant, Salesperson)).RequireAccessToken();

        Assert.Equal([Accountant], await ListOwnersAsync(host, mart, "?ownerId=" + Admin));
        Assert.Empty(await ListOwnersAsync(host, mart, "?ownerId=%24unassigned&targetId=" + CustomerB.ToString("D")));
        Assert.Equal([Accountant], await ListOwnersAsync(host, mart));
        Assert.Equal([Accountant], await ListOwnersAsync(host, mart, "?ownerId=%24me"));
    }

    [Fact]
    public async Task SA74_the_sales_manager_with_crm_manage_sees_every_salespersons_rows()
    {
        await using var host = await StartAsync();
        var juhan = (await host.SignInWebAsync(DevTenant.Accountant, SalesManager)).RequireAccessToken();

        Assert.Equal(new[] { Accountant, Admin }.Order(StringComparer.Ordinal), (await ListOwnersAsync(host, juhan)).Order(StringComparer.Ordinal));
        Assert.Equal([Admin], await ListOwnersAsync(host, juhan, "?ownerId=" + Admin));
    }

    [Fact]
    public async Task SA78_an_agent_acting_for_the_salesperson_gets_only_her_rows()
    {
        await using var host = await StartAsync();
        var agent = (await host.SignInMcpAsync(DevTenant.Accountant, Salesperson)).RequireAccessToken();

        Assert.Equal([Accountant], await ListOwnersAsync(host, agent));
        Assert.Equal([Accountant], await ListOwnersAsync(host, agent, "?ownerId=" + Admin));
    }

    [Fact]
    public async Task The_preview_resolves_only_the_callers_own_follow_ups_unless_the_caller_manages_all_and_needs_crm_write()
    {
        // No order history in the books, so the day gives no signal and every open follow-up would resolve: what each
        // caller is shown of that is filtered as the list is.
        await using var host = await StartAsync();
        var mart = (await host.SignInWebAsync(DevTenant.Accountant, Salesperson)).RequireAccessToken();
        var juhan = (await host.SignInWebAsync(DevTenant.Accountant, SalesManager)).RequireAccessToken();
        var nobody = (await host.SignInWebAsync(DevTenant.Accountant, "openid")).RequireAccessToken();

        var own = await PreviewAsync(host, mart);
        var all = await PreviewAsync(host, juhan);

        Assert.Single(Arr(own["wouldResolve"]));
        Assert.Equal(2, Arr(all["wouldResolve"]).Count);
        Assert.Contains(Str(Arr(own["wouldResolve"])[0]), Arr(all["wouldResolve"]).Select(Str));
        using var refused = await PostPreviewAsync(host, nobody);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
    }

    private static async Task<JsonObject> PreviewAsync(IdentityTestHost host, string token)
    {
        using var response = await PostPreviewAsync(host, token);
        return Obj(await OkBodyAsync(response, "POST /follow-ups/preview"));
    }

    private static async Task<HttpResponseMessage> PostPreviewAsync(IdentityTestHost host, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/follow-ups/preview") { Content = JsonContent.Create(new JsonObject { ["asOf"] = null, ["settings"] = null }) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DemoId);
        return await host.Client.SendAsync(request, Ct);
    }
}
