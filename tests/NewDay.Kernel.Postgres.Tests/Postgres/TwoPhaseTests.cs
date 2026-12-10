using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Tests.Toy.ToyModule;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>Commits another plan between phase 1 and phase 2 of one target plan (first attempt only).</summary>
public sealed class Interference
{
    private readonly Lock _gate = new();
    private readonly List<int> _attempts = [];

    /// <summary>The plan to interfere with.</summary>
    public Guid Target { get; set; }

    /// <summary>What to do between the phases of the target's first attempt.</summary>
    public Func<CancellationToken, Task>? Action { get; set; }

    /// <summary>The attempt numbers the hook saw for the target.</summary>
    public IReadOnlyList<int> Attempts
    {
        get
        {
            lock (_gate)
            {
                return [.. _attempts];
            }
        }
    }

    /// <summary>The hooks to give the kernel under test.</summary>
    public KernelTestHooks Hooks => new()
    {
        BetweenPhases = async (plan, attempt, ct) =>
        {
            if (plan.PlanId != Target)
            {
                return;
            }

            lock (_gate)
            {
                _attempts.Add(attempt);
            }

            if (attempt == 0 && Action is { } action)
            {
                await action(ct);
            }
        },
    };
}

/// <summary>
/// K7 and #25 two-phase execution: phase 1 decides on a snapshot, phase 2 checks the read set under
/// locks and reruns the plan when something it depends on changed. Another kernel instance on the same
/// database (another app server) commits between the phases.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class TwoPhaseTests(PostgresServer server) : IAsyncDisposable
{
    private readonly Interference _interference = new();
    private PostgresKernel? _kernel;
    private PostgresKernel? _other;

    private static Guid Id() => Guid.NewGuid();

    /// <summary>The kernel under test (with the hook) and another kernel on the same database.</summary>
    private async Task<(PostgresKernel Kernel, PostgresKernel Other)> StartAsync()
    {
        var connectionString = await server.CreateDatabaseAsync();
        IModule[] modules = [new ToyModule(), new LedgerModule()];
        _other = await PostgresKernel.CreateAsync(connectionString, modules, null, Ct);
        _kernel = await PostgresKernel.CreateAsync(connectionString, modules, new PostgresKernelOptions { Hooks = _interference.Hooks }, Ct);
        return (_kernel, _other);
    }

    private Task<ExecutionResult> ExecuteInterferedAsync(PostgresKernel kernel, Command command, Func<CancellationToken, Task> between)
    {
        _interference.Target = command.CommandId;
        _interference.Action = between;
        return kernel.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct);
    }

    private static async Task<decimal> BalanceAsync(PostgresKernel kernel, string account) =>
        (await kernel.StateAsync<ToyAccount>(Account(account), Ct))?.Balance ?? 0m;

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

    [Fact]
    public async Task K7_a_stream_read_in_phase_1_that_changed_before_phase_2_makes_the_plan_rerun_on_the_new_state()
    {
        // [SCENARIO] K7: A has 100. Transfer A to B 80 is decided on A = 100, then another commit moves
        // 50 from A to C. Committing the first decision would overdraw A; the plan must be decided
        // again and, on A = 50, refused toy.insufficient-funds.
        var (kernel, other) = await StartAsync();
        await other.GivenAsync(new OpenAccount(Id(), "A", "A"), new OpenAccount(Id(), "B", "B"), new OpenAccount(Id(), "C", "C"), new Deposit(Id(), "A", 100m));
        var reruns = kernel.Reruns;

        var result = await ExecuteInterferedAsync(kernel, new Transfer(Id(), "A", "B", 80m), ct => other.GivenAsync(new Transfer(Id(), "A", "C", 50m)));

        Assert.False(result.Committed, "The transfer decided on the stale balance must not commit.");
        Assert.Equal("toy.insufficient-funds", Assert.Single(result.Errors).Code);
        Assert.True(kernel.Reruns > reruns, "The plan must have been decided again.");
        Assert.Equal(50m, await BalanceAsync(kernel, "A"));
        Assert.Equal(0m, await BalanceAsync(kernel, "B"));
        Assert.Equal(50m, await BalanceAsync(kernel, "C"));
    }

    [Fact]
    public async Task K7_a_rerun_that_still_succeeds_commits_the_result_decided_on_the_new_state()
    {
        // [SCENARIO] K7: a deposit of 10 into A lands between the phases of a transfer of 30 from A;
        // the transfer reruns and commits, and neither change is lost (A = 100 + 10 - 30).
        var (kernel, other) = await StartAsync();
        await other.GivenAsync(new OpenAccount(Id(), "A", "A"), new OpenAccount(Id(), "B", "B"), new Deposit(Id(), "A", 100m));
        var reruns = kernel.Reruns;

        var result = await ExecuteInterferedAsync(kernel, new Transfer(Id(), "A", "B", 30m), ct => other.GivenAsync(new Deposit(Id(), "A", 10m)));

        Assert.True(result.Committed);
        Assert.True(kernel.Reruns > reruns, "A changed stream read with Get must trigger a rerun.");
        Assert.Equal(80m, await BalanceAsync(kernel, "A"));
        Assert.Equal(30m, await BalanceAsync(kernel, "B"));
    }

    [Fact]
    public async Task A_change_to_an_unrelated_stream_between_the_phases_does_not_rerun()
    {
        // [SCENARIO] #25: only reads of the plan invalidate it; another account's deposit must not cost
        // a rerun (throughput under load depends on it).
        var (kernel, other) = await StartAsync();
        await other.GivenAsync(new OpenAccount(Id(), "A", "A"), new OpenAccount(Id(), "B", "B"), new OpenAccount(Id(), "D", "D"), new Deposit(Id(), "A", 100m));
        var reruns = kernel.Reruns;

        var result = await ExecuteInterferedAsync(kernel, new Transfer(Id(), "A", "B", 30m), ct => other.GivenAsync(new Deposit(Id(), "D", 10m)));

        Assert.True(result.Committed);
        Assert.Equal(reruns, kernel.Reruns);
        Assert.Equal([0], _interference.Attempts);
    }

    [Fact]
    public async Task Setting_the_same_fee_again_between_the_phases_does_not_rerun_a_value_read()
    {
        // [SCENARIO] ADR 0001 point 1: the fee is read with Use, which records only the value. The
        // settings stream moves (a new FeeSet event) but the fee is still 1.00, so no rerun; the
        // transfer withdraws 20 + 1.00.
        var (kernel, other) = await StartAsync();
        await other.GivenAsync(new OpenAccount(Id(), "A", "A"), new OpenAccount(Id(), "B", "B"), new Deposit(Id(), "A", 100m), new SetFee(Id(), 1.00m));
        var reruns = kernel.Reruns;

        var result = await ExecuteInterferedAsync(kernel, new Transfer(Id(), "A", "B", 20m), ct => other.GivenAsync(new SetFee(Id(), 1.00m)));

        Assert.True(result.Committed);
        Assert.Equal(reruns, kernel.Reruns);
        Assert.Contains(new Withdrawn("A", 21.00m), result.Events.Select(e => e.Event));
    }

    [Fact]
    public async Task Changing_the_fee_between_the_phases_reruns_and_charges_the_new_fee()
    {
        // [SCENARIO] ADR 0001 point 1: when the value used changes (1.00 to 2.00) the decision is stale;
        // the rerun withdraws 20 + 2.00 and posts the 2.00 fee.
        var (kernel, other) = await StartAsync();
        await other.GivenAsync(new OpenAccount(Id(), "A", "A"), new OpenAccount(Id(), "B", "B"), new Deposit(Id(), "A", 100m), new SetFee(Id(), 1.00m));
        var reruns = kernel.Reruns;

        var result = await ExecuteInterferedAsync(kernel, new Transfer(Id(), "A", "B", 20m), ct => other.GivenAsync(new SetFee(Id(), 2.00m)));

        Assert.True(result.Committed);
        Assert.True(kernel.Reruns > reruns, "A changed value read must trigger a rerun.");
        Assert.Contains(new Withdrawn("A", 22.00m), result.Events.Select(e => e.Event));
        Assert.Equal([("2000", 2.00m), ("4000", -2.00m)], Assert.Single(result.JournalEntries).Lines.Select(l => (l.Account, l.Amount.Amount)));
        Assert.Equal(78m, await BalanceAsync(kernel, "A"));
    }

    [Fact]
    public async Task A_number_drawn_by_another_commit_between_the_phases_gives_the_plan_the_next_number()
    {
        // [SCENARIO] ADR 0001 point 2: the plan previewed SI-1, another invoice took SI-1 first; the
        // plan must commit SI-2, never a duplicate SI-1 and never a gap.
        var (kernel, other) = await StartAsync();
        await other.GivenAsync(ToyInvoiceSeries(), new OpenAccount(Id(), "A", "A"));

        var result = await ExecuteInterferedAsync(kernel, new IssueInvoice(Id(), "A", 10m), ct => other.GivenAsync(new IssueInvoice(Id(), "A", 20m)));

        Assert.True(result.Committed);
        Assert.Equal("SI-2", Assert.Single(result.Numbers).Value);
        Assert.Equal(2, await kernel.LastSequenceAsync(Ctx.Company, InvoiceSeries, Ct));
        var issued = (await kernel.ReadLogAsync(Ct)).Select(e => e.Event).OfType<InvoiceIssued>().Select(i => i.InvoiceNo).Order(StringComparer.Ordinal);
        Assert.Equal(["SI-1", "SI-2"], issued);
    }

    [Fact]
    public async Task Closing_another_period_between_the_phases_does_not_rerun_a_posting()
    {
        // [SCENARIO] #26 (PeriodVerdict docs): the period check is a value read of the verdict for the
        // posting date, so closing October does not invalidate a November posting.
        var (kernel, other) = await StartAsync();
        await other.GivenAsync(
            new OpenPeriod(Id(), new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31)),
            new OpenPeriod(Id(), new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30)));
        var reruns = kernel.Reruns;

        var result = await ExecuteInterferedAsync(
            kernel,
            new PostDocument(Id(), "D1", new DateOnly(2026, 11, 5), 10m),
            ct => other.GivenAsync(new ClosePeriod(Id(), new DateOnly(2026, 10, 1))));

        Assert.True(result.Committed);
        Assert.Equal(reruns, kernel.Reruns);
    }

    [Fact]
    public async Task Closing_the_postings_own_period_between_the_phases_reruns_it_and_refuses_it()
    {
        // [SCENARIO] K8 under concurrency: a posting decided while November was open must not slip into
        // November after it was closed; the rerun refuses it period.closed and writes nothing.
        var (kernel, other) = await StartAsync();
        var nov1 = new DateOnly(2026, 11, 1);
        await other.GivenAsync(new OpenPeriod(Id(), nov1, new DateOnly(2026, 11, 30)));
        var reruns = kernel.Reruns;

        var result = await ExecuteInterferedAsync(
            kernel,
            new PostDocument(Id(), "D1", new DateOnly(2026, 11, 5), 10m),
            ct => other.GivenAsync(new ClosePeriod(Id(), nov1)));

        Assert.False(result.Committed);
        Assert.Equal(PeriodErrorCodes.Closed, Assert.Single(result.Errors).Code);
        Assert.True(kernel.Reruns > reruns, "Closing the posting's own period must trigger a rerun.");
        Assert.Empty(await kernel.ReadJournalAsync(Ct));
        Assert.Null(await kernel.StateAsync<LedgerDocument>(LedgerModule.Document("D1"), Ct));
    }
}
