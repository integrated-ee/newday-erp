using NewDay.Kernel.Testing;

namespace NewDay.Kernel.Tests;

/// <summary>
/// docs/specs/auto-pack-updates.md section 5, the add-only plan in the kernel (#505; AP25–AP27, AP35, AP36 on a toy module
/// that knows nothing of packs). The first command of an add-only plan is an <see cref="AddOnlyPlanAttribute"/> command;
/// such a command runs nowhere else; every later step may only create: no event or record into a stream that existed at
/// the start of the plan (except what the first command's own decision writes), no journal entry, no number. Simulate
/// refuses exactly as execute does, and a refused plan writes nothing. In memory.
/// </summary>
public sealed class AddOnlyPlanTests
{
    private static readonly CommandContext System = TestContexts.Default with { Actor = new Actor("toy-system", ActorKind.System) };

    private static InMemoryKernel Kernel()
    {
        var kernel = new InMemoryKernel(new AddOnlyToyModule());
        kernel.DefineNumberSeries(new NumberSeriesDefinition(AddOnlyToyModule.Series, "T-", 0));
        Given(kernel, new MakeThing(Guid.NewGuid(), "existing"), new SaveSetting(Guid.NewGuid(), "existing-setting", "a"));
        return kernel;
    }

    private static void Given(InMemoryKernel kernel, params Command[] commands)
    {
        foreach (var command in commands)
        {
            var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
            Assert.True(result.Committed, KernelJson.Canonical(result.Errors));
        }
    }

    private static CommandPlan AddOnly(params Command[] commands) => new(Guid.NewGuid(), commands) { AddOnly = true };

    private static StartAdditions Start(params string[] followUps) => new(Guid.NewGuid(), "P", followUps);

    /// <summary>Simulates, then executes; both must refuse with the same single error, and nothing may be written.</summary>
    private static TypedError RefusedBoth(InMemoryKernel kernel, CommandPlan plan, string code)
    {
        var log = kernel.Log.Count;
        var records = kernel.RecordVersions.Count;
        var numbers = kernel.LastSequence(AddOnlyToyModule.Series);

        var simulated = kernel.Simulate(System, plan);
        var executed = kernel.Execute(System, plan);

        foreach (var result in new[] { simulated, executed })
        {
            Assert.False(result.Committed);
            Assert.True(result.Errors.Count == 1, "Expected one error; got " + KernelJson.Canonical(result.Errors));
            Assert.Equal(code, result.Errors[0].Code);
        }

        Assert.Equal(
            (simulated.Errors[0].Code, simulated.Errors[0].Field, simulated.Errors[0].Rule),
            (executed.Errors[0].Code, executed.Errors[0].Field, executed.Errors[0].Rule));
        Assert.Equal(log, kernel.Log.Count);
        Assert.Equal(records, kernel.RecordVersions.Count);
        Assert.Equal(numbers, kernel.LastSequence(AddOnlyToyModule.Series));
        Assert.Empty(kernel.Journal);
        return executed.Errors[0];
    }

    private static ExecutionResult Commits(InMemoryKernel kernel, CommandPlan plan)
    {
        var simulated = kernel.Simulate(System, plan);
        Assert.True(simulated.Succeeded, KernelJson.Canonical(simulated.Errors));
        var executed = kernel.Execute(System, plan);
        Assert.True(executed.Committed, KernelJson.Canonical(executed.Errors));
        return executed;
    }

    // ---- what an add-only plan may do -------------------------------------------------------------------------------------

    [Fact]
    public void An_add_only_plan_whose_follow_ups_only_create_commits()
    {
        var kernel = Kernel();

        var result = Commits(kernel, AddOnly(Start("make:new-1", "make:new-2", "save:new-setting")));

        Assert.Equal(4, result.Steps.Count);
        Assert.NotNull(kernel.State<ThingState>(AddOnlyToyModule.Thing("new-1")));
        Assert.NotNull(kernel.State<ThingState>(AddOnlyToyModule.Thing("new-2")));
        Assert.NotNull(kernel.State<SettingState>(AddOnlyToyModule.Setting("new-setting")));
    }

    [Fact]
    public void The_first_command_may_write_to_its_own_stream_even_when_it_existed_before_the_plan()
    {
        var kernel = Kernel();
        Commits(kernel, AddOnly(Start("make:new-1")));
        Assert.Equal(1, kernel.Load(AddOnlyToyModule.Pack("P")).Version);

        Commits(kernel, AddOnly(Start("make:new-2")));

        Assert.Equal(2, kernel.Load(AddOnlyToyModule.Pack("P")).Version);
    }

    [Fact]
    public void A_later_step_may_write_again_to_a_stream_an_earlier_step_of_the_same_plan_created()
    {
        // "At the start of the plan": new-1 did not exist then, so changing it later in the same plan is still adding.
        var kernel = Kernel();

        Commits(kernel, AddOnly(Start("make:new-1", "rename:new-1")));

        Assert.Equal("renamed", kernel.State<ThingState>(AddOnlyToyModule.Thing("new-1"))!.Name);
    }

    [Fact]
    public void What_the_kernel_folds_from_a_decision_is_not_a_decision_write()
    {
        // Making a thing folds a row of the synchronous index "all", which existed before the plan: allowed.
        var kernel = Kernel();
        Assert.NotNull(kernel.Load(AddOnlyToyModule.IndexRow).State);

        Commits(kernel, AddOnly(Start("make:new-1")));

        Assert.Equal(["existing", "new-1"], kernel.State<ThingIndex>(AddOnlyToyModule.IndexRow)!.Codes);
    }

    // ---- AP25, AP26, AP27: what a later step may not do -----------------------------------------------------------------------

    [Fact]
    public void AP25_a_follow_up_that_emits_to_an_existing_stream_refuses_the_plan_with_the_stream()
    {
        var kernel = Kernel();

        var error = RefusedBoth(kernel, AddOnly(Start("make:new-1", "rename:existing")), KernelErrorCodes.AddOnlyViolation);

        Assert.Equal(("toy-add-only.rename-thing", "add-only"), (error.Field, error.Rule));
        Assert.NotNull(error.Args);
        Assert.Equal(AddOnlyToyModule.Thing("existing").ToString(), error.Args!["stream"]);
        Assert.Null(kernel.State<ThingState>(AddOnlyToyModule.Thing("new-1")));
    }

    [Fact]
    public void AP25_a_follow_up_that_saves_a_new_version_of_an_existing_record_refuses_the_plan()
    {
        var kernel = Kernel();

        var error = RefusedBoth(kernel, AddOnly(Start("save:existing-setting")), KernelErrorCodes.AddOnlyViolation);

        Assert.Equal(("toy-add-only.save-setting", "add-only"), (error.Field, error.Rule));
        Assert.Equal(AddOnlyToyModule.Setting("existing-setting").ToString(), error.Args!["stream"]);
    }

    [Fact]
    public void AP26_a_follow_up_that_posts_a_journal_entry_refuses_the_plan()
    {
        var kernel = Kernel();

        var error = RefusedBoth(kernel, AddOnly(Start("post:new-1")), KernelErrorCodes.AddOnlyViolation);

        Assert.Equal(("toy-add-only.post-thing", "add-only"), (error.Field, error.Rule));
    }

    [Fact]
    public void AP26_a_follow_up_that_draws_a_number_refuses_the_plan_and_consumes_none()
    {
        var kernel = Kernel();

        var error = RefusedBoth(kernel, AddOnly(Start("number:new-1")), KernelErrorCodes.AddOnlyViolation);

        Assert.Equal(("toy-add-only.number-thing", "add-only"), (error.Field, error.Rule));
        Assert.Equal(0, kernel.LastSequence(AddOnlyToyModule.Series));
    }

    [Fact]
    public void AP26_a_follow_up_that_writes_to_the_first_commands_stream_is_not_exempt()
    {
        // Only the first command's own decision is exempt; the pack stream existed before this second run.
        var kernel = Kernel();
        Commits(kernel, AddOnly(Start("make:new-1")));

        var error = RefusedBoth(kernel, AddOnly(Start("touch-pack")), KernelErrorCodes.AddOnlyViolation);

        Assert.Equal(("toy-add-only.touch-pack", "add-only"), (error.Field, error.Rule));
        Assert.Equal(AddOnlyToyModule.Pack("P").ToString(), error.Args!["stream"]);
    }

    [Fact]
    public void A_follow_up_writing_the_pack_stream_on_the_first_run_is_allowed_because_it_was_new_at_the_start()
    {
        // By the letter of section 5 the test is the version at the start of the plan: on a company's first run the pack
        // stream is new (version 0), so a follow-up's write to it is not refused. Pinned so a change to the rule is seen
        // (SCENARIOS.md, choice K2).
        var kernel = Kernel();

        var result = Commits(kernel, AddOnly(Start("touch-pack")));

        Assert.Equal(2, kernel.Load(AddOnlyToyModule.Pack("P")).Version);
        Assert.Equal(2, result.Steps.Count);
    }

    [Fact]
    public void AP27_the_same_refusal_in_simulate_and_execute()
    {
        // RefusedBoth checks simulate and execute; here a plan whose second follow-up is the culprit.
        var kernel = Kernel();

        var error = RefusedBoth(kernel, AddOnly(Start("make:new-1", "make:new-2", "rename:existing")), KernelErrorCodes.AddOnlyViolation);

        Assert.Equal("toy-add-only.rename-thing", error.Field);
    }

    [Fact]
    public void A_plan_that_is_not_add_only_may_do_all_of_it()
    {
        // Without AddOnly the checks do not apply: an ordinary plan renames, posts and draws.
        var kernel = Kernel();

        var result = kernel.Execute(System, CommandPlan.Of(new RenameThing(Guid.NewGuid(), "existing"), new NumberThing(Guid.NewGuid(), "n-1")));

        Assert.True(result.Committed, KernelJson.Canonical(result.Errors));
    }

    // ---- AP35, AP36: where an [AddOnlyPlan] command may run --------------------------------------------------------------------

    [Fact]
    public void AP35_an_add_only_command_in_a_plan_that_is_not_add_only_is_refused_before_any_step_runs()
    {
        var kernel = Kernel();

        var error = RefusedBoth(kernel, CommandPlan.Of(Start("make:new-1")), KernelErrorCodes.AddOnlyPlanRequired);

        Assert.Equal(("steps[0]", "add-only-plan"), (error.Field, error.Rule));
    }

    [Fact]
    public void AP35_an_add_only_command_after_the_first_step_is_refused_naming_its_step()
    {
        var kernel = Kernel();

        var notAddOnly = RefusedBoth(kernel, CommandPlan.Of(new MakeThing(Guid.NewGuid(), "new-0"), Start()), KernelErrorCodes.AddOnlyPlanRequired);
        Assert.Equal(("steps[1]", "add-only-plan"), (notAddOnly.Field, notAddOnly.Rule));

        var second = RefusedBoth(kernel, AddOnly(Start(), Start()), KernelErrorCodes.AddOnlyPlanRequired);
        Assert.Equal(("steps[1]", "add-only-plan"), (second.Field, second.Rule));
        Assert.Null(kernel.State<ThingState>(AddOnlyToyModule.Thing("new-0")));
    }

    [Fact]
    public void AP35_an_add_only_command_a_reactor_adds_as_a_follow_up_is_refused()
    {
        var kernel = Kernel();

        var error = RefusedBoth(kernel, AddOnly(Start("start-again")), KernelErrorCodes.AddOnlyPlanRequired);

        Assert.Equal("add-only-plan", error.Rule);
    }

    [Fact]
    public void AP36_an_add_only_plan_whose_first_command_is_not_add_only_is_refused_and_nothing_runs()
    {
        var kernel = Kernel();

        var error = RefusedBoth(kernel, AddOnly(new MakeThing(Guid.NewGuid(), "new-1")), KernelErrorCodes.AddOnlyPlanInvalid);

        Assert.Equal(("steps[0]", "add-only-first-step"), (error.Field, error.Rule));
        Assert.Null(kernel.State<ThingState>(AddOnlyToyModule.Thing("new-1")));
    }

    // ---- #549, section 5 erratum: the add-only exempt list -------------------------------------------------------------------

    private static string[] PrefixEntries(InMemoryKernel kernel) =>
        [.. kernel.State<NumberSeriesPrefixesState>(Numbering.Prefixes(TestContexts.Default.Company))!.Series
            .Select(e => e.Code + "|" + e.Prefix + "|" + e.Kind).Order(StringComparer.Ordinal)];

    /// <summary>A kernel whose prefixes record and toy internal row "existing-row" both exist before the plan.</summary>
    private static InMemoryKernel KernelWithIndex()
    {
        var kernel = Kernel();
        Given(kernel, new DefineNumberSeries(Guid.NewGuid(), "OLD", "OLD-", 0), new SaveRow(Guid.NewGuid(), "existing-row", 1));
        Assert.True(kernel.Load(Numbering.Prefixes(TestContexts.Default.Company)).Version > 0, "the prefixes record must exist before the plan");
        Assert.True(kernel.Load(AddOnlyToyModule.Row("existing-row")).Version > 0, "the internal row must exist before the plan");
        return kernel;
    }

    [Fact]
    public void Erratum_549_the_exempt_list_is_exactly_the_number_series_index()
    {
        Assert.Equal(["number-series.prefixes"], PlanRunner.AddOnlyExemptRecords.Order(StringComparer.Ordinal));
        Assert.Equal("number-series.prefixes", Numbering.PrefixesCategory);
    }

    [Fact]
    public void Erratum_549_a_follow_up_that_saves_an_existing_internal_record_not_on_the_list_is_refused()
    {
        // Being an internal record (ADR 0038), as the prefixes record is, does not exempt it: only the list does.
        var kernel = KernelWithIndex();

        var error = RefusedBoth(kernel, AddOnly(Start("make:new-1", "row:existing-row")), KernelErrorCodes.AddOnlyViolation);

        Assert.Equal(("toy-add-only.save-row", "add-only"), (error.Field, error.Rule));
        Assert.Equal(AddOnlyToyModule.Row("existing-row").ToString(), error.Args!["stream"]);
        Assert.Equal(1, kernel.State<RowState>(AddOnlyToyModule.Row("existing-row"))!.Value);
    }

    [Fact]
    public void Erratum_549_a_follow_up_that_defines_a_new_series_extends_the_existing_prefixes_record_and_commits()
    {
        var kernel = KernelWithIndex();
        var index = Numbering.Prefixes(TestContexts.Default.Company);
        var before = kernel.Load(index).Version;

        Commits(kernel, AddOnly(Start("make:new-1", "define:NEW")));

        Assert.Equal(before + 1, kernel.Load(index).Version);
        Assert.Contains("NEW|NEW-|Base", PrefixEntries(kernel));
        Assert.Contains("OLD|OLD-|Base", PrefixEntries(kernel));
        Assert.Contains("NEW", kernel.NumberSeries().Keys);
        Assert.NotNull(kernel.State<ThingState>(AddOnlyToyModule.Thing("new-1")));
    }

    [Fact]
    public void Erratum_549_a_follow_up_that_indexes_the_existing_prefixes_record_is_refused_because_only_a_define_is_exempt()
    {
        // The record exists (OLD's define saved it) but is not indexed, so indexing saves a new version of it: outside an
        // add-only plan it commits and saves; as a later step of one it is refused, the exemption being the define's alone.
        var index = Numbering.Prefixes(TestContexts.Default.Company);
        var control = KernelWithIndex();
        Assert.False(control.State<NumberSeriesPrefixesState>(index)!.Indexed);
        var controlVersion = control.Load(index).Version;
        var indexed = control.Execute(System, CommandPlan.Of(new IndexNumberSeriesPrefixes(Guid.NewGuid(), ["OLD"])));
        Assert.True(indexed.Committed, KernelJson.Canonical(indexed.Errors));
        Assert.True(control.Load(index).Version > controlVersion, "indexing an unindexed record must save a version, or this test proves nothing");

        var kernel = KernelWithIndex();
        var entries = PrefixEntries(kernel);

        var error = RefusedBoth(kernel, AddOnly(Start("make:new-1", "index:OLD")), KernelErrorCodes.AddOnlyViolation);

        Assert.Equal(("number-series.index-prefixes", "add-only"), (error.Field, error.Rule));
        Assert.Equal(index.ToString(), error.Args!["stream"]);
        Assert.False(kernel.State<NumberSeriesPrefixesState>(index)!.Indexed);
        Assert.Equal(entries, PrefixEntries(kernel));
        Assert.Null(kernel.State<ThingState>(AddOnlyToyModule.Thing("new-1")));
    }

    [Theory]
    [InlineData("rename:existing", "toy-add-only.rename-thing", "thing")]
    [InlineData("save:existing-setting", "toy-add-only.save-setting", "setting")]
    [InlineData("row:existing-row", "toy-add-only.save-row", "row")]
    public void Erratum_549_the_same_plan_whose_later_step_changes_any_other_existing_record_is_still_refused(string followUp, string command, string stream)
    {
        // The define's save to the prefixes record is exempt; the step after it is not, and the whole plan writes nothing
        // (RefusedBoth checks the log, the record versions, the prefixes record included, and the numbers).
        var kernel = KernelWithIndex();
        var entries = PrefixEntries(kernel);
        var expected = stream switch
        {
            "thing" => AddOnlyToyModule.Thing("existing"),
            "setting" => AddOnlyToyModule.Setting("existing-setting"),
            _ => AddOnlyToyModule.Row("existing-row"),
        };

        var error = RefusedBoth(kernel, AddOnly(Start("define:NEW", followUp)), KernelErrorCodes.AddOnlyViolation);

        Assert.Equal((command, "add-only"), (error.Field, error.Rule));
        Assert.Equal(expected.ToString(), error.Args!["stream"]);
        Assert.Equal(entries, PrefixEntries(kernel));
        Assert.DoesNotContain("NEW", kernel.NumberSeries().Keys);
    }

    [Fact]
    public void A_resubmitted_add_only_plan_returns_the_stored_result()
    {
        // A duplicate is found by tenant, company and commands, as today (the flag is not part of the fingerprint).
        var kernel = Kernel();
        var start = Start("make:new-1");
        var plan = new CommandPlan(Guid.NewGuid(), [start]) { AddOnly = true };
        Commits(kernel, plan);

        var again = kernel.Execute(System, new CommandPlan(plan.PlanId, [start]) { AddOnly = true });

        Assert.True(again.Duplicate);
        Assert.Single(kernel.Log, r => r.Event is AdditionsStarted);
    }
}

// ---- the toy module ---------------------------------------------------------------------------------------------------------

/// <summary>The add-only command: emits to its own pack stream; a reactor adds the follow-ups named in <paramref name="FollowUps"/> (verb:code).</summary>
[ContractName("toy-add-only.start"), AddOnlyPlan]
public sealed record StartAdditions(Guid CommandId, string Pack, IReadOnlyList<string> FollowUps) : Command(CommandId);

[ContractName("toy-add-only.make-thing")]
public sealed record MakeThing(Guid CommandId, string Code) : Command(CommandId);

[ContractName("toy-add-only.rename-thing")]
public sealed record RenameThing(Guid CommandId, string Code) : Command(CommandId);

[ContractName("toy-add-only.save-setting")]
public sealed record SaveSetting(Guid CommandId, string Code, string Value) : Command(CommandId);

[ContractName("toy-add-only.post-thing")]
public sealed record PostThing(Guid CommandId, string Code) : Command(CommandId);

[ContractName("toy-add-only.number-thing")]
public sealed record NumberThing(Guid CommandId, string Code) : Command(CommandId);

[ContractName("toy-add-only.touch-pack")]
public sealed record TouchPack(Guid CommandId, string Pack) : Command(CommandId);

/// <summary>Saves the toy module's internal row (#549: an internal record that is not on the add-only exempt list).</summary>
[ContractName("toy-add-only.save-row")]
public sealed record SaveRow(Guid CommandId, string Code, int Value) : Command(CommandId);

[ContractName("toy-add-only.started")]
public sealed record AdditionsStarted(string Pack, IReadOnlyList<string> FollowUps) : Event;

[ContractName("toy-add-only.thing-made")]
public sealed record ThingMade(string Code) : Event;

[ContractName("toy-add-only.thing-renamed")]
public sealed record ThingRenamed(string Code, string Name) : Event;

[ContractName("toy-add-only.pack-touched")]
public sealed record PackTouched(string Pack) : Event;

public sealed record ThingState(string Code, string Name);

public sealed record SettingState(string Code, string Value);

public sealed record RowState(string Code, int Value);

public sealed record PackRuns(int Runs);

public sealed record ThingIndex(IReadOnlyList<string> Codes);

public sealed class AddOnlyToyModule : IModule
{
    public const string Series = "toy-add-only";

    public static readonly StreamId IndexRow = StreamId.For("toy-add-only.index", "all");

    public string Name => "toy-add-only";

    public static StreamId Thing(string code) => StreamId.For("toy-add-only.thing", code);

    public static StreamId Setting(string code) => StreamId.For("toy-add-only.setting", code);

    public static StreamId Pack(string pack) => StreamId.For("toy-add-only.pack", pack);

    public static StreamId Row(string code) => StreamId.For("toy-add-only.row", code);

    public void Register(IModuleBuilder builder) => builder
        .Event<AdditionsStarted>()
        .Event<ThingMade>()
        .Event<ThingRenamed>()
        .Event<PackTouched>()
        .Projection<PackRuns>("toy-add-only.pack", (state, e) => new PackRuns((state?.Runs ?? 0) + 1))
        .Projection<ThingState>("toy-add-only.thing", (state, e) => e switch
        {
            ThingMade m => new ThingState(m.Code, m.Code),
            ThingRenamed r => state! with { Name = r.Name },
            _ => state,
        })
        .Record<SettingState>("toy-add-only.setting")
        .InternalRecord<RowState>("toy-add-only.row")
        .SyncProjection<ThingMade, ThingIndex>("toy-add-only.index", _ => "all", (state, e) => new ThingIndex([.. state?.Codes ?? [], e.Code]))
        .Handle<StartAdditions>((c, _) => Decision.Emit(Pack(c.Pack), new AdditionsStarted(c.Pack, c.FollowUps)))
        .Handle<MakeThing>((c, reads) => reads.Get<ThingState>(Thing(c.Code)) is not null
            ? Decision.Refuse(new TypedError("toy-add-only.exists", "Exists.", "code", "unique"))
            : Decision.Emit(Thing(c.Code), new ThingMade(c.Code)))
        .Handle<RenameThing>((c, _) => Decision.Emit(Thing(c.Code), new ThingRenamed(c.Code, "renamed")))
        .Handle<SaveSetting>((c, _) => Decision.Save(Setting(c.Code), new SettingState(c.Code, c.Value)))
        .Handle<PostThing>((c, _) => Decision.Emit(Thing(c.Code), new ThingMade(c.Code))
            .AndPost(new JournalEntryBuilder(new DateOnly(2026, 11, 5), new Currency("EUR", 2)).Debit("1000", 1m).Credit("2000", 1m).Build()))
        .Handle<NumberThing>((c, reads) => Decision.WithNumber(Series, n => Decision.Emit(Thing(c.Code), new ThingMade(c.Code + n.Value))))
        .Handle<TouchPack>((c, _) => Decision.Emit(Pack(c.Pack), new PackTouched(c.Pack)))
        .Handle<SaveRow>((c, _) => Decision.Save(Row(c.Code), new RowState(c.Code, c.Value)))
        .React(new FollowUps());

    /// <summary>Adds one command per follow-up, with ids derived from the start command, so simulate and execute agree.</summary>
    private sealed class FollowUps : ISyncReactor<AdditionsStarted>
    {
        public IEnumerable<Command> React(AdditionsStarted @event, IReadContext reads)
        {
            var i = 0;
            foreach (var followUp in @event.FollowUps)
            {
                var id = DerivedIds.For(reads.Context.Tenant, "toy-add-only", @event.Pack, followUp, (i++).ToString(System.Globalization.CultureInfo.InvariantCulture));
                var parts = followUp.Split(':');
                var code = parts.Length > 1 ? parts[1] : "";
                yield return parts[0] switch
                {
                    "make" => new MakeThing(id, code),
                    "rename" => new RenameThing(id, code),
                    "save" => new SaveSetting(id, code, "b"),
                    "post" => new PostThing(id, code),
                    "number" => new NumberThing(id, code),
                    "touch-pack" => new TouchPack(id, @event.Pack),
                    "row" => new SaveRow(id, code, 2),
                    "define" => new DefineNumberSeries(id, code, code + "-", 0),
                    "index" => new IndexNumberSeriesPrefixes(id, [code]),
                    "start-again" => new StartAdditions(id, @event.Pack, []),
                    _ => throw new InvalidOperationException("Unknown follow-up " + followUp),
                };
            }
        }
    }
}
