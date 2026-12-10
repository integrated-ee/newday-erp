using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Localization.EE.Tests;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.TaxReturns.Tests.History.HistoryTestData;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.Estonia.History;

/// <summary>
/// docs/specs/vat-returns-history.md, "EE pack v20 (#498, #499)", decisions E5–E7 and scenarios PP3 and PP9 (#499): the
/// press 5 % rate applies from 1 Aug 2022; a PRESS line whose tax point is in January–July 2022 is 9 %. Lines posted
/// before a company's update keep the rate they were posted with. The pack content and the update's steps are in
/// <c>NewDay.Localization.EE.Tests</c> (EstonianPressRateTests).
/// </summary>
public sealed class PressRatePostingTests
{
    private static SalesLine Magazines() => Services(1m, 100.00m, EstonianTaxCategories.Press, "Magazines");

    private static PostedTaxLine TaxLine(ExecutionResult posting) => Assert.Single(OneEvent<SalesInvoicePosted>(posting).TaxLines);

    [Fact]
    public void PP3_on_pack_20_a_press_sale_of_March_2022_is_9_percent_and_one_of_August_2022_is_5_percent()
    {
        // [SCENARIO] PP3.
        var kernel = NewCompanyKernel(TaxReturnTestData.Modules(), D(2022, 1, 1));

        var march = TaxLine(Run(kernel, Sale(CustomerC, D(2022, 3, 15), Magazines())));
        var july = TaxLine(Run(kernel, Sale(CustomerC, D(2022, 7, 31), Magazines())));
        var august = TaxLine(Run(kernel, Sale(CustomerC, D(2022, 8, 1), Magazines())));

        Assert.Equal((9m, 100.00m, 9.00m), (march.Rate, march.BaseAccounting, march.AmountAccounting));
        Assert.Equal((9m, 100.00m, 9.00m), (july.Rate, july.BaseAccounting, july.AmountAccounting));
        Assert.Equal((5m, 100.00m, 5.00m), (august.Rate, august.BaseAccounting, august.AmountAccounting));
    }

    [Fact]
    public void PP9_a_press_sale_posted_on_19_keeps_5_percent_and_after_the_update_a_new_one_is_9_percent()
    {
        // [SCENARIO] PP9.
        var history = new EstonianPackHistoryModule(19);
        var kernel = NewCompanyKernel(TaxReturnTestData.Modules(history), D(2022, 1, 1));
        Assert.Equal(19, kernel.State<AppliedSetupPackState>(FinanceStreams.SetupPack(Company, EstonianLocalizationModule.PackCode))!.Version);
        var before = TaxLine(Run(kernel, Sale(CustomerC, D(2022, 3, 15), Magazines())));
        Assert.Equal((5m, 5.00m), (before.Rate, before.AmountAccounting));
        history.Version = null;
        var log = kernel.Log.Count;

        var update = Run(kernel, ApplyPack());

        // The update posts nothing and writes only PRESS and the pack's own stream: the posted invoice is untouched.
        Assert.Empty(update.JournalEntries);
        Assert.Equal(
            [FinanceStreams.SetupPack(Company, EstonianLocalizationModule.PackCode).ToString(), FinanceStreams.TaxCategory(Company, EstonianTaxCategories.Press).ToString()],
            kernel.Log.Skip(log).Select(r => r.Stream.ToString()).Distinct().Order(StringComparer.Ordinal));
        Assert.Equal(EstonianSetup.Version, kernel.State<AppliedSetupPackState>(FinanceStreams.SetupPack(Company, EstonianLocalizationModule.PackCode))!.Version);

        var after = TaxLine(Run(kernel, Sale(CustomerC, D(2022, 3, 16), Magazines())));
        Assert.Equal((9m, 100.00m, 9.00m), (after.Rate, after.BaseAccounting, after.AmountAccounting));
        var august = TaxLine(Run(kernel, Sale(CustomerC, D(2022, 8, 2), Magazines())));
        Assert.Equal(5m, august.Rate);
    }
}
