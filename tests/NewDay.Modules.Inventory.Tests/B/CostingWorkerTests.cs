using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory.Tests.A2;
using static NewDay.Modules.Inventory.Tests.B.CostingTestData;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests.B;

/// <summary>
/// docs/specs/costing.md §8 The worker (COST71, COST73, COST74; COST70 is in the contracts tests, COST72 and COST75 are
/// PostgreSQL and host tests): the loop's outcomes, redelivery, the injected refusal, and COST71 on every commit.
/// </summary>
public sealed class CostingWorkerTests
{
    /// <summary>A history with every kind of line: receipts, issues, a transfer, a bin move, a count, reversals.</summary>
    internal static CostingHarness RichHistory()
    {
        // ST-1, ST-2: G10 at SHOP; ST-3, ST-4: F into MAIN; ST-5: transfer MAIN → SHOP; ST-6: issue at SHOP on 4100.
        var costing = NewCosting([.. G10(), .. G40Main(), TransferF(Nov(4))]);
        costing.Run(IssueF(Nov(5), 12m, OtherExpense, DeptOf("OPS")));
        costing.Run(Receipt(Nov(5), Main, RLine(W, 10m, 12.50m, A01)));
        costing.Run(InventoryA2TestData.Move(Nov(6), Main, InventoryA2TestData.MLine(W, 4m, A01, A02)));
        costing.Run(Issue(Nov(6), Main, ILine(W, 3m, A02)));
        costing.Stop();
        costing.Run(Reverse("ST-6", Nov(7)));
        costing.Run(InventoryA2TestData.Count(Nov(8), Shop, InventoryA2TestData.CLine(F, 30m)), InventoryA2TestData.AnnaPosts);
        costing.Run(Reverse("ST-5", Nov(9)));
        costing.Start();
        return costing;
    }

    [Fact]
    public void COST71_every_cost_adjust_commit_reads_and_writes_nothing_a_posting_locks()
    {
        // [SCENARIO] COST71: the harness checks every cost.adjust and period.close audit record; here every one of them.
        var costing = RichHistory();
        var adjusts = costing.Kernel.Audit.Count(a => a.CommandName == "cost.adjust");

        Assert.True(adjusts >= 8, $"Only {adjusts} cost.adjust commits.");
        Assert.Equal(adjusts, costing.CheckedCostCommits);
        CostingChecks.NothingPending(CostingChecks.Snapshot(costing.Kernel, Company));
    }

    [Fact]
    public void COST73_redelivering_every_event_to_the_same_worker_and_a_fresh_one_changes_nothing()
    {
        // [SCENARIO] COST73
        var costing = RichHistory();
        var before = costing.Fingerprint();

        var same = costing.Redeliver();
        var fresh = costing.Redeliver(freshWorker: true);

        Assert.Equal(before, costing.Fingerprint());
        Assert.All([.. same, .. fresh], a => Assert.Contains(a.Outcome, new[] { CostBatchOutcome.Duplicate, CostBatchOutcome.Stale, CostBatchOutcome.UpToDate }));
    }

    [Fact]
    public void COST73_resending_every_worker_batch_under_its_derived_id_is_a_duplicate()
    {
        // "Running cost adjustment twice changes nothing": the batches the worker sent, sent again.
        var costing = RichHistory();
        var before = costing.Fingerprint();
        var batches = costing.Attempts.Where(a => a.Outcome == CostBatchOutcome.Committed).ToArray();
        Assert.NotEmpty(batches);

        foreach (var batch in batches)
        {
            var command = new AdjustCost(batch.CommandId, batch.ItemNo, batch.LocationCode, batch.FromVersion, batch.ToVersion);
            Assert.Equal(CostingWorker.BatchCommandId(TestContexts.Default.Tenant, Company, batch.ItemNo, batch.LocationCode, batch.FromVersion, batch.ToVersion), batch.CommandId);
            Assert.True(costing.Kernel.Execute(WorkerContext, CommandPlan.Of(command)).Duplicate);
        }

        Assert.Equal(before, costing.Fingerprint());
    }

    [Fact]
    public void COST73_the_worker_skips_events_at_or_below_the_position_without_sending_anything()
    {
        var costing = NewCosting([.. G10(), IssueF(Nov(4), 15m)]);
        var audit = costing.Kernel.Audit.Count;

        var attempts = costing.Redeliver();

        Assert.All(attempts, a => Assert.NotEqual(CostBatchOutcome.Committed, a.Outcome));
        Assert.Equal(audit, costing.Kernel.Audit.Count);
        Assert.DoesNotContain(attempts, a => a.FromVersion <= 3);
    }

    [Fact]
    public void COST73_the_batch_id_depends_on_company_item_location_and_range()
    {
        var tenant = TestContexts.Default.Tenant;
        var id = CostingWorker.BatchCommandId(tenant, Company, F, Shop, 1, 3);

        Assert.Equal(id, CostingWorker.BatchCommandId(tenant, Company, F, Shop, 1, 3));
        Assert.Equal(6, new[]
        {
            id,
            CostingWorker.BatchCommandId(tenant, Company, F, Main, 1, 3),
            CostingWorker.BatchCommandId(tenant, Company, W, Shop, 1, 3),
            CostingWorker.BatchCommandId(tenant, Company, F, Shop, 1, 2),
            CostingWorker.BatchCommandId(tenant, Company, F, Shop, 2, 3),
            CostingWorker.BatchCommandId(tenant, new CompanyId(Guid.NewGuid()), F, Shop, 1, 3),
        }.Distinct().Count());
        Assert.Equal(new Actor("inventory.costing", ActorKind.System), CostingWorker.Actor);
    }

    [Fact]
    public void COST74_an_unhandled_refusal_stops_the_item_keeps_it_pending_and_the_next_movement_retries_it()
    {
        // [SCENARIO] COST74
        var refusal = new InjectedCostRefusal { Item = F };
        var costing = NewCostingWith([refusal], G10St1());
        Assert.False(costing.Pending(F, Shop)); // the switch is still off

        refusal.On = true;
        costing.Run(G10St2());
        costing.Run(IssueF(Nov(4), 15m));

        var refused = costing.Attempts.Where(a => a.Outcome == CostBatchOutcome.Refused).ToArray();
        Assert.Equal(2, refused.Length); // once on ST-2's event, retried once on ST-3's
        Assert.All(refused, r => Assert.Equal((InjectedCostRefusal.Code, 2L), (r.Error?.Code, r.FromVersion)));
        Assert.DoesNotContain(costing.Attempts, a => a.Outcome == CostBatchOutcome.Committed && a.FromVersion >= 2);
        Assert.True(costing.Pending(F, Shop));
        Assert.Equal(1L, costing.Position(F, Shop));
        var close = RefuseCost(costing, new ClosePeriod(Id(), Nov(1)));
        Assert.Contains(close.Errors, e => e.Code == "cost.pending" && Arg(e, "item") == F && Arg(e, "version") == "2");

        refusal.On = false;
        costing.Run(IssueF(Nov(5), 1m));

        Assert.False(costing.Pending(F, Shop));
        Assert.Equal(4L, costing.Position(F, Shop)); // v1–v4: ST-1, ST-2, ST-3, ST-4
        Assert.Equal(Nov(4), Ca(costing.Kernel, "CA-1").PostingDate);
    }

    [Fact]
    public async Task COST74_the_refused_item_is_on_the_pending_list_and_a_period_event_retries_it()
    {
        // [SCENARIO] COST74, retried by a period event (period.soft-closed walks the directory).
        var refusal = new InjectedCostRefusal { Item = F };
        var costing = NewCostingWith([refusal], G10());
        refusal.On = true;
        costing.Run(IssueF(Nov(4), 15m));

        var pending = Assert.Single(await All<CostPendingRow>(costing.Kernel, InventoryReadNames.CostPending));
        Assert.Equal((F, Shop, 3L), (pending.ItemNo, pending.LocationCode, pending.Version));

        refusal.On = false;
        costing.Run(new SoftClosePeriod(Id(), Nov(1), ["cost.adjust"]));

        Assert.False(costing.Pending(F, Shop));
        Assert.Empty(await All<CostPendingRow>(costing.Kernel, InventoryReadNames.CostPending));
    }

    [Fact]
    public void COST74_a_refusal_for_one_item_does_not_stop_the_others()
    {
        var refusal = new InjectedCostRefusal { Item = F, On = true };
        var costing = NewCostingWith([refusal]);

        costing.Run(G10St1());
        costing.Run(Receipt(Nov(2), Shop, RLine(W, 2m, 5.00m)));

        Assert.True(costing.Pending(F, Shop));
        Assert.False(costing.Pending(W, Shop));
    }

    /// <summary>A validator that refuses <c>cost.adjust</c> for one item while switched on (COST74).</summary>
    private sealed class InjectedCostRefusal : IModule, ICommandValidator<AdjustCost>
    {
        public const string Code = "test.injected-refusal";

        public required string Item { get; init; }

        public bool On { get; set; }

        public string Name => "test-cost-refusal";

        public void Register(IModuleBuilder builder) => builder.Validate<AdjustCost>(this);

        public IEnumerable<TypedError> Validate(AdjustCost command, IReadContext reads) =>
            On && command.ItemNo == Item ? [new TypedError(Code, "Injected refusal.", "itemNo", "test")] : [];
    }
}
