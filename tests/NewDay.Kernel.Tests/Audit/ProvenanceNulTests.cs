using CsCheck;

namespace NewDay.Kernel.Tests.Audit;

/// <summary>
/// Issue #201 (kernel hardening), orchestrator decision 1: PostgreSQL <c>text</c> and <c>jsonb</c> cannot hold U+0000, so
/// the provenance types refuse it when they are built, naming the parameter, instead of letting the command fail at
/// commit with a raw database error. Refused in <see cref="Provenance.Reason"/>, <see cref="SourceReference.Id"/>,
/// <see cref="SourceReference.ContentHash"/> and <see cref="SourceReference.Label"/>, also through a <c>with</c>
/// expression (a record's copy sets the members through their <c>init</c> accessors, so a check only in the constructor
/// body would leave that door open). Every other character, control characters included, stays allowed at this level:
/// the surfaces' <c>plain-text</c> rule refuses those for wire input.
/// </summary>
public sealed class ProvenanceNulTests
{
    private const char Nul = '\0';

    /// <summary>Unusual but legal pieces of text: other C0 and C1 controls, line breaks, tabs, U+FFFD, surrogate pairs, format characters.</summary>
    private static readonly string[] LegalPieces =
    [
        "a", "Z", "7", " ", "\t", "\n", "\r\n", "\u0001", "\u0007", "\u001b", "\u001f", "\u007f", "\u0085", "\u009f",
        "\uFFFD", "\U0001F9FE", "\U0001F44D\U0001F3FD", "é", "\u200B", "\uFEFF", "\u202E", " ", "õäöü", "東京",
        "\\u0000", "\"", "\\", "{}", "'",
    ];

    private static readonly Gen<string> Legal = Gen.OneOf(LegalPieces).Array[0, 8].Select(string.Concat);

    public static TheoryData<string> ReasonsWithNul => new()
    {
        "Paid\0twice",
        "\0",
        "\0Paid twice",
        "Paid twice\0",
        "  Paid twice\0  ",
        "  \0  ",
        "\u200B\0",
        "Paid \u001b and \0 twice",
    };

    [Theory]
    [MemberData(nameof(ReasonsWithNul))]
    public void A_reason_with_NUL_is_refused_naming_the_reason(string reason)
    {
        // [SCENARIO] #201 decision 1: a NUL anywhere, also where trimming or the blank rule could hide it.
        var error = Assert.ThrowsAny<ArgumentException>(() => new Provenance(reason));

        Assert.Equal("reason", error.ParamName);
    }

    [Fact]
    public void A_reason_with_NUL_is_refused_also_when_it_comes_with_valid_sources()
    {
        // [SCENARIO] #201 decision 1: the reason is checked whatever the sources.
        var error = Assert.ThrowsAny<ArgumentException>(() => new Provenance("From the\0 email", [new SourceReference("file", "blob-1")]));

        Assert.Equal("reason", error.ParamName);
    }

    [Theory]
    [InlineData("blob\0-1")]
    [InlineData("\0")]
    [InlineData("\0blob-1")]
    [InlineData("blob-1\0")]
    public void A_source_id_with_NUL_is_refused_naming_the_id(string id)
    {
        // [SCENARIO] #201 decision 1: the id. "\0" alone is not white space, so the non-empty rule does not catch it.
        var error = Assert.ThrowsAny<ArgumentException>(() => new SourceReference("file", id));

        Assert.Equal("Id", error.ParamName);
    }

    [Theory]
    [InlineData("sha256:ab\0cd")]
    [InlineData("\0")]
    [InlineData("sha256:abcd\0")]
    public void A_content_hash_with_NUL_is_refused_naming_the_content_hash(string hash)
    {
        // [SCENARIO] #201 decision 1: the content hash.
        var error = Assert.ThrowsAny<ArgumentException>(() => new SourceReference("file", "blob-1", hash, "invoice.pdf"));

        Assert.Equal("ContentHash", error.ParamName);
    }

    [Theory]
    [InlineData("invoice\0.pdf")]
    [InlineData("\0")]
    [InlineData("invoice.pdf\0")]
    [InlineData("Mari Maasikas <mari@example.test>\0")]
    public void A_label_with_NUL_is_refused_naming_the_label(string label)
    {
        // [SCENARIO] #201 decision 1: the label, although it may carry a file name (see the report: the label is
        // documented as "e.g. the file name"; no file system holds a NUL in a file name either).
        var error = Assert.ThrowsAny<ArgumentException>(() => new SourceReference("file", "blob-1", "sha256:abcd", label));

        Assert.Equal("Label", error.ParamName);
    }

    [Fact]
    public void A_with_expression_cannot_put_NUL_into_a_source()
    {
        // [SCENARIO] #201 decision 1: `with` copies the record and runs the init accessors, never the constructor. A
        // check only in the constructor body would let `source with { Label = "a\0" }` reach the commit.
        var source = new SourceReference("file", "blob-1", "sha256:abcd", "invoice.pdf");

        var id = Assert.ThrowsAny<ArgumentException>(() => source with { Id = "blob\0-2" });
        var hash = Assert.ThrowsAny<ArgumentException>(() => source with { ContentHash = "sha256:\0" });
        var label = Assert.ThrowsAny<ArgumentException>(() => source with { Label = "evil\0.pdf" });

        Assert.Equal(("Id", "ContentHash", "Label"), (id.ParamName, hash.ParamName, label.ParamName));
    }

    [Fact]
    public void Other_control_characters_stay_allowed_and_are_kept_as_given()
    {
        // [SCENARIO] #201 decision 1, control: only U+0000 is refused at this level. ESC, BEL, U+0001, DEL and C1
        // controls, tabs and line breaks, U+FFFD and emoji are kept exactly (the wire's plain-text rule is separate).
        const string reason = "Paid \u001b[31m twice\u0007 \u0001\u007f\u0085\u009f\tcol\r\nline \uFFFD \U0001F9FE";
        var source = new SourceReference("file", "blob\u0001\t\uFFFD\U0001F9FE", "sha256:\u001b\u007f", "invoice\u0007\t\uFFFD\U0001F9FE.pdf");

        var provenance = new Provenance(reason, [source]);
        var copied = source with { Label = "copy\u0001\u009f.pdf", ContentHash = "sha256:\u0085", Id = "blob\u001f" };

        Assert.Equal(reason, provenance.Reason);
        var kept = Assert.Single(provenance.Sources);
        Assert.Equal(
            ("file", "blob\u0001\t\uFFFD\U0001F9FE", "sha256:\u001b\u007f", "invoice\u0007\t\uFFFD\U0001F9FE.pdf"),
            (kept.Kind, kept.Id, kept.ContentHash, kept.Label));
        Assert.Equal(("blob\u001f", "sha256:\u0085", "copy\u0001\u009f.pdf"), (copied.Id, copied.ContentHash, copied.Label));
    }

    [Fact]
    public void Property_a_NUL_anywhere_in_any_provenance_text_is_refused_naming_the_member()
    {
        // [PROPERTY] #201: for any legal text and any position, inserting U+0000 makes each of the four members refuse,
        // through the constructor and through `with`, with the member's parameter name.
        Gen.Select(Legal, Legal, Gen.Int[0, 3], Gen.Bool, (before, after, member, viaWith) => (before, after, member, viaWith)).Sample(
            c =>
            {
                var text = c.before + Nul + c.after;
                var plain = new SourceReference("file", "blob-1", "sha256:abcd", "invoice.pdf");
                Action build = (c.member, c.viaWith) switch
                {
                    (0, _) => () => _ = new Provenance("Reason " + text),
                    (1, false) => () => _ = new SourceReference("file", "id-" + text),
                    (1, true) => () => _ = plain with { Id = "id-" + text },
                    (2, false) => () => _ = new SourceReference("file", "blob-1", text),
                    (2, true) => () => _ = plain with { ContentHash = text },
                    (3, false) => () => _ = new SourceReference("file", "blob-1", null, text),
                    _ => () => _ = plain with { Label = text },
                };
                var expected = c.member switch { 0 => "reason", 1 => "Id", 2 => "ContentHash", _ => "Label" };

                var error = Record.Exception(build);

                return error is ArgumentException argument && argument.ParamName == expected;
            },
            iter: 500);
    }

    [Fact]
    public void Property_any_text_without_NUL_is_kept_exactly_in_the_id_hash_and_label()
    {
        // [PROPERTY] #201 control: the refusal is about U+0000 only; every other text round-trips through the
        // constructor and `with` unchanged (no stripping, escaping or normalising of the other characters).
        Gen.Select(Legal, Legal, Legal, (id, hash, label) => (id: "id-" + id, hash, label)).Sample(
            c =>
            {
                var built = new SourceReference("file", c.id, c.hash, c.label);
                var copied = new SourceReference("file", "blob-1") with { Id = c.id, ContentHash = c.hash, Label = c.label };

                return built.Id == c.id && built.ContentHash == c.hash && built.Label == c.label
                    && copied.Id == c.id && copied.ContentHash == c.hash && copied.Label == c.label;
            },
            iter: 500);
    }
}
