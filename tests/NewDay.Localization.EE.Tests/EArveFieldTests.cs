using System.Globalization;
using System.Text;
using System.Xml.Linq;
using CsCheck;
using NewDay.Modules.EInvoicing;
using static NewDay.Localization.EE.Tests.EArveFixtures;

namespace NewDay.Localization.EE.Tests;

/// <summary>
/// Spec e-invoice-channel-seams, decisions 31 to 33 with ES72 to ES76, ES76a and ES76c (#963): what the e-arve file cuts, rounds,
/// leaves out and adds, and the rules E-ARVE-03, 04, 06 and 07. Addresses are in <see cref="EArveAddressLengthTests"/>, the
/// accounts of E-ARVE-05 are not covered here.
/// </summary>
public sealed class EArveFieldTests
{
    /// <summary>One character for a reader, two UTF-16 units in a string.</summary>
    private const string Wide = "\U0001F3E0";

    private static readonly EArveFormat Format = EArveFormat.Instance;

    private static readonly EInvoiceSerializeContext Context = new("F1", new DateOnly(2026, 11, 5));

    private static XElement Root(EInvoice model) =>
        XDocument.Parse(new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(Format.Serialize(model, Context))).Root!;

    private static XElement Invoice(EInvoice model) => Root(model).Element("Invoice")!;

    private static string? At(XElement element, string path) => path.Split('/').Aggregate((XElement?)element, (e, name) => e?.Element(name))?.Value;

    private static decimal Number(string? text) => decimal.Parse(text!, NumberStyles.Number, CultureInfo.InvariantCulture);

    private static string[] Names(XElement element) => [.. element.Elements().Select(e => e.Name.LocalName)];

    private static XElement[] Items(XElement invoice) => [.. invoice.Element("InvoiceItem")!.Element("InvoiceItemGroup")!.Elements("ItemEntry")];

    /// <summary>Text of <paramref name="length"/> characters that differ by place, so a cut in the wrong place shows.</summary>
    private static string Text(int length) => string.Concat(Enumerable.Range(0, length).Select(i => (char)('a' + (i % 26))));

    private static EInvoice Named(string name, string description, string note = "Note") => Si1Model() with
    {
        Seller = Si1Model().Seller with { Name = name },
        Buyer = Si1Model().Buyer with { Name = name },
        Lines = [Si1Model().Lines[0] with { ItemName = description }, Si1Model().Lines[1]],
        Notes = [note],
    };

    private static (string? Seller, string? Buyer, string? Payer, string? PayTo, string? Description) Texts(EInvoice model)
    {
        var invoice = Invoice(model);
        return (
            At(invoice, "InvoiceParties/SellerParty/Name"), At(invoice, "InvoiceParties/BuyerParty/Name"), At(invoice, "PaymentInfo/PayerName"),
            At(invoice, "PaymentInfo/PayToName"), At(Items(invoice)[0], "Description"));
    }

    // ---- Decision 32: cut -------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(101, 501)]
    [InlineData(100, 500)]
    public void ES76_names_are_cut_to_100_descriptions_to_500_and_the_payees_name_to_70(int name, int description)
    {
        // [SCENARIO] ES76, ES138: the seller's own name keeps its 100 while the name the buyer pays to has 70.
        Assert.Equal(
            (Text(100), Text(100), Text(100), Text(70), Text(500)),
            Texts(Named(Text(name), Text(description))));
    }

    [Fact]
    public void ES76_a_cut_leaves_out_a_character_it_would_split()
    {
        // [SCENARIO] ES76 with "a cut never splits a surrogate pair", at each of the three limits.
        Assert.Equal((Text(99), Text(99), Text(99), Text(70), Text(499)), Texts(Named(Text(99) + Wide, Text(499) + Wide)));
        Assert.Equal(Text(69), Texts(Named(Text(69) + Wide, "Consulting")).PayTo);
        Assert.Equal((Text(98) + Wide, Text(498) + Wide), (Texts(Named(Text(98) + Wide + "x", Text(498) + Wide + "x")).Seller, Texts(Named(Text(98) + Wide + "x", Text(498) + Wide + "x")).Description));
    }

    [Fact]
    public void ES76_a_note_is_cut_to_500_characters()
    {
        // [SCENARIO] Decision 32's table: "item Description and note text". The note is in the file, wherever it stands.
        var texts = Invoice(Named("Demo OÜ", "Consulting", Text(501))).Descendants().Where(e => !e.HasElements).Select(e => e.Value).ToArray();

        Assert.Contains(Text(500), texts);
        Assert.All(texts, t => Assert.True(t.Length <= 500, $"{t.Length} characters."));
    }

    // ---- Decision 32: rounded -----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("0.33335", "1.23456", "0.3334", "1.2346")]
    [InlineData("0.33345", "1.23445", "0.3335", "1.2345")]
    public void ES76_quantity_and_price_have_four_decimals_rounded_away_from_zero(string quantity, string price, string amount, string itemPrice)
    {
        // [SCENARIO] ES76; the second row tells half away from zero from half to even. ItemSum is the line's own amount.
        var line = Si1Model().Lines[0] with { Quantity = Number(quantity), NetPrice = Number(price), NetAmount = 300.00m };

        var item = Items(Invoice(Si1Model() with { Lines = [line, Si1Model().Lines[1]] }))[0];

        Assert.Equal((amount, itemPrice, "300.00"), (At(item, "ItemDetailInfo/ItemAmount"), At(item, "ItemDetailInfo/ItemPrice"), At(item, "ItemSum")));
    }

    /// <summary>Invoices and credit notes whose quantities have up to five decimals and whose prices up to six, with VAT rounded per line as postings do.</summary>
    private static readonly Gen<EInvoice> FineModels =
        Gen.Select(
            Gen.Bool,
            Gen.Select(Gen.Int[1, 20_000_000], Gen.Int[1, 900_000_000], Gen.OneOf(("S", 24m), ("S", 13m), ("S", 9m), ("Z", 0m), ("E", 0m), ("O", 0m))).Array[1, 12],
            (credit, lines) =>
            {
                var built = lines.Select((l, i) =>
                {
                    var (quantity, price) = (l.Item1 / 100_000m, l.Item2 / 1_000_000m);
                    var net = Math.Round(quantity * price, 2, MidpointRounding.AwayFromZero);
                    return new EInvoiceLine((i + 1).ToString(CultureInfo.InvariantCulture), "Item", quantity, "C62", price, net, new EInvoiceVatCategory(l.Item3.Item1, l.Item3.Item2));
                }).ToArray();
                var breakdown = built.GroupBy(l => l.Vat).Select(g => new EInvoiceVatBreakdown(
                    g.Key.Code, g.Key.Rate, g.Sum(l => l.NetAmount), g.Sum(l => Math.Round(l.NetAmount * g.Key.Rate / 100m, 2, MidpointRounding.AwayFromZero)), null, null)).ToArray();
                var (net, tax) = (built.Sum(l => l.NetAmount), breakdown.Sum(b => b.TaxAmount));
                return (credit ? Sc1Model() : Si1Model()) with { Lines = built, VatBreakdown = breakdown, Totals = new EInvoiceTotals(net, 0m, 0m, net, tax, null, net + tax, 0m, 0m, net + tax) };
            });

    [Fact]
    public void ES76c_four_decimals_never_move_a_total_by_a_cent()
    {
        // [INVARIANT] ES76c: only ItemAmount and ItemPrice are rounded. Every sum of the file is the invoice's own, and quantity
        // times price, both with the document's sign (decision 31), differs from the line's sum by no more than the roundings allow.
        FineModels.Sample(
            model =>
            {
                var root = Root(model);
                var invoice = root.Element("Invoice")!;
                var sign = model.Kind == EInvoiceKind.CreditNote ? -1m : 1m;
                var items = Items(invoice);
                Assert.Equal(model.Lines.Count, items.Length);
                foreach (var (item, line) in items.Zip(model.Lines))
                {
                    var (amount, price) = (Number(At(item, "ItemDetailInfo/ItemAmount")), Number(At(item, "ItemDetailInfo/ItemPrice")));
                    Assert.Equal(sign * line.NetAmount, Number(At(item, "ItemSum")));
                    Assert.Equal(sign * Math.Round(line.Quantity, 4, MidpointRounding.AwayFromZero), amount);
                    Assert.Equal(Math.Round(line.NetPrice, 4, MidpointRounding.AwayFromZero), price);
                    var allowed = 0.005m + (0.00005m * (line.Quantity + line.NetPrice)) + (0.00005m * 0.00005m);
                    Assert.True(Math.Abs((amount * price) - (sign * line.NetAmount)) <= allowed, $"{amount} x {price} is too far from {sign * line.NetAmount}.");
                }

                var sums = invoice.Element("InvoiceSumGroup")!;
                Assert.Equal(
                    (sign * model.Totals.TaxExclusive, sign * model.Totals.TaxTotal, sign * model.Totals.TaxInclusive),
                    (Number(At(sums, "InvoiceSum")), Number(At(sums, "TotalVATSum")), Number(At(sums, "TotalSum"))));
                Assert.Equal(Number(At(sums, "InvoiceSum")), items.Sum(i => Number(At(i, "ItemSum"))));
                Assert.Equal(Number(At(sums, "TotalVATSum")), items.Sum(i => Number(At(i, "VAT/VATSum"))));
                Assert.Equal(Number(At(sums, "TotalSum")), items.Sum(i => Number(At(i, "ItemTotal"))));
                Assert.Equal(sign * model.Totals.TaxInclusive, Number(At(invoice, "PaymentInfo/PaymentTotalSum")));
                if (sign > 0)
                {
                    Assert.Equal((model.Totals.Payable, model.Totals.Payable), (Number(At(sums, "TotalToPay")), Number(At(root, "Footer/TotalAmount"))));
                }
            },
            iter: 500);
    }

    // ---- Decisions 32 and 33: the payment reference ----------------------------------------------------------------------------

    [Theory]
    [InlineData("RF18 5390")]
    [InlineData("RF185390")]
    [InlineData("123456789012345678901")]
    [InlineData("12-34")]
    [InlineData("12 34")]
    [InlineData("   ")]
    [InlineData("")]
    public void ES76_a_reference_that_is_not_1_to_20_digits_is_left_out(string reference)
    {
        // [SCENARIO] ES76: both elements; an empty one would be as wrong as a false one. The PDF still shows the reference.
        var invoice = Invoice(Si1Model() with { PaymentReference = reference });

        Assert.Empty(invoice.Descendants("PaymentRefId"));
        Assert.Empty(invoice.Descendants("PaymentReferenceNumber"));
    }

    [Theory]
    [InlineData("1", "1")]
    [InlineData("12345678901234567890", "12345678901234567890")]
    [InlineData(" 12345678901234567890  ", "12345678901234567890")]
    public void ES76a_a_reference_of_1_to_20_digits_is_written_in_both_places(string given, string reference)
    {
        // [SCENARIO] ES76a: PaymentReferenceNumber between InvoiceNumber and InvoiceDate; spaces at the ends do not count.
        var invoice = Invoice(Si1Model() with { PaymentReference = given });

        Assert.Equal(reference, At(invoice, "PaymentInfo/PaymentRefId"));
        var information = invoice.Element("InvoiceInformation")!;
        Assert.Equal(reference, At(information, "PaymentReferenceNumber"));
        Assert.Equal(["InvoiceNumber", "PaymentReferenceNumber", "InvoiceDate"], Names(information).SkipWhile(n => n != "InvoiceNumber").Take(3));
    }

    // ---- Decision 33: the fields ours did not have --------------------------------------------------------------------------------

    [Fact]
    public void ES76a_the_header_names_the_program()
    {
        // [SCENARIO] ES76a
        var header = Root(Si1Model()).Element("Header")!;

        Assert.Equal("NewDay", At(header, "AppId"));
        Assert.Equal(["FileId", "AppId", "Version"], Names(header).SkipWhile(n => n != "FileId").Take(3));
    }

    [Fact]
    public void ES76a_every_VAT_block_has_the_invoices_currency_and_no_line_has()
    {
        // [SCENARIO] ES76a: after VATSum, in the blocks of InvoiceSumGroup only.
        var invoice = Invoice(Si1Model() with
        {
            Currency = "SEK",
            Lines = [Si1Model().Lines[0], Si1Model().Lines[1] with { Vat = new EInvoiceVatCategory("O", 0m) }],
            VatBreakdown = [new EInvoiceVatBreakdown("S", 24m, 300.00m, 72.00m, null, null), new EInvoiceVatBreakdown("O", 0m, 50.00m, 0m, "VATEX-EU-O", null)],
            Totals = new EInvoiceTotals(350.00m, 0m, 0m, 350.00m, 72.00m, null, 422.00m, 0m, 0m, 422.00m),
        });

        var blocks = invoice.Element("InvoiceSumGroup")!.Elements("VAT").ToArray();
        Assert.Equal(2, blocks.Length);
        Assert.All(blocks, b =>
        {
            Assert.Equal("SEK", At(b, "Currency"));
            Assert.Equal(["VATSum", "Currency"], Names(b).SkipWhile(n => n != "VATSum").Take(2));
        });
        Assert.All(Items(invoice), i => Assert.Empty(i.Descendants("Currency")));
    }

    [Fact]
    public void ES76a_every_line_begins_with_its_number()
    {
        // [SCENARIO] ES76a: its place in the invoice, whatever the line's own id is.
        var items = Items(Invoice(Si1Model() with { Lines = [Si1Model().Lines[0] with { Id = "20" }, Si1Model().Lines[1] with { Id = "A-7" }] }));

        Assert.Equal(["1", "2"], items.Select(i => At(i, "RowNo")));
        Assert.All(items, i => Assert.Equal("RowNo", Names(i)[0]));
    }

    [Fact]
    public void ES76a_the_payment_description_says_what_is_paid()
    {
        // [SCENARIO] ES76a, ES72: PaymentId stays the bare number.
        Assert.Equal(("Arve SI-1", "SI-1"), Payment(Si1Model()));
        Assert.Equal(("Kreeditarve SC-1", "SC-1"), Payment(Sc1Model()));
        Assert.Equal(("Kreeditarve " + Text(100), Text(100)), Payment(Sc1Model() with { Number = Text(100) })); // not cut

        static (string?, string?) Payment(EInvoice model) => (At(Invoice(model), "PaymentInfo/PaymentDescription"), At(Invoice(model), "PaymentInfo/PaymentId"));
    }

    [Fact]
    public void ES72_a_credit_notes_payment_total_is_its_total_and_nothing_is_to_be_paid()
    {
        // [SCENARIO] ES72, decision 33
        var invoice = Invoice(Sc1Model());

        Assert.Equal(("-434.00", "0.00", "NO"), (At(invoice, "PaymentInfo/PaymentTotalSum"), At(invoice, "InvoiceSumGroup/TotalToPay"), At(invoice, "PaymentInfo/Payable")));
    }

    [Fact]
    public void Decision_31_a_credit_notes_quantities_have_the_sign_of_their_amounts()
    {
        // [SCENARIO] Decision 31, ES72, ES73: the second line goes the other way, so it adds to what the buyer owes. The price
        // stays positive, quantity times price is the sum on each line, and the model comes back as it was.
        var model = Sc1Model() with
        {
            Lines = [Sc1Model().Lines[0], Sc1Model().Lines[1] with { Quantity = -1m, NetAmount = -50.00m }],
            VatBreakdown = [new EInvoiceVatBreakdown("S", 24m, 250.00m, 60.00m, null, null)],
            Totals = new EInvoiceTotals(250.00m, 0m, 0m, 250.00m, 60.00m, null, 310.00m, 0m, 0m, 310.00m),
        };

        var items = Items(Invoice(model));

        Assert.Equal(
            [("-3", "100.00", "-300.00"), ("1", "50.00", "50.00")],
            items.Select(i => (At(i, "ItemDetailInfo/ItemAmount"), At(i, "ItemDetailInfo/ItemPrice"), At(i, "ItemSum"))));
        Assert.Equal([(3m, 300.00m), (-1m, -50.00m)], Format.Parse(Format.Serialize(model, Context)).Invoice!.Lines.Select(l => (l.Quantity, l.NetAmount)));
    }

    [Fact]
    public void ES73_a_credit_notes_quantity_is_read_with_the_sign_of_its_amount()
    {
        // [SCENARIO] ES73, whatever the sender wrote: our own file with the signs of its quantities turned round.
        var file = Encoding.UTF8.GetString(Format.Serialize(Sc1Model(), Context));
        var document = XDocument.Parse(file);
        var items = Items(document.Root!.Element("Invoice")!);
        items[0].Element("ItemDetailInfo")!.Element("ItemAmount")!.Value = "3";
        items[1].Element("ItemDetailInfo")!.Element("ItemAmount")!.Value = "-1";

        var parsed = Format.Parse(Encoding.UTF8.GetBytes(document.ToString()));

        Assert.Equal([(3m, 300.00m), (1m, 50.00m)], parsed.Invoice!.Lines.Select(l => (l.Quantity, l.NetAmount)));
    }

    [Fact]
    public void Decision_33_the_payees_bank_is_named_when_it_is_known()
    {
        // [SCENARIO] Decision 33, PayToBIC.
        Assert.Equal("LHVBEE22", At(Invoice(Si1Model()), "PaymentInfo/PayToBIC"));
        Assert.Empty(Invoice(Si1Model() with { PaymentAccounts = [Si1Model().PaymentAccounts[0] with { Bic = null }] }).Descendants("PayToBIC"));
    }

    // ---- Decision 32: refused ---------------------------------------------------------------------------------------------------------

    private static EInvoice WithBuyer(string? registration, string? vat = "EE100000001") => Si1Model() with { Buyer = Si1Model().Buyer with { RegistrationNumber = registration, VatNumber = vat } };

    private static EInvoice WithSeller(string? registration, string? vat = "EE123456780") => Si1Model() with { Seller = Si1Model().Seller with { RegistrationNumber = registration, VatNumber = vat } };

    private static EInvoice Credited(string number) => Sc1Model() with { PrecedingInvoice = new EInvoicePrecedingInvoice(number, null) };

    private static readonly Dictionary<string, (EInvoice Model, string Rule, string Field)> Broken = new(StringComparer.Ordinal)
    {
        ["buyer without a registration number"] = (WithBuyer(null), "E-ARVE-03", "invoice.buyer.registrationNumber"),
        ["buyer with a registration number of spaces only"] = (WithBuyer("   "), "E-ARVE-03", "invoice.buyer.registrationNumber"),
        ["buyer with neither number"] = (WithBuyer(null, null), "E-ARVE-03", "invoice.buyer.registrationNumber"),
        ["buyer's registration number of 16"] = (WithBuyer(Text(16)), "E-ARVE-04", "invoice.buyer.registrationNumber"),
        ["buyer's VAT number of 16"] = (WithBuyer("10000001", "EE" + new string('1', 14)), "E-ARVE-04", "invoice.buyer.vatNumber"),
        ["seller's registration number of 16"] = (WithSeller(Text(16)), "E-ARVE-04", "invoice.seller.registrationNumber"),
        ["seller's VAT number of 16"] = (WithSeller("12345678", "EE" + new string('1', 14)), "E-ARVE-04", "invoice.seller.vatNumber"),
        ["currency in small letters"] = (Si1Model() with { Currency = "eur" }, "E-ARVE-06", "invoice.currency"),
        ["currency of two letters"] = (Si1Model() with { Currency = "EU" }, "E-ARVE-06", "invoice.currency"),
        ["currency of four letters"] = (Si1Model() with { Currency = "EURO" }, "E-ARVE-06", "invoice.currency"),
        ["currency with a letter beyond Z"] = (Si1Model() with { Currency = "EÜR" }, "E-ARVE-06", "invoice.currency"),
        ["invoice number of 101"] = (Si1Model() with { Number = Text(101) }, "E-ARVE-07", "invoice.number"),
        ["credited invoice's number of 21"] = (Credited(Text(21)), "E-ARVE-07", "invoice.precedingInvoice.number"),
    };

    public static TheoryData<string> BrokenCases => [.. Broken.Keys];

    [Theory]
    [MemberData(nameof(BrokenCases))]
    public void ES74_what_decides_something_is_refused_when_it_is_wrong(string name)
    {
        // [SCENARIO] ES74: exactly that rule on its field.
        var (model, rule, field) = Broken[name];

        var error = Assert.Single(Format.Validate(model));

        Assert.Equal((EInvoiceErrors.BusinessRule, rule, field), (error.Code, error.Rule, error.Field));
    }

    [Fact]
    public void ES74_every_broken_rule_is_reported()
    {
        // [SCENARIO] ES74: one model that breaks three, and both parts of E-ARVE-07.
        var model = Credited(Text(21)) with { Number = Text(101), Currency = "eur", Buyer = Si1Model().Buyer with { RegistrationNumber = null } };

        Assert.Equal(
            [("E-ARVE-03", "invoice.buyer.registrationNumber"), ("E-ARVE-06", "invoice.currency"), ("E-ARVE-07", "invoice.number"), ("E-ARVE-07", "invoice.precedingInvoice.number")],
            Format.Validate(model).Select(e => (e.Rule!, e.Field!)).Order());
    }

    [Theory]
    [InlineData("SI-\u0100")] // the first character after U+00FF
    [InlineData("SI-\u015F")] // the one before Š
    [InlineData("SI-\u017F")] // the one after ž
    [InlineData("SI-\u20AC")]
    [InlineData("SI-" + Wide)]
    public void E_ARVE_07_an_invoice_number_the_payment_description_cannot_carry_is_refused(string number)
    {
        // [SCENARIO] E-ARVE-07 as the review of #1033 adds it: the number is written in PaymentDescription too, which takes only
        // the characters U+0020 to U+00FF and Š, š, Ž and ž. Written with the code.
        var error = Assert.Single(Format.Validate(Si1Model() with { Number = number }));

        Assert.Equal((EInvoiceErrors.BusinessRule, "E-ARVE-07", "invoice.number"), (error.Code, error.Rule, error.Field));
    }

    [Fact]
    public void E_ARVE_07_an_invoice_number_of_the_payment_descriptions_characters_is_taken()
    {
        // [SCENARIO] E-ARVE-07 as the review of #1033 adds it: both ends of the range, and the four letters beyond it.
        const string Number = "SI-1 \u00C4\u00FF\u0160\u0161\u017D\u017E";
        var model = Si1Model() with { Number = Number };

        Assert.Empty(Format.Validate(model));
        Assert.Equal("Arve " + Number, At(Invoice(model), "PaymentInfo/PaymentDescription"));
    }

    [Fact]
    public void ES75_numbers_are_measured_and_written_without_spaces()
    {
        // [SCENARIO] ES75 for registration and VAT numbers: 15 characters fit, spaces do not count and are not in the file.
        var model = WithBuyer("1000 0001", "EE 100 000 001 234 5") with { Number = Text(100) };
        model = model with { Seller = model.Seller with { RegistrationNumber = "123 456 789 012 345", VatNumber = "EE 123 456 780" } };
        Assert.Empty(Format.Validate(model));
        Assert.Empty(Format.Validate(Credited(Text(20))));

        var invoice = Invoice(model);

        Assert.Equal(("10000001", "123456789012345"), (invoice.Attribute("regNumber")?.Value, invoice.Attribute("sellerRegnumber")?.Value));
        Assert.Equal(("10000001", "EE1000000012345"), (At(invoice, "InvoiceParties/BuyerParty/RegNumber"), At(invoice, "InvoiceParties/BuyerParty/VATRegNumber")));
        Assert.Equal(("123456789012345", "EE123456780"), (At(invoice, "InvoiceParties/SellerParty/RegNumber"), At(invoice, "InvoiceParties/SellerParty/VATRegNumber")));
    }
}
