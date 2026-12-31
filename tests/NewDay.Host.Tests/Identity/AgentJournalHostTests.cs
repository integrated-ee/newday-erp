using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Localization.EE;
using NewDay.Modules.Ledger;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Spec docs/specs/agent-journals.md, AJ29 with AJ1 and AJ3 (#1105), with real tokens, roles and the shipped distribution on
/// PostgreSQL (needs Docker): the accountant's agent asks for a general journal, the accountant reads and approves it.
/// </summary>
public sealed class AgentJournalHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string Scopes = "openid approval.decide ledger.post";

    [Fact]
    public async Task AJ29_the_accountant_is_told_that_they_may_approve_their_agents_journal_and_it_is_posted_when_they_do()
    {
        // [SCENARIO] AJ29, AJ1, AJ3. The agent's request is made on the kernel: which commands the dev agent may send is another rule's (identity).
        await using var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: [.. global::NewDay.Server.Distribution.Modules()]);
        var kernel = KernelOf(host);
        await GivenAsync(kernel, Demo, EstonianDemoCompany.Plan(Demo, 2026));
        var journal = new PostJournal(Guid.NewGuid(), new DateOnly(2026, 11, 30), "November rent accrual", [new JournalLineInput("4100", 500.00m), new JournalLineInput("2000", -500.00m)]);
        var asked = await kernel.ExecuteAsync(
            Seed(Demo) with
            {
                Actor = new Actor(DevTenant.McpAgentId.ToString("D"), ActorKind.Agent),
                OnBehalfOf = new Actor(DevTenant.AccountantPersonId.ToString("D"), ActorKind.Person),
                Provenance = new Provenance(Reason),
            },
            CommandPlan.Of(journal),
            Ct);
        Assert.True(!asked.Committed && asked.Policy?.ApprovalId is not null, "The agent's journal must wait; got " + KernelJson.Canonical(asked.Errors));
        var approval = asked.Policy!.ApprovalId!.Value;
        var path = "/approvals/" + approval.ToString("D");
        var accountant = (await host.SignInWebAsync(DevTenant.Accountant, Scopes)).RequireAccessToken();
        var admin = (await host.SignInWebAsync(DevTenant.Admin, Scopes)).RequireAccessToken();
        var agent = (await host.SignInMcpAsync(DevTenant.Accountant, Scopes)).RequireAccessToken();
        async Task<(bool Own, bool May)> SeesAsync(string token)
        {
            var body = Obj(await OkAsync(host, path, token, DemoId));
            return ((bool)body["own"]!, (bool)body["ownMayApprove"]!);
        }

        Assert.Equal((true, true), await SeesAsync(accountant));
        Assert.Equal((false, false), await SeesAsync(admin));
        Assert.False((await SeesAsync(agent)).May);
        await using (var mcp = await McpAgentSession.ConnectAsync(host, agent, DemoId))
        {
            var read = await McpAgentSession.CallAsync(mcp, "get_approval", new JsonObject { ["approvalId"] = approval.ToString("D") });
            Assert.False((bool)McpAgentSession.Structured(read)["ownMayApprove"]!);
        }

        using (var byAgent = await ApproveAsync(host, agent, approval))
        {
            Assert.NotEqual(HttpStatusCode.OK, byAgent.StatusCode);
        }

        Assert.Equal((true, true), await SeesAsync(accountant));

        using (var approved = await ApproveAsync(host, accountant, approval))
        {
            var text = await approved.Content.ReadAsStringAsync(Ct);
            Assert.True(approved.StatusCode == HttpStatusCode.OK && (bool)JsonNode.Parse(text)!["committed"]!, $"{(int)approved.StatusCode}: {text}");
        }

        Assert.Equal((true, false), await SeesAsync(accountant));
        var record = Obj(await OkAsync(host, "/records/general-journal/GJ-1", accountant, DemoId));
        Assert.Equal("GJ-1", Str(Obj(record["values"])["number"]));
        var audit = Assert.Single(await kernel.FindAuditAsync(new TenantId(DevTenant.TenantId), [journal.CommandId], Ct));
        var person = new Actor(DevTenant.AccountantPersonId.ToString("D"), ActorKind.Person);
        Assert.Equal((ActorKind.Agent, (Actor?)person, (Actor?)person), (audit.Actor.Kind, audit.OnBehalfOf, Assert.Single(audit.PolicyDecisions).Approver));
    }

    [Fact]
    public async Task AJ1_an_agents_journal_post_over_mcp_waits_in_the_queue_and_is_posted_when_its_person_approves()
    {
        // [SCENARIO] AJ1, AJ3 end to end. Setup: the dev MCP agent is allowed journal.post besides its own commands.
        await using var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: [.. global::NewDay.Server.Distribution.Modules()]);
        var kernel = KernelOf(host);
        await GivenAsync(kernel, Demo, EstonianDemoCompany.Plan(Demo, 2026));
        await McpAgentSession.SetAgentCommandsAsync(host, commands => [.. commands, "journal.post"]);
        var accountant = (await host.SignInWebAsync(DevTenant.Accountant, Scopes)).RequireAccessToken();
        var agent = (await host.SignInMcpAsync(DevTenant.Accountant, Scopes)).RequireAccessToken();
        var journal = new PostJournal(Guid.NewGuid(), new DateOnly(2026, 11, 30), "November rent accrual", [new JournalLineInput("4100", 500.00m), new JournalLineInput("2000", -500.00m)]);

        JsonObject answer;
        await using (var mcp = await McpAgentSession.ConnectAsync(host, agent, DemoId))
        {
            var sent = await McpAgentSession.CallAsync(mcp, "journal_post", Because(Obj(JsonNode.Parse(KernelJson.Canonical((object)journal)))));
            Assert.False(sent.IsError == true, McpAgentSession.Text(sent));
            answer = McpAgentSession.Structured(sent);
        }

        // Not committed; the agent gets the approval's id and the lines it would post.
        Assert.False((bool)answer["committed"]!);
        var policy = Obj(answer["policy"]);
        Assert.Equal(("approval-required", Policies.ConsequenceClassRule, true), (Str(policy["level"]), Str(policy["rule"]), (bool)policy["consequenceClass"]!));
        var approval = Guid.Parse(Str(policy["approvalId"])!);
        var entry = Obj(Assert.Single(Arr(Obj(Assert.Single(Arr(answer["steps"])))["journalEntries"])));
        Assert.Equal([("4100", 500.00m), ("2000", -500.00m)], Arr(entry["lines"]).Select(l => (Str(Obj(l)["account"]), (decimal)Obj(l)["amount"]!)));
        const string Record = "/records/general-journal/GJ-1";
        using (var none = await GetAsync(host, Record, accountant, DemoId))
        {
            Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);
        }

        async Task<JsonObject[]> QueuedAsync() =>
            [.. Arr(await OkAsync(host, "/queue", accountant, DemoId)).Select(Obj).Where(i => Str(i["id"]) == approval.ToString("D"))];
        var item = Assert.Single(await QueuedAsync());
        Assert.Equal(("journal.post", "waiting", "agent"), (Str(item["command"]), Str(item["status"]), Str(Obj(item["actor"])["kind"])));

        using (var approved = await ApproveAsync(host, accountant, approval))
        {
            var text = await approved.Content.ReadAsStringAsync(Ct);
            Assert.True(approved.StatusCode == HttpStatusCode.OK && (bool)JsonNode.Parse(text)!["committed"]!, $"{(int)approved.StatusCode}: {text}");
        }

        Assert.Empty(await QueuedAsync());
        var posted = Obj(Obj(await OkAsync(host, Record, accountant, DemoId))["values"]);
        Assert.Equal(("GJ-1", "November rent accrual"), (Str(posted["number"]), Str(posted["description"])));
        var audit = Assert.Single(await kernel.FindAuditAsync(new TenantId(DevTenant.TenantId), [journal.CommandId], Ct));
        var person = new Actor(DevTenant.AccountantPersonId.ToString("D"), ActorKind.Person);
        Assert.Equal(
            (new Actor(DevTenant.McpAgentId.ToString("D"), ActorKind.Agent), (Actor?)person, (Actor?)person),
            (audit.Actor, audit.OnBehalfOf, Assert.Single(audit.PolicyDecisions).Approver));
    }

    private static async Task<HttpResponseMessage> ApproveAsync(IdentityTestHost host, string token, Guid approval)
    {
        var body = Because(new JsonObject { ["commandId"] = Guid.NewGuid(), ["approvalId"] = approval });
        using var request = new HttpRequestMessage(HttpMethod.Post, "/commands/approval.approve") { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DemoId);
        return await host.Client.SendAsync(request, Ct);
    }
}
