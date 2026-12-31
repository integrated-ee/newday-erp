using System.Globalization;
using System.Net;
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
/// Spec docs/specs/approval-review-card.md, increment A1 (#116), RV1–RV7 on the real host with the in-memory kernel: one
/// request read by a person and by an agent, what each may see of it, and the queue's new members. The company check, the
/// scopes and PostgreSQL are in <c>ApprovalReadHostTests</c>. No Docker.
/// </summary>
public sealed class ApprovalReadTests
{
    /// <summary>R1 is asked for at this instant.</summary>
    private static readonly DateTimeOffset Asked = new(2026, 12, 22, 8, 12, 0, TimeSpan.Zero);

    private static readonly Actor Agent = new("agent-7", ActorKind.Agent);

    private static readonly CompanyId OtherCompany = new(new Guid("00000000-0000-0000-0000-00000000f0c2"));

    private const string Mari = "mari";

    private const string Peeter = "peeter";

    private const string Reason = "SECRET-REASON for December";

    private const string SourceLabel = "SECRET-LABEL.pdf";

    /// <summary>The members of the table "GET /approvals/{approvalId}": no scopes, no facts, nothing else.</summary>
    private static readonly string[] Members =
    [
        "id", "status", "labels", "openedAt", "requestedBy", "onBehalfOf", "own", "steps", "followUps", "policy", "reason", "sources", "vouched",
        "decidedBy", "rejectionReason", "note", "ownMayApprove",
    ];

    /// <summary>
    /// Withholds what needs <c>identity.admin</c>, from the scopes, as the host's own policies do: running such a command, and reading
    /// a request that carries one (spec identity I61).
    /// </summary>
    private sealed class ByScope : ICommandAccessPolicy, IReadAccessPolicy
    {
        public TypedError? Check(Caller caller, CommandContract command) =>
            NeedsAdmin(command.Name) && !caller.Scopes.Contains("identity.admin") ? AllowOnlyPolicy.Refusal(command.Name) : null;

        public TypedError? CheckRead(Caller caller) => null;

        public TypedError? CheckContents(Caller caller, StreamId record, IReadOnlyCollection<object> states) =>
            caller.Scopes.Contains("identity.admin") || states.All(s => CarriedCommands.Of(s) is { } carried && !carried.Any(NeedsAdmin))
                ? null
                : AllowOnlyPolicy.Refusal(record.Category);

        private static bool NeedsAdmin(string command) =>
            command.StartsWith("identity.", StringComparison.Ordinal) || command.StartsWith("person-data.", StringComparison.Ordinal);
    }

    private sealed class OneProblem : IQueueSource
    {
        public Task<IReadOnlyList<QueueItemResponse>> ItemsAsync(ReadScope scope, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<QueueItemResponse>>(
                [new("schedule:rates", "Schedule Rates did not run: The source is down.", "schedule.update", new QueueActor("system", "Scheduler"), Asked.AddHours(-1), "waiting")]);
    }

    private sealed class World : IAsyncDisposable
    {
        public required WebApplication App { get; init; }

        public required InMemoryKernel Kernel { get; init; }

        public required ScheduleQueueWorld.ManualTime Clock { get; init; }

        /// <summary>Who calls, over either surface.</summary>
        public Caller Reader { get; set; } = null!;

        public HttpClient Client => _client ??= App.GetTestClient();

        private HttpClient? _client;

        public async ValueTask DisposeAsync()
        {
            _client?.Dispose();
            await App.DisposeAsync();
        }
    }

    private static CommandContext PersonContext(string id, DateTimeOffset now, CompanyId? company = null) => new(
        FakeCallerContext.Tenant, company ?? FakeCallerContext.Company, new Actor(id, ActorKind.Person), Provenance: new Provenance("test"), SignedInAt: now);

    private static CommandContext AgentForMari(Provenance? provenance = null) => new(
        FakeCallerContext.Tenant, FakeCallerContext.Company, Agent, OnBehalfOf: new Actor(Mari, ActorKind.Person),
        Provenance: provenance ?? new Provenance(Reason, [new SourceReference("file", "file-1", Label: SourceLabel)]));

    private static async Task<World> StartAsync(params PolicyRule[] rules)
    {
        IModule[] modules = [new ToyModule(), new PolicyModule(), new LettersModule()];
        var clock = new ScheduleQueueWorld.ManualTime(Asked.AddMinutes(-5));
        var kernel = new InMemoryKernel(ModuleCatalog.Build(modules), clock)
            .DefineNumberSeries(new NumberSeriesDefinition(ToyModule.InvoiceSeries, "INV-", 4))
            .Seed(ToyModule.Account("A-1"), new AccountOpened("A-1", "Alice", AccountKind.Current));
        PolicyRule[] all = [new("agent-letters", ActorKind.Agent, "letters.*", AutonomyLevel.ApprovalRequired), new("deposits", ActorKind.Agent, "toy.deposit", AutonomyLevel.ApprovalRequired), .. rules];
        var saved = kernel.Execute(PersonContext("owner", clock.Now), CommandPlan.Of(new UpdatePolicy(Guid.NewGuid(), all)));
        Assert.True(saved.Committed, KernelJson.Canonical(saved.Errors));
        clock.Now = Asked;

        World? world = null;
        var builder = NewDayHost.CreateBuilder(["--environment=Testing"], modules);
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IKernel>(kernel);
        var byScope = new ByScope();
        builder.Services.AddSingleton<ICommandAccessPolicy>(byScope);
        builder.Services.AddSingleton<IReadAccessPolicy>(byScope);
        builder.Services.AddSingleton<IQueueSource>(new OneProblem());
        builder.Services.AddSingleton<ICallerContext>(new FakeCallerContext(_ => world!.Reader));
        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        world = new World { App = app, Kernel = kernel, Clock = clock };
        world.Reader = AsPerson(Peeter, world);
        return world;
    }

    private static Caller AsPerson(string id, World world, CompanyId? company = null, params string[] scopes) =>
        new(PersonContext(id, world.Clock.Now, company), FakeCallerContext.Scopes(scopes.Length == 0 ? ["approval.decide"] : scopes));

    private static Caller AsAgent() => new(AgentForMari(), FakeCallerContext.Scopes("approval.decide"), Mari);

    private static RecordLetter Letter(Guid? id = null) =>
        new(id ?? Guid.NewGuid(), "L-1", "SECRET-TEXT", [new LetterLine(2, "SECRET-LINE-ONE"), new LetterLine(3, "SECRET-LINE-TWO")]);

    private static Guid Ask(World world, CommandContext who, params Command[] commands)
    {
        var asked = world.Kernel.Execute(who, new CommandPlan(Guid.NewGuid(), commands));
        Assert.False(asked.Committed);
        return asked.Policy?.ApprovalId ?? throw new InvalidOperationException("Given: the plan must wait for approval; got " + KernelJson.Canonical(asked.Errors));
    }

    private static async Task<(HttpStatusCode Status, string Text)> GetAsync(World world, string path)
    {
        using var response = await world.Client.GetAsync(new Uri(path, UriKind.Relative), Ct);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    private static async Task<JsonObject> ReadAsync(World world, Guid approval)
    {
        var (status, text) = await GetAsync(world, "/approvals/" + approval.ToString("D"));
        Assert.True(status == HttpStatusCode.OK, $"{(int)status} {text}");
        return Obj(JsonNode.Parse(text));
    }

    private static async Task<JsonObject> ReadOverMcpAsync(World world, Guid approval)
    {
        await using var mcp = await McpTestClient.ConnectAsync(world.App);
        var result = await mcp.CallAsync("get_approval", new JsonObject { ["approvalId"] = approval.ToString("D") });
        Assert.False(result.IsError == true, McpTestClient.Text(result));
        return McpTestClient.Structured(result);
    }

    private static void AssertLabels(string en, string et, JsonNode? labels) => Assert.Equal((en, et), (Str(Obj(labels)["en"]), Str(Obj(labels)["et"])));

    private static void AssertActor(string kind, string id, JsonNode? actor) => Assert.Equal((kind, id), (Str(Obj(actor)["kind"]), Str(Obj(actor)["id"])));

    // ==== RV1 =================================================================================================================

    [Fact]
    public async Task RV1_a_waiting_request_says_who_asked_why_and_for_what()
    {
        // [SCENARIO] RV1
        await using var world = await StartAsync();
        var letter = Letter();
        var approval = Ask(world, AgentForMari(), letter);
        world.Clock.Now = Asked.AddHours(3);
        var log = world.Kernel.Log.Count;

        var body = await ReadAsync(world, approval);

        Assert.Equal(approval.ToString("D"), Str(body["id"]));
        Assert.Equal("pending", Str(body["status"]));
        AssertLabels("Record letter", "Salvesta kiri", body["labels"]);
        Assert.Equal(Asked, DateTimeOffset.Parse(Str(body["openedAt"]), CultureInfo.InvariantCulture));
        AssertActor("agent", Agent.Id, body["requestedBy"]);
        AssertActor("person", Mari, body["onBehalfOf"]);
        Assert.False(Bool(body["own"]));

        var step = Obj(Assert.Single(Arr(body["steps"])));
        Assert.Equal(["command", "commandId", "input", "labels", "partnerModule", "redacted", "withheld", "withheldReason"], Keys(step));
        Assert.Equal(("letters.record", letter.CommandId.ToString("D")), (Str(step["command"]), Str(step["commandId"])));
        AssertLabels("Record letter", "Salvesta kiri", step["labels"]);
        Assert.False(Bool(step["withheld"]));
        Assert.Null(step["redacted"]);
        var stored = JsonSerializer.SerializeToNode(((ApprovalState)world.Kernel.Load(Approvals.Stream(FakeCallerContext.Company, approval)).State!).Steps[0].Input);
        Assert.True(JsonNode.DeepEquals(stored, step["input"]), $"The input as stored: {stored}; got {step["input"]}");
        Assert.Equal("SECRET-TEXT", Str(Obj(step["input"])["text"]));

        var policy = Obj(body["policy"]);
        Assert.Equal(["consequenceClass", "followUp", "policyVersion", "rule"], Keys(policy));
        Assert.Equal(("agent-letters", 1L, false), (Str(policy["rule"]), policy["policyVersion"]!.GetValue<long>(), Bool(policy["consequenceClass"])));
        Assert.Null(policy["followUp"]);

        Assert.Equal(Reason, Str(body["reason"]));
        var source = Obj(Assert.Single(Arr(body["sources"])));
        Assert.Equal(["id", "kind", "label"], Keys(source));
        Assert.Equal(("file", "file-1", SourceLabel), (Str(source["kind"]), Str(source["id"]), Str(source["label"])));
        Assert.False(Bool(body["vouched"]));
        Assert.Empty(Arr(body["followUps"]));
        Assert.All(new[] { "decidedBy", "rejectionReason", "note" }, m => Assert.True(body.ContainsKey(m) && body[m] is null, m));

        // Exactly the table's members: never the asker's scopes, the facts or whether they had just signed in.
        Assert.Equal(Members.Order(StringComparer.Ordinal), Keys(body));
        Assert.Equal(log, world.Kernel.Log.Count);
    }

    [Fact]
    public async Task RV1_the_title_counts_the_commands_after_the_first_and_the_steps_keep_their_order()
    {
        // [SCENARIO] The member `labels`: the first command's label, then "+ n more" / "+ veel n".
        await using var world = await StartAsync();
        var approval = Ask(world, AgentForMari(), new Deposit(Guid.NewGuid(), "A-1", 25.00m), Letter(), Letter() with { LetterNo = "L-2" });

        var body = await ReadAsync(world, approval);

        AssertLabels("Deposit + 2 more", "Sissemakse + veel 2", body["labels"]);
        Assert.Equal(["toy.deposit", "letters.record", "letters.record"], Arr(body["steps"]).Select(s => Str(Obj(s)["command"])));
        Assert.Equal(["L-1", "L-2"], Arr(body["steps"]).Skip(1).Select(s => Str(Obj(Obj(s)["input"])["letterNo"])));
    }

    [Fact]
    public async Task RV1_a_request_without_a_reason_sources_or_somebody_behind_it_has_null_and_an_empty_list()
    {
        await using var world = await StartAsync(new PolicyRule("people", ActorKind.Person, "letters.*", AutonomyLevel.ApprovalRequired));
        var approval = Ask(world, PersonContext(Mari, Asked) with { Provenance = null }, Letter());

        var body = await ReadAsync(world, approval);

        AssertActor("person", Mari, body["requestedBy"]);
        Assert.True(body.ContainsKey("onBehalfOf") && body["onBehalfOf"] is null);
        Assert.True(body.ContainsKey("reason") && body["reason"] is null);
        Assert.Empty(Arr(body["sources"]));
        Assert.False(Bool(body["vouched"]));
    }

    // ==== RV2 =================================================================================================================

    [Fact]
    public async Task RV2_the_person_an_agent_asked_for_and_the_asker_themself_own_the_request()
    {
        // [SCENARIO] RV2, the person's half: Mari's own request is no less readable to her.
        await using var world = await StartAsync(new PolicyRule("people", ActorKind.Person, "letters.*", AutonomyLevel.ApprovalRequired));
        var byAgent = Ask(world, AgentForMari(), Letter());
        var byMari = Ask(world, PersonContext(Mari, Asked), Letter() with { LetterNo = "L-2" });

        world.Reader = AsPerson(Mari, world);
        foreach (var approval in new[] { byAgent, byMari })
        {
            var body = await ReadAsync(world, approval);
            Assert.True(Bool(body["own"]));
            Assert.Equal("SECRET-TEXT", Str(Obj(Obj(Arr(body["steps"])[0])["input"])["text"]));
        }

        world.Reader = AsPerson(Peeter, world);
        Assert.False(Bool((await ReadAsync(world, byMari))["own"]));
    }

    [Fact]
    public async Task RV2_an_agent_sees_its_own_request_without_any_text_from_outside_and_is_told_what_is_hidden()
    {
        // [SCENARIO] RV2, the agent's half.
        await using var world = await StartAsync();
        var approval = Ask(world, AgentForMari(), Letter(), new Deposit(Guid.NewGuid(), "A-1", 25.00m));
        world.Reader = AsAgent();

        var body = await ReadOverMcpAsync(world, approval);

        Assert.True(Bool(body["own"]));
        Assert.Null(body["reason"]);
        var source = Obj(Assert.Single(Arr(body["sources"])));
        Assert.Equal(("file", "file-1"), (Str(source["kind"]), Str(source["id"])));
        Assert.Null(source["label"]);

        var letter = Obj(Arr(body["steps"])[0]);
        var input = Obj(letter["input"]);
        Assert.False(Bool(letter["withheld"]));
        Assert.Equal("L-1", Str(input["letterNo"]));
        Assert.True(input.ContainsKey("text") && input["text"] is null);
        Assert.Equal([2, 3], Arr(input["lines"]).Select(l => Obj(l)["pages"]!.GetValue<int>()));
        Assert.All(Arr(input["lines"]), l => Assert.Null(Obj(l)["description"]));
        Assert.Equal(["lines[].description", "text"], Strings(letter["redacted"]).Order(StringComparer.Ordinal));

        // A step with nothing to hide says so, and the answer names what it hid outside the steps.
        Assert.Null(Obj(Arr(body["steps"])[1])["redacted"]);
        Assert.Contains("reason", Strings(body["redacted"]));
        Assert.Contains("sources[].label", Strings(body["redacted"]));
        Assert.DoesNotContain("SECRET", body.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RV2_a_person_s_own_token_over_MCP_is_redacted_like_an_agent_s_and_an_agent_over_REST_too()
    {
        // [SCENARIO] agent-redaction decision 1: only a person on REST sees text from outside.
        await using var world = await StartAsync();
        var approval = Ask(world, AgentForMari(), Letter());

        world.Reader = AsPerson(Peeter, world);
        var overMcp = await ReadOverMcpAsync(world, approval);
        world.Reader = AsAgent();
        var agentOverRest = await ReadAsync(world, approval);

        Assert.False(Bool(overMcp["own"]));
        Assert.All(new[] { overMcp, agentOverRest }, body =>
        {
            Assert.DoesNotContain("SECRET", body.ToJsonString(), StringComparison.Ordinal);
            Assert.NotEmpty(Strings(Obj(Arr(body["steps"])[0])["redacted"]));
        });
    }

    // ==== RV3 (401, 400 and 403 are host tests) ==========================================================================================

    [Fact]
    public async Task RV3_an_unknown_id_a_malformed_one_and_another_company_s_are_the_same_404()
    {
        // [SCENARIO] RV3: nothing tells a request of another company from one that never was.
        await using var world = await StartAsync();
        var approval = Ask(world, AgentForMari(), Letter()).ToString("D");

        var unknown = await GetAsync(world, "/approvals/" + Guid.NewGuid().ToString("D"));
        var malformed = await GetAsync(world, "/approvals/abc");
        world.Reader = AsPerson(Peeter, world, OtherCompany);
        var elsewhere = await GetAsync(world, "/approvals/" + approval);

        Assert.Equal(HttpStatusCode.NotFound, unknown.Status);
        var error = Assert.Single(JsonSerializer.Deserialize<ErrorResponse>(unknown.Text, ContractJson.Options)!.Errors);
        Assert.Equal((ApprovalErrorCodes.NotFound, "approvalId"), (error.Code, error.Field));
        Assert.Equal(unknown, malformed);
        Assert.Equal(unknown, elsewhere);
    }

    // ==== RV4 =================================================================================================================

    [Fact]
    public async Task RV4_an_answered_request_says_who_answered_and_how()
    {
        // [SCENARIO] RV4
        await using var world = await StartAsync();
        var approved = Ask(world, AgentForMari(), Letter());
        var rejected = Ask(world, AgentForMari(), Letter() with { LetterNo = "L-2" });
        world.Clock.Now = Asked.AddHours(1);
        var peeter = PersonContext(Peeter, world.Clock.Now);
        Assert.True(world.Kernel.Execute(peeter, CommandPlan.Of(new ApproveApproval(Guid.NewGuid(), approved))).Committed);
        Assert.True(world.Kernel.Execute(peeter, CommandPlan.Of(new RejectApproval(Guid.NewGuid(), rejected, RejectionReason.Duplicate, "See SI-7"))).Committed);

        var yes = await ReadAsync(world, approved);
        var no = await ReadAsync(world, rejected);

        Assert.Equal("approved", Str(yes["status"]));
        AssertActor("person", Peeter, yes["decidedBy"]);
        Assert.Null(yes["rejectionReason"]);
        Assert.Null(yes["note"]);
        Assert.Equal(("rejected", "duplicate", "See SI-7"), (Str(no["status"]), Str(no["rejectionReason"]), Str(no["note"])));
        AssertActor("person", Peeter, no["decidedBy"]);

        // Still when it was asked for, not when it was answered; and what was asked can still be read.
        Assert.All(new[] { yes, no }, b => Assert.Equal(Asked, DateTimeOffset.Parse(Str(b["openedAt"]), CultureInfo.InvariantCulture)));
        Assert.Equal("L-2", Str(Obj(Obj(Arr(no["steps"])[0])["input"])["letterNo"]));
    }

    // ==== RV5 =================================================================================================================

    private static ProposedStep Stored(Command command) =>
        new(ContractNameAttribute.Of(command.GetType())!, JsonSerializer.SerializeToElement(command, command.GetType(), ContractJson.Options));

    /// <summary>A stored request with commands and commands that run along, of which some need <c>identity.admin</c>.</summary>
    private static Guid GivenStored(World world, ProposedStep[] steps, ProposedStep[]? followUps, PolicyFollowUp? cause = null)
    {
        var id = Guid.NewGuid();
        world.Kernel.Seed(
            Approvals.Stream(FakeCallerContext.Company, id),
            new ApprovalRequested(
                id, Guid.NewGuid(), steps, Agent, new Actor(Mari, ActorKind.Person), null, new Provenance(Reason),
                new PolicyDecision(AutonomyLevel.ApprovalRequired, "agent-letters", 1, false, id, null) { FollowUp = cause },
                ["SECRET-SCOPE"], null, followUps, []));
        return id;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RV5_the_input_of_an_identity_or_personal_data_command_is_withheld_without_identity_admin(bool admin)
    {
        // [SCENARIO] RV5, in the steps and among what runs along.
        await using var world = await StartAsync();
        ProposedStep[] mixed = [Stored(Letter()), Stored(new ToyInvite(Guid.NewGuid(), "kati@example.com")), Stored(new ToyErase(Guid.NewGuid(), "subject-12"))];
        var approval = GivenStored(world, mixed, mixed);
        world.Reader = AsPerson(Peeter, world, null, admin ? ["approval.decide", "identity.admin"] : ["approval.decide"]);

        var body = await ReadAsync(world, approval);

        foreach (var list in new[] { Arr(body["steps"]), Arr(body["followUps"]) })
        {
            var items = list.Select(Obj).ToArray();
            Assert.Equal(["letters.record", "identity.toy-invite", "person-data.toy-erase"], items.Select(i => Str(i["command"])));
            AssertLabels("Toy invite", "Mängukutse", items[1]["labels"]);
            AssertLabels("Toy erase", "Mängukustutus", items[2]["labels"]);
            Assert.Equal([false, !admin, !admin], items.Select(i => Bool(i["withheld"])));
            Assert.Equal("SECRET-TEXT", Str(Obj(items[0]["input"])["text"]));
            if (admin)
            {
                Assert.Equal(("kati@example.com", "subject-12"), (Str(Obj(items[1]["input"])["email"]), Str(Obj(items[2]["input"])["subject"])));
            }
            else
            {
                Assert.All(items.Skip(1), i => Assert.True(i.ContainsKey("input") && i["input"] is null));
            }
        }

        Assert.Equal(["command", "input", "labels", "partnerModule", "redacted", "withheld", "withheldReason"], Keys(Arr(body["followUps"])[0]));
        Assert.Equal(admin, body.ToJsonString().Contains("kati@", StringComparison.Ordinal));
        Assert.Equal(admin, body.ToJsonString().Contains("subject-12", StringComparison.Ordinal));
        Assert.DoesNotContain("SECRET-SCOPE", body.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RV5_an_agent_without_identity_admin_gets_no_withheld_input_and_no_text_of_what_runs_along()
    {
        await using var world = await StartAsync();
        var approval = GivenStored(world, [Stored(new ToyInvite(Guid.NewGuid(), "kati@example.com"))], [Stored(Letter())]);
        world.Reader = AsAgent();

        var body = await ReadOverMcpAsync(world, approval);

        Assert.True(Bool(Obj(Arr(body["steps"])[0])["withheld"]));
        var along = Obj(Assert.Single(Arr(body["followUps"])));
        Assert.Equal(["lines[].description", "text"], Strings(along["redacted"]).Order(StringComparer.Ordinal));
        Assert.DoesNotContain("SECRET", body.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("kati@", body.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_runs_along_is_null_when_it_was_not_recorded_and_the_policy_names_the_one_that_held_the_request()
    {
        // The members followUps ("null when it was not recorded", never "nothing runs along") and policy.followUp.
        await using var world = await StartAsync();
        var letter = Letter();
        var cause = new PolicyFollowUp("letters.record", letter.CommandId, "toy.deposit");
        var old = GivenStored(world, [Stored(letter)], null);
        var held = GivenStored(world, [Stored(new Deposit(Guid.NewGuid(), "A-1", 1m))], [Stored(letter)], cause);

        var before = await ReadAsync(world, old);
        var followUp = Obj(Obj((await ReadAsync(world, held))["policy"])["followUp"]);

        Assert.True(before.ContainsKey("followUps") && before["followUps"] is null);
        Assert.Equal((cause.Command, cause.CommandId.ToString("D"), cause.FollowUpOf), (Str(followUp["command"]), Str(followUp["commandId"]), Str(followUp["followUpOf"])));
    }

    // ==== RV6 =================================================================================================================

    [Fact]
    public async Task RV6_the_queue_says_what_each_item_is_and_its_title_in_both_languages()
    {
        // [SCENARIO] RV6: newest first, every other member as before.
        await using var world = await StartAsync(new PolicyRule("accounts", ActorKind.Agent, "toy.open-account", AutonomyLevel.AutoRunWithNotice), new PolicyRule("notices", ActorKind.Agent, "toy.issue-invoice", AutonomyLevel.AutoRunWithNotice));
        var approval = Ask(world, AgentForMari(), Letter(), new Deposit(Guid.NewGuid(), "A-1", 1m));
        world.Clock.Now = Asked.AddMinutes(1);
        var ran = world.Kernel.Execute(AgentForMari(), CommandPlan.Of(new IssueInvoice(Guid.NewGuid(), "A-1", new DateOnly(2026, 12, 22), [new InvoiceLine("Consulting", 1m, 10m)])));
        Assert.True(ran.Committed, KernelJson.Canonical(ran.Errors));

        var (status, text) = await GetAsync(world, "/queue");

        Assert.True(status == HttpStatusCode.OK, text);
        var items = Arr(JsonNode.Parse(text)).Select(Obj).ToArray();
        Assert.Equal(["notice", "approval", "problem"], items.Select(i => Str(i["kind"])));
        AssertLabels("Issue invoice", "Arve väljastamine", items[0]["labels"]);
        AssertLabels("Record letter + 1 more", "Salvesta kiri + veel 1", items[1]["labels"]);
        Assert.True(items[2].ContainsKey("labels") && items[2]["labels"] is null);

        Assert.Equal([ran.Policy!.NoticeId!.Value.ToString("D"), approval.ToString("D"), "schedule:rates"], items.Select(i => Str(i["id"])));
        Assert.Equal(["notice", "waiting", "waiting"], items.Select(i => Str(i["status"])));
        Assert.Equal(["Issue invoice", "Record letter + 1 more", "Schedule Rates did not run: The source is down."], items.Select(i => Str(i["title"])));
        Assert.Equal(["toy.issue-invoice", "letters.record", "schedule.update"], items.Select(i => Str(i["command"])));
        Assert.Equal([Asked.AddMinutes(1), Asked, Asked.AddHours(-1)], items.Select(i => DateTimeOffset.Parse(Str(i["createdAt"]), CultureInfo.InvariantCulture)));
        Assert.Equal(["agent", "agent", "system"], items.Select(i => Str(Obj(i["actor"])["kind"])));
        Assert.All(items, i => Assert.Equal(["actor", "command", "createdAt", "id", "kind", "labels", "status", "title"], Keys(i)));
    }

    // ==== RV7 =================================================================================================================

    [Fact]
    public async Task RV7_over_MCP_an_agent_answers_no_request_and_a_person_s_own_token_does()
    {
        // [SCENARIO] RV7
        await using var world = await StartAsync();
        var first = Ask(world, AgentForMari(), Letter());
        var second = Ask(world, AgentForMari(), Letter() with { LetterNo = "L-2" });
        ApprovalStatus Status(Guid id) => ((ApprovalState)world.Kernel.Load(Approvals.Stream(FakeCallerContext.Company, id)).State!).Status;
        JsonObject Approve(Guid id) => new() { ["commandId"] = Guid.NewGuid(), ["approvalId"] = id };
        JsonObject Reject(Guid id) => new() { ["commandId"] = Guid.NewGuid(), ["approvalId"] = id, ["reason"] = "duplicate" };

        world.Reader = AsAgent();
        await using (var mcp = await McpTestClient.ConnectAsync(world.App))
        {
            var log = world.Kernel.Log.Count;
            foreach (var (tool, arguments) in new (string, JsonObject)[]
            {
                ("approval_approve", Approve(first)),
                ("approval_reject", Reject(second)),
                ("simulate", Payloads.Plan(Payloads.Step("approval.approve", Approve(first)))),
                ("execute_plan", Payloads.Plan(Payloads.Step("approval.approve", Approve(first)))),
            })
            {
                var refused = await mcp.CallAsync(tool, Payloads.Because(arguments));
                Assert.True(refused.IsError == true, $"{tool}: {McpTestClient.Text(refused)}");
                Assert.Contains(ApprovalErrorCodes.PersonRequired, ErrorCodes(McpTestClient.Structured(refused)));
            }

            Assert.Equal(log, world.Kernel.Log.Count);
            Assert.Equal((ApprovalStatus.Pending, ApprovalStatus.Pending), (Status(first), Status(second)));

            var names = (await mcp.ListToolsAsync()).Select(t => t.Name).ToArray();
            Assert.All(new[] { "get_approval", "approval_approve", "approval_reject" }, n => Assert.Contains(n, names));
        }

        world.Reader = AsPerson(Peeter, world);
        await using (var mcp = await McpTestClient.ConnectAsync(world.App))
        {
            var approved = await mcp.CallAsync("approval_approve", Approve(first));
            var rejected = await mcp.CallAsync("approval_reject", Reject(second));

            Assert.True(McpTestClient.Result(approved).Committed, McpTestClient.Text(approved));
            Assert.True(McpTestClient.Result(rejected).Committed, McpTestClient.Text(rejected));
        }

        Assert.Equal((ApprovalStatus.Approved, ApprovalStatus.Rejected), (Status(first), Status(second)));
        Assert.Equal(1, world.Kernel.Log.Count(e => e.ContractName == "letters.recorded"));
    }
}

/// <summary>Spec docs/specs/approval-review-card.md RV8 (#116, A1) on the shipped catalogue. No host.</summary>
public sealed class ApprovalReadContractTests
{
    private static readonly Lazy<ContractSet> Shipped = new(() => ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules())));

    [Fact]
    public void RV8_the_route_and_its_refusals_are_in_OpenApi_and_its_tool_among_the_tools()
    {
        // [SCENARIO] RV8
        var operation = Obj(Obj(Obj(Shipped.Value.ToOpenApi()["paths"])["/approvals/{approvalId}"])["get"]);

        Assert.Equal("get_approval", Str(operation["operationId"]));
        Assert.Equal(["200", "400", "401", "403", "404", "503"], Keys(operation["responses"]));
        Assert.Contains("approval.not-found", operation["responses"]!["404"]!.ToJsonString(), StringComparison.Ordinal);
        Assert.EndsWith("/ApprovalResponse", Str(operation["responses"]!["200"]!["content"]!["application/json"]!["schema"]!["$ref"]), StringComparison.Ordinal);

        var tool = Obj(Assert.Single(Arr(Shipped.Value.ToMcpTools()["tools"]), t => Str(Obj(t)["name"]) == "get_approval"));
        Assert.Equal(["approvalId"], Keys(Obj(tool["inputSchema"])["properties"]));
        Assert.Equal(["approvalId"], Strings(Obj(tool["inputSchema"])["required"]));
        Assert.True(Bool(Obj(tool["annotations"])["readOnlyHint"]));
    }

    [Fact]
    public void RV8_the_UI_metadata_names_each_rejection_reason_in_both_languages()
    {
        // [SCENARIO] RV8: the table under "Texts". Labelled options are { value, label }, as elsewhere in the UI metadata.
        var reject = Obj(Assert.Single(Arr(Shipped.Value.ToUiMetadata()["commands"]), c => Str(Obj(c)["name"]) == "approval.reject"));
        var reason = Obj(Assert.Single(Arr(reject["fields"]), f => Str(Obj(f)["path"]) == "reason"));

        var options = Arr(reason["options"]).Select(o => o is JsonObject labelled
            ? (Str(labelled["value"]), Str(Obj(labelled["label"])["en"]), Str(Obj(labelled["label"])["et"]))
            : (Str(o), "", "")).ToArray();

        Assert.Equal(
            [
                ("incorrect", "It is wrong", "See on vale"),
                ("duplicate", "It was already done", "See on juba tehtud"),
                ("not-needed", "It is not needed", "Seda pole vaja"),
                ("suspicious", "It looks suspicious", "See tundub kahtlane"),
                ("other", "Another reason", "Muu põhjus"),
            ],
            options);
    }
}

[ContractName("letters.record")]
[Label("en", "Record letter"), Label("et", "Salvesta kiri")]
public sealed record RecordLetter(
    Guid CommandId,
    [Label("en", "Letter no."), Label("et", "Kirja nr")] string LetterNo,
    [Label("en", "Text"), Label("et", "Tekst"), UntrustedText("a test: outside text")] string? Text,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<LetterLine> Lines) : Command(CommandId);

public sealed record LetterLine(
    [Label("en", "Pages"), Label("et", "Lehti")] int Pages,
    [Label("en", "Description"), Label("et", "Kirjeldus"), UntrustedText("a test: outside text")] string? Description);

[ContractName("identity.toy-invite")]
[Label("en", "Toy invite"), Label("et", "Mängukutse")]
public sealed record ToyInvite(Guid CommandId, [Label("en", "Email"), Label("et", "E-post")] string Email) : Command(CommandId);

[ContractName("person-data.toy-erase")]
[Label("en", "Toy erase"), Label("et", "Mängukustutus")]
public sealed record ToyErase(Guid CommandId, [Label("en", "Subject"), Label("et", "Isik")] string Subject) : Command(CommandId);

[ContractName("letters.recorded")]
[Label("en", "Letter recorded"), Label("et", "Kiri salvestatud")]
public sealed record LetterRecorded(string LetterNo) : Event;

/// <summary>A letter whose text comes from outside, and commands whose names say that they need <c>identity.admin</c>.</summary>
public sealed class LettersModule : IModule
{
    public string Name => "letters";

    public void Register(IModuleBuilder builder) => builder
        .Event<LetterRecorded>()
        .Projection<LetterRecorded>("letters.letter", (_, e) => e as LetterRecorded)
        .Handle<RecordLetter>((c, _) => Decision.Emit(StreamId.For("letters.letter", c.LetterNo), new LetterRecorded(c.LetterNo)))
        .Handle<ToyInvite>((_, _) => Decision.None)
        .Handle<ToyErase>((_, _) => Decision.None);
}
