using NewDay.Kernel;
using NewDay.Modules.Inventory;
using NewDay.Modules.Manufacturing;

namespace NewDay.DemoData.Tests;

/// <summary>
/// DD121 and DD122 on <c>memory</c> (docs/specs/demo-data.md 2.5 "The period-end pass", 4b.8, DME35, V17; #602;
/// manufacturing.md A1, #597): the engine's costing pass calls <c>ProductionCostingWorker.SettleEndedPeriodsAsync</c> with
/// the stage day once a round commits nothing, so a standard order still released at a month end has that month settled
/// by the first costing pass on a later day, with the close path's derived id; a resumed run settles it once. The api half
/// (DD123, DD124) is in <see cref="PeriodEndPassApiTests"/>.
/// </summary>
[Collection(ManufacturingRunGroup.Name)]
public sealed class PeriodEndPassTests(ManufacturingRunFixture baseline, PeriodEndRunFixture fixture) : IClassFixture<PeriodEndRunFixture>
{
    /// <summary>Thu 1 Oct 2026: the first working day after the add-on's output on Wed 30 Sep.</summary>
    private static readonly DateOnly October1 = new(2026, 10, 1);

    /// <summary>Fri 2 Oct 2026: DD122's second cancellation day.</summary>
    private static readonly DateOnly October2 = new(2026, 10, 2);

    private static readonly DateOnly September = new(2026, 9, 1);

    /// <summary>
    /// DD121's last sentence: the small manufacturing run's plan, ledger and state fingerprints, pinned from main after #607
    /// merged and before #602 (as DD119 pins D2's). #602 must not change them: in <c>@1</c> the close path settles every ended
    /// month first and the pass finds nothing to send (4b.8).
    /// </summary>
    // Pinned on 8 Dec 2026 from feat/602-demo-period-end-pass at 2a6b8cb4 (main with #607 merged, no #602 product change).
    private static readonly DemoFingerprints? BaselineBefore602 = new(
        // Plan re-pinned after merging main 893afbd7 (#630 and earlier): main alone (6fff2a91, without v22) gives this Plan
        // too; was fb0dbe724d041775ff1f5755bf40920af3e66ca3773740712363389757fc6612.
        // Plan and State re-pinned after #58 (#717, main ad2860a8): it added an optional PostingGroup to resource.create and ResourceState; KernelJson writes it as
        // "postingGroup":null, so the plan hash of every resource.create and the state hash of every resource move. Ledger
        // unchanged; with that null member left out of the JSON, ad2860a8 gives the old values exactly (#746, not #736/#327).
        // Plan was e1ea2091c878c4d6fdabc59a9994bcc5550359d89e58629c611390d569e3fcdd.
        Plan: "3d4bee3accabc0c684819096e4aca5a4bdbd3c69ed85fc5d9e6310c7b4f2ecef",
        Ledger: "d53ccf9408090e7cf5231ef0fefa9a7de56de8b1298518201387c8de13fa2a51",
        // State re-pinned for EE pack v22 (#599): its PRODUCTS mapping rows and EU/FOREIGN × PRODUCTS setups are new setup
        // records; ledger unchanged. Was 726bc171e1b45ef520ff94d48cc457f26643a8c53188b8ced5fccd5543a736e2, then
        // 4026f2574c74c6612e9286050128b8c3ea71721135e0505a5d18511ccc2c64e9; main alone (6fff2a91) gives
        // 6556cb4c3d954791f723915297eab2237790acb5f067df1fbd7b89b35501a34f. Then f222866978287ec62ca7651fff08b0dedb24c6fa633aca36ff4456f21ba36e43
        // before #58 (see Plan).
        // Re-pinned for #503 (the buyer's address): a customer's record gains street2 and region, and the party snapshot of a
        // posted document gains both and printedAddress, the line the document prints. Plan and ledger unchanged; with only
        // these members left out of the JSON, #503 gives the old value exactly.
        // Was 3c23f71adb6c2141616b319e89cb7b1a93c68e2b2a4374c4699c3452a6bc831b.
        // Re-pinned for #911 (goods that come back bring back what was forwarded to them): cost.applied lines gain share, cost lines gain
        // later (null, or 0 for goods that came back), and the cost line of an average taking that came back later has its actual cost
        // instead of 0: SH-42 of OFF-002 368.16, MP-92 of PAINT-BLK 50.81 and of WIRE-08 6.53, each what its movement posted. Plan and
        // ledger unchanged; the journal is identical.
        // Was c348c5dca838f938a397f4d15894d0b0b771e59fcfc7f4126e68b7f76fc72187.
        // Re-pinned again for #911 (a late cost reads old movements on only once): the first cost.applied of each average item and location
        // gains backListedFrom 1, 15 events. Plan and ledger unchanged; with only that member left out of the JSON, the old value exactly.
        // Was 073bc209a2e642e8a6a6ddf03b2ca387e416af88187dc83de6406cefb315342f.
        // Re-pinned for #503 increment B (the logo): the issue snapshot of a posted document gains logo, null here. Plan and
        // ledger unchanged; with only that null member left out of the JSON, the old value comes back exactly.
        // Was b2b42c7e2242b735bd8a848cf9789cff281ddf247ad74a3fdd87097adf81ab11.
        // Re-pinned for #910 (the reversal difference): the production cost and movement records and production.cost-applied gain
        // members that are 0, null or empty here, because the demo reverses no output. Plan and ledger unchanged; with only these
        // members left out of the JSON, #910 gives the old value exactly.
        // Was accc07558d0d341b438436b0cfb818be9d03af754e0b1c3c3f1acf647baacec1.
        // Re-pinned for #922 (whatever can be posted can be reversed): a line of a standard item on a stock receipt gains movedValue,
        // here the 6 lines of the opening stock. Plan and ledger unchanged; with only that member left out of the JSON, the old value
        // comes back exactly.
        // Was 9daa32eecc44d0698e74328cb24ab56cf2cf330ee147b088410d5597c53bce6c.
        // Re-pinned for #923 (late costs of average items): each line of an average item in cost.applied gains onHand, the quantity on hand
        // after it: 259 lines in 177 events. Plan and ledger unchanged; with only that member left out of the JSON, the old value exactly.
        // Was bae6ce1bf8fa9a262346b59b1e8fd8d41f9d8cb1986bea59c17d2be47ecea0bf.
        State: "bae6ce1bf8fa9a262346b59b1e8fd8d41f9d8cb1986bea59c17d2be47ecea0bf");

    private RecordedRun Run => fixture.Run.AssertComplete();

    private PeriodEndOrderModule Module => fixture.Module;

    [Fact]
    public void DD121_the_add_on_order_is_released_with_a_partial_standard_output_on_30_September_and_never_closed()
    {
        // The given of DD121, read from the kernel's log: without it the scenario proves nothing.
        var order = Assert.IsType<string>(Module.OrderNo);
        var track = ProductionBook.Of(Run.Kernel.Log).Orders[order];
        Assert.Equal(PeriodEndOrderModule.Item, track.Item);
        Assert.Equal(PeriodEndOrderModule.September30, track.ReleasedOn);
        Assert.Null(track.ClosedOn);
        var output = Assert.Single(track.Live, p => p.Kind == "output");
        Assert.Equal(PeriodEndOrderModule.September30, output.Date);
        Assert.Contains(track.Live, p => p.Kind == "consumption" && p.Date == PeriodEndOrderModule.September30);
        Assert.True(PeriodEndOrderModule.OutputQuantity < track.Quantity, "The add-on must output only part of the order's quantity.");
        Assert.Equal(DayOfWeek.Thursday, October1.DayOfWeek);
        Assert.True(Demo.IsWorkingDay(October1));
    }

    [Fact]
    public void DD121_the_costing_pass_of_Thursday_1_October_settles_September_of_the_released_order_with_the_close_path_s_id()
    {
        // [SCENARIO] DD121: one production.settle-variances for the order and September, as manufacturing.costing, with the id
        // ProductionCostingWorker.VarianceCommandId(tenant, company, order, 2026-09-01, fingerprint), in the costing pass of
        // Thu 1 Oct; it commits a CA entry dated 30 Sep.
        var order = Assert.IsType<string>(Module.OrderNo);
        var settlement = Assert.Single(Settlements(Run), s => s.Command.OrderNo == order && s.Command.Period == September);
        Assert.Equal(new Actor(Manufacturing.CostingActor, ActorKind.System), settlement.Audit.Actor);
        Assert.DoesNotContain(settlement.Audit.PlanId, Run.PlanIds);

        // The derived id of the close path (manufacturing.md A1): a hash of (order, period, fingerprint) under the tenant.
        var settled = Assert.Single(Run.Kernel.Log, e => e.CommandId == settlement.Audit.CommandId && e.ContractName == "production.variances-settled");
        var json = Demo.Json(settled.Event);
        Assert.Equal(order, json.Str("orderNo"));
        Assert.Equal(September, json.Date("period"));
        var expectedId = ProductionCostingWorker.VarianceCommandId(Run.Target.Tenant, Run.Report.Company, order, September, json.Str("fingerprint"));
        Assert.Equal(expectedId, settlement.Audit.CommandId);

        // In the costing pass of Thu 1 Oct: after the last engine plan up to 1 Oct's stock stage, before any later plan.
        var (before, after) = Around(Run, settlement.Audit.CommandId);
        Assert.NotNull(before);
        Assert.True(
            before.BusinessDate == October1 && before.Stage <= DemoStage.Stock,
            $"The settlement came after plan {before.Key} ({Demo.Iso(before.BusinessDate)}, {before.Stage}), not in the costing pass of 1 Oct.");
        Assert.True(
            after is null || after.BusinessDate > October1 || after.Stage > DemoStage.Stock,
            $"The settlement came before plan {after?.Key} ({(after is null ? "-" : Demo.Iso(after.BusinessDate))}, {after?.Stage}), not in the costing pass of 1 Oct.");

        // It posts a CA entry dated 30 Sep (the month's end), balanced, between 4050 and WIP.
        var entry = Assert.Single(Run.Kernel.Journal, p => p.CommandId == settlement.Audit.CommandId);
        Assert.Equal(PeriodEndOrderModule.September30, entry.Entry.PostingDate);
        Assert.StartsWith("CA", entry.Entry.DocumentNo, StringComparison.Ordinal);
        Assert.Equal(entry.Entry.DocumentNo, json.StrOrNull("documentNo"));
        Assert.Equal(0m, entry.Entry.Lines.Sum(l => l.Amount.Amount));
        Assert.Contains(entry.Entry.Lines, l => l.Account == Manufacturing.Variances && l.Amount.Amount != 0m);
        Assert.Contains(entry.Entry.Lines, l => l.Account == Manufacturing.Wip && l.Amount.Amount != 0m);
        Assert.NotEmpty(json.Arr("posted"));
    }

    [Fact]
    public void DD121_no_other_settlement_of_the_add_on_order_and_every_other_settlement_is_the_close_path_s_on_its_order_s_close_day()
    {
        // [SCENARIO] DD121: every other production.settle-variances of the run is of an order closed on the business day of
        // its plan (the close path). In @1 the pass finds nothing else to send (4b.8).
        var order = Assert.IsType<string>(Module.OrderNo);
        var book = ProductionBook.Of(Run.Kernel.Log);
        var all = Settlements(Run);
        Assert.Single(all, s => s.Command.OrderNo == order);
        var others = all.Where(s => s.Command.OrderNo != order).ToArray();
        Assert.NotEmpty(others);
        foreach (var s in others)
        {
            var closedOn = book.Orders[s.Command.OrderNo].ClosedOn;
            Assert.True(closedOn is not null, $"Order {s.Command.OrderNo} was settled for {Demo.Iso(s.Command.Period)} but never closed.");
            var (before, _) = Around(Run, s.Audit.CommandId);
            Assert.NotNull(before);
            Assert.True(
                before.BusinessDate == closedOn,
                $"Order {s.Command.OrderNo} (closed {Demo.Iso(closedOn.Value)}) was settled for {Demo.Iso(s.Command.Period)} in the costing pass of {Demo.Iso(before.BusinessDate)}.");
            Assert.True(s.Command.Period <= Demo.MonthStart(closedOn.Value), $"Order {s.Command.OrderNo} was settled for {Demo.Iso(s.Command.Period)}, after its close's month.");
        }
    }

    [Fact]
    public async Task DD121_September_closes_the_run_completes_and_V17_passes_for_the_order()
    {
        // [SCENARIO] DD121: September's period.close commits, the run completes, and V17 passes for the order (V17 as amended
        // by #602: settle-variances of an order still released at Today with a standard output, for every month from its first
        // standard output's month that ended before the last working day on or before Today, is refused cost-up-to-date).
        Assert.Equal(DemoRunStatus.Complete, Run.Report.Status);
        var closes = Run.Executions.Where(s => s.Plan.Plan.Commands.Any(c => Demo.ContractName(c) == "period.close")).ToArray();
        Assert.All(closes, s => Assert.True(s.Result.Committed, $"period.close plan {s.Plan.Key} was refused: {Demo.Canonical(s.Result.Errors)}"));
        Assert.Contains(Run.Kernel.Log, e => e.ContractName == "period.closed" && Demo.Json(e.Event).Date("start") == September);

        var verify = Assert.IsType<DemoVerifyReport>(fixture.Verify);
        var v17 = Assert.Single(verify.Checks, c => c.Id == "V17");
        Assert.True(v17.Passed, "V17: " + string.Join("; ", v17.Findings));

        // The kernel itself: September, October and November (ended before Fri 4 Dec, the last working day on or before Today)
        // need no settlement of the order; a pass that never ran leaves September unsettled and is refused nothing.
        var order = Assert.IsType<string>(Module.OrderNo);
        var context = new CommandContext(Run.Target.Tenant, Run.Report.Company, new Actor(Manufacturing.CostingActor, ActorKind.System), Provenance: new Provenance("DD121 V17 check"));
        using (Run.Target.Clock.Set(Demo.Tallinn(Manufacturing.Today, 18)))
        {
            foreach (var month in new[] { September, new DateOnly(2026, 10, 1), new DateOnly(2026, 11, 1) })
            {
                var simulated = await Run.Kernel.SimulateAsync(context, new SettleProductionVariances(Guid.NewGuid(), order, month), Demo.Ct);
                Assert.False(simulated.Committed);
                Assert.True(
                    simulated.Errors.Any(e => e.Code == "production.cost-up-to-date"),
                    $"Settling {order} for {Demo.Iso(month)} was not refused cost-up-to-date: {Demo.Canonical(simulated.Errors)}");
            }
        }
    }

    [Fact]
    public void DD121_without_the_add_on_the_fingerprints_equal_the_baseline_pinned_before_602()
    {
        // [SCENARIO] DD121, last sentence: the plain small run is unchanged by #602 (4b.8: the close path settles first in @1).
        if (BaselineBefore602 is not { } pinned)
        {
            Assert.Fail("The baseline of the small manufacturing run is not pinned yet: pin it from main after #607 merged and before #602 (TODO(#602)).");
            return;
        }

        var run = baseline.Run.AssertComplete();
        Assert.Equal(pinned.Plan, run.Report.Fingerprints?.Plan);
        Assert.Equal(pinned.Ledger, run.Report.Fingerprints?.Ledger);
        Assert.Equal(pinned.State, run.Report.Fingerprints?.State);
    }

    [Fact]
    public async Task DD122_a_run_cancelled_after_the_stock_stage_of_1_October_before_its_costing_pass_settles_September_once_on_rerun()
    {
        // [SCENARIO] DD122, first case.
        var resumed = await CancelAndResumeAsync(October1);
        var order = resumed.OrderNo;

        // Cancelled before the 1 Oct pass: September of the order is not settled yet.
        Assert.DoesNotContain(resumed.FirstSettlements, s => s.Command.OrderNo == order);

        // The rerun's pass sends it once, with the derived id; nothing settles it twice.
        var settled = Assert.Single(resumed.Second.Kernel.Log, e => e.ContractName == "production.variances-settled" && Demo.Json(e.Event).Str("orderNo") == order);
        var json = Demo.Json(settled.Event);
        Assert.Equal(September, json.Date("period"));
        Assert.Equal(ProductionCostingWorker.VarianceCommandId(resumed.Second.Target.Tenant, resumed.Second.Report.Company, order, September, json.Str("fingerprint")), settled.CommandId);
        var audit = Assert.Single(resumed.Second.Kernel.Audit, a => a.CommandId == settled.CommandId);
        Assert.True(resumed.Second.Kernel.Audit.ToList().IndexOf(audit) >= resumed.AuditAfterFirst, "The September settlement was not sent by the rerun.");
        Assert.Single(Settlements(resumed.Second), s => s.Command.OrderNo == order);

        Assert.Equal(Run.Report.Fingerprints, resumed.Second.Report.Fingerprints);
    }

    [Fact]
    public async Task DD122_a_run_cancelled_after_the_stock_stage_of_2_October_sends_nothing_new_for_September_on_rerun()
    {
        // [SCENARIO] DD122, second case: the rerun's pass of 1 Oct sends nothing (September is settled) or is a duplicate.
        var resumed = await CancelAndResumeAsync(October2);
        var order = resumed.OrderNo;

        var first = Assert.Single(resumed.FirstSettlements, s => s.Command.OrderNo == order);
        Assert.Equal(September, first.Command.Period);

        Assert.Single(resumed.Second.Kernel.Log, e => e.ContractName == "production.variances-settled" && Demo.Json(e.Event).Str("orderNo") == order);
        Assert.Single(resumed.Second.Kernel.Audit, a => a.CommandId == first.Audit.CommandId);
        Assert.Single(Settlements(resumed.Second), s => s.Command.OrderNo == order);
        Assert.DoesNotContain(
            resumed.Second.Kernel.Audit.Skip(resumed.AuditAfterFirst),
            a => a.CommandName == "production.settle-variances" && ((SettleProductionVariances)a.Command).OrderNo == order);

        Assert.Equal(Run.Report.Fingerprints, resumed.Second.Report.Fingerprints);
    }

    /// <summary>A run cancelled after the last stock plan of a day, and the rerun on the same target.</summary>
    private sealed record Resumed(string OrderNo, IReadOnlyList<Settlement> FirstSettlements, int AuditAfterFirst, RecordedRun Second);

    private async Task<Resumed> CancelAndResumeAsync(DateOnly cancelDay)
    {
        var lastStock = Trading.StockPlans(Run.Plans).Last(p => p.BusinessDate == cancelDay).Key;
        var target = new MemoryTarget();

        var firstModule = PeriodEndOrderModule.September();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Demo.Ct);
        DemoPlanInterceptor stop = async (plan, mode, next, ct) =>
        {
            var result = await firstModule.Observe(plan, mode, next, ct);
            if (mode == ExecutionMode.Execute && result.Committed && plan.Key == lastStock)
            {
                await cancel.CancelAsync();
            }

            return result;
        };
        var first = await Demo.RunAsync(
            PeriodEndOrderModule.Options(Manufacturing.SmallRun()), target, stop, cancellationToken: cancel.Token,
            configure: PeriodEndOrderModule.Configure(firstModule));
        Assert.Equal(DemoRunStatus.Cancelled, first.Report.Status);
        Assert.DoesNotContain(first.Committed, s => s.Plan.BusinessDate > cancelDay);
        var order = Assert.IsType<string>(firstModule.OrderNo);
        var firstSettlements = Settlements(first);
        var auditAfterFirst = target.Kernel.Audit.Count;

        var secondModule = PeriodEndOrderModule.September();
        var second = (await Demo.RunAsync(
            PeriodEndOrderModule.Options(Manufacturing.SmallRun()), target, secondModule.Observe,
            configure: PeriodEndOrderModule.Configure(secondModule))).AssertComplete();
        Assert.Equal(order, secondModule.OrderNo);
        return new Resumed(order, firstSettlements, auditAfterFirst, second);
    }

    /// <summary>One <c>production.settle-variances</c> the kernel committed, with its audit record.</summary>
    internal sealed record Settlement(AuditRecord Audit, SettleProductionVariances Command);

    /// <summary>Every committed <c>production.settle-variances</c> of the run's company, in commit order.</summary>
    internal static IReadOnlyList<Settlement> Settlements(RecordedRun run) =>
        run.Kernel.Audit
            .Where(a => a.Company == run.Report.Company && a.CommandName == "production.settle-variances")
            .Select(a => new Settlement(a, Assert.IsType<SettleProductionVariances>(a.Command)))
            .ToArray();

    /// <summary>
    /// The engine plans committed immediately before and after a command in the kernel's audit trail: a worker's command
    /// belongs to the costing pass after the stage of <c>Before</c>.
    /// </summary>
    internal static (DemoPlan? Before, DemoPlan? After) Around(RecordedRun run, Guid commandId)
    {
        var plans = run.Plans.GroupBy(p => p.Plan.PlanId).ToDictionary(g => g.Key, g => g.First());
        var audit = run.Kernel.Audit;
        var index = -1;
        for (var i = 0; i < audit.Count; i++)
        {
            if (audit[i].CommandId == commandId)
            {
                index = i;
                break;
            }
        }

        Assert.True(index >= 0, $"Command {commandId} is not in the audit trail.");
        DemoPlan? before = null;
        for (var i = index - 1; i >= 0 && before is null; i--)
        {
            plans.TryGetValue(audit[i].PlanId, out before);
        }

        DemoPlan? after = null;
        for (var i = index + 1; i < audit.Count && after is null; i++)
        {
            plans.TryGetValue(audit[i].PlanId, out after);
        }

        return (before, after);
    }
}

/// <summary>
/// DD121's add-on run: the small manufacturing run on <c>memory</c> with <see cref="PeriodEndOrderModule"/> (output on
/// Wed 30 Sep 2026), followed by <c>verify</c>.
/// </summary>
public sealed class PeriodEndRunFixture : IAsyncLifetime
{
    private RecordedRun? _run;

    internal PeriodEndOrderModule Module { get; } = PeriodEndOrderModule.September();

    internal RecordedRun Run => _run ?? throw new InvalidOperationException("DD121's run did not finish.");

    internal DemoVerifyReport? Verify { get; private set; }

    /// <inheritdoc />
    public async ValueTask InitializeAsync()
    {
        _run = await Demo.RunAsync(
            PeriodEndOrderModule.Options(Manufacturing.SmallRun()),
            intercept: Module.Observe,
            configure: PeriodEndOrderModule.Configure(Module),
            cancellationToken: CancellationToken.None);
        if (_run.Report.Status == DemoRunStatus.Complete)
        {
            Verify = await DemoGenerator.VerifyAsync(_run.Options, _run.Target, PeriodEndOrderModule.Configure(Module)(Demo.Settings()), CancellationToken.None);
        }
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>
/// DD121's add-on (as DTE12 and DME4), in lane <c>stock</c> after <c>manufacturing@1</c>. In setup it creates its own made
/// item <see cref="Item"/> (standard) and component <see cref="Component"/> (average) with no planning parameters, so they
/// are outside the MRP read's scope; opening stock of the component at <c>PLANT</c>; a certified BOM and routing; and an
/// activated standard cost (its own cost version). On the working day before <see cref="OutputDay"/> it creates a standard
/// order of the item; on <see cref="OutputDay"/> it releases it, consumes for it and outputs part of its quantity; on
/// <see cref="CloseDay"/>, when set, it closes it. Without <see cref="CloseDay"/> the order stays released.
/// <para>
/// The order is created a working day before its release because an add-on plans a day before that day runs and cannot
/// read the order number a plan of the same day draws: the test's interceptor (<see cref="Observe"/>) reads it from the
/// creating plan's result, a duplicate's stored result included. Creating a draft order posts nothing and moves no stock.
/// </para>
/// </summary>
internal sealed class PeriodEndOrderModule(DateOnly outputDay, DateOnly? closeDay = null) : EmptyModule(ModuleCode, 1, Manufacturing.Module)
{
    public const string ModuleCode = "period-end-order";

    public const string Name = "period-end-order@1";

    public const string Item = "XPE-DESK";

    public const string Component = "XPE-TUBE";

    public const string CostVersion = "XPE-2026";

    public const decimal OrderQuantity = 10m;

    public const decimal OutputQuantity = 4m;

    /// <summary>Consumed on the output day: more than the 2 per unit the BOM plans for the output, so material usage varies too.</summary>
    public const decimal ConsumedQuantity = 9m;

    public static readonly DateOnly September30 = new(2026, 9, 30);

    private Guid? _createId;
    private int? _componentLine;

    public DateOnly OutputDay { get; } = outputDay;

    public DateOnly? CloseDay { get; } = closeDay;

    /// <summary>The working day before <see cref="OutputDay"/>.</summary>
    public DateOnly CreateDay
    {
        get
        {
            var day = OutputDay.AddDays(-1);
            while (!Demo.IsWorkingDay(day))
            {
                day = day.AddDays(-1);
            }

            return day;
        }
    }

    /// <summary>The order number, read from the creating plan's result.</summary>
    public string? OrderNo { get; private set; }

    public override IReadOnlyList<string> Lanes { get; } = [Trading.StockLane];

    /// <summary><c>production.create-order</c> is not in the table of 1.4 (there it is only an acceptance's follow-up).</summary>
    public override IReadOnlyDictionary<string, DemoActorRole> Actors { get; } = new Dictionary<string, DemoActorRole>
    {
        ["production.create-order"] = DemoActorRole.Owner,
    };

    /// <summary>DD121–DD123: output on Wed 30 Sep 2026, never closed.</summary>
    public static PeriodEndOrderModule September() => new(September30);

    /// <summary>DD124's fallback: output on Fri 30 Oct 2026, closed on Mon 2 Nov 2026.</summary>
    public static PeriodEndOrderModule October() => new(new DateOnly(2026, 10, 30), new DateOnly(2026, 11, 2));

    public static DemoOptions Options(DemoOptions scenario) => scenario with { Modules = [Name] };

    public static Func<DemoRunSettings, DemoRunSettings> Configure(IDemoModule module) => s => s with { Catalog = s.Catalog.With(module) };

    /// <summary>Passes the plan on and reads the order number and component line from the creating plan's result.</summary>
    public async Task<ExecutionResult> Observe(DemoPlan plan, ExecutionMode mode, DemoPlanSender next, CancellationToken cancellationToken)
    {
        var result = await next(plan, mode, cancellationToken);
        if (mode == ExecutionMode.Execute && result.Committed && _createId is { } id && plan.Plan.Commands.Any(c => c.CommandId == id))
        {
            var created = result.Events.Select(e => e.Event).OfType<ProductionOrderCreated>().Single(e => e.ItemNo == Item);
            OrderNo = created.OrderNo;
            _componentLine = created.Components.Single(c => c.ItemNo == Component).LineNo;
        }

        return result;
    }

    public override void Setup(DemoModuleContext context)
    {
        var start = context.Start;
        context.Plan("setup", Trading.StockLane, DemoStage.Setup, DemoActorRole.Owner, "setup", "A test desk made outside the weekly plan", [
            new CreateItem(context.Id("item/component"), Component, "Test steel tube", "PCS", "GOODS"),
            new CreateItem(context.Id("item/made"), Item, "Test desk", "PCS", "PRODUCTS", CostingMethod: CostingMethod.Standard),
            new PostStockReceipt(context.Id("stock"), start, Manufacturing.Plant, [new StockReceiptLine(Component, 100m, 10.00m, OffsetAccount: "2900")]),
            new SaveBomVersion(context.Id("bom"), Item, "V1", start, [new BomLine(Component, 2m, 0m, AbnormalTolerancePercent: 5m)], BomKind.Standard),
            new SaveRoutingVersion(context.Id("routing"), Item, "V1", start, [new RoutingOperation(10, "ASSY", null, 0m, 0.5m, 1m, AbnormalTolerancePercent: 25m)], 1m),
            new CertifyBomVersion(context.Id("bom/certify"), Item, "V1"),
            new CertifyRoutingVersion(context.Id("routing/certify"), Item, "V1"),
            new CreateCostVersion(context.Id("cost/version"), CostVersion, "Test desk standard cost", start),
            new SetStandardCost(context.Id("cost/component"), CostVersion, Component, new CostElements(Material: 10.00m)),
            new RollUpStandardCost(context.Id("cost/roll-up"), CostVersion, [Item]),
            new ActivateStandardCost(context.Id("cost/activate"), Item, CostVersion, start),
        ]);
    }

    public override void PlanDay(DemoModuleContext context, DateOnly day)
    {
        if (day == CreateDay)
        {
            var create = new CreateProductionOrder(context.Id("order/create"), Item, Manufacturing.Plant, OutputDay, OrderQuantity, DueDate: OutputDay);
            _createId = create.CommandId;
            context.Plan("order/create", Trading.StockLane, DemoStage.Stock, DemoActorRole.Owner, "order", "A test desk order outside the weekly plan", [create]);
        }
        else if (day == OutputDay)
        {
            var order = OrderNo ?? throw new InvalidOperationException($"The order created on {Demo.Iso(CreateDay)} was not observed: pass {nameof(Observe)} as the run's interceptor.");
            context.Plan("order/work", Trading.StockLane, DemoStage.Stock, DemoActorRole.Owner, "order", "Start the test desks and finish the first few", [
                new ReleaseProductionOrder(context.Id("order/release"), order, day),
                new PostProductionConsumption(context.Id("order/consume"), order, day, [new ProductionConsumptionLine(ConsumedQuantity, ComponentLineNo: _componentLine)]),
                new PostProductionOutput(context.Id("order/output"), order, day, [new ProductionOutputLine(OutputQuantity)]),
            ]);
        }
        else if (day == CloseDay)
        {
            var order = OrderNo ?? throw new InvalidOperationException("The order was not observed.");
            context.Plan("order/close", Trading.StockLane, DemoStage.Stock, DemoActorRole.Owner, "order", "Close the test desk order", [
                new CloseProductionOrder(context.Id("order/close"), order, day),
            ]);
        }
    }
}
