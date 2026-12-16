using System.Globalization;
using NewDay.Kernel.Testing;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// #318, docs/specs/slice-4/period-close.md §6 and decision 17: the plan footprint (the distinct names a plan reads,
/// appends to, saves, folds, draws from, plus the period calendar when it posts) and its limit
/// (<c>MaxPlanFootprint</c>): a plan over it is refused <c>kernel.plan-too-large</c> at the step where it first goes
/// over, in simulate as in execute, with nothing written. PC70–PC74 and PC92 (i) on both kernels; the state-aware keyed
/// synchronous projection overload of decision 20 on both kernels.
/// </summary>
/// <param name="start">Starts a fresh kernel with a footprint limit (null: no option set) and the modules.</param>
public abstract class PlanFootprintScenarios(Func<int?, IModule[], Task<IKernelUnderTest>> start)
{
    /// <summary>The limit the spec's givens set (§6: "the limit set to 20 in the kernel options").</summary>
    private const int Limit = 20;

    private static Guid Id() => Guid.NewGuid();

    private static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);

    private Task<IKernelUnderTest> ToyAsync(int? limit = Limit) => start(limit, [new FootprintToyModule()]);

    /// <summary>
    /// The distinct names a result's steps touched as the spec counts them (decision 17): the streams read (number draws
    /// are reads of their series), appended to and saved, plus the company's period calendar when a step posted.
    /// </summary>
    public static HashSet<StreamId> Names(ExecutionResult result)
    {
        var names = new HashSet<StreamId>();
        foreach (var step in result.Steps)
        {
            names.UnionWith(step.Reads.Select(r => r.Stream));
            names.UnionWith(step.Events.Select(e => e.Stream));
            names.UnionWith(step.Records.Select(r => r.Record));
            if (step.JournalEntries.Count > 0)
            {
                names.Add(Periods.Calendar(Ctx.Company));
            }
        }

        return names;
    }

    /// <summary>
    /// The names the kernel itself adds to a <c>toy.read-many</c> step beyond the toy's own <c>toy.s/*</c> reads and its
    /// <c>toy.out</c> append (PC70: "n = 19 when the kernel records no read of its own for the step; any it records
    /// counts"), measured on a one-stream read far under the limit. Erratum item 7 (#318): when the gate checks the archive
    /// (a company is set, the actor is not System, the command is not allowed in an archived company), the plan reads
    /// <c>company-archive/{company}</c>, one name for the whole plan; the test context is a person in a company, so that
    /// name is among them.
    /// </summary>
    private static async Task<int> KernelOwnNamesAsync(IKernelUnderTest kernel)
    {
        var probe = await kernel.SimulateAsync(new ReadMany(Id(), 1));
        Assert.True(probe.Succeeded, $"A one-stream read is far under the limit: {Canon.Json(probe.Errors)}");
        var names = Names(probe);
        Assert.Contains(CompanyArchive.RecordOf(Ctx.Company), names);
        var own = names.Count - 2;
        Assert.True(own >= 1, "The probe touches toy.s/1, its toy.out stream and the kernel's company-archive read.");
        return own;
    }

    /// <summary>Asserts the result is the footprint refusal of the spec (decision 17) and that the refused step recorded no reads.</summary>
    public static void AssertTooLarge(ExecutionResult result, int limit, string command)
    {
        Assert.False(result.Committed, "A plan over the footprint limit must not commit.");
        Assert.False(result.Succeeded, $"A plan over the footprint limit must be refused, but got events {Canon.Json(result.Events)}.");
        var error = Assert.Single(result.Errors);
        Assert.Equal(KernelErrorCodes.PlanTooLarge, error.Code);
        Assert.Null(error.Field);
        Assert.Equal("plan-footprint", error.Rule);
        Assert.Null(error.Suggestion);
        Assert.Equal(
            Canon.Json(new SortedDictionary<string, string>(StringComparer.Ordinal) { ["command"] = command, ["limit"] = Text(limit) }),
            Canon.Json(error.Args));

        // "The read that would make the count limit + 1 is not served ... (the refused step records no reads)."
        Assert.Empty(result.Steps[^1].Reads);
        Assert.Empty(result.Steps[^1].Events);
    }

    /// <summary>Simulates, then executes the same commands (fresh ids for the simulation), and asserts both give the same events and errors.</summary>
    private static async Task<ExecutionResult> SimulateThenExecuteAsync(IKernelUnderTest kernel, Func<Command[]> commands)
    {
        var before = (await kernel.LogAsync()).Count;
        var simulated = await kernel.SimulateAsync(commands());
        Assert.Equal(before, (await kernel.LogAsync()).Count);
        var executed = await kernel.ExecuteAsync(commands());
        Assert.Equal(executed.Succeeded, simulated.Succeeded);
        Assert.Equal(Canon.Json(simulated.Errors), Canon.Json(executed.Errors));
        Assert.Equal(simulated.Events.Select(e => e.Event.GetType()), executed.Events.Select(e => e.Event.GetType()));
        return executed;
    }

    // ---- PC70 ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task PC70_a_plan_of_footprint_20_commits_and_one_more_name_is_refused_plan_too_large()
    {
        // [SCENARIO] PC70: limit 20; toy.read-many with n so the footprint is exactly 20 commits; n + 1 is refused with
        // kernel.plan-too-large (field null, rule plan-footprint, no suggestion, args limit 20 and command toy.read-many),
        // nothing written; simulating each gives exactly the same result.
        await using var kernel = await ToyAsync();
        var n = Limit - 1 - await KernelOwnNamesAsync(kernel);

        var fits = new ReadMany(Id(), n);
        var simulatedFit = await kernel.SimulateAsync(fits with { CommandId = Id() });
        var committed = await kernel.ExecuteAsync(fits);
        Assert.True(committed.Committed, $"Footprint {Limit} is not over the limit {Limit}: {Canon.Json(committed.Errors)}");
        Assert.Equal(Limit, Names(committed).Count);
        Assert.True(simulatedFit.Succeeded, $"The simulation must accept what execution accepts: {Canon.Json(simulatedFit.Errors)}");
        Assert.Equal(Canon.Json(committed.Events.Select(e => e.Event)), Canon.Json(simulatedFit.Events.Select(e => e.Event)));

        var logBefore = (await kernel.LogAsync()).Count;
        var over = new ReadMany(Id(), n + 1);
        var simulatedOver = await kernel.SimulateAsync(over with { CommandId = Id() });
        var refused = await kernel.ExecuteAsync(over);

        AssertTooLarge(refused, Limit, "toy.read-many");
        AssertTooLarge(simulatedOver, Limit, "toy.read-many");
        Assert.Equal(Canon.Json(refused.Errors), Canon.Json(simulatedOver.Errors));
        Assert.Equal(logBefore, (await kernel.LogAsync()).Count);
        Assert.Equal(0, (await kernel.LoadAsync(FootprintToyModule.Out(over.CommandId))).Version);
    }

    [Fact]
    public async Task PC70_a_refused_plan_is_not_stored_as_committed_and_a_later_command_commits()
    {
        // [SCENARIO] PC70 (edge): the refusal is a refusal like any other: the same ids again are refused again (not a
        // stored duplicate of a commit), and the kernel is not left in a state that refuses a small command afterwards.
        await using var kernel = await ToyAsync();
        var over = new ReadMany(Id(), Limit + 5);

        AssertTooLarge(await kernel.ExecuteAsync(over), Limit, "toy.read-many");
        var again = await kernel.ExecuteAsync(over);
        AssertTooLarge(again, Limit, "toy.read-many");
        Assert.False(again.Duplicate);

        var small = await kernel.ExecuteAsync(new ReadMany(Id(), 3));
        Assert.True(small.Committed, Canon.Json(small.Errors));
    }

    // ---- PC71 ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task PC71_a_name_read_many_times_counts_once()
    {
        // [SCENARIO] PC71: toy.read-many reading toy.s/1 thirty times commits under limit 20 (a name counts once).
        await using var kernel = await ToyAsync();

        var result = await SimulateThenExecuteAsync(kernel, () => [new ReadMany(Id(), 1, Repeat: 30)]);

        Assert.True(result.Committed, Canon.Json(result.Errors));
    }

    [Fact]
    public async Task PC71_a_name_read_and_written_counts_once()
    {
        // [SCENARIO] PC71: a command that reads toy.s/1…n and appends an event to each of them counts each stream once:
        // it commits under limit 20 with footprint 20. The spec says n = 20, which assumes the kernel records no read of
        // its own; it records one (the company-archive value read of every step, PC70: "any it records counts"), so n is
        // 20 minus the kernel's own names. Counting a read and a write of one stream twice would make it 2n + own > 20.
        await using var kernel = await ToyAsync();
        var n = Limit - await KernelOwnNamesAsync(kernel);

        var result = await SimulateThenExecuteAsync(kernel, () => [new ReadWriteMany(Id(), n)]);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal(Limit, Names(result).Count);
        Assert.Equal(n, (await kernel.LogAsync()).Count(e => e.Stream.Category == "toy.s"));
    }

    [Fact]
    public async Task PC71_writes_count_twenty_one_streams_written_are_refused()
    {
        // [SCENARIO] PC71: toy.write-many appends to n streams and each counts. Erratum item 7: n is taken as the limit minus
        // the kernel's own names (its company-archive read), so the plan that is one name over the limit writes
        // (20 − own + 1) streams and is refused kernel.plan-too-large with nothing written, and the control that writes
        // (20 − own) streams has footprint exactly 20 and commits. The spec's n = 21 is over the limit either way.
        await using var kernel = await ToyAsync();
        var fits = Limit - await KernelOwnNamesAsync(kernel);

        foreach (var over in new[] { fits + 1, 21 })
        {
            var result = await SimulateThenExecuteAsync(kernel, () => [new WriteMany(Id(), over)]);

            Assert.False(result.Committed);
            var error = Assert.Single(result.Errors);
            Assert.Equal((KernelErrorCodes.PlanTooLarge, "plan-footprint", (string?)null), (error.Code, error.Rule, error.Field));
            Assert.Equal(("toy.write-many", Text(Limit)), (error.Args!["command"], error.Args["limit"]));
            Assert.DoesNotContain(await kernel.LogAsync(), e => e.Stream.Category == "toy.w");
        }

        // Control: (limit − the kernel's own names) written streams fit: footprint 20, not over 20.
        var control = await SimulateThenExecuteAsync(kernel, () => [new WriteMany(Id(), fits)]);
        Assert.True(control.Committed, Canon.Json(control.Errors));
        Assert.Equal(Limit, Names(control).Count);
        Assert.Equal(fits, (await kernel.LogAsync()).Count(e => e.Stream.Category == "toy.w"));
    }

    [Fact]
    public async Task PC71_a_number_series_counts_once_however_many_numbers_are_drawn()
    {
        // [SCENARIO] PC71: drawing 25 numbers from one series counts the series once: the plan commits under limit 20 and
        // the series advances by 25.
        await using var kernel = await ToyAsync();
        await kernel.GivenAsync(new DefineNumberSeries(Id(), FootprintToyModule.Series, "F-", 4));

        var result = await SimulateThenExecuteAsync(kernel, () => [new DrawMany(Id(), 25)]);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal(25, Assert.IsType<Drawn>(Assert.Single(result.Events).Event).Numbers.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(25, await kernel.LastSequenceAsync(Ctx.Company, FootprintToyModule.Series));
    }

    [Fact]
    public async Task PC71_the_period_calendar_counts_when_a_step_posts_even_without_a_calendar()
    {
        // [SCENARIO] PC71: a company without a period calendar (any date posts) still counts the calendar's name for a
        // posting step. A posting whose footprint without the calendar is 20 is refused (the calendar makes 21); one
        // whose footprint without it is 19 commits.
        await using var kernel = await ToyAsync();
        var date = new DateOnly(2026, 11, 5);
        var probe = await kernel.SimulateAsync(new PostMany(Id(), 1, date));
        Assert.True(probe.Succeeded, $"A company without a calendar takes any date: {Canon.Json(probe.Errors)}");
        var withoutCalendar = Names(probe).Count(n => n != Periods.Calendar(Ctx.Company));
        var n20 = 1 + (Limit - withoutCalendar);
        var n19 = n20 - 1;

        var refused = await SimulateThenExecuteAsync(kernel, () => [new PostMany(Id(), n20, date)]);
        AssertTooLarge(refused, Limit, "toy.post-many");
        Assert.Empty(await kernel.JournalAsync());

        var committed = await SimulateThenExecuteAsync(kernel, () => [new PostMany(Id(), n19, date)]);
        Assert.True(committed.Committed, $"Footprint 19 plus the calendar is 20: {Canon.Json(committed.Errors)}");
        Assert.Single(await kernel.JournalAsync());
    }

    // ---- PC72 ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task PC72_the_footprint_counts_over_the_whole_plan_and_the_step_that_goes_over_is_named()
    {
        // [SCENARIO] PC72: two toy.read-many steps reading toy.s/1…12 and toy.s/13…24 (26 names with their outputs, 27 with
        // the kernel's company-archive read) are refused at the second step (command toy.read-many, the second step's), and the first step's event is not
        // written.
        await using var kernel = await ToyAsync();
        var first = new ReadMany(Id(), 12);
        var second = new ReadMany(Id(), 12, From: 13);

        var simulated = await kernel.SimulateAsync(new ReadMany(Id(), 12), new ReadMany(Id(), 12, From: 13));
        var result = await kernel.ExecuteAsync(first, second);

        foreach (var outcome in new[] { simulated, result })
        {
            AssertTooLarge(outcome, Limit, "toy.read-many");
            Assert.Equal(2, outcome.Steps.Count); // Refused at the second step, not before it.
            Assert.True(outcome.Steps[0].Succeeded);
        }

        Assert.Empty(await kernel.LogAsync());
        Assert.Equal(0, (await kernel.LoadAsync(FootprintToyModule.Out(first.CommandId))).Version);
    }

    [Fact]
    public async Task PC72_two_steps_reading_the_same_streams_count_them_once()
    {
        // [SCENARIO] PC72: the same plan with both steps reading toy.s/1…12 commits. Erratum item 7: its footprint is 15
        // (12 reads, two outputs and the kernel's company-archive read, one name for the whole plan), not 14. A kernel that
        // counted the second step's reads again would make it 27 and refuse it.
        await using var kernel = await ToyAsync();

        var result = await kernel.ExecuteAsync(new ReadMany(Id(), 12), new ReadMany(Id(), 12));

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal(2, result.Events.Count);
        var names = Names(result);
        Assert.Contains(CompanyArchive.RecordOf(Ctx.Company), names);
        Assert.Equal(15, names.Count);
    }

    [Fact]
    public async Task PC72_a_reactor_follow_up_counts_and_is_the_step_named_in_the_refusal()
    {
        // [SCENARIO] PC72: toy.chain whose sync follow-up reads toy.s/1…25 is refused with command toy.read-many (the
        // follow-up), and the chain's own event is not written.
        await using var kernel = await ToyAsync();
        var chain = new Chain(Id(), 25);

        var simulated = await kernel.SimulateAsync(new Chain(Id(), 25));
        var result = await kernel.ExecuteAsync(chain);

        AssertTooLarge(result, Limit, "toy.read-many");
        AssertTooLarge(simulated, Limit, "toy.read-many");
        Assert.Equal(2, result.Steps.Count);
        Assert.IsType<ReadMany>(result.Steps[1].Command);
        Assert.Empty(await kernel.LogAsync());

        // Control: a follow-up under the limit commits with its chain.
        var small = await kernel.ExecuteAsync(new Chain(Id(), 5));
        Assert.True(small.Committed, Canon.Json(small.Errors));
    }

    // ---- PC73 ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task PC73_a_plan_of_ten_thousand_reads_is_refused_in_simulate_and_execute()
    {
        // [SCENARIO] PC73 (both kernels): toy.read-many n = 10,000 is refused as PC70, in simulate and in execute. How
        // many streams it loaded is checked in memory (InMemoryPlanFootprintScenarios), where a counting view can sit under
        // the runner.
        await using var kernel = await ToyAsync();

        AssertTooLarge(await kernel.SimulateAsync(new ReadMany(Id(), 10_000)), Limit, "toy.read-many");
        AssertTooLarge(await kernel.ExecuteAsync(new ReadMany(Id(), 10_000)), Limit, "toy.read-many");
        Assert.Empty(await kernel.LogAsync());
    }

    // ---- PC74 ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task PC74_without_the_option_the_limit_is_the_default_5000()
    {
        // [SCENARIO] PC74: no option set → IPlanLimits.MaxPlanFootprint is CommandPlan.DefaultMaxPlanFootprint, 5,000.
        Assert.Equal(5_000, CommandPlan.DefaultMaxPlanFootprint);
        await using var kernel = await ToyAsync(limit: null);

        var limits = Assert.IsAssignableFrom<IPlanLimits>(kernel.Kernel);

        Assert.Equal(5_000, limits.MaxPlanFootprint);
    }

    [Fact]
    public async Task PC74_the_configured_limit_is_the_kernels_limit()
    {
        // [SCENARIO] PC74 (kernel option): the option sets IPlanLimits.MaxPlanFootprint, and the refusal names it.
        await using var kernel = await ToyAsync();

        Assert.Equal(Limit, Assert.IsAssignableFrom<IPlanLimits>(kernel.Kernel).MaxPlanFootprint);
        AssertTooLarge(await kernel.SimulateAsync(new ReadMany(Id(), Limit + 1)), Limit, "toy.read-many");
    }

    // ---- PC92 (i) ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task PC92_a_decision_rule_provider_that_reads_too_much_is_refused_plan_too_large_not_rule_provider_failed()
    {
        // [SCENARIO] PC92 (i): a toy decision rule bound to a provider that reads toy.s/1…25, asked by toy.ask-rule:
        // execute and simulate are refused kernel.plan-too-large (rule plan-footprint, limit 20, command toy.ask-rule),
        // never kernel.rule-provider-failed or kernel.policy-facts-failed; nothing written. The abort passes through the
        // rule engine like StreamNotLoadedException (rule-bindings decision 11).
        await using var kernel = await start(Limit, [new FootprintToyModule(), new FootprintRuleToyModule()]);
        await kernel.GivenAsync(new SetRuleBinding(Id(), FootprintRuleToyModule.SlotName, FootprintRuleToyModule.ReadingProvider));
        var logBefore = (await kernel.LogAsync()).Count;

        var simulated = await kernel.SimulateAsync(new AskRule(Id()));
        var executed = await kernel.ExecuteAsync(new AskRule(Id()));

        foreach (var result in new[] { simulated, executed })
        {
            Assert.DoesNotContain(result.Errors, e => e.Code is KernelErrorCodes.RuleProviderFailed or KernelErrorCodes.PolicyFactsFailed);
            AssertTooLarge(result, Limit, "toy.ask-rule");
        }

        Assert.Equal(logBefore, (await kernel.LogAsync()).Count);
    }

    [Fact]
    public async Task PC92_the_same_rule_bound_to_a_provider_that_reads_little_answers()
    {
        // [SCENARIO] PC92 (control): unbound, the rule's built-in answer reads nothing of toy.s and the command commits;
        // so the refusal above is the provider's footprint, not the rule machinery.
        await using var kernel = await start(Limit, [new FootprintToyModule(), new FootprintRuleToyModule()]);

        var executed = await kernel.ExecuteAsync(new AskRule(Id()));

        Assert.True(executed.Committed, Canon.Json(executed.Errors));
        Assert.Equal(0, Assert.IsType<RuleAnswered>(Assert.Single(executed.Events).Event).Answer);
    }

    // ---- Decision 20's kernel overload: a state-aware keyed synchronous projection --------------------------------------

    private static async Task<KfGroupRow?> GroupAsync(IKernelUnderTest kernel, string group) =>
        await kernel.StateAsync<KfGroupRow>(KeyedFoldToyModule.Group(group));

    private static string Items(KfGroupRow? row) => string.Join(",", row?.Items ?? []);

    [Fact]
    public async Task Keyed_overload_moves_an_item_between_rows_by_its_state_when_the_event_names_no_row()
    {
        // [SCENARIO] Decision 20 (kernel API): the key function sees the stream's state before and after the event, so
        // closing (an event that names no group) takes the item out of its group's row, reopening puts it back, and a
        // move takes it out of one row and into another in one event.
        await using var kernel = await start(null, [new KeyedFoldToyModule()]);
        await kernel.GivenAsync(new OpenKfItem(Id(), "A", "g1"), new OpenKfItem(Id(), "B", "g1"), new OpenKfItem(Id(), "C", "g2"));
        Assert.Equal(("A,B", "C"), (Items(await GroupAsync(kernel, "g1")), Items(await GroupAsync(kernel, "g2"))));

        await kernel.GivenAsync(new CloseKfItem(Id(), "A"));
        Assert.Equal("B", Items(await GroupAsync(kernel, "g1")));

        await kernel.GivenAsync(new ReopenKfItem(Id(), "A"));
        Assert.Equal("A,B", Items(await GroupAsync(kernel, "g1")));

        await kernel.GivenAsync(new MoveKfItem(Id(), "B", "g2"));
        Assert.Equal(("A", "B,C"), (Items(await GroupAsync(kernel, "g1")), Items(await GroupAsync(kernel, "g2"))));
    }

    [Fact]
    public async Task Keyed_overload_an_event_that_gives_no_key_writes_no_row()
    {
        // [SCENARIO] Decision 19 "no key without a change": a note changes nothing a row stores, the key function returns
        // no key, and no row is written (the row's version does not move).
        await using var kernel = await start(null, [new KeyedFoldToyModule()]);
        await kernel.GivenAsync(new OpenKfItem(Id(), "A", "g1"));
        var before = await kernel.LoadAsync(KeyedFoldToyModule.Group("g1"));

        var noted = await kernel.ExecuteAsync(new NoteKfItem(Id(), "A"));

        Assert.True(noted.Committed, Canon.Json(noted.Errors));
        var after = await kernel.LoadAsync(KeyedFoldToyModule.Group("g1"));
        Assert.Equal(before.Version, after.Version);
        Assert.True(before.Version > 0);
    }

    [Fact]
    public async Task Keyed_overload_a_later_step_of_the_plan_sees_the_row_and_a_simulation_writes_nothing()
    {
        // [SCENARIO] Decision 20: same guarantees as the other synchronous projections: folded in the plan's overlay (a
        // later step reads it), written only by a commit.
        await using var kernel = await start(null, [new KeyedFoldToyModule()]);
        await kernel.GivenAsync(new OpenKfItem(Id(), "A", "g1"));

        var simulated = await kernel.SimulateAsync(new CloseKfItem(Id(), "A"), new CountKfGroup(Id(), "g1"));
        Assert.True(simulated.Succeeded, Canon.Json(simulated.Errors));
        Assert.Equal(0, Assert.IsType<KfGroupCounted>(simulated.Events[^1].Event).Items);
        Assert.Equal("A", Items(await GroupAsync(kernel, "g1")));

        var executed = await kernel.ExecuteAsync(new OpenKfItem(Id(), "B", "g1"), new CountKfGroup(Id(), "g1"));
        Assert.Equal(2, Assert.IsType<KfGroupCounted>(executed.Events[^1].Event).Items);
    }

    [Fact]
    public async Task Keyed_overload_replay_rebuilds_identical_rows()
    {
        // [SCENARIO] Decision 20: replaying the log rebuilds every row identical (content and version) to what the commits
        // wrote.
        await using var kernel = await start(null, [new KeyedFoldToyModule()]);
        await kernel.GivenAsync(
            new OpenKfItem(Id(), "A", "g1"), new OpenKfItem(Id(), "B", "g1"), new CloseKfItem(Id(), "A"), new NoteKfItem(Id(), "B"),
            new MoveKfItem(Id(), "B", "g2"), new ReopenKfItem(Id(), "A"), new OpenKfItem(Id(), "C", "g3"), new CloseKfItem(Id(), "C"));

        static string Rows(IReadOnlyDictionary<StreamId, StreamSnapshot> streams) => Canon.Json(streams
            .Where(s => s.Key.Category == KeyedFoldToyModule.GroupCategory)
            .OrderBy(s => s.Key.ToString(), StringComparer.Ordinal)
            .Select(s => new { Key = s.Key.ToString(), s.Value.Version, s.Value.State }));

        var live = Rows(await kernel.StreamsAsync());
        Assert.Contains("toy-kf.group/g2", live, StringComparison.Ordinal);
        Assert.Equal(live, Rows(await kernel.ReplayAsync()));
    }
}

/// <summary>PC70–PC74, PC92 (i) and the keyed overload on the in-memory kernel, plus PC73's count of loaded streams.</summary>
public sealed class InMemoryPlanFootprintScenarios() : PlanFootprintScenarios(StartInMemory)
{
    private static Task<IKernelUnderTest> StartInMemory(int? limit, IModule[] modules)
    {
        var kernel = limit is { } l
            ? new InMemoryKernel(ModuleCatalog.Build(modules)) { MaxPlanFootprint = l }
            : new InMemoryKernel(ModuleCatalog.Build(modules));
        return Task.FromResult<IKernelUnderTest>(new InMemoryUnderTest(kernel));
    }

    /// <summary>A state view that records every stream the runner loads from it.</summary>
    private sealed class CountingView(IStateView inner) : IStateView
    {
        private readonly HashSet<StreamId> _loaded = [];

        public IReadOnlyCollection<StreamId> Loaded => _loaded;

        public StreamSnapshot Load(StreamId stream)
        {
            _loaded.Add(stream);
            return inner.Load(stream);
        }

        public StreamSnapshot LoadVersion(StreamId record, long version) => inner.LoadVersion(record, version);
    }

    [Theory]
    [InlineData(ExecutionMode.Simulate)]
    [InlineData(ExecutionMode.Execute)]
    public void PC73_the_read_that_goes_over_the_limit_aborts_the_step_so_at_most_the_limit_is_loaded(ExecutionMode mode)
    {
        // [SCENARIO] PC73: limit 20, a counting state view under the plan runner; toy.read-many n = 10,000 is refused as
        // PC70 and at most 20 distinct toy.s streams were loaded for the plan: the 21st name aborted the step, so a
        // failing preview costs at most the limit, not the whole read set.
        var kernel = new InMemoryKernel(new FootprintToyModule());
        var view = new CountingView(kernel);
        var runner = new PlanRunner(kernel.Catalog, maxPlanFootprint: 20);

        var outcome = runner.Run(Ctx, CommandPlan.Of(new ReadMany(Guid.NewGuid(), 10_000)), view, kernel, mode);

        AssertTooLarge(outcome.ToResult(Guid.NewGuid(), mode, committed: false), 20, "toy.read-many");
        var loaded = view.Loaded.Count(s => s.Category == "toy.s");
        Assert.True(loaded <= 20, $"The runner loaded {loaded} toy.s streams for a plan whose limit is 20.");
    }
}

/// <summary>PC70–PC74, PC92 (i) and the keyed overload on the PostgreSQL kernel (a database per test, shared server).</summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresPlanFootprintScenarios(PostgresServer server)
    : PlanFootprintScenarios((limit, modules) => new PostgresKernelFactory(server, limit is { } l ? new PostgresKernelOptions { MaxPlanFootprint = l } : null).StartAsync(modules));
