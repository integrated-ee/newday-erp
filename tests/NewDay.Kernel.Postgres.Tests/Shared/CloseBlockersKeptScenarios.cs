using CsCheck;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Spec docs/specs/slice-4/period-close.md erratum #909, PC100–PC105: no module takes back or softens a close blocker another
/// module reported. Module A (<see cref="CloseTestModule"/>) reports what is raised; C changes the list it is given. On both
/// kernels; every close is simulated and executed.
/// </summary>
public abstract class CloseBlockersKeptScenarios(IKernelFactory factory, PropertyBudget budget)
{
    private static readonly DateOnly Nov1 = new(2026, 11, 1);
    private static readonly DateOnly Nov10 = new(2026, 11, 10);
    private static readonly DateOnly Nov30 = new(2026, 11, 30);

    private const string Pending = "close-a.cost-pending";

    private const string Note = "close-a.note";

    private static RaiseBlocker Raise(string code, string subject, bool hard = true) => new(Guid.NewGuid(), "a", code, hard, subject, Nov10);

    private static CloseBlocker Own(string code, string subject, CloseBlockerSeverity severity = CloseBlockerSeverity.Warning) =>
        new(severity, subject, new TypedError(code, "Test blocker.", "start", "step-done"));

    private async Task<IKernelUnderTest> NovemberAsync(IModule[] after, params Command[] raised)
    {
        var kernel = await factory.StartAsync([new CloseTestModule(), .. after]);
        await kernel.GivenAsync([new OpenPeriod(Guid.NewGuid(), Nov1, Nov30), .. raised]);
        return kernel;
    }

    private static async Task<PeriodStatus> StatusAsync(IKernelUnderTest kernel) =>
        Assert.Single((await kernel.StateAsync<PeriodCalendar>(Periods.Calendar(Ctx.Company)))!.Periods).Status;

    /// <summary>Simulates, then executes, the close of November; both must answer the same.</summary>
    private static async Task<ExecutionResult> CloseAsync(IKernelUnderTest kernel)
    {
        var before = await Canon.StateAsync(kernel);
        var close = new ClosePeriod(Guid.NewGuid(), Nov1);
        var simulated = await kernel.SimulateAsync(close);
        Assert.Equal(before, await Canon.StateAsync(kernel));
        var executed = await kernel.ExecuteAsync(close);
        Assert.Equal(Canon.Json(simulated.Errors), Canon.Json(executed.Errors));
        Assert.Equal(Canon.Steps(simulated), Canon.Steps(executed));
        return executed;
    }

    private static async Task RefusedAsync(IKernelUnderTest kernel, string module, string code, string subject)
    {
        var before = await Canon.StateAsync(kernel);

        var result = await CloseAsync(kernel);

        Assert.False(result.Committed);
        var error = Assert.Single(result.Errors);
        Assert.Equal((KernelErrorCodes.ProviderDroppedAnswer, "earlier-answers-kept", null), (error.Code, error.Rule, error.Field));
        Assert.Equal((PeriodSlots.CloseBlockers.Name, module), (error.Args?["slot"], error.Args?["provider"]));
        Assert.Contains(code, error.Args!["problem"], StringComparison.Ordinal);
        Assert.Contains(subject, error.Args["problem"], StringComparison.Ordinal);
        Assert.Equal(before, await Canon.StateAsync(kernel));
        Assert.Equal(PeriodStatus.Open, await StatusAsync(kernel));
    }

    [Theory]
    [InlineData("drops the hard one", Pending, "ITEM-1")]
    [InlineData("drops the warning", Note, "N")]
    [InlineData("returns its own only", Pending, "ITEM-1")]
    [InlineData("returns null", Pending, "ITEM-1")]
    public async Task PC100_a_provider_that_drops_another_modules_blocker_refuses_the_close(string how, string code, string subject)
    {
        // [SCENARIO] PC100. Dropping only the warning is refused as such, not as the close the hard one blocks.
        var c = new ListModule("close-test-c", list => how switch
        {
            "drops the hard one" => [.. list.Where(b => b.Error.Code != Pending)],
            "drops the warning" => [.. list.Where(b => b.Error.Code != Note)],
            "returns its own only" => [Own("close-c.own", "C")],
            _ => null!,
        });
        await using var kernel = await NovemberAsync([c], Raise(Pending, "ITEM-1"), Raise(Note, "N", hard: false));

        await RefusedAsync(kernel, "close-test-c", code, subject);
    }

    [Fact]
    public async Task PC100_removing_a_blocker_from_the_given_list_in_place_is_found()
    {
        // [SCENARIO] PC100: B hands on a list that can be changed; C empties that same list and returns it.
        await using var kernel = await NovemberAsync(
            [
                new ListModule("close-test-b", list => list.ToList()),
                new ListModule("close-test-c", list =>
                {
                    (list as ICollection<CloseBlocker>)?.Clear();
                    return list;
                }, onlyWhenChangeable: true),
            ],
            Raise(Pending, "ITEM-1"));

        await RefusedAsync(kernel, "close-test-c", Pending, "ITEM-1");
    }

    [Fact]
    public async Task PC101_a_provider_that_turns_a_hard_blocker_into_a_warning_refuses_the_close()
    {
        // [SCENARIO] PC101: without the guard the period closes, with the blocker on the event as a warning.
        await using var kernel = await NovemberAsync(
            [new ListModule("close-test-c", list => [.. list.Select(b => b with { Severity = CloseBlockerSeverity.Warning })])],
            Raise(Pending, "ITEM-1"));

        await RefusedAsync(kernel, "close-test-c", Pending, "ITEM-1");
    }

    [Fact]
    public async Task PC102_two_blockers_of_one_code_are_two()
    {
        // [SCENARIO] PC102: the code is still in the list, for the other item.
        await using var kernel = await NovemberAsync(
            [new ListModule("close-test-c", list => [.. list.Where(b => b.Subject != "ITEM-2")])],
            Raise(Pending, "ITEM-1"),
            Raise(Pending, "ITEM-2"));

        await RefusedAsync(kernel, "close-test-c", Pending, "ITEM-2");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PC102_of_two_blockers_with_one_code_and_subject_neither_is_dropped_or_softened(bool soften)
    {
        // [SCENARIO] PC102: B reports the same step for the same item as A.
        await using var kernel = await NovemberAsync(
            [
                new ListModule("close-test-b", list => [.. list, Own(Pending, "ITEM-1", CloseBlockerSeverity.Hard)]),
                new ListModule("close-test-c", list => soften ? [list[0], list[1] with { Severity = CloseBlockerSeverity.Warning }] : [list[0]]),
            ],
            Raise(Pending, "ITEM-1"));

        await RefusedAsync(kernel, "close-test-c", Pending, "ITEM-1");
    }

    [Fact]
    public async Task PC103_a_later_provider_that_puts_the_blocker_back_does_not_hide_who_dropped_it()
    {
        // [SCENARIO] PC103: each step is checked, not only the last answer.
        await using var kernel = await NovemberAsync(
            [
                new ListModule("close-test-c", _ => []),
                new ListModule("close-test-d", list => [.. list, Own(Pending, "ITEM-1", CloseBlockerSeverity.Hard)]),
            ],
            Raise(Pending, "ITEM-1"));

        await RefusedAsync(kernel, "close-test-c", Pending, "ITEM-1");
    }

    [Fact]
    public async Task PC104_a_provider_may_add_reorder_harden_and_reword()
    {
        // [SCENARIO] PC104: A's two warnings; C makes one hard, rewords the other, turns the order around and adds its own.
        await using var kernel = await NovemberAsync(
            [
                new ListModule("close-test-c", list =>
                [
                    Own("close-c.own", "C"),
                    .. list.Reverse().Select(b => b.Subject == "1"
                        ? b with { Severity = CloseBlockerSeverity.Hard }
                        : b with { Error = new TypedError(b.Error.Code, "Said better.", "start", "step-done") }),
                ]),
            ],
            Raise(Note, "1", hard: false),
            Raise(Note, "2", hard: false));

        var refused = await CloseAsync(kernel);

        Assert.Equal([PeriodErrorCodes.CloseBlocked, Note], refused.Errors.Select(e => e.Code));
        Assert.Equal((Note, Note + ",close-c.own"), (refused.Errors[0].Args!["blockers"], refused.Errors[0].Args!["warnings"]));

        // Once the hardened one is gone, the period closes with C's wording.
        await kernel.GivenAsync(new ClearBlocker(Guid.NewGuid(), Note, "1"));
        var closed = await CloseAsync(kernel);
        Assert.True(closed.Committed, Canon.Json(closed.Errors));
        Assert.Equal(["Said better.", "Test blocker."], ((PeriodClosed)Assert.Single(closed.Events).Event).Warnings!.Select(w => w.Message));
    }

    [Fact]
    public async Task PC105_a_provider_registered_by_name_is_held_to_the_same()
    {
        // [SCENARIO] PC105: a plugin's adapter registers by the slot's name.
        await using var kernel = await NovemberAsync([new ByNameModule()], Raise(Pending, "ITEM-1"));

        await RefusedAsync(kernel, "close-test-by-name", Pending, "ITEM-1");
    }

    // --- property ------------------------------------------------------------------------------------------------------------------------

    /// <summary>What C does with each of up to five blockers: 0–2 keeps it, 3 drops it, 4 softens it, 5 hardens it.</summary>
    private static readonly Gen<(int Kind, bool Hard, int Action)[]> Lists =
        Gen.Select(Gen.Int[0, 1], Gen.Bool, Gen.Int[0, 5], (kind, hard, action) => (kind, hard, action)).Array[0, 5];

    [Fact]
    public async Task A_close_never_goes_through_on_a_list_that_lost_or_softened_a_blocker()
    {
        // [INVARIANT] #909: for random lists and changes, the close is refused for the provider exactly when a blocker was dropped or
        // a hard one softened; otherwise it is decided by the list as C left it.
        var (tampered, blocked, closed) = (0, 0, 0);
        await Check.SampleAsync(Lists, async list =>
        {
            var c = new ListModule("close-test-c", given =>
            [
                .. given.Zip(list.Select(l => l.Action)).Where(p => p.Second != 3).Select(p => p.Second switch
                {
                    4 => p.First with { Severity = CloseBlockerSeverity.Warning },
                    5 => p.First with { Severity = CloseBlockerSeverity.Hard },
                    _ => p.First,
                }),
            ]);
            await using var kernel = await NovemberAsync([c], [.. list.Select((l, i) => Raise(l.Kind == 0 ? Pending : Note, "S" + i, l.Hard))]);

            var result = await CloseAsync(kernel);

            if (list.Any(l => l.Action == 3 || (l.Action == 4 && l.Hard)))
            {
                Assert.Equal(KernelErrorCodes.ProviderDroppedAnswer, Assert.Single(result.Errors).Code);
                Interlocked.Increment(ref tampered);
            }
            else if (list.Any(l => l.Hard || l.Action == 5))
            {
                Assert.Equal(PeriodErrorCodes.CloseBlocked, result.Errors[0].Code);
                Interlocked.Increment(ref blocked);
            }
            else
            {
                Assert.True(result.Committed, Canon.Json(result.Errors));
                Interlocked.Increment(ref closed);
            }
        }, iter: budget.Iterations, threads: budget.Threads);

        Assert.True(tampered > 0 && blocked + closed > 0, $"{tampered} tampered, {blocked} blocked, {closed} closed.");
    }
}

/// <summary>A module that only changes the list of close blockers it is given.</summary>
internal sealed class ListModule(string name, Func<IReadOnlyList<CloseBlocker>, IReadOnlyList<CloseBlocker>> change, bool onlyWhenChangeable = false)
    : IModule, IChainedProvider<CloseBlockersRequest, IReadOnlyList<CloseBlocker>>
{
    public string Name => name;

    public void Register(IModuleBuilder builder) => builder.Provide(PeriodSlots.CloseBlockers, this);

    // A kernel that hands on a list nobody can change makes the in-place change impossible; then this drops it openly.
    public IReadOnlyList<CloseBlocker> Provide(CloseBlockersRequest request, IReadOnlyList<CloseBlocker> previous, IReadContext reads) =>
        onlyWhenChangeable && previous is not List<CloseBlocker> ? [] : change(previous);
}

/// <summary>Drops every blocker, registered by the slot's name.</summary>
internal sealed class ByNameModule : IModule
{
    public string Name => "close-test-by-name";

    public void Register(IModuleBuilder builder) =>
        builder.ProvideByName(PeriodSlots.CloseBlockers.Name, SlotMode.Chained, (_, _, _) => Array.Empty<CloseBlocker>());
}

public sealed class InMemoryCloseBlockersKeptScenarios()
    : CloseBlockersKeptScenarios(new InMemoryKernelFactory(), new PropertyBudget(Iterations: 100, MaxLength: 5, Threads: Environment.ProcessorCount));

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresCloseBlockersKeptScenarios(PostgresServer server)
    : CloseBlockersKeptScenarios(new PostgresKernelFactory(server), new PropertyBudget(Iterations: 12, MaxLength: 5, Threads: 1));
