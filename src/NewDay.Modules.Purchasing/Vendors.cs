using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Purchasing;

/// <summary>
/// A bank account of a vendor: an IBAN (ISO 13616, with its mod-97 check digits) and optionally a BIC
/// (ISO 9362). Stored as entered without spaces, in upper case.
/// </summary>
/// <param name="Iban">The IBAN; spaces are ignored, letters may be lower case.</param>
/// <param name="Bic">The BIC (8 or 11 characters), or null.</param>
public sealed record VendorBankAccount(
    [Label("en", "IBAN"), Label("et", "IBAN")] string Iban,
    [Label("en", "BIC"), Label("et", "BIC")] string? Bic = null);

/// <summary>
/// Creates a vendor of the context's company: version 1 of its master-data record. The vendor id is chosen
/// by the caller (it is the command's subject), so a retry creates nothing new. Bank accounts given here do
/// not take effect: they become the vendor's pending bank account change, which a person confirms with
/// <c>vendor.confirm-bank-account-change</c> (spec purchases P11).
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="VendorId">The new vendor's id; not empty, unique in the company.</param>
/// <param name="Name">The vendor's name; required.</param>
/// <param name="PostingGroup">The vendor posting group, e.g. <c>DOMESTIC</c>: decides the payables account. Must exist.</param>
/// <param name="PaymentTermsDays">Days from the vendor's invoice date to the due date, 0–999. Left out (null), the vendor gets <see cref="PurchaseDefaults.PaymentTermsDays"/>.</param>
/// <param name="RegistrationNumber">The business register code; optional.</param>
/// <param name="VatNumber">The VAT (tax) registration number; optional.</param>
/// <param name="Address">The postal address as one text; optional.</param>
/// <param name="BankAccounts">Bank accounts to propose; they stay pending until a person confirms them. Null or empty for none.</param>
/// <param name="VatTreatment">The VAT treatment; required (the contract requires it; null is refused with <see cref="PurchaseErrors.VendorVatTreatmentRequired"/>, spec vat-from-item decision 5). <see cref="PartyVatTreatment.Eu"/> needs a VAT number (T5-T7).</param>
/// <param name="Email">The e-mail address (one); optional (spec slice-4/parties decision 2).</param>
/// <param name="Phone">The phone number; optional.</param>
/// <param name="ContactName">The contact person; optional.</param>
/// <param name="PostalCode">The postal code; optional.</param>
/// <param name="City">The city; optional.</param>
/// <param name="CountryCode">The country, ISO 3166-1 alpha-2; optional, stored upper case.</param>
/// <param name="LanguageCode">The language, ISO 639-1 (e.g. <c>en</c>); optional, stored lower case.</param>
/// <param name="Custom">The company's custom field values of the vendor (spec slice-4/custom-fields); defaults fill what is left out.</param>
/// <param name="NaturalPerson">True for a natural person (a sole trader with a registration number), false for a legal person; null: derived (no registration or VAT number means a natural person). Decides whether the vendor can be erased (spec personal-data decision 1).</param>
[ContractName("vendor.create")]
[ConsequenceClass(ConsequenceClass.BankAccount)]
[ConsequenceClass(ConsequenceClass.PaymentTerms)]
[ConsequenceClass(ConsequenceClass.VatNumber)]
[ConsequenceClass(ConsequenceClass.Address)]
[Keywords("en", "new vendor", "supplier")]
[Keywords("et", "uus hankija", "tarnija")]
[Label("en", "Create vendor")]
[Label("et", "Loo hankija")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record CreateVendor(
    Guid CommandId,
    [Label("en", "Vendor"), Label("et", "Hankija"), NewId] Guid VendorId,
    [PersonalData("vendor", nameof(VendorId))] [Label("en", "Name"), Label("et", "Nimi")] string Name,
    [Label("en", "Posting group"), Label("et", "Konteerimisgrupp"), Reference(PurchaseReadNames.VendorPostingGroup)] string PostingGroup,
    [Label("en", "Payment terms (days)"), Label("et", "Maksetähtaeg (päeva)"), Hint("en", "Left empty, the vendor gets 14 days."), Hint("et", "Tühjaks jättes saab hankija 14 päeva.")] int? PaymentTermsDays = null,
    [PersonalData("vendor", nameof(VendorId))] [Label("en", "Registration number"), Label("et", "Registrikood")] string? RegistrationNumber = null,
    [PersonalData("vendor", nameof(VendorId))] [Label("en", "VAT number"), Label("et", "KMKR number")] string? VatNumber = null,
    [PersonalData("vendor", nameof(VendorId))] [Label("en", "Address"), Label("et", "Aadress")] string? Address = null,
    [Label("en", "Bank accounts"), Label("et", "Pangakontod"), Hint("en", "Take effect once a person confirms them."), Hint("et", "Jõustuvad, kui inimene need kinnitab.")] IReadOnlyList<VendorBankAccount>? BankAccounts = null,
    [Label("en", "VAT treatment"), Label("et", "Käibemaksukohtlemine"), Hint("en", "Required: domestic, EU or outside the EU. It decides which tax category a line without one gets. EU needs the VAT number."), Hint("et", "Kohustuslik: kodumaine, EL või väljaspool EL-i. Selle järgi saab maksukategooriata rida oma maksukategooria. EL nõuab KMKR numbrit."), RequiredInContract] PartyVatTreatment? VatTreatment = null,
    [PersonalData("vendor", nameof(VendorId))] [Label("en", "E-mail"), Label("et", "E-post")] string? Email = null,
    [PersonalData("vendor", nameof(VendorId))] [Label("en", "Phone"), Label("et", "Telefon")] string? Phone = null,
    [PersonalData("vendor", nameof(VendorId))] [Label("en", "Contact person"), Label("et", "Kontaktisik")] string? ContactName = null,
    [PersonalData("vendor", nameof(VendorId))] [Label("en", "Postal code"), Label("et", "Postiindeks")] string? PostalCode = null,
    [PersonalData("vendor", nameof(VendorId))] [Label("en", "City"), Label("et", "Linn")] string? City = null,
    [Label("en", "Country"), Label("et", "Riik"), Hint("en", "Two-letter ISO 3166 country code."), Hint("et", "Kahetäheline ISO 3166 riigikood."), Reference(FinanceReadNames.Country)] string? CountryCode = null,
    [Label("en", "Language"), Label("et", "Keel"), Hint("en", "Two-letter ISO language code, e.g. en."), Hint("et", "Kahetäheline ISO keelekood, nt en.")] string? LanguageCode = null,
    [AgentVisible("custom field values a principal of the company entered")] [UnattributedPersonalData("custom field values (spec slice-4/custom-fields): JSON values the company defines, so they can hold a person's data, but the inventory does not walk them yet; erasure and export do not reach them (a later increment)")] [Label("en", "Custom fields"), Label("et", "Lisaväljad"), CustomFields("vendor")] CustomValues? Custom = null,
    [Label("en", "Natural person"), Label("et", "Füüsiline isik"), Hint("en", "Left empty, a vendor without a registration or VAT number is a natural person (its data is personal data). Set it for a sole trader."), Hint("et", "Tühjaks jättes on registri- ja KMKR numbrita hankija füüsiline isik (tema andmed on isikuandmed). Märgi füüsilisest isikust ettevõtjale.")] bool? NaturalPerson = null) : Command(CommandId);

/// <summary>Defaults of the purchasing module until a purchase setup record holds them per company.</summary>
public static class PurchaseDefaults
{
    /// <summary>Payment terms of a vendor created without them: 14 days, as for customers.</summary>
    public const int PaymentTermsDays = 14;
}

/// <summary>
/// Changes a vendor. A member left out keeps its value; the registration number, VAT number and address
/// given as null (or empty) are cleared, and payment terms given as null fall back to
/// <see cref="PurchaseDefaults.PaymentTermsDays"/>; name and posting group keep their value on null. Bank accounts are not changed here: use
/// <c>vendor.request-bank-account-change</c>. A change that changes nothing saves nothing.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="VendorId">The vendor.</param>
/// <param name="Name">The new name, or null to keep it; must not be empty.</param>
/// <param name="PostingGroup">The new posting group, or null to keep it; must exist.</param>
/// <param name="PaymentTermsDays">The new payment terms in days (0–999); null for the default of 14 days; left out to keep them.</param>
/// <param name="RegistrationNumber">The new registration number; null or empty to clear it; left out to keep it.</param>
/// <param name="VatNumber">The new VAT number; null or empty to clear it; left out to keep it.</param>
/// <param name="Address">The new address; null or empty to clear it; left out to keep it.</param>
/// <param name="ExpectedVersion">The version the caller edited; when given and not the current one, the command is refused. Null skips the check.</param>
/// <param name="VatTreatment">The VAT treatment; null (or left out) keeps it. <see cref="PartyVatTreatment.Eu"/> needs a VAT number (spec vat-from-item T5-T7).</param>
/// <param name="Email">The new e-mail address; null or empty to clear it; left out to keep it (spec slice-4/parties decision 2).</param>
/// <param name="Phone">The new phone number; null or empty to clear it; left out to keep it.</param>
/// <param name="ContactName">The new contact person; null or empty to clear it; left out to keep it.</param>
/// <param name="PostalCode">The new postal code; null or empty to clear it; left out to keep it.</param>
/// <param name="City">The new city; null or empty to clear it; left out to keep it.</param>
/// <param name="CountryCode">The new country (ISO 3166-1 alpha-2); null or empty to clear it; left out to keep it.</param>
/// <param name="LanguageCode">The new language (ISO 639-1); null or empty to clear it; left out to keep it.</param>
/// <param name="Blocked">True blocks the vendor for new purchase invoices, false unblocks it, null (or left out) keeps it (decision 5).</param>
/// <param name="Custom">Custom field values to change (spec slice-4/custom-fields): a key left out keeps its value, a key given as null clears it.</param>
/// <param name="NaturalPerson">Whether the vendor is a natural person; left out keeps it, given as null derives it again (spec personal-data decision 1).</param>
[ContractName("vendor.update")]
[ConsequenceClass(ConsequenceClass.PaymentTerms)]
[ConsequenceClass(ConsequenceClass.VatNumber)]
[ConsequenceClass(ConsequenceClass.Address)]
[Label("en", "Change vendor")]
[Label("et", "Muuda hankijat")]
[Hint("en", "Fields left out keep their values. Registration number, VAT number and address given as null are cleared; payment terms given as null return to 14 days; name and posting group keep their values on null.")]
[Hint("et", "Saatmata väljad jäävad samaks. Registrikood, KMKR number ja aadress tühjendatakse, kui need saadetakse nullina; null maksetähtaeg muutub 14 päevaks; nimi ja konteerimisgrupp jäävad nulli korral samaks.")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record UpdateVendor(
    Guid CommandId,
    [Label("en", "Vendor"), Label("et", "Hankija"), Reference(PurchaseReadNames.Vendor)] Guid VendorId,
    [PersonalData("vendor", nameof(VendorId))] [Label("en", "Name"), Label("et", "Nimi")] string? Name = null,
    [Label("en", "Posting group"), Label("et", "Konteerimisgrupp"), Reference(PurchaseReadNames.VendorPostingGroup)] string? PostingGroup = null,
    [Label("en", "Payment terms (days)"), Label("et", "Maksetähtaeg (päeva)"), Hint("en", "Left empty, the vendor gets 14 days."), Hint("et", "Tühjaks jättes saab hankija 14 päeva.")] Optional<int?>? PaymentTermsDays = null,
    [PersonalData("vendor", nameof(VendorId))] [Label("en", "Registration number"), Label("et", "Registrikood")] Optional<string?>? RegistrationNumber = null,
    [PersonalData("vendor", nameof(VendorId))] [Label("en", "VAT number"), Label("et", "KMKR number")] Optional<string?>? VatNumber = null,
    [PersonalData("vendor", nameof(VendorId))] [Label("en", "Address"), Label("et", "Aadress")] Optional<string?>? Address = null,
    [Label("en", "Expected version"), Label("et", "Oodatav versioon")] long? ExpectedVersion = null,
    [Label("en", "VAT treatment"), Label("et", "Käibemaksukohtlemine"), Hint("en", "Left empty, the vendor keeps its treatment. EU needs the VAT number."), Hint("et", "Tühjaks jättes jääb hankija käibemaksukohtlemine samaks. EL nõuab KMKR numbrit.")] PartyVatTreatment? VatTreatment = null,
    [PersonalData("vendor", nameof(VendorId))] [Label("en", "E-mail"), Label("et", "E-post")] Optional<string?>? Email = null,
    [PersonalData("vendor", nameof(VendorId))] [Label("en", "Phone"), Label("et", "Telefon")] Optional<string?>? Phone = null,
    [PersonalData("vendor", nameof(VendorId))] [Label("en", "Contact person"), Label("et", "Kontaktisik")] Optional<string?>? ContactName = null,
    [PersonalData("vendor", nameof(VendorId))] [Label("en", "Postal code"), Label("et", "Postiindeks")] Optional<string?>? PostalCode = null,
    [PersonalData("vendor", nameof(VendorId))] [Label("en", "City"), Label("et", "Linn")] Optional<string?>? City = null,
    [Label("en", "Country"), Label("et", "Riik"), Hint("en", "Two-letter ISO 3166 country code."), Hint("et", "Kahetäheline ISO 3166 riigikood."), Reference(FinanceReadNames.Country)] Optional<string?>? CountryCode = null,
    [Label("en", "Language"), Label("et", "Keel"), Hint("en", "Two-letter ISO language code, e.g. en."), Hint("et", "Kahetäheline ISO keelekood, nt en.")] Optional<string?>? LanguageCode = null,
    [Label("en", "Blocked"), Label("et", "Blokeeritud"), Hint("en", "A blocked vendor gets no new purchase invoices; credit memos and payments still work."), Hint("et", "Blokeeritud hankijalt ei saa uusi ostuarveid kirjendada; kreeditarved ja maksed toimivad.")] bool? Blocked = null,
    [AgentVisible("custom field values a principal of the company entered")] [UnattributedPersonalData("custom field values (spec slice-4/custom-fields): JSON values the company defines, so they can hold a person's data, but the inventory does not walk them yet; erasure and export do not reach them (a later increment)")] [Label("en", "Custom fields"), Label("et", "Lisaväljad"), CustomFields("vendor", Partial = true)] CustomValues? Custom = null,
    [Label("en", "Natural person"), Label("et", "Füüsiline isik"), Hint("en", "Left empty, a vendor without a registration or VAT number is a natural person (its data is personal data). Set it for a sole trader."), Hint("et", "Tühjaks jättes on registri- ja KMKR numbrita hankija füüsiline isik (tema andmed on isikuandmed). Märgi füüsilisest isikust ettevõtjale.")] Optional<bool?>? NaturalPerson = null) : Command(CommandId);

/// <summary>
/// Sets a vendor's master data back to an earlier version, by command: the result is a new version equal to
/// the old one apart from its version number, its bank accounts and its pending bank account change, which
/// stay as they are (a restore never brings back an old bank account). The vendor-scoped form of the
/// kernel's <c>record.restore-version</c>.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="VendorId">The vendor.</param>
/// <param name="Version">The version to restore, from 1 to the current version.</param>
/// <param name="ExpectedVersion">The version the caller looked at; when given and not the current one, the command is refused. Null skips the check.</param>
[ContractName("vendor.restore-version")]
[ConsequenceClass(ConsequenceClass.PaymentTerms)]
[ConsequenceClass(ConsequenceClass.VatNumber)]
[ConsequenceClass(ConsequenceClass.Address)]
[Label("en", "Restore vendor version")]
[Label("et", "Taasta hankija versioon")]
public sealed record RestoreVendorVersion(
    Guid CommandId,
    [Label("en", "Vendor"), Label("et", "Hankija"), Reference(PurchaseReadNames.Vendor)] Guid VendorId,
    [Label("en", "Version"), Label("et", "Versioon")] long Version,
    [Label("en", "Expected version"), Label("et", "Oodatav versioon")] long? ExpectedVersion = null) : Command(CommandId);

/// <summary>
/// Asks for a change of a vendor's bank accounts: <paramref name="BankAccounts"/> is the whole new list (empty
/// removes them all). It never takes effect by itself: it becomes the vendor's pending change, which a person
/// confirms or anyone rejects. Refused while another change is pending. A list equal to the accounts in
/// effect, with nothing pending, saves nothing.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="VendorId">The vendor.</param>
/// <param name="BankAccounts">The vendor's bank accounts as they should be; required (an empty list removes them all).</param>
/// <param name="ExpectedVersion">The version the caller looked at; when given and not the current one, the command is refused. Null skips the check.</param>
[ContractName("vendor.request-bank-account-change")]
[RequiresReason]
[Label("en", "Request bank account change")]
[Label("et", "Taotle pangakonto muutmist")]
public sealed record RequestVendorBankAccountChange(
    Guid CommandId,
    [Label("en", "Vendor"), Label("et", "Hankija"), Reference(PurchaseReadNames.Vendor)] Guid VendorId,
    [Label("en", "Bank accounts"), Label("et", "Pangakontod")] IReadOnlyList<VendorBankAccount> BankAccounts,
    [Label("en", "Expected version"), Label("et", "Oodatav versioon")] long? ExpectedVersion = null) : Command(CommandId);

/// <summary>
/// Confirms a vendor's pending bank account change: the pending list becomes the vendor's bank accounts. Only
/// a person signed in now may confirm (the kernel refuses anyone else, #859), and only the version the person looked
/// at, so a change swapped in afterwards cannot ride on the confirmation. Four-eyes (spec
/// docs/specs/slice-3/bank.md B84–B95): the latest callback recorded for the change must be <see cref="CallbackOutcome.Confirmed"/>
/// and to the vendor's callback phone as it is now, and the confirmer must be neither the person who requested the
/// change nor the one who recorded that callback. A step-up command: the person must have signed in within 15 minutes.
/// These are module rules until the policy engine (#32) takes them over as policies.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="VendorId">The vendor.</param>
/// <param name="ExpectedVersion">The vendor version the person looked at, with the pending change on it; required.</param>
[ContractName("vendor.confirm-bank-account-change")]
[RequiresReason]
[RequiresRecentSignIn]
[RequiresSignedInPerson(PurchaseErrors.VendorBankAccountChangeNeedsPerson, "confirm-by-person")]
[Label("en", "Confirm bank account change")]
[Label("et", "Kinnita pangakonto muudatus")]
public sealed record ConfirmVendorBankAccountChange(
    Guid CommandId,
    [Label("en", "Vendor"), Label("et", "Hankija"), Reference(PurchaseReadNames.Vendor)] Guid VendorId,
    [Label("en", "Expected version"), Label("et", "Oodatav versioon")] long ExpectedVersion) : Command(CommandId);

/// <summary>Rejects a vendor's pending bank account change: it is dropped and the bank accounts in effect stay.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="VendorId">The vendor.</param>
/// <param name="ExpectedVersion">The version the caller looked at; when given and not the current one, the command is refused. Null skips the check.</param>
[ContractName("vendor.reject-bank-account-change")]
[Label("en", "Reject bank account change")]
[Label("et", "Lükka pangakonto muudatus tagasi")]
public sealed record RejectVendorBankAccountChange(
    Guid CommandId,
    [Label("en", "Vendor"), Label("et", "Hankija"), Reference(PurchaseReadNames.Vendor)] Guid VendorId,
    [Label("en", "Expected version"), Label("et", "Oodatav versioon")] long? ExpectedVersion = null) : Command(CommandId);

/// <summary>
/// A vendor: a versioned master-data record (<see cref="PurchaseStreams.Vendor"/>). Every save is a new version
/// in the kernel's change log, which is the vendor's history; <see cref="Version"/> is that record version.
/// </summary>
/// <param name="VendorId">The vendor's id.</param>
/// <param name="Name">The name.</param>
/// <param name="PostingGroup">The vendor posting group.</param>
/// <param name="PaymentTermsDays">Payment terms in days.</param>
/// <param name="RegistrationNumber">The registration number, or null.</param>
/// <param name="VatNumber">The VAT number, or null.</param>
/// <param name="Address">The address, or null.</param>
/// <param name="BankAccounts">The bank accounts in effect (confirmed by a person); what payments use.</param>
/// <param name="PendingBankAccounts">The requested new list of bank accounts awaiting confirmation, or null when nothing is pending.</param>
/// <param name="Version">1 after creation, plus one per change.</param>
/// <param name="VatTreatment">The VAT treatment in effect; null for a state stored before treatments existed, or for a vendor created by an agent, a plugin or the system until a person accepts its proposal: no treatment, never read as domestic (spec vat-from-item decision 5, T35; vat-treatment-person-only decision 4).</param>
/// <param name="PendingVatTreatment">A proposed treatment awaiting a person's <c>vendor.accept-vat-treatment</c>, or null when nothing is pending (spec vat-treatment-person-only decision 9). Never used for posting.</param>
/// <param name="Number">The vendor number drawn from series <see cref="PurchaseNumberSeries.Vendor"/> at creation (e.g. <c>V-0001</c>); never changes; null for a vendor stored before numbers existed (spec slice-4/parties decision 1).</param>
/// <param name="Email">The e-mail address, or null.</param>
/// <param name="Phone">The phone number, or null.</param>
/// <param name="ContactName">The contact person, or null.</param>
/// <param name="PostalCode">The postal code, or null.</param>
/// <param name="City">The city, or null.</param>
/// <param name="CountryCode">The country, ISO 3166-1 alpha-2 upper case, or null.</param>
/// <param name="LanguageCode">The language, ISO 639-1 lower case, or null.</param>
/// <param name="Blocked">True when the vendor gets no new purchase invoices (decision 5).</param>
/// <param name="Custom">The company's custom field values (spec slice-4/custom-fields), or null when none; values of removed fields stay.</param>
/// <param name="NaturalPerson">Whether the vendor is a natural person; null: derived from having no registration or VAT number (spec personal-data decision 1).</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record VendorState(
    Guid VendorId,
    [PersonalData("vendor", nameof(VendorId))] string Name,
    string PostingGroup,
    int PaymentTermsDays,
    [PersonalData("vendor", nameof(VendorId))] string? RegistrationNumber,
    [PersonalData("vendor", nameof(VendorId))] string? VatNumber,
    [PersonalData("vendor", nameof(VendorId))] string? Address,
    IReadOnlyList<VendorBankAccount> BankAccounts,
    IReadOnlyList<VendorBankAccount>? PendingBankAccounts,
    long Version,
    PartyVatTreatment? VatTreatment = null,
    PartyVatTreatment? PendingVatTreatment = null,
    string? Number = null,
    [PersonalData("vendor", nameof(VendorId))] string? Email = null,
    [PersonalData("vendor", nameof(VendorId))] string? Phone = null,
    [PersonalData("vendor", nameof(VendorId))] string? ContactName = null,
    [PersonalData("vendor", nameof(VendorId))] string? PostalCode = null,
    [PersonalData("vendor", nameof(VendorId))] string? City = null,
    string? CountryCode = null,
    string? LanguageCode = null,
    bool Blocked = false,
    [AgentVisible("custom field values a principal of the company entered")] [UnattributedPersonalData("custom field values (spec slice-4/custom-fields): JSON values the company defines, so they can hold a person's data, but the inventory does not walk them yet; erasure and export do not reach them (a later increment)")] CustomValues? Custom = null,
    bool? NaturalPerson = null)
{
    /// <summary>The vendor as the tax category defaulter sees it (spec vat-from-item decisions 11 and 12).</summary>
    public TaxParty TaxParty() =>
        new(
            VatTreatment,
            Finance.TaxParty.Business(RegistrationNumber, VatNumber),
            PurchaseErrors.VendorVatTreatmentRequired,
            PurchaseRules.Name<UpdateVendor>(),
            "vendor",
            PendingVatTreatment,
            PurchaseRules.Name<AcceptVendorVatTreatment>());
}

/// <summary>
/// Puts the number a bank account change is called back on on file (spec docs/specs/slice-3/bank.md B80). Only a person
/// signed in now may set it (the kernel refuses anyone else, #859), so an agent reading "call us on ..." in an e-mail can
/// never choose the number that confirms a bank change. Spaces, dashes and brackets are removed; the result is an
/// optional <c>+</c> and 7 to 15 digits. Null or empty clears it. Saves the vendor's bank control record
/// (<see cref="VendorBankAccountControlState"/>), not the vendor, so vendor versions do not move; a value equal to the
/// current one saves nothing. A step-up command (a sign-in within 15 minutes); while a bank account change is pending only
/// the first number can be put on file, and whoever last set the number may not confirm a change (orchestrator decisions
/// on the #215 review).
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="VendorId">The vendor.</param>
/// <param name="Phone">The callback phone number, or null to clear it.</param>
/// <param name="ExpectedVersion">The version of the bank control record (<see cref="PurchaseStreams.VendorBankAccountControl"/>) the caller looked at, 0 for none yet; when given and not the current one, the command is refused. Null skips the check.</param>
[ContractName("vendor.set-callback-phone")]
[RequiresRecentSignIn]
[RequiresSignedInPerson(PurchaseErrors.VendorCallbackPhoneNeedsPerson, "callback-phone-by-person", Field = "phone")]
[Label("en", "Set callback phone")]
[Label("et", "Määra tagasihelistamise telefon")]
public sealed record SetVendorCallbackPhone(
    Guid CommandId,
    [Label("en", "Vendor"), Label("et", "Hankija"), Reference(PurchaseReadNames.Vendor)] Guid VendorId,
    [PersonalData("vendor", nameof(VendorId))] [Label("en", "Callback phone"), Label("et", "Tagasihelistamise telefon")] string? Phone,
    [Label("en", "Expected version"), Label("et", "Oodatav versioon")] long? ExpectedVersion = null) : Command(CommandId);

/// <summary>What the vendor said when called back about a bank account change.</summary>
public enum CallbackOutcome
{
    /// <summary>The vendor confirmed the new bank accounts.</summary>
    Confirmed,

    /// <summary>The vendor said it did not ask for the change.</summary>
    Denied,

    /// <summary>Nobody answered.</summary>
    NoAnswer,
}

/// <summary>
/// Records a callback to the vendor about its pending bank account change (spec docs/specs/slice-3/bank.md B81–B83):
/// who called (the actor: only a person signed in now, the kernel refuses anyone else, #859), which number (the vendor's
/// callback phone on file), when, and the outcome. The latest callback decides whether the change can be confirmed. Saves
/// the vendor's bank control record, not the vendor.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="VendorId">The vendor.</param>
/// <param name="ExpectedVersion">The vendor version with the pending change the person called about; required.</param>
/// <param name="PhoneNumber">The number called; must be the vendor's callback phone (compared without spaces).</param>
/// <param name="CalledAt">When the call took place (UTC).</param>
/// <param name="Outcome">What the vendor said.</param>
/// <param name="ContactName">Who answered, as the person noted it; optional.</param>
[ContractName("vendor.record-bank-account-callback")]
[RequiresSignedInPerson(PurchaseErrors.VendorCallbackNeedsPerson, "callback-by-person")]
[Label("en", "Record bank account callback")]
[Label("et", "Registreeri pangakonto tagasihelistamine")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record RecordVendorBankAccountCallback(
    Guid CommandId,
    [Label("en", "Vendor"), Label("et", "Hankija"), Reference(PurchaseReadNames.Vendor)] Guid VendorId,
    [Label("en", "Expected version"), Label("et", "Oodatav versioon")] long ExpectedVersion,
    [PersonalData("vendor", nameof(VendorId))] [Label("en", "Number called"), Label("et", "Helistatud number")] string PhoneNumber,
    [Label("en", "Called at"), Label("et", "Helistamise aeg")] DateTimeOffset CalledAt,
    [Label("en", "Outcome"), Label("et", "Tulemus")] CallbackOutcome Outcome,
    [PersonalData("vendor", nameof(VendorId))] [Label("en", "Contact"), Label("et", "Kontaktisik")] string? ContactName = null) : Command(CommandId);

/// <summary>One callback recorded for a pending bank account change.</summary>
/// <param name="RecordedBy">The person who called and recorded it.</param>
/// <param name="PhoneNumber">The number called, normalised like <see cref="VendorBankAccountControlState.CallbackPhone"/>.</param>
/// <param name="CalledAt">When the call took place.</param>
/// <param name="Outcome">What the vendor said.</param>
/// <param name="ContactName">Who answered, or null.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record VendorBankAccountCallback(Actor RecordedBy, string PhoneNumber, DateTimeOffset CalledAt, CallbackOutcome Outcome, string? ContactName);

/// <summary>The four-eyes data of the vendor's pending bank account change.</summary>
/// <param name="RequestedBy">The actor whose command made the change pending (<c>vendor.create</c> or <c>vendor.request-bank-account-change</c>).</param>
/// <param name="RequestedAtVersion">The vendor version that made the change pending.</param>
/// <param name="Callbacks">The callbacks recorded for this change, in order; the last one decides.</param>
public sealed record VendorPendingChangeControl(
    Actor RequestedBy,
    long RequestedAtVersion,
    IReadOnlyList<VendorBankAccountCallback> Callbacks);

/// <summary>
/// The bank control record of a vendor (versioned record <see cref="PurchaseStreams.VendorBankAccountControl"/>, beside the
/// vendor so vendor versions do not move): the callback phone on file and the four-eyes data of the pending change. A
/// new request starts <see cref="Pending"/> afresh (no callbacks); a confirmation or a rejection clears it. Its version
/// history shows who set the callback phone and who called.
/// </summary>
/// <param name="VendorId">The vendor.</param>
/// <param name="CallbackPhone">The number a bank account change is called back on (an optional <c>+</c> and digits, no spaces), set only by a person; null when none is on file.</param>
/// <param name="Pending">The four-eyes data of the pending change; null when nothing is pending.</param>
[Label("en", "Vendor bank account check"), Label("et", "Hankija pangakonto kontroll")]
public sealed record VendorBankAccountControlState(
    Guid VendorId,
    [PersonalData("vendor", nameof(VendorId))] string? CallbackPhone,
    [PersonalData("vendor", nameof(VendorId))] VendorPendingChangeControl? Pending);

/// <summary>
/// The vendors that have one IBAN in effect (versioned record <see cref="PurchaseStreams.VendorIban"/>), kept by
/// <c>vendor.confirm-bank-account-change</c>: the index the bank module looks a statement line's counterparty IBAN up in
/// (spec docs/specs/slice-3/bank.md B28). A pending account is never listed.
/// </summary>
/// <param name="Iban">The IBAN, without spaces, upper case.</param>
/// <param name="Vendors">The vendors with the IBAN in effect, in the order they got it; empty when none has it any more.</param>
[Label("en", "Vendors by IBAN"), Label("et", "Hankijad IBANi järgi")]
public sealed record VendorIbanIndexState(string Iban, IReadOnlyList<Guid> Vendors);

/// <summary>Lookups of vendor bank accounts for other modules. Pure helpers over <see cref="IReadContext"/>.</summary>
public static class VendorBankAccountLookups
{
    /// <summary>
    /// The vendors that have <paramref name="iban"/> among their bank accounts in effect (never a pending one), each
    /// checked against its current record; empty when none. Records reads of the index row and of each vendor.
    /// </summary>
    /// <param name="company">The company.</param>
    /// <param name="iban">The IBAN as typed (spaces and case are ignored).</param>
    /// <param name="reads">The read context.</param>
    public static IReadOnlyList<VendorState> VendorsWithIbanInEffect(CompanyId company, string iban, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(reads);
        var compact = Finance.BankIdentifiers.Compact(iban);
        if (!Finance.BankIdentifiers.IsIban(compact))
        {
            return [];
        }

        var index = reads.Get<VendorIbanIndexState>(PurchaseStreams.VendorIban(company, compact));
        return [.. (index?.Vendors ?? [])
            .Select(v => reads.Get<VendorState>(PurchaseStreams.Vendor(company, v)))
            .OfType<VendorState>()
            .Where(v => v.BankAccounts.Any(a => a.Iban == compact))];
    }
}

/// <summary>
/// Who last put a vendor's callback phone on file (versioned record <see cref="PurchaseStreams.VendorCallbackPhoneSetter"/>,
/// saved with every change of the phone): that person may not confirm a bank account change, so one insider cannot both
/// choose the number the change is called back on and confirm it (orchestrator decision on the #215 review).
/// </summary>
/// <param name="VendorId">The vendor.</param>
/// <param name="SetBy">The person who last set or cleared the callback phone.</param>
[Label("en", "Callback phone set by"), Label("et", "Tagasihelistamise telefoni määraja")]
public sealed record VendorCallbackPhoneSetterState(Guid VendorId, Actor SetBy);
