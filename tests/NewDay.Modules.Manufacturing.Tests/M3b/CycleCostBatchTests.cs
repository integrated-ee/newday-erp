using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.CycData;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.PageKit;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// The #788 amendment, C4 (decision 101): <c>cost.adjust</c> batches end at 500 lines, so MF264's 10 Dec batches touch
/// about 2,000 names each against 4,006 (MF340 (c)). MF340 (a) and (b) are COST34's two tests in the Inventory tests'
/// <c>BatchTests</c>, changed as the spec says.
/// </summary>
public sealed class CycleCostBatchTests
{
    [Fact]
    public void MF340c_with_the_workers_held_the_five_10_Dec_documents_are_costed_in_five_batches_of_one_document_each()
    {
        // [SCENARIO] MF340 (c): MF264's history with the costing worker held until all five issue documents exist.
        // SOLVENT/PLANT's 10 Dec documents are costed in five batches of one document each; each batch's footprint is at most
        // 2,100 (4,006 with 1,000-line batches). Batch boundaries change no value (COST33): every issue line is costed at the
        // pool's 2.00 and every value equals the history whose worker costed each document as it was posted.
        var h = PagedHarness(null, new CycGivens(CoatTolerance: 50m));
        Mf264History(h, new Mf264Shape(HoldCosting: true));
        var k = h.Kernel;
        var issues = LinesOf(k, Solvent, Plant).Where(l => l.Date == Dec(10)).ToList();
        var documents = issues.Select(l => l.Key.Version).Distinct().Order().ToArray();
        Assert.Equal(5, documents.Length);

        var batches = k.Log
            .Where(e => e.Stream == InventoryStreams.Cost(Company, Solvent, Plant) && e.Event is CostApplied a && a.ToVersion >= documents[0])
            .Select(e => (Applied: (CostApplied)e.Event, e.CommandId))
            .ToArray();

        Assert.Equal(documents.Select(v => (v, v)), batches.Select(b => (b.Applied.FromVersion, b.Applied.ToVersion)));
        Assert.All(batches, b => Assert.Equal(500, b.Applied.Lines.Count));
        foreach (var (applied, commandId) in batches)
        {
            var names = AuditNames(k, commandId).Count;
            Assert.True(names <= 2_100, $"The batch {applied.FromVersion}–{applied.ToVersion} touched {names} names.");
        }

        Assert.All(issues, l => Assert.Equal(2.00m, k.State<CostMovementRow>(InventoryStreams.CostMovement(Company, Solvent, Plant, l.Key.Version, l.Key.Line))!.Actual));
        var reference = PagedHarness(null, new CycGivens(CoatTolerance: 50m));
        Mf264History(reference);
        Assert.Equal(reference.Values(), h.Values());
        EveryEntryBalances(k);
    }
}
