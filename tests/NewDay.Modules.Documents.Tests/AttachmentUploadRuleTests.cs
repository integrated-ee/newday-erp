using System.Globalization;
using System.Text;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Banking;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Documents.Tests.DocumentsTestData;

namespace NewDay.Modules.Documents.Tests;

/// <summary>
/// Spec docs/specs/file-upload.md (#371), the pure rules behind the upload route and <c>attachment.add</c>: the media
/// type decided from the bytes (FU4, FU5; HTML and SVG refused), the cleaned file name (FU6), the allow-list of
/// <c>attachment.add</c> for uploads (FU11) and attachments on purchase documents and vendors (FU16). No Docker.
/// </summary>
public sealed class AttachmentUploadRuleTests
{
    private const string Pdf = "application/pdf";
    private const string Png = "image/png";
    private const string Jpeg = "image/jpeg";
    private const string Tiff = "image/tiff";
    private const string Xml = "application/xml";
    private const string Csv = "text/csv";

    private static readonly string[] Allowed = [Pdf, Png, Jpeg, Tiff, Xml, Csv];

    private static readonly Dictionary<string, string[]> Extensions = new(StringComparer.Ordinal)
    {
        [Pdf] = [".pdf"],
        [Png] = [".png"],
        [Jpeg] = [".jpg", ".jpeg"],
        [Tiff] = [".tif", ".tiff"],
        [Xml] = [".xml"],
        [Csv] = [".csv", ".txt"],
    };

    // --- the files of the spec's test data -------------------------------------------------------------

    private static byte[] Ascii(string text) => Encoding.ASCII.GetBytes(text);

    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);

    private static byte[] Bytes(params int[] values) => [.. values.Select(v => (byte)v)];

    private static readonly byte[] P1 = Ascii("%PDF-1.7\n1 0 obj\n<< >>\nstream\nInvoice A-1001\nendstream\n%%EOF\n");

    private static readonly byte[] G1 = [.. Bytes(0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13), .. Ascii("IHDR"), .. new byte[17]];

    private static readonly byte[] J1 = [.. Bytes(0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10), .. Ascii("JFIF\0"), .. new byte[16]];

    private static readonly byte[] T1Intel = [.. Ascii("II"), .. Bytes(0x2A, 0x00, 0x08, 0, 0, 0), .. new byte[16]];

    private static readonly byte[] T1Motorola = [.. Ascii("MM"), .. Bytes(0x00, 0x2A, 0, 0, 0, 0x08), .. new byte[16]];

    private static readonly byte[] X1 = Utf8(
        """
        <?xml version="1.0" encoding="UTF-8"?>
        <Invoice xmlns="urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"><ID>A-1001</ID></Invoice>
        """);

    private static readonly byte[] C1 = Ascii("date;amount\n2026-11-05;10.00\n");

    private static readonly byte[] Z1 = [.. Bytes(0x50, 0x4B, 0x03, 0x04, 0x14, 0, 0, 0), .. new byte[30]];

    private static readonly byte[] E1 = [.. Ascii("MZ"), .. Bytes(0x90, 0x00, 0x03), .. new byte[59]];

    private static readonly byte[] S1 = Utf8("""<svg xmlns="http://www.w3.org/2000/svg"><script>alert(1)</script></svg>""");

    private static readonly byte[] H1 = Utf8("<!DOCTYPE html><html><body><script>alert(1)</script></body></html>");

    private static readonly byte[] H2 = Utf8("""<html xmlns="http://www.w3.org/1999/xhtml"><body/></html>""");

    public static TheoryData<string, byte[], string> AllowedFiles => new()
    {
        { "P1 (PDF)", P1, Pdf },
        { "G1 (PNG)", G1, Png },
        { "J1 (JPEG)", J1, Jpeg },
        { "T1 (TIFF, Intel order)", T1Intel, Tiff },
        { "T1 (TIFF, Motorola order)", T1Motorola, Tiff },
        { "X1 (UBL invoice)", X1, Xml },
        { "X1 with a byte-order mark and leading blanks", [.. Bytes(0xEF, 0xBB, 0xBF), .. Ascii("  \n"), .. X1], Xml },
        { "C1 (CSV)", C1, Csv },
    };

    public static TheoryData<string, byte[]> RefusedFiles => new()
    {
        { "Z1 (ZIP, also every .docx and .xlsx)", Z1 },
        { "E1 (executable)", E1 },
        { "S1 (SVG with a script)", S1 },
        { "S1 behind an XML declaration and a byte-order mark", [.. Bytes(0xEF, 0xBB, 0xBF), .. Utf8("<?xml version=\"1.0\"?>\n"), .. S1] },
        { "SVG with a prefixed root", Utf8("""<s:svg xmlns:s="http://www.w3.org/2000/svg"/>""") },
        { "H1 (HTML that is not XML)", H1 },
        { "H2 (XHTML that is well-formed XML)", H2 },
        { "an HTML fragment that is not XML", Utf8("  <p>Pay to <b>DE89 3704 0044 0532 0130 00</p>") },
        { "XML that carries XHTML script below its root", Utf8("""<doc><x:script xmlns:x="http://www.w3.org/1999/xhtml">alert(1)</x:script></doc>""") },
        { "XML that carries SVG below its root", Utf8("""<doc><svg xmlns="http://www.w3.org/2000/svg"/></doc>""") },
        { "empty", [] },
    };

    // --- FU4, FU5: the media type from the bytes ---------------------------------------------------------

    [Theory]
    [MemberData(nameof(AllowedFiles))]
    public void FU5_an_allowed_file_gets_its_media_type_from_its_bytes(string file, byte[] content, string expected) =>
        Assert.True(AttachmentUploads.Detect(content) == expected, $"{file}: expected {expected}, got {AttachmentUploads.Detect(content) ?? "null"}");

    [Theory]
    [MemberData(nameof(RefusedFiles))]
    public void FU4_archives_executables_html_svg_and_empty_files_have_no_allowed_type(string file, byte[] content) =>
        Assert.True(AttachmentUploads.Detect(content) is null, $"{file}: expected no type, got {AttachmentUploads.Detect(content)}");

    [Fact]
    public void FU4_the_declared_type_and_the_name_play_no_part_a_pdf_is_a_pdf_and_a_zip_named_pdf_is_not()
    {
        // [SCENARIO] FU1, FU4: Detect sees only bytes; the route never passes it the declared type or the name.
        Assert.Equal(Pdf, AttachmentUploads.Detect(P1));
        Assert.Null(AttachmentUploads.Detect(Z1));
    }

    [Fact]
    public void FU4_the_limit_is_the_length_attachment_add_accepts() =>
        Assert.Equal(52_428_800L, AttachmentUploads.MaxBytes);

    // --- FU6: file names -------------------------------------------------------------------------------

    [Theory]
    [InlineData("invoice-a-1001.pdf", Pdf, "invoice-a-1001.pdf")]
    [InlineData("../../etc/in\u202Evoice.pdf", Pdf, "invoice.pdf")]
    [InlineData("C:\\scans\\a.pdf", Pdf, "a.pdf")]
    [InlineData("a\u0000b.pdf", Pdf, "ab.pdf")]
    [InlineData("a..b.pdf", Pdf, "a.b.pdf")]
    [InlineData("   ", Pdf, "upload.pdf")]
    [InlineData("", Pdf, "upload.pdf")]
    [InlineData("report.html", Pdf, "report.html.pdf")]
    [InlineData("invoice.PDF", Pdf, "invoice.PDF")]
    [InlineData("scan", Png, "scan.png")]
    [InlineData("scan.jpg", Png, "scan.jpg.png")]
    [InlineData("photo.JPG", Jpeg, "photo.JPG")]
    [InlineData("photo.jpeg", Jpeg, "photo.jpeg")]
    [InlineData("fax.tif", Tiff, "fax.tif")]
    [InlineData("fax.TIFF", Tiff, "fax.TIFF")]
    [InlineData("e-invoice.xml", Xml, "e-invoice.xml")]
    [InlineData("e-invoice.svg", Xml, "e-invoice.svg.xml")]
    [InlineData("rows.txt", Csv, "rows.txt")]
    [InlineData("rows.csv", Csv, "rows.csv")]
    [InlineData("Ülevaade õhtu.pdf", Pdf, "Ülevaade õhtu.pdf")]
    public void FU6_the_name_is_cleaned_and_ends_with_an_extension_of_the_detected_type(string declared, string mediaType, string expected) =>
        Assert.Equal(expected, AttachmentUploads.FileName(declared, mediaType));

    [Fact]
    public void FU6_no_name_at_all_is_upload_with_the_types_extension()
    {
        Assert.Equal("upload.pdf", AttachmentUploads.FileName(null, Pdf));
        Assert.Equal("upload.png", AttachmentUploads.FileName(null, Png));
    }

    [Theory]
    [InlineData(".pdf", Pdf)]
    [InlineData(".html", Pdf)]
    public void FU6_a_name_of_300_characters_is_cut_to_255_keeping_the_extension(string extension, string mediaType)
    {
        var name = AttachmentUploads.FileName(new string('a', 300) + extension, mediaType);

        Assert.Equal(255, name.Length);
        Assert.EndsWith(".pdf", name, StringComparison.Ordinal);
        Assert.StartsWith("aaaa", name, StringComparison.Ordinal);
    }

    // --- FU11: attachment.add refuses other media types for uploads ----------------------------------------

    private static readonly byte[] Content = Encoding.UTF8.GetBytes("%PDF-1.7 the vendor's invoice A-1001");

    private static AddAttachment Add(string record, string mediaType = Pdf, string fileName = "invoice.pdf", AttachmentSource source = AttachmentSource.Upload, byte[]? content = null) =>
        new(Id(), record, Sha256(content ?? Content), (content ?? Content).Length, fileName, mediaType, source);

    private static string PurchaseInvoiceRecord(string number) => $"purchasing.invoice/{Company.Value:D}:{number}";

    private static string PurchaseCreditMemoRecord(string number) => $"purchasing.credit-memo/{Company.Value:D}:{number}";

    private static string VendorRecord(Guid vendor) => $"purchasing.vendor/{Company.Value:D}:{vendor:D}";

    [Theory]
    [InlineData("text/html")]
    [InlineData("image/svg+xml")]
    [InlineData("application/xhtml+xml")]
    [InlineData("application/zip")]
    [InlineData("application/octet-stream")]
    [InlineData("application/x-msdownload")]
    public void FU11_an_upload_of_a_media_type_outside_the_allowed_list_is_refused(string mediaType) =>
        WithCompany().GivenExecuted(V1Invoice())
            .When(Add(InvoiceRecord("SI-1"), mediaType, "x.html"))
            .ThenRefused("attachment.media-type-not-allowed", "mediaType");

    [Theory]
    [InlineData(Pdf)]
    [InlineData(Png)]
    [InlineData(Jpeg)]
    [InlineData(Tiff)]
    [InlineData(Xml)]
    [InlineData(Csv)]
    public void FU11_an_upload_of_each_allowed_media_type_is_linked(string mediaType)
    {
        // Simulate equals commit is checked by the scenario.
        var command = Add(InvoiceRecord("SI-1"), mediaType);
        var result = WithCompany().GivenExecuted(V1Invoice()).When(command);

        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        var added = Assert.IsType<AttachmentAdded>(Assert.Single(result.Executed.Events).Event);
        Assert.Equal(mediaType, added.MediaType);
    }

    [Fact]
    public void FU11_other_sources_keep_their_rules_in_this_change()
    {
        // [SCENARIO] FU11 / FU12: only `upload` gets the allow-list; an import of an old HTML file is still linked (it is
        // served as application/octet-stream, as an attachment).
        var result = WithCompany().GivenExecuted(V1Invoice()).When(Add(InvoiceRecord("SI-1"), "text/html", "x.html", AttachmentSource.Import));

        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
    }

    // --- FU16: purchase documents and vendors carry attachments ------------------------------------------------

    /// <summary>
    /// FU16's givens: the company with the purchasing module, vendor <paramref name="vendor"/>, its invoice PI-1 and the
    /// credit memo PC-1 of that invoice. Since #407 <c>attachment.add</c> links a file only to a record that exists.
    /// </summary>
    private static Scenario WithPurchases(Guid vendor) =>
        Scenario.For([new FinanceModule(), new SalesModule(), new PurchasingModule(), new PaymentsModule(), new BankModule(), new DocumentsModule(), new EuLocalizationModule(), new EstonianLocalizationModule()])
            .GivenExecutedAs(TestContexts.SignedInNow, [
                NewCompany(), ApplyPack(), NewCustomer(), .. SellerSetup(),
                new CreateVendor(Id(), vendor, "Paberipood OÜ", EstonianPostingGroups.Domestic, 14, VatTreatment: PartyVatTreatment.Domestic),
                new PostPurchaseInvoice(Id(), vendor, "A-1", Nov5, Nov5, [new PurchaseLine("Paper", 1m, 100.00m, EstonianAccounts.Purchases, EstonianTaxCategories.Standard)]),
                new PostPurchaseCreditMemo(Id(), "PI-1", Nov6)]);

    [Fact]
    public void FU16_a_purchase_invoice_a_purchase_credit_memo_and_a_vendor_each_get_the_attachment_on_their_own_stream()
    {
        var vendor = new Guid("00000000-0000-4000-8000-0000000000f1");
        foreach (var record in new[] { PurchaseInvoiceRecord("PI-1"), PurchaseCreditMemoRecord("PC-1"), VendorRecord(vendor) })
        {
            var command = Add(record);

            WithPurchases(vendor).When(command).ThenEventsIn(
                DocumentStreams.Attachments(Company, record),
                new AttachmentAdded(command.CommandId, record, command.Sha256, command.Length, "invoice.pdf", Pdf, AttachmentSource.Upload, RetentionClasses.SourceDocument, TestContexts.Default.Actor.Id));
        }
    }

    // --- Invariants ----------------------------------------------------------------------------------------

    private static readonly Gen<string> AnyName = Gen.OneOf(
        Gen.String,
        Gen.String[0, 400],
        Gen.Select(Gen.String[Gen.Char.AlphaNumeric, 0, 300], Gen.OneOf(Gen.Const(".pdf"), Gen.Const(".PDF"), Gen.Const(".html"), Gen.Const(".svg"), Gen.Const(""), Gen.Const(".tar.gz")), (a, b) => a + b),
        Gen.Select(Gen.OneOf(Gen.Const("../"), Gen.Const("..\\"), Gen.Const("C:\\x\\"), Gen.Const("/etc/"), Gen.Const("\u202E"), Gen.Const("\u0000"), Gen.Const("\u200B"), Gen.Const("..")).Array[0, 8], Gen.String[0, 40], (parts, tail) => string.Concat(parts) + tail));

    private static bool Bad(char c) => char.IsControl(c) || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.Format;

    [Fact]
    public void Invariant_a_cleaned_name_is_safe_ends_with_an_extension_of_its_type_and_cleaning_it_again_changes_nothing() =>
        Gen.Select(AnyName, Gen.Int[0, Allowed.Length - 1].Select(i => Allowed[i])).Sample((declared, mediaType) =>
        {
            var name = AttachmentUploads.FileName(declared, mediaType);

            Assert.InRange(name.Length, 1, 255);
            Assert.DoesNotContain('/', name);
            Assert.DoesNotContain('\\', name);
            Assert.DoesNotContain("..", name, StringComparison.Ordinal);
            Assert.False(name.Any(Bad), $"'{declared}' → '{name}' keeps a control or format character");
            Assert.True(Extensions[mediaType].Any(e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase)), $"'{name}' does not end with an extension of {mediaType}");
            Assert.Equal(name, AttachmentUploads.FileName(name, mediaType));
        });

    [Fact]
    public void Invariant_attachment_add_accepts_every_cleaned_name()
    {
        // [SCENARIO] FU6: whatever a browser sends as the name, the route's answer can be linked as it is.
        // Since #407 a file is linked only to a record that exists: every sample goes to the posted SI-1, each with its
        // own content (a record takes a content once, attachment.duplicate).
        var kernel = NewKernel(null, V1Invoice());
        var sample = 0;
        Gen.Select(AnyName, Gen.Int[0, Allowed.Length - 1].Select(i => Allowed[i])).Sample(
            (declared, mediaType) =>
            {
                var name = AttachmentUploads.FileName(declared, mediaType);
                var content = Ascii("FU6 sample " + Interlocked.Increment(ref sample).ToString(CultureInfo.InvariantCulture));
                var result = Run(kernel, Add(InvoiceRecord("SI-1"), mediaType, name, content: content));

                Assert.True(result.Committed, $"'{declared}' → '{name}': {Json(result.Errors)}");
            },
            iter: 200,
            threads: 1);
    }

    [Fact]
    public void Invariant_detection_is_total_and_closed_over_the_allowed_types() =>
        Gen.Byte.Array[0, 600].Sample(bytes =>
        {
            var type = AttachmentUploads.Detect(bytes);

            Assert.True(type is null || Allowed.Contains(type), $"Detect gave {type}");
        });

    [Fact]
    public void Invariant_nothing_that_starts_like_html_or_svg_gets_a_type() =>
        Gen.Select(
                Gen.OneOf(Gen.Const("<svg"), Gen.Const("<html"), Gen.Const("<!DOCTYPE html"), Gen.Const("<SVG"), Gen.Const("<HTML"), Gen.Const("\uFEFF  <svg"), Gen.Const("<?xml version=\"1.0\"?><svg")),
                Gen.String[Gen.Char.AlphaNumeric, 0, 80])
            .Sample((start, rest) =>
            {
                var bytes = Encoding.UTF8.GetBytes(start + " xmlns=\"http://www.w3.org/2000/svg\">" + rest + "</svg>");

                Assert.Null(AttachmentUploads.Detect(bytes));
            });
}
