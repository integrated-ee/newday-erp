using NewDay.Localization.EE;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;
using static NewDay.Modules.TaxReturns.Tests.VatReturnsWeb.VatReturnsWebTestData;

namespace NewDay.Modules.TaxReturns.Tests.VatReturnsWeb;

/// <summary>
/// Spec docs/specs/vat-returns-web.md VR28a (open question 9, the KMD side; review m3): a late purchase whose lines no KMD
/// rule selects (exempt, zero-rated) raises no <c>vat.amendment-due</c>; a late standard-rated purchase still does (K28).
/// Both October and November are filed, so the lines keep their tax point (K28).
/// </summary>
public sealed class KmdLateUnselectedLineTests
{
    [Theory]
    [InlineData(EstonianTaxCategories.Exempt)]
    [InlineData(EstonianTaxCategories.Zero)]
    public void VR28a_a_late_purchase_that_no_KMD_rule_selects_raises_no_amendment(string category)
    {
        // [SCENARIO] VR28a.
        var kernel = EstonianKernel(File(Kmd, October), File(Kmd, November));

        var late = Run(kernel, Purchase(VendorV, "A-2001", Oct(25), Nov(10), Bought(1m, 300.00m, "4100", category)));

        Assert.Empty(late.Events.Select(e => e.Event).OfType<TaxReturnAmendmentDue>());
        Assert.Empty(Period(kernel, Kmd, October)!.LateDocuments);
        Assert.Empty(Period(kernel, Kmd, November)!.LateDocuments);
    }

    [Fact]
    public void VR28a_a_late_standard_rated_purchase_still_raises_the_amendment()
    {
        // [SCENARIO] VR28a (control) / K28.
        var kernel = EstonianKernel(File(Kmd, October), File(Kmd, November));

        var late = Run(kernel, Purchase(VendorV, "A-2002", Oct(25), Nov(10), Bought(1m, 300.00m)));

        var due = Assert.Single(late.Events.Select(e => e.Event).OfType<TaxReturnAmendmentDue>());
        Assert.Equal((Kmd, October), (due.ReturnCode, due.PeriodStart));
    }
}
