using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;

namespace NewDay.Localization.EU.Tests;

/// <summary>Asks the party-treatment slot (spec slice-3/tax-returns K57) and records the answer.</summary>
[ContractName("probe.party-treatment")]
public sealed record ProbePartyTreatment(Guid CommandId, string CompanyCountry, string? VatNumber) : Command(CommandId);

[ContractName("probe.party-treatment-answered")]
public sealed record PartyTreatmentAnswered(PartyVatTreatment? Treatment) : Event;

public sealed record PartyTreatmentProbeState(int Count);

public sealed class PartyTreatmentProbeModule : IModule
{
    public string Name => "probe";

    public void Register(IModuleBuilder builder) => builder
        .Event<PartyTreatmentAnswered>()
        .Projection<PartyTreatmentProbeState>("probe.answers", (s, _) => new PartyTreatmentProbeState((s?.Count ?? 0) + 1))
        .Handle<ProbePartyTreatment>((c, reads) => Decision.Emit(
            StreamId.For("probe.answers", c.CommandId),
            new PartyTreatmentAnswered(reads.Provide(TaxSlots.PartyTreatment, new PartyTreatmentRequest(reads.Context.Company, c.CompanyCountry, c.VatNumber, null)))));
}

/// <summary>
/// Spec slice-3/tax-returns K57: the EU pack tells a party's treatment from its VAT number's prefix: the company's own
/// country is domestic, another member state (Greece writes EL) eu, any other prefix non-eu, no number none.
/// </summary>
public sealed class EuVatNumbersTests
{
    [Theory]
    [InlineData("EE", "IE6388047V", PartyVatTreatment.Eu)]
    [InlineData("EE", "SE556677889901", PartyVatTreatment.Eu)]
    [InlineData("EE", "EE100000001", PartyVatTreatment.Domestic)]
    [InlineData("EE", " ee100000001 ", PartyVatTreatment.Domestic)]
    [InlineData("GR", "EL123456789", PartyVatTreatment.Domestic)]
    [InlineData("EE", "EL123456789", PartyVatTreatment.Eu)]
    [InlineData("FI", "EE100000001", PartyVatTreatment.Eu)]
    [InlineData("EE", "GB123456789", PartyVatTreatment.NonEu)]
    [InlineData("EE", "NO123456789", PartyVatTreatment.NonEu)]
    [InlineData("EE", "CHE-123.456.789", PartyVatTreatment.NonEu)]
    public void K57_the_prefix_decides(string companyCountry, string vatNumber, PartyVatTreatment expected) =>
        // [SCENARIO] K57.
        Assert.Equal(expected, EuVatNumbers.Treatment(companyCountry, vatNumber));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("123456789")]
    public void K57_no_number_or_no_letter_prefix_gives_none(string? vatNumber) =>
        Assert.Null(EuVatNumbers.Treatment("EE", vatNumber));

    [Fact]
    public void K57_the_EU_pack_answers_the_party_treatment_slot()
    {
        var result = Scenario.For(new FinanceModule(), new EuLocalizationModule(), new PartyTreatmentProbeModule())
            .When(new ProbePartyTreatment(Guid.NewGuid(), "EE", "IE6388047V"));

        Assert.Equal(PartyVatTreatment.Eu, Assert.IsType<PartyTreatmentAnswered>(Assert.Single(result.Executed.Events).Event).Treatment);
    }
}
