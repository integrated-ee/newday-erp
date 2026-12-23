using NewDay.Kernel;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.CycData;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// #1031 (erratum E61): the costing worker settles a month again when its inputs return to what an earlier settlement of the worker had.
/// The id of its command had only the inputs, so the command was taken for that one sent again and the month stayed stale.
/// </summary>
public sealed class CycleSettledAgainTests
{
    [Fact]
    public void A_month_whose_late_cost_is_credited_is_settled_again_by_the_worker()
    {
        // MO-51 uses 100 screws of its own receipt; 20.00 of freight on them follows them into the order (rule 2), and is credited.
        var h = CycHarness(null, LateCostRule(2, Nov(1)));
        var docs = Cyc(h);
        var po = No(h.Run(Po(V1, Dec(16), Plant, PoLine(Sw, 100m, 0.10m))), "PO");
        h.Run(IssuePo(po));
        var receipt = No(h.Run(Receive(po, Dec(16), RcLine(1, 100m))), "GR");
        h.Run(Consume(docs.Mo51, Dec(16), Unplanned(Sw, 100m)));

        SettledForthAndBack(
            h,
            () => ChargeInvoice(V4, "V4-60", Dec(20), receipt, 1, 20.00m),
            () => ChargeCredit(V4, "V4-60C", Dec(21), receipt, 1, 20.00m));
    }

    [Fact]
    public void A_month_whose_extra_hour_is_reversed_is_settled_again_by_the_worker()
    {
        var h = CycHarness();
        var docs = Cyc(h);
        var extra = "";

        SettledForthAndBack(
            h,
            () => Time(docs.Mo51, Dec(20), Op(10, 1m)),
            () => ReversePosting(extra, Dec(21)),
            r => extra = PostingNo(r));
    }

    [Fact]
    public void A_month_settled_with_fixed_values_returns_to_the_solved_ones_of_an_earlier_settlement()
    {
        // The worker settled November and December. An extra hour makes November stale, and somebody settles December with fixed values before
        // the worker runs again. With the hour reversed, November is as it was settled, so December returns to solved, on the first inputs.
        var h = CycHarness();
        var docs = Cyc(h, new CycRun(StepsOneTwoInNovember: true));
        var k = h.Kernel;
        h.Today = Jan(1);
        h.Quiesce();
        var first = CycleOf(k, Solvent, Dec26)!;
        Assert.Equal(CycleBasis.Solved, first.Basis);
        var values = h.Values();

        h.Today = null;
        var extra = PostingNo(h.Run(Time(docs.Mo50, Nov(20), Op(10, 1m))));
        h.Run(Settle(Solvent, Dec26, useFixedValues: true));
        var between = CycleOf(k, Solvent, Dec26)!;
        Assert.Equal((CycleBasis.Fixed, (CycleFixedReason?)CycleFixedReason.Previous), (between.Basis, between.FixedReason));
        h.Run(ReversePosting(extra, Nov(21)));
        h.Today = Jan(1);
        h.Quiesce();

        var last = CycleOf(k, Solvent, Dec26)!;
        Assert.Equal((CycleBasis.Solved, (CycleFixedReason?)null, first.Fingerprint, (long?)null), (last.Basis, last.FixedReason, last.Fingerprint, last.Cursor));
        Assert.Equal(values, h.Values());
        Assert.All(h.CycleAttempts, a => Assert.Equal((CostBatchOutcome.Committed, (TypedError?)null), (a.Outcome, a.Error)));
        EveryEntryBalances(k);
    }

    /// <summary>
    /// The worker settles December, again after <paramref name="forth"/>, and once more after <paramref name="back"/>, which gives the inputs of
    /// the first time.
    /// </summary>
    private static void SettledForthAndBack(ManufacturingHarness h, Func<Command> forth, Func<Command> back, Action<ExecutionResult>? after = null)
    {
        var k = h.Kernel;
        h.Today = Jan(1);
        h.Quiesce();
        var first = CycleOf(k, Solvent, Dec26)!;
        var values = Values();

        var result = h.Run(forth());
        after?.Invoke(result);
        Assert.NotEqual(first.Fingerprint, CycleOf(k, Solvent, Dec26)!.Fingerprint);
        Assert.NotEqual(values, Values());

        h.Run(back());
        var last = CycleOf(k, Solvent, Dec26)!;
        Assert.Equal((first.Fingerprint, (long?)null), (last.Fingerprint, last.Cursor));
        Assert.Equal(values, Values());
        Assert.All(h.CycleAttempts, a => Assert.Equal((CostBatchOutcome.Committed, (TypedError?)null), (a.Outcome, a.Error)));
        Assert.Equal(h.CycleAttempts.Count, h.CycleAttempts.Select(a => a.CommandId).Distinct().Count());
        EveryEntryBalances(k);

        (string?, string?, decimal, decimal) Values() =>
            (CycleStreamOf(k, Solvent, Plant, Dec26)!.UnitCostFraction, CycleStreamOf(k, Spent, Plant, Dec26)!.UnitCostFraction, Inv(k, Spent), Inv(k, Coating));
    }
}
