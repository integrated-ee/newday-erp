using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Modules.TaxReturns.Tests.Settlement;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;
using static NewDay.Modules.TaxReturns.Tests.VatReturnsWeb.VatReturnsWebTestData;

namespace NewDay.Modules.TaxReturns.Tests.VatReturnsWeb;

/// <summary>
/// Spec docs/specs/vat-returns-web.md §4 (VR30–VR36): the preview ties KMD box 4 to the output VAT accounts and box 5 to
/// the input VAT account, from the documents' booked tax and from the ledger, and warns (never refuses) when they differ.
/// </summary>
public sealed class ReconciliationTests
{
    private static TaxReconciliationCheck Check(TaxPeriodDetail detail, string code) =>
        detail.Preview.Reconciliation.SingleOrDefault(c => c.Code == code) ?? throw new Xunit.Sdk.XunitException($"No check {code}.");

    private static (decimal Declared, decimal Booked, decimal Ledger, bool Reconciles) Figures(TaxReconciliationCheck c) => (c.Declared, c.Booked, c.Ledger, c.Reconciles);

    [Fact]
    public async Task VR30_KMD_November_reconciles_box_4_with_2410_and_2411_and_box_5_with_1310()
    {
        // [SCENARIO] VR30.
        var detail = await DetailAsync(KmdNovember(), Kmd, November);

        Assert.Equal(["output-vat", "input-vat"], detail.Preview.Reconciliation.Select(c => c.Code));
        var output = Check(detail, "output-vat");
        Assert.Equal(Json(new[] { new TaxReturnTerm("4", 1m) }), Json(output.Boxes));
        Assert.Equal([EstonianAccounts.VatPayable, EstonianAccounts.ReverseChargeVatPayable], output.Accounts);
        Assert.Equal((897.00m, 897.00m, 897.00m, true), Figures(output));
        Assert.Equal(("Output VAT (box 4)", "Käibemaks (lahter 4)"), (output.Labels["en"], output.Labels["et"]));

        var input = Check(detail, "input-vat");
        Assert.Equal(Json(new[] { new TaxReturnTerm("5", 1m) }), Json(input.Boxes));
        Assert.Equal([EstonianAccounts.VatDeductible], input.Accounts);
        Assert.Equal((609.60m, 609.60m, 609.60m, true), Figures(input));
        Assert.Equal(("Input VAT (box 5)", "Sisendkäibemaks (lahter 5)"), (input.Labels["en"], input.Labels["et"]));

        Assert.Empty(detail.Preview.Warnings);
    }

    [Fact]
    public async Task VR31_box_4_rounded_once_over_the_period_differs_from_the_booked_tax_within_the_allowance()
    {
        // [SCENARIO] VR31 / vat-settlement V4: three sales of 0.10 (tax 0.02 each); box 4 is 24 % of 0.30.
        var kernel = EstonianKernel(Sale(CustomerD, Nov(5), Services(1m, 0.10m)), Sale(CustomerD, Nov(6), Services(1m, 0.10m)), Sale(CustomerD, Nov(7), Services(1m, 0.10m)));

        var detail = await DetailAsync(kernel, Kmd, November);

        var output = Check(detail, "output-vat");
        Assert.Equal((0.07m, 0.06m, 0.06m, true), Figures(output));
        Assert.Equal(0.03m, output.Allowance);
        Assert.Empty(detail.Preview.Warnings);
    }

    [Fact]
    public async Task VR32_an_entry_on_a_VAT_account_that_no_document_carries_is_a_ledger_warning_and_never_blocks_filing()
    {
        // [SCENARIO] VR32: the stray tax posting, 2410 −50.00 on 20 Nov.
        var kernel = KmdNovember(StrayEntry(Nov(20)));

        var detail = await DetailAsync(kernel, Kmd, November);

        Assert.Equal((897.00m, 897.00m, 947.00m, false), Figures(Check(detail, "output-vat")));
        Assert.True(Check(detail, "input-vat").Reconciles);
        var warning = Assert.Single(detail.Preview.Warnings);
        Assert.Equal(("vat.reconciliation-ledger-differs", "booked-equals-ledger", "reconciliation[0]"), (warning.Code, warning.Rule, warning.Field));
        Assert.Equal(
            Json(new Dictionary<string, string> { ["booked"] = "897.00", ["check"] = "output-vat", ["difference"] = "50.00", ["ledger"] = "947.00" }),
            Json(warning.Args));
        Assert.Equal(897.00m, Box(detail.Preview.Return, "4"));
        Assert.Empty(detail.Preview.Errors);

        Assert.True(Try(kernel, File(Kmd, November, expectedHash: detail.Preview.File!.Hash)).Succeeded, "A reconciliation warning never refuses the filing.");
    }

    [Fact]
    public async Task VR33_the_settlement_entry_of_a_filed_period_is_left_out_of_the_ledger_side()
    {
        // [SCENARIO] VR33 / vat-settlement V1: the settlement clears 2410, 2411 and 1310 with tax date 30 Nov.
        var detail = await DetailAsync(KmdNovember(File(Kmd, November)), Kmd, November);

        Assert.Equal((897.00m, 897.00m, 897.00m, true), Figures(Check(detail, "output-vat")));
        Assert.Equal((609.60m, 609.60m, 609.60m, true), Figures(Check(detail, "input-vat")));
        Assert.Empty(detail.Preview.Warnings);
    }

    [Fact]
    public async Task VR34_a_stray_posting_counts_in_the_period_of_its_date_only()
    {
        // [SCENARIO] VR34: the stray posting on 5 Dec.
        var kernel = KmdNovember(StrayEntry(Dec(5)));

        var november = await DetailAsync(kernel, Kmd, November);
        var december = await DetailAsync(kernel, Kmd, December);

        Assert.True(Check(november, "output-vat").Reconciles);
        Assert.Empty(november.Preview.Warnings);
        var output = Check(december, "output-vat");
        Assert.Equal((0.00m, 0.00m, 50.00m, false), Figures(output));
        Assert.Equal("vat.reconciliation-ledger-differs", Assert.Single(december.Preview.Warnings).Code);
    }

    [Fact]
    public async Task VR35_a_rule_whose_boxes_declare_more_than_its_accounts_booked_is_a_box_warning()
    {
        // [SCENARIO] VR35: TSET's OUT (sales tax + self-assessed tax) tied to 2410 only misses the 312.00 booked on 2411.
        var labels = new Dictionary<string, string>(StringComparer.Ordinal) { ["en"] = "Output", ["et"] = "Väljund" };
        var setup = SettlementTestModule.TsetSetup() with
        {
            Reconciliation =
            [
                new TaxReconciliationRule("out-2410", labels, [new TaxReturnTerm("OUT", 1m)], [EstonianAccounts.VatPayable], -1m),
                new TaxReconciliationRule("in", labels, [new TaxReturnTerm("IN", 1m)], [EstonianAccounts.VatDeductible], 1m),
            ],
        };
        var kernel = NewKernel(CoreModules().Append(new SettlementTestModule(true, (SettlementTestModule.Code, setup))).ToArray(), NovemberDocuments());

        var detail = await DetailAsync(kernel, SettlementTestModule.Code, November);

        Assert.Equal((897.00m, 585.00m, 585.00m, false), Figures(Check(detail, "out-2410")));
        Assert.Equal((609.60m, 609.60m, 609.60m, true), Figures(Check(detail, "in")));
        var warning = Assert.Single(detail.Preview.Warnings);
        Assert.Equal(("vat.reconciliation-box-differs", "declared-equals-booked", "reconciliation[0]"), (warning.Code, warning.Rule, warning.Field));
        Assert.Equal(
            Json(new Dictionary<string, string> { ["booked"] = "585.00", ["check"] = "out-2410", ["declared"] = "897.00", ["difference"] = "312.00" }),
            Json(warning.Args));

        var test = await DetailAsync(kernel, Test, November);
        Assert.Empty(test.Preview.Reconciliation);
        Assert.Empty(test.Preview.Warnings);
    }

    [Fact]
    public async Task VR36_a_late_purchase_invoice_reported_in_the_period_it_arrived_reconciles_there()
    {
        // [SCENARIO] VR36 / K27: KMD October filed; V's A-1007 dated 25 Oct posted 10 Nov moves to November.
        var kernel = EstonianKernel(File(Kmd, October), Purchase(VendorV, "A-1007", Oct(25), Nov(10), Bought(1m, 1200.00m)));

        var november = await DetailAsync(kernel, Kmd, November);
        var october = await DetailAsync(kernel, Kmd, October);

        Assert.Equal((288.00m, 288.00m, 288.00m, true), Figures(Check(november, "input-vat")));
        Assert.All(october.Preview.Reconciliation, c => Assert.True(c.Reconciles, $"October {c.Code}: declared {c.Declared}, booked {c.Booked}, ledger {c.Ledger}."));
        Assert.Empty(november.Preview.Warnings);
        Assert.Empty(october.Preview.Warnings);
    }

    [Fact]
    public async Task VR37_a_ledger_that_cannot_be_read_leaves_the_page_and_filing_working_with_a_warning()
    {
        // [SCENARIO] VR37 (review M1): the ledger read fails as a read over its cap does; reconciliation is soft.
        var kernel = KmdNovember();

        var detail = await ReaderWithoutLedger(kernel).PeriodAsync(Kmd, November, Ct);

        Assert.Equal((TaxPeriodStatus.Open, TaxReturnNextStep.File), (detail.Status, detail.Preview.Next));
        Assert.Equal(3700.00m, Box(detail.Preview.Return, "1"));
        Assert.Equal(897.00m, Box(detail.Preview.Return, "4"));
        Assert.Equal(GoldenKmdNovember(), detail.Preview.File!.Content);
        Assert.Empty(detail.Preview.Errors);
        var warning = Assert.Single(detail.Preview.Warnings);
        Assert.Equal(("vat.reconciliation-unavailable", "reconciliation", "ledger-readable"), (warning.Code, warning.Field, warning.Rule));
        Assert.DoesNotContain(detail.Preview.Warnings, w => w.Code is "vat.reconciliation-ledger-differs" or "vat.reconciliation-box-differs");

        Assert.True(Try(kernel, File(Kmd, November, expectedHash: detail.Preview.File.Hash)).Succeeded, "Filing works when the ledger cannot be read.");
    }
}
