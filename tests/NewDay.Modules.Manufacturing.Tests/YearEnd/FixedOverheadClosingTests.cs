using NewDay.Kernel;
using NewDay.Modules.Ledger;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>A closing command for this test (docs/specs/year-end-close.md section 8): posts the given lines marked closing.</summary>
[ContractName("test.mfg-close")]
public sealed record MfgTestClose(Guid CommandId, DateOnly PostingDate, IReadOnlyList<MfgCloseLine> Lines) : Command(CommandId);

public sealed record MfgCloseLine(string Account, decimal Amount);

[ContractName("test.mfg-closed")]
public sealed record MfgTestClosed(DateOnly PostingDate) : Event;

public sealed class MfgTestClosingModule : IModule
{
    private static readonly Currency Eur = new("EUR", 2);

    public string Name => "test";

    public void Register(IModuleBuilder builder) => builder
        .Event<MfgTestClosed>()
        .Projection<MfgTestClosed>("test.mfg-close", (_, e) => e as MfgTestClosed)
        .Handle<MfgTestClose>((c, _) => Decision.Emit(StreamId.For("test.mfg-close", c.CommandId), new MfgTestClosed(c.PostingDate))
            .AndPost(new JournalEntry(c.PostingDate, c.Lines.Select(l => new JournalLine(l.Account, new Money(l.Amount, Eur), Dimensions.None)), "YE-MFG", "Year-end close", closing: true)))
        .ClosingEntries<MfgTestClose>();
}

/// <summary>
/// docs/specs/year-end-close.md decision 19 with erratum YEE8 (review of PR #543): manufacturing's
/// <c>production.fixed-overhead-actual</c> is a profit-and-loss read, so it excludes closing entries, as the standard IS. A
/// year closed on 31 Dec by a closing command leaves December's actual fixed overhead (and so its settlement) unchanged.
/// </summary>
public sealed class FixedOverheadClosingTests
{
    private static SetOverheadRule FixedOhCnc() =>
        new SetOverheadRule(Id(), OhCnc, Oct(1), OverheadBasis.WorkCenterHour, 20.00m, OverheadAbsorption, WorkCenterCode: Cnc).AsFixed(100m, [Depreciation]);

    private static PostJournal Expense(DateOnly date, decimal amount) =>
        new(Id(), date, "Depreciation", [new JournalLineInput(Depreciation, amount), new JournalLineInput(RetainedEarnings, -amount)]);

    private static async Task<decimal> ActualAsync(ManufacturingHarness h, string period) =>
        (await All<FixedOverheadActualRow>(h.Kernel, ProductionReadNames.FixedOverheadActual, F(("ruleCode", OhCnc), ("period", period)))).Sum(r => r.Amount);

    [Fact]
    public async Task YEE8_a_closing_entry_on_31_December_leaves_December_s_actual_fixed_overhead_unchanged()
    {
        // [SCENARIO] YEE8: OH-CNC fixed with 4300 in its expense accounts; 4300 +2000.00 on 15 Dec, so December's actual
        // is 2000.00. The year is then closed on 31 Dec by a closing command (4300 −2000.00 / 2900 +2000.00, marked
        // closing). December's actual stays 2000.00 (a read counting the closing entry would give 0.00), November's 0.00.
        var h = new ManufacturingHarness(ClockedKernel(Givens(), [.. TestModules(), new MfgTestClosingModule()]), Company);
        foreach (var command in GStockM2())
        {
            h.Run(command);
        }

        h.Run(FixedOhCnc());
        h.Run(Expense(Dec(15), 2000.00m));
        Assert.Equal(2000.00m, await ActualAsync(h, "2026-12"));

        var depreciation = h.Kernel.Journal.Where(p => p.Entry.PostingDate.Year == 2026).SelectMany(p => p.Entry.Lines).Where(l => l.Ledger is null && l.Account == Depreciation).Sum(l => l.Amount.Amount);
        h.Run(new MfgTestClose(Id(), Dec(31), [new MfgCloseLine(Depreciation, -depreciation), new MfgCloseLine(RetainedEarnings, depreciation)]));
        Assert.Contains(h.Kernel.Journal, p => p.Entry.Closing && p.Entry.PostingDate == Dec(31));

        Assert.Equal(2000.00m, await ActualAsync(h, "2026-12"));
        Assert.Equal(0m, Balance(h.Kernel, Depreciation));
    }
}
