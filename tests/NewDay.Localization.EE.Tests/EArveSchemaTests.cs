using System.Text;
using NewDay.Modules.EInvoicing;
using static NewDay.Localization.EE.Tests.EArveFixtures;

namespace NewDay.Localization.EE.Tests;

/// <summary>
/// Spec e-invoice-channel-seams ES80 (#339): the whole e-arve file we write is valid against the official e-arve 1.2
/// schema, not only its <c>VAT</c> elements: SI-1 and SC-1, outside-scope and mixed invoices and credit notes, D1's model
/// (full addresses), one-line addresses, which decision 25 leaves out of the file, and an invoice and a credit note at
/// ES76's limits (the review of #1033). The schema is the pinned copy of
/// <see cref="EArveSchema"/>; without <c>NEWDAY_EARVE_XSD</c> these tests are skipped, unless <c>NEWDAY_REQUIRE_SCHEMAS=1</c>.
/// </summary>
public sealed class EArveSchemaTests
{
    private static readonly EArveFormat Format = EArveFormat.Instance;

    private static readonly EInvoiceSerializeContext Context = new("F1", new DateOnly(2026, 11, 5));

    private static readonly EInvoicePaymentAccount SecondAccount = new("FI2112345600000785", null, null);

    private static EInvoiceLine L(string id, string name, decimal net, string code, decimal rate) => new(id, name, 1m, "C62", net, net, new EInvoiceVatCategory(code, rate));

    /// <summary>One line outside the scope, 10.00 (as EArveTests' N68a model).</summary>
    private static EInvoice OutsideScope() => Si1Model() with
    {
        Lines = [L("1", "Consulting for a Norwegian firm", 10.00m, "O", 0m)],
        VatBreakdown = [new EInvoiceVatBreakdown("O", 0m, 10.00m, 0m, "VATEX-EU-O", null)],
        Totals = new EInvoiceTotals(10.00m, 0m, 0m, 10.00m, 0m, null, 10.00m, 0m, 0m, 10.00m),
    };

    /// <summary>S 24% twice, S 9%, exempt, export, zero-rated and outside scope (as EArveTests' N68 model).</summary>
    private static EInvoice Mixed() => Si1Model() with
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

    /// <summary>A model as the credit note of an invoice SI-9: no due date or reference, the seller's accounts kept (decision 30).</summary>
    private static EInvoice Credited(EInvoice invoice) => invoice with
    {
        Kind = EInvoiceKind.CreditNote,
        Number = "SC-9",
        DueDate = null,
        PaymentReference = null,
        PrecedingInvoice = new EInvoicePrecedingInvoice("SI-9", null),
    };

    /// <summary>
    /// ES76 at the file's limits (the review of #1033): names, an address, a description and a note longer than the file takes,
    /// a quantity of five decimals and a price of six, a reference that is not 1 to 20 digits, and a number of 100 characters.
    /// Rounded to four decimals, 2.99995 and 100.000049 are 3 and 100, so the line's sum and the totals still agree.
    /// </summary>
    private static EInvoice AtTheLimits(EInvoice invoice) => invoice with
    {
        Number = invoice.Number + "-" + new string('9', 99 - invoice.Number.Length),
        PaymentReference = "RF18 5390 0754 7034",
        Seller = invoice.Seller with { Name = new string('S', 101), Address = new EInvoiceAddress(new string('s', 101), new string('t', 101), "10117-10117", "EE") },
        Buyer = invoice.Buyer with { Name = new string('B', 101) },
        Lines = [invoice.Lines[0] with { ItemName = new string('d', 501), Quantity = 2.99995m, NetPrice = 100.000049m }, .. invoice.Lines.Skip(1)],
        Notes = [new string('n', 501)],
    };

    /// <summary>The models whose files ES80 checks, by name.</summary>
    private static readonly Dictionary<string, Func<EInvoice>> Models = new(StringComparer.Ordinal)
    {
        ["SI-1"] = Si1Model,
        ["SC-1"] = Sc1Model,
        ["outside scope"] = OutsideScope,
        ["outside scope, credit note"] = () => Credited(OutsideScope()),
        ["mixed"] = Mixed,
        ["mixed, credit note"] = () => Credited(Mixed()),
        ["D1, full addresses"] = D1Model,

        // Decision 25: a line without a city, and a city and post code without a street, are both left out of the file.
        ["one-line addresses"] = () => Si1Model() with
        {
            Seller = Si1Model().Seller with { Address = new EInvoiceAddress("Narva mnt 5, 10117 Tallinn", null, "10117", "EE") },
            Buyer = Si1Model().Buyer with { Address = new EInvoiceAddress(null, "Tartu", "50090", "FI") },
        },

        // Decision 30 with ES70's shape: a credit note with full addresses and two accounts, one without a BIC.
        ["SC-1, full addresses and two accounts"] = () => Sc1Model() with
        {
            Seller = Sc1Model().Seller with { Address = new EInvoiceAddress("Narva mnt 5", "Tallinn", "10117", "EE") },
            Buyer = Sc1Model().Buyer with { Address = new EInvoiceAddress("Tartu mnt 1", "Tallinn", null, "EE") },
            PaymentAccounts = [.. Sc1Model().PaymentAccounts, SecondAccount],
        },

        // ES76 (the review of #1033): what the file cuts, rounds and leaves out is still a valid file.
        ["ES76, at the limits"] = () => AtTheLimits(Si1Model()),
        ["ES76, at the limits, credit note"] = () => AtTheLimits(Sc1Model()),
    };

    public static TheoryData<string> Files => [.. Models.Keys];

    [Theory]
    [MemberData(nameof(Files))]
    public void ES80_the_whole_file_is_valid_against_the_official_e_arve_schema(string name)
    {
        // [SCENARIO] ES80: no problem anywhere in the file (errors and warnings), not only inside VAT; the model itself is
        // one e-arve accepts, so a refusal cannot stand in for a valid file.
        var schemas = EArveSchema.Official();
        var model = Models[name]();
        Assert.Empty(Format.Validate(model));

        var file = Format.Serialize(model, Context);

        var problems = EArveSchema.Problems(schemas, file);
        Assert.True(problems.Count == 0, $"{name}:{Environment.NewLine}{string.Join(Environment.NewLine, problems)}{Environment.NewLine}{Encoding.UTF8.GetString(file)}");
    }

    [Fact]
    public void ES80_a_schema_whose_SHA_256_is_not_the_pinned_one_is_refused()
    {
        // [SCENARIO] ES80 / #339: the test pins the published file; any other bytes (here a valid but different schema)
        // fail the run instead of validating against something else.
        var other = Encoding.UTF8.GetBytes("""<?xml version="1.0"?><xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"><xs:element name="E_Invoice"/></xs:schema>""");

        var error = Assert.Throws<InvalidDataException>(() => EArveSchema.Load(other));

        Assert.Contains(EArveSchema.Sha256, error.Message, StringComparison.Ordinal);
        Assert.Equal(64, EArveSchema.Sha256.Length);
    }
}
