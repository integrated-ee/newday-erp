using NewDay.Kernel;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests;

/// <summary>
/// docs/specs/slice-4/personal-data.md "Added for #752", PD95 (decision 13, review round 2 MA3): a lot number scanned from
/// a GS1 barcode can hold the group separator U+001D, and one pasted from a spreadsheet a tab. The lot and stock keys join
/// it with <c>ListKeys.Join</c>, which replaces any C0 character other than the separator (and a mark not part of a closed
/// run) with a space and never throws, so the receipt commits and the lot is indexed under a clean key.
/// </summary>
public sealed class LotControlCharacterKeyTests
{
    [Fact]
    public void PD95_a_lot_number_holding_a_group_separator_or_a_tab_commits_and_is_indexed_under_a_clean_key()
    {
        // [SCENARIO] PD95 (round 2 MA3).
        var kernel = NewKernel();
        Run(kernel, Receipt(Nov(3), Shop, RLine(P, 5m, 4.30m, lot: "L\u001d01"), RLine(P, 2m, 4.30m, lot: "L\t02")));

        var lots = kernel.Streams().Where(s => s.Key.Category == InventoryStreams.LotCategory).ToArray();
        Assert.Equal(2, lots.Length);
        var placements = kernel.Streams()
            .SelectMany(s => kernel.Catalog.ListIndexEntries(s.Key, s.Value.State))
            .Where(p => p.Index.StartsWith("inventory.", StringComparison.Ordinal))
            .ToArray();
        Assert.Contains(placements, p => p.SortKey.Contains("L 01", StringComparison.Ordinal));
        Assert.Contains(placements, p => p.SortKey.Contains("L 02", StringComparison.Ordinal));
        Assert.DoesNotContain(placements, p => (p.Partition + p.SortKey).Any(c => c is '\u001d' or '\t'));
    }
}
