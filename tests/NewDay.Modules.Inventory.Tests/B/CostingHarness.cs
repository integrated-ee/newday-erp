using NewDay.Kernel;
using NewDay.Kernel.Testing;

namespace NewDay.Modules.Inventory.Tests.B;

/// <summary>
/// Drives the costing worker (<see cref="CostingWorker"/>) against an in-memory kernel, as costing.md says tests do: "the
/// in-memory kernel runs it to quiescence after each step, unless a scenario says it is stopped". Every committed event is
/// delivered to the worker once, in log order; the worker's own commits add events, which are delivered in turn, until
/// none is left. A stopped harness keeps the events for later (the backlog), as a stopped worker would find them.
/// <para>
/// After every delivery round the harness checks COST71 on every new audit record: a <c>cost.adjust</c> commit reads and
/// writes no <c>stock/…</c>, <c>stock-serial/…</c>, <c>stock-lot/…</c> or <c>stock-document/…</c> key (nor any stream of
/// the <paramref name="forbidden"/> categories, e.g. the order streams of OR188) and writes events only into its cost
/// stream, journal entries only under CA numbers, and numbers only from CA; a <c>period.close</c> reads none of those keys.
/// </para>
/// Linked into the orders tests (OR188), so it depends on nothing but the kernel and the inventory module.
/// </summary>
public sealed class CostingHarness
{
    private readonly string[] _forbidden;
    private int _delivered;
    private int _audited;

    /// <summary>Creates a running harness that delivers events committed from now on.</summary>
    /// <param name="kernel">The kernel.</param>
    /// <param name="company">The company the tests post in.</param>
    /// <param name="forbidden">More stream categories no <c>cost.adjust</c> may read or write.</param>
    public CostingHarness(InMemoryKernel kernel, CompanyId company, IReadOnlyList<string>? forbidden = null)
    {
        Kernel = kernel;
        Company = company;
        Worker = new CostingWorker(kernel, kernel, TestContexts.Default.Tenant);
        _delivered = kernel.Log.Count;
        _audited = kernel.Audit.Count;
        _forbidden = [.. CostingChecks.PostingLockCategories, .. forbidden ?? []];
    }

    public InMemoryKernel Kernel { get; }

    public CompanyId Company { get; }

    public CostingWorker Worker { get; private set; }

    /// <summary>True while the worker is stopped: committed events wait for <see cref="Start"/>.</summary>
    public bool Stopped { get; private set; }

    /// <summary>Every batch the worker sent, in order.</summary>
    public List<CostBatchAttempt> Attempts { get; } = [];

    /// <summary>Every <c>cost.adjust</c> commit checked against COST71 so far.</summary>
    public int CheckedCostCommits { get; private set; }

    public void Stop() => Stopped = true;

    /// <summary>Starts the worker; it works off the backlog at once.</summary>
    public IReadOnlyList<CostBatchAttempt> Start()
    {
        Stopped = false;
        return Quiesce();
    }

    /// <summary>Marks every event committed so far as delivered, as if the worker had seen them (to isolate one wake-up).</summary>
    public void SkipBacklog() => _delivered = Kernel.Log.Count;

    /// <summary>Executes one command (as the test user, or <paramref name="context"/>); fails unless it commits; then runs the worker unless stopped.</summary>
    public ExecutionResult Run(Command command, CommandContext? context = null)
    {
        var result = Execute(command, context);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {KernelJson.Canonical(result.Errors)}");
        return result;
    }

    /// <summary>Executes one command, whatever the outcome; then runs the worker unless stopped.</summary>
    public ExecutionResult Execute(Command command, CommandContext? context = null)
    {
        var result = Kernel.Execute(context ?? DefaultContext(command), CommandPlan.Of(command));
        if (!Stopped)
        {
            Quiesce();
        }
        else
        {
            CheckAudit();
        }

        return result;
    }

    /// <summary>
    /// Simulates, then executes one command; fails unless the simulation wrote nothing and agrees with the execution
    /// (events, entries, numbers, errors), and unless it commits (design rule 3: simulate and commit run the same path).
    /// </summary>
    public ExecutionResult RunSimulated(Command command, CommandContext? context = null)
    {
        var before = Fingerprint();
        var simulated = Kernel.Simulate(context ?? DefaultContext(command), CommandPlan.Of(command));
        Assert.Equal(before, Fingerprint());
        var executed = Run(command, context);
        Assert.Equal(Describe(simulated), Describe(executed));
        return executed;
    }

    /// <summary>Delivers every undelivered event to the worker, in log order, until none is left.</summary>
    public IReadOnlyList<CostBatchAttempt> Quiesce()
    {
        var sent = new List<CostBatchAttempt>();
        while (_delivered < Kernel.Log.Count)
        {
            var recorded = Kernel.Log[_delivered++];
            sent.AddRange(Worker.HandleAsync(recorded, TestContext.Current.CancellationToken).GetAwaiter().GetResult());
        }

        foreach (var attempt in sent)
        {
            Assert.True(attempt.FromVersion <= attempt.ToVersion, $"The worker sent cost.adjust {attempt.ItemNo}/{attempt.LocationCode} {attempt.FromVersion}–{attempt.ToVersion}: from > to.");
        }

        Attempts.AddRange(sent);
        CheckAudit();
        return sent;
    }

    /// <summary>
    /// Delivers every committed event again, to the same worker or (when <paramref name="freshWorker"/>) to a new one, then
    /// works off what that produced (COST73: redelivery, a second worker).
    /// </summary>
    public IReadOnlyList<CostBatchAttempt> Redeliver(bool freshWorker = false)
    {
        if (freshWorker)
        {
            Worker = new CostingWorker(Kernel, Kernel, TestContexts.Default.Tenant);
        }

        var sent = new List<CostBatchAttempt>();
        var count = Kernel.Log.Count;
        for (var i = 0; i < count; i++)
        {
            sent.AddRange(Worker.HandleAsync(Kernel.Log[i], TestContext.Current.CancellationToken).GetAwaiter().GetResult());
        }

        Attempts.AddRange(sent);
        sent.AddRange(Quiesce());
        return sent;
    }

    /// <summary>The cost stream's state, or null before anything was costed.</summary>
    public CostState? Cost(string item, string location) => Kernel.State<CostState>(InventoryStreams.Cost(Company, item, location));

    /// <summary>The cost movement row of one line, or null while it is pending.</summary>
    public CostMovementRow? CostRow(string item, string location, long version, int line = 1) =>
        Kernel.State<CostMovementRow>(InventoryStreams.CostMovement(Company, item, location, version, line));

    public StockState? Stock(string item, string location) => Kernel.State<StockState>(InventoryStreams.Stock(Company, item, location));

    /// <summary>The cost position (0 before anything was costed).</summary>
    public long Position(string item, string location) => Cost(item, location)?.Position ?? 0;

    /// <summary>The stock stream's version: the number of movements.</summary>
    public long Version(string item, string location) => Kernel.Load(InventoryStreams.Stock(Company, item, location)).Version;

    /// <summary>Derived cost pending: the movement row at position + 1 exists.</summary>
    public bool Pending(string item, string location) =>
        Kernel.State<StockMovementRow>(InventoryStreams.Movement(Company, item, location, Position(item, location) + 1)) is not null;

    /// <summary>The value on hand: the provisional value plus the adjustment total.</summary>
    public decimal ValueOnHand(string item, string location) => (Stock(item, location)?.Value ?? 0m) + (Cost(item, location)?.AdjustmentTotal ?? 0m);

    /// <summary>The inventory account's lines with this stock reference (any inventory account).</summary>
    public decimal StockBalance(string item, string location, string account = "1500") =>
        Kernel.Journal.SelectMany(e => e.Entry.Lines).Where(l => l.Ledger is null && l.Account == account && l.Stock == new StockRef(item, location)).Sum(l => l.Amount.Amount);

    /// <summary>
    /// The business fingerprint (COST37): the committed events (stream, version, payload), the journal (number, date,
    /// lines) and the state of every stock stream, cost stream and cost movement row. Command ids and timestamps are left
    /// out; refused commands write none of it.
    /// </summary>
    public string Fingerprint() => KernelJson.Canonical(new
    {
        events = Kernel.Log.Select(e => new { stream = e.Stream.ToString(), e.Version, e.ContractName, e.Event }).ToArray(),
        journal = Kernel.Journal.Select(e => new { e.Entry.DocumentNo, e.Entry.PostingDate, e.Entry.Lines }).ToArray(),
        states = Kernel.Streams()
            .Where(s => s.Key.Category is InventoryStreams.StockCategory or InventoryStreams.CostCategory or InventoryStreams.CostMovementCategory)
            .OrderBy(s => s.Key.ToString(), StringComparer.Ordinal)
            .Select(s => new { stream = s.Key.ToString(), s.Value.Version, s.Value.State })
            .ToArray(),
    });

    /// <summary>What simulate and execute must agree on.</summary>
    public static string Describe(ExecutionResult result) => KernelJson.Canonical(new
    {
        events = result.Events.Select(e => new { stream = e.Stream.ToString(), e.Event }),
        entries = result.JournalEntries,
        numbers = result.Numbers.Select(n => n.Value),
        errors = result.Errors,
    });

    private CommandContext DefaultContext(Command command) => TestContexts.Default with { Company = Company };

    /// <summary>COST71 (and OR188) on every audit record committed since the last check.</summary>
    private void CheckAudit()
    {
        var audit = Kernel.Audit;
        for (; _audited < audit.Count; _audited++)
        {
            var record = audit[_audited];
            if (record.CommandName == "cost.adjust")
            {
                var events = Kernel.Log.Where(e => e.CommandId == record.CommandId).ToArray();
                var entries = Kernel.Journal.Where(e => e.CommandId == record.CommandId).Select(e => e.Entry).ToArray();
                CostingChecks.CostAdjustStaysOffPostingLocks(record, events, entries, _forbidden);
                CheckedCostCommits++;
            }
            else if (record.CommandName == "period.close")
            {
                CostingChecks.CloseReadsNoPostingLock(record, _forbidden);
            }
        }
    }
}
