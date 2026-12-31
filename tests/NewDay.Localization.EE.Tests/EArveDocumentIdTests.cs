using System.Text;
using System.Xml.Linq;
using CsCheck;
using NewDay.Kernel;
using NewDay.Modules.EInvoicing;
using static NewDay.Localization.EE.Tests.EArveFixtures;

namespace NewDay.Localization.EE.Tests;

/// <summary>
/// Spec e-invoice-channel-seams, decisions 27 and 28 (ES61 and ES63 in the format): <c>Invoice/@invoiceId</c> is the channel's
/// id when it gave one, and <c>Header/Test</c> says whether the file is a test. Nothing else in the file changes.
/// </summary>
public sealed class EArveDocumentIdTests
{
    private static readonly EArveFormat Format = EArveFormat.Instance;

    private static readonly EInvoiceSerializeContext Context = new("F1", new DateOnly(2026, 11, 5));

    private static XElement Root(EInvoice model, EInvoiceSerializeContext context) =>
        XDocument.Parse(new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(Format.Serialize(model, context))).Root!;

    private static string Flat(XElement root) => root.ToString(SaveOptions.DisableFormatting);

    private static EInvoice Model(bool credit) => credit ? Sc1Model() : Si1Model();

    [Theory]
    [InlineData(false, "SI-1", "Arve SI-1")]
    [InlineData(true, "SC-1", "Kreeditarve SC-1")]
    public void ES61_the_channels_id_is_the_invoiceId_and_the_number_stays_everywhere_else(bool credit, string number, string description)
    {
        // [SCENARIO] ES61
        var invoice = Root(Model(credit), Context with { DocumentId = "X-" + number }).Element("Invoice")!;

        Assert.Equal(
            ("X-" + number, number, number, description),
            (invoice.Attribute("invoiceId")?.Value, invoice.Element("InvoiceInformation")?.Element("InvoiceNumber")?.Value,
             invoice.Element("PaymentInfo")?.Element("PaymentId")?.Value, invoice.Element("PaymentInfo")?.Element("PaymentDescription")?.Value));
    }

    [Theory]
    [InlineData(true, "YES")]
    [InlineData(false, "NO")]
    [InlineData(null, null)]
    public void ES63_the_header_says_whether_the_file_is_a_test_in_its_first_element(bool? test, string? expected)
    {
        // [SCENARIO] ES63: test, live, local. The schema's sequence has Test before Date.
        var header = Root(Si1Model(), Context with { Test = test }).Element("Header")!;

        string[] rest = ["Date", "FileId", "AppId", "Version"];
        Assert.Equal(expected is null ? rest : ["Test", .. rest], header.Elements().Select(e => e.Name.LocalName));
        Assert.Equal(expected, header.Element("Test")?.Value);
    }

    [Fact]
    public void Decision_27_and_28_the_id_and_the_mark_change_nothing_else_and_the_file_reads_back_the_same()
    {
        // [INVARIANT] For any id, also one with characters XML escapes, the file differs from the one without it in invoiceId and
        // Test only, two serializations are identical, and Parse gives the same invoice, with its number and not the id.
        var id = Gen.OneOf(Gen.Char[' ', '~'], Gen.Char["&<>\"'õŠ€"]).Array[1, 40].Select(c => new string(c)).Where(s => s == s.Trim());
        Gen.Select(id, Gen.OneOf<bool?>(true, false, null), Gen.Bool).Sample(
            (documentId, test, credit) =>
            {
                var context = Context with { DocumentId = documentId, Test = test };
                var bytes = Format.Serialize(Model(credit), context);
                Assert.Equal(bytes, Format.Serialize(Model(credit), context));

                var root = Root(Model(credit), context);
                var attribute = root.Element("Invoice")!.Attribute("invoiceId")!;
                Assert.Equal(documentId, attribute.Value);
                Assert.Equal(test switch { true => "YES", false => "NO", null => null }, root.Element("Header")!.Element("Test")?.Value);
                attribute.Value = Model(credit).Number;
                root.Element("Header")!.Element("Test")?.Remove();
                Assert.Equal(Flat(Root(Model(credit), Context)), Flat(root));

                var parsed = Format.Parse(bytes);
                Assert.Empty(parsed.Problems);
                Assert.Equal(KernelJson.Canonical(Format.Parse(Format.Serialize(Model(credit), Context)).Invoice), KernelJson.Canonical(parsed.Invoice));
            },
            iter: 200);
    }

    [Fact]
    public void ES80_a_file_with_an_id_and_the_mark_is_valid_against_the_official_schema()
    {
        // [SCENARIO] ES80 for decisions 27 and 28, when NEWDAY_EARVE_XSD names a local copy.
        var schemas = EArveSchema.Official();

        foreach (var test in new[] { true, false })
        {
            var context = Context with { DocumentId = "X-1", Test = test };
            Assert.Empty(EArveSchema.Problems(schemas, Format.Serialize(Si1Model(), context)));
            Assert.Empty(EArveSchema.Problems(schemas, Format.Serialize(Sc1Model(), context)));
        }
    }
}
