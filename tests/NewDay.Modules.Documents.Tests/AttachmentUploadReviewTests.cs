using System.Text;
using CsCheck;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Documents.Tests.DocumentsTestData;

namespace NewDay.Modules.Documents.Tests;

/// <summary>
/// Review of #371, spec docs/specs/file-upload.md FU4a (document type declarations; Unicode whitespace and extra U+FEFF
/// before <c>&lt;</c>), FU14 (format characters in uploaded names) and the name rules for reserved device names and
/// leading dots. No Docker.
/// </summary>
public sealed class AttachmentUploadReviewTests
{
    private const string Xml = "application/xml";
    private const string Csv = "text/csv";
    private const string Pdf = "application/pdf";

    private static readonly string X1 =
        """
        <?xml version="1.0" encoding="UTF-8"?>
        <Invoice xmlns="urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"><ID>A-1001</ID></Invoice>
        """;

    private const string C1 = "date;amount\n2026-11-05;10.00\n";

    private const string S1 = """<svg xmlns="http://www.w3.org/2000/svg"><script>alert(1)</script></svg>""";

    private const string H1 = "<!DOCTYPE html><html><body><script>alert(1)</script></body></html>";

    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);

    // --- FU4a: a document type declaration is refused ------------------------------------------------------------

    public static TheoryData<string, string> WithDoctype => new()
    {
        { "a DTD that defaults xmlns to XHTML", """<?xml version="1.0"?><!DOCTYPE doc [<!ATTLIST doc xmlns CDATA "http://www.w3.org/1999/xhtml">]><doc><script>alert(1)</script></doc>""" },
        { "a #FIXED xmlns of XHTML", """<!DOCTYPE x [<!ATTLIST x xmlns CDATA #FIXED "http://www.w3.org/1999/xhtml">]><x><script>alert(1)</script></x>""" },
        { "a DTD that defaults xmlns to SVG", """<!DOCTYPE doc [<!ATTLIST doc xmlns CDATA "http://www.w3.org/2000/svg">]><doc/>""" },
        { "an internal entity", """<!DOCTYPE doc [<!ENTITY ns "http://www.w3.org/1999/xhtml">]><doc a="&ns;"/>""" },
        { "entity expansion (billion laughs)", """<!DOCTYPE l [<!ENTITY a "aaaaaaaaaa"><!ENTITY b "&a;&a;&a;&a;&a;&a;&a;&a;&a;&a;">]><l>&b;</l>""" },
        { "an external DTD", """<?xml version="1.0"?><!DOCTYPE Invoice SYSTEM "http://example.com/x.dtd"><Invoice/>""" },
        { "a harmless-looking DOCTYPE on an invoice", """<!DOCTYPE Invoice><Invoice xmlns="urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"/>""" },
    };

    [Theory]
    [MemberData(nameof(WithDoctype))]
    public void FU4a_xml_with_a_document_type_declaration_has_no_type(string file, string xml) =>
        Assert.True(AttachmentUploads.Detect(Utf8(xml)) is null, $"{file}: got {AttachmentUploads.Detect(Utf8(xml))}");

    // --- FU4a: prefixes do not hide the start -------------------------------------------------------------------

    public static TheoryData<string> Prefixes => new() { "\u00A0", "\u2003", "\u3000", "\u2028", "\uFEFF\uFEFF", "\uFEFF\uFEFF\uFEFF", " \u00A0\t\uFEFF\n", "\u200B" };

    [Theory]
    [MemberData(nameof(Prefixes))]
    public void FU4a_svg_and_html_behind_unicode_whitespace_or_extra_byte_order_marks_have_no_type(string prefix)
    {
        Assert.Null(AttachmentUploads.Detect(Utf8(prefix + S1)));
        Assert.Null(AttachmentUploads.Detect(Utf8(prefix + H1)));
        Assert.Null(AttachmentUploads.Detect(Utf8(prefix + "<p>Pay to <b>DE89</p>")));
    }

    [Theory]
    [MemberData(nameof(Prefixes))]
    public void FU4a_an_invoice_behind_such_a_prefix_is_still_xml_and_csv_still_csv(string prefix)
    {
        Assert.Equal(Xml, AttachmentUploads.Detect(Utf8(prefix + X1)));
        Assert.Equal(Csv, AttachmentUploads.Detect(Utf8(prefix + C1)));
    }

    [Fact]
    public void FU4a_a_byte_order_mark_then_more_marks_and_blanks_before_svg_has_no_type() =>
        Assert.Null(AttachmentUploads.Detect([0xEF, 0xBB, 0xBF, .. Utf8("\uFEFF \u00A0" + S1)]));

    [Fact]
    public void Detection_never_throws_for_an_encoding_the_bytes_are_not() =>
        Assert.Null(AttachmentUploads.Detect(Utf8("""<?xml version="1.0" encoding="UTF-16"?><a/>""")));

    private static readonly Gen<string> Blank = Gen.OneOf(
        Gen.Const(" "), Gen.Const("\t"), Gen.Const("\n"), Gen.Const("\r"), Gen.Const("\u00A0"), Gen.Const("\u1680"), Gen.Const("\u2000"),
        Gen.Const("\u2003"), Gen.Const("\u2028"), Gen.Const("\u2029"), Gen.Const("\u202F"), Gen.Const("\u205F"), Gen.Const("\u3000"), Gen.Const("\uFEFF"));

    [Fact]
    public void Invariant_no_prefix_of_whitespace_and_byte_order_marks_makes_html_or_svg_pass() =>
        Gen.Select(
                Blank.Array[0, 6],
                Gen.OneOf(Gen.Const("<svg"), Gen.Const("<SVG"), Gen.Const("<html"), Gen.Const("<!DOCTYPE html"), Gen.Const("<?xml version=\"1.0\"?><svg")),
                Gen.Bool,
                Gen.String[Gen.Char.AlphaNumeric, 0, 40])
            .Sample((prefix, start, bom, rest) =>
            {
                var text = string.Concat(prefix) + start + " xmlns=\"http://www.w3.org/2000/svg\">" + rest + "</svg>";
                byte[] bytes = bom ? [0xEF, 0xBB, 0xBF, .. Utf8(text)] : Utf8(text);

                Assert.Null(AttachmentUploads.Detect(bytes));
            });

    // --- FU14: format characters in an uploaded file's name -------------------------------------------------------

    private static AddAttachment Add(string fileName, AttachmentSource source) =>
        new(Id(), InvoiceRecord("SI-1"), new string('c', 64), 10, fileName, Pdf, source);

    [Theory]
    [InlineData("invoice\u202Efdp.pdf")]
    [InlineData("a\u200Bb.pdf")]
    [InlineData("\uFEFFa.pdf")]
    [InlineData("a\u2066b.pdf")]
    public void FU14_an_upload_named_with_a_format_character_is_refused(string fileName) =>
        WithCompany().GivenExecuted(V1Invoice())
            .When(Add(fileName, AttachmentSource.Upload))
            .ThenRefused(DocumentErrors.AttachmentFileNameInvalid, "fileName");

    [Theory]
    [InlineData("invoice\u202Efdp.pdf")]
    [InlineData("a\u200Bb.pdf")]
    [InlineData("\uFEFFa.pdf")]
    public void FU14_an_import_with_the_same_name_is_linked_as_before(string fileName)
    {
        var result = WithCompany().GivenExecuted(V1Invoice()).When(Add(fileName, AttachmentSource.Import));

        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
    }

    // --- Names: device names and leading dots ------------------------------------------------------------------------

    [Theory]
    [InlineData("CON.pdf", Pdf, "upload-CON.pdf")]
    [InlineData("nul", "image/png", "upload-nul.png")]
    [InlineData("com1.tar.pdf", Pdf, "upload-com1.tar.pdf")]
    [InlineData("LPT9 .pdf", Pdf, "upload-LPT9 .pdf")]
    [InlineData(".pdf", Pdf, "upload.pdf")]
    [InlineData(".htaccess", Pdf, "upload.htaccess.pdf")]
    [InlineData("console.pdf", Pdf, "console.pdf")]
    [InlineData("connect", Pdf, "connect.pdf")]
    public void A_device_name_or_a_leading_dot_gets_a_prefix(string declared, string mediaType, string expected)
    {
        var name = AttachmentUploads.FileName(declared, mediaType);

        Assert.Equal(expected, name);
        Assert.Equal(name, AttachmentUploads.FileName(name, mediaType));
    }

    [Fact]
    public void A_long_device_name_is_cut_to_255_keeping_its_prefix_and_extension()
    {
        var name = AttachmentUploads.FileName("CON." + new string('a', 300) + ".pdf", Pdf);

        Assert.Equal(255, name.Length);
        Assert.StartsWith("upload-CON.", name, StringComparison.Ordinal);
        Assert.EndsWith(".pdf", name, StringComparison.Ordinal);
    }
}
