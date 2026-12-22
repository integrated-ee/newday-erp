using System.Data.Common;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Inventory.Tests.B.CostingTestData;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests.B;

/// <summary>
/// Shared kit of #924 and #927 (docs/specs/costing.md, "Pending items are tried again"): FILTER, a FIFO item, at MAIN, SHOP and
/// STORE. At each location 10 × 2.00 and 10 × 3.00 come in and 15 go out, so its costing posts 2.50 (COST10's amounts).
/// </summary>
internal static class PendingRetryKit
{
    public const string Store = "STORE";

    public static readonly string[] Locations = [Main, Shop, Store];

    public static CreateLocation StoreLocation() => new(Id(), Store, "Store");

    /// <summary>10 × 2.00 and 10 × 3.00 come in on 2 and 3 Nov: costed without an entry.</summary>
    public static Command[] Stock(string location) =>
    [
        Receipt(Nov(2), location, RLine(F, 10m, 2.00m, Bin(location))),
        Receipt(Nov(3), location, RLine(F, 10m, 3.00m, Bin(location))),
    ];

    /// <summary>15 go out, at 37.50. They cost 35.00: 2.50 goes back to the stock account.</summary>
    public static PostStockIssue Take(string location, DateOnly date) => Issue(date, location, ILine(F, 15m, Bin(location)));

    private static string? Bin(string location) => location == Main ? A01 : null;

    /// <summary>
    /// A company on the costing givens with STORE; without <paramref name="december"/> no period follows November. Everything of
    /// <paramref name="before"/> is costed.
    /// </summary>
    public static async Task<CostingRun> CompanyAsync(bool december = true, params Command[] before)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(CostingModules()));
        foreach (var command in CostingGivens(december ? null : new DateOnly(2025, 12, 1)).Append(StoreLocation()))
        {
            Run(kernel, command, A2.InventoryA2TestData.AnnaPosts);
        }

        var run = new CostingRun(kernel);
        foreach (var command in before)
        {
            run.Commit(command);
        }

        await run.DrainAsync();
        run.AssertNothingPending();
        return run;
    }

    /// <summary>Commits the documents and loses their events: no worker will ever be told.</summary>
    public static void Missed(this CostingRun run, params Command[] documents)
    {
        foreach (var document in documents)
        {
            run.Commit(document);
        }

        run.SkipBacklog();
    }

    /// <summary>One pass over the run's company with a new worker, as after a start. No event is delivered.</summary>
    public static async Task<List<CostBatchAttempt>> PassAsync(this CostingRun run)
    {
        var attempts = new List<CostBatchAttempt>();
        await run.NewWorker().CostPendingAsync([Company], attempts, Ct);
        return attempts;
    }

    public static long PositionAt(this CostingRun run, string location) => run.Kernel.State<CostState>(InventoryStreams.Cost(Company, F, location))?.Position ?? 0;

    /// <summary>The adjustment of each location's stock value, by location, with its date.</summary>
    public static (string Location, DateOnly Date, decimal Amount)[] Adjustments(IEnumerable<JournalEntry> journal) =>
    [
        .. journal.Where(e => e.DocumentNo?.StartsWith("CA-", StringComparison.Ordinal) == true)
            .SelectMany(e => e.Lines.Where(l => l.Ledger is null && l.Stock is not null).Select(l => (l.Stock!.Location, e.PostingDate, l.Amount.Amount)))
            .OrderBy(x => x.Location, StringComparer.Ordinal),
    ];

    public static (string Location, DateOnly Date, decimal Amount)[] Adjustments(this CostingRun run) => Adjustments(run.Kernel.Journal.Select(e => e.Entry));

    /// <summary>The failures of a call, one or several, by location.</summary>
    public static CostingFailedException[] FailuresOf(Exception? thrown) =>
        [.. (thrown is AggregateException all ? all.InnerExceptions : [Assert.IsType<CostingFailedException>(thrown)]).Select(e => Assert.IsType<CostingFailedException>(e)).OrderBy(e => e.LocationCode, StringComparer.Ordinal)];
}

/// <summary>What a database's client throws when it is away, and when a command or a lock times out.</summary>
internal sealed class AwayError : DbException
{
    public override bool IsTransient => true;
}

/// <summary>
/// The kernel, but a <c>cost.adjust</c> for which <paramref name="failure"/> gives an exception throws it. Counts what is asked of it,
/// simulated and executed.
/// </summary>
internal sealed class TroubledKernel(IKernel inner, Func<AdjustCost, Exception?>? failure = null) : IKernel
{
    public List<AdjustCost> Asked { get; } = [];

    /// <inheritdoc />
    public Task<ExecutionResult> SimulateAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default) =>
        Fails(plan) is { } e ? Task.FromException<ExecutionResult>(e) : inner.SimulateAsync(context, plan, cancellationToken);

    /// <inheritdoc />
    public Task<ExecutionResult> ExecuteAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default) =>
        Fails(plan) is { } e ? Task.FromException<ExecutionResult>(e) : inner.ExecuteAsync(context, plan, cancellationToken);

    private Exception? Fails(CommandPlan plan)
    {
        if (plan.Commands is not [AdjustCost adjust])
        {
            return null;
        }

        Asked.Add(adjust);
        return failure?.Invoke(adjust);
    }
}

/// <summary>Committed reads that answer <paramref name="answers"/> times; then the database is away.</summary>
internal sealed class AwayReads(ICommittedReads inner, int answers) : ICommittedReads
{
    private int _calls;

    public int CallsWhileAway => Math.Max(0, _calls - answers);

    /// <inheritdoc />
    public Task<T> ReadCommittedAsync<T>(CommandContext context, Func<IReadContext, T> read, CancellationToken cancellationToken = default) =>
        ++_calls > answers ? throw new AwayError() : inner.ReadCommittedAsync(context, read, cancellationToken);
}
