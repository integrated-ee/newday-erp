using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Contracts.Tests.Toy;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Contracts.Tests.JsonRead;
using static NewDay.Contracts.Tests.ToyHost;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec docs/specs/agent-redaction.md decision 6, AR49 and its erratum of #960, written with the implementation: a schedule's record
/// has the arguments of its steps as text, and a redacted reader gets that text by the same rule as everywhere else a step is
/// carried. A person reads it as before, and so does everybody where nothing in it came from outside. Texts from outside are marked
/// SECRET. No Docker.
/// </summary>
public sealed class ScheduleViewRedactionTests
{
    private const string Letter = """{"letterNo":"L-1","text":"SECRET-TEXT","lines":[{"pages":2,"description":"SECRET-ONE"},{"pages":3,"description":null}]}""";
    private const string LetterInCapitals = """{"LETTERNO":"L-2","Text":"SECRET-TEXT","LINES":[{"Pages":2,"DESCRIPTION":"SECRET-ONE"}]}""";
    private const string LetterInBoth = """{"letterNo":"Kõrv & <1>","text":"SECRET-A","Text":"SECRET-B","lines":[{"pages":2,"description":"SECRET-ONE","Description":"SECRET-TWO"}]}""";
    private const string Deposit = """{"accountNo":"A-1","amount":10.50}""";
    private const string Gone = """{"subject":"SECRET-SUBJECT"}""";

    private static readonly CommandContext PersonContext = new(
        FakeCallerContext.Tenant, FakeCallerContext.Company, new Actor("person-3", ActorKind.Person), Provenance: new Provenance("test"),
        SignedInAt: new DateTimeOffset(2026, 12, 22, 8, 12, 0, TimeSpan.Zero));

    private static readonly Caller AsPerson = new(PersonContext, FakeCallerContext.Scopes());

    private static readonly Caller AsAgent = new(
        PersonContext with { Actor = new Actor("agent-7", ActorKind.Agent), OnBehalfOf = PersonContext.Actor, Provenance = null, SignedInAt = null },
        FakeCallerContext.Scopes(),
        "person-3");

    private static readonly Recurrence Mornings = new("0 6 * * *", "Europe/Berlin");

    private static readonly IModule[] Installed = [new ToyModule(), new PolicyModule(), new SchedulerModule(), new LettersModule()];

    private static readonly ScheduledStep[] LettersAndMore =
        [Step("letters.record", Letter), Step("letters.record", LetterInCapitals), Step("toy.deposit", Deposit), Step("gone.send", Gone)];

    private static readonly Lazy<ModuleCatalog> Catalog = new(() => ModuleCatalog.Build(Installed));

    private static readonly Lazy<ModuleCatalog> Shipped = new(() => ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));

    private static ScheduledStep Step(string command, string arguments) => new(command, JsonElement.Parse(arguments));

    private static JsonNode View(params ScheduleStepView[] steps) => JsonSerializer.SerializeToNode(
        new ScheduleView("nightly", "Nightly", steps, "0 6 * * *", "Europe/Berlin", Enabled: true, "person-3", null, null, null, null),
        ContractJson.Options)!;

    private static string? Arguments(JsonNode? view, int step = 0)
    {
        var shown = Obj(Arr(view!["steps"])[step]);
        Assert.True(shown.ContainsKey("arguments"), shown.ToJsonString());
        return (string?)shown["arguments"];
    }

    private static string[] Sorted(IEnumerable<string> paths) => [.. paths.Order(StringComparer.Ordinal)];

    // ==== the redactor ========================================================================================================

    [Theory]
    [InlineData(Letter, """{"letterNo":"L-1","text":null,"lines":[{"pages":2,"description":null},{"pages":3,"description":null}]}""")]
    [InlineData(LetterInCapitals, """{"LETTERNO":"L-2","Text":null,"LINES":[{"Pages":2,"DESCRIPTION":null}]}""")]
    [InlineData(LetterInBoth, """{"letterNo":"Kõrv & <1>","text":null,"Text":null,"lines":[{"pages":2,"description":null,"Description":null}]}""")]
    public void AR49_arguments_held_as_text_are_redacted_by_the_command_and_stay_text(string stored, string expected)
    {
        // [SCENARIO] AR49: the same rule as for the stored step. All else in the text is as it was. AR104: a second pass changes nothing.
        var view = View(new ScheduleStepView("letters.record", stored));

        var paths = ReadRedaction.Apply(view, typeof(ScheduleView), Catalog.Value.CommandType);

        Assert.Equal(expected, Arguments(view));
        Assert.Equal(["lastErrors", "steps[].arguments.lines[].description", "steps[].arguments.text"], Sorted(paths));
        var again = view.DeepClone();
        Assert.Equal(paths, ReadRedaction.Apply(again, typeof(ScheduleView), Catalog.Value.CommandType));
        Assert.Equal(expected, Arguments(again));
    }

    [Theory]
    [InlineData("gone.send", Gone)]
    [InlineData("letters.record", """{"letterNo":"L-1","body":"SECRET","lines":[]}""")]
    [InlineData("letters.record", """{"letterNo":"L-1","text":"SECRET","text":"SECRET","lines":[]}""")]
    [InlineData("letters.record", "SECRET")]
    [InlineData("letters.record", "\"SECRET\"")]
    [InlineData("letters.record", """{"letterNo":"SECRET""")]
    [InlineData("letters.record", "")]
    public void AR49_nothing_is_shown_of_a_text_that_no_command_type_describes(string command, string stored)
    {
        // [SCENARIO] AR49: also a text that is no JSON. A second pass has nothing left to hide.
        var view = View(new ScheduleStepView(command, stored));

        var paths = ReadRedaction.Apply(view, typeof(ScheduleView), Catalog.Value.CommandType);

        Assert.Null(Arguments(view));
        Assert.Equal(["lastErrors", "steps[].arguments"], Sorted(paths));
        Assert.DoesNotContain("SECRET", view.ToJsonString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"currency":"USD","validFrom":"2026-11-01","rate":0.9500}""")]
    [InlineData("""{ "currency": "USD",  "validFrom": "2026-11-01", "rate": 0.95 }""")]
    public void AR49_a_text_with_nothing_from_outside_is_the_same_to_the_letter(string stored)
    {
        // [SCENARIO] AR49 on the shipped modules: an exchange rate.
        var view = View(new ScheduleStepView("currency.set-exchange-rate", stored));

        Assert.Equal(["lastErrors"], ReadRedaction.Apply(view, typeof(ScheduleView), Shipped.Value.CommandType));
        Assert.Equal(stored, Arguments(view));
    }

    // ==== over REST and MCP ===================================================================================================

    /// <summary>A kernel that also knows the module that is gone from the host, as it did when the schedule was saved.</summary>
    private static InMemoryKernel Kernel() =>
        new(ModuleCatalog.Build([.. Installed, new GoneModule()]), new ScheduleQueueWorld.ManualTime(PersonContext.SignedInAt!.Value));

    /// <summary>With the schedule as it was stored before #1042, when a name could be in any casing.</summary>
    private static Task<ReadHost> StartStoredAsync(params ScheduledStep[] steps) => ReadHost.StartAsync(
        Kernel().SeedRecord(
            Schedules.Record(FakeCallerContext.Company, "nightly"),
            new ScheduleState("nightly", "Nightly", steps, Mornings, Enabled: true, PersonContext.Actor, null)),
        Installed,
        AsPerson);

    private static async Task<ReadHost> StartAsync(params Command[] commands)
    {
        var kernel = Kernel();
        foreach (var command in commands)
        {
            var given = kernel.Execute(PersonContext, CommandPlan.Of(command));
            Assert.True(given.Committed, KernelJson.Canonical(given.Errors));
        }

        return await ReadHost.StartAsync(kernel, Installed, AsPerson);
    }

    private static CreateSchedule Create(params ScheduledStep[] steps) => new(Guid.NewGuid(), "nightly", "Nightly", steps, Mornings);

    private static UpdateSchedule Update(params ScheduledStep[] steps) => new(Guid.NewGuid(), "nightly", "Nightly", steps, Mornings);

    /// <summary>A read as the person has it on REST, then as the redacted readers have it: the person's own token on MCP, the agent on MCP and on REST.</summary>
    private static async Task<(JsonNode Person, JsonNode[] Redacted)> ReadAsync(ReadHost host, string path, string tool, JsonObject arguments, Caller person, Caller agent)
    {
        async Task<JsonNode> OverRest()
        {
            using var response = await host.Client.GetAsync(new Uri(path, UriKind.Relative), Ct);
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {text}");
            return JsonNode.Parse(text)!;
        }

        host.Reader = person;
        var seen = await OverRest();
        var own = await host.CallAsync(tool, (JsonObject)arguments.DeepClone());
        host.Reader = agent;
        JsonNode[] redacted = [own, await host.CallAsync(tool, (JsonObject)arguments.DeepClone()), await OverRest()];
        Assert.All(redacted, a => Assert.DoesNotContain("SECRET", a.ToJsonString(), StringComparison.Ordinal));
        return (seen, redacted);
    }

    private static Task<(JsonNode Person, JsonNode[] Redacted)> RecordAsync(ReadHost host, string code, Caller person, Caller agent) =>
        ReadAsync(host, "/records/schedule/" + code, "get_record", new JsonObject { ["entity"] = "schedule", ["id"] = code }, person, agent);

    private static async Task<(JsonObject[] Person, JsonObject[][] Redacted)> HistoryAsync(ReadHost host, CompanyId company, string code, Caller person, Caller agent)
    {
        var record = Schedules.Record(company, code);
        var (seen, redacted) = await ReadAsync(
            host,
            $"/history/{record.Category}/{record.Key}",
            "get_history",
            new JsonObject { ["category"] = record.Category, ["key"] = record.Key },
            person,
            agent);
        return (Changes(seen), [.. redacted.Select(Changes)]);

        static JsonObject[] Changes(JsonNode history) => [.. Arr(history["changes"]).Select(Obj)];
    }

    private static JsonObject StepsField(JsonObject change) => Obj(Assert.Single(Arr(change["fields"]), f => Str(Obj(f)["field"]) == "steps"));

    [Fact]
    public async Task AR49_the_record_of_a_schedule_hides_the_texts_of_its_steps_from_an_agent_and_not_from_a_person()
    {
        // [SCENARIO] AR49: REST and get_record.
        await using var host = await StartStoredAsync(LettersAndMore);

        var (person, redacted) = await RecordAsync(host, "nightly", AsPerson, AsAgent);

        Assert.Equal([Letter, LetterInCapitals, Deposit, Gone], Enumerable.Range(0, 4).Select(i => Arguments(person["values"], i)));
        Assert.False(Obj(person).ContainsKey("redacted"));
        Assert.All(redacted, answer =>
        {
            Assert.Equal(
                [
                    """{"letterNo":"L-1","text":null,"lines":[{"pages":2,"description":null},{"pages":3,"description":null}]}""",
                    """{"LETTERNO":"L-2","Text":null,"LINES":[{"Pages":2,"DESCRIPTION":null}]}""",
                    Deposit,
                    null,
                ],
                Enumerable.Range(0, 4).Select(i => Arguments(answer["values"], i)));
            Assert.Equal(
                ["lastErrors", "steps[].arguments", "steps[].arguments.lines[].description", "steps[].arguments.text"],
                Sorted(Strings(answer["redacted"])));

            // All else is what the person reads.
            var (rest, same) = (Obj(answer["values"]).DeepClone(), Obj(person["values"]).DeepClone());
            rest["steps"] = same["steps"] = null;
            Assert.True(JsonNode.DeepEquals(same, rest), $"\nperson {same.ToJsonString()}\nagent  {rest.ToJsonString()}");
        });
    }

    [Fact]
    public void AR49_the_same_schedule_saved_now_is_refused_for_the_name_in_another_casing()
    {
        // [SCENARIO] AR49, X93: what was stored before is read, as above; saved now it has the contract's names.
        var refused = Kernel().Execute(PersonContext, CommandPlan.Of(Create(LettersAndMore)));

        Assert.False(refused.Committed);
        var error = Assert.Single(refused.Errors);
        Assert.Equal((ScheduleErrorCodes.InvalidArguments, "steps[1].arguments.LETTERNO"), (error.Code, error.Field));
        Assert.Equal(("LETTERNO", "letterNo"), (error.Args?["member"], error.Args?["expected"]));
    }

    [Fact]
    public async Task AR49_the_list_of_schedules_names_the_commands_and_shows_none_of_their_arguments()
    {
        // [SCENARIO] AR49: REST and query; nothing to hide, so agent and person read the same rows.
        await using var host = await StartAsync(Create(Step("letters.record", Letter), Step("gone.send", Gone)));

        var (person, redacted) = await ReadAsync(host, "/queries/schedule.list", "query", new JsonObject { ["name"] = "schedule.list" }, AsPerson, AsAgent);

        var row = Obj(Assert.Single(Arr(person)));
        Assert.Equal("letters.record, gone.send", Str(row["commands"]));
        Assert.DoesNotContain("SECRET", row.ToJsonString(), StringComparison.Ordinal);
        Assert.All(redacted, answer =>
        {
            var shown = answer is JsonArray rows ? rows : Arr(answer["items"]);
            Assert.True(JsonNode.DeepEquals(person, shown), shown.ToJsonString());
        });
    }

    [Fact]
    public async Task AR49_the_history_withholds_the_steps_only_where_one_of_them_hides_something()
    {
        // [SCENARIO] AR49: a letter, then a deposit in its place, then another deposit. The change away from the letter still tells it.
        await using var host = await StartAsync(
            Create(Step("letters.record", Letter)),
            Update(Step("toy.deposit", Deposit)),
            Update(Step("toy.deposit", """{"accountNo":"A-2","amount":11}""")));

        var (person, redacted) = await HistoryAsync(host, FakeCallerContext.Company, "nightly", AsPerson, AsAgent);

        Assert.Equal(3, person.Length);
        Assert.Contains("SECRET-TEXT", Str(StepsField(person[0])["after"]), StringComparison.Ordinal);
        Assert.Contains("SECRET-TEXT", Str(StepsField(person[1])["before"]), StringComparison.Ordinal);
        Assert.All(redacted, changes =>
        {
            Assert.Equal(3, changes.Length);
            foreach (var change in changes[..2])
            {
                var steps = StepsField(change);
                Assert.True(steps.ContainsKey("before") && steps["before"] is null && steps.ContainsKey("after") && steps["after"] is null, steps.ToJsonString());
                Assert.Equal(["steps", "steps[].arguments.lines[].description", "steps[].arguments.text"], Sorted(Strings(change["redacted"])));
            }

            Assert.False(changes[2].ContainsKey("redacted"), changes[2].ToJsonString());
            Assert.True(JsonNode.DeepEquals(person[2]["fields"], changes[2]["fields"]), changes[2].ToJsonString());
            Assert.True(JsonNode.DeepEquals(person[2]["after"], changes[2]["after"]), changes[2].ToJsonString());
        });
    }

    [Fact]
    public async Task AR49_an_agent_reads_all_of_a_schedule_that_sets_an_exchange_rate()
    {
        // [SCENARIO] AR49 on every shipped module: the record, the list and the history of an ordinary schedule lose nothing.
        var (person, agent) = (ReaderCallerContext.CallerOf("P"), ReaderCallerContext.CallerOf("G"));
        await using var host = await ReadHost.StartAsync(ScheduleQueueWorld.Build().Kernel, [.. global::NewDay.Server.Distribution.Modules()], person);

        var record = await RecordAsync(host, ScheduleQueueWorld.Ecb, person, agent);
        var list = await ReadAsync(host, "/queries/schedule.list", "query", new JsonObject { ["name"] = "schedule.list" }, person, agent);
        var history = await HistoryAsync(host, ScheduleQueueWorld.A, ScheduleQueueWorld.Ecb, person, agent);

        Assert.Equal(ScheduleQueueWorld.RateStep().Arguments.GetRawText(), Arguments(record.Person["values"]));
        Assert.All(record.Redacted, a =>
        {
            Assert.True(JsonNode.DeepEquals(record.Person["values"], a["values"]), a.ToJsonString());
            Assert.Equal(["lastErrors"], Strings(a["redacted"]));
        });
        Assert.All(list.Redacted, a => Assert.True(JsonNode.DeepEquals(list.Person, a is JsonArray ? a : a["items"]), a.ToJsonString()));
        Assert.All(history.Redacted, changes =>
        {
            var (seen, shown) = (Assert.Single(history.Person), Assert.Single(changes));
            Assert.Contains("0.95", Str(StepsField(shown)["after"]), StringComparison.Ordinal);
            Assert.True(JsonNode.DeepEquals(seen["fields"], shown["fields"]) && JsonNode.DeepEquals(seen["after"], shown["after"]), shown.ToJsonString());
            Assert.False(shown.ContainsKey("redacted"), shown.ToJsonString());
        });
    }
}
