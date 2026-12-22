using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Inventory.Tests.B;
using NewDay.Modules.Orders;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// Runs "the workers" of docs/specs/manufacturing.md (notation): the costing worker (<c>inventory.costing</c>) and the
/// production costing worker (<c>manufacturing.costing</c>), against an in-memory kernel, to quiescence after each step
/// unless a scenario stops one or both. Every committed event is delivered once to each running worker, in log order;
/// the workers' own commits add events, which are delivered in turn, until none is left. A stopped worker keeps its
/// backlog and works it off when started.
/// <para>
/// After every round the harness checks MF165 on each new audit record: <c>cost.adjust</c>, <c>production.adjust-cost</c>,
/// <c>production.settle-variances</c> and <c>production.settle-fixed-overhead</c> read no stock, serial, lot or stock
/// document key, no production order or production posting, and no order, receipt, shipment or return stream, and write
/// no event there; a posting reads no cost, cost layer, cost take, cost line, cost notice, cost inbox or production cost
/// key.
/// </para>
/// </summary>
public sealed class ManufacturingHarness
{
    /// <summary>What the cost commands may not read or write (MF165): what postings lock, and the order documents.</summary>
    public static readonly string[] CostForbidden =
    [
        .. CostingChecks.PostingLockCategories,
        ProductionStreams.OrderCategory,
        ProductionStreams.PostingCategory,
        OrderStreams.PurchaseOrderCategory, OrderStreams.PurchaseReceiptCategory, OrderStreams.SalesOrderCategory,
        OrderStreams.SalesShipmentCategory, OrderStreams.PurchaseReturnCategory, OrderStreams.SalesReturnCategory,
    ];

    /// <summary>What postings may not read or write (MF165).</summary>
    public static readonly string[] PostingForbidden =
    [
        InventoryStreams.CostCategory,
        InventoryM2Streams.CostLayerCategory,
        InventoryM2Streams.CostTakeCategory,
        InventoryM2Streams.CostLineCategory,
        InventoryM2Streams.CostNoticeCategory,
        InventoryM2Streams.CostInboxCategory,
        ProductionStreams.CostCategory,
        ProductionStreams.LegacyCostCategory,
    ];

    private static readonly HashSet<string> CostCommands = new(StringComparer.Ordinal)
    {
        "cost.adjust", "production.adjust-cost", "production.settle-variances", "production.settle-fixed-overhead",
        "cost.settle-cycle", // M3b (#522): MF165 holds for the cycle settlement too.
    };

    private static readonly HashSet<string> PostingCommands = new(StringComparer.Ordinal)
    {
        "production.post-consumption", "production.post-time", "production.post-output", "production.reverse-posting",
        "production.release-order", "production.change-order", "production.close-order", "production.reopen-order",
        "production.report-progress", "production.reserve", "stock.post-receipt", "stock.post-issue", "stock.post-transfer",
        "stock.post-count", "stock.reverse", "sales.post-shipment", "sales.reverse-shipment", "purchase.post-receipt",
    };

    private int _costingDelivered;
    private int _productionDelivered;
    private int _audited;

    /// <param name="kernel">The kernel.</param>
    /// <param name="company">The company.</param>
    /// <param name="production">
    /// Builds the production costing worker, or null for the default over the kernel itself. #515's read bounds pass a
    /// worker over counting wrappers of the kernel, the committed reads and the explain service.
    /// </param>
    public ManufacturingHarness(InMemoryKernel kernel, CompanyId company, Func<InMemoryKernel, ProductionCostingWorker>? production = null)
    {
        Kernel = kernel;
        Company = company;
        Costing = new CostingWorker(kernel, kernel, TestContexts.Default.Tenant);
        Production = production?.Invoke(kernel) ?? new ProductionCostingWorker(kernel, kernel, TestContexts.Default.Tenant) { Explain = kernel.Explainer() };
        _costingDelivered = kernel.Log.Count;
        _productionDelivered = kernel.Log.Count;
        _audited = kernel.Audit.Count;
    }

    public InMemoryKernel Kernel { get; }

    public CompanyId Company { get; }

    public CostingWorker Costing { get; private set; }

    public ProductionCostingWorker Production { get; private set; }

    public bool CostingStopped { get; private set; }

    public bool ProductionStopped { get; private set; }

    /// <summary>
    /// The worker's "today" for the period-end pass of M3b (#522): when set, every quiescence ends with the costing
    /// worker's <c>SettleCyclesAsync(Today)</c>, repeated while it commits (pages, oldest period first), and the workers
    /// run again after each commit. Null (the default) leaves the pass out, as M2's fixed clock does (choice C4).
    /// </summary>
    public DateOnly? Today { get; set; }

    /// <summary>The cycle settlement attempts of the period-end passes so far (M3b).</summary>
    public List<CycleSettlementAttempt> CycleAttempts { get; } = [];

    /// <summary>
    /// What the production costing worker's <c>HandleAsync</c> returned so far (MF285: the close path's settlement
    /// attempts, whatever their outcome).
    /// </summary>
    public List<ProductionCostBatchAttempt> ProductionAttempts { get; } = [];

    /// <summary>The attempts of the period-end variance passes so far (#597, A1).</summary>
    public List<ProductionCostBatchAttempt> PeriodEndAttempts { get; } = [];

    /// <summary>
    /// Runs the production costing worker's period-end variance pass (#597, A1) for <paramref name="today"/>, whether or not
    /// the worker is stopped (the pass is the host's call, not an event delivery), then runs the workers that are not
    /// stopped. Returns the pass's attempts, one per command sent, in order.
    /// </summary>
    public IReadOnlyList<ProductionCostBatchAttempt> SettleEndedPeriods(DateOnly today)
    {
        var attempts = Production.SettleEndedPeriodsAsync(today, TestContext.Current.CancellationToken).GetAwaiter().GetResult();
        PeriodEndAttempts.AddRange(attempts);
        Quiesce();
        return attempts;
    }

    /// <summary>Every cost command checked against MF165 so far.</summary>
    public int CheckedCostCommits { get; private set; }

    public void Stop()
    {
        CostingStopped = true;
        ProductionStopped = true;
    }

    public void StopCosting() => CostingStopped = true;

    public void StopProduction() => ProductionStopped = true;

    /// <summary>Starts both workers; they work off their backlogs.</summary>
    public void Start()
    {
        CostingStopped = false;
        ProductionStopped = false;
        Quiesce();
    }

    public void StartCosting()
    {
        CostingStopped = false;
        Quiesce();
    }

    /// <summary>
    /// Marks every event committed so far as delivered to the production costing worker, without delivering it: a test
    /// then hands those events to <see cref="Production"/> itself, in an order of its choosing (#515 E93: commits out of
    /// entry-id order).
    /// </summary>
    public void MarkProductionDelivered() => _productionDelivered = Kernel.Log.Count;

    public void StartProduction()
    {
        ProductionStopped = false;
        Quiesce();
    }

    /// <summary>Executes one command; fails unless it commits; then runs the workers that are not stopped.</summary>
    public ExecutionResult Run(Command command, CommandContext? context = null)
    {
        var result = Execute(command, context);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {KernelJson.Canonical(result.Errors)}");
        return result;
    }

    /// <summary>Executes one command, whatever the outcome; then runs the workers that are not stopped.</summary>
    public ExecutionResult Execute(Command command, CommandContext? context = null)
    {
        var result = Kernel.Execute(context ?? TestContexts.Default, CommandPlan.Of(command));
        Quiesce();
        return result;
    }

    /// <summary>Simulates, then executes; fails unless the simulation wrote nothing and agrees with the execution (rule 3).</summary>
    public ExecutionResult RunSimulated(Command command, CommandContext? context = null)
    {
        var before = ManufacturingTestData.Footprint(Kernel);
        var simulated = Kernel.Simulate(context ?? TestContexts.Default, CommandPlan.Of(command));
        Assert.Equal(before, ManufacturingTestData.Footprint(Kernel));
        var executed = Run(command, context);
        Assert.Equal(ManufacturingTestData.Describe(simulated), ManufacturingTestData.Describe(executed));
        return executed;
    }

    /// <summary>Executes one command that must be refused; checks the refusal wrote nothing and drew no number.</summary>
    public ExecutionResult Refuse(Command command, CommandContext? context = null) => ManufacturingTestData.Refuse(Kernel, command, context);

    /// <summary>
    /// The most events the workers' own commits may add in one <see cref="Quiesce"/>, <see cref="RestPerWaiting"/> more for
    /// each event that waited when it began. Past it the workers do not come to rest (#910): the harness fails there instead
    /// of running on.
    /// </summary>
    public const int RestBound = 400;

    /// <summary>See <see cref="RestBound"/>.</summary>
    public const int RestPerWaiting = 20;

    /// <summary>Delivers every undelivered event to each running worker, in log order, until none is left.</summary>
    public void Quiesce()
    {
        var before = Kernel.Log.Count;
        var bound = RestBound + (RestPerWaiting * (before - Math.Min(CostingStopped ? before : _costingDelivered, ProductionStopped ? before : _productionDelivered)));
        var progress = true;
        while (progress)
        {
            if (Kernel.Log.Count - before > bound)
            {
                var last = string.Join(", ", Kernel.Log.Skip(Kernel.Log.Count - 6).Select(e => $"{e.Event.GetType().Name} {e.Stream}"));
                throw new Xunit.Sdk.XunitException($"The costing workers do not come to rest (#910): they added more than {bound} events. The last: {last}.");
            }

            progress = false;
            if (!CostingStopped && _costingDelivered < Kernel.Log.Count)
            {
                var recorded = Kernel.Log[_costingDelivered++];
                Costing.HandleAsync(recorded, TestContext.Current.CancellationToken).GetAwaiter().GetResult();
                progress = true;
            }

            if (!ProductionStopped && _productionDelivered < Kernel.Log.Count)
            {
                var recorded = Kernel.Log[_productionDelivered++];
                ProductionAttempts.AddRange(Production.HandleAsync(recorded, TestContext.Current.CancellationToken).GetAwaiter().GetResult());
                progress = true;
            }

            if (!progress && Today is { } today && !CostingStopped && CycleAttempts.Count < 1000)
            {
                var attempts = Costing.SettleCyclesAsync(today, TestContext.Current.CancellationToken).GetAwaiter().GetResult();
                CycleAttempts.AddRange(attempts);
                progress = attempts.Any(a => a.Outcome == CostBatchOutcome.Committed);
            }
        }

        CheckAudit();
    }

    /// <summary>Delivers every committed event again, to the same workers or to new ones, then works off what that produced (MF166, MF168).</summary>
    public void Redeliver(bool freshWorkers = false)
    {
        if (freshWorkers)
        {
            Costing = new CostingWorker(Kernel, Kernel, TestContexts.Default.Tenant);
            Production = new ProductionCostingWorker(Kernel, Kernel, TestContexts.Default.Tenant) { Explain = Kernel.Explainer() };
        }

        var count = Kernel.Log.Count;
        for (var i = 0; i < count; i++)
        {
            Costing.HandleAsync(Kernel.Log[i], TestContext.Current.CancellationToken).GetAwaiter().GetResult();
            Production.HandleAsync(Kernel.Log[i], TestContext.Current.CancellationToken).GetAwaiter().GetResult();
        }

        Quiesce();
    }

    /// <summary>MF165 on every audit record committed since the last check.</summary>
    private void CheckAudit()
    {
        var audit = Kernel.Audit;
        for (; _audited < audit.Count; _audited++)
        {
            var record = audit[_audited];
            if (CostCommands.Contains(record.CommandName))
            {
                var read = record.Reads.Where(r => CostForbidden.Contains(r.Stream.Category)).Select(r => r.Stream.ToString()).ToArray();
                Assert.True(read.Length == 0, $"{record.CommandName} {record.CommandId} read {string.Join(", ", read)} (MF165).");
                var written = Kernel.Log.Where(e => e.CommandId == record.CommandId && CostForbidden.Contains(e.Stream.Category)).Select(e => e.Stream.ToString()).ToArray();
                Assert.True(written.Length == 0, $"{record.CommandName} {record.CommandId} wrote {string.Join(", ", written)} (MF165).");
                var numbers = record.Numbers.Where(n => n.Series != InventoryNumberSeries.CostAdjustment).Select(n => n.Series).ToArray();
                Assert.True(numbers.Length == 0, $"{record.CommandName} {record.CommandId} drew numbers of {string.Join(", ", numbers)}; only CA.");
                CheckedCostCommits++;
            }
            else if (PostingCommands.Contains(record.CommandName))
            {
                var read = record.Reads.Where(r => PostingForbidden.Contains(r.Stream.Category)).Select(r => r.Stream.ToString()).ToArray();
                Assert.True(read.Length == 0, $"{record.CommandName} {record.CommandId} read {string.Join(", ", read)} (MF165).");
                var written = Kernel.Log.Where(e => e.CommandId == record.CommandId && PostingForbidden.Contains(e.Stream.Category)).Select(e => e.Stream.ToString()).ToArray();
                Assert.True(written.Length == 0, $"{record.CommandName} {record.CommandId} wrote {string.Join(", ", written)} (MF165).");
            }
        }
    }

    // --- the values timing must not change (MF76, MF94, MF114, "Independence of timing") -----------------------------------

    /// <summary>
    /// The business values that must not depend on when the workers ran or how batches were cut: per order the output
    /// lines' attributed values by element and the WIP on 1520 by production reference; per FIFO/specific layer its base
    /// left and R; every account's balance per party and stock reference; the stock streams' quantities and values. Entry
    /// grouping, CA numbers and dates are left out (costing's date rule allows them to differ).
    /// </summary>
    public string Values() => KernelJson.Canonical(new
    {
        orders = Kernel.Streams()
            .Where(s => s.Key.Category == ProductionStreams.CostCategory)
            .OrderBy(s => s.Key.ToString(), StringComparer.Ordinal)
            .Select(s => s.Value.State is ProductionCostState c
                ? new { stream = s.Key.ToString(), outputs = c.Outputs.Select(o => new { o.Version, o.Line, o.Attributed, o.Recognised, o.Frozen }).ToArray(), c.Charged, c.AbnormalLoss }
                : null)
            .ToArray(),
        layers = Kernel.Streams()
            .Where(s => s.Key.Category == InventoryM2Streams.CostLayerCategory)
            .OrderBy(s => s.Key.ToString(), StringComparer.Ordinal)
            .Select(s => s.Value.State is CostLayerState l ? new { stream = s.Key.ToString(), l.BaseLeft, l.Revaluation, l.RevaluationLeft, l.QuantityLeft } : null)
            .ToArray(),
        balances = Kernel.Journal.SelectMany(e => e.Entry.Lines).Where(l => l.Ledger is null)
            .GroupBy(l => string.Create(CultureInfo.InvariantCulture, $"{l.Account}|{l.Party}|{l.Stock}"))
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new { key = g.Key, amount = g.Sum(l => l.Amount.Amount) })
            .Where(x => x.amount != 0m)
            .ToArray(),
    });
}
