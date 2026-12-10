using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using NewDay.Modules.TaxReturns.Tests.Estonia;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;
using static NewDay.Modules.TaxReturns.Tests.VatReturnsWeb.VatReturnsWebTestData;

namespace NewDay.Modules.TaxReturns.Tests.VatReturnsWeb;

/// <summary>
/// Spec docs/specs/vat-returns-web.md §3 (VR20–VR29a): the Estonian EU sales list VD as a return definition with a
/// per-party annex (one row per buyer VAT number), its provisional XML, the local fake channel, amendments, late
/// documents that VD does not select, and close warnings only where a VD is required.
/// </summary>
public sealed class VdReturnTests
{
    private const string Vd = VdReturn.Code;

    private static string Golden(string name) =>
        System.IO.File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Golden", "vd", name), new System.Text.UTF8Encoding(false));

    private static TaxReturnPartyAmount A(string column, decimal amount, params TaxReturnSource[] sources) => new(column, amount, sources);

    private static TaxReturnSource Si(string no, decimal amount) => new(TaxDocumentKinds.SalesInvoice, no, amount);

    private static TaxReturnSource Sc(string no, decimal amount) => new(TaxDocumentKinds.SalesCreditMemo, no, amount);

    private static TaxReturnAnnex Buyers(TaxReturn taxReturn) => Annex(taxReturn, VdReturn.BuyersAnnex);

    [Fact]
    public void VR20_VD_is_a_monthly_per_buyer_list_due_on_the_20th_without_nil_returns()
    {
        // [SCENARIO] VR20.
        var vd = VdReturn.Definition;

        Assert.Equal((Vd, 1, new DateOnly(2024, 1, 1), VdXmlFormat.FormatCode, false), (vd.Code, vd.PeriodMonths, vd.ValidFrom, vd.Format, vd.NilReturnRequired));
        Assert.Equal(("EU sales list (VD)", "Ühendusesisese käibe aruanne (VD)"), (vd.Labels["en"], vd.Labels["et"]));
        Assert.Equal(new TaxReturnDueRule(1, 20), vd.Due);
        Assert.Equal([VdReturn.Goods, VdReturn.Triangular, VdReturn.Services], vd.Boxes.Select(b => b.Code));
        Assert.Equal(
            [
                ("Intra-Community supply of goods", "Kauba ühendusesisene käive"),
                ("Triangular transactions", "Kolmnurktehingud"),
                ("Services supplied to taxable persons of other member states", "Teise liikmesriigi maksukohustuslasele osutatud teenused"),
            ],
            vd.Boxes.Select(b => (b.Labels["en"], b.Labels["et"])));
        Assert.All(vd.Boxes, b => Assert.Null(b.Formula));

        var buyers = Assert.Single(vd.Annexes);
        Assert.Equal((VdReturn.BuyersAnnex, TaxDirection.Sales, TaxReturnAnnexGrouping.PerParty, 0m, (string?)null), (buyers.Code, buyers.Direction, buyers.Grouping, buyers.Threshold, buyers.RegistrationPattern));
        Assert.Equal(("Buyers", "Ostjad"), (buyers.Labels["en"], buyers.Labels["et"]));
        Assert.Equal([VdReturn.Goods, VdReturn.Triangular, VdReturn.Services], buyers.Columns!.Select(c => c.Code));
        Assert.Equal(vd.Boxes.Select(b => (b.Labels["en"], b.Labels["et"])), buyers.Columns!.Select(c => (c.Labels["en"], c.Labels["et"])));
        Assert.Empty(buyers.Columns!.Single(c => c.Code == VdReturn.Triangular).Rules);

        // KMD gets its due date too, and keeps nil returns.
        Assert.Equal((new TaxReturnDueRule(1, 20), true), (KmdReturn.Definition.Due, KmdReturn.Definition.NilReturnRequired));
    }

    [Fact]
    public void VR20_the_pack_offers_KMD_and_VD_to_a_company_in_Estonia_only()
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build([.. TaxReturnTestData.Modules(), new DefinitionsProbeModule()]));

        var estonia = Assert.IsType<DefinitionsAnswered>(Assert.Single(Run(kernel, new ProbeDefinitions(Id(), "EE")).Events).Event);
        var latvia = Assert.IsType<DefinitionsAnswered>(Assert.Single(Run(kernel, new ProbeDefinitions(Id(), "LV")).Events).Event);

        // vat-returns-history (#495) section 8: VD from 2024-01-01 and the EE slot as VH10.
        Assert.Equal([KmdReturn.Code, KmdReturn.Code, KmdReturn.Code, Vd], estonia.Codes);
        Assert.Empty(latvia.Codes);
    }

    [Fact]
    public async Task VR21_VD_November_lists_N_with_goods_and_services_and_nothing_else()
    {
        // [SCENARIO] VR21: SI-4 to N (EU-SERVICES 300.00, EU-GOODS 1000.00); domestic, export and outside-scope sales are not listed.
        var detail = await DetailAsync(KmdNovember(), Vd, November);
        var vd = detail.Preview.Return;

        Assert.Equal([(VdReturn.Goods, 1000.00m), (VdReturn.Triangular, 0.00m), (VdReturn.Services, 300.00m)], vd.Boxes.Select(b => (b.Code, b.Amount)));
        Assert.Empty(Buyers(vd).Rows);
        Assert.Equal(
            Json(new[] { new TaxReturnPartyRow("SE556677889901", "Nordic Design AB", [A(VdReturn.Goods, 1000.00m, Si("SI-4", 1000.00m)), A(VdReturn.Triangular, 0.00m), A(VdReturn.Services, 300.00m, Si("SI-4", 300.00m))]) }),
            Json(Buyers(vd).PartyRows));
        Assert.Equal((true, TaxReturnNextStep.File), (detail.Required, detail.Preview.Next));
        Assert.Empty(detail.Preview.Reconciliation);
        Assert.Empty(detail.Preview.Warnings);
        Assert.Equal(
            [(VdReturn.BuyersAnnex, TaxReturnAnnexGrouping.PerParty)],
            detail.Layout.Annexes.Select(a => (a.Code, a.Grouping)));
        Assert.Equal([VdReturn.Goods, VdReturn.Triangular, VdReturn.Services], detail.Layout.Annexes[0].Columns.Select(c => c.Code));
    }

    [Fact]
    public async Task VR22_one_row_per_normalized_VAT_number_across_customer_records_named_after_the_latest_document()
    {
        // [SCENARIO] VR22: December EU sales; N and N2 are one taxable person (se 556677889901 = SE556677889901).
        var kernel = EstonianKernel(EuCustomers());
        var siA = Posted(Run(kernel, Sale(CustomerM, Dec(3), Goods(2m, 400.00m), Services(1m, 250.00m)))).No;
        var siB = Posted(Run(kernel, Sale(CustomerN, Dec(10), Services(1m, 150.00m)))).No;
        var scB = Posted(Run(kernel, SalesCredit(siB, Dec(15)))).No;
        var siC = Posted(Run(kernel, Sale(CustomerN2, Dec(20), Services(1m, 200.00m)))).No;

        var vd = (await DetailAsync(kernel, Vd, December)).Preview.Return;

        Assert.Equal(
            Json(new[]
            {
                new TaxReturnPartyRow("DE123456789", "Müller GmbH", [A(VdReturn.Goods, 800.00m, Si(siA, 800.00m)), A(VdReturn.Triangular, 0.00m), A(VdReturn.Services, 250.00m, Si(siA, 250.00m))]),
                new TaxReturnPartyRow("SE556677889901", "Nordic Design AB (Malmö)", [A(VdReturn.Goods, 0.00m), A(VdReturn.Triangular, 0.00m), A(VdReturn.Services, 200.00m, Sc(scB, -150.00m), Si(siB, 150.00m), Si(siC, 200.00m))]),
            }),
            Json(Buyers(vd).PartyRows));
        Assert.Equal([(VdReturn.Goods, 800.00m), (VdReturn.Triangular, 0.00m), (VdReturn.Services, 450.00m)], vd.Boxes.Select(b => (b.Code, b.Amount)));
    }

    [Fact]
    public async Task VR23_a_buyer_whose_amounts_net_to_zero_is_not_listed_and_the_period_needs_no_VD()
    {
        // [SCENARIO] VR23.
        var kernel = EstonianKernel();
        var siB = Posted(Run(kernel, Sale(CustomerN, Dec(10), Services(1m, 150.00m)))).No;
        Run(kernel, SalesCredit(siB, Dec(15)));

        var detail = await DetailAsync(kernel, Vd, December);

        Assert.Empty(Buyers(detail.Preview.Return).PartyRows!);
        Assert.All(detail.Preview.Return.Boxes, b => Assert.Equal(0.00m, b.Amount));
        Assert.Equal((false, TaxReturnNextStep.None), (detail.Required, detail.Preview.Next));
        Assert.DoesNotContain(await PeriodsAsync(kernel), r => r.ReturnCode == Vd);
    }

    [Fact]
    public async Task VR24_a_buyer_without_a_VAT_number_is_shown_but_the_list_cannot_be_filed()
    {
        // [SCENARIO] VR24: X has no VAT number; the line names EU-SERVICES.
        var kernel = EstonianKernel();
        var invoice = Posted(Run(kernel, Sale(CustomerX, Dec(5), Services(1m, 300.00m, EstonianTaxCategories.EuServices))));

        var preview = (await DetailAsync(kernel, Vd, December)).Preview;

        var row = Assert.Single(Buyers(preview.Return).PartyRows!);
        Assert.Equal(((string?)null, 300.00m), (row.VatNumber, row.Amounts.Single(a => a.Column == VdReturn.Services).Amount));
        Assert.Null(preview.File);
        var error = Assert.Single(preview.Errors);
        Assert.Equal(("localization.ee.vd-buyer-vat-number-required", "annexes", "buyer-vat-number"), (error.Code, error.Field, error.Rule));
        Assert.Equal(invoice.No, error.Args!["documentNo"]);

        var log = kernel.Log.Count;
        var refused = Try(kernel, File(Vd, December));
        Assert.False(refused.Succeeded);
        Assert.Contains(refused.Errors, e => e.Code == error.Code);
        Assert.Equal(log, kernel.Log.Count);
    }

    public static TheoryData<string, string> InvalidBuyerVatNumbers => new()
    {
        { "no-prefix", "123456789" },
        { "estonian", "EE100000001" },
    };

    [Theory]
    [MemberData(nameof(InvalidBuyerVatNumbers))]
    public async Task VR24a_a_buyer_VAT_number_without_a_member_state_prefix_or_with_EE_cannot_be_filed(string kind, string vatNumber)
    {
        // [SCENARIO] VR24a (review m7): an EU customer whose VAT number has no two-letter prefix; C (EE100000001,
        // domestic) on a line naming EU-SERVICES.
        var kernel = EstonianKernel();
        var customer = kind == "estonian" ? CustomerC : Guid.Parse("00000000-0000-4000-8000-0000000c1003");
        if (kind != "estonian")
        {
            Run(kernel, new CreateCustomer(Id(), customer, "Prefixless GmbH", EstonianPostingGroups.EuropeanUnion, 30, null, vatNumber, "Weg 1, Wien", PartyVatTreatment.Eu));
        }

        var invoice = Posted(Run(kernel, Sale(customer, Dec(5), Services(1m, 100.00m, EstonianTaxCategories.EuServices))));

        var preview = (await DetailAsync(kernel, Vd, December)).Preview;

        Assert.Null(preview.File);
        var error = Assert.Single(preview.Errors);
        Assert.Equal(("localization.ee.vd-buyer-vat-number-invalid", "annexes", "buyer-vat-number"), (error.Code, error.Field, error.Rule));
        Assert.Equal((invoice.No, vatNumber), (error.Args!["documentNo"], error.Args["vatNumber"]));
        var refused = Try(kernel, File(Vd, December));
        Assert.False(refused.Succeeded);
        Assert.Contains(refused.Errors, e => e.Code == error.Code);
    }

    [Fact]
    public void VR25_VD_November_is_filed_as_the_provisional_XML_and_posts_no_settlement()
    {
        // [SCENARIO] VR25.
        var kernel = KmdNovember();
        var simulatedTwice = (Filed(Simulate(kernel, File(Vd, November))).File.Content, Filed(Simulate(kernel, File(Vd, November))).File.Content);

        var result = Run(kernel, File(Vd, November, TaxFilingChannels.Manual));

        var filed = Filed(result);
        Assert.Equal(("VD-12345678-2026-11.xml", "application/xml"), (filed.File.FileName, filed.File.MediaType));
        Assert.Equal(Golden("vd-2026-11.xml"), filed.File.Content);
        Assert.Equal(Sha256(filed.File.Content), filed.File.Hash);
        Assert.Equal(simulatedTwice.Item1, simulatedTwice.Item2);
        Assert.Equal(filed.File.Content, simulatedTwice.Item1);
        Assert.Empty(result.Events.Select(e => e.Event).OfType<TaxReturnSettled>());
        Assert.Empty(result.JournalEntries);
    }

    [Fact]
    public async Task VR26_VD_files_through_the_emta_channel_and_its_local_fake()
    {
        // [SCENARIO] VR26.
        var kernel = KmdNovember();
        Assert.Contains(KmdReturn.ChannelCode, (await DetailAsync(kernel, Vd, November)).Preview.Channels.Select(c => c.Code));
        var filed = Filed(Run(kernel, File(Vd, November, KmdReturn.ChannelCode)));
        Assert.Equal(TaxFilingStatus.Pending, filed.Status);

        Assert.Equal(TaxFilingOutcome.Accepted, await WorkAsync(kernel, new LocalEmtaFilingChannel()));
        var filing = Period(kernel, Vd, November)!.Filings.Single();
        Assert.Equal((TaxFilingStatus.Accepted, "LOCAL-" + filed.File.Hash["sha256:".Length..][..12]), (filing.Status, filing.Reference));

        async Task<TaxFilingReceipt> SubmitAsync(string content) => await new LocalEmtaFilingChannel().SubmitAsync(
            new TaxFilingSubmission(TestContexts.Default.Tenant, Company, Vd, November, 1, TaxFilingKind.Original, filed.Filer, filed.File with { Content = content, Hash = Sha256(content) }),
            Ct);

        Assert.Contains("tax-payer-code", (await SubmitAsync(filed.File.Content.Replace("<taxPayerRegCode>12345678<", "<taxPayerRegCode>87654321<", StringComparison.Ordinal))).Problems);
        Assert.Contains("period", (await SubmitAsync(filed.File.Content.Replace("<month>11<", "<month>10<", StringComparison.Ordinal))).Problems);
        Assert.Contains("not-a-declaration", (await SubmitAsync("not xml at all")).Problems);
    }

    [Fact]
    public void VR27_a_late_EU_sale_raises_the_VD_amendment_which_files_the_changed_buyer_row()
    {
        // [SCENARIO] VR27.
        var kernel = KmdNovember(File(Vd, November));

        var late = Run(kernel, SaleDated(CustomerN, Dec(10), Nov(28), Services(1m, 100.00m)));
        var due = Assert.Single(late.Events.Select(e => e.Event).OfType<TaxReturnAmendmentDue>());
        Assert.Equal((Vd, November), (due.ReturnCode, due.PeriodStart));
        var no = Posted(late).No;

        var amended = OneEvent<TaxReturnAmended>(Run(kernel, Amend(Vd, November)));

        Assert.Equal(Json(new[] { new TaxReturnBoxChange(VdReturn.Services, 300.00m, 400.00m, 100.00m) }), Json(amended.Difference.Boxes));
        var change = Assert.Single(amended.Difference.Annexes);
        Assert.Equal(VdReturn.BuyersAnnex, change.Code);
        Assert.Empty(change.Added);
        Assert.Empty(change.Removed);
        Assert.Equal(
            Json(new[] { new TaxReturnPartyRow("SE556677889901", "Nordic Design AB", [A(VdReturn.Goods, 1000.00m, Si("SI-4", 1000.00m)), A(VdReturn.Triangular, 0.00m), A(VdReturn.Services, 300.00m, Si("SI-4", 300.00m))]) }),
            Json(change.PartyRemoved));
        Assert.Equal(
            Json(new[] { new TaxReturnPartyRow("SE556677889901", "Nordic Design AB", [A(VdReturn.Goods, 1000.00m, Si("SI-4", 1000.00m)), A(VdReturn.Triangular, 0.00m), A(VdReturn.Services, 400.00m, Si("SI-4", 300.00m), Si(no, 100.00m))]) }),
            Json(change.PartyAdded));
        Assert.Contains("<servicesSum>400.00</servicesSum>", amended.File.Content, StringComparison.Ordinal);
    }

    [Fact]
    public void VR28_a_late_domestic_sale_raises_no_VD_amendment()
    {
        // [SCENARIO] VR28: VD November filed, KMD November not filed.
        var kernel = KmdNovember(File(Vd, November));

        var late = Run(kernel, SaleDated(CustomerC, Dec(10), Nov(28), Services(1m, 500.00m)));

        Assert.Empty(late.Events.Select(e => e.Event).OfType<TaxReturnAmendmentDue>());
        Assert.Empty(Period(kernel, Vd, November)!.LateDocuments);
    }

    [Fact]
    public void VR29a_closing_an_accounting_period_warns_about_VD_only_where_a_VD_is_required()
    {
        // [SCENARIO] VR29a: November has N's EU sales (VD required), October has none.
        var kernel = KmdNovember(File(Kmd, November));

        var october = Assert.Single(Run(kernel, new ClosePeriod(Id(), October)).Events.Select(e => e.Event).OfType<PeriodClosed>()).Warnings;
        Assert.DoesNotContain(october ?? [], w => w.Args?["returnCode"] == Vd);

        var november = Assert.Single(Run(kernel, new ClosePeriod(Id(), November)).Events.Select(e => e.Event).OfType<PeriodClosed>()).Warnings;
        Assert.NotNull(november);
        Assert.Equal([(TaxReturnErrors.PeriodNotFiled, Vd)], november.Select(w => (w.Code, w.Args!["returnCode"])));
    }
}
