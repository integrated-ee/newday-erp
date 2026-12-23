using System.Text.Json.Serialization;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Sales;

/// <summary>
/// Creates a customer of the context's company: version 1 of its master-data record. The customer id is
/// chosen by the caller (it is the command's subject, like a company id), so a retry creates nothing new.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="CustomerId">The new customer's id; not empty, unique in the company.</param>
/// <param name="Name">The customer's name; required.</param>
/// <param name="PostingGroup">The customer posting group, e.g. <c>DOMESTIC</c>: decides the receivables account and, with each line's product group, the revenue account. Must exist.</param>
/// <param name="PaymentTermsDays">Days from the document date to the due date, 0–999; 0 means due on the document date. Left out (null), the customer gets <see cref="SalesDefaults.PaymentTermsDays"/>.</param>
/// <param name="RegistrationNumber">The business register code; optional.</param>
/// <param name="VatNumber">The VAT (tax) registration number; optional.</param>
/// <param name="Address">The street line of the address, or the whole address as one text; optional. Documents print it followed by the other address parts, unless it already holds them (<see cref="BuyerAddresses.Printed"/>).</param>
/// <param name="VatTreatment">The VAT treatment; required (the contract requires it; null is refused with <see cref="SalesErrors.CustomerVatTreatmentRequired"/>, spec vat-from-item decision 5). <see cref="PartyVatTreatment.Eu"/> needs a VAT number (T5-T7).</param>
/// <param name="Email">The e-mail address (one); optional (spec slice-4/parties decision 2).</param>
/// <param name="Phone">The phone number; optional.</param>
/// <param name="ContactName">The contact person; optional.</param>
/// <param name="PostalCode">The postal code; optional.</param>
/// <param name="City">The city; optional.</param>
/// <param name="CountryCode">The country, ISO 3166-1 alpha-2; optional, stored upper case.</param>
/// <param name="LanguageCode">The language, ISO 639-1 (e.g. <c>en</c>); optional, stored lower case.</param>
/// <param name="Custom">The company's custom field values of the customer (spec slice-4/custom-fields); defaults fill what is left out.</param>
/// <param name="NaturalPerson">True for a natural person (a sole trader with a registration number), false for a legal person; null: derived (no registration or VAT number means a natural person). Decides whether the customer can be erased (spec personal-data decision 1).</param>
/// <param name="Street2">
/// The second address line; optional (spec docs/specs/invoice-logo-and-address.md decision A1). Left out of the JSON while
/// null, like <paramref name="Region"/>, so the fingerprint of a command without them does not change.
/// </param>
/// <param name="Region">The region; optional (spec docs/specs/invoice-logo-and-address.md decision A1).</param>
[ContractName("customer.create")]
[ConsequenceClass(ConsequenceClass.PaymentTerms)]
[ConsequenceClass(ConsequenceClass.VatNumber)]
[ConsequenceClass(ConsequenceClass.Address)]
[Keywords("en", "new customer", "client")]
[Keywords("et", "uus klient", "ostja")]
[Label("en", "Create customer")]
[Label("et", "Loo klient")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record CreateCustomer(
    Guid CommandId,
    [Label("en", "Customer"), Label("et", "Klient"), NewId] Guid CustomerId,
    [PersonalData("customer", nameof(CustomerId))] [Label("en", "Name"), Label("et", "Nimi")] string Name,
    [Label("en", "Posting group"), Label("et", "Konteerimisgrupp"), Reference(FinanceReadNames.CustomerPostingGroup)] string PostingGroup,
    [Label("en", "Payment terms (days)"), Label("et", "Maksetähtaeg (päeva)"), Hint("en", "Left empty, the customer gets 14 days."), Hint("et", "Tühjaks jättes saab klient 14 päeva.")] int? PaymentTermsDays = null,
    [PersonalData("customer", nameof(CustomerId))] [Label("en", "Registration number"), Label("et", "Registrikood")] string? RegistrationNumber = null,
    [PersonalData("customer", nameof(CustomerId))] [Label("en", "VAT number"), Label("et", "KMKR number")] string? VatNumber = null,
    [PersonalData("customer", nameof(CustomerId))] [Label("en", "Address"), Label("et", "Aadress"), Hint("en", "Only the street and house. Postal code, city and region have their own fields."), Hint("et", "Ainult tänav ja maja. Postiindeksil, linnal ja maakonnal on oma väljad.")] string? Address = null,
    [Label("en", "VAT treatment"), Label("et", "Käibemaksukohtlemine"), Hint("en", "Required: domestic, EU or outside the EU. It decides which tax category a line without one gets. EU needs the VAT number."), Hint("et", "Kohustuslik: kodumaine, EL või väljaspool EL-i. Selle järgi saab maksukategooriata rida oma maksukategooria. EL nõuab KMKR numbrit."), RequiredInContract] PartyVatTreatment? VatTreatment = null,
    [PersonalData("customer", nameof(CustomerId))] [Label("en", "E-mail"), Label("et", "E-post")] string? Email = null,
    [PersonalData("customer", nameof(CustomerId))] [Label("en", "Phone"), Label("et", "Telefon")] string? Phone = null,
    [PersonalData("customer", nameof(CustomerId))] [Label("en", "Contact person"), Label("et", "Kontaktisik")] string? ContactName = null,
    [PersonalData("customer", nameof(CustomerId))] [Label("en", "Postal code"), Label("et", "Postiindeks")] string? PostalCode = null,
    [PersonalData("customer", nameof(CustomerId))] [Label("en", "City"), Label("et", "Linn")] string? City = null,
    [Label("en", "Country"), Label("et", "Riik"), Hint("en", "Two-letter ISO 3166 country code."), Hint("et", "Kahetäheline ISO 3166 riigikood."), Reference(FinanceReadNames.Country)] string? CountryCode = null,
    [Label("en", "Language"), Label("et", "Keel"), Hint("en", "Two-letter ISO language code, e.g. en."), Hint("et", "Kahetäheline ISO keelekood, nt en.")] string? LanguageCode = null,
    [AgentVisible("custom field values a principal of the company entered")] [UnattributedPersonalData("custom field values (spec slice-4/custom-fields): JSON values the company defines, so they can hold a person's data, but the inventory does not walk them yet; erasure and export do not reach them (a later increment)")] [Label("en", "Custom fields"), Label("et", "Lisaväljad"), CustomFields("customer")] CustomValues? Custom = null,
    [Label("en", "Natural person"), Label("et", "Füüsiline isik"), Hint("en", "Left empty, a customer without a registration or VAT number is a natural person (its data is personal data). Set it for a sole trader."), Hint("et", "Tühjaks jättes on registri- ja KMKR numbrita klient füüsiline isik (tema andmed on isikuandmed). Märgi füüsilisest isikust ettevõtjale.")] bool? NaturalPerson = null,
    [PersonalData("customer", nameof(CustomerId))] [Label("en", "Address line 2"), Label("et", "Aadressi 2. rida")] [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Street2 = null,
    [PersonalData("customer", nameof(CustomerId))] [Label("en", "Region"), Label("et", "Maakond")] [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Region = null) : Command(CommandId);

/// <summary>Defaults of the sales module until a sales setup record holds them per company (ADR 0009 item 6).</summary>
public static class SalesDefaults
{
    /// <summary>Payment terms of a customer created without them: 14 days.</summary>
    public const int PaymentTermsDays = 14;
}

/// <summary>
/// Changes a customer. A member left out keeps its value; an optional member given as null clears it (the
/// registration number, VAT number and address become empty, payment terms fall back to
/// <see cref="SalesDefaults.PaymentTermsDays"/>); an empty text clears too. Agents send only what changes.
/// Every accepted change makes a new version; a change that changes nothing is accepted and saves nothing.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="CustomerId">The customer.</param>
/// <param name="Name">The new name, or null (or left out) to keep it; must not be empty.</param>
/// <param name="PostingGroup">The new posting group, or null (or left out) to keep it; must exist.</param>
/// <param name="PaymentTermsDays">The new payment terms in days (0–999); null for the default of 14 days; left out to keep them.</param>
/// <param name="RegistrationNumber">The new registration number; null or empty to clear it; left out to keep it.</param>
/// <param name="VatNumber">The new VAT number; null or empty to clear it; left out to keep it.</param>
/// <param name="Address">The new street line, or the whole address as one text; null or empty to clear it; left out to keep it.</param>
/// <param name="ExpectedVersion">The version the caller edited; when given and not the current one, the command is refused. Null skips the check.</param>
/// <param name="VatTreatment">The VAT treatment; null (or left out) keeps it. <see cref="PartyVatTreatment.Eu"/> needs a VAT number (spec vat-from-item T5-T7).</param>
/// <param name="Email">The new e-mail address; null or empty to clear it; left out to keep it (spec slice-4/parties decision 2).</param>
/// <param name="Phone">The new phone number; null or empty to clear it; left out to keep it.</param>
/// <param name="ContactName">The new contact person; null or empty to clear it; left out to keep it.</param>
/// <param name="PostalCode">The new postal code; null or empty to clear it; left out to keep it.</param>
/// <param name="City">The new city; null or empty to clear it; left out to keep it.</param>
/// <param name="CountryCode">The new country (ISO 3166-1 alpha-2); null or empty to clear it; left out to keep it.</param>
/// <param name="LanguageCode">The new language (ISO 639-1); null or empty to clear it; left out to keep it.</param>
/// <param name="Blocked">True blocks the customer for new invoices, false unblocks it, null (or left out) keeps it (decision 5).</param>
/// <param name="Custom">Custom field values to change (spec slice-4/custom-fields): a key left out keeps its value, a key given as null clears it.</param>
/// <param name="NaturalPerson">Whether the customer is a natural person; left out keeps it, given as null derives it again (spec personal-data decision 1).</param>
/// <param name="Street2">The new second address line; left out keeps it, null or blank clears it.</param>
/// <param name="Region">The new region; left out keeps it, null or blank clears it.</param>
[ContractName("customer.update")]
[ConsequenceClass(ConsequenceClass.PaymentTerms)]
[ConsequenceClass(ConsequenceClass.VatNumber)]
[ConsequenceClass(ConsequenceClass.Address)]
[Label("en", "Change customer")]
[Label("et", "Muuda klienti")]
[Hint("en", "Fields left out keep their values. Registration number, VAT number and address given as null are cleared; payment terms given as null return to 14 days; name and posting group keep their values on null.")]
[Hint("et", "Saatmata väljad jäävad samaks. Registrikood, KMKR number ja aadress tühjendatakse, kui need saadetakse nullina; null maksetähtaeg muutub 14 päevaks; nimi ja konteerimisgrupp jäävad nulli korral samaks.")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record UpdateCustomer(
    Guid CommandId,
    [Label("en", "Customer"), Label("et", "Klient"), Reference(SalesReadNames.Customer)] Guid CustomerId,
    [PersonalData("customer", nameof(CustomerId))] [Label("en", "Name"), Label("et", "Nimi")] string? Name = null,
    [Label("en", "Posting group"), Label("et", "Konteerimisgrupp"), Reference(FinanceReadNames.CustomerPostingGroup)] string? PostingGroup = null,
    [Label("en", "Payment terms (days)"), Label("et", "Maksetähtaeg (päeva)"), Hint("en", "Left empty, the customer gets 14 days."), Hint("et", "Tühjaks jättes saab klient 14 päeva.")] Optional<int?>? PaymentTermsDays = null,
    [PersonalData("customer", nameof(CustomerId))] [Label("en", "Registration number"), Label("et", "Registrikood")] Optional<string?>? RegistrationNumber = null,
    [PersonalData("customer", nameof(CustomerId))] [Label("en", "VAT number"), Label("et", "KMKR number")] Optional<string?>? VatNumber = null,
    [PersonalData("customer", nameof(CustomerId))] [Label("en", "Address"), Label("et", "Aadress"), Hint("en", "Only the street and house. Postal code, city and region have their own fields."), Hint("et", "Ainult tänav ja maja. Postiindeksil, linnal ja maakonnal on oma väljad.")] Optional<string?>? Address = null,
    [Label("en", "Expected version"), Label("et", "Oodatav versioon")] long? ExpectedVersion = null,
    [Label("en", "VAT treatment"), Label("et", "Käibemaksukohtlemine"), Hint("en", "Left empty, the customer keeps its treatment. EU needs the VAT number."), Hint("et", "Tühjaks jättes jääb kliendi käibemaksukohtlemine samaks. EL nõuab KMKR numbrit.")] PartyVatTreatment? VatTreatment = null,
    [PersonalData("customer", nameof(CustomerId))] [Label("en", "E-mail"), Label("et", "E-post")] Optional<string?>? Email = null,
    [PersonalData("customer", nameof(CustomerId))] [Label("en", "Phone"), Label("et", "Telefon")] Optional<string?>? Phone = null,
    [PersonalData("customer", nameof(CustomerId))] [Label("en", "Contact person"), Label("et", "Kontaktisik")] Optional<string?>? ContactName = null,
    [PersonalData("customer", nameof(CustomerId))] [Label("en", "Postal code"), Label("et", "Postiindeks")] Optional<string?>? PostalCode = null,
    [PersonalData("customer", nameof(CustomerId))] [Label("en", "City"), Label("et", "Linn")] Optional<string?>? City = null,
    [Label("en", "Country"), Label("et", "Riik"), Hint("en", "Two-letter ISO 3166 country code."), Hint("et", "Kahetäheline ISO 3166 riigikood."), Reference(FinanceReadNames.Country)] Optional<string?>? CountryCode = null,
    [Label("en", "Language"), Label("et", "Keel"), Hint("en", "Two-letter ISO language code, e.g. en."), Hint("et", "Kahetäheline ISO keelekood, nt en.")] Optional<string?>? LanguageCode = null,
    [Label("en", "Blocked"), Label("et", "Blokeeritud"), Hint("en", "A blocked customer gets no new invoices; credit memos and payments still work."), Hint("et", "Blokeeritud kliendile ei saa uusi arveid teha; kreeditarved ja maksed toimivad.")] bool? Blocked = null,
    [AgentVisible("custom field values a principal of the company entered")] [UnattributedPersonalData("custom field values (spec slice-4/custom-fields): JSON values the company defines, so they can hold a person's data, but the inventory does not walk them yet; erasure and export do not reach them (a later increment)")] [Label("en", "Custom fields"), Label("et", "Lisaväljad"), CustomFields("customer", Partial = true)] CustomValues? Custom = null,
    [Label("en", "Natural person"), Label("et", "Füüsiline isik"), Hint("en", "Left empty, a customer without a registration or VAT number is a natural person (its data is personal data). Set it for a sole trader."), Hint("et", "Tühjaks jättes on registri- ja KMKR numbrita klient füüsiline isik (tema andmed on isikuandmed). Märgi füüsilisest isikust ettevõtjale.")] Optional<bool?>? NaturalPerson = null,
    [PersonalData("customer", nameof(CustomerId))] [Label("en", "Address line 2"), Label("et", "Aadressi 2. rida")] Optional<string?>? Street2 = null,
    [PersonalData("customer", nameof(CustomerId))] [Label("en", "Region"), Label("et", "Maakond")] Optional<string?>? Region = null) : Command(CommandId);

/// <summary>
/// Sets a customer's master data back to an earlier version, by command: the result is a new version
/// equal to the old one apart from its version number (history is kept, never rewritten). Restoring a
/// version equal to the current data saves nothing. The customer-scoped form of the kernel's
/// <c>record.restore-version</c>.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="CustomerId">The customer.</param>
/// <param name="Version">The version to restore, from 1 to the current version.</param>
/// <param name="ExpectedVersion">The version the caller looked at; when given and not the current one, the command is refused. Null skips the check.</param>
[ContractName("customer.restore-version")]
[ConsequenceClass(ConsequenceClass.PaymentTerms)]
[ConsequenceClass(ConsequenceClass.VatNumber)]
[ConsequenceClass(ConsequenceClass.Address)]
[Label("en", "Restore customer version")]
[Label("et", "Taasta kliendi versioon")]
public sealed record RestoreCustomerVersion(
    Guid CommandId,
    [Label("en", "Customer"), Label("et", "Klient"), Reference(SalesReadNames.Customer)] Guid CustomerId,
    [Label("en", "Version"), Label("et", "Versioon")] long Version,
    [Label("en", "Expected version"), Label("et", "Oodatav versioon")] long? ExpectedVersion = null) : Command(CommandId);

/// <summary>
/// A customer: a versioned master-data record (<see cref="SalesStreams.Customer"/>). Every save is a new
/// version in the kernel's change log, which is the customer's history; <see cref="Version"/> is that
/// record version.
/// </summary>
/// <param name="CustomerId">The customer's id.</param>
/// <param name="Name">The name.</param>
/// <param name="PostingGroup">The customer posting group.</param>
/// <param name="PaymentTermsDays">Payment terms in days.</param>
/// <param name="RegistrationNumber">The registration number, or null.</param>
/// <param name="VatNumber">The VAT number, or null.</param>
/// <param name="Address">The street line, or the whole address as one text; or null.</param>
/// <param name="Version">1 after creation, plus one per change.</param>
/// <param name="VatTreatment">The VAT treatment in effect; null for a state stored before treatments existed, or for a customer created by an agent, a plugin or the system until a person accepts its proposal: no treatment, never read as domestic (spec vat-from-item decision 5, T35; vat-treatment-person-only decision 4).</param>
/// <param name="PendingVatTreatment">A proposed treatment awaiting a person's <c>customer.accept-vat-treatment</c>, or null when nothing is pending (spec vat-treatment-person-only decision 9). Never used for posting.</param>
/// <param name="Number">The customer number drawn from series <see cref="SalesNumberSeries.Customer"/> at creation (e.g. <c>C-0001</c>); never changes; null for a customer stored before numbers existed (spec slice-4/parties decision 1).</param>
/// <param name="Email">The e-mail address, or null.</param>
/// <param name="Phone">The phone number, or null.</param>
/// <param name="ContactName">The contact person, or null.</param>
/// <param name="PostalCode">The postal code, or null.</param>
/// <param name="City">The city, or null.</param>
/// <param name="CountryCode">The country, ISO 3166-1 alpha-2 upper case, or null.</param>
/// <param name="LanguageCode">The language, ISO 639-1 lower case, or null.</param>
/// <param name="Blocked">True when the customer gets no new invoices (decision 5).</param>
/// <param name="Custom">The company's custom field values (spec slice-4/custom-fields), or null when none; values of removed fields stay.</param>
/// <param name="NaturalPerson">Whether the customer is a natural person; null: derived from having no registration or VAT number (spec personal-data decision 1).</param>
/// <param name="Street2">The second address line, or null.</param>
/// <param name="Region">The region, or null.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record CustomerState(
    Guid CustomerId,
    [PersonalData("customer", nameof(CustomerId))] string Name,
    string PostingGroup,
    int PaymentTermsDays,
    [PersonalData("customer", nameof(CustomerId))] string? RegistrationNumber,
    [PersonalData("customer", nameof(CustomerId))] string? VatNumber,
    [PersonalData("customer", nameof(CustomerId))] string? Address,
    long Version,
    PartyVatTreatment? VatTreatment = null,
    PartyVatTreatment? PendingVatTreatment = null,
    string? Number = null,
    [PersonalData("customer", nameof(CustomerId))] string? Email = null,
    [PersonalData("customer", nameof(CustomerId))] string? Phone = null,
    [PersonalData("customer", nameof(CustomerId))] string? ContactName = null,
    [PersonalData("customer", nameof(CustomerId))] string? PostalCode = null,
    [PersonalData("customer", nameof(CustomerId))] string? City = null,
    string? CountryCode = null,
    string? LanguageCode = null,
    bool Blocked = false,
    [AgentVisible("custom field values a principal of the company entered")] [UnattributedPersonalData("custom field values (spec slice-4/custom-fields): JSON values the company defines, so they can hold a person's data, but the inventory does not walk them yet; erasure and export do not reach them (a later increment)")] CustomValues? Custom = null,
    bool? NaturalPerson = null,
    [PersonalData("customer", nameof(CustomerId))] string? Street2 = null,
    [PersonalData("customer", nameof(CustomerId))] string? Region = null)
{
    /// <summary>The customer as the tax category defaulter sees it (spec vat-from-item decisions 11 and 12).</summary>
    public TaxParty TaxParty() =>
        new(
            VatTreatment,
            Finance.TaxParty.Business(RegistrationNumber, VatNumber),
            SalesErrors.CustomerVatTreatmentRequired,
            SalesRules.Name<UpdateCustomer>(),
            "customer",
            PendingVatTreatment,
            SalesRules.Name<AcceptCustomerVatTreatment>());
}
