using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests;

/// <summary>
/// Spec docs/specs/slice-4/period-close.md §4 (PC40–PC44): tax periods ending in the accounting period that are not filed
/// (<c>vat.period-not-filed</c>) or that list late documents (<c>vat.amendment-pending</c>) are close <b>warnings</b>: the
/// close commits and records them. Givens: tax returns K1, with the returns TEST and KMD (the EE pack).
/// </summary>
public sealed class PeriodCloseVatTests
{
    private const string Kmd = "KMD";

    /// <summary>The EU sales list: November's test data has N's EU sales, so VD November is required (vat-returns-web VR29a).</summary>
    private const string Vd = "VD";

    /// <summary>The not-filed warnings of KMD and VD November, in this order (sorted by code, then subject).</summary>
    private static void AssertKmdAndVdNovemberNotFiled(IReadOnlyList<TypedError> warnings)
    {
        Assert.Equal(2, warnings.Count);
        AssertNotFiled(warnings[0], Kmd, "2026-11-01");
        AssertNotFiled(warnings[1], Vd, "2026-11-01");
    }

    /// <summary>Simulates (the preview) and executes the close; both must agree; returns the warnings of the committed close.</summary>
    private static IReadOnlyList<TypedError>? Close(InMemoryKernel kernel, DateOnly start)
    {
        var close = new ClosePeriod(Id(), start);
        var preview = Simulate(kernel, close);
        var executed = Run(kernel, close);
        Assert.Equal(Json(preview.Events.Select(e => e.Event)), Json(executed.Events.Select(e => e.Event)));
        var closed = Assert.Single(executed.Events.Select(e => e.Event).OfType<PeriodClosed>());
        Assert.Equal(start, closed.Start);
        return closed.Warnings;
    }

    private static void AssertNotFiled(TypedError warning, string returnCode, string periodStart)
    {
        Assert.Equal((TaxReturnErrors.PeriodNotFiled, "start", "vat.file-return"), (warning.Code, warning.Field, warning.Suggestion?.Command));
        Assert.Equal(Json(new Dictionary<string, string> { ["periodStart"] = periodStart, ["returnCode"] = returnCode }), Json(warning.Args));
    }

    [Fact]
    public void PC40_unfiled_returns_of_the_month_are_warnings_and_the_close_commits()
    {
        // [SCENARIO] PC40: KMD before TEST before VD (sorted by subject; VD since vat-returns-web VR29a).
        var kernel = NovemberKernel();

        var warnings = Close(kernel, November)!;

        Assert.Equal(3, warnings.Count);
        AssertNotFiled(warnings[0], Kmd, "2026-11-01");
        AssertNotFiled(warnings[1], Test, "2026-11-01");
        AssertNotFiled(warnings[2], Vd, "2026-11-01");
    }

    [Fact]
    public void PC41_a_filed_return_gives_no_warning()
    {
        // [SCENARIO] PC41: TEST November filed by hand; only KMD (and VD, VR29a) is left.
        var kernel = NovemberKernel(File(Test, November));

        AssertKmdAndVdNovemberNotFiled(Close(kernel, November)!);
    }

    [Fact]
    public void PC41_a_pending_electronic_filing_counts_as_filed()
    {
        // [SCENARIO] PC41 / K35
        var kernel = NovemberKernel(File(Test, November, TestReturnModule.FakeChannel));

        AssertKmdAndVdNovemberNotFiled(Close(kernel, November)!);
    }

    [Fact]
    public void PC42_a_filed_period_with_late_documents_warns_that_an_amendment_is_pending()
    {
        // [SCENARIO] PC42 / K20: SI-9 posted 10 Dec, dated 28 Nov, after TEST November was filed.
        var kernel = NovemberKernel(File(Test, November), SaleDated(CustomerC, Dec(10), Nov(28), Services(1m, 500.00m)));

        var warnings = Close(kernel, November)!;

        Assert.Equal(3, warnings.Count);
        var pending = warnings[0];
        Assert.Equal((TaxReturnErrors.AmendmentPending, "start", "vat.amend-return"), (pending.Code, pending.Field, pending.Suggestion?.Command));
        Assert.Equal(Json(new Dictionary<string, string> { ["count"] = "1", ["periodStart"] = "2026-11-01", ["returnCode"] = Test }), Json(pending.Args));
        AssertNotFiled(warnings[1], Kmd, "2026-11-01");
        AssertNotFiled(warnings[2], Vd, "2026-11-01");
    }

    [Fact]
    public void PC42_an_amended_period_without_late_documents_gives_no_amendment_warning()
    {
        // [SCENARIO] PC42: after vat.amend-return the late documents are covered; only KMD (and VD, VR29a) is left unfiled.
        var kernel = NovemberKernel(File(Test, November), SaleDated(CustomerC, Dec(10), Nov(28), Services(1m, 500.00m)), Amend(Test, November));

        AssertKmdAndVdNovemberNotFiled(Close(kernel, November)!);
    }

    [Fact]
    public void PC43_only_tax_periods_ending_in_the_accounting_period_are_checked()
    {
        // [SCENARIO] PC43: closing October warns about October's returns, never November's (no VD: October has nothing to list).
        var kernel = NovemberKernel();

        var warnings = Close(kernel, October)!;

        Assert.Equal(2, warnings.Count);
        AssertNotFiled(warnings[0], Kmd, "2026-10-01");
        AssertNotFiled(warnings[1], Test, "2026-10-01");
    }

    [Fact]
    public void PC43_every_return_filed_leaves_no_warning()
    {
        // [SCENARIO] PC43: both returns of October filed (October has no documents: nil returns, K16).
        var kernel = CoreKernel(File(Test, October), File(Kmd, October));

        Assert.Null(Close(kernel, October));
    }

    [Fact]
    public void PC44_an_unfiled_VAT_period_never_refuses_the_close()
    {
        // [SCENARIO] PC44 / K31: October closes in the books while TEST October is open; a posting is then refused by
        // the kernel whatever the tax period.
        var kernel = CoreKernel();

        Assert.NotNull(Close(kernel, October));
        Assert.Equal(PeriodErrorCodes.Closed, Assert.Single(Try(kernel, Sale(CustomerC, Oct(20), Services(1m, 100.00m))).Errors).Code);
    }
}
