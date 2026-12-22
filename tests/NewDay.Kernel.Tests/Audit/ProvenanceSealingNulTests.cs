namespace NewDay.Kernel.Tests.Audit;

/// <summary>
/// Issue #201 (kernel hardening), review m1: a reason or label sealed before provenance refused U+0000 may open to a text
/// that holds one. Opening the stored provenance shows each U+0000 as U+FFFD instead of throwing from the provenance
/// constructor, so reading the history (audit, activity log, explain) keeps working.
/// </summary>
public sealed class ProvenanceSealingNulTests
{
    private static readonly byte[] Key = [.. Enumerable.Range(1, PersonalDataKey.Size).Select(i => (byte)i)];

    private static readonly PersonalDataSubject Subject = new("customer", new Guid("00000000-0000-4000-8000-000000000201"));

    private static string Sealed(string path, string text) => PersonalDataCipher.Seal(Key, PersonalDataKeyKind.Master, Subject, path, text);

    private static string Open(SharedPersonalText text) =>
        PersonalDataCipher.TryOpen(Key, Assert.Single(text.People).Subject, text.Path, text.Value, out var plaintext) ? plaintext : ErasedPersonalData.Placeholder;

    [Fact]
    public void A_sealed_reason_and_label_that_open_to_a_NUL_read_back_with_U_FFFD()
    {
        // [UNIT] #201 review m1.
        var stored = new Provenance(
            Sealed(ProvenanceSealing.ReasonPath, "Paid\0twice"),
            [new SourceReference("file", "blob-1", "sha256:abcd", Sealed(ProvenanceSealing.LabelPath(0), "in\0voice.pdf"))]);

        var opened = ProvenanceSealing.Open(stored, [Subject], Open);

        var r = ProvenanceText.Replacement;
        Assert.Equal("Paid" + r + "twice", opened.Reason);
        Assert.Equal("in" + r + "voice.pdf", Assert.Single(opened.Sources).Label);
    }

    [Fact]
    public void A_sealed_text_without_NUL_opens_unchanged()
    {
        // [UNIT] #201 review m1, control.
        var stored = new Provenance(
            Sealed(ProvenanceSealing.ReasonPath, "Paid twice \u0007"),
            [new SourceReference("file", "blob-1", "sha256:abcd", Sealed(ProvenanceSealing.LabelPath(0), "invoice.pdf"))]);

        var opened = ProvenanceSealing.Open(stored, [Subject], Open);

        Assert.Equal(("Paid twice \u0007", "invoice.pdf"), (opened.Reason, Assert.Single(opened.Sources).Label));
    }
}
