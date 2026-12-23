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
/// Spec docs/specs/approval-review-card.md, increment A1, the errata RVA7 to RVA9 (#116), written with the implementation:
/// what a request is called when its command has no label in a language, and what is shown of a command that has no .NET
/// type (a partner module's, or one whose module is gone). A person reads over REST, their agent over MCP. No Docker.
/// </summary>
public sealed class ApprovalLabelTests
{
    private static readonly DateTimeOffset Asked = new(2026, 12, 22, 8, 12, 0, TimeSpan.Zero);

    private static readonly Actor Agent = new("agent-7", ActorKind.Agent);

    /// <summary>A host whose policy holds everything an agent asks for, and everybody may read everything unless <paramref name="reads"/> says otherwise.</summary>
    private static async Task<(WebApplication App, InMemoryKernel Kernel)> StartAsync(IReadAccessPolicy? reads = null)
    {
        IModule[] modules = [new ToyModule(), new PolicyModule(), new PlainModule(), new AcmeModule()];
        var kernel = new InMemoryKernel(ModuleCatalog.Build(modules), new ScheduleQueueWorld.ManualTime(Asked));
        var owner = new CommandContext(
            FakeCallerContext.Tenant, FakeCallerContext.Company, new Actor("owner", ActorKind.Person), Provenance: new Provenance("test"), SignedInAt: Asked);
        var saved = kernel.Execute(owner, CommandPlan.Of(new UpdatePolicy(Guid.NewGuid(), [new("agents-wait", ActorKind.Agent, "*", AutonomyLevel.ApprovalRequired)])));
        Assert.True(saved.Committed, KernelJson.Canonical(saved.Errors));

        var builder = NewDayHost.CreateBuilder(["--environment=Testing"], modules);
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IKernel>(kernel);
        builder.Services.AddSingleton<ICallerContext>(FakeCallerContext.AgentForPerson());
        if (reads is not null)
        {
            builder.Services.AddSingleton(reads);
        }

        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        return (app, kernel);
    }

    private static Guid Ask(InMemoryKernel kernel, params Command[] commands)
    {
        var asked = kernel.Execute(
            new CommandContext(FakeCallerContext.Tenant, FakeCallerContext.Company, Agent, Provenance: new Provenance("test")), new CommandPlan(Guid.NewGuid(), commands));
        return asked.Policy?.ApprovalId ?? throw new InvalidOperationException("Given: the plan must wait for approval; got " + KernelJson.Canonical(asked.Errors));
    }

    private static PartnerCommand Partner(string name, Guid? id = null)
    {
        var commandId = id ?? Guid.NewGuid();
        return new PartnerCommand(commandId, name, JsonSerializer.SerializeToElement(new { commandId, itemNo = "SECRET-ITEM" }));
    }

    private static async Task<JsonNode?> GetAsync(WebApplication app, string path)
    {
        using var client = app.GetTestClient();
        using var response = await client.GetAsync(new Uri(path, UriKind.Relative), Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {text}");
        return JsonNode.Parse(text);
    }

    private static async Task<JsonObject> OverMcpAsync(WebApplication app, Guid approval)
    {
        await using var mcp = await McpTestClient.ConnectAsync(app);
        var result = await mcp.CallAsync("get_approval", new JsonObject { ["approvalId"] = approval.ToString("D") });
        Assert.False(result.IsError == true, McpTestClient.Text(result));
        return McpTestClient.Structured(result);
    }

    private static (string En, string Et) Labels(JsonNode? labels) => (Str(Obj(labels)["en"]), Str(Obj(labels)["et"]));

    [Fact]
    public async Task RVA7_a_command_without_a_label_in_a_language_has_its_contract_name_there()
    {
        // [SCENARIO] RVA7: the request, its command and the queue's item say the same, and the queue's title is the English one.
        var (app, kernel) = await StartAsync();
        await using var host = app;
        (Command[] Commands, string En, string Et)[] requests =
        [
            ([new OpenAccount(Guid.NewGuid(), "A-2", "Bob", AccountKind.Current)], "toy.open-account", "Ava konto"),
            ([new EnglishOnly(Guid.NewGuid())], "English only", "plain.english-only"),
            ([new WithoutLabels(Guid.NewGuid())], "plain.without-labels", "plain.without-labels"),
            ([Partner("acme.inspect")], "Inspect", "Kontrolli"),
            ([Partner("acme.count")], "Count", "acme.count"),
            ([new WithoutLabels(Guid.NewGuid()), new EnglishOnly(Guid.NewGuid())], "plain.without-labels + 1 more", "plain.without-labels + veel 1"),
        ];

        foreach (var (commands, en, et) in requests)
        {
            var id = Ask(kernel, commands).ToString("D");

            var request = Obj(await GetAsync(app, "/approvals/" + id));
            var item = Obj(Assert.Single(Arr(await GetAsync(app, "/queue")), i => Str(Obj(i)["id"]) == id));

            Assert.Equal((en, et), Labels(request["labels"]));
            Assert.Equal((en, et), Labels(item["labels"]));
            Assert.Equal(en, Str(item["title"]));
            if (commands.Length == 1)
            {
                Assert.Equal((en, et), Labels(Obj(Assert.Single(Arr(request["steps"])))["labels"]));
            }
        }
    }

    [Fact]
    public async Task RVA8_RVA9_a_partner_modules_command_is_shown_to_a_person_as_its_contract_has_it_and_withheld_from_an_agent()
    {
        // [SCENARIO] RVA9 for the person: what was sent, not the kernel's envelope. RVA8 for the agent.
        var (app, kernel) = await StartAsync();
        await using var host = app;
        var command = Partner("acme.inspect");
        var approval = Ask(kernel, command);

        var shown = Obj(Assert.Single(Arr(Obj(await GetAsync(app, "/approvals/" + approval.ToString("D")))["steps"])));
        var toAgent = await OverMcpAsync(app, approval);

        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(command.Payload.GetRawText()), shown["input"]), shown.ToJsonString());
        Assert.Equal((command.CommandId.ToString("D"), false), (Str(shown["commandId"]), Bool(shown["withheld"])));
        Assert.True(shown.ContainsKey("withheldReason") && shown["withheldReason"] is null, shown.ToJsonString());

        var step = Obj(Assert.Single(Arr(toAgent["steps"])));
        Assert.Equal((command.CommandId.ToString("D"), true, "outside-text-unknown"), (Str(step["commandId"]), Bool(step["withheld"]), Str(step["withheldReason"])));
        Assert.True(step.ContainsKey("input") && step["input"] is null && step["redacted"] is null, step.ToJsonString());
        Assert.DoesNotContain("SECRET", toAgent.ToJsonString(), StringComparison.Ordinal);

        // Both are told what it is called and whose it is.
        Assert.All(new[] { shown, step }, s => Assert.Equal(("acme.inspect", "acme"), (Str(s["command"]), Str(s["partnerModule"]))));
    }

    [Fact]
    public async Task RVA9_a_command_of_the_product_names_no_partner_module()
    {
        // [SCENARIO] RVA9: beside one that does, in the same request.
        var (app, kernel) = await StartAsync();
        await using var host = app;
        var approval = Ask(kernel, new EnglishOnly(Guid.NewGuid()), Partner("acme.count"));

        var steps = Arr(Obj(await GetAsync(app, "/approvals/" + approval.ToString("D")))["steps"]).Select(Obj).ToArray();

        Assert.True(steps[0].ContainsKey("partnerModule") && steps[0]["partnerModule"] is null, steps[0].ToJsonString());
        Assert.Equal("acme", Str(steps[1]["partnerModule"]));
    }

    [Fact]
    public async Task RVA8_a_command_the_reader_has_no_right_to_says_so_also_when_nobody_knows_its_texts()
    {
        // [SCENARIO] RVA8: both reasons apply to the agent, and the missing right is the one that is told.
        var (app, kernel) = await StartAsync(new NotReadable("acme.inspect"));
        await using var host = app;
        var approval = Ask(kernel, Partner("acme.inspect"), Partner("acme.count"));

        var toAgent = Arr((await OverMcpAsync(app, approval))["steps"]).Select(Obj);
        var toPerson = Arr(Obj(await GetAsync(app, "/approvals/" + approval.ToString("D")))["steps"]).Select(Obj);

        Assert.Equal(["not-permitted", "outside-text-unknown"], toAgent.Select(s => Str(s["withheldReason"])));
        Assert.Equal([true, false], toPerson.Select(s => Bool(s["withheld"])));
        Assert.Equal("not-permitted", Str(toPerson.First()["withheldReason"]));
    }

    /// <summary>Lets nobody read a request that carries the command.</summary>
    private sealed class NotReadable(string command) : IReadAccessPolicy
    {
        public TypedError? CheckRead(Caller caller) => null;

        public TypedError? CheckContents(Caller caller, StreamId record, IReadOnlyCollection<object> states) =>
            states.Any(s => CarriedCommands.Of(s)!.Contains(command)) ? new TypedError("test.not-readable", "Not for this reader.") : null;
    }

    /// <summary>A request with these commands as they were stored, and the same running along.</summary>
    private static Guid GivenStored(InMemoryKernel kernel, params ProposedStep[] steps)
    {
        var approval = Guid.NewGuid();
        kernel.Seed(
            Approvals.Stream(FakeCallerContext.Company, approval),
            new ApprovalRequested(
                approval, Guid.NewGuid(), steps, Agent, null, null, new Provenance("test"),
                new PolicyDecision(AutonomyLevel.ApprovalRequired, "agents-wait", 1, false, approval, null), null, null, steps, []));
        return approval;
    }

    [Fact]
    public async Task RVA8_RVA9_a_stored_command_of_a_module_that_is_gone_is_withheld_from_an_agent_and_shown_to_a_person_as_it_was_sent()
    {
        // [SCENARIO] RVA8, and RVA9 after the module: the envelope the kernel stored names the command, so it tells what was sent. Such a
        // request has no row in this queue either, so nobody knows when it was asked for: openedAt null.
        var (app, kernel) = await StartAsync();
        await using var host = app;
        var command = Partner("gone.send");
        var approval = GivenStored(kernel, new ProposedStep("gone.send", JsonSerializer.SerializeToElement(command, KernelJson.Options)));

        var toPerson = Obj(await GetAsync(app, "/approvals/" + approval.ToString("D")));
        var toAgent = await OverMcpAsync(app, approval);

        Assert.Equal(("gone.send", "gone.send"), Labels(toPerson["labels"]));
        Assert.True(toPerson.ContainsKey("openedAt") && toPerson["openedAt"] is null, toPerson.ToJsonString());
        Assert.All(new[] { toPerson, toAgent }, b => Assert.Equal(command.CommandId.ToString("D"), Str(Obj(Arr(b["steps"])[0])["commandId"])));
        foreach (var list in new[] { "steps", "followUps" })
        {
            var shown = Obj(Assert.Single(Arr(toPerson[list])));
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(command.Payload.GetRawText()), shown["input"]), shown.ToJsonString());
            Assert.False(Bool(shown["withheld"]));
            var hidden = Obj(Assert.Single(Arr(toAgent[list])));
            Assert.True(hidden["input"] is null && hidden["redacted"] is null && Bool(hidden["withheld"]), hidden.ToJsonString());
            Assert.Equal("outside-text-unknown", Str(hidden["withheldReason"]));
            Assert.All(new[] { shown, hidden }, s => Assert.True(s.ContainsKey("partnerModule") && s["partnerModule"] is null, s.ToJsonString()));
        }

        Assert.DoesNotContain("SECRET", toAgent.ToJsonString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"commandId":"00000000-0000-4000-8000-000000000116","contractName":"acme.other","payload":{"itemNo":"I-1"}}""", true)]
    [InlineData("""{"commandId":"00000000-0000-4000-8000-000000000116","contractName":"NAME","payload":"I-1"}""", true)]
    [InlineData("""{"commandId":"00000000-0000-4000-8000-000000000116","contractName":"NAME"}""", true)]
    [InlineData("""{"commandId":"00000000-0000-4000-8000-000000000116","itemNo":"I-1"}""", true)]
    [InlineData("""{"commandId":"not-an-id","contractName":7,"payload":{"itemNo":"I-1"}}""", false)]
    [InlineData("""{"commandId":"not-an-id","contractName":{"a":1},"payload":[]}""", false)]
    [InlineData("""{"itemNo":"I-1"}""", false)]
    public async Task RVA9_what_is_no_envelope_of_the_command_is_shown_to_a_person_as_it_was_stored(string input, bool hasId)
    {
        // [SCENARIO] RVA9: every object can be read, for a module that is installed and for one that is gone. The kernel stores nothing
        // else: its queue reads the command id of each step.
        var (app, kernel) = await StartAsync();
        await using var host = app;
        string[] names = ["acme.inspect", "gone.send"];
        ProposedStep[] steps = [.. names.Select(n => new ProposedStep(n, JsonElement.Parse(input.Replace("NAME", n, StringComparison.Ordinal))))];

        var body = Obj(await GetAsync(app, "/approvals/" + GivenStored(kernel, steps).ToString("D")));

        foreach (var list in new[] { "steps", "followUps" })
        {
            var shown = Arr(body[list]).Select(Obj).ToArray();
            Assert.Equal(names, shown.Select(s => Str(s["command"])));
            Assert.All(shown.Zip(steps), s =>
            {
                Assert.True(JsonNode.DeepEquals(JsonNode.Parse(s.Second.Input.GetRawText()), s.First["input"]), s.First.ToJsonString());
                Assert.False(Bool(s.First["withheld"]));
            });
        }

        Assert.All(Arr(body["steps"]).Select(Obj), s => Assert.Equal(hasId ? "00000000-0000-4000-8000-000000000116" : null, (string?)s["commandId"]));
    }
}

[ContractName("plain.english-only")]
[Label("en", "English only")]
public sealed record EnglishOnly(Guid CommandId) : Command(CommandId);

[ContractName("plain.without-labels")]
public sealed record WithoutLabels(Guid CommandId) : Command(CommandId);

/// <summary>Commands without a label in one language, or in any.</summary>
public sealed class PlainModule : IModule
{
    public string Name => "plain";

    public void Register(IModuleBuilder builder) => builder
        .Handle<EnglishOnly>((_, _) => Decision.None)
        .Handle<WithoutLabels>((_, _) => Decision.None);
}

/// <summary>A partner module's commands, as its manifest declares them: one with a label in both languages, one with the English one only.</summary>
public sealed class AcmeModule : IModule
{
    public string Name => "acme";

    public void Register(IModuleBuilder builder) => builder
        .PartnerCommand(Definition("acme.inspect", new(StringComparer.Ordinal) { ["en"] = "Inspect", ["et"] = "Kontrolli" }), (_, _) => Decision.None)
        .PartnerCommand(Definition("acme.count", new(StringComparer.Ordinal) { ["en"] = "Count" }), (_, _) => Decision.None);

    private static PartnerCommandDefinition Definition(string name, Dictionary<string, string> labels) => new(
        "acme",
        name,
        labels,
        new Dictionary<string, string>(StringComparer.Ordinal),
        [new PartnerFieldDefinition("itemNo", "text") { Labels = new Dictionary<string, string>(StringComparer.Ordinal) { ["en"] = "Item no." } }]);
}
