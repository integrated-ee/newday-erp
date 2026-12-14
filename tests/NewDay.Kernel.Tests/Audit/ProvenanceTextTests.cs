using CsCheck;

namespace NewDay.Kernel.Tests.Audit;

/// <summary>
/// Issue #201 (kernel hardening), orchestrator decision 3: <see cref="ProvenanceText"/>, the one helper that keeps text from
/// outside (a sender's file name) as provenance by showing a U+0000 as U+FFFD, and tells whether text holds one.
/// </summary>
public sealed class ProvenanceTextTests
{
    [Fact]
    public void The_replacement_is_U_FFFD() => Assert.Equal('\uFFFD', ProvenanceText.Replacement);

    [Theory]
    [InlineData("in\0voice.pdf", "in\uFFFDvoice.pdf")]
    [InlineData("\0", "\uFFFD")]
    [InlineData("\0\0", "\uFFFD\uFFFD")]
    [InlineData("invoice.pdf\0", "invoice.pdf\uFFFD")]
    [InlineData("\0invoice.pdf", "\uFFFDinvoice.pdf")]
    public void Every_NUL_is_replaced_by_U_FFFD(string text, string expected)
    {
        // [UNIT] #201 decision 3.
        Assert.Equal(expected, ProvenanceText.WithoutNul(text));
    }

    [Theory]
    [InlineData("")]
    [InlineData("invoice.pdf")]
    [InlineData("tab\tand\u0001\u001b\u007f\u0085 controls")]
    [InlineData("\\u0000 literally")]
    [InlineData("\uFFFD already")]
    public void Text_without_NUL_is_returned_as_given(string text)
    {
        // [UNIT] #201 decision 3: only U+0000 is touched; the same instance comes back.
        Assert.Same(text, ProvenanceText.WithoutNul(text));
        Assert.False(ProvenanceText.HasNul(text));
    }

    [Fact]
    public void Null_stays_null()
    {
        Assert.Null(ProvenanceText.WithoutNul(null));
        Assert.False(ProvenanceText.HasNul(null));
    }

    [Theory]
    [InlineData("\0")]
    [InlineData("a\0b")]
    [InlineData("ab\0")]
    public void HasNul_finds_a_NUL_anywhere(string text) => Assert.True(ProvenanceText.HasNul(text));

    [Fact]
    public void What_the_helper_returns_is_accepted_as_a_label_and_a_reason()
    {
        // [UNIT] #201 decision 3: the point of the helper; the raw text is refused, the replaced text is kept.
        const string name = "Mari\0Maasikas.pdf";

        var source = new SourceReference("file", "blob-1", "sha256:abcd", ProvenanceText.WithoutNul(name));
        var provenance = new Provenance(ProvenanceText.WithoutNul("Paid\0twice"), [source]);

        Assert.Equal(("Mari\uFFFDMaasikas.pdf", "Paid\uFFFDtwice"), (source.Label, provenance.Reason));
    }

    [Fact]
    public void Property_the_result_has_no_NUL_the_same_length_and_differs_only_where_the_NUL_was()
    {
        // [PROPERTY] #201 decision 3.
        Gen.String[Gen.Char['\0', 'ÿ'], 0, 40].Sample(text =>
        {
            var result = ProvenanceText.WithoutNul(text);

            return !result.Contains('\0', StringComparison.Ordinal)
                && result.Length == text.Length
                && Enumerable.Range(0, text.Length).All(i => text[i] == '\0' ? result[i] == '\uFFFD' : result[i] == text[i])
                && ProvenanceText.HasNul(text) == text.Contains('\0', StringComparison.Ordinal);
        });
    }
}
