using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Spec <c>docs/specs/party-snapshot.md</c> S22 (#636) in the kernel: explaining SI-1 (S13) gives its receivables
/// line the five <c>party.*</c> facts labelled with the messages catalogue's text - the code text declared on
/// <see cref="PartySnapshotFacts"/>, which is the S22 English text - not a second label the explainer writes itself.
/// </summary>
public sealed class PartyFactLabelExplainTests
{
    private static UpdateCustomer Move() => new(Id(), CustomerC, Name: "Acme Group OÜ", VatNumber: Optional.Of("EE199999999"), Address: Optional.Of("Narva mnt 5, Tartu"));

    private static readonly (string Code, string Label)[] S22 =
    [
        (PartySnapshotFacts.Name, "Party name"),
        (PartySnapshotFacts.RegistrationNumber, "Party registration number"),
        (PartySnapshotFacts.VatNumber, "Party VAT number"),
        (PartySnapshotFacts.Address, "Party address"),
        (PartySnapshotFacts.Version, "Party record version"),
    ];

    [Fact]
    public async Task Explaining_SI_1_labels_every_party_fact_of_the_receivables_line_with_the_catalogue_text()
    {
        // [SCENARIO] S22: SI-1 posted on C version 1, then C moves (S13); explain document SI-1.
        var kernel = NewKernel(null, NewCustomer(), V1Invoice(), Move());

        var explanation = await kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new DocumentTarget("SI-1")), Ct);

        var entry = Assert.Single(explanation!.Entries);
        var receivable = entry.Lines[0];
        Assert.Equal(EstonianAccounts.Receivables, receivable.Line.Account);
        var party = receivable.Facts.Where(f => f.Code.StartsWith("party.", StringComparison.Ordinal)).ToArray();
        Assert.Equal(S22, party.Select(f => (f.Code, f.Label)).ToArray());
        Assert.All(party, f => Assert.Equal(CodeTexts.Of(typeof(PartySnapshotFacts), f.Code), f.Label));
    }

    [Fact]
    public async Task Explaining_SI_1s_receivables_line_alone_gives_the_same_labels_as_the_document()
    {
        // [SCENARIO] S22: the label does not depend on how the line is reached (document or the line itself).
        var kernel = NewKernel(null, NewCustomer(), V1Invoice(), Move());
        var document = await kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new DocumentTarget("SI-1")), Ct);
        var sequence = Assert.Single(document!.Entries).Sequence;

        var explanation = await kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new JournalLineTarget(sequence, 0)), Ct);

        var line = Assert.Single(Assert.Single(explanation!.Entries).Lines);
        Assert.Equal(S22, line.Facts.Where(f => f.Code.StartsWith("party.", StringComparison.Ordinal)).Select(f => (f.Code, f.Label)).ToArray());
    }
}
