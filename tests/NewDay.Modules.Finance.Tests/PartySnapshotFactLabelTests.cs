using NewDay.Kernel;
using static NewDay.Modules.Finance.Tests.TestData;

namespace NewDay.Modules.Finance.Tests;

/// <summary>
/// Spec <c>docs/specs/party-snapshot.md</c> S22 (#636): the label of every <c>party.*</c> explain fact is written
/// once, on its code constant in <see cref="PartySnapshotFacts"/> (the text the messages catalogue publishes), and
/// <see cref="PartySnapshotFacts.Of"/> uses exactly that text. Before #636 the explainer wrote <i>Party name</i>
/// while the catalogue said <i>Name</i>, so an agent and the screen named the same fact differently.
/// </summary>
public sealed class PartySnapshotFactLabelTests
{
    /// <summary>A snapshot with every field the facts cite, so all five facts are present.</summary>
    private static readonly PartySnapshot Full = new("Acme OÜ", "10000001", "EE100000001", "Tartu mnt 1, Tallinn", 3);

    private static readonly StreamId Document = FinanceStreams.Account(Company, "1200");

    /// <summary>The S22 texts, en and et, per code.</summary>
    public static TheoryData<string, string, string> S22Texts() => new()
    {
        { PartySnapshotFacts.Name, "Party name", "Osapoole nimi" },
        { PartySnapshotFacts.RegistrationNumber, "Party registration number", "Osapoole registrikood" },
        { PartySnapshotFacts.VatNumber, "Party VAT number", "Osapoole KMKR number" },
        { PartySnapshotFacts.Address, "Party address", "Osapoole aadress" },
        { PartySnapshotFacts.Version, "Party record version", "Osapoole kirje versioon" },
    };

    [Fact]
    public void Every_fact_of_a_full_snapshot_carries_the_code_text_and_that_text_is_the_S22_English_label()
    {
        // [SCENARIO] S22: the label the explainer sends is the one text declared on the code (what the catalogue
        // publishes), and that text is the S22 one. Comparing both ways fails if the explainer keeps its own
        // literal (differs from the code text) or if the code text stays "Name" (differs from S22).
        var facts = PartySnapshotFacts.Of(Full, Document);

        Assert.Equal(
            new[] { PartySnapshotFacts.Name, PartySnapshotFacts.RegistrationNumber, PartySnapshotFacts.VatNumber, PartySnapshotFacts.Address, PartySnapshotFacts.Version },
            facts.Select(f => f.Code).ToArray());
        Assert.All(facts, f => Assert.Equal(CodeTexts.Of(typeof(PartySnapshotFacts), f.Code), f.Label));
        Assert.Equal(
            new[] { "Party name", "Party registration number", "Party VAT number", "Party address", "Party record version" },
            facts.Select(f => f.Label).ToArray());
    }

    [Theory]
    [MemberData(nameof(S22Texts))]
    public void The_code_declares_the_S22_texts_in_English_and_Estonian(string code, string en, string et)
    {
        // [SCENARIO] S22: the one declaration the catalogue and the explainer both read.
        Assert.Equal(en, CodeTexts.Of(typeof(PartySnapshotFacts), code));
        Assert.Equal(et, CodeTexts.Of(typeof(PartySnapshotFacts), code, "et"));
    }

    [Fact]
    public void A_snapshot_with_only_a_name_keeps_the_S22_labels_on_the_facts_it_has()
    {
        // [SCENARIO] S22 with S4/S13's left-out fields: leaving facts out does not change the labels of the rest.
        var facts = PartySnapshotFacts.Of(new PartySnapshot("Beta AS", null, null, null, 1), Document);

        Assert.Equal(
            new[] { (PartySnapshotFacts.Name, "Party name", "Beta AS"), (PartySnapshotFacts.Version, "Party record version", "1") },
            facts.Select(f => (f.Code, f.Label, f.Value)).ToArray());
    }
}
