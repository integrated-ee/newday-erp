using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Purchasing.Tests.PurchaseTestData;

namespace NewDay.Modules.Purchasing.Tests;

/// <summary>
/// Spec <c>docs/specs/party-snapshot.md</c> S22 (#636) in the kernel: explaining PI-1 (S19) gives its payables
/// line the five <c>party.*</c> facts labelled with the messages catalogue's text - the code text declared on
/// <see cref="PartySnapshotFacts"/>, which is the S22 English text - the same labels as on a sales invoice.
/// </summary>
public sealed class PurchasePartyFactLabelExplainTests
{
    private static UpdateVendor Move() => new(Id(), VendorV, Name: "Kontoritarbed Grupp OÜ", VatNumber: Optional.Of("EE199999998"), Address: Optional.Of("Tähe 4, Tartu"));

    private static readonly (string Code, string Label)[] S22 =
    [
        (PartySnapshotFacts.Name, "Party name"),
        (PartySnapshotFacts.RegistrationNumber, "Party registration number"),
        (PartySnapshotFacts.VatNumber, "Party VAT number"),
        (PartySnapshotFacts.Address, "Party address"),
        (PartySnapshotFacts.Version, "Party record version"),
    ];

    [Fact]
    public async Task Explaining_PI_1_labels_every_party_fact_of_the_payables_line_with_the_catalogue_text()
    {
        // [SCENARIO] S22: PI-1 posted on V version 1, then V moves (S19); explain document PI-1.
        var kernel = NewKernel(null, NewVendor(), P21Invoice(), Move());

        var explanation = await kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new DocumentTarget("PI-1")), Ct);

        var entry = Assert.Single(explanation!.Entries);
        var payable = entry.Lines[0];
        Assert.Equal(EstonianAccounts.Payables, payable.Line.Account);
        var party = payable.Facts.Where(f => f.Code.StartsWith("party.", StringComparison.Ordinal)).ToArray();
        Assert.Equal(S22, party.Select(f => (f.Code, f.Label)).ToArray());
        Assert.All(party, f => Assert.Equal(CodeTexts.Of(typeof(PartySnapshotFacts), f.Code), f.Label));
    }
}
