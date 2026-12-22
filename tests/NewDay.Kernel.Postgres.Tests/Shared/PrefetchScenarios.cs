using CsCheck;
using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Tests.Toy.PrefetchToyModule;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>Everything a caller, the audit trail and phase 2 see of a result, for "the same with and without the hint".</summary>
public static class PrefetchOutcome
{
    /// <summary>
    /// The outcome as canonical text: what every step decided (<see cref="Canon.Steps"/>), its records and warnings, and its
    /// read set, read by read in the recorded order with the version or value read.
    /// </summary>
    public static string Of(ExecutionResult result) => Canon.Json(new
    {
        result.Mode,
        result.Committed,
        result.Duplicate,
        result.Succeeded,
        Steps = Canon.Steps(result),
        Records = result.Steps.SelectMany(s => s.Records).ToArray(),
        Warnings = result.Steps.SelectMany(s => s.Warnings).ToArray(),
        Reads = result.Steps.Select(s => s.Reads.Select(r => r.GetType().Name + " " + r).ToArray()).ToArray(),
    });

    /// <summary>The outcome, or the type and message of the exception <paramref name="run"/> ended with.</summary>
    public static async Task<string> OrFailureAsync(Func<Task<ExecutionResult>> run)
    {
        try
        {
            return Of(await run());
        }
        catch (Exception failure) when (failure is not Xunit.Sdk.XunitException and not OperationCanceledException)
        {
            return failure.GetType().FullName + ": " + failure.Message;
        }
    }
}

/// <summary>
/// #786, docs/adr/0047-prefetch-hint.md on both kernels: "a handler with the call and one without it give the same decision,
/// events, read set (same reads in the same order), footprint count, conflicts and simulate result". Every test runs the same
/// commands (same ids) on two fresh kernels, one whose toy module gives the hints of its command and one whose module
/// skips them, and compares <see cref="PrefetchOutcome"/>.
/// </summary>
/// <param name="start">Starts a fresh kernel with a footprint limit (null: the default) and the modules.</param>
public abstract class PrefetchScenarios(Func<int?, IModule[], Task<IKernelUnderTest>> start)
{
    private static Guid Id() => Guid.NewGuid();

    /// <summary>A kernel that gives the hints and one that skips them, with the same givens.</summary>
    private sealed record Pair(IKernelUnderTest Hinted, IKernelUnderTest Plain) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await Hinted.DisposeAsync();
            await Plain.DisposeAsync();
        }

        /// <summary>Simulates, then executes one plan on both; all four agree. Returns the hinted execution.</summary>
        public async Task<ExecutionResult> RunAsync(params Command[] commands)
        {
            var plan = CommandPlan.Of(commands);
            var before = await Canon.StateAsync(Hinted);
            var simulated = await Hinted.SimulateAsync(plan);
            Assert.Equal(PrefetchOutcome.Of(await Plain.SimulateAsync(plan)), PrefetchOutcome.Of(simulated));
            Assert.Equal(before, await Canon.StateAsync(Hinted));

            var hinted = await Hinted.ExecuteAsync(plan);
            Assert.Equal(PrefetchOutcome.Of(await Plain.ExecuteAsync(plan)), PrefetchOutcome.Of(hinted));
            if (!hinted.Duplicate)
            {
                // Design rule 3: the simulation took the same path.
                Assert.Equal(Canon.Steps(hinted), Canon.Steps(simulated));
            }

            return hinted;
        }

        public async Task AssertSameStateAsync()
        {
            Assert.Equal(await Canon.StateAsync(Plain), await Canon.StateAsync(Hinted));
            Assert.Equal(Canon.Streams(await Hinted.ReplayAsync()), Canon.Streams(await Hinted.StreamsAsync()));
        }
    }

    private async Task<Pair> StartAsync(int? limit = null)
    {
        var pair = new Pair(await start(limit, [new PrefetchToyModule(hints: true)]), await start(limit, [new PrefetchToyModule(hints: false)]));
        foreach (var given in new[] { new RunCells(Id(), [Add(3m, "a"), Add(5m, "b"), Add(7m, "c")]), new RunCells(Id(), [Add(4m, "a")]) })
        {
            await pair.Hinted.GivenAsync(given);
            await pair.Plain.GivenAsync(given);
        }

        return pair;
    }

    private static IReadOnlyList<CellReading> Readings(ExecutionResult result) =>
        [.. result.Events.Select(e => e.Event).OfType<CellsRead>().SelectMany(r => r.Readings)];

    [Fact]
    public async Task Reads_after_a_hint_answer_and_record_what_they_would_have_without_it()
    {
        // [SCENARIO] ADR 0047 Decision: a hint for a, b and a cell that does not exist, then all three forms of read. The
        // answers are the committed ones (a 7 in 2 additions, b 5, nothing), and the read set is the unhinted one.
        await using var pair = await StartAsync();

        var result = await pair.RunAsync(new RunCells(Id(), [Hint("a", "b", "none"), Get("b", "a", "none"), Use("a"), Versioned("a", "none")]));

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal(
            [new("b", 5m, 1, null), new("a", 7m, 2, null), new("none", null, null, null), new("a", 7m, null, null), new("a", 7m, 2, 2), new("none", null, null, 0)],
            Readings(result));
        Assert.Contains(result.Steps[0].Reads, r => r.ToString() == Cell("none") + "@0"); // the read, not the hint, records the absence
        await pair.AssertSameStateAsync();
    }

    [Fact]
    public async Task Empty_lists_duplicates_default_ids_unregistered_categories_and_read_streams_are_allowed()
    {
        // [SCENARIO] ADR 0047 "Input" and "a category without a registered projection": none of them fails, records or changes
        // a thing when it is only named.
        await using var pair = await StartAsync();

        var result = await pair.RunAsync(new RunCells(
            Id(),
            [Hint(), Get("a"), Hint("a", "a", DefaultKey, "b", DefaultKey, "b", UnknownKey, UnknownKey), Hint(DefaultKey), Hint(UnknownKey), Get("b"), Hint("a", "b"), Get("a")]));

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal([new("a", 7m, 2, null), new("b", 5m, 1, null), new("a", 7m, 2, null)], Readings(result));
        Assert.DoesNotContain(result.Steps[0].Reads, r => r.Stream == default || r.Stream.Category == UnknownCategory);
        await pair.AssertSameStateAsync();
    }

    [Theory]
    [InlineData(CellOpKind.Get)]
    [InlineData(CellOpKind.Use)]
    [InlineData(CellOpKind.GetWithVersion)]
    public async Task Reading_a_hinted_stream_of_an_unregistered_category_fails_as_an_unhinted_read(CellOpKind read)
    {
        // [SCENARIO] ADR 0047 "If it is read, it answers or fails exactly as an unhinted read".
        await using var pair = await StartAsync();
        var plan = CommandPlan.Of(new RunCells(Id(), [Hint("a", "b", UnknownKey), new CellOp(read, [UnknownKey])]));

        foreach (var execute in new[] { false, true })
        {
            var hinted = await PrefetchOutcome.OrFailureAsync(() => execute ? pair.Hinted.ExecuteAsync(plan) : pair.Hinted.SimulateAsync(plan));
            var plain = await PrefetchOutcome.OrFailureAsync(() => execute ? pair.Plain.ExecuteAsync(plan) : pair.Plain.SimulateAsync(plan));
            Assert.Equal(plain, hinted);
        }

        await pair.AssertSameStateAsync();
    }

    [Fact]
    public async Task A_refusal_after_a_hint_is_the_same_typed_error_and_writes_nothing()
    {
        // [SCENARIO] ADR 0047 "the same decision": b holds 5, 6 are needed.
        await using var pair = await StartAsync();
        var before = await Canon.StateAsync(pair.Hinted);

        var result = await pair.RunAsync(new RunCells(Id(), [Hint("a", "b", "c"), Require(6m, "a", "b"), Add(1m, "a")]));

        Assert.False(result.Committed);
        var error = Assert.Single(result.Errors);
        Assert.Equal(("prefetch-toy.too-little", "ops", "cell-holds-amount"), (error.Code, error.Field, error.Rule));
        Assert.Equal(before, await Canon.StateAsync(pair.Hinted));
    }

    [Fact]
    public async Task A_later_step_sees_the_changes_of_an_earlier_step_of_its_plan_whether_or_not_it_hints_them()
    {
        // [SCENARIO] ADR 0047 "Earlier steps of the plan win": step 1 adds 10 to a and creates d; step 2 names a, b and d
        // before it reads them. It must see a 17 and d 10, not the committed 7 and nothing; the recorded reads stay the
        // committed versions. Step 1 also named a and d itself, so the view held their committed rows already.
        await using var pair = await StartAsync();

        var result = await pair.RunAsync(
            new RunCells(Id(), [Hint("a", "d"), Add(10m, "a", "d")]),
            new RunCells(Id(), [Hint("a", "b", "d"), Versioned("a", "b", "d")]),
            new RunCells(Id(), [Hint("a", "b", "d"), Require(17m, "a"), Add(1m, "b")]));

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal([new("a", 17m, 3, 3), new("b", 5m, 1, 1), new("d", 10m, 1, 1)], Readings(result));
        var reads = result.Steps[1].Reads.Select(r => r.ToString()).ToArray();
        Assert.Contains(Cell("a") + "@2", reads);
        Assert.Contains(Cell("d") + "@0", reads);
        await pair.AssertSameStateAsync();
    }

    [Fact]
    public async Task Hinted_streams_that_are_not_read_do_not_count_towards_the_plans_footprint()
    {
        // [SCENARIO] ADR 0047 "adds nothing to the plan's footprint": with a limit of 20 names, a command that names 300
        // cells and reads two commits. Control: reading 30 of them is refused kernel.plan-too-large, hinted or not.
        await using var pair = await StartAsync(limit: 20);
        var many = Enumerable.Range(0, 300).Select(i => FormattableString.Invariant($"m{i}")).ToArray();

        var fits = await pair.RunAsync(new RunCells(Id(), [Hint([.. many, "a", "b"]), Get("a", "b")]));
        Assert.True(fits.Committed, Canon.Json(fits.Errors));

        var over = await pair.RunAsync(new RunCells(Id(), [Hint(many), Get([.. many.Take(30)])]));
        Assert.Equal(KernelErrorCodes.PlanTooLarge, Assert.Single(over.Errors).Code);
    }

    [Fact]
    public async Task The_largest_read_set_that_fits_the_footprint_is_the_same_with_and_without_the_hint()
    {
        // [SCENARIO] ADR 0047 "same ... footprint count": with a limit of 20 names, growing reads (all of them hinted, with
        // duplicates, a default id and unread cells) are accepted up to the same count and refused from the same one on.
        await using var pair = await StartAsync(limit: 20);
        var firstRefused = 0;
        for (var n = 10; n <= 21 && firstRefused == 0; n++)
        {
            var read = Enumerable.Range(0, n).Select(i => FormattableString.Invariant($"m{i}")).ToArray();
            var result = await pair.RunAsync(new RunCells(Id(), [Hint([.. read, .. read, DefaultKey, "u1", "u2", "u3"]), Get(read)]));
            firstRefused = result.Committed ? 0 : n;
        }

        Assert.InRange(firstRefused, 12, 20); // the kernel's own names, the guard and the report count too, so below 21
    }

    [Fact]
    public async Task More_than_a_thousand_streams_are_no_error_and_all_of_them_read_right()
    {
        // [SCENARIO] ADR 0047 "Bound": 1,003 distinct cells named; the first, the thousandth, the one after it and the last
        // are read. c (7) stands after the bound, a (7) and b (5) inside it.
        await using var pair = await StartAsync();
        var fill = Enumerable.Range(0, IReadContext.MaxPrefetch).Select(i => FormattableString.Invariant($"m{i}")).ToArray();
        string[] keys = ["a", .. fill.Take(998), "b", "c", "none", "last"];
        Assert.Equal(IReadContext.MaxPrefetch + 3, keys.Distinct().Count());

        var result = await pair.RunAsync(new RunCells(Id(), [Hint(keys), Get("a", "b", "c", "none", "last", "m0", "m997")]));

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal([7m, 5m, 7m, null, null, null, null], Readings(result).Select(r => r.Sum));
    }

    /// <summary>
    /// A plan whose second step names exactly 1,000 streams that count towards the bound, then two more: a (read already),
    /// c (changed by the first step), b and 997 cells that do not exist, among 50 default ids and 50 repeats of b, which do
    /// not count. It then reads b, the 997 and the two after the bound.
    /// </summary>
    public static CellOp[][] FullBound()
    {
        string[] fill = [.. Enumerable.Range(0, IReadContext.MaxPrefetch - 3).Select(i => FormattableString.Invariant($"m{i}"))];
        return
        [
            [Add(10m, "c")],
            [
                Get("a"),
                Hint([.. Enumerable.Repeat(DefaultKey, 50), "a", "c", .. Enumerable.Repeat("b", 51), .. fill, "after1", "after2"]),
                Get(["b", "c", .. fill, "after1", "after2"]),
            ],
        ];
    }

    [Fact]
    public async Task Default_ids_and_repeats_do_not_count_towards_the_bound_and_every_other_stream_does()
    {
        // [SCENARIO] ADR 0047 "Bound" (ruling on #786): the bound changes no answer and no recorded read, whatever counts. How
        // many are loaded together on PostgreSQL is the case "what counts towards the bound" of PrefetchPostgresTests.
        await using var pair = await StartAsync();

        var result = await pair.RunAsync([.. FullBound().Select(ops => new RunCells(Id(), ops))]);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        var sums = Readings(result).Select(r => r.Sum).ToArray();
        Assert.Equal(1 + 2 + (IReadContext.MaxPrefetch - 3) + 2, sums.Length);
        Assert.Equal([7m, 5m, 17m], sums.Take(3));
        Assert.All(sums.Skip(3), Assert.Null);
        await pair.AssertSameStateAsync();
    }

    [Fact]
    public async Task Null_is_an_argument_null_exception_in_a_command_and_in_a_committed_read()
    {
        // [SCENARIO] ADR 0047 "null is an ArgumentNullException in the kernels' context, in memory and in PostgreSQL alike".
        await using var pair = await StartAsync();

        var refused = await pair.Hinted.ExecuteAsync(new RunCells(Id(), [new CellOp(CellOpKind.HintNull, [])]));
        Assert.Equal(("prefetch-toy.null-refused", "streams"), (Assert.Single(refused.Errors).Code, refused.Errors[0].Field));

        await Assert.ThrowsAsync<ArgumentNullException>(() => ((ICommittedReads)pair.Hinted.Kernel).ReadCommittedAsync(
            Ctx,
            reads =>
            {
                reads.Prefetch(null!);
                return 0;
            },
            Ct));
    }

    [Fact]
    public async Task Retrying_a_command_that_hints_is_a_duplicate_with_the_stored_result()
    {
        // [SCENARIO] Idempotent retries: the same command id again writes nothing, with hints as without.
        await using var pair = await StartAsync();
        var command = new RunCells(Id(), [Hint("a", "b"), Get("a", "b"), Add(1m, "a")]);
        var first = await pair.RunAsync(command);
        var before = await Canon.StateAsync(pair.Hinted);

        var again = await pair.Hinted.ExecuteAsync(command);

        Assert.True(again.Duplicate);
        Assert.Equal(Canon.Steps(first), Canon.Steps(again));
        Assert.Equal(before, await Canon.StateAsync(pair.Hinted));
    }

    // ---- the invariant as a property ----------------------------------------------------------------------------------

    private static readonly string[] Keys = ["k0", "k1", "k2", "k3", "k4", "k5", Guard];

    private static readonly string[] HintKeys = [.. Keys, DefaultKey, UnknownKey, "never"];

    private static readonly Gen<CellOp> Op = Gen.Select(Gen.Int[0, 9], Gen.Int[0, 99].Array[1, 5], Gen.Int[-2, 9]).Select((kind, picks, amount) =>
    {
        string[] keys = [.. picks.Select(p => Keys[p % Keys.Length])];
        return kind switch
        {
            < 4 => Hint([.. picks.Select(p => HintKeys[p % HintKeys.Length])]),
            4 => Get(keys),
            5 => Use(keys),
            6 => Versioned(keys),
            7 => Require(amount, keys[0]),
            _ => Add(amount, [.. keys.Take(2)]),
        };
    });

    /// <summary>Plans of one to three commands of one to six instructions: hints of random cells at random places.</summary>
    private static readonly Gen<CellOp[][][]> Plans = Op.Array[1, 6].Array[1, 3].Array[1, 8];

    /// <summary>How many random histories the property runs.</summary>
    protected virtual int Iterations => 150;

    [Fact]
    public Task Property_random_plans_give_the_same_results_read_sets_and_state_with_and_without_their_hints() =>
        Check.SampleAsync(
            Plans,
            async plans =>
            {
                // [SCENARIO] ADR 0047 as an invariant: for random histories of plans whose handlers name random streams at
                // random places (read before, changed by an earlier step, absent, default, unregistered, never read), every
                // simulation, execution, read set and the final state are those of the same history without the hints.
                await using var pair = await StartAsync();
                foreach (var plan in plans)
                {
                    await pair.RunAsync([.. plan.Select(ops => new RunCells(Id(), ops))]);
                }

                await pair.AssertSameStateAsync();
            },
            iter: Iterations,
            threads: 1,
            print: plans => Canon.Json(plans));
}

/// <summary>The hint on the in-memory kernel, where it does nothing.</summary>
public sealed class InMemoryPrefetchScenarios() : PrefetchScenarios((limit, modules) => Task.FromResult<IKernelUnderTest>(new InMemoryUnderTest(
    limit is { } l ? new InMemoryKernel(ModuleCatalog.Build(modules)) { MaxPlanFootprint = l } : new InMemoryKernel(ModuleCatalog.Build(modules)))));

/// <summary>The hint on the PostgreSQL kernel (a database per kernel, shared server).</summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresPrefetchScenarios(PostgresServer server)
    : PrefetchScenarios((limit, modules) => new PostgresKernelFactory(server, limit is { } l ? new PostgresKernelOptions { MaxPlanFootprint = l } : null).StartAsync(modules))
{
    protected override int Iterations => 15;
}
