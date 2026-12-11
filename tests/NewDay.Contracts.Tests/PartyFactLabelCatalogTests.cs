using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec <c>docs/specs/party-snapshot.md</c> S22 (#636): the messages catalogue (<c>messages.facts</c> of the UI
/// metadata) labels the five party snapshot facts with the S22 texts in English and Estonian, both in the metadata
/// the server generates and in the checked-in <c>contracts/ui-metadata.json</c> the web app reads; and its English
/// label is the very text the explainer puts on the fact (<see cref="CodeTexts"/> of the code constant).
/// </summary>
public sealed class PartyFactLabelCatalogTests
{
    public static TheoryData<string, string, string> S22Texts() => new()
    {
        { PartySnapshotFacts.Name, "Party name", "Osapoole nimi" },
        { PartySnapshotFacts.RegistrationNumber, "Party registration number", "Osapoole registrikood" },
        { PartySnapshotFacts.VatNumber, "Party VAT number", "Osapoole KMKR number" },
        { PartySnapshotFacts.Address, "Party address", "Osapoole aadress" },
        { PartySnapshotFacts.Version, "Party record version", "Osapoole kirje versioon" },
    };

    private static readonly Lazy<JsonNode> Generated = new(() =>
        ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()))
            .WithCommandScopes(global::NewDay.Host.Identity.ScopeCatalog.Default.ScopeFor, global::NewDay.Host.Identity.ScopeCatalog.Default.Labels)
            .ToUiMetadata());

    private static readonly Lazy<JsonNode> CheckedIn = new(() =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(ContractSnapshots.RepoRoot, "contracts", "ui-metadata.json")))!);

    private static (string? En, string? Et) Label(JsonNode metadata, string code)
    {
        var label = metadata["messages"]?["facts"]?[code]?["label"];
        return ((string?)label?["en"], (string?)label?["et"]);
    }

    [Theory]
    [MemberData(nameof(S22Texts))]
    public void The_generated_catalogue_labels_the_party_fact_with_the_S22_texts(string code, string en, string et)
    {
        // [SCENARIO] S22: messages.facts as the server serves it.
        Assert.Equal((en, et), Label(Generated.Value, code));
    }

    [Theory]
    [MemberData(nameof(S22Texts))]
    public void The_checked_in_catalogue_labels_the_party_fact_with_the_S22_texts(string code, string en, string et)
    {
        // [SCENARIO] S22: contracts/ui-metadata.json, which the web app reads.
        Assert.Equal((en, et), Label(CheckedIn.Value, code));
    }

    [Theory]
    [MemberData(nameof(S22Texts))]
    public void The_catalogues_English_label_is_the_text_the_explainer_puts_on_the_fact(string code, string en, string et)
    {
        // [SCENARIO] S22: one text everywhere - the catalogue's en label equals the code text PartySnapshotFacts.Of
        // uses for ExplainFact.Label, and the et label is the code's et text.
        Assert.Equal(CodeTexts.Of(typeof(PartySnapshotFacts), code), Label(Generated.Value, code).En);
        Assert.Equal(CodeTexts.Of(typeof(PartySnapshotFacts), code, "et"), Label(Generated.Value, code).Et);
        var explained = Assert.Single(
            PartySnapshotFacts.Of(new PartySnapshot("Acme OÜ", "10000001", "EE100000001", "Tartu mnt 1, Tallinn", 1), StreamId.For("test-document", "SI-1")),
            f => f.Code == code);
        Assert.Equal(Label(Generated.Value, code).En, explained.Label);
        Assert.Equal((en, et), (explained.Label, Label(Generated.Value, code).Et));
    }
}
