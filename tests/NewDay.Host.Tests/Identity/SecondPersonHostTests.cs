using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Localization.EE;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Spec docs/specs/second-person-setting.md (#1107) end to end, with real tokens, roles and the shipped distribution on PostgreSQL
/// (needs Docker): the agent asks over MCP, the people answer over REST.
/// </summary>
public sealed class SecondPersonHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string AccountantScopes = "openid approval.decide vendor.write";

    private const string AdminScopes = "openid approval.decide setup.admin";

    [Fact]
    public async Task SP6_an_administrator_turns_the_second_person_off_and_the_accountant_approves_what_their_agent_asked_for()
    {
        // [SCENARIO] SP6, SP19, SP3 and SP21 (the agent's read)
        await using var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: [.. global::NewDay.Server.Distribution.Modules()]);
        var kernel = KernelOf(host);
        await GivenAsync(kernel, Demo, EstonianDemoCompany.Plan(Demo, 2026));
        var accountant = (await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
        var agent = (await host.SignInMcpAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();
        await using var mcp = await McpAgentSession.ConnectAsync(host, agent, DemoId);
        async Task<bool> RequiredAsync()
        {
            var answer = McpAgentSession.Structured(await McpAgentSession.CallAsync(mcp, "get_system_modules", new JsonObject()));
            var rest = Obj(await OkAsync(host, "/system/modules", accountant, DemoId));
            Assert.Equal((bool)rest["secondPersonRequired"]!, (bool)answer["secondPersonRequired"]!);
            return (bool)answer["secondPersonRequired"]!;
        }

        Assert.True(await RequiredAsync());
        var (command, vendor) = (Guid.NewGuid(), Guid.NewGuid());
        var sent = await McpAgentSession.CallAsync(mcp, "vendor_create", Because(new JsonObject
        {
            ["commandId"] = command,
            ["vendorId"] = vendor,
            ["name"] = "Näidis Tarnija OÜ",
            ["postingGroup"] = EstonianPostingGroups.Domestic,
            ["paymentTermsDays"] = 14,
            ["bankAccounts"] = new JsonArray(new JsonObject { ["iban"] = "EE382200221020145685" }),
            ["vatTreatment"] = "domestic",
        }));
        Assert.False(sent.IsError == true, McpAgentSession.Text(sent));
        var approval = Guid.Parse(Str(Obj(McpAgentSession.Structured(sent)["policy"])["approvalId"])!);
        async Task<(bool Own, bool May)> SeesAsync(string token)
        {
            var body = Obj(await OkAsync(host, "/approvals/" + approval.ToString("D"), token, DemoId));
            return ((bool)body["own"]!, (bool)body["ownMayApprove"]!);
        }

        Assert.Equal((true, false), await SeesAsync(accountant));
        await RefusedAsync(host, accountant, "approval.approve", Approve(approval), "approval.self-approval");

        // Neither the agent nor somebody without the right to the policy changes it.
        await RefusedAsync(host, agent, "policy.set-second-person", Set(false), null);
        await RefusedAsync(host, accountant, "policy.set-second-person", Set(false), null);
        Assert.True(await RequiredAsync());

        var set = await PostCommandAsync(host, admin, "policy.set-second-person", Set(false), DemoId);
        Assert.Equal(["policy.second-person-off"], set.Steps.SelectMany(s => s.Warnings).Select(w => w.Code));
        Assert.False(await RequiredAsync());
        Assert.Equal(((true, true), (false, false)), (await SeesAsync(accountant), await SeesAsync(admin)));
        Assert.False((await SeesAsync(agent)).May);
        await RefusedAsync(host, agent, "approval.approve", Approve(approval), null);

        _ = await PostCommandAsync(host, accountant, "approval.approve", Approve(approval), DemoId);

        Assert.Equal("Näidis Tarnija OÜ", Str(Obj(Obj(await OkAsync(host, "/records/vendor/" + vendor.ToString("D"), accountant, DemoId))["values"])["name"]));
        var person = new Actor(DevTenant.AccountantPersonId.ToString("D"), ActorKind.Person);
        var audit = Assert.Single(await kernel.FindAuditAsync(new TenantId(DevTenant.TenantId), [command], Ct));
        Assert.Equal(
            (new Actor(DevTenant.McpAgentId.ToString("D"), ActorKind.Agent), (Actor?)person, (Actor?)person),
            (audit.Actor, audit.OnBehalfOf, Assert.Single(audit.PolicyDecisions).Approver));
    }

    private static JsonObject Approve(Guid approval) => new() { ["commandId"] = Guid.NewGuid(), ["approvalId"] = approval };

    private static JsonObject Set(bool required) => new() { ["commandId"] = Guid.NewGuid(), ["required"] = required };

    /// <summary>The command is refused; with <paramref name="code"/>, by that error.</summary>
    private static async Task RefusedAsync(IdentityTestHost host, string token, string command, JsonObject body, string? code)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/commands/" + command) { Content = new StringContent(Because(body).ToJsonString(), Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DemoId);
        using var response = await host.Client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.UnprocessableEntity, $"{command} must be refused; got {(int)response.StatusCode}: {text}");
        if (code is not null)
        {
            Assert.Contains($"\"{code}\"", text, StringComparison.Ordinal);
        }
    }
}
