using NewDay.Kernel;

namespace NewDay.Modules.Crm;

/// <summary>What a contact is.</summary>
public enum ContactKind
{
    /// <summary>An organisation: a customer's or vendor's company, a prospect.</summary>
    Company,

    /// <summary>A person, possibly working for a company contact.</summary>
    Person,
}

/// <summary>
/// Creates a contact of the context's company: version 1 of its master-data record (spec R1–R5). The
/// contact id is chosen by the caller, so a retry creates nothing new.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="ContactId">The new contact's id; not empty, unique in the company.</param>
/// <param name="Kind">Company or person; fixed once created.</param>
/// <param name="Name">The company's name or the person's full name; required.</param>
/// <param name="CompanyContactId">For a person: the company contact the person belongs to; must be a company contact. Not allowed on a company.</param>
/// <param name="JobTitle">For a person: the job title; optional.</param>
/// <param name="Email">The email address; optional, must contain '@'.</param>
/// <param name="Phone">The phone number; optional.</param>
/// <param name="RegistrationNumber">For a company: the business register code; optional. Not allowed on a person.</param>
/// <param name="Address">The postal address as one text; optional.</param>
[ContractName("contact.create")]
[ConsequenceClass(ConsequenceClass.Address)]
[Keywords("en", "new contact")]
[Keywords("et", "uus kontakt")]
[Label("en", "Create contact")]
[Label("et", "Loo kontakt")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record CreateContact(
    Guid CommandId,
    [Label("en", "Contact"), Label("et", "Kontakt"), NewId] Guid ContactId,
    [Label("en", "Kind"), Label("et", "Liik")] ContactKind Kind,
    [PersonalData("contact", nameof(ContactId))] [Label("en", "Name"), Label("et", "Nimi")] string Name,
    [Label("en", "Company"), Label("et", "Ettevõte"), Reference(CrmReadNames.Contact)] Guid? CompanyContactId = null,
    [PersonalData("contact", nameof(ContactId))] [Label("en", "Job title"), Label("et", "Ametikoht")] string? JobTitle = null,
    [PersonalData("contact", nameof(ContactId))] [Label("en", "Email"), Label("et", "E-post")] string? Email = null,
    [PersonalData("contact", nameof(ContactId))] [Label("en", "Phone"), Label("et", "Telefon")] string? Phone = null,
    [PersonalData("contact", nameof(ContactId))] [Label("en", "Registration number"), Label("et", "Registrikood")] string? RegistrationNumber = null,
    [PersonalData("contact", nameof(ContactId))] [Label("en", "Address"), Label("et", "Aadress")] string? Address = null) : Command(CommandId);

/// <summary>
/// Changes a contact (spec R6). A member left out keeps its value; an optional member given as null (or
/// an empty text) clears it, and a company id given as null or <see cref="Guid.Empty"/> takes a person out of
/// its company; the name keeps its value on null. Every
/// accepted change makes a new version; a change that changes nothing saves nothing.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="ContactId">The contact.</param>
/// <param name="Name">The new name, or null to keep it; must not be empty.</param>
/// <param name="CompanyContactId">For a person: the new company contact; null or <see cref="Guid.Empty"/> to clear it; left out to keep it.</param>
/// <param name="JobTitle">The new job title; null or empty to clear it; left out to keep it.</param>
/// <param name="Email">The new email; null or empty to clear it; left out to keep it.</param>
/// <param name="Phone">The new phone; null or empty to clear it; left out to keep it.</param>
/// <param name="RegistrationNumber">The new registration number (companies only); null or empty to clear it; left out to keep it.</param>
/// <param name="Address">The new address; null or empty to clear it; left out to keep it.</param>
/// <param name="ExpectedVersion">The version the caller edited; when given and not the current one, the command is refused. Null skips the check.</param>
[ContractName("contact.update")]
[ConsequenceClass(ConsequenceClass.Address)]
[Label("en", "Change contact")]
[Label("et", "Muuda kontakti")]
[Hint("en", "Fields left out keep their values. Company, job title, email, phone, registration number and address given as null are cleared; the name keeps its value on null.")]
[Hint("et", "Saatmata väljad jäävad samaks. Ettevõte, ametikoht, e-post, telefon, registrikood ja aadress tühjendatakse, kui need saadetakse nullina; nimi jääb nulli korral samaks.")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record UpdateContact(
    Guid CommandId,
    [Label("en", "Contact"), Label("et", "Kontakt"), Reference(CrmReadNames.Contact)] Guid ContactId,
    [PersonalData("contact", nameof(ContactId))] [Label("en", "Name"), Label("et", "Nimi")] string? Name = null,
    [Label("en", "Company"), Label("et", "Ettevõte"), Reference(CrmReadNames.Contact)] Optional<Guid?>? CompanyContactId = null,
    [PersonalData("contact", nameof(ContactId))] [Label("en", "Job title"), Label("et", "Ametikoht")] Optional<string?>? JobTitle = null,
    [PersonalData("contact", nameof(ContactId))] [Label("en", "Email"), Label("et", "E-post")] Optional<string?>? Email = null,
    [PersonalData("contact", nameof(ContactId))] [Label("en", "Phone"), Label("et", "Telefon")] Optional<string?>? Phone = null,
    [PersonalData("contact", nameof(ContactId))] [Label("en", "Registration number"), Label("et", "Registrikood")] Optional<string?>? RegistrationNumber = null,
    [PersonalData("contact", nameof(ContactId))] [Label("en", "Address"), Label("et", "Aadress")] Optional<string?>? Address = null,
    [Label("en", "Expected version"), Label("et", "Oodatav versioon")] long? ExpectedVersion = null) : Command(CommandId);

/// <summary>
/// Sets a contact back to an earlier version by command (spec R7): a new version equal to the old one
/// apart from its version number. The contact-scoped form of the kernel's <c>record.restore-version</c>,
/// which is refused for contacts.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="ContactId">The contact.</param>
/// <param name="Version">The version to restore, from 1 to the current version.</param>
/// <param name="ExpectedVersion">The version the caller looked at; when given and not the current one, the command is refused.</param>
[ContractName("contact.restore-version")]
[ConsequenceClass(ConsequenceClass.Address)]
[Label("en", "Restore contact version")]
[Label("et", "Taasta kontakti versioon")]
public sealed record RestoreContactVersion(
    Guid CommandId,
    [Label("en", "Contact"), Label("et", "Kontakt"), Reference(CrmReadNames.Contact)] Guid ContactId,
    [Label("en", "Version"), Label("et", "Versioon")] long Version,
    [Label("en", "Expected version"), Label("et", "Oodatav versioon")] long? ExpectedVersion = null) : Command(CommandId);

/// <summary>
/// Links a contact to a party (spec R8): a customer (which must exist) or a vendor (by id; vendors are
/// checked by the module that owns them). Linking a party already linked saves nothing.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="ContactId">The contact.</param>
/// <param name="PartyKind">The party kind: <c>customer</c> or <c>vendor</c> (<see cref="CrmPartyKinds"/>).</param>
/// <param name="PartyId">The customer's or vendor's id.</param>
[ContractName("contact.link-party")]
[Label("en", "Link contact to customer or vendor")]
[Label("et", "Seo kontakt kliendi või hankijaga")]
public sealed record LinkContactParty(
    Guid CommandId,
    [Label("en", "Contact"), Label("et", "Kontakt"), Reference(CrmReadNames.Contact)] Guid ContactId,
    [Label("en", "Party kind"), Label("et", "Osapoole liik")] string PartyKind,
    [Label("en", "Party"), Label("et", "Osapool")] Guid PartyId) : Command(CommandId);

/// <summary>Removes a contact's link to a party (spec R9); refused when the party is not linked.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="ContactId">The contact.</param>
/// <param name="PartyKind">The party kind.</param>
/// <param name="PartyId">The party's id.</param>
[ContractName("contact.unlink-party")]
[Label("en", "Unlink contact from customer or vendor")]
[Label("et", "Eemalda kontakti seos")]
public sealed record UnlinkContactParty(
    Guid CommandId,
    [Label("en", "Contact"), Label("et", "Kontakt"), Reference(CrmReadNames.Contact)] Guid ContactId,
    [Label("en", "Party kind"), Label("et", "Osapoole liik")] string PartyKind,
    [Label("en", "Party"), Label("et", "Osapool")] Guid PartyId) : Command(CommandId);

/// <summary>The party kinds a contact can be linked to.</summary>
public static class CrmPartyKinds
{
    /// <summary>A customer of the sales module (checked).</summary>
    public const string Customer = "customer";

    /// <summary>A vendor (linked by id; open question 3 of the spec).</summary>
    public const string Vendor = "vendor";
}

/// <summary>
/// A contact: a versioned master-data record (<see cref="CrmStreams.Contact"/>). Every save is a new
/// version in the kernel's change log, which is the contact's history; <see cref="Version"/> is that
/// record version. Blank optional texts are stored as null.
/// </summary>
/// <param name="ContactId">The contact's id.</param>
/// <param name="Kind">Company or person.</param>
/// <param name="Name">The name.</param>
/// <param name="CompanyContactId">For a person, the company contact, or null.</param>
/// <param name="JobTitle">The job title, or null.</param>
/// <param name="Email">The email, or null.</param>
/// <param name="Phone">The phone, or null.</param>
/// <param name="RegistrationNumber">The registration number (companies), or null.</param>
/// <param name="Address">The address, or null.</param>
/// <param name="Parties">The linked parties, in the order they were linked (e.g. <c>customer:{id}</c>).</param>
/// <param name="Version">1 after creation, plus one per change.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ContactState(
    Guid ContactId,
    ContactKind Kind,
    [PersonalData("contact", nameof(ContactId))] string Name,
    Guid? CompanyContactId,
    [PersonalData("contact", nameof(ContactId))] string? JobTitle,
    [PersonalData("contact", nameof(ContactId))] string? Email,
    [PersonalData("contact", nameof(ContactId))] string? Phone,
    [PersonalData("contact", nameof(ContactId))] string? RegistrationNumber,
    [PersonalData("contact", nameof(ContactId))] string? Address,
    IReadOnlyList<PartyRef> Parties,
    long Version);
