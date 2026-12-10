using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.Estonia;

/// <summary>Asks the definitions slot for a country (spec K45) and records the codes and box codes offered.</summary>
[ContractName("probe.return-definitions")]
public sealed record ProbeDefinitions(Guid CommandId, string Country) : Command(CommandId);

[ContractName("probe.return-definitions-answered")]
public sealed record DefinitionsAnswered(IReadOnlyList<string> Codes) : Event;

public sealed record ProbeDefinitionsState(int Count);

public sealed class DefinitionsProbeModule : IModule
{
    public string Name => "probe-definitions";

    public void Register(IModuleBuilder builder) => builder
        .Event<DefinitionsAnswered>()
        .Projection<ProbeDefinitionsState>("probe-definitions.answers", (s, _) => new ProbeDefinitionsState((s?.Count ?? 0) + 1))
        .Handle<ProbeDefinitions>((c, reads) => Decision.Emit(
            StreamId.For("probe-definitions.answers", c.CommandId),
            new DefinitionsAnswered([.. reads.Provide(TaxReturnSlots.Definitions, new TaxReturnDefinitionRequest(reads.Context.Company, c.Country)).Select(d => d.Code)])));
}

/// <summary>
/// Spec slice-3/tax-returns §5 (K45–K53): the Estonian VAT return KMD with INF A and B as a return definition, the
/// November golden return and its KMD6 XML byte for byte, the bc4est defects that must not come back, and the Estonian
/// period exceptions (late purchase invoices to the period they arrive in; credit notes in their own period).
/// </summary>
public sealed class KmdReturnTests
{
    /// <summary>The modules of a company that files KMD: no test definition.</summary>
    private static IModule[] EstonianModules() => TaxReturnTestData.Modules();

    private static InMemoryKernel EstonianKernel(params Command[] more) => NewKernel(EstonianModules(), more);

    private static InMemoryKernel KmdNovember(params Command[] more) => EstonianKernel([.. NovemberDocuments(), .. more]);

    private static string Golden(string name) =>
        System.IO.File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Golden", "kmd", name), new System.Text.UTF8Encoding(false));

    /// <summary>The order of the elements of the XSD's DeclarationBody, SaleLine and PurchaseLine (read from vatdeclaration.xsd; the file itself is not committed).</summary>
    private static readonly string[] BodyOrder =
    [
        "noSales", "noPurchases", "sumPerPartnerSales", "sumPerPartnerPurchases", "transactions24", "transactions22", "transactions20", "selfSupply20",
        "transactions9", "selfSupply9", "transactions5", "transactions13", "transactionsZeroVat", "euSupplyInclGoodsAndServicesZeroVat", "euSupplyGoodsZeroVat",
        "exportZeroVat", "salePassengersWithReturnVat", "inputVatTotal", "importVat", "fixedAssetsVat", "carsVat", "numberOfCars", "carsPartialVat",
        "numberOfCarsPartial", "euAcquisitionsGoodsAndServicesTotal", "euAcquisitionsGoods", "acquisitionOtherGoodsAndServicesTotal",
        "acquisitionImmovablesAndScrapMetalAndGold", "supplyExemptFromTax", "supplySpecialArrangements", "adjustmentsPlus", "adjustmentsMinus",
    ];

    private static readonly string[] SaleLineOrder = ["buyerRegCode", "buyerName", "invoiceNumber", "invoiceDate", "invoiceSum", "taxRate", "invoiceSumForRate", "sumForRateInPeriod", "comments"];

    private static readonly string[] PurchaseLineOrder = ["sellerRegCode", "sellerName", "invoiceNumber", "invoiceDate", "invoiceSumVat", "vatSum", "vatInPeriod", "comments"];

    private static readonly string[] BoxCodes =
        ["1", "1^1", "1^2", "2", "2^1", "2^2", "3", "3.1", "3.1.1", "3.2", "3.2.1", "4", "4^1", "5", "5.1", "5.2", "5.3", "5.4", "6", "6.1", "7", "7.1", "8", "9", "10", "11", "12", "13"];

    [Fact]
    public void K45_the_KMD_definition_has_the_28_rows_of_the_form_and_the_two_annexes()
    {
        // [SCENARIO] K45. Unchanged by vat-returns-history (#495): KmdReturn.Definition is still KMD6 from 2025-07-01 (VH13).
        var definition = KmdReturn.Definition;

        Assert.Equal((KmdReturn.Code, 1, new DateOnly(2025, 7, 1), Kmd6Format.FormatCode), (definition.Code, definition.PeriodMonths, definition.ValidFrom, definition.Format));
        Assert.Equal(BoxCodes, definition.Boxes.Select(b => b.Code));
        Assert.All(definition.Boxes, b => Assert.True(!string.IsNullOrWhiteSpace(b.Labels.GetValueOrDefault("en")) && !string.IsNullOrWhiteSpace(b.Labels.GetValueOrDefault("et")), $"Box {b.Code} needs English and Estonian labels."));
        Assert.Equal([KmdReturn.SalesAnnex, KmdReturn.PurchasesAnnex], definition.Annexes.Select(a => a.Code));
        var a = definition.Annexes[0];
        var b = definition.Annexes[1];
        Assert.Equal((TaxDirection.Sales, 1000m, "^[0-9]{8}$", true, "03"), (a.Direction, a.Threshold, a.RegistrationPattern, a.RowPerRate, a.MixedDocumentCode));
        Assert.Equal((TaxDirection.Purchase, 1000m, "^[0-9]{8}$", false, (string?)null), (b.Direction, b.Threshold, b.RegistrationPattern, b.RowPerRate, b.MixedDocumentCode));
        Assert.Equal([new TaxReturnTerm("1", 0.24m), new TaxReturnTerm("1^1", 0.20m), new TaxReturnTerm("1^2", 0.22m), new TaxReturnTerm("2", 0.09m), new TaxReturnTerm("2^1", 0.05m), new TaxReturnTerm("2^2", 0.13m)],
            definition.Boxes.Single(x => x.Code == "4").Formula!.OrderBy(t => Array.IndexOf(BoxCodes, t.Box)));
    }

    [Fact]
    public void K45_the_pack_offers_KMD_to_a_company_in_Estonia_only()
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build([.. EstonianModules(), new DefinitionsProbeModule()]));

        var estonia = Assert.IsType<DefinitionsAnswered>(Assert.Single(Run(kernel, new ProbeDefinitions(Id(), "EE")).Events).Event);
        var latvia = Assert.IsType<DefinitionsAnswered>(Assert.Single(Run(kernel, new ProbeDefinitions(Id(), "LV")).Events).Event);

        // Since vat-returns-web VR20 the pack offers the EU sales list VD after KMD; since vat-returns-history VH10
        // KMD comes in three versions (KMD4, KMD5, KMD6).
        Assert.Equal([KmdReturn.Code, KmdReturn.Code, KmdReturn.Code, "VD"], estonia.Codes);
        Assert.Empty(latvia.Codes);
    }

    [Fact]
    public void K46_the_November_KMD_boxes_and_box_4_equals_the_VAT_booked()
    {
        // [SCENARIO] K46.
        var kernel = KmdNovember();

        var filed = Filed(Run(kernel, File(Kmd, TaxReturnTestData.November)));

        var expected = new Dictionary<string, decimal>(StringComparer.Ordinal)
        {
            ["1"] = 3700.00m, ["2"] = 100.00m, ["3"] = 2600.00m, ["3.1"] = 1300.00m, ["3.1.1"] = 1000.00m, ["3.2"] = 1000.00m, ["4"] = 897.00m,
            ["5"] = 609.60m, ["6"] = 1200.00m, ["6.1"] = 1000.00m, ["7"] = 100.00m, ["8"] = 200.00m, ["12"] = 287.40m, ["13"] = 0.00m,
        };
        Assert.Equal(BoxCodes, filed.Return.Boxes.Select(b => b.Code));
        Assert.All(filed.Return.Boxes, b => Assert.True(b.Amount == expected.GetValueOrDefault(b.Code), $"Box {b.Code}: expected {expected.GetValueOrDefault(b.Code)}, got {b.Amount}."));

        // Box 4 (EMTA computes it from the bases) equals the output VAT booked on 2410 and 2411 for November: no rounding difference here.
        // Only the documents' postings count: the filing's own settlement entry (slice-4/vat-settlement V1) clears these accounts.
        var booked = -kernel.Journal.Where(e => e.Entry.DocumentNo != "KMD-2026-11-1").SelectMany(e => e.Entry.Lines.Select(l => (l, e.Entry.PostingDate)))
            .Where(x => x.l.Account is EstonianAccounts.VatPayable or EstonianAccounts.ReverseChargeVatPayable)
            .Where(x => (x.l.TaxDate ?? x.PostingDate) is var d && d >= TaxReturnTestData.November && d <= Nov(30))
            .Sum(x => x.l.Amount.Amount);
        Assert.Equal(897.00m, booked);
    }

    [Fact]
    public void K47_the_November_file_is_the_golden_KMD6_XML_byte_for_byte()
    {
        // [SCENARIO] K47.
        var filed = Filed(Run(KmdNovember(), File(Kmd, TaxReturnTestData.November)));

        Assert.Equal(("KMD-12345678-2026-11.xml", "application/xml"), (filed.File.FileName, filed.File.MediaType));
        Assert.Equal(Golden("kmd-2026-11.xml"), filed.File.Content);
        Assert.Equal(Sha256(filed.File.Content), filed.File.Hash);
        Assert.DoesNotContain('\r', filed.File.Content);
        Assert.NotEqual('﻿', filed.File.Content[0]);
    }

    [Fact]
    public void K48_a_nil_December_is_the_golden_nil_declaration()
    {
        // [SCENARIO] K48.
        var filed = Filed(Run(KmdNovember(), File(Kmd, December)));

        Assert.Equal(Golden("kmd-2026-12-nil.xml"), filed.File.Content);
    }

    [Fact]
    public void K48a_sales_and_purchases_all_below_the_threshold_file_noSales_and_noPurchases_true_without_annexes()
    {
        // [SCENARIO] K48a (coordinator's decision on open question 14, following the XSD text): noSales is true when no
        // partner is above the INF threshold, i.e. INF A is empty, even though box 1 has sales; noPurchases likewise.
        var kernel = EstonianKernel(
            Sale(CustomerD, Nov(5), Services(1m, 900.00m)),
            Purchase(VendorV, "A-4001", Nov(3), Nov(5), Bought(1m, 500.00m)));

        var root = XDocument.Parse(Filed(Run(kernel, File(Kmd, TaxReturnTestData.November))).File.Content).Root!;

        var body = root.Element("declarationBody")!;
        Assert.Equal(("true", "true"), (body.Element("noSales")!.Value, body.Element("noPurchases")!.Value));
        Assert.Equal(("900.00", "120.00"), (body.Element("transactions24")!.Value, body.Element("inputVatTotal")!.Value));
        Assert.Null(root.Element("salesAnnex"));
        Assert.Null(root.Element("purchasesAnnex"));
    }

    [Fact]
    public void K48a_each_flag_follows_its_own_annex()
    {
        // Sales below the threshold, purchases above it: noSales true without salesAnnex; noPurchases false with V's row.
        var kernel = EstonianKernel(
            Sale(CustomerD, Nov(5), Services(1m, 900.00m)),
            Purchase(VendorV, "A-4002", Nov(3), Nov(5), Bought(1m, 1500.00m)));

        var root = XDocument.Parse(Filed(Run(kernel, File(Kmd, TaxReturnTestData.November))).File.Content).Root!;

        var body = root.Element("declarationBody")!;
        Assert.Equal(("true", "false"), (body.Element("noSales")!.Value, body.Element("noPurchases")!.Value));
        Assert.Null(root.Element("salesAnnex"));
        Assert.Equal(["A-4002"], root.Element("purchasesAnnex")!.Elements("purchaseLine").Select(l => l.Element("invoiceNumber")!.Value));
    }

    [Fact]
    public void K47_elements_follow_the_XSD_order_and_the_annexes_only_its_element_names()
    {
        // The XSD is a sequence: a reordered element is invalid even when every name is right.
        var xml = XDocument.Parse(Filed(Run(KmdNovember(), File(Kmd, TaxReturnTestData.November))).File.Content);
        var root = xml.Root!;

        Assert.Equal(("vatDeclaration", ""), (root.Name.LocalName, root.Name.NamespaceName));
        Assert.Equal(["taxPayerRegCode", "year", "month", "declarationType", "version", "declarationBody", "salesAnnex", "purchasesAnnex"], root.Elements().Select(e => e.Name.LocalName));
        AssertOrdered(root.Element("declarationBody")!.Elements().Select(e => e.Name.LocalName), BodyOrder);
        Assert.All(root.Element("salesAnnex")!.Elements(), l => AssertOrdered(l.Elements().Select(e => e.Name.LocalName), SaleLineOrder));
        Assert.All(root.Element("purchasesAnnex")!.Elements(), l => AssertOrdered(l.Elements().Select(e => e.Name.LocalName), PurchaseLineOrder));
    }

    private static void AssertOrdered(IEnumerable<string> names, string[] order)
    {
        var indexes = names.Select(n => Array.IndexOf(order, n)).ToArray();
        Assert.DoesNotContain(-1, indexes);
        Assert.Equal(indexes.Order(), indexes);
    }

    [Fact]
    public void K49_the_bc4est_defects_do_not_come_back()
    {
        // [SCENARIO] K49: (2) the INF code element is comments; (3, 11) 8/9/3.2.1 names, nothing for 4^1; (6) code 03 for
        // two rates (SI-2); (7) selection by VAT date with the invoice's own date.
        var kernel = KmdNovember(SaleDated(CustomerD, Dec(2), Nov(30), Services(1m, 1200.00m)));

        var content = Filed(Run(kernel, File(Kmd, TaxReturnTestData.November))).File.Content;

        Assert.DoesNotContain("specialCode", content, StringComparison.Ordinal);
        Assert.DoesNotContain("importVatPayable", content, StringComparison.Ordinal);
        Assert.Contains("<supplyExemptFromTax>200.00</supplyExemptFromTax>", content, StringComparison.Ordinal);
        Assert.Equal(2, CountOf(content, "<comments>03</comments>"));
        var row = XDocument.Parse(content).Root!.Element("salesAnnex")!.Elements("saleLine").Single(l => l.Element("invoiceNumber")!.Value == "SI-7");
        Assert.Equal(("SI-7", "2026-11-30", "1200.00"), (row.Element("invoiceNumber")!.Value, row.Element("invoiceDate")!.Value, row.Element("sumForRateInPeriod")!.Value));
        Assert.DoesNotContain("saleLine", Filed(Run(kernel, File(Kmd, December))).File.Content, StringComparison.Ordinal);
    }

    private static int CountOf(string text, string part) => (text.Length - text.Replace(part, "", StringComparison.Ordinal).Length) / part.Length;

    [Fact]
    public void K49_every_period_from_July_2025_is_KMD6_June_2025_is_KMD5_and_periods_before_2024_are_refused()
    {
        // [SCENARIO] K49 (1), K50, amended by vat-returns-history (#495) section 8: KMD6 for every period from 07.2025
        // stays; 2025-06-01 now files KMD5 (VH21); the refusal moves to 2023-12-01 (VH50).
        var kernel = EstonianKernel();

        var july = XDocument.Parse(Filed(Run(kernel, File(Kmd, new DateOnly(2025, 7, 1)))).File.Content).Root!;
        var june = XDocument.Parse(Filed(Run(kernel, File(Kmd, new DateOnly(2025, 6, 1)))).File.Content).Root!;
        var december2023 = Try(kernel, File(Kmd, new DateOnly(2023, 12, 1)));

        Assert.Equal(("KMD6", "2025", "7"), (july.Element("version")!.Value, july.Element("year")!.Value, july.Element("month")!.Value));
        Assert.Equal(("KMD5", "2025", "6"), (june.Element("version")!.Value, june.Element("year")!.Value, june.Element("month")!.Value));
        Assert.Equal((TaxReturnErrors.PeriodBeforeDefinition, "periodStart"), (Assert.Single(december2023.Errors).Code, december2023.Errors[0].Field));
    }

    [Fact]
    public void K51_a_company_without_a_registration_number_cannot_file_KMD()
    {
        // [SCENARIO] K51: taxPayerRegCode is mandatory.
        var kernel = new InMemoryKernel(ModuleCatalog.Build(EstonianModules()));
        Run(kernel, NewCompany(registrationNo: null));
        Run(kernel, ApplyPack());

        var refused = Try(kernel, File(Kmd, TaxReturnTestData.November));

        var error = Assert.Single(refused.Errors);
        Assert.Equal((EstonianVatReturnErrors.RegistrationCodeRequired, "tax-payer-code"), (error.Code, error.Rule));
        Assert.False(refused.Committed);
    }

    [Fact]
    public void K52_names_are_escaped_and_the_file_still_parses()
    {
        // [SCENARIO] K52.
        var name = "Smith & <Sons> OÜ";
        var kernel = EstonianKernel(
            new CreateCustomer(Id(), new Guid("00000000-0000-4000-8000-0000000c0a99"), name, EstonianPostingGroups.Domestic, 14, "10000005", "EE100000005", null, PartyVatTreatment.Domestic),
            Sale(new Guid("00000000-0000-4000-8000-0000000c0a99"), Nov(5), Services(1m, 1200.00m)));

        var content = Filed(Run(kernel, File(Kmd, TaxReturnTestData.November))).File.Content;

        Assert.Contains("&amp;", content, StringComparison.Ordinal);
        Assert.Contains("&lt;", content, StringComparison.Ordinal);
        Assert.Equal(name, XDocument.Parse(content).Root!.Element("salesAnnex")!.Element("saleLine")!.Element("buyerName")!.Value);
    }

    [Fact]
    public void K27_a_late_purchase_invoice_is_deducted_in_the_period_it_arrives_at_the_tax_points_rate()
    {
        // [SCENARIO] K27: October filed; V's invoice dated 25 Oct arrives and posts on 10 Nov.
        var kernel = EstonianKernel();
        Run(kernel, File(Kmd, October));

        var posting = Run(kernel, Purchase(VendorV, "A-1007", Oct(25), Nov(10), Bought(1m, 1200.00m)));

        var invoice = OneEvent<PurchaseInvoicePosted>(posting);
        var tax = Assert.Single(invoice.TaxLines);
        Assert.Equal((Nov(10), 24m, new DateOnly(2025, 7, 1), 288.00m), (tax.TaxDate, tax.Rate, tax.RateValidFrom, tax.AmountAccounting));
        Assert.Equal(Nov(10), invoice.VatDate);
        Assert.DoesNotContain(posting.Events, e => e.Event is TaxReturnAmendmentDue);
        Assert.Empty(Period(kernel, Kmd, October)!.LateDocuments);

        var november = Filed(Run(kernel, File(Kmd, TaxReturnTestData.November))).Return;
        Assert.Equal(288.00m, Box(november, "5"));
        var row = Assert.Single(Annex(november, KmdReturn.PurchasesAnnex).Rows);
        Assert.Equal(("A-1007", Oct(25), 1488.00m, 288.00m), (row.ListedNo, row.DocumentDate, row.DocumentTotal, row.Tax));
    }

    [Fact]
    public void K28_when_the_arrival_period_is_filed_too_the_purchase_stays_and_raises_an_amendment()
    {
        // [SCENARIO] K28: October and November filed; the invoice dated 25 Oct posts on 10 Nov.
        var kernel = EstonianKernel();
        Run(kernel, File(Kmd, October));
        Run(kernel, File(Kmd, TaxReturnTestData.November));

        var posting = Run(kernel, Purchase(VendorV, "A-1008", Oct(25), Nov(10), Bought(1m, 100.00m)));

        Assert.Equal(Oct(25), Assert.Single(OneEvent<PurchaseInvoicePosted>(posting).TaxLines).TaxDate);
        var due = Assert.Single(posting.Events, e => e.Event is TaxReturnAmendmentDue);
        Assert.Equal(TaxReturnStreams.Period(Company, Kmd, October), due.Stream);
    }

    /// <summary>
    /// K27a–K27c: October filed (nil), a reverse-charge purchase invoice dated in October arrives and posts on 10 Nov. Its
    /// self-assessed VAT is due at the tax point whether or not the invoice has arrived (#194 item 84, 81c; KMS §31(9)
    /// moves only input VAT on a normal invoice): the tax date stays, October gets <c>vat.amendment-due</c>, November
    /// does not get the line, and the amended October carries exactly <paramref name="changes"/>.
    /// </summary>
    private static void AssertLateReverseChargeStaysInOctober(PostPurchaseInvoice command, DateOnly taxPoint, params (string Box, decimal Change)[] changes)
    {
        var kernel = EstonianKernel();
        Run(kernel, File(Kmd, October));

        var posting = Run(kernel, command);

        var invoice = OneEvent<PurchaseInvoicePosted>(posting);
        var tax = Assert.Single(invoice.TaxLines);
        Assert.Equal((TaxTreatment.ReverseCharge, taxPoint, 24m), (tax.Treatment, tax.TaxDate, tax.Rate));
        Assert.Equal(taxPoint, invoice.VatDate);
        var document = Posted(posting);
        var due = Assert.Single(posting.Events, e => e.Event is TaxReturnAmendmentDue);
        Assert.Equal(TaxReturnStreams.Period(Company, Kmd, October), due.Stream);
        Assert.Equal(Json(new TaxReturnAmendmentDue(Kmd, October, document)), Json(due.Event));
        Assert.Equal([document], Period(kernel, Kmd, October)!.LateDocuments);

        // November's return does not contain it.
        var november = Filed(Run(kernel, File(Kmd, TaxReturnTestData.November))).Return;
        Assert.All(november.Boxes, b => Assert.True(b.Amount == 0.00m, $"November box {b.Code} is {b.Amount}; the late reverse charge belongs to October."));

        // The amended October does: box 1 (base), 4 (its VAT), 5 (deducted), 6 or 7; 12 and 13 stay 0.00.
        var amended = OneEvent<TaxReturnAmended>(Run(kernel, Amend(Kmd, October)));
        Assert.Equal([document], amended.CoveredLateDocuments);
        Assert.Equal(changes.Select(c => new TaxReturnBoxChange(c.Box, 0.00m, c.Change, c.Change)), amended.Difference.Boxes);
        Assert.Empty(amended.Difference.Annexes);
    }

    [Fact]
    public void K27a_a_late_EU_service_purchase_keeps_its_tax_point_and_raises_an_amendment() =>
        // [SCENARIO] K27a: W (eu) IE-90 dated 25 Oct, posted 10 Nov, 1 × 500.00 to 4100 at RC-PURCHASE.
        AssertLateReverseChargeStaysInOctober(
            Purchase(VendorW, "IE-90", Oct(25), Nov(10), Bought(1m, 500.00m, "4100", EstonianTaxCategories.ReverseChargePurchase, description: "Hosting")),
            Oct(25),
            ("1", 500.00m), ("4", 120.00m), ("5", 120.00m), ("6", 500.00m));

    [Fact]
    public void K27b_a_late_service_from_outside_the_EU_keeps_its_tax_point_and_raises_an_amendment() =>
        // [SCENARIO] K27b: Z (non-eu) G-20 dated 25 Oct, posted 10 Nov, 1 × 100.00 SERVICES to 4100 without a category
        // (RC-PURCHASE by the non-eu mapping).
        AssertLateReverseChargeStaysInOctober(
            Purchase(VendorZ, "G-20", Oct(25), Nov(10), Bought(1m, 100.00m, "4100", category: null, productGroup: EstonianPostingGroups.Services, description: "Support")),
            Oct(25),
            ("1", 100.00m), ("4", 24.00m), ("5", 24.00m), ("7", 100.00m));

    [Fact]
    public void K27c_a_late_EU_acquisition_of_goods_keeps_its_tax_point_and_raises_an_amendment() =>
        // [SCENARIO] K27c: W IE-91, dispatched 20 Sep, dated 20 Oct, posted 10 Nov, 1 × 1000.00 to 4000 at RC-EU-GOODS:
        // tax point 15 Oct (the 15th of the month after dispatch).
        AssertLateReverseChargeStaysInOctober(
            PurchaseSupplied(VendorW, "IE-91", new DateOnly(2026, 9, 20), Oct(20), Nov(10), Bought(1m, 1000.00m, category: EstonianTaxCategories.ReverseChargeEuGoods, description: "Servers")),
            Oct(15),
            ("1", 1000.00m), ("4", 240.00m), ("5", 240.00m), ("6", 1000.00m), ("6.1", 1000.00m));

    [Fact]
    public void K27d_on_a_late_invoice_with_both_only_the_normal_line_moves()
    {
        // [SCENARIO] K27d: V's A-1011 dated 25 Oct, posted 10 Nov: 1 × 1200.00 to 4000 STANDARD and 1 × 200.00 to 4100
        // at RC-PURCHASE. The rule is per line: the normal line is deducted in November, the reverse-charge line stays
        // on 25 Oct and raises October's amendment.
        var kernel = EstonianKernel();
        Run(kernel, File(Kmd, October));

        var posting = Run(kernel, Purchase(VendorV, "A-1011", Oct(25), Nov(10),
            Bought(1m, 1200.00m),
            Bought(1m, 200.00m, "4100", EstonianTaxCategories.ReverseChargePurchase, description: "Installation")));

        var invoice = OneEvent<PurchaseInvoicePosted>(posting);
        var normal = Assert.Single(invoice.TaxLines, t => t.Treatment == TaxTreatment.Normal);
        var reverse = Assert.Single(invoice.TaxLines, t => t.Treatment == TaxTreatment.ReverseCharge);
        Assert.Equal((Nov(10), 288.00m), (normal.TaxDate, normal.AmountAccounting));
        Assert.Equal((Oct(25), 48.00m), (reverse.TaxDate, reverse.AmountAccounting));
        Assert.Equal(Oct(25), invoice.VatDate);
        var document = Posted(posting);
        var due = Assert.Single(posting.Events, e => e.Event is TaxReturnAmendmentDue);
        Assert.Equal(Json(new TaxReturnAmendmentDue(Kmd, October, document)), Json(due.Event));
        Assert.Equal([document], Period(kernel, Kmd, October)!.LateDocuments);

        // November deducts the normal line only; its INF B row lists the tax deducted in November.
        var november = Filed(Run(kernel, File(Kmd, TaxReturnTestData.November))).Return;
        Assert.Equal((0.00m, 288.00m, 0.00m), (Box(november, "1"), Box(november, "5"), Box(november, "7")));
        var row = Assert.Single(Annex(november, KmdReturn.PurchasesAnnex).Rows);
        Assert.Equal(("A-1011", 288.00m), (row.ListedNo, row.Tax));

        // October's amendment carries the reverse-charge line only.
        var amended = OneEvent<TaxReturnAmended>(Run(kernel, Amend(Kmd, October)));
        Assert.Equal(
            [new TaxReturnBoxChange("1", 0.00m, 200.00m, 200.00m), new TaxReturnBoxChange("4", 0.00m, 48.00m, 48.00m), new TaxReturnBoxChange("5", 0.00m, 48.00m, 48.00m), new TaxReturnBoxChange("7", 0.00m, 200.00m, 200.00m)],
            amended.Difference.Boxes);
    }

    [Fact]
    public void K27e_an_exempt_line_on_a_late_invoice_moves_with_the_normal_line_and_raises_nothing()
    {
        // [SCENARIO] K27e (orchestrator after review: every line except reverse charge moves): V's A-1013 dated 25 Oct,
        // posted 10 Nov: 1 × 1000.00 to 4000 STANDARD and 1 × 100.00 to 4100 EXEMPT (insurance). The exempt line has
        // no input VAT and no self-assessment, so leaving it in October would only raise a false amendment.
        var kernel = EstonianKernel();
        Run(kernel, File(Kmd, October));

        var posting = Run(kernel, Purchase(VendorV, "A-1013", Oct(25), Nov(10),
            Bought(1m, 1000.00m),
            Bought(1m, 100.00m, "4100", EstonianTaxCategories.Exempt, description: "Insurance")));

        var invoice = OneEvent<PurchaseInvoicePosted>(posting);
        Assert.Contains(invoice.TaxLines, t => t.Treatment == TaxTreatment.Exempt);
        Assert.All(invoice.TaxLines, t => Assert.True(t.TaxDate == Nov(10), $"The {t.Category} line has tax date {t.TaxDate}; every line except reverse charge moves to 10 Nov."));
        Assert.Equal(Nov(10), invoice.VatDate);
        Assert.DoesNotContain(posting.Events, e => e.Event is TaxReturnAmendmentDue);
        Assert.Empty(Period(kernel, Kmd, October)!.LateDocuments);
        Assert.Equal(240.00m, Box(Filed(Run(kernel, File(Kmd, TaxReturnTestData.November))).Return, "5"));
    }

    [Fact]
    public void K27_the_normal_line_still_moves_when_the_vendor_is_domestic_and_nothing_is_reverse_charged()
    {
        // Guard for K27 under the narrowed rule: a late STANDARD invoice from V still moves and raises nothing.
        var kernel = EstonianKernel();
        Run(kernel, File(Kmd, October));

        var posting = Run(kernel, Purchase(VendorV, "A-1012", Oct(25), Nov(10), Bought(1m, 100.00m), Bought(1m, 50.00m, "4100", description: "Courier")));

        Assert.All(OneEvent<PurchaseInvoicePosted>(posting).TaxLines, t => Assert.Equal((TaxTreatment.Normal, Nov(10)), (t.Treatment, t.TaxDate)));
        Assert.DoesNotContain(posting.Events, e => e.Event is TaxReturnAmendmentDue);
    }

    [Fact]
    public void K29_a_late_sale_raises_an_amendment_and_credit_notes_stay_in_their_own_period()
    {
        // [SCENARIO] K29: October filed with SI-1 (1000.00); SI-2 dated 28 Oct posts on 10 Nov; SI-1's credit memo posts
        // on 12 Nov; a purchase credit memo dated 28 Oct (its own date, a filed period) posts on 5 Nov.
        var kernel = EstonianKernel(
            Sale(CustomerC, Oct(15), Services(1m, 1000.00m)),
            Purchase(VendorV, "A-0901", Oct(3), Oct(5), Bought(1m, 100.00m)));
        Run(kernel, File(Kmd, October));

        var late = Run(kernel, SaleDated(CustomerC, Nov(10), Oct(28), Services(1m, 500.00m)));
        var credit = Run(kernel, SalesCredit("SI-1", Nov(12)));
        var purchaseCredit = Run(kernel, PurchaseCredit("PI-1", Nov(5), Oct(28)));

        Assert.Equal(Json(new TaxReturnAmendmentDue(Kmd, October, new TaxDocumentRef(TaxDocumentKinds.SalesInvoice, "SI-2"))), Json(Assert.Single(late.Events, e => e.Event is TaxReturnAmendmentDue).Event));
        Assert.All(OneEvent<SalesCreditMemoPosted>(credit).TaxLines, t => Assert.Equal(Nov(12), t.TaxDate));
        Assert.DoesNotContain(credit.Events, e => e.Event is TaxReturnAmendmentDue);

        // Only invoices move to their arrival period; a credit memo keeps its own date even in a filed period.
        Assert.All(OneEvent<PurchaseCreditMemoPosted>(purchaseCredit).TaxLines, t => Assert.Equal(Oct(28), t.TaxDate));
        Assert.Equal(Json(new TaxReturnAmendmentDue(Kmd, October, new TaxDocumentRef(TaxDocumentKinds.PurchaseCreditMemo, "PC-1"))), Json(Assert.Single(purchaseCredit.Events, e => e.Event is TaxReturnAmendmentDue).Event));
        Assert.Equal(
            [new TaxDocumentRef(TaxDocumentKinds.SalesInvoice, "SI-2"), new TaxDocumentRef(TaxDocumentKinds.PurchaseCreditMemo, "PC-1")],
            Period(kernel, Kmd, October)!.LateDocuments);
    }

    [Fact]
    public void K53_the_amended_October_KMD_is_the_whole_new_declaration_with_its_difference()
    {
        // [SCENARIO] K53.
        var kernel = EstonianKernel(Sale(CustomerC, Oct(15), Services(1m, 1000.00m)));
        Run(kernel, File(Kmd, October));
        Run(kernel, SaleDated(CustomerC, Nov(10), Oct(28), Services(1m, 500.00m)));

        var amended = OneEvent<TaxReturnAmended>(Run(kernel, Amend(Kmd, October)));

        Assert.Equal((2, 1), (amended.FilingNo, amended.AmendsFilingNo));
        Assert.Equal(
            [new TaxReturnBoxChange("1", 1000.00m, 1500.00m, 500.00m), new TaxReturnBoxChange("4", 240.00m, 360.00m, 120.00m), new TaxReturnBoxChange("12", 240.00m, 360.00m, 120.00m)],
            amended.Difference.Boxes);
        var annex = Assert.Single(amended.Difference.Annexes);
        Assert.Equal((KmdReturn.SalesAnnex, "SI-2", 24m, 500.00m), (annex.Code, Assert.Single(annex.Added).DocumentNo, annex.Added[0].Rate, annex.Added[0].Base));
        Assert.Empty(annex.Removed);
        var root = XDocument.Parse(amended.File.Content).Root!;
        Assert.Equal(("10", "1500.00"), (root.Element("month")!.Value, root.Element("declarationBody")!.Element("transactions24")!.Value));
        Assert.Equal(["SI-1", "SI-2"], root.Element("salesAnnex")!.Elements("saleLine").Select(l => l.Element("invoiceNumber")!.Value));
    }

    [Fact]
    public void K53a_an_INF_only_difference_is_filed_as_an_amended_KMD()
    {
        // [SCENARIO] K53a (#194 item 84, 82a; KMS §27(1²)): October filed with C's SI-1 (1000.00); SI-2 to C dated 27 Oct
        // (400.00) and its full credit memo dated 28 Oct both post on 10 Nov. No KMD box changes, but INF A gains two
        // rows, so October is amended and EMTA receives them.
        var kernel = EstonianKernel(Sale(CustomerC, Oct(15), Services(1m, 1000.00m)));
        Run(kernel, File(Kmd, October));
        var invoice = Posted(Run(kernel, SaleDated(CustomerC, Nov(10), Oct(27), Services(1m, 400.00m))));
        var credit = Posted(Run(kernel, SalesCredit(invoice.No, Nov(10), Oct(28))));
        Assert.Equal([invoice, credit], Period(kernel, Kmd, October)!.LateDocuments);

        var result = Run(kernel, Amend(Kmd, October));

        var amended = Assert.IsType<TaxReturnAmended>(Assert.Single(result.Events).Event);
        Assert.Equal((2, 1), (amended.FilingNo, amended.AmendsFilingNo));
        Assert.Empty(amended.Difference.Boxes);
        var annex = Assert.Single(amended.Difference.Annexes);
        Assert.Equal(KmdReturn.SalesAnnex, annex.Code);
        Assert.Equal(
            new[] { (invoice.No, (decimal?)24m, 400.00m), (credit.No, (decimal?)24m, -400.00m) },
            annex.Added.Select(r => (r.DocumentNo, r.Rate, r.Base)));
        Assert.Empty(annex.Removed);
        var root = XDocument.Parse(amended.File.Content).Root!;
        Assert.Equal(("10", "1000.00"), (root.Element("month")!.Value, root.Element("declarationBody")!.Element("transactions24")!.Value));
        Assert.Equal(["SI-1", invoice.No, credit.No], root.Element("salesAnnex")!.Elements("saleLine").Select(l => l.Element("invoiceNumber")!.Value));
        Assert.Equal(TaxPeriodStatus.Amended, Period(kernel, Kmd, October)!.Status);
    }

    [Fact]
    public void K25b_an_INF_difference_of_removed_rows_only_is_filed_as_an_amended_KMD()
    {
        // [SCENARIO] K25b (#194 item 84, 82a): October filed with C's SI-1 and SI-2 (600.00 each, C listed at 1200.00).
        // Late: SI-2's full credit memo dated 28 Oct and an invoice to D dated 28 Oct of the same 600.00, both posted
        // 10 Nov. Box 1 stays 1200.00, but C drops below the INF threshold (600.00) and D stays below it (600.00): INF A
        // loses C's rows and gains none.
        var kernel = EstonianKernel(Sale(CustomerC, Oct(10), Services(1m, 600.00m)), Sale(CustomerC, Oct(15), Services(1m, 600.00m)));
        var original = Filed(Run(kernel, File(Kmd, October)));
        Assert.Equal(["SI-1", "SI-2"], Annex(original.Return, KmdReturn.SalesAnnex).Rows.Select(r => r.DocumentNo));
        var credit = Posted(Run(kernel, SalesCredit("SI-2", Nov(10), Oct(28))));
        var sale = Posted(Run(kernel, SaleDated(CustomerD, Nov(10), Oct(28), Services(1m, 600.00m))));

        var result = Run(kernel, Amend(Kmd, October));

        var amended = Assert.IsType<TaxReturnAmended>(Assert.Single(result.Events).Event);
        Assert.Equal((2, 1), (amended.FilingNo, amended.AmendsFilingNo));
        Assert.Equal([credit, sale], amended.CoveredLateDocuments);
        Assert.Empty(amended.Difference.Boxes);
        var annex = Assert.Single(amended.Difference.Annexes);
        Assert.Equal(KmdReturn.SalesAnnex, annex.Code);
        Assert.Empty(annex.Added);
        Assert.Equal(["SI-1", "SI-2"], annex.Removed.Select(r => r.DocumentNo));
        Assert.Empty(Annex(amended.Return, KmdReturn.SalesAnnex).Rows);
        var root = XDocument.Parse(amended.File.Content).Root!;
        Assert.Equal(("1200.00", "true"), (root.Element("declarationBody")!.Element("transactions24")!.Value, root.Element("declarationBody")!.Element("noSales")!.Value));
        Assert.Null(root.Element("salesAnnex"));
        Assert.Equal(TaxPeriodStatus.Amended, Period(kernel, Kmd, October)!.Status);
    }

    /// <summary>
    /// The official XSD, when <c>NEWDAY_KMD_XSD</c> points at a local copy of vatdeclaration.xsd; the test is skipped
    /// otherwise. The XSD is not committed (no licence statement, spec open question 9).
    /// </summary>
    private static XmlSchemaSet OfficialXsd()
    {
        var xsd = System.Environment.GetEnvironmentVariable("NEWDAY_KMD_XSD");
        Assert.SkipWhen(string.IsNullOrEmpty(xsd) || !System.IO.File.Exists(xsd), "NEWDAY_KMD_XSD is not set to a local copy of the KMD XSD.");
        var schemas = new XmlSchemaSet();
        using var reader = XmlReader.Create(xsd!, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        schemas.Add(null, reader);
        return schemas;
    }

    private static void AssertValid(XmlSchemaSet schemas, string content)
    {
        var problems = new List<string>();
        XDocument.Parse(content).Validate(schemas, (_, e) => problems.Add(e.Message));
        Assert.Empty(problems);
    }

    [Theory]
    [InlineData("kmd-2026-11.xml")]
    [InlineData("kmd-2026-12-nil.xml")]
    public void Optional_the_golden_files_validate_against_the_official_XSD(string golden) => AssertValid(OfficialXsd(), Golden(golden));

    [Fact]
    public void Optional_a_generated_file_validates_against_the_official_XSD()
    {
        var schemas = OfficialXsd();

        AssertValid(schemas, Filed(Run(KmdNovember(SaleDated(CustomerD, Dec(2), Nov(30), Services(1m, 1200.00m))), File(Kmd, TaxReturnTestData.November))).File.Content);
    }

    [Fact]
    public void Amounts_are_written_with_two_decimals_and_an_invariant_point()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("et-EE");
            var content = Filed(Run(KmdNovember(), File(Kmd, TaxReturnTestData.November))).File.Content;
            Assert.Contains("<inputVatTotal>609.60</inputVatTotal>", content, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }
}
