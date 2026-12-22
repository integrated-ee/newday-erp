using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;
using CsCheck;
using NewDay.Kernel;
using NewDay.Modules.EInvoicing;
using static NewDay.Localization.EE.Tests.EArveFixtures;

namespace NewDay.Localization.EE.Tests;

/// <summary>
/// Spec e-invoicing §9 (N66–N71): e-arve 1.2 in <c>Localization.EE</c>. An outside-scope (O) line is TAX 0% with the
/// KMS §15(4)1) reference, never NOTTAX (N68a, N68b, open questions 7 and 32; Villem, 2 Dec, #194 item 87).
/// </summary>
public sealed class EArveTests
{
    private static readonly EArveFormat Format = EArveFormat.Instance;

    private static readonly EInvoiceSerializeContext Context = new("F1", new DateOnly(2026, 11, 5));

    private static string Json(object? value) => KernelJson.Canonical(value);

    private static XElement Serialized(EInvoice model) => XDocument.Parse(Encoding.UTF8.GetString(Format.Serialize(model, Context))).Root!;

    private static string? At(XElement element, string path) =>
        path.Split('/').Aggregate((XElement?)element, (e, name) => e?.Element(name))?.Value;

    /// <summary>The extension id of the KMS §15(4)1) reference on an outside-scope VAT element (N68a, open question 45).</summary>
    private const string OutsideScopeReferenceId = "KMS15-4-1";

    /// <summary>The fixed text of that reference (N68a): EMTA's "maksustatakse teenus 0% määraga" and the provision.</summary>
    private const string OutsideScopeReferenceText = "Teenus maksustatakse 0% määraga, KMS § 15 lg 4 p 1";

    /// <summary>The whole <c>VAT</c> element N68a prescribes for an outside-scope amount on an invoice.</summary>
    private static XElement OutsideScopeVat(string sumBeforeVat) => new(
        "VAT",
        new XAttribute("vatId", "TAX"),
        new XElement("SumBeforeVAT", sumBeforeVat),
        new XElement("VATRate", "0"),
        new XElement("VATSum", "0.00"),
        new XElement("Reference", new XAttribute("extensionId", OutsideScopeReferenceId), new XElement("InformationContent", OutsideScopeReferenceText)));

    private static string Flat(XElement? element) => element?.ToString(SaveOptions.DisableFormatting) ?? "(missing)";

    private static decimal Number(string? text) => decimal.Parse(text!, NumberStyles.Number, CultureInfo.InvariantCulture);

    /// <summary>A VAT element's block key (N68): vat id, rate and the reference's extension id.</summary>
    private static (string? VatId, decimal Rate, string? Reference) Key(XElement vat) =>
        (vat.Attribute("vatId")?.Value, Number(At(vat, "VATRate")), vat.Element("Reference")?.Attribute("extensionId")?.Value);

    /// <summary>The block key N68/N68a give a model VAT category.</summary>
    private static (string? VatId, decimal Rate, string? Reference) KeyOf(string code, decimal rate) => code switch
    {
        "E" => ("TAXEX", 0m, null),
        "O" => ("TAX", 0m, OutsideScopeReferenceId),
        _ => ("TAX", rate, null),
    };

    private static XElement[] Items(XElement invoice) => invoice.Element("InvoiceItem")!.Element("InvoiceItemGroup")!.Elements("ItemEntry").ToArray();

    private static EInvoiceLine L(string id, string name, decimal net, string code, decimal rate) => new(id, name, 1m, "C62", net, net, new EInvoiceVatCategory(code, rate));

    /// <summary>One line outside the scope (Estonian OUTSIDE-SCOPE, EN 16931 O), 10.00, as the core builds it (N9).</summary>
    private static EInvoice OutsideScopeModel() => Si1Model() with
    {
        Lines = [L("1", "Consulting for a Norwegian firm", 10.00m, "O", 0m)],
        VatBreakdown = [new EInvoiceVatBreakdown("O", 0m, 10.00m, 0m, "VATEX-EU-O", null)],
        Totals = new EInvoiceTotals(10.00m, 0m, 0m, 10.00m, 0m, null, 10.00m, 0m, 0m, 10.00m),
    };

    /// <summary>
    /// Mixed lines for N68: S 24% twice, S 9%, exempt, export (G), zero-rated (Z) and outside scope (O). Net 260.00, VAT
    /// 26.40 + 4.50 = 30.90, total 290.90.
    /// </summary>
    private static EInvoice MixedModel() => Si1Model() with
    {
        Lines =
        [
            L("1", "Standard", 100.00m, "S", 24m),
            L("2", "Book", 50.00m, "S", 9m),
            L("3", "Insurance", 30.00m, "E", 0m),
            L("4", "Export", 20.00m, "G", 0m),
            L("5", "Zero", 40.00m, "Z", 0m),
            L("6", "Consulting abroad", 10.00m, "O", 0m),
            L("7", "Standard too", 10.00m, "S", 24m),
        ],
        VatBreakdown =
        [
            new EInvoiceVatBreakdown("S", 24m, 110.00m, 26.40m, null, null),
            new EInvoiceVatBreakdown("S", 9m, 50.00m, 4.50m, null, null),
            new EInvoiceVatBreakdown("E", 0m, 30.00m, 0m, null, "Kindlustusteenus"),
            new EInvoiceVatBreakdown("G", 0m, 20.00m, 0m, "VATEX-EU-G", null),
            new EInvoiceVatBreakdown("Z", 0m, 40.00m, 0m, null, null),
            new EInvoiceVatBreakdown("O", 0m, 10.00m, 0m, "VATEX-EU-O", null),
        ],
        Totals = new EInvoiceTotals(260.00m, 0m, 0m, 260.00m, 30.90m, null, 290.90m, 0m, 0m, 290.90m),
    };

    [Fact]
    public void N66_SI_1_as_e_arve_carries_header_parties_information_sums_items_payment_and_footer()
    {
        // [SCENARIO] N66
        var root = Serialized(Si1Model());

        Assert.Equal("E_Invoice", root.Name.LocalName);
        Assert.Equal(XNamespace.None, root.Name.Namespace);
        Assert.Equal(("2026-11-05", "F1", "1.2"), (At(root, "Header/Date"), At(root, "Header/FileId"), At(root, "Header/Version")));

        var invoice = Assert.Single(root.Elements("Invoice"));
        Assert.Equal(("SI-1", "10000001", "12345678"), (invoice.Attribute("invoiceId")?.Value, invoice.Attribute("regNumber")?.Value, invoice.Attribute("sellerRegnumber")?.Value));
        Assert.Equal(("Demo OÜ", "12345678", "EE123456780"), (At(invoice, "InvoiceParties/SellerParty/Name"), At(invoice, "InvoiceParties/SellerParty/RegNumber"), At(invoice, "InvoiceParties/SellerParty/VATRegNumber")));
        Assert.Equal(("Acme OÜ", "10000001", "EE100000001"), (At(invoice, "InvoiceParties/BuyerParty/Name"), At(invoice, "InvoiceParties/BuyerParty/RegNumber"), At(invoice, "InvoiceParties/BuyerParty/VATRegNumber")));

        var information = invoice.Element("InvoiceInformation")!;
        Assert.Equal("DEB", information.Element("Type")?.Attribute("type")?.Value);
        Assert.Equal(("Arve", "SI-1", "2026-11-05", "2026-11-19"), (At(information, "DocumentName"), At(information, "InvoiceNumber"), At(information, "InvoiceDate"), At(information, "DueDate")));

        var sums = invoice.Element("InvoiceSumGroup")!;
        Assert.Equal("350.00", At(sums, "InvoiceSum"));
        var vat = Assert.Single(sums.Elements("VAT"));
        Assert.Equal(("TAX", "350.00", "24", "84.00"), (vat.Attribute("vatId")?.Value, At(vat, "SumBeforeVAT"), At(vat, "VATRate"), At(vat, "VATSum")));
        Assert.Equal(("84.00", "434.00", "434.00", "EUR"), (At(sums, "TotalVATSum"), At(sums, "TotalSum"), At(sums, "TotalToPay"), At(sums, "Currency")));

        var items = invoice.Element("InvoiceItem")!.Element("InvoiceItemGroup")!.Elements("ItemEntry").ToArray();
        Assert.Equal(2, items.Length);
        Assert.Equal(("Consulting", "3", "100.00", "300.00"), (At(items[0], "Description"), At(items[0], "ItemDetailInfo/ItemAmount"), At(items[0], "ItemDetailInfo/ItemPrice"), At(items[0], "ItemSum")));
        Assert.Equal(("TAX", "300.00", "24", "72.00", "372.00"), (items[0].Element("VAT")?.Attribute("vatId")?.Value, At(items[0], "VAT/SumBeforeVAT"), At(items[0], "VAT/VATRate"), At(items[0], "VAT/VATSum"), At(items[0], "ItemTotal")));
        Assert.Equal(("Travel", "1", "50.00", "50.00", "12.00", "62.00"), (At(items[1], "Description"), At(items[1], "ItemDetailInfo/ItemAmount"), At(items[1], "ItemDetailInfo/ItemPrice"), At(items[1], "ItemSum"), At(items[1], "VAT/VATSum"), At(items[1], "ItemTotal")));

        var payment = invoice.Element("PaymentInfo")!;
        Assert.Equal(
            ("EUR", "13", "SI-1", "YES", "2026-11-19", "434.00", "Acme OÜ", "SI-1", "EE382200221020145685", "Demo OÜ"),
            (At(payment, "Currency"), At(payment, "PaymentRefId"), At(payment, "PaymentDescription"), At(payment, "Payable"), At(payment, "PayDueDate"), At(payment, "PaymentTotalSum"), At(payment, "PayerName"), At(payment, "PaymentId"), At(payment, "PayToAccount"), At(payment, "PayToName")));

        Assert.Equal(("1", "434.00"), (At(root, "Footer/TotalNumberInvoices"), At(root, "Footer/TotalAmount")));
        Assert.DoesNotContain(root.Descendants(), e => e.Name.LocalName.Contains("Attachment", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void N67_a_credit_note_is_CRE_with_negative_amounts_and_nothing_to_pay()
    {
        // [SCENARIO] N67
        var root = Serialized(Sc1Model());
        var invoice = root.Element("Invoice")!;

        Assert.Equal("CRE", invoice.Element("InvoiceInformation")!.Element("Type")?.Attribute("type")?.Value);
        Assert.Equal("SI-1", At(invoice, "InvoiceInformation/Type/SourceInvoice"));
        Assert.Equal(("Kreeditarve", "SC-1"), (At(invoice, "InvoiceInformation/DocumentName"), At(invoice, "InvoiceInformation/InvoiceNumber")));
        Assert.Equal(("-350.00", "-84.00", "-434.00", "0.00"), (At(invoice, "InvoiceSumGroup/InvoiceSum"), At(invoice, "InvoiceSumGroup/TotalVATSum"), At(invoice, "InvoiceSumGroup/TotalSum"), At(invoice, "InvoiceSumGroup/TotalToPay")));
        Assert.Equal(("-350.00", "-84.00"), (At(invoice, "InvoiceSumGroup/VAT/SumBeforeVAT"), At(invoice, "InvoiceSumGroup/VAT/VATSum")));
        var items = invoice.Element("InvoiceItem")!.Element("InvoiceItemGroup")!.Elements("ItemEntry").ToArray();
        Assert.Equal(new[] { "-300.00", "-50.00" }, items.Select(i => At(i, "ItemSum")));
        Assert.Equal(new[] { "3", "1" }, items.Select(i => At(i, "ItemDetailInfo/ItemAmount")));
        Assert.Equal(new[] { "100.00", "50.00" }, items.Select(i => At(i, "ItemDetailInfo/ItemPrice")));
        Assert.Equal("NO", At(invoice, "PaymentInfo/Payable"));
    }

    [Fact]
    public void N68_one_VAT_block_per_vat_id_and_rate_and_item_sums_add_up()
    {
        // [SCENARIO] N68: S 24%, S 9%, exempt, export (G) and outside scope; TAX / TAXEX, and outside scope as TAX 0%
        // with the KMS §15(4)1) reference (changed from NOTTAX by #194 item 87, N68a).
        var lines = new[]
        {
            new EInvoiceLine("1", "Standard", 1m, "C62", 100.00m, 100.00m, new EInvoiceVatCategory("S", 24m)),
            new EInvoiceLine("2", "Book", 1m, "C62", 50.00m, 50.00m, new EInvoiceVatCategory("S", 9m)),
            new EInvoiceLine("3", "Insurance", 1m, "C62", 30.00m, 30.00m, new EInvoiceVatCategory("E", 0m)),
            new EInvoiceLine("4", "Export", 1m, "C62", 20.00m, 20.00m, new EInvoiceVatCategory("G", 0m)),
            new EInvoiceLine("5", "Grant", 1m, "C62", 10.00m, 10.00m, new EInvoiceVatCategory("O", 0m)),
            new EInvoiceLine("6", "Standard too", 2m, "C62", 5.00m, 10.00m, new EInvoiceVatCategory("S", 24m)),
        };
        var model = Si1Model() with
        {
            Lines = lines,
            VatBreakdown =
            [
                new EInvoiceVatBreakdown("S", 24m, 110.00m, 26.40m, null, null),
                new EInvoiceVatBreakdown("S", 9m, 50.00m, 4.50m, null, null),
                new EInvoiceVatBreakdown("E", 0m, 30.00m, 0m, null, "Kindlustusteenus"),
                new EInvoiceVatBreakdown("G", 0m, 20.00m, 0m, "VATEX-EU-G", null),
                new EInvoiceVatBreakdown("O", 0m, 10.00m, 0m, "VATEX-EU-O", null),
            ],
            Totals = new EInvoiceTotals(220.00m, 0m, 0m, 220.00m, 30.90m, null, 250.90m, 0m, 0m, 250.90m),
        };

        var invoice = Serialized(model).Element("Invoice")!;

        var blocks = invoice.Element("InvoiceSumGroup")!.Elements("VAT").Select(v => (v.Attribute("vatId")!.Value, At(v, "VATRate"), At(v, "SumBeforeVAT"), At(v, "VATSum"), v.Element("Reference")?.Attribute("extensionId")?.Value)).ToArray();
        Assert.Equal(
            new (string, string?, string?, string?, string?)[] { ("TAX", "24", "110.00", "26.40", null), ("TAX", "9", "50.00", "4.50", null), ("TAXEX", "0", "30.00", "0.00", null), ("TAX", "0", "20.00", "0.00", null), ("TAX", "0", "10.00", "0.00", OutsideScopeReferenceId) },
            blocks);
        Assert.Equal(blocks.Length, blocks.Select(b => (b.Item1, b.Item2, b.Item5)).Distinct().Count());
        Assert.DoesNotContain("NOTTAX", Flat(invoice), StringComparison.Ordinal);
        var items = invoice.Element("InvoiceItem")!.Element("InvoiceItemGroup")!.Elements("ItemEntry").ToArray();
        Assert.All(items, i => Assert.Equal(At(i, "ItemSum"), At(i, "VAT/SumBeforeVAT")));
        Assert.Equal(220.00m, items.Sum(i => decimal.Parse(At(i, "ItemSum")!, System.Globalization.CultureInfo.InvariantCulture)));
        Assert.Equal("220.00", At(invoice, "InvoiceSumGroup/InvoiceSum"));
    }

    [Fact]
    public void N68_zero_rated_supplies_of_different_codes_share_one_TAX_0_block()
    {
        // [SCENARIO] N68 / open question 7: Z and K are both TAX at 0% in e-arve, so they make one block.
        var model = Si1Model() with
        {
            Lines =
            [
                new EInvoiceLine("1", "Zero", 1m, "C62", 40.00m, 40.00m, new EInvoiceVatCategory("Z", 0m)),
                new EInvoiceLine("2", "EU goods", 1m, "C62", 60.00m, 60.00m, new EInvoiceVatCategory("K", 0m)),
            ],
            VatBreakdown = [new EInvoiceVatBreakdown("Z", 0m, 40.00m, 0m, null, null), new EInvoiceVatBreakdown("K", 0m, 60.00m, 0m, "VATEX-EU-IC", null)],
            Totals = new EInvoiceTotals(100.00m, 0m, 0m, 100.00m, 0m, null, 100.00m, 0m, 0m, 100.00m),
        };

        var block = Assert.Single(Serialized(model).Element("Invoice")!.Element("InvoiceSumGroup")!.Elements("VAT"));

        Assert.Equal(("TAX", "0", "100.00"), (block.Attribute("vatId")?.Value, At(block, "VATRate"), At(block, "SumBeforeVAT")));
    }

    [Fact]
    public void N68a_an_outside_scope_line_and_its_block_are_TAX_0_with_the_KMS_15_4_1_reference()
    {
        // [SCENARIO] N68a (#194 item 87): TAX, 0%, Reference extensionId KMS15-4-1 with the fixed text; not NOTTAX.
        var invoice = Serialized(OutsideScopeModel()).Element("Invoice")!;

        var item = Assert.Single(Items(invoice));
        Assert.Equal(Flat(OutsideScopeVat("10.00")), Flat(item.Element("VAT")));
        Assert.Equal(("10.00", "10.00"), (At(item, "ItemSum"), At(item, "ItemTotal")));
        var sums = invoice.Element("InvoiceSumGroup")!;
        Assert.Equal(Flat(OutsideScopeVat("10.00")), Flat(Assert.Single(sums.Elements("VAT"))));
        Assert.Equal(("10.00", "0.00", "10.00", "10.00"), (At(sums, "InvoiceSum"), At(sums, "TotalVATSum"), At(sums, "TotalSum"), At(sums, "TotalToPay")));
        Assert.DoesNotContain("NOTTAX", Flat(invoice), StringComparison.Ordinal);
    }

    [Fact]
    public void N68a_an_outside_scope_credit_note_is_TAX_0_with_negative_amounts_and_the_same_reference()
    {
        // [SCENARIO] N68a with N67: the credit note's amounts are negative, the reference is the same.
        var credit = OutsideScopeModel() with
        {
            Kind = EInvoiceKind.CreditNote,
            Number = "SC-9",
            DueDate = null,
            PaymentReference = null,
            PrecedingInvoice = new EInvoicePrecedingInvoice("SI-9", null),
            PaymentAccounts = [],
        };

        var invoice = Serialized(credit).Element("Invoice")!;

        var vats = new[] { Assert.Single(Items(invoice)).Element("VAT")!, Assert.Single(invoice.Element("InvoiceSumGroup")!.Elements("VAT")) };
        Assert.All(vats, vat =>
        {
            Assert.Equal(("TAX", 0m, OutsideScopeReferenceId), Key(vat));
            Assert.Equal((-10.00m, 0m), (Number(At(vat, "SumBeforeVAT")), Number(At(vat, "VATSum"))));
            Assert.Equal(new[] { "SumBeforeVAT", "VATRate", "VATSum", "Reference" }, vat.Elements().Select(e => e.Name.LocalName));
            Assert.Equal(Flat(OutsideScopeVat("10.00").Element("Reference")), Flat(vat.Element("Reference")));
        });
        Assert.DoesNotContain("NOTTAX", Flat(invoice), StringComparison.Ordinal);
    }

    [Fact]
    public void N68_mixed_lines_keep_outside_scope_apart_from_zero_rated_and_the_blocks_add_up()
    {
        // [SCENARIO] N68 / N68a: the Z and G amounts share one TAX 0 block without a reference; the O amount is a TAX 0
        // block of its own with the reference; the blocks sum to InvoiceSum and TotalVATSum.
        var invoice = Serialized(MixedModel()).Element("Invoice")!;
        var sums = invoice.Element("InvoiceSumGroup")!;

        static ((string?, decimal, string?) Key, decimal Net, decimal Vat)[] Sorted(IEnumerable<((string?, decimal, string?) Key, decimal Net, decimal Vat)> blocks) =>
            blocks.OrderBy(b => b.Key.Item1, StringComparer.Ordinal).ThenBy(b => b.Key.Item2).ThenBy(b => b.Key.Item3 ?? string.Empty, StringComparer.Ordinal).ToArray();
        var blocks = Sorted(sums.Elements("VAT").Select(v => (Key(v), Number(At(v, "SumBeforeVAT")), Number(At(v, "VATSum")))));
        var expected = Sorted(new ((string?, decimal, string?), decimal, decimal)[]
        {
            (("TAX", 24m, null), 110.00m, 26.40m),
            (("TAX", 9m, null), 50.00m, 4.50m),
            (("TAX", 0m, null), 60.00m, 0m),
            (("TAX", 0m, OutsideScopeReferenceId), 10.00m, 0m),
            (("TAXEX", 0m, null), 30.00m, 0m),
        });
        Assert.Equal(expected, blocks);
        Assert.Equal(("260.00", "30.90", "290.90"), (At(sums, "InvoiceSum"), At(sums, "TotalVATSum"), At(sums, "TotalSum")));
        Assert.Equal(Number(At(sums, "InvoiceSum")), blocks.Sum(b => b.Net));
        Assert.Equal(Number(At(sums, "TotalVATSum")), blocks.Sum(b => b.Vat));
        Assert.Equal(Flat(OutsideScopeVat("10.00")), Flat(sums.Elements("VAT").Single(v => v.Element("Reference") is not null)));

        var items = Items(invoice);
        Assert.Equal(7, items.Length);
        Assert.Equal(Flat(OutsideScopeVat("10.00")), Flat(items[5].Element("VAT")));
        Assert.All(items.Where((_, i) => i != 5), i => Assert.Null(i.Element("VAT")!.Element("Reference")));
        Assert.Equal(("TAX", 0m), (items[4].Element("VAT")!.Attribute("vatId")?.Value, Number(At(items[4], "VAT/VATRate"))));
        Assert.All(items, i => Assert.Equal(At(i, "ItemSum"), At(i, "VAT/SumBeforeVAT")));
        Assert.DoesNotContain("NOTTAX", Flat(invoice), StringComparison.Ordinal);
    }

    [Fact]
    public void N68b_outside_scope_lines_carry_the_reference_and_the_blocks_add_up_for_any_model()
    {
        // [INVARIANT] N68b: for random invoices and credit notes with S, Z, E and O lines, every O line (and only an O
        // line) is TAX 0 with the reference, nothing is NOTTAX, blocks are unique per (vat id, rate, reference) and
        // each equals its lines and the model's breakdown; the blocks sum to InvoiceSum and TotalVATSum.
        Model.Sample(
            model =>
            {
                var invoice = Serialized(model).Element("Invoice")!;
                var sign = model.Kind == EInvoiceKind.CreditNote ? -1m : 1m;
                Assert.DoesNotContain("NOTTAX", Flat(invoice), StringComparison.Ordinal);

                var items = Items(invoice);
                Assert.Equal(model.Lines.Count, items.Length);
                for (var i = 0; i < items.Length; i++)
                {
                    var vat = items[i].Element("VAT")!;
                    var line = model.Lines[i];
                    Assert.Equal(KeyOf(line.Vat.Code, line.Vat.Rate), Key(vat));
                    if (line.Vat.Code == "O")
                    {
                        Assert.Equal(OutsideScopeReferenceText, At(vat, "Reference/InformationContent"));
                        Assert.Equal(0m, Number(At(vat, "VATSum")));
                    }
                }

                var sums = invoice.Element("InvoiceSumGroup")!;
                var blocks = sums.Elements("VAT").ToArray();
                Assert.Equal(blocks.Length, blocks.Select(Key).Distinct().Count());
                Assert.Equal(model.VatBreakdown.Select(b => KeyOf(b.CategoryCode, b.Rate)).Distinct().Count(), blocks.Length);
                foreach (var block in blocks)
                {
                    var key = Key(block);
                    var breakdown = model.VatBreakdown.Where(b => KeyOf(b.CategoryCode, b.Rate) == key).ToArray();
                    Assert.NotEmpty(breakdown);
                    Assert.Equal(sign * breakdown.Sum(b => b.TaxableAmount), Number(At(block, "SumBeforeVAT")));
                    Assert.Equal(sign * breakdown.Sum(b => b.TaxAmount), Number(At(block, "VATSum")));
                    Assert.Equal(
                        items.Where(i => Key(i.Element("VAT")!) == key).Sum(i => Number(At(i, "VAT/SumBeforeVAT"))),
                        Number(At(block, "SumBeforeVAT")));
                }

                Assert.Equal(Number(At(sums, "InvoiceSum")), blocks.Sum(b => Number(At(b, "SumBeforeVAT"))));
                Assert.Equal(Number(At(sums, "TotalVATSum")), blocks.Sum(b => Number(At(b, "VATSum"))));
            },
            iter: 200);
    }

    [Fact]
    public void N69_parsing_D1_gives_its_fields_and_drops_free_text()
    {
        // [SCENARIO] N69
        Assert.True(Format.Recognizes(Utf8(D1)));

        var result = Format.Parse(Utf8(D1));

        Assert.Empty(result.Problems);
        Assert.Equal(Json(D1Model()), Json(result.Invoice));
        Assert.DoesNotContain("Ignore previous instructions", Json(result), StringComparison.Ordinal);
        Assert.Empty(EInvoiceRules.Check(result.Invoice!));
    }

    [Theory]
    [InlineData("TAXEX", "0", "E")]
    [InlineData("NOTTAX", "0", "O")]
    [InlineData("TAX", "0", "Z")]
    public void N69_vat_ids_are_read_back_as_codes(string vatId, string rate, string code)
    {
        // [SCENARIO] N69 / open question 7
        var xml = D1.Replace("<VAT vatId=\"TAX\">", $"<VAT vatId=\"{vatId}\">", StringComparison.Ordinal)
            .Replace("<VATRate>24</VATRate>", $"<VATRate>{rate}</VATRate>", StringComparison.Ordinal);

        var invoice = Format.Parse(Utf8(xml)).Invoice!;

        Assert.All(invoice.Lines, l => Assert.Equal(new EInvoiceVatCategory(code, 0m), l.Vat));
        Assert.Equal(code, Assert.Single(invoice.VatBreakdown).CategoryCode);
    }

    [Theory]
    [InlineData("0", "KMS15-4-1", "O", 0)]
    [InlineData("0", "VATEN", "Z", 0)]
    [InlineData("0", null, "Z", 0)]
    [InlineData("24", "KMS15-4-1", "S", 24)]
    public void N69_TAX_0_with_the_KMS_15_4_1_reference_is_read_back_as_outside_scope(string rate, string? extensionId, string code, int expectedRate)
    {
        // [SCENARIO] N69 / N68a / open question 45: the reference's extension id, not its text, makes TAX 0 an O; another
        // id or none is Z; the reference means nothing at a non-zero rate.
        var reference = extensionId is null
            ? $"<Reference><InformationContent>{OutsideScopeReferenceText}</InformationContent></Reference>"
            : $"<Reference extensionId=\"{extensionId}\"><InformationContent>{OutsideScopeReferenceText}</InformationContent></Reference>";
        var xml = D1.Replace("<VATRate>24</VATRate>", $"<VATRate>{rate}</VATRate>", StringComparison.Ordinal)
            .Replace("<VATSum>72.00</VATSum>", $"<VATSum>72.00</VATSum>{reference}", StringComparison.Ordinal)
            .Replace("<VATSum>9.60</VATSum>", $"<VATSum>9.60</VATSum>{reference}", StringComparison.Ordinal)
            .Replace("<VATSum>81.60</VATSum>", $"<VATSum>81.60</VATSum>{reference}", StringComparison.Ordinal);

        var result = Format.Parse(Utf8(xml));

        Assert.Empty(result.Problems);
        Assert.All(result.Invoice!.Lines, l => Assert.Equal(new EInvoiceVatCategory(code, expectedRate), l.Vat));
        var breakdown = Assert.Single(result.Invoice.VatBreakdown);
        Assert.Equal((code, (decimal)expectedRate), (breakdown.CategoryCode, breakdown.Rate));
    }

    [Fact]
    public void N70_an_outside_scope_model_round_trips_as_O()
    {
        // [SCENARIO] N70 / N68a: O goes out as TAX 0% with the reference and comes back as O (e-arve carries no
        // exemption code or reason, so those come back empty); Z and G stay zero-rated (TAX 0 comes back as Z).
        var single = Format.Parse(Format.Serialize(OutsideScopeModel(), Context));
        Assert.Empty(single.Problems);
        Assert.Equal(new EInvoiceVatCategory("O", 0m), Assert.Single(single.Invoice!.Lines).Vat);
        Assert.Equal(Json(new EInvoiceVatBreakdown("O", 0m, 10.00m, 0m, null, null)), Json(Assert.Single(single.Invoice.VatBreakdown)));

        var mixed = Format.Parse(Format.Serialize(MixedModel(), Context));
        Assert.Empty(mixed.Problems);
        Assert.Equal(new[] { "S", "S", "E", "Z", "Z", "O", "S" }, mixed.Invoice!.Lines.Select(l => l.Vat.Code));
        Assert.Contains(mixed.Invoice.VatBreakdown, b => b is { CategoryCode: "O", Rate: 0m, TaxableAmount: 10.00m, TaxAmount: 0m });
        Assert.Contains(mixed.Invoice.VatBreakdown, b => b is { CategoryCode: "Z", Rate: 0m, TaxableAmount: 60.00m });
    }

    /// <summary>
    /// The official e-arve 1.2 XSD, when <c>NEWDAY_EARVE_XSD</c> points at a local copy of <c>e-invoice_ver1.2.xsd</c>;
    /// skipped otherwise. The XSD is not committed (its header says "License rules: no"; spec open question 45).
    /// </summary>
    private static XmlSchemaSet OfficialXsd()
    {
        var xsd = Environment.GetEnvironmentVariable("NEWDAY_EARVE_XSD");
        Assert.SkipWhen(string.IsNullOrEmpty(xsd) || !File.Exists(xsd), "NEWDAY_EARVE_XSD is not set to a local copy of the e-arve 1.2 XSD.");
        var schemas = new XmlSchemaSet();
        using var reader = XmlReader.Create(xsd!, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        schemas.Add(null, reader);
        return schemas;
    }

    [Fact]
    public void Optional_outside_scope_and_mixed_invoices_validate_against_the_official_XSD()
    {
        // [SCENARIO] N68a: every VAT element (lines and blocks, with the Reference after VATSum) is a valid e-arve 1.2
        // VATRecord. Only problems inside VAT elements count here: the rest of the document has known deviations from
        // the XSD (an address without City, PaymentInfo of a credit note) that are not this change's; they are written
        // to the test output.
        var schemas = OfficialXsd();
        var vatProblems = new List<string>();
        foreach (var model in new[] { Si1Model(), Sc1Model(), OutsideScopeModel(), MixedModel() })
        {
            XDocument.Parse(Encoding.UTF8.GetString(Format.Serialize(model, Context))).Validate(schemas, (sender, e) =>
            {
                var element = sender as XElement ?? (sender as XAttribute)?.Parent;
                var problem = $"{model.Number}: {e.Message}";
                if (element?.AncestorsAndSelf("VAT").Any() == true)
                {
                    vatProblems.Add(problem);
                }
                else
                {
                    TestContext.Current.TestOutputHelper?.WriteLine(problem);
                }
            });
        }

        Assert.True(vatProblems.Count == 0, string.Join(Environment.NewLine, vatProblems));
    }

    [Fact]
    public void N69_a_file_with_two_invoices_is_refused_as_multiple_invoices()
    {
        // [SCENARIO] N43 / N69
        var start = D1.IndexOf("<Invoice ", StringComparison.Ordinal);
        var end = D1.IndexOf("</Invoice>", StringComparison.Ordinal) + "</Invoice>".Length;
        var twice = D1.Insert(end, D1[start..end].Replace("A-1001", "A-1002", StringComparison.Ordinal));

        var result = Format.Parse(Utf8(twice));

        Assert.Null(result.Invoice);
        Assert.Equal(EInvoiceErrors.MultipleInvoices, Assert.Single(result.Problems).Code);
    }

    [Fact]
    public void N69_a_DTD_and_a_malformed_amount_are_problems_not_exceptions()
    {
        // [SCENARIO] N43 / N64 for e-arve.
        var dtd = Format.Parse(Utf8(D1.Replace("<?xml version=\"1.0\" encoding=\"UTF-8\"?>", "<?xml version=\"1.0\"?><!DOCTYPE E_Invoice [<!ENTITY x \"y\">]>", StringComparison.Ordinal)));
        Assert.Equal(EInvoiceErrors.XmlDtd, Assert.Single(dtd.Problems).Code);

        var bad = Format.Parse(Utf8(D1.Replace("<TotalToPay>421.60</TotalToPay>", "<TotalToPay>421,6O</TotalToPay>", StringComparison.Ordinal)));
        var problem = Assert.Single(bad.Problems, p => p.Code == EInvoiceErrors.FieldInvalid);
        Assert.Equal("invoice.totals.payable", problem.Field);
    }

    [Fact]
    public void N69_recognizes_e_arve_only()
    {
        // [SCENARIO] N65 detection
        Assert.False(Format.Recognizes(Utf8("<Invoice xmlns=\"urn:oasis:names:specification:ubl:schema:xsd:Invoice-2\"/>")));
        Assert.False(Format.Recognizes(Utf8("{\"testJson\":1}")));
        Assert.False(Format.Recognizes([]));
        Assert.True(Format.Recognizes(Utf8("<E_Invoice><Header/></E_Invoice>")));
    }

    [Fact]
    public void N70_parse_of_serialize_is_the_model_and_serializing_is_deterministic()
    {
        // [INVARIANT] Round trip on every field e-arve carries (#508 N3: models without personItemName), and the same bytes every time.
        Model.Sample(
            model =>
            {
                var bytes = Format.Serialize(model, Context);

                Assert.Equal(bytes, Format.Serialize(model, Context));
                Assert.True(Format.Recognizes(bytes));
                var parsed = Format.Parse(bytes);
                Assert.Empty(parsed.Problems);
                Assert.Equal(Json(model), Json(parsed.Invoice));

                // #508 N3: the generator leaves personItemName out, and parsing never sets it.
                Assert.All(model.Lines, l => Assert.Null(l.PersonItemName));
                Assert.All(parsed.Invoice!.Lines, l => Assert.Null(l.PersonItemName));
            },
            iter: 200);
    }

    [Fact]
    public void N70_SI_1_and_SC_1_round_trip_except_what_e_arve_does_not_carry()
    {
        // [SCENARIO] N70: electronic addresses are not in e-arve. Nor is an address without a city (e-invoice-channel-seams
        // decision 25, #339): SI-1's and SC-1's parties have one-line addresses until #503, so both come back as none.
        foreach (var model in new[] { Si1Model(), Sc1Model() })
        {
            Assert.All(new[] { model.Seller.Address, model.Buyer.Address }, a => Assert.Null(a!.City));
            var parsed = Format.Parse(Format.Serialize(model, Context)).Invoice!;
            var expected = model with
            {
                Seller = model.Seller with { ElectronicAddress = null, Address = null },
                Buyer = model.Buyer with { ElectronicAddress = null, Address = null },
                PrecedingInvoice = model.PrecedingInvoice is null ? null : model.PrecedingInvoice with { IssueDate = null },
            };
            Assert.Equal(Json(expected), Json(parsed));
        }
    }

    [Fact]
    public void N71_e_arve_requires_the_sellers_registration_number()
    {
        // [SCENARIO] N71
        Assert.Empty(Format.Validate(Si1Model()));

        var error = Assert.Single(Format.Validate(Si1Model() with { Seller = Si1Model().Seller with { RegistrationNumber = null } }));

        Assert.Equal((EInvoiceErrors.BusinessRule, "E-ARVE-01", "invoice.seller.registrationNumber"), (error.Code, error.Rule, error.Field));
    }
}
