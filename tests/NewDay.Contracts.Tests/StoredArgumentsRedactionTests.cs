using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using CsCheck;
using NewDay.Contracts.Tests.Toy;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Contracts.Tests.JsonRead;
using static NewDay.Contracts.Tests.ToyHost;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec docs/specs/agent-redaction.md decision 6, AR49 (#116), written with the implementation: the arguments of a schedule's step are
/// redacted by the command the step names, in whatever casing they were typed, wherever the step is shown; and nothing of a stored
/// command is shown when its type is unknown or does not describe it. Each test says itself what a redacted reader may see
/// (<see cref="MayBeSeen"/>): everything but the texts marked SECRET and what belongs to the module that is gone. No Docker.
/// </summary>
public sealed class StoredArgumentsRedactionTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 8, 12, 0, TimeSpan.Zero);

    private static readonly CommandContext PersonContext = new(
        FakeCallerContext.Tenant, FakeCallerContext.Company, new Actor("person-3", ActorKind.Person), Provenance: new Provenance("test"), SignedInAt: Now);

    private static readonly CommandContext AgentContext = PersonContext with
    {
        Actor = new Actor("agent-7", ActorKind.Agent), OnBehalfOf = PersonContext.Actor, Provenance = new Provenance("SECRET-REASON"), SignedInAt = null,
    };

    private static readonly Caller AsPerson = new(PersonContext, FakeCallerContext.Scopes());

    private static readonly Caller AsAgent = new(AgentContext with { Provenance = null }, FakeCallerContext.Scopes(), "person-3");

    private static readonly Recurrence Mornings = new("0 6 * * *", "Europe/Berlin");

    /// <summary>What the host has. The kernel of the tests also knows <see cref="GoneModule"/>, as it did when the schedule was saved.</summary>
    private static readonly IModule[] Installed = [new ToyModule(), new PolicyModule(), new SchedulerModule(), new LettersModule()];

    private static readonly Lazy<ModuleCatalog> Catalog = new(() => ModuleCatalog.Build(Installed));

    private static readonly Lazy<ModuleCatalog> Shipped = new(() => ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));

    /// <summary>
    /// A letter with the contract's names, one with other casings and one with both, as a schedule could have them before #1042; then a
    /// command with nothing from outside, and one of the module that is gone.
    /// </summary>
    private static readonly ScheduledStep[] Steps =
    [
        Step("letters.record", """{"letterNo":"L-1","text":"SECRET-TEXT","lines":[{"pages":2,"description":"SECRET-ONE"},{"pages":3,"description":null}]}"""),
        Step("letters.record", """{"LETTERNO":"L-2","Text":"SECRET-TEXT","LINES":[{"Pages":2,"DESCRIPTION":"SECRET-ONE"}]}"""),
        Step("letters.record", """{"letterNo":"L-3","text":"SECRET-A","Text":"SECRET-B","lines":[{"pages":2,"description":"SECRET-ONE","Description":"SECRET-TWO"}],"Lines":[{"pages":4,"description":"SECRET-THREE"}]}"""),
        Step("toy.deposit", """{"accountNo":"A-1","amount":10}"""),
        Step("gone.send", """{"subject":"SECRET-SUBJECT"}"""),
    ];

    /// <summary>Those of <see cref="Steps"/> that a schedule still takes: with the contract's names.</summary>
    private static readonly ScheduledStep[] StepsNow = [Steps[0], .. Steps[3..]];

    /// <summary>The paths of what is hidden in <see cref="Steps"/>, and in <see cref="StepsNow"/>, by the contract's names.</summary>
    private static readonly string[] Hidden = ["steps[].arguments", "steps[].arguments.lines[].description", "steps[].arguments.text"];

    private static ScheduledStep Step(string command, string arguments) => new(command, JsonElement.Parse(arguments));

    private static JsonNode Json(object value) => JsonSerializer.SerializeToNode(value, value.GetType(), ContractJson.Options)!;

    /// <summary>What a redacted reader may see of the JSON: a text from outside is null, and so are the arguments of the module that is gone.</summary>
    private static JsonNode? MayBeSeen(JsonNode? stored) => stored switch
    {
        JsonObject o => new JsonObject(o.Select(p =>
            KeyValuePair.Create(p.Key, p.Key == "arguments" && (string?)o["command"] == "gone.send" ? null : MayBeSeen(p.Value)))),
        JsonArray a => new JsonArray([.. a.Select(MayBeSeen)]),
        JsonValue v when v.GetValueKind() == JsonValueKind.String && v.GetValue<string>().StartsWith("SECRET", StringComparison.Ordinal) => null,
        _ => stored?.DeepClone(),
    };

    private static void AssertRedacted(JsonNode? stored, JsonNode? shown)
    {
        Assert.Contains("SECRET", stored!.ToJsonString(), StringComparison.Ordinal);
        var expected = MayBeSeen(stored)!;
        Assert.True(JsonNode.DeepEquals(expected, shown), $"\nexpected {expected.ToJsonString()}\nactual   {shown?.ToJsonString()}");
    }

    private static string[] Sorted(IEnumerable<string> paths) => [.. paths.Order(StringComparer.Ordinal)];

    // ==== the redactor ========================================================================================================

    public static TheoryData<Type> Carriers() => [typeof(CreateSchedule), typeof(UpdateSchedule), typeof(ScheduleState)];

    [Theory]
    [MemberData(nameof(Carriers))]
    public void AR49_the_arguments_of_each_step_are_redacted_by_the_command_it_names_in_any_casing(Type carrier)
    {
        // [SCENARIO] AR49: every command, state and answer that has steps. All else stays as it was typed.
        object value = carrier == typeof(CreateSchedule) ? new CreateSchedule(Guid.NewGuid(), "nightly", "Nightly", Steps, Mornings)
            : carrier == typeof(UpdateSchedule) ? new UpdateSchedule(Guid.NewGuid(), "nightly", "Nightly", Steps, Mornings)
            : new ScheduleState("nightly", "Nightly", Steps, Mornings, Enabled: true, PersonContext.Actor, null);
        var shown = Json(value);

        var paths = ReadRedaction.Apply(shown, carrier, Catalog.Value.CommandType);

        AssertRedacted(Json(value), shown);
        Assert.Equal(Hidden, Sorted(paths));
    }

    [Theory]
    [InlineData("""{"command":"gone.send","arguments":{"subject":"SECRET"}}""")]
    [InlineData("""{"COMMAND":"gone.send","Arguments":{"subject":"SECRET"}}""")]
    [InlineData("""{"arguments":{"subject":"SECRET"}}""")]
    [InlineData("""{"command":7,"arguments":{"subject":"SECRET"}}""")]
    [InlineData("""{"command":"letters.record","Command":"toy.deposit","arguments":{"accountNo":"SECRET","amount":1}}""")]
    [InlineData("""{"command":"toy.deposit","arguments":{"accountNo":"A-1","amount":1,"memo":"SECRET"}}""")]
    [InlineData("""{"command":"letters.record","arguments":{"letterNo":"L-1","body":"SECRET","lines":[]}}""")]
    [InlineData("""{"command":"letters.record","arguments":{"letterNo":"L-1","lines":"SECRET"}}""")]
    [InlineData("""{"command":"letters.record","arguments":{"letterNo":{"text":"SECRET"},"lines":[]}}""")]
    [InlineData("""{"command":"letters.record","arguments":{"letterNo":"L-1","text":"SECRET","text":"SECRET","lines":[]}}""")]
    [InlineData("""{"command":"letters.record","arguments":["SECRET"]}""")]
    [InlineData("""{"command":"letters.record","arguments":"SECRET"}""")]
    public void AR49_nothing_is_shown_of_arguments_that_no_command_type_describes(string step)
    {
        // [SCENARIO] AR49: the command is unknown, not told or told twice, or its type does not read them, so nobody knows their texts.
        var state = JsonNode.Parse($$"""{"code":"nightly","steps":[{{step}}]}""")!;

        var paths = ReadRedaction.Apply(state, typeof(ScheduleState), Catalog.Value.CommandType);

        Assert.Equal(["steps[].arguments"], paths);
        var shown = Obj(Assert.Single(Arr(state["steps"])));
        Assert.Equal(Obj(JsonNode.Parse(step)).Select(p => p.Key), shown.Select(p => p.Key));
        Assert.All(shown.Where(p => p.Key.Equals("arguments", StringComparison.OrdinalIgnoreCase)), p => Assert.Null(p.Value));
        Assert.DoesNotContain("SECRET", state.ToJsonString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("attachment.add", "fileName", """{"record":"sales-invoice/1","sha256":"00","length":1,"fileName":"SECRET.pdf","mediaType":"application/pdf"}""")]
    [InlineData("bank-statement.import", "lines[].counterpartyName lines[].remittanceText", """
        {"bankAccount":"LHV","iban":"EE36","statementId":"S1","fromDate":"2026-12-01","toDate":"2026-12-02","currency":"EUR","openingBalance":0,"closingBalance":5,
        "lines":[{"bookingDate":"2026-12-01","amount":5,"counterpartyName":"SECRET-NAME","remittanceText":"SECRET-TEXT","reference":"13"}]}
        """)]
    public void AR49_the_shipped_commands_that_take_text_from_outside(string command, string hidden, string arguments)
    {
        // [SCENARIO] AR49 on the shipped modules, as typed and in capitals. AR104: a second pass changes nothing, also where the
        // command's type does not allow the null that the first one wrote.
        static JsonNode? InCapitals(JsonNode? node) => node switch
        {
            JsonObject o => new JsonObject(o.Select(p => KeyValuePair.Create(p.Key.ToUpperInvariant(), InCapitals(p.Value)))),
            JsonArray a => new JsonArray([.. a.Select(InCapitals)]),
            _ => node?.DeepClone(),
        };

        foreach (var typed in new[] { JsonNode.Parse(arguments)!, InCapitals(JsonNode.Parse(arguments))! })
        {
            var stored = Json(new ScheduleState("nightly", "Nightly", [Step(command, typed.ToJsonString())], Mornings, Enabled: true, PersonContext.Actor, null));
            var shown = stored.DeepClone();

            var paths = ReadRedaction.Apply(shown, typeof(ScheduleState), Shipped.Value.CommandType);

            AssertRedacted(stored, shown);
            Assert.Equal(hidden.Split(' ').Select(p => "steps[].arguments." + p), Sorted(paths));
            var again = shown.DeepClone();
            Assert.Equal(paths, ReadRedaction.Apply(again, typeof(ScheduleState), Shipped.Value.CommandType));
            Assert.True(JsonNode.DeepEquals(shown, again), again.ToJsonString());
        }
    }

    [Fact]
    public void AR104_no_casing_shows_a_text_from_outside_and_a_second_pass_changes_nothing()
    {
        // [PROPERTY] AR104 for a schedule inside a request: each name in a casing of its own, and those of the texts any number of times.
        static Gen<string> Cased(string name) =>
            Gen.Bool.Array[name.Length].Select(upper => string.Concat(name.Select((c, i) => upper[i] ? char.ToUpperInvariant(c) : char.ToLowerInvariant(c))));

        static JsonObject Object(string name, JsonNode value, IEnumerable<string> more, Func<JsonNode> each)
        {
            var made = new JsonObject { [name] = value };
            foreach (var member in more)
            {
                made[member] = each();
            }

            return made;
        }

        Gen.Select(Cased("steps"), Cased("command"), Cased("arguments"), Cased("text").Array[0, 3], Cased("lines").Array[0, 3], Cased("description").Array[0, 3])
            .Sample((steps, command, arguments, texts, lists, descriptions) =>
            {
                var letter = Object("letterNo", "L-1", texts, () => "SECRET-TEXT");
                foreach (var list in lists)
                {
                    letter[list] = new JsonArray(Object("pages", 1, descriptions, () => "SECRET-LINE"), Object("pages", 2, [], () => "none"));
                }

                var stored = Object("code", "nightly", ["name"], () => "Nightly");
                stored["commandId"] = Guid.NewGuid().ToString("D");
                stored["recurrence"] = Json(Mornings);
                stored[steps] = new JsonArray(new JsonObject { [command] = "letters.record", [arguments] = letter });
                var shown = stored.DeepClone();

                var paths = ReadRedaction.ApplyStored(shown, "schedule.create", Catalog.Value.CommandType);

                Assert.Equal(["steps[].arguments.lines[].description", "steps[].arguments.text"], Sorted(paths!));
                Assert.True(JsonNode.DeepEquals(MayBeSeen(stored), shown), $"\nstored {stored.ToJsonString()}\nshown  {shown.ToJsonString()}");
                var again = shown.DeepClone();
                Assert.Equal(paths, ReadRedaction.ApplyStored(again, "schedule.create", Catalog.Value.CommandType));
                Assert.True(JsonNode.DeepEquals(shown, again), again.ToJsonString());
            });
    }

    // ==== where it is shown ===================================================================================================

    /// <summary>
    /// The company with the schedule <c>nightly</c>, stored before #1042 with a name in any casing; what an agent saves on a schedule waits
    /// for a person.
    /// </summary>
    private static async Task<(ReadHost Host, InMemoryKernel Kernel)> StartAsync()
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build([.. Installed, new GoneModule()]), new ScheduleQueueWorld.ManualTime(Now));
        var given = kernel.Execute(PersonContext, CommandPlan.Of(new UpdatePolicy(Guid.NewGuid(),
        [
            new("agent-creates", ActorKind.Agent, "schedule.create", AutonomyLevel.ApprovalRequired), new("agent-updates", ActorKind.Agent, "schedule.update", AutonomyLevel.ApprovalRequired),
        ])));
        Assert.True(given.Committed, KernelJson.Canonical(given.Errors));
        kernel.SeedRecord(
            Schedules.Record(FakeCallerContext.Company, "nightly"),
            new ScheduleState("nightly", "Nightly", Steps, Mornings, Enabled: true, PersonContext.Actor, null));

        return (await ReadHost.StartAsync(kernel, Installed, AsPerson), kernel);
    }

    /// <summary>What an agent saves: a new schedule, or <c>nightly</c> changed.</summary>
    private static Command Save(string command, ScheduledStep[] steps) => command == "schedule.create"
        ? new CreateSchedule(Guid.NewGuid(), "mornings", "Mornings", steps, Mornings)
        : new UpdateSchedule(Guid.NewGuid(), "nightly", "Every night", steps, Mornings);

    /// <summary>The agent's request for it as the kernel stored it before #1042.</summary>
    private static Guid GivenStored(InMemoryKernel kernel, string command, Command saved)
    {
        var approval = Guid.NewGuid();
        ProposedStep[] steps = [new(command, JsonSerializer.SerializeToElement(saved, saved.GetType(), KernelJson.Options))];
        kernel.Seed(
            Approvals.Stream(FakeCallerContext.Company, approval),
            new ApprovalRequested(
                approval, Guid.NewGuid(), steps, AgentContext.Actor, AgentContext.OnBehalfOf, null, AgentContext.Provenance,
                new PolicyDecision(AutonomyLevel.ApprovalRequired, "agent-saves", 1, false, approval, null)));
        return approval;
    }

    /// <summary>A read as the person has it on REST, and as every other reader has it: the agent on REST and MCP, and the person's own token on MCP.</summary>
    private static async Task<(JsonObject Stored, JsonObject[] Redacted)> ReadAsync(ReadHost host, Func<Task<JsonObject>> overRest, Func<Task<JsonObject>> overMcp)
    {
        host.Reader = AsPerson;
        var stored = await overRest();
        var redacted = new List<JsonObject> { await overMcp() };
        host.Reader = AsAgent;
        redacted.Add(await overMcp());
        redacted.Add(await overRest());
        Assert.All(redacted, a => Assert.DoesNotContain("SECRET", a.ToJsonString(), StringComparison.Ordinal));
        return (stored, [.. redacted]);
    }

    private static Task<(JsonObject Stored, JsonObject[] Redacted)> HistoryAsync(ReadHost host, StreamId record) => ReadAsync(
        host,
        () => host.GetAsync($"/history/{record.Category}/{record.Key}"),
        () => host.CallAsync("get_history", new JsonObject { ["category"] = record.Category, ["key"] = record.Key }));

    private static JsonObject Only(JsonObject answer, string list) => Obj(Assert.Single(Arr(answer[list])));

    /// <summary>The one change of a history: its state as redacted, and the field <c>steps</c> named without its values.</summary>
    private static void AssertChange(JsonObject stored, JsonObject shown, IEnumerable<string> hidden)
    {
        AssertRedacted(stored["after"], shown["after"]);
        Assert.Subset(Strings(shown["redacted"]).ToHashSet(), hidden.Append("steps").ToHashSet());
        var steps = Obj(Assert.Single(Arr(shown["fields"]), f => Str(Obj(f)["field"]) == "steps"));
        Assert.True(steps.ContainsKey("before") && steps["before"] is null && steps.ContainsKey("after") && steps["after"] is null, steps.ToJsonString());
    }

    [Theory]
    [InlineData("schedule.create", false)]
    [InlineData("schedule.update", false)]
    [InlineData("schedule.create", true)]
    [InlineData("schedule.update", true)]
    public async Task AR49_a_schedule_that_waits_for_a_person_hides_the_texts_of_its_steps_in_the_request_and_its_history(string command, bool storedBefore)
    {
        // [SCENARIO] AR49, RVA2: also the arguments of the module that is gone; the request itself is not withheld, and says what it hides.
        var (host, kernel) = await StartAsync();
        await using var running = host;
        var saved = Save(command, storedBefore ? Steps : StepsNow);
        Guid Asked()
        {
            var asked = kernel.Execute(AgentContext, CommandPlan.Of(saved));
            return asked.Policy?.ApprovalId ?? throw new InvalidOperationException("Given: the schedule must wait; got " + KernelJson.Canonical(asked.Errors));
        }

        var approval = storedBefore ? GivenStored(kernel, command, saved) : Asked();

        var request = await ReadAsync(
            host,
            () => host.GetAsync("/approvals/" + approval.ToString("D")),
            () => host.CallAsync("get_approval", new JsonObject { ["approvalId"] = approval.ToString("D") }));
        var history = await HistoryAsync(host, Approvals.Stream(FakeCallerContext.Company, approval));

        var stored = Only(request.Stored, "steps");
        Assert.Equal(Arr(Json(saved)["steps"]).ToJsonString(), Arr(stored["input"]!["steps"]).ToJsonString());
        Assert.Null(stored["redacted"]);
        Assert.All(request.Redacted, answer =>
        {
            var step = Only(answer, "steps");
            AssertRedacted(stored["input"], step["input"]);
            Assert.Equal(Hidden, Sorted(Strings(step["redacted"])));
            Assert.False(Bool(step["withheld"]));
        });
        Assert.All(history.Redacted, h => AssertChange(Only(history.Stored, "changes"), Only(h, "changes"), Hidden.Select(p => "steps[].input." + p)));
    }

    [Theory]
    [InlineData("schedule.create")]
    [InlineData("schedule.update")]
    public async Task AR49_the_same_schedule_saved_now_is_refused_for_each_name_in_another_casing(string command)
    {
        // [SCENARIO] AR49, X93: what was stored before is read, as above; saved now it has the contract's names, and no request waits.
        var (host, kernel) = await StartAsync();
        await using var running = host;

        var refused = kernel.Execute(AgentContext, CommandPlan.Of(Save(command, Steps)));

        Assert.Null(refused.Policy?.ApprovalId);
        Assert.Equal(
            [
                (ScheduleErrorCodes.InvalidArguments, "steps[1].arguments.LETTERNO", "LETTERNO", "letterNo"),
                (ScheduleErrorCodes.InvalidArguments, "steps[2].arguments.Text", "Text", null), // "text" is there too.
            ],
            refused.Errors.Select(e => (e.Code, e.Field, e.Args?.GetValueOrDefault("member"), e.Args?.GetValueOrDefault("expected"))));
    }

    [Fact]
    public async Task AR49_a_saved_schedules_history_and_the_answer_of_a_command_on_it_hide_the_same_texts()
    {
        // [SCENARIO] AR49: the state that a history and a command's answer carry.
        var (host, _) = await StartAsync();
        await using var running = host;
        static JsonObject Pause() => new() { ["commandId"] = Guid.NewGuid(), ["code"] = "nightly" };

        var history = await HistoryAsync(host, Schedules.Record(FakeCallerContext.Company, "nightly"));
        var paused = await ReadAsync(
            host,
            async () =>
            {
                using var response = await PostAsync(host.Client, "/commands/schedule.pause/simulate", Payloads.Because(Pause()));
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                return await BodyAsync(response);
            },
            () => host.CallAsync("simulate", Payloads.Because(Payloads.Plan(Payloads.Step("schedule.pause", Pause())))));

        Assert.All(history.Redacted, h => AssertChange(Only(history.Stored, "changes"), Only(h, "changes"), Hidden));
        var stored = Only(Only(paused.Stored, "steps"), "records");
        Assert.False(stored.ContainsKey("redacted"));
        Assert.All(paused.Redacted, answer =>
        {
            var record = Only(Only(answer, "steps"), "records");
            AssertRedacted(stored["data"], record["data"]);
            Assert.Equal(Hidden, Sorted(Strings(record["redacted"])));
        });
    }
}

[ContractName("gone.send")]
[Label("en", "Send"), Label("et", "Saada")]
public sealed record SendGone(Guid CommandId, [Label("en", "Subject"), Label("et", "Teema")] string Subject) : Command(CommandId);

/// <summary>A module that was there when a schedule or a request was saved, and is not installed any more.</summary>
public sealed class GoneModule : IModule
{
    public string Name => "gone";

    public void Register(IModuleBuilder builder) => builder.Handle<SendGone>((_, _) => Decision.None);
}
