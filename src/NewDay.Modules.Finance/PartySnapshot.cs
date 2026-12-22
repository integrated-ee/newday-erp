using NewDay.Kernel;

namespace NewDay.Modules.Finance;

/// <summary>
/// The customer or vendor exactly as a posted document names it: the party's master data of the record
/// version the posting command read in its own plan (spec <c>docs/specs/party-snapshot.md</c>). Posted
/// documents are immutable, so a later change of the party never changes what an invoice or credit memo
/// printed, and a reprint (PDF, e-invoice) gives the same document. Filled by the posting handler from the
/// recorded read, never from the caller; a credit memo copies its invoice's snapshot. A document posted
/// before snapshots existed has none (null on the event).
/// </summary>
/// <param name="Name">The party's name.</param>
/// <param name="RegistrationNumber">The business register code, or null when the party had none.</param>
/// <param name="VatNumber">The VAT (tax) registration number, or null when the party had none.</param>
/// <param name="Address">The party record's address: the street line, or an old address in one text; or null.</param>
/// <param name="Version">The party record's version the values come from.</param>
/// <param name="PostalCode">The party's postal code, or null when it had none or the document was posted before structured addresses (spec docs/specs/slice-4/parties.md decision 6).</param>
/// <param name="City">The party's city, or null.</param>
/// <param name="CountryCode">The party's country (ISO 3166-1 alpha-2), or null.</param>
/// <param name="NaturalPerson">
/// The party record's <c>naturalPerson</c> as it was set at posting: true for a natural person, false for a legal person,
/// null when it was not set (derived for personal data) or the document was posted before it was recorded (spec
/// docs/specs/issued-numbers-and-annex-warnings.md IN44). A tax return annex treats only true as a natural person.
/// </param>
/// <param name="Street2">The buyer's second address line, or null; always null for a vendor, which has none (spec docs/specs/invoice-logo-and-address.md decision A2).</param>
/// <param name="Region">The buyer's region, or null; always null for a vendor.</param>
/// <param name="PrintedAddress">
/// The buyer's address line as the document prints it, composed once at posting (<see cref="BuyerAddresses.Printed"/>); null
/// when <paramref name="Address"/> alone is printed, for a vendor, and for a document posted before it was kept.
/// </param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record PartySnapshot(
    [Label("en", "Name"), Label("et", "Nimi")] string Name,
    [Label("en", "Registration number"), Label("et", "Registrikood")] string? RegistrationNumber,
    [Label("en", "VAT number"), Label("et", "KMKR number")] string? VatNumber,
    [Label("en", "Address"), Label("et", "Aadress")] string? Address,
    [Label("en", "Record version"), Label("et", "Kirje versioon")] long Version,
    [Label("en", "Postal code"), Label("et", "Postiindeks")] string? PostalCode = null,
    [Label("en", "City"), Label("et", "Linn")] string? City = null,
    [Label("en", "Country"), Label("et", "Riik")] string? CountryCode = null,
    [Label("en", "Natural person"), Label("et", "Füüsiline isik")] bool? NaturalPerson = null,
    [Label("en", "Address line 2"), Label("et", "Aadressi 2. rida")] string? Street2 = null,
    [Label("en", "Region"), Label("et", "Maakond")] string? Region = null,
    [Label("en", "Printed address"), Label("et", "Trükitud aadress")] string? PrintedAddress = null);

/// <summary>
/// Explain fact codes for the party snapshot of a posted document, cited on the document's party line
/// (receivables or payables). The source of each fact is the posted document's stream. A fact whose
/// value is missing (an empty optional field, or a document posted before snapshots) is left out.
/// </summary>
public static class PartySnapshotFacts
{
    /// <summary>The party's name at posting.</summary>
    [FactKind(FactKind.Text)]
    [Text("en", "Party name"), Text("et", "Osapoole nimi")]
    public const string Name = JournalLineText.PartyNameFact;

    /// <summary>The registration number at posting.</summary>
    [FactKind(FactKind.Text)]
    [Text("en", "Party registration number"), Text("et", "Osapoole registrikood")]
    public const string RegistrationNumber = "party.registration-number";

    /// <summary>The VAT number at posting.</summary>
    [FactKind(FactKind.Text)]
    [Text("en", "Party VAT number"), Text("et", "Osapoole KMKR number")]
    public const string VatNumber = "party.vat-number";

    /// <summary>The address at posting, as the document prints it: the composed line, else the address as entered.</summary>
    [FactKind(FactKind.Text)]
    [Text("en", "Party address"), Text("et", "Osapoole aadress")]
    public const string Address = "party.address";

    /// <summary>The party record's version at posting, invariant digits.</summary>
    [FactKind(FactKind.Number)]
    [Text("en", "Party record version"), Text("et", "Osapoole kirje versioon")]
    public const string Version = "party.version";

    /// <summary>
    /// The facts of a posted document's party snapshot, in the order name, registration number, VAT number,
    /// address, version; a missing value is left out, and a document without a snapshot gives none.
    /// </summary>
    /// <param name="snapshot">The document's snapshot, or null.</param>
    /// <param name="document">The posted document's stream, the source of every fact.</param>
    public static IReadOnlyList<ExplainFact> Of(PartySnapshot? snapshot, StreamId document)
    {
        if (snapshot is null)
        {
            return [];
        }

        var facts = new List<ExplainFact> { new(Name, Label(Name), snapshot.Name, document) };
        Add(RegistrationNumber, snapshot.RegistrationNumber);
        Add(VatNumber, snapshot.VatNumber);
        Add(Address, snapshot.PrintedAddress ?? snapshot.Address);
        facts.Add(new(Version, Label(Version), snapshot.Version.ToString(System.Globalization.CultureInfo.InvariantCulture), document));
        return facts;

        static string Label(string code) => CodeTexts.Of(typeof(PartySnapshotFacts), code);

        void Add(string code, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                facts.Add(new(code, Label(code), value, document));
            }
        }
    }
}
