using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ReversalFits.ReversalFitsKit;

namespace NewDay.Modules.Manufacturing.Tests.ReversalFits;

using Size = ReversalFitsKit.Size;

/// <summary>
/// #922 (docs/specs/inventory.md, "Reversal", erratum of 22 Dec 2026, points 1 and 2): INV110 for items that each have a posting setup and
/// an adjustment account of their own and for time with fixed overhead hours, and the two cases in which a reversal does need more names
/// than its posting.
/// </summary>
public sealed class ReversalReadsTests
{
    private const string OhFit = "OH-FIT";

    /// <summary>What the company does before the document, with a product group for each of its items and an adjustment account for each group.</summary>
    private static IEnumerable<Command> OwnAccounts(Doc doc)
    {
        var items = 0;
        foreach (var command in Before(doc))
        {
            if (command is not CreateItem item)
            {
                yield return command;
                continue;
            }

            var (group, account) = ($"G{++items:000}", $"7{items:000}");
            yield return Account(account, $"Adjustment {group}");
            yield return new CreateProductPostingGroup(Id(), group, $"Items of {group}");
            yield return new SetGeneralPostingSetup(Id(), EstonianPostingGroups.Domestic, group, EstonianAccounts.Revenue, EstonianAccounts.Purchases);
            yield return new SetInventoryPostingSetup(Id(), group, InventoryAccount, account, Ppv, Revaluation);
            yield return new SetOrderPostingSetup(Id(), group, Grni, Sni, Cogs, PriceDifference);
            yield return MfgSetup(group);
            yield return item with { ProductGroup = group };
        }
    }

    /// <summary>The document, with the offset account on each line where a line can name one.</summary>
    private static Command Against(string? offset, Command posting) => posting switch
    {
        PostStockReceipt r when offset is not null => r with { Lines = [.. r.Lines.Select(l => l with { OffsetAccount = offset })] },
        PostStockIssue i when offset is not null => i with { Lines = [.. i.Lines.Select(l => l with { OffsetAccount = offset })] },
        _ => posting,
    };

    /// <summary>The names of the document and of its reversal, after the standard of its items went from 2.00 to 3.33 if it changed.</summary>
    private static (HashSet<string> Posting, HashSet<string> Reversal) MeasureOwnAccounts(Doc doc, string? offset, bool changed = false)
    {
        var givens = OwnAccounts(doc).ToArray();
        var kernel = NewCompany(1_000_000, givens);
        var (posted, posting) = RunCounted(kernel, Against(offset, Posting(doc)));
        if (changed)
        {
            Run(kernel, CostVersion(Std2027, Nov(6)));
            foreach (var item in givens.OfType<CreateItem>())
            {
                Run(kernel, Set(Std2027, item.No, 3.33m));
                Run(kernel, Activate(item.No, Std2027, Nov(6)));
            }
        }

        return (posting, RunCounted(kernel, Reversal(doc, posted)).Names);
    }

    public static TheoryData<Kind, string?> OfGoods => new(
        from kind in Enum.GetValues<Kind>()
        from offset in new[] { null, Adjustment }
        where kind is not (Kind.Time or Kind.Output) && (offset is null || kind is Kind.Receipt or Kind.Issue)
        select (kind, offset));

    [Theory]
    [MemberData(nameof(OfGoods))]
    public void INV110_holds_when_each_item_has_a_posting_setup_and_an_adjustment_account_of_its_own(Kind kind, string? offset)
    {
        // [SCENARIO] INV110. A posting setup and the name of an account are names of the plan too. A line that names its offset account
        // needs no other to be posted, and its reversal needs the adjustment account's only to post a difference there. A bin move posts
        // no entry, so neither it nor its reversal needs a setup. (An output has one item.)
        foreach (var ware in new[] { new Ware(ItemTracking.None, CostingMethod.Fifo), new Ware(ItemTracking.Lot, CostingMethod.Standard) })
        {
            Doc Of(int items) => new(kind, ware, new Size(items, 1, 2), Bins: kind == Kind.BinMove);
            var (one, many) = (MeasureOwnAccounts(Of(1), offset), MeasureOwnAccounts(Of(6), offset));

            Assert.True(
                one.Reversal.Count <= one.Posting.Count && many.Reversal.Count <= many.Posting.Count
                && many.Reversal.Count - one.Reversal.Count <= many.Posting.Count - one.Posting.Count,
                $"{Of(6)}: posting {many.Posting.Count} names, reversal {many.Reversal.Count}; with one item {one.Posting.Count} and {one.Reversal.Count}. The reversal's: {PerCategory(many.Reversal)}");
        }
    }

    [Theory]
    [InlineData(Kind.Receipt)]
    [InlineData(Kind.Issue)]
    public void After_a_change_of_standard_a_reversal_needs_the_name_of_each_adjustment_account(Kind kind)
    {
        // The first of the two cases: the change goes to the adjustment account of each of the six items, which the posting did not name.
        var doc = new Doc(kind, new Ware(ItemTracking.None, CostingMethod.Standard), new Size(6, 1, 2));

        var (same, changed) = (MeasureOwnAccounts(doc, Adjustment).Reversal, MeasureOwnAccounts(doc, Adjustment, changed: true).Reversal);

        Assert.True(changed.Count == same.Count + 6, $"{same.Count} names, and {changed.Count} after the change. Before: {PerCategory(same)}. After: {PerCategory(changed)}");
        Assert.All(Enumerable.Range(1, 6), i => Assert.Single(changed.Except(same), n => n.EndsWith($":7{i:000}", StringComparison.Ordinal)));
    }

    [Fact]
    public void INV110_time_with_fixed_overhead_hours_reads_later_months_only_and_only_those_of_its_own_rules()
    {
        // [SCENARIO] INV110, time. Every month keeps a row for each rule with fixed hours: CNC's, on which the time is posted, and FIT's.
        var kernel = NewCompany(
            1_000_000,
            new SetOverheadRule(Id(), OhCnc, Oct(1), OverheadBasis.WorkCenterHour, 20.00m, OverheadAbsorption, WorkCenterCode: Cnc).AsFixed(100m, [Depreciation]),
            new SetOverheadRule(Id(), OhFit, Oct(1), OverheadBasis.WorkCenterHour, 5.00m, OverheadAbsorption, WorkCenterCode: Fit).AsFixed(100m, [Payroll]),
            Routing(K, V1Code, Oct(1), 1m, new RoutingOperation(10, Cnc, "Machining", RunHours: 6m), new RoutingOperation(20, Fit, "Fitting", RunHours: 1m)),
            CertifyRouting(K, V1Code));
        List<(string Kept, int Posting, int Reversal)> months = [];
        foreach (var date in new[] { Nov(3), Dec(3), Jan(3), Feb(3) })
        {
            var order = No(Run(kernel, CreateOrder(K, 1m, date)), "MO");
            Run(kernel, Release(order, date));
            var kept = No(Run(kernel, Time(order, date, Op(10, 1m))), "MP");
            Run(kernel, Time(order, date, Op(20, 1m)));
            var (posted, posting) = RunCounted(kernel, Time(order, date, Op(10, 1m)));
            months.Add((kept, posting.Count, RunCounted(kernel, ReversePosting(No(posted, "MP"), date)).Names.Count));
        }

        // On its own date it needs no more than the posting did, however many months came before.
        Assert.All(months, m => Assert.True(m.Reversal <= m.Posting, $"Posting {m.Posting} names, reversal {m.Reversal}."));
        Assert.Equal(months[0].Reversal, months[^1].Reversal);

        // The second case: back in November it reads the hours and the settlement of each of the three later months.
        Assert.Equal(months[0].Reversal + (2 * 3), RunCounted(kernel, ReversePosting(months[0].Kept, Nov(3))).Names.Count);
    }
}
