using System.Text;
using static NewDay.Modules.Documents.Inbox.Tests.InboxTestData;

namespace NewDay.Modules.Documents.Inbox.Tests;

/// <summary>
/// Spec IN45 and IN46 (review of 4db6de1): classification never loads a large or hostile file into memory. Classifiers
/// are not asked above <see cref="InboxLimits.MaxClassifyBytes"/>; below it they read the XML root with a streaming
/// reader before anything else; a DTD with entities is never expanded.
/// </summary>
public sealed class ClassificationBoundTests
{
    /// <summary>A classifier that counts how often it is asked.</summary>
    private sealed class Spy : IInboundClassifier
    {
        public int Calls { get; private set; }

        public int LastLength { get; private set; }

        public InboundClassification? Classify(ReadOnlySpan<byte> content)
        {
            Calls++;
            LastLength = content.Length;
            return null;
        }
    }

    /// <summary>Exactly <paramref name="bytes"/> bytes of <c>&lt;a/&gt;&lt;a/&gt;…</c> (not well-formed after the first element).</summary>
    private static byte[] RepeatedElements(long bytes)
    {
        var content = new byte[bytes];
        for (var i = 0; i + 4 <= content.Length; i += 4)
        {
            content[i] = (byte)'<';
            content[i + 1] = (byte)'a';
            content[i + 2] = (byte)'/';
            content[i + 3] = (byte)'>';
        }

        return content;
    }

    /// <summary>About <paramref name="bytes"/> bytes of one well-formed XML document with root <c>a</c> and many children.</summary>
    private static byte[] LargeDocument(int bytes)
    {
        var builder = new StringBuilder(bytes + 16).Append("<a>");
        while (builder.Length < bytes - 8)
        {
            builder.Append("<b/>");
        }

        return Encoding.ASCII.GetBytes(builder.Append("</a>").ToString());
    }

    private static long Allocated(Action action)
    {
        var before = GC.GetAllocatedBytesForCurrentThread();
        action();
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    [Fact]
    public void IN45_classifiers_are_not_asked_about_content_above_10_MiB()
    {
        // [SCENARIO] IN45
        var spy = new Spy();
        var classifiers = new InboxClassifiers([spy]);

        Assert.Equal(InboundClassification.Other, classifiers.Classify(RepeatedElements(InboxLimits.MaxClassifyBytes + 1)));
        Assert.Equal(0, spy.Calls);

        classifiers.Classify(RepeatedElements(InboxLimits.MaxClassifyBytes));
        Assert.Equal((1, InboxLimits.MaxClassifyBytes), (spy.Calls, spy.LastLength));
    }

    [Fact]
    public void IN45_a_25_MiB_xml_of_repeated_elements_is_other_and_costs_almost_no_memory()
    {
        var content = RepeatedElements(InboxLimits.MaxBytes);
        var classifiers = InboxClassifiers.Of(ClassifyingModules());
        InboundClassification? result = null;

        var allocated = Allocated(() => result = classifiers.Classify(content));

        Assert.Equal(InboundClassification.Other, result);
        Assert.True(allocated < 4L * 1024 * 1024, $"Classifying a skipped 25 MiB file allocated {allocated:N0} bytes.");
    }

    [Fact]
    public void IN45_below_the_limit_the_installed_classifiers_read_only_the_root_and_never_build_a_document()
    {
        // A 9 MiB well-formed XML whose root is neither an e-invoice nor a statement: every classifier may copy the bytes
        // once to stream its root, but none may load the whole document (a DOM of 2.4 million elements is hundreds of MB).
        var content = LargeDocument(9 * 1024 * 1024);
        var classifiers = InboxClassifiers.Of(ClassifyingModules());
        classifiers.Classify("<warm-up/>"u8);
        InboundClassification? result = null;

        var allocated = Allocated(() => result = classifiers.Classify(content));

        Assert.Equal(InboundClassification.Other, result);
        Assert.True(allocated < 6L * content.Length, $"Classifying a {content.Length:N0}-byte document allocated {allocated:N0} bytes.");
    }

    [Fact]
    public async Task IN45_a_25_MiB_xml_attachment_is_recorded_as_other_without_asking_any_classifier()
    {
        var spy = new Spy();
        var rig = new MailboxRig(classifiers: new InboxClassifiers([spy]));
        var content = RepeatedElements(InboxLimits.MaxBytes);
        rig.Provider.Deliver(Mail(attachments: new InboundMailAttachment("big.xml", "application/xml", content)));

        var outcomes = await rig.PollAsync();

        Assert.Equal(InboxOutcomeKind.Received, Assert.Single(outcomes).Kind);
        var received = (InboxItemReceived)Assert.Single(Logged<InboxItemReceived>(rig.Kernel)).Event;
        Assert.Equal((InboundKinds.Other, (string?)null, InboundMediaTypes.Xml, InboxLimits.MaxBytes), (received.Kind, received.Format, received.MediaType, received.Length));
        Assert.Equal(0, spy.Calls);
    }

    // --- IN46: entity expansion ------------------------------------------------------------------

    private const string Entities =
        """
        <!DOCTYPE lolz [
          <!ENTITY lol "lol">
          <!ENTITY lol1 "&lol;&lol;&lol;&lol;&lol;&lol;&lol;&lol;&lol;&lol;">
          <!ENTITY lol2 "&lol1;&lol1;&lol1;&lol1;&lol1;&lol1;&lol1;&lol1;&lol1;&lol1;">
          <!ENTITY lol3 "&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;">
          <!ENTITY lol4 "&lol3;&lol3;&lol3;&lol3;&lol3;&lol3;&lol3;&lol3;&lol3;&lol3;">
          <!ENTITY lol5 "&lol4;&lol4;&lol4;&lol4;&lol4;&lol4;&lol4;&lol4;&lol4;&lol4;">
          <!ENTITY lol6 "&lol5;&lol5;&lol5;&lol5;&lol5;&lol5;&lol5;&lol5;&lol5;&lol5;">
          <!ENTITY lol7 "&lol6;&lol6;&lol6;&lol6;&lol6;&lol6;&lol6;&lol6;&lol6;&lol6;">
          <!ENTITY lol8 "&lol7;&lol7;&lol7;&lol7;&lol7;&lol7;&lol7;&lol7;&lol7;&lol7;">
          <!ENTITY lol9 "&lol8;&lol8;&lol8;&lol8;&lol8;&lol8;&lol8;&lol8;&lol8;&lol8;">
        ]>
        """;

    private static string Lolz => "<?xml version=\"1.0\"?>\n" + Entities + "\n<lolz>&lol9;</lolz>";

    public static TheoryData<string> BillionLaughs() => new()
    {
        Lolz,
        "<?xml version=\"1.0\"?>\n" + Entities + "\n<Document xmlns=\"urn:iso:std:iso:20022:tech:xsd:camt.053.001.02\"><BkToCstmrStmt>&lol9;</BkToCstmrStmt></Document>",
        "<?xml version=\"1.0\"?>\n" + Entities + "\n<Invoice xmlns=\"urn:oasis:names:specification:ubl:schema:xsd:Invoice-2\">&lol9;</Invoice>",
        "<?xml version=\"1.0\"?>\n" + Entities + "\n<E_Invoice>&lol9;</E_Invoice>",
    };

    [Theory]
    [MemberData(nameof(BillionLaughs))]
    public void IN46_a_billion_laughs_file_is_other_and_nothing_is_expanded(string xml)
    {
        // [SCENARIO] IN46
        var content = Encoding.UTF8.GetBytes(xml);
        var classifiers = InboxClassifiers.Of(ClassifyingModules());
        classifiers.Classify("<warm-up/>"u8);
        InboundClassification? result = null;

        var allocated = Allocated(() => result = classifiers.Classify(content));

        Assert.Equal(InboundClassification.Other, result);
        Assert.True(allocated < 8L * 1024 * 1024, $"Classifying a {content.Length}-byte file allocated {allocated:N0} bytes: entities were expanded.");
        Assert.Equal(InboundMediaTypes.Xml, InboundMediaTypes.Detect(content));
    }

    [Fact]
    public async Task IN46_a_billion_laughs_attachment_becomes_an_other_item()
    {
        var rig = new MailboxRig();
        var content = Encoding.UTF8.GetBytes(Lolz);
        rig.Provider.Deliver(Mail(attachments: new InboundMailAttachment("lol.xml", "application/xml", content)));

        await rig.PollAsync();

        var received = (InboxItemReceived)Assert.Single(Logged<InboxItemReceived>(rig.Kernel)).Event;
        Assert.Equal((InboundKinds.Other, InboundMediaTypes.Xml), (received.Kind, received.MediaType));
        Assert.Equal(0, await rig.WaitingAsync());
    }
}
