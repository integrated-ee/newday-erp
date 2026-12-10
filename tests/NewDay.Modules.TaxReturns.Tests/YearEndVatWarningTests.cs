using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Ledger;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests;

/// <summary>
/// docs/specs/year-end-close.md YE24 (#71, increment B), decision 19 "VAT": unfiled VAT periods ending in the year's last
/// month stay a <b>warning</b> on the reactor's <c>period.closed</c>; warnings never refuse the year-end close. Givens: tax
/// returns K1 with TEST (monthly) and KMD, the November documents, the ledger module, January–November closed, 2990 the
/// result account; December is not filed.
/// </summary>
public sealed class YearEndVatWarningTests
{
    private static readonly DateOnly Y2026 = new(2026, 1, 1);

    [Fact]
    public void YE24_an_unfiled_december_return_is_a_warning_on_decembers_period_closed_and_the_year_closes()
    {
        // [SCENARIO] YE24
        var kernel = NewKernel(TaxReturnTestData.Modules(new TestReturnModule(), new LedgerModule()), NovemberDocuments());
        foreach (var month in Enumerable.Range(1, 11))
        {
            Run(kernel, new ClosePeriod(Id(), new DateOnly(2026, month, 1)));
        }

        Run(kernel, new SetLedgerSetup(Id(), YearEndResultAccount: "2990"));

        var simulated = Simulate(kernel, new CloseFiscalYear(Id(), Y2026));
        var executed = Run(kernel, new CloseFiscalYear(Id(), Y2026));

        Assert.Equal(Json(simulated.Events.Select(e => e.Event)), Json(executed.Events.Select(e => e.Event)));
        Assert.Single(executed.Events.Select(e => e.Event).OfType<YearClosed>());
        Assert.True(Assert.Single(executed.JournalEntries).Closing);
        var closed = Assert.Single(executed.Events.Select(e => e.Event).OfType<PeriodClosed>());
        Assert.Equal(Dec(1), closed.Start);
        var warning = Assert.Single(closed.Warnings ?? [], w => w.Code == TaxReturnErrors.PeriodNotFiled && w.Args!["returnCode"] == Test);
        Assert.Equal(("start", "2026-12-01", "vat.file-return"), (warning.Field, warning.Args!["periodStart"], warning.Suggestion?.Command));
    }
}
