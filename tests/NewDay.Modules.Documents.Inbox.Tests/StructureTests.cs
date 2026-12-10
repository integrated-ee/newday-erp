using System.Text;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Banking;
using NewDay.Modules.EInvoicing;
using static NewDay.Modules.Documents.Inbox.Tests.InboxTestData;

namespace NewDay.Modules.Documents.Inbox.Tests;

/// <summary>Spec section 6 (IN40-IN42, IN44): sorting by structure, media types from bytes, cleaned names, no text members.</summary>
public sealed class StructureTests
{
    private static InboxClassifiers Installed() => InboxClassifiers.Of(ClassifyingModules());

    [Fact]
    public void IN40_a_ubl_invoice_is_an_e_invoice_of_the_peppol_format()
    {
        // [SCENARIO] IN40
        Assert.Equal(new InboundClassification(InboundKinds.EInvoice, PeppolBisBillingFormat.FormatCode), Installed().Classify(U1));
    }

    [Fact]
    public void IN40_an_e_arve_is_an_e_invoice_of_its_format()
    {
        Assert.Equal(new InboundClassification(InboundKinds.EInvoice, EArveFormat.FormatCode), Installed().Classify(E1));
    }

    [Fact]
    public void IN40_a_camt_053_statement_is_a_bank_statement()
    {
        Assert.Equal(new InboundClassification(InboundKinds.BankStatement, Camt053Format.FormatCode), Installed().Classify(S1));
    }

    [Fact]
    public void IN40_anything_else_is_other()
    {
        var classifiers = Installed();

        Assert.Equal(InboundClassification.Other, classifiers.Classify(P1));
        Assert.Equal(InboundClassification.Other, classifiers.Classify(C1));
        Assert.Equal(InboundClassification.Other, classifiers.Classify("<?xml version=\"1.0\"?><foo/>"u8));
        Assert.Equal(InboundClassification.Other, classifiers.Classify([]));
        Assert.Equal(new InboundClassification(InboundKinds.Other, null), InboundClassification.Other);
    }

    [Fact]
    public void IN40_without_the_modules_that_bring_formats_nothing_is_recognized()
    {
        var bare = InboxClassifiers.Of([new DocumentsModule(), new InboxModule()]);

        Assert.Equal(InboundClassification.Other, bare.Classify(U1));
        Assert.Equal(InboundClassification.Other, bare.Classify(S1));
    }

    [Fact]
    public void IN40_the_e_invoicing_and_bank_modules_offer_classifiers()
    {
        Assert.IsAssignableFrom<IInboundClassifierSource>(new EInvoicingModule());
        Assert.IsAssignableFrom<IInboundClassifierSource>(new BankModule());
    }

    private sealed class Throwing : IInboundClassifier
    {
        public InboundClassification? Classify(ReadOnlySpan<byte> content) => throw new InvalidOperationException("broken classifier");
    }

    private sealed class Fixed(string kind, string format) : IInboundClassifier
    {
        public InboundClassification? Classify(ReadOnlySpan<byte> content) => new(kind, format);
    }

    private sealed class Never : IInboundClassifier
    {
        public InboundClassification? Classify(ReadOnlySpan<byte> content) => null;
    }

    [Fact]
    public void IN40_a_classifier_that_throws_counts_as_no_answer_and_the_next_one_is_asked()
    {
        Assert.Equal(InboundClassification.Other, new InboxClassifiers([new Throwing()]).Classify(U1));
        Assert.Equal(new InboundClassification("x-kind", "x-1"), new InboxClassifiers([new Throwing(), new Never(), new Fixed("x-kind", "x-1")]).Classify(U1));
    }

    [Fact]
    public void IN40_the_first_answer_wins()
    {
        Assert.Equal(new InboundClassification("a-kind", "a"), new InboxClassifiers([new Fixed("a-kind", "a"), new Fixed("b-kind", "b")]).Classify(P1));
    }

    // --- IN41 ------------------------------------------------------------------------------------

    public static TheoryData<byte[], string?> Signatures() => new()
    {
        { "%PDF-1.4\n%..."u8.ToArray(), InboundMediaTypes.Pdf },
        { new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0 }, InboundMediaTypes.Png },
        { new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0, 0x10 }, InboundMediaTypes.Jpeg },
        { "II*\0\u0008\0\0\0"u8.ToArray(), InboundMediaTypes.Tiff },
        { "MM\0*\0\0\0\u0008"u8.ToArray(), InboundMediaTypes.Tiff },
        { new byte[] { 0xEF, 0xBB, 0xBF }.Concat(" \r\n\t<?xml version=\"1.0\"?><a/>"u8.ToArray()).ToArray(), InboundMediaTypes.Xml },
        { "<Document/>"u8.ToArray(), InboundMediaTypes.Xml },
        { "date;amount\r\n2026-11-05;10.00\r\n"u8.ToArray(), InboundMediaTypes.Csv },
        { Encoding.UTF8.GetBytes("nimi;summa\nÕun;1,50\n"), InboundMediaTypes.Csv },
        { "PK\u0003\u0004rest"u8.ToArray(), null },
        { "MZ\u0090\0program"u8.ToArray(), null },
        { "text with a \0 byte"u8.ToArray(), null },
        { "bell \u0007 character"u8.ToArray(), null },
        { new byte[] { 0x61, 0xC3, 0x28, 0x62 }, null }, // invalid UTF-8
        { Array.Empty<byte>(), null },
        { new byte[] { 0x47, 0x49, 0x46, 0x38, 0x39, 0x61, 0x01, 0x00, 0x01, 0x00, 0x80, 0x00 }, null }, // GIF: an image type that is not allowed
    };

    [Theory]
    [MemberData(nameof(Signatures))]
    public void IN41_the_media_type_comes_from_the_bytes(byte[] content, string? expected)
    {
        // [SCENARIO] IN41
        Assert.Equal(expected, InboundMediaTypes.Detect(content));
    }

    [Fact]
    public void IN41_the_allowed_list_is_the_six_types_and_never_the_raw_message()
    {
        Assert.Equal(
            ["application/pdf", "application/xml", "image/jpeg", "image/png", "image/tiff", "text/csv"],
            InboundMediaTypes.Allowed.Order(StringComparer.Ordinal).ToArray());
        Assert.DoesNotContain(InboundMediaTypes.Message, InboundMediaTypes.Allowed);
    }

    // --- IN42 ------------------------------------------------------------------------------------

    [Theory]
    [InlineData("../../etc/passwd", "passwd")]
    [InlineData("C:\\x\\a.pdf", "a.pdf")]
    [InlineData("a\u0000b.pdf", "ab.pdf")]
    [InlineData("  invoice 1.pdf  ", "invoice 1.pdf")]
    [InlineData("..", "attachment")]
    [InlineData(".", "attachment")]
    [InlineData("   ", "attachment")]
    [InlineData("", "attachment")]
    [InlineData(null, "attachment")]
    [InlineData("dir/", "attachment")]
    public void IN42_file_names_from_outside_are_cleaned(string? name, string expected)
    {
        // [SCENARIO] IN42
        Assert.Equal(expected, InboxFileNames.Clean(name, "attachment"));
    }

    [Fact]
    public void IN42_a_long_name_is_cut_to_255_characters_keeping_its_extension()
    {
        var cleaned = InboxFileNames.Clean(new string('x', 300) + ".pdf", "attachment");

        Assert.Equal(255, cleaned.Length);
        Assert.EndsWith(".pdf", cleaned, StringComparison.Ordinal);
        Assert.StartsWith("xxx", cleaned, StringComparison.Ordinal);
    }

    // --- IN44 ------------------------------------------------------------------------------------

    private static readonly string[] TextWords = ["subject", "body", "text", "html", "display", "content", "note", "description"];

    [Fact]
    public void IN44_an_inbound_mail_has_no_subject_body_text_or_display_name_member()
    {
        // [SCENARIO] IN44: no mail text can reach a decision because the provider never hands one over.
        var members = typeof(InboundMail).GetProperties().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(["Attachments", "Authentication", "From", "MessageId", "ProviderId", "Raw", "ReceivedAt", "To"], members);
        Assert.Equal(
            ["Content", "DeclaredMediaType", "FileName"],
            typeof(InboundMailAttachment).GetProperties().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void IN44_the_receive_command_and_its_event_carry_no_document_content_or_text()
    {
        foreach (var type in new[] { typeof(ReceiveInboundFile), typeof(InboxItemReceived), typeof(InboundProvenance), typeof(InboxItemState) })
        {
            var offenders = type.GetProperties()
                .Where(p => p.PropertyType == typeof(byte[]) || p.PropertyType == typeof(ReadOnlyMemory<byte>)
                    || TextWords.Any(w => p.Name.Contains(w, StringComparison.OrdinalIgnoreCase) && !p.Name.EndsWith("Sha256", StringComparison.Ordinal)))
                .Select(p => p.Name)
                .ToArray();

            Assert.True(offenders.Length == 0, $"{type.Name} carries {string.Join(", ", offenders)}");
        }
    }
}
