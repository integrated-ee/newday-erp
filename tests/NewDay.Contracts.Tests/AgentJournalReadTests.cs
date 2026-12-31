using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts.Tests.Toy;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Contracts.Tests.JsonRead;
using static NewDay.Contracts.Tests.ToyHost;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec docs/specs/agent-journals.md decision 6, AJ29 (#1105): <c>ownMayApprove</c> of <c>GET /approvals/{approvalId}</c> and
/// <c>get_approval</c>, on the real host with the in-memory kernel and requests as stored. No Docker. With the shipped commands and
/// real tokens it is in <c>AgentJournalHostTests</c>.
/// </summary>
public sealed class AgentJournalReadTests
{
    private static readonly Actor Ann = new("ann", ActorKind.Person);

    private static readonly Actor Ben = new("ben", ActorKind.Person);

    private static readonly Actor Bot = new("bot", ActorKind.Agent);

    private static Caller As(Actor actor, Actor? onBehalfOf = null) => new(
        new CommandContext(FakeCallerContext.Tenant, FakeCallerContext.Company, actor, OnBehalfOf: onBehalfOf, Provenance: new Provenance("test"), SignedInAt: actor.Kind == ActorKind.Person ? DateTimeOffset.UtcNow : null),
        FakeCallerContext.Scopes("approval.decide"),
        onBehalfOf?.Id);

    private static Guid GivenStored(InMemoryKernel kernel, bool? flag, Actor? onBehalfOf = null)
    {
        var id = Guid.NewGuid();
        var step = new ProposedStep("toy.deposit", JsonSerializer.SerializeToElement(new Deposit(Guid.NewGuid(), "A-1", 1m), ContractJson.Options));
        kernel.Seed(Approvals.Stream(FakeCallerContext.Company, id), new ApprovalRequested(
            id, Guid.NewGuid(), [step], Bot, onBehalfOf ?? Ann, null, new Provenance("why"),
            new PolicyDecision(AutonomyLevel.ApprovalRequired, Policies.ConsequenceClassRule, null, true, id, null), FollowUps: [], Facts: [], OwnPersonMayApprove: flag));
        return id;
    }

    /// <summary>What each caller is told, over REST and over MCP alike: (own, ownMayApprove).</summary>
    private static async Task<(bool Own, bool May)> ReadAsync(WebApplication app, Guid approval)
    {
        using var client = app.GetTestClient();
        using var response = await client.GetAsync(new Uri("/approvals/" + approval.ToString("D"), UriKind.Relative), Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, text);
        var rest = Obj(JsonNode.Parse(text));
        await using var mcp = await McpTestClient.ConnectAsync(app);
        var tool = McpTestClient.Structured(await mcp.CallAsync("get_approval", new JsonObject { ["approvalId"] = approval.ToString("D") }));
        var answers = new[] { rest, tool }.Select(b => (Bool(b["own"]), Bool(b["ownMayApprove"]))).Distinct();
        return Assert.Single(answers);
    }

    [Fact]
    public async Task AJ29_only_the_person_the_agent_acts_for_is_told_they_may_approve_and_only_while_it_waits()
    {
        // [SCENARIO] AJ29
        IModule[] modules = [new ToyModule(), new PolicyModule()];
        var kernel = new InMemoryKernel(modules).Seed(ToyModule.Account("A-1"), new AccountOpened("A-1", "Alice", AccountKind.Current));
        var reader = As(Ann);
        var builder = NewDayHost.CreateBuilder(["--environment=Testing"], modules);
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IKernel>(kernel);
        builder.Services.AddSingleton<ICallerContext>(new FakeCallerContext(_ => reader));
        await using var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        async Task<(bool Own, bool May)> SeesAsync(Caller caller, Guid approval)
        {
            reader = caller;
            return await ReadAsync(app, approval);
        }

        var waiting = GivenStored(kernel, flag: true);
        Assert.Equal((true, true), await SeesAsync(As(Ann), waiting));
        Assert.Equal((false, false), await SeesAsync(As(Ben), waiting));
        Assert.Equal((true, false), await SeesAsync(As(Bot, Ann), waiting));

        // Without the flag, or with it for somebody else's agent, she is not.
        Assert.Equal((true, false), await SeesAsync(As(Ann), GivenStored(kernel, flag: false)));
        Assert.Equal((true, false), await SeesAsync(As(Ann), GivenStored(kernel, flag: null)));
        Assert.Equal((false, false), await SeesAsync(As(Ann), GivenStored(kernel, flag: true, onBehalfOf: Ben)));

        // Answered: no longer.
        kernel.Seed(Approvals.Stream(FakeCallerContext.Company, waiting), new ApprovalApproved(waiting, Ann));
        Assert.Equal((true, false), await SeesAsync(As(Ann), waiting));
        var rejected = GivenStored(kernel, flag: true);
        kernel.Seed(Approvals.Stream(FakeCallerContext.Company, rejected), new ApprovalRejected(rejected, Ben, RejectionReason.NotNeeded, null));
        Assert.Equal((true, false), await SeesAsync(As(Ann), rejected));
    }
}
