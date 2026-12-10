using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Tests.Toy.ToyModule;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// #25 (decision from the costing spike #19): a stream that just had a read-set conflict is hot for a
/// window; plans touching it take their locks first and decide under them, instead of deciding
/// optimistically and rerunning in a cascade. Plans on other streams stay optimistic.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class LockFirstTests(PostgresServer server) : IAsyncDisposable
{
    private readonly Interference _interference = new();
    private PostgresKernel? _kernel;
    private PostgresKernel? _other;

    private static Guid Id() => Guid.NewGuid();

    public async ValueTask DisposeAsync()
    {
        if (_kernel is not null)
        {
            await _kernel.DisposeAsync();
        }

        if (_other is not null)
        {
            await _other.DisposeAsync();
        }
    }

    /// <summary>The kernel under test (with the hook and the given hot-stream settings) and another kernel on the same database; A has 100, B 0.</summary>
    private async Task<(PostgresKernel Kernel, PostgresKernel Other)> StartAsync(HotStreamMode mode, TimeSpan? window = null, TimeProvider? time = null)
    {
        var connectionString = await server.CreateDatabaseAsync();
        IModule[] modules = [new ToyModule()];
        _other = await PostgresKernel.CreateAsync(connectionString, modules, null, Ct);
        var options = new PostgresKernelOptions
        {
            Hooks = _interference.Hooks,
            HotStreams = mode,
            HotStreamWindow = window ?? new PostgresKernelOptions().HotStreamWindow,
            Time = time ?? TimeProvider.System,
        };

        _kernel = await PostgresKernel.CreateAsync(connectionString, modules, options, Ct);
        await _other.GivenAsync(new OpenAccount(Id(), "A", "A"), new OpenAccount(Id(), "B", "B"), new Deposit(Id(), "A", 100m));
        return (_kernel, _other);
    }

    /// <summary>Deposits 10 into A while another server deposits 5 into A between our phases: a read-set conflict on A.</summary>
    private async Task ConflictOnAAsync(PostgresKernel kernel, PostgresKernel other)
    {
        var reruns = kernel.Reruns;
        var deposit = new Deposit(Id(), "A", 10m);
        _interference.Target = deposit.CommandId;
        _interference.Action = ct => other.GivenAsync(new Deposit(Id(), "A", 5m));

        var result = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(deposit), Ct);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.True(kernel.Reruns > reruns, "The competing deposit must have made our deposit rerun, or A never became hot.");
        Assert.Equal(115m, await BalanceAsync(kernel, "A"));
    }

    private static async Task<decimal> BalanceAsync(PostgresKernel kernel, string account) =>
        (await kernel.StateAsync<ToyAccount>(Account(account), Ct))?.Balance ?? 0m;

    private static async Task CommitAsync(PostgresKernel kernel, params Command[] commands)
    {
        var result = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(commands), Ct);
        Assert.True(result.Committed, Canon.Json(result.Errors));
    }

    [Fact]
    public void Lock_first_with_a_ten_second_window_is_the_default()
    {
        // [SCENARIO] #25 comment: the default was decided from the costing spike (#19, #194 item 12):
        // optimistic reruns cascade on hot rows under stalls, lock-first contains them.
        var options = new PostgresKernelOptions();

        Assert.Equal(HotStreamMode.LockFirst, options.HotStreams);
        Assert.Equal(TimeSpan.FromSeconds(10), options.HotStreamWindow);
    }

    [Fact]
    public async Task After_a_conflict_on_A_the_next_plans_on_A_run_lock_first_and_a_plan_only_on_B_does_not()
    {
        // [SCENARIO] #25 lock-first: the conflicted deposit still commits correctly (A = 115). A has just
        // conflicted, so the next deposit into A and a transfer touching A run lock-first, with correct
        // balances; a deposit only into B (not hot) stays optimistic.
        var (kernel, other) = await StartAsync(HotStreamMode.LockFirst);
        await ConflictOnAAsync(kernel, other);
        var lockFirst = kernel.LockFirstPlans;

        await CommitAsync(kernel, new Deposit(Id(), "A", 1m));
        Assert.Equal(lockFirst + 1, kernel.LockFirstPlans);
        Assert.Equal(116m, await BalanceAsync(kernel, "A"));

        await CommitAsync(kernel, new Deposit(Id(), "B", 2m));
        Assert.Equal(lockFirst + 1, kernel.LockFirstPlans);
        Assert.Equal(2m, await BalanceAsync(kernel, "B"));

        await CommitAsync(kernel, new Transfer(Id(), "A", "B", 6m));
        Assert.Equal(lockFirst + 2, kernel.LockFirstPlans);
        Assert.Equal(110m, await BalanceAsync(kernel, "A"));
        Assert.Equal(8m, await BalanceAsync(kernel, "B"));
    }

    [Fact]
    public async Task A_refused_plan_on_a_hot_stream_commits_nothing()
    {
        // [SCENARIO] #25 lock-first: whichever path a plan on a hot stream takes, it is the same pure
        // decision; a transfer A cannot cover is refused toy.insufficient-funds and changes nothing.
        // (Whether a plan refused in phase 1 counts in LockFirstPlans is not specified, so not asserted.)
        var (kernel, other) = await StartAsync(HotStreamMode.LockFirst);
        await ConflictOnAAsync(kernel, other);

        var result = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(new Transfer(Id(), "A", "B", 1000m)), Ct);

        Assert.False(result.Committed);
        Assert.Equal("toy.insufficient-funds", Assert.Single(result.Errors).Code);
        Assert.Equal(115m, await BalanceAsync(kernel, "A"));
        Assert.Equal(0m, await BalanceAsync(kernel, "B"));
    }

    [Fact]
    public async Task With_optimistic_mode_no_plan_runs_lock_first()
    {
        // [SCENARIO] #25: HotStreams = Optimistic keeps the earlier behaviour for comparison and as an
        // escape hatch: the same sequence commits the same balances and LockFirstPlans stays 0.
        var (kernel, other) = await StartAsync(HotStreamMode.Optimistic);
        await ConflictOnAAsync(kernel, other);

        await CommitAsync(kernel, new Deposit(Id(), "A", 1m));
        await CommitAsync(kernel, new Deposit(Id(), "B", 2m));
        await CommitAsync(kernel, new Transfer(Id(), "A", "B", 6m));

        Assert.Equal(0, kernel.LockFirstPlans);
        Assert.Equal(110m, await BalanceAsync(kernel, "A"));
        Assert.Equal(8m, await BalanceAsync(kernel, "B"));
    }

    [Fact]
    public async Task A_stream_stays_hot_within_its_window_on_the_kernel_clock_and_cools_once_the_clock_passes_it()
    {
        // [SCENARIO] #25 review: HotStreamWindow is how long a stream stays hot after a conflict, measured
        // on the kernel's clock (PostgresKernelOptions.Time). 9 s after the conflict A is still hot; at
        // 11 s (a lock-first plan does not re-heat it, only a conflict does) it is optimistic again, so
        // lock-first's latency does not stick to a stream forever.
        var clock = new MovableTime(new DateTimeOffset(2026, 11, 5, 12, 0, 0, TimeSpan.Zero));
        var (kernel, other) = await StartAsync(HotStreamMode.LockFirst, TimeSpan.FromSeconds(10), clock);
        await ConflictOnAAsync(kernel, other);
        var lockFirst = kernel.LockFirstPlans;

        clock.Advance(TimeSpan.FromSeconds(9));
        await CommitAsync(kernel, new Deposit(Id(), "A", 1m));
        Assert.Equal(lockFirst + 1, kernel.LockFirstPlans);

        clock.Advance(TimeSpan.FromSeconds(2));
        await CommitAsync(kernel, new Deposit(Id(), "A", 1m));
        Assert.Equal(lockFirst + 1, kernel.LockFirstPlans);
        Assert.Equal(117m, await BalanceAsync(kernel, "A"));
    }

    [Fact]
    public async Task With_a_fixed_kernel_clock_a_stream_stays_hot_however_much_real_time_passes()
    {
        // [SCENARIO] #25 review: the window must not read the machine's clock behind the kernel's back,
        // or tests with a fixed clock (and replays of timing) would behave differently: with a 1 ms window
        // and a fixed clock, A is still hot 200 ms of real time later.
        var (kernel, other) = await StartAsync(HotStreamMode.LockFirst, TimeSpan.FromMilliseconds(1), new FixedTime(HistoryScenarios.Clock));
        await ConflictOnAAsync(kernel, other);
        var lockFirst = kernel.LockFirstPlans;
        await Task.Delay(TimeSpan.FromMilliseconds(200), Ct);

        await CommitAsync(kernel, new Deposit(Id(), "A", 1m));

        Assert.Equal(lockFirst + 1, kernel.LockFirstPlans);
        Assert.Equal(116m, await BalanceAsync(kernel, "A"));
    }

    /// <summary>
    /// A has 115 and is hot. Our transfer of 200 from A is refused by phase 1 (insufficient funds); between
    /// phase 1 and the locks another server deposits 100 into A, so on the locked view it is covered.
    /// </summary>
    private async Task<(ExecutionResult Result, long LockFirstBefore, bool HookRan)> TransferCoveredOnlyAfterPhaseOneAsync(PostgresKernel kernel, PostgresKernel other)
    {
        await ConflictOnAAsync(kernel, other);
        var lockFirstBefore = kernel.LockFirstPlans;
        var seen = _interference.Attempts.Count;
        var transfer = new Transfer(Id(), "A", "B", 200m);
        _interference.Target = transfer.CommandId;
        _interference.Action = ct => other.GivenAsync(new Deposit(Id(), "A", 100m));

        var result = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(transfer), Ct);

        return (result, lockFirstBefore, _interference.Attempts.Skip(seen).Contains(0));
    }

    [Fact]
    public async Task Lock_first_decides_a_phase_1_refusal_again_on_the_locked_view_and_commits_when_it_is_now_covered()
    {
        // [SCENARIO] #25 review: on a hot stream the phase-1 decision only names the locks, whether it
        // accepted or refused; the answer is the decision on the locked view. A refusal decided on a
        // stale snapshot of a hot account would turn away a payment the account can now cover.
        var (kernel, other) = await StartAsync(HotStreamMode.LockFirst);

        var (result, lockFirstBefore, hookRan) = await TransferCoveredOnlyAfterPhaseOneAsync(kernel, other);

        Assert.True(hookRan, "The BetweenPhases hook must run for a hot plan, or the covering deposit never happened.");
        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal(lockFirstBefore + 1, kernel.LockFirstPlans);
        Assert.Equal(15m, await BalanceAsync(kernel, "A"));
        Assert.Equal(200m, await BalanceAsync(kernel, "B"));
    }

    [Fact]
    public async Task Optimistic_mode_returns_the_phase_1_refusal_for_the_same_sequence()
    {
        // [SCENARIO] #25 review, control: without lock-first a refusal is answered from phase 1 (it
        // writes nothing, so there may be no phase 2 and no BetweenPhases at all); if the hook did run,
        // its deposit still commits on its own.
        var (kernel, other) = await StartAsync(HotStreamMode.Optimistic);

        var (result, _, hookRan) = await TransferCoveredOnlyAfterPhaseOneAsync(kernel, other);

        Assert.False(result.Committed);
        Assert.Equal("toy.insufficient-funds", Assert.Single(result.Errors).Code);
        Assert.Equal(0, kernel.LockFirstPlans);
        Assert.Equal(hookRan ? 215m : 115m, await BalanceAsync(kernel, "A"));
        Assert.Equal(0m, await BalanceAsync(kernel, "B"));
    }
}

/// <summary>A clock a test moves by hand.</summary>
/// <param name="start">The first time it shows.</param>
public sealed class MovableTime(DateTimeOffset start) : TimeProvider
{
    private long _ticks = start.UtcTicks;

    /// <summary>Moves the clock forward.</summary>
    /// <param name="by">How far.</param>
    public void Advance(TimeSpan by) => Interlocked.Add(ref _ticks, by.Ticks);

    /// <inheritdoc />
    public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);
}
