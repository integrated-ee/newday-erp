using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Inventory.Tests.B.CostingTestData;
using static NewDay.Modules.Inventory.Tests.B.CostPendingOpenSetKit;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests.B;

/// <summary>
/// #771: the close blocker <c>cost.pending</c> (docs/specs/costing.md §6, COST50–COST57) reads an open set of the items
/// and locations whose cost adjustment is pending, not three streams of every item and location that ever moved.
/// Behaviour is unchanged (the blocker's and the refusal's texts, args, suggestion and order; pending from the movement
/// at the cost position + 1, blocking a period that ends on or after its date), including items and locations that leave
/// the open set once costed and come back with their next posting, and replay. The footprint: the close reads no key of
/// an item and location that is costed, and hundreds of costed items and locations add nothing to it. In memory; the
/// PostgreSQL side is <see cref="CostPendingOpenSetPostgresTests"/>, random histories <see cref="CostPendingOpenSetPropertyTests"/>.
/// </summary>
public sealed class CostPendingOpenSetTests
{
    private static ClosePeriod CloseNovember() => new(Id(), Nov(1));

    /// <summary>COST50: G10 costed (versions 1–2), then the worker stops and ST-3 (issue F 15) is posted on 28 Nov (version 3).</summary>
    private static CostingHarness Cost50()
    {
        var costing = NewCosting(G10());
        costing.Stop();
        costing.Run(IssueF(Nov(28), 15m));
        return costing;
    }

    /// <summary>The slot for November and a preview of the close of November both give exactly these blockers (none: the close commits without warnings).</summary>
    private static async Task AssertNovemberAsync(CostingHarness costing, params TypedError[] blockers)
    {
        Assert.Equal(Json(blockers), Json(await SlotAsync(costing.Kernel, Nov(1), Nov(30))));
        var preview = costing.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(CloseNovember()));
        if (blockers.Length == 0)
        {
            Assert.True(preview.Succeeded, Json(preview.Errors));
            Assert.Null(Assert.Single(Emitted<PeriodClosed>(preview)).Warnings);
        }
        else
        {
            Assert.Equal(Json(Refusal(Nov(1), Nov(30), blockers)), Json(preview.Errors));
        }

        Assert.Equal(Json(KernelPending(costing.Kernel)), Json(Fold(costing.Kernel.Log)));
    }

    // ---- behaviour unchanged -----------------------------------------------------------------------------------------

    [Fact]
    public async Task COST50_the_blocker_and_the_refusal_keep_their_text_args_and_suggestion()
    {
        // [SCENARIO] COST50, word for word: period.close-blocked first (its rule and suggestion are the blocker's), then
        // cost.pending FILTER:SHOP from 28 Nov, version 3. A pending movement blocks every period that ends on or after
        // its date, December too, and no period that ends before it.
        var costing = Cost50();
        var blocker = Pending(F, Shop, Nov(28), 3);

        var result = RefuseCost(costing, CloseNovember());

        Assert.Equal(Json(Refusal(Nov(1), Nov(30), blocker)), Json(result.Errors));
        Assert.Equal(Json(new[] { blocker }), Json(await SlotAsync(costing.Kernel, Nov(1), Nov(30))));
        Assert.Equal(Json(new[] { blocker }), Json(await SlotAsync(costing.Kernel, Nov(1), Nov(28))));
        Assert.Equal(Json(new[] { blocker }), Json(await SlotAsync(costing.Kernel, December(1), December(31))));
        Assert.Empty(await SlotAsync(costing.Kernel, Nov(1), Nov(27)));
    }

    [Fact]
    public async Task COST51_an_item_and_location_leaves_the_close_once_costed_and_comes_back_with_its_next_posting()
    {
        // [SCENARIO] COST50/COST51 with FILTER:SHOP moving in and out of the open set: a posting to the pending stream keeps
        // the first pending version; a partial cost.adjust moves it; a full one takes the pair out; a receipt and a reversal
        // dated in the period bring it back; the worker takes it out again and the close commits (simulate = commit).
        var costing = Cost50();
        await AssertNovemberAsync(costing, Pending(F, Shop, Nov(28), 3));

        costing.Run(IssueF(Nov(29), 1m));
        await AssertNovemberAsync(costing, Pending(F, Shop, Nov(28), 3));

        costing.Run(Adjust(F, Shop, toVersion: 3));
        await AssertNovemberAsync(costing, Pending(F, Shop, Nov(29), 4));

        costing.Run(Adjust(F, Shop));
        await AssertNovemberAsync(costing);

        costing.Run(Receipt(Nov(30), Shop, RLine(F, 2m, 4.00m)));
        await AssertNovemberAsync(costing, Pending(F, Shop, Nov(30), 5));

        costing.Run(Adjust(F, Shop));
        await AssertNovemberAsync(costing);

        costing.Run(Reverse("ST-4", Nov(30)));
        await AssertNovemberAsync(costing, Pending(F, Shop, Nov(30), 6));

        costing.Start();
        await AssertNovemberAsync(costing);
        Assert.Null(Assert.Single(Emitted<PeriodClosed>(costing.RunSimulated(CloseNovember()))).Warnings);
    }

    [Fact]
    public async Task COST52_an_item_and_location_pending_from_December_lets_November_close_and_blocks_December()
    {
        // [SCENARIO] COST52 and the period after it: FILTER:SHOP costed through 3, then an issue on 2 Dec (version 4). The
        // close of November commits; the close of December is refused with the blocker, word for word.
        var costing = NewCosting([.. G10(), IssueF(Nov(4), 15m)]);
        costing.Stop();
        costing.Run(IssueF(December(2), 1m));
        var december = Pending(F, Shop, December(2), 4);

        await AssertNovemberAsync(costing);
        Assert.Equal(Json(new[] { december }), Json(await SlotAsync(costing.Kernel, December(1), December(31))));
        Assert.Null(Assert.Single(Emitted<PeriodClosed>(costing.RunSimulated(CloseNovember()))).Warnings);

        var refused = RefuseCost(costing, new ClosePeriod(Id(), December(1)));

        Assert.Equal(Json(Refusal(December(1), December(31), december)), Json(refused.Errors));
    }

    [Fact]
    public async Task COST53_the_two_items_and_locations_of_a_transfer_block_in_subject_order_and_each_leaves_once_costed()
    {
        // [SCENARIO] COST53: G40's receipts at MAIN (2 and 3 Nov) and a transfer MAIN → SHOP on 29 Nov, all pending: two
        // blockers in subject order (FILTER:MAIN from 2 Nov, FILTER:SHOP from 29 Nov), the refusal counting both. Each
        // cost.adjust of MAIN costs one date's run of rows, so MAIN's first pending version moves (3 Nov, then 29 Nov)
        // until it leaves; costing SHOP then leaves none.
        var costing = NewCosting();
        costing.Stop();
        foreach (var command in (Command[])[.. G40Main(), TransferF(Nov(29))])
        {
            costing.Run(command);
        }

        await AssertNovemberAsync(costing, Pending(F, Main, Nov(2), 1), Pending(F, Shop, Nov(29), 1));

        costing.Run(Adjust(F, Main));
        await AssertNovemberAsync(costing, Pending(F, Main, Nov(3), 2), Pending(F, Shop, Nov(29), 1));

        costing.Run(Adjust(F, Main));
        await AssertNovemberAsync(costing, Pending(F, Main, Nov(29), 3), Pending(F, Shop, Nov(29), 1));

        costing.Run(Adjust(F, Main));
        await AssertNovemberAsync(costing, Pending(F, Shop, Nov(29), 1));

        costing.Run(Adjust(F, Shop));
        await AssertNovemberAsync(costing);
    }

    [Fact]
    public void Replay_rebuilds_the_same_rows_and_the_replayed_close_gives_the_same_refusal()
    {
        // [INVARIANT] Replay = state (ADR 0045 for whatever rows the open set keeps): after pairs moved in and out of the
        // open set, folding the log from scratch gives the same inventory rows and the same refusal of the close.
        var costing = Cost50();
        costing.Run(Adjust(F, Shop));
        costing.Run(IssueF(Nov(29), 1m));
        costing.Run(Receipt(Nov(2), Main, RLine(W, 10m, 12.50m, A01)));
        costing.Run(Adjust(W, Main));
        costing.Run(Receipt(Nov(3), Main, RLine(W, 1m, 12.50m, A01)));
        var expected = Refusal(Nov(1), Nov(30), Pending(F, Shop, Nov(29), 4), Pending(W, Main, Nov(3), 2));
        var categories = InventorySyncCategories(costing.Kernel.Catalog);

        var replayed = costing.Kernel.Replay();

        Assert.Equal(SyncRows(costing.Kernel.Streams(), categories), SyncRows(replayed.Streams(), categories));
        ReplayAssert.RebuildsIdenticalState(costing.Kernel);
        Assert.Equal(Json(expected), Json(RefuseCost(costing, CloseNovember()).Errors));
        Assert.Equal(Json(expected), Json(replayed.Simulate(TestContexts.Default, CommandPlan.Of(CloseNovember())).Errors));
    }

    // ---- the footprint (#771) ---------------------------------------------------------------------------------------

    [Fact]
    public void The_close_reads_no_key_of_an_item_and_location_that_is_costed()
    {
        // [SCENARIO] #771: WIDGET:MAIN, PAINT:SHOP, SCANNER:MAIN and FILTER:MAIN costed; FILTER:SHOP pending from 28 Nov.
        // The close is refused for FILTER:SHOP alone and reads no stream keyed by a costed item and location (no cost
        // stream, no movement row, no cost inbox); today it reads three of each.
        var costing = NewCosting([Inv20(), Inv24(), Inv26(), .. G40Main(), .. G10()]);
        costing.Stop();
        costing.Run(IssueF(Nov(28), 15m));
        (string, string)[] costed = [(W, Main), (P, Shop), (S, Main), (F, Main)];
        Assert.All(costed, p => Assert.False(costing.Pending(p.Item1, p.Item2)));

        var result = RefuseCost(costing, CloseNovember());

        Assert.Equal(Json(Refusal(Nov(1), Nov(30), Pending(F, Shop, Nov(28), 3))), Json(result.Errors));
        AssertNoKeyOf(result, costed, "costed");
        CostingChecks.CloseReadsNoPostingLock(Reads(result));
    }

    /// <summary>
    /// <paramref name="items"/> plain items received at SHOP and at MAIN on 2 Nov and costed by the worker, FILTER:SHOP
    /// costed (G10); then, with the worker stopped, FILTER:SHOP pending from 28 Nov (version 3) and WIDGET:MAIN from 29 Nov
    /// (version 1).
    /// </summary>
    private static CostingHarness CostedPairsAndTwoPending(int items)
    {
        var nos = ItemNos(items);
        var costing = NewCosting([.. nos.Select(no => (Command)Item(no, "Part " + no, "PCS")), .. G10()]);
        costing.Run(Receipt(Nov(2), Shop, [.. nos.Select(no => RLine(no, 1m, 1.00m))]));
        costing.Run(Receipt(Nov(2), Main, [.. nos.Select(no => RLine(no, 1m, 1.00m, A01))]));
        costing.Stop();
        costing.Run(IssueF(Nov(28), 15m));
        costing.Run(Receipt(Nov(29), Main, RLine(W, 1m, 12.50m, A01)));
        Assert.All(nos, no => Assert.False(costing.Pending(no, Shop) || costing.Pending(no, Main)));
        return costing;
    }

    [Fact]
    public void Hundreds_of_costed_items_and_locations_add_nothing_to_the_close_footprint()
    {
        // [SCENARIO] #771, the footprint bound: with 2 pending pairs, the close of a company with 6 costed items and
        // locations and the close of one with 300 give the same refusal and touch the same number of names (decision 17)
        // give or take 2; today the second reads about three more names per costed pair (≈ 880 more).
        var few = CostedPairsAndTwoPending(3);
        var many = CostedPairsAndTwoPending(150);
        var expected = Refusal(Nov(1), Nov(30), Pending(F, Shop, Nov(28), 3), Pending(W, Main, Nov(29), 1));

        var small = RefuseCost(few, CloseNovember());
        var large = RefuseCost(many, CloseNovember());

        Assert.Equal(Json(expected), Json(small.Errors));
        Assert.Equal(Json(expected), Json(large.Errors));
        AssertNoKeyOf(large, Pairs(many.Kernel).Where(p => p is not (F, Shop) and not (W, Main)), "costed");
        var (a, b) = (Names(small).Count, Names(large).Count);
        Assert.True(b - a <= 2, $"The close touched {a} names with 6 costed items and locations and {b} with 300: it must grow with the pending ones only.");
    }
}
