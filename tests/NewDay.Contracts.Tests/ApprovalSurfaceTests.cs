using System.Net;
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
/// Spec docs/specs/slice-4/policy-engine.md PE56–PE58 on the real host: the gateway lets a person approve only what
/// they may run themselves, the command result carries the policy decision, and the home queue lists pending approvals
/// and open notices.
/// </summary>
public sealed class ApprovalSurfaceTests
{
    private static readonly Actor Person = new("person-3", ActorKind.Person);

    private static readonly Actor Agent = new("agent-7", ActorKind.Agent);

    /// <summary>The reason the test contexts give (policy.update needs one, and so does every agent command; #368).</summary>
    private static Provenance TestReason => new(Payloads.Reason);

    private static CommandContext PersonContext => new(FakeCallerContext.Tenant, FakeCallerContext.Company, Person, Provenance: TestReason, SignedInAt: DateTimeOffset.UtcNow);

    /// <summary>Another person: the person an agent works for may not approve its requests (spec PE59).</summary>
    private static CommandContext ApproverContext => new(FakeCallerContext.Tenant, FakeCallerContext.Company, new Actor("person-4", ActorKind.Person), Provenance: TestReason, SignedInAt: DateTimeOffset.UtcNow);

    private static CommandContext AgentContext => new(FakeCallerContext.Tenant, FakeCallerContext.Company, Agent, OnBehalfOf: Person, Provenance: TestReason);

    /// <summary>The toy kernel with the policy surface installed and the given rules saved by the person.</summary>
    private static InMemoryKernel PolicyKernel(params PolicyRule[] rules)
    {
        var kernel = new InMemoryKernel(new ToyModule(), new PolicyModule())
            .DefineNumberSeries(new NumberSeriesDefinition(ToyModule.InvoiceSeries, "INV-", 4))
            .Seed(ToyModule.Account("A-1"), new AccountOpened("A-1", "Alice", AccountKind.Current));
        var saved = kernel.Execute(PersonContext, CommandPlan.Of(new UpdatePolicy(Guid.NewGuid(), rules)));
        Assert.True(saved.Committed, KernelJson.Canonical(saved.Errors));
        return kernel;
    }

    private static async Task<WebApplication> StartPolicyHostAsync(IKernel kernel, ICallerContext callers, ICommandAccessPolicy? access = null, IStateStore? state = null, params IModule[] more)
    {
        var builder = NewDayHost.CreateBuilder(["--environment=Testing"], [new ToyModule(), new PolicyModule(), .. more]);
        if (state is not null)
        {
            builder.Services.AddSingleton(state);
        }

        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton(kernel);
        builder.Services.AddSingleton(callers);
        if (access is not null)
        {
            builder.Services.AddSingleton(access);
        }

        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        return app;
    }

    private static FakeCallerContext AsApprover() => new(_ => new Caller(ApproverContext, FakeCallerContext.Scopes("toy.accounting", "approval.decide")));

    private static FakeCallerContext AsAgent() => new(_ => new Caller(AgentContext, FakeCallerContext.Scopes("toy.accounting"), "person-3"));

    [Fact]
    public async Task PE56_a_person_approves_only_commands_their_access_allows()
    {
        // [SCENARIO] PE56: the agent's deposit waits; a person allowed approval.approve but not toy.deposit is refused
        // by the gateway with the access policy's own error, before the kernel runs anything.
        var kernel = PolicyKernel(new PolicyRule("deposits", ActorKind.Agent, "toy.deposit", AutonomyLevel.ApprovalRequired));
        var proposed = kernel.Execute(AgentContext, CommandPlan.Of(new Deposit(Guid.NewGuid(), "A-1", 25.00m)));
        var approvalId = proposed.Policy?.ApprovalId ?? throw new InvalidOperationException(KernelJson.Canonical(proposed.Errors));
        var log = kernel.Log.Count;

        await using (var app = await StartPolicyHostAsync(kernel, AsApprover(), new AllowOnlyPolicy(["approval.approve"])))
        {
            using var client = app.GetTestClient();
            using var refused = await PostAsync(client, "/commands/approval.approve", new JsonObject { ["commandId"] = Guid.NewGuid(), ["approvalId"] = approvalId });

            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            var error = await SingleErrorAsync(refused);
            Assert.Equal((AllowOnlyPolicy.Code, "scope:toy.deposit"), (error.Code, error.Rule));
            Assert.Equal(log, kernel.Log.Count);
        }

        await using (var app = await StartPolicyHostAsync(kernel, AsApprover(), new AllowOnlyPolicy(["approval.approve", "toy.deposit"])))
        {
            using var client = app.GetTestClient();
            using var approved = await PostAsync(client, "/commands/approval.approve", new JsonObject { ["commandId"] = Guid.NewGuid(), ["approvalId"] = approvalId });

            Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
            Assert.True(Bool((await BodyAsync(approved))["committed"]));
            Assert.Contains(kernel.Log, e => e.ContractName == "toy.deposited");
        }
    }

    [Fact]
    public async Task PE57_the_command_result_carries_the_policy_decision()
    {
        // [SCENARIO] PE57
        var kernel = PolicyKernel(new PolicyRule("deposits", ActorKind.Agent, "toy.deposit", AutonomyLevel.ApprovalRequired));
        var id = Guid.NewGuid();
        await using var app = await StartPolicyHostAsync(kernel, AsAgent());
        using var client = app.GetTestClient();

        using var response = await PostAsync(client, "/commands/toy.deposit", Payloads.Because(Payloads.Deposit(id, "A-1", 25.00m)));

        var body = await BodyAsync(response);
        Assert.False(Bool(body["committed"]));
        var policy = Obj(body["policy"]);
        Assert.Equal("approval-required", Str(policy["level"]));
        Assert.Equal("deposits", Str(policy["rule"]));
        Assert.Equal(Approvals.Id(FakeCallerContext.Tenant, FakeCallerContext.Company, id).ToString("D"), Str(policy["approvalId"]));
        Assert.False(Bool(policy["consequenceClass"]));
    }

    [Fact]
    public async Task PE58_the_queue_lists_pending_approvals_and_open_notices_newest_first()
    {
        // [SCENARIO] PE58
        var kernel = PolicyKernel(
            new PolicyRule("deposits", ActorKind.Agent, "toy.deposit", AutonomyLevel.ApprovalRequired),
            new PolicyRule("accounts", ActorKind.Agent, "toy.open-account", AutonomyLevel.AutoRunWithNotice));
        var proposed = kernel.Execute(AgentContext, CommandPlan.Of(new Deposit(Guid.NewGuid(), "A-1", 25.00m)));
        var approvalId = proposed.Policy!.ApprovalId!.Value;
        var opened = kernel.Execute(AgentContext, CommandPlan.Of(new OpenAccount(Guid.NewGuid(), "B-1", "Bob", AccountKind.Current)));
        var noticeId = opened.Policy!.NoticeId!.Value;
        await using var app = await StartPolicyHostAsync(kernel, AsApprover());
        using var client = app.GetTestClient();

        using var response = await client.GetAsync(new Uri("/queue", UriKind.Relative), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var items = Arr(JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))).Select(Obj).ToArray();
        Assert.Equal(new[] { noticeId.ToString("D"), approvalId.ToString("D") }, items.Select(i => Str(i["id"])));
        Assert.Equal(new[] { "notice", "waiting" }, items.Select(i => Str(i["status"])));
        Assert.Equal(new[] { "toy.open-account", "toy.deposit" }, items.Select(i => Str(i["command"])));
        Assert.Equal("agent", Str(Obj(items[1]["actor"])["kind"]));
        Assert.Equal("Deposit", Str(items[1]["title"]));

        Assert.True(kernel.Execute(ApproverContext, CommandPlan.Of(new ApproveApproval(Guid.NewGuid(), approvalId))).Committed);
        Assert.True(kernel.Execute(ApproverContext, CommandPlan.Of(new DismissNotice(Guid.NewGuid(), noticeId))).Committed);
        using var after = await client.GetAsync(new Uri("/queue", UriKind.Relative), Ct);

        Assert.Empty(Arr(JsonNode.Parse(await after.Content.ReadAsStringAsync(Ct))));
    }

    [Fact]
    public async Task PE66_an_agent_calling_a_consequence_class_command_over_rest_waits_for_a_person()
    {
        // [SCENARIO] PE66 (review, 2 Dec: fail closed). No policy record at all, and REST gives the agent's command only an
        // unvouched provenance (its reason, #368), which counts as a document.
        var kernel = new InMemoryKernel(new ToyModule(), new PolicyModule(), new BankishModule());
        await using var app = await StartPolicyHostAsync(kernel, AsAgent(), more: new BankishModule());
        using var client = app.GetTestClient();

        using var response = await PostAsync(client, "/commands/bankish.change-iban", Payloads.Because(new JsonObject { ["commandId"] = Guid.NewGuid(), ["iban"] = "EE382200221020145685" }));

        var body = await BodyAsync(response);
        Assert.False(Bool(body["committed"]));
        var policy = Obj(body["policy"]);
        Assert.Equal("approval-required", Str(policy["level"]));
        Assert.True(Bool(policy["consequenceClass"]));
        Assert.DoesNotContain(kernel.Log, e => e.ContractName == "bankish.iban-changed");
        Assert.Contains(kernel.Log, e => e.Event is ApprovalRequested);
    }

    [Fact]
    public async Task PE67_the_queue_reads_open_items_only_after_thousands_of_decided_ones()
    {
        // [SCENARIO] PE67 (review, 2 Dec): 2,600 rejected approvals and 2,600 dismissed notices, then one of each open.
        // The queue answers with the two open items and reads a few dozen states, not the decided ones. The kernel is
        // registered without its state store, so every read goes through the counting store.
        const int Decided = 2_600;
        var kernel = PolicyKernel(
            new PolicyRule("deposits", ActorKind.Agent, "toy.deposit", AutonomyLevel.ApprovalRequired),
            new PolicyRule("accounts", ActorKind.Agent, "toy.open-account", AutonomyLevel.AutoRunWithNotice));
        for (var i = 0; i < Decided; i++)
        {
            var proposed = kernel.Execute(AgentContext, CommandPlan.Of(new Deposit(Guid.NewGuid(), "A-1", 1m)));
            Assert.True(kernel.Execute(ApproverContext, CommandPlan.Of(new RejectApproval(Guid.NewGuid(), proposed.Policy!.ApprovalId!.Value, RejectionReason.NotNeeded))).Committed);
            var opened = kernel.Execute(AgentContext, CommandPlan.Of(new OpenAccount(Guid.NewGuid(), $"X-{i}", "X", AccountKind.Current)));
            Assert.True(kernel.Execute(ApproverContext, CommandPlan.Of(new DismissNotice(Guid.NewGuid(), opened.Policy!.NoticeId!.Value))).Committed);
        }

        var approvalId = kernel.Execute(AgentContext, CommandPlan.Of(new Deposit(Guid.NewGuid(), "A-1", 25.00m))).Policy!.ApprovalId!.Value;
        var noticeId = kernel.Execute(AgentContext, CommandPlan.Of(new OpenAccount(Guid.NewGuid(), "B-1", "Bob", AccountKind.Current))).Policy!.NoticeId!.Value;
        var counting = new CountingStateStore(kernel);
        await using var app = await StartPolicyHostAsync(new SpyKernel(kernel), AsApprover(), state: counting);
        using var client = app.GetTestClient();
        counting.Reset();

        using var response = await client.GetAsync(new Uri("/queue", UriKind.Relative), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var items = Arr(JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))).Select(Obj).ToArray();
        Assert.Equal(new[] { noticeId.ToString("D"), approvalId.ToString("D") }, items.Select(i => Str(i["id"])));
        Assert.True(counting.StatesRead is > 0 and <= 50, $"The queue read {counting.StatesRead} states ({counting.CategoryRows} by scanning a category); it must read the open items only.");
        Assert.Equal(0, counting.CategoryRows);
    }

    [Fact]
    public async Task PE72_the_queue_pages_with_limit_and_after_like_the_lists()
    {
        // [SCENARIO] PE72 (re-review, 2 Dec): 5 open notices, pages of 2 through X-Next-After, newest first, each once.
        var kernel = PolicyKernel(new PolicyRule("accounts", ActorKind.Agent, "toy.open-account", AutonomyLevel.AutoRunWithNotice));
        var notices = new List<string>();
        for (var i = 0; i < 5; i++)
        {
            notices.Add(kernel.Execute(AgentContext, CommandPlan.Of(new OpenAccount(Guid.NewGuid(), $"N-{i}", "N", AccountKind.Current))).Policy!.NoticeId!.Value.ToString("D"));
        }

        await using var app = await StartPolicyHostAsync(kernel, AsApprover());
        using var client = app.GetTestClient();
        var seen = new List<string>();
        var sizes = new List<int>();
        string? after = null;
        for (var page = 0; page < 5; page++)
        {
            var path = after is null ? "/queue?limit=2" : $"/queue?limit=2&after={Uri.EscapeDataString(after)}";
            using var response = await client.GetAsync(new Uri(path, UriKind.Relative), Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var items = Arr(JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))).Select(Obj).ToArray();
            sizes.Add(items.Length);
            seen.AddRange(items.Select(i => Str(i["id"])));
            after = response.Headers.TryGetValues("X-Next-After", out var next) ? next.Single() : null;
            if (after is null)
            {
                break;
            }
        }

        Assert.Equal(new[] { 2, 2, 1 }, sizes);
        Assert.Equal(Enumerable.Reverse(notices), seen);
        Assert.Null(after);
    }
}

/// <summary>A module with one consequence-class command (bank account), for PE66.</summary>
[ContractName("bankish.change-iban")]
[ConsequenceClass(ConsequenceClass.BankAccount)]
[Label("en", "Change IBAN")]
[Label("et", "Muuda IBAN-i")]
public sealed record ChangeIban(
    Guid CommandId,
    [Label("en", "IBAN"), Label("et", "IBAN")] string Iban) : Command(CommandId);

[ContractName("bankish.iban-changed")]
[Label("en", "IBAN changed")]
[Label("et", "IBAN muudetud")]
public sealed record IbanChanged(string Iban) : Event;

public sealed class BankishModule : IModule
{
    public string Name => "bankish";

    public void Register(IModuleBuilder builder) => builder
        .Event<IbanChanged>()
        .Projection<IbanChanged>("bankish.iban", (_, e) => e as IbanChanged)
        .Handle<ChangeIban>((c, _) => Decision.Emit(StreamId.For("bankish.iban", "company"), new IbanChanged(c.Iban)));
}
