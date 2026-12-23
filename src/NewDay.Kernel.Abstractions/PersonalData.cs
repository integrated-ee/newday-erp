using System.Text.RegularExpressions;

namespace NewDay.Kernel;

// Personal data: inventory, two keys per person, erasure, restriction and export (spec
// docs/specs/slice-4/personal-data.md, ADR 0024). Stage 1 (tests first): public signatures; the behaviour is not built.

/// <summary>
/// Marks a command, event, state or row member that holds personal data of one identified natural person, the
/// <em>subject</em> (spec personal-data PD1-PD5). The kernel seals every text inside the member with one of the
/// subject's two keys wherever it stores it (events, audit records, stored results, record versions, projection states,
/// read-model rows) and opens it when it reads it. Numbers and booleans inside the member are not sealed.
/// </summary>
/// <param name="subjectKind">
/// The subject kind, lowercase letters, digits and hyphens, the same text as the party kind of journal lines
/// (<see cref="PartyRef.Kind"/>): <c>customer</c>, <c>vendor</c>, <c>contact</c>, <c>resource</c>.
/// </param>
/// <param name="subjectMember">The name of the <see cref="Guid"/> member of the same type that holds the subject's id.</param>
[AttributeUsage(AttributeTargets.Parameter | AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
public sealed partial class PersonalDataAttribute(string subjectKind, string subjectMember) : Attribute
{
    /// <summary>The subject kind, e.g. <c>customer</c>.</summary>
    public string SubjectKind { get; } = subjectKind;

    /// <summary>The name of the member of the same type that holds the subject's id (a <see cref="Guid"/>, or a <see cref="Guid"/>? when the subject is optional).</summary>
    public string SubjectMember { get; } = subjectMember;

    /// <summary>
    /// The name of a text member of the same type that holds the subject kind, for a member whose subject is a party of
    /// more than one kind (a payment's party: a customer or a vendor, named by a <see cref="PartyRef"/>); null when the
    /// kind is always <see cref="SubjectKind"/>. When set, <see cref="SubjectKind"/> is the kind of the usual case, and a
    /// value whose kind member holds no well-formed kind has no subject (spec personal-data open question 12 (i)).
    /// </summary>
    public string? KindMember { get; init; }

    /// <summary>
    /// True for data accounting law requires to be kept with a posted document (a posted invoice's party name, address
    /// and codes): sealed with the subject's <see cref="PersonalDataKeyKind.Document"/> key, which survives an erasure
    /// during retention (restricted) and is shredded when retention ends. False (the default): the
    /// <see cref="PersonalDataKeyKind.Master"/> key, shredded at erasure (spec personal-data decision 4).
    /// </summary>
    public bool Document { get; init; }

    /// <summary>True when <paramref name="kind"/> is a well-formed subject kind (the party-kind pattern).</summary>
    /// <param name="kind">The candidate kind.</param>
    public static bool IsValidKind(string? kind) => kind is not null && KindPattern().IsMatch(kind);

    [GeneratedRegex("^[a-z][a-z0-9-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex KindPattern();
}

/// <summary>
/// Marks a member that holds personal data of a person the system cannot identify yet (a bank statement's counterparty
/// name, an inbound e-invoice's party before a vendor is assigned): listed in the inventory, not sealed in increment 1,
/// unreachable by erasure (spec personal-data open question 6).
/// </summary>
/// <param name="reason">Why the member cannot name its subject; non-empty.</param>
[AttributeUsage(AttributeTargets.Parameter | AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
public sealed class UnattributedPersonalDataAttribute(string reason) : Attribute
{
    /// <summary>Why the member cannot name its subject.</summary>
    public string Reason { get; } = reason;
}

/// <summary>
/// Marks a JSON member that holds a whole command in its contract form, whose contract name is in a text member of the
/// same type (a pending approval's stored command, <see cref="ProposedStep.Input"/>): the kernel reads the JSON as that
/// command, so its personal members are sealed, opened, erased and exported exactly as the command's own, at the member
/// paths <c>{path of this member}.{member}</c> (spec personal-data decision 12 (v), PD70-PD74). A command no installed
/// module registers is not walked (the member keeps its <see cref="UnattributedPersonalDataAttribute"/>); the kernel does
/// not store a pending approval whose command name resolves to no type, or to another type, in its process: creating
/// the approval fails loudly (decision 12 (z), PD80).
/// </summary>
/// <param name="commandMember">The name of the text member of the same type that holds the command's contract name.</param>
[AttributeUsage(AttributeTargets.Parameter | AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
public sealed class PersonalDataCommandAttribute(string commandMember) : Attribute
{
    /// <summary>The name of the member that holds the command's contract name.</summary>
    public string CommandMember { get; } = commandMember;
}

/// <summary>Declares that a member whose name looks like personal data is not (an account's name, the company's own data).</summary>
/// <param name="reason">Why it is not personal data; non-empty.</param>
[AttributeUsage(AttributeTargets.Parameter | AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
public sealed class NotPersonalDataAttribute(string reason) : Attribute
{
    /// <summary>Why it is not personal data.</summary>
    public string Reason { get; } = reason;
}

/// <summary>
/// Marks a <see cref="DateOnly"/>? member of a command that the kernel sets to the UTC date of its clock before any hook
/// runs, replacing whatever the caller sent (spec personal-data PD23). Use it with <see cref="ServerFilledAttribute"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Parameter | AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
public sealed class ClockDateAttribute : Attribute;

/// <summary>What a sealed text reads as once it can no longer (or may no longer) be opened.</summary>
public static class ErasedPersonalData
{
    /// <summary>The fixed placeholder: <c>[erased]</c>, the same in every language and surface.</summary>
    public const string Placeholder = "[erased]";
}

/// <summary>
/// List-index sort keys built from personal data (spec personal-data decision 3): only a short prefix, so no index row
/// holds a person's data in plaintext. The kernel refuses a list-index entry that contains a sealed text of its state
/// longer than <see cref="PrefixLength"/> characters (<see cref="PersonalDataErrorCodes.InListIndex"/>).
/// </summary>
public static class PersonalDataSortKey
{
    /// <summary>How many characters of a personal text a sort key may keep: 3.</summary>
    public const int PrefixLength = 3;

    /// <summary>The first <see cref="PrefixLength"/> characters of the trimmed, upper-cased (invariant) text; empty for null.</summary>
    /// <param name="text">The text, e.g. a name.</param>
    public static string Prefix(string? text)
    {
        var trimmed = text?.Trim().ToUpperInvariant() ?? string.Empty;
        return trimmed.Length <= PrefixLength ? trimmed : trimmed[..PrefixLength];
    }
}

/// <summary>
/// A data subject: a natural person the tenant holds data about, identified by the kind and id of the record that names
/// them (spec personal-data decision 1). Text form <c>{kind}:{id}</c>, like <see cref="PartyRef"/>.
/// </summary>
public readonly record struct PersonalDataSubject
{
    /// <summary>Creates a subject.</summary>
    /// <param name="kind">The subject kind, e.g. <c>customer</c>.</param>
    /// <param name="id">The subject's id; not empty.</param>
    /// <exception cref="ArgumentException">The kind is malformed or the id is empty.</exception>
    public PersonalDataSubject(string kind, Guid id)
    {
        if (!PersonalDataAttribute.IsValidKind(kind))
        {
            throw new ArgumentException($"Subject kind '{kind}' must be lowercase letters, digits and hyphens, e.g. 'customer'.", nameof(kind));
        }

        if (id == Guid.Empty)
        {
            throw new ArgumentException("A subject needs an id.", nameof(id));
        }

        Kind = kind;
        Id = id;
    }

    /// <summary>The subject kind.</summary>
    public string Kind { get; }

    /// <summary>The subject's id.</summary>
    public Guid Id { get; }

    /// <summary>
    /// The subject's stream, <c>person-data.subject/{kind}:{id}</c>: erasure appends to it, and every step that seals
    /// for or posts to the subject reads it, so the two conflict (spec personal-data decision 6).
    /// </summary>
    public StreamId Stream => StreamId.For(PersonalDataStreams.SubjectCategory, ToString());

    /// <inheritdoc />
    public override string ToString() => $"{Kind}:{Id:D}";
}

/// <summary>A subject as a command names it.</summary>
/// <param name="Kind">The subject kind, e.g. <c>customer</c>.</param>
/// <param name="Id">The subject's id.</param>
public sealed record PersonalDataSubjectRef(
    [Label("en", "Kind"), Label("et", "Liik")] string Kind,
    [Label("en", "Subject"), Label("et", "Andmesubjekt")] Guid Id);

/// <summary>Stream categories of personal-data handling.</summary>
public static class PersonalDataStreams
{
    /// <summary>The category of a subject's stream (<see cref="PersonalDataSubject.Stream"/>).</summary>
    public const string SubjectCategory = "person-data.subject";
}

/// <summary>Which of a subject's two keys (spec personal-data decision 4).</summary>
public enum PersonalDataKeyKind
{
    /// <summary>Everything not required by accounting law (contact details, the party record): shredded at erasure.</summary>
    Master,

    /// <summary>What accounting law requires with posted documents: restricted at an erasure during retention, shredded when retention ends.</summary>
    Document,
}

/// <summary>A subject's data key: 256 random bits, created by the key store, never by the kernel.</summary>
public sealed class PersonalDataKey
{
    /// <summary>The key size in bytes: 32 (AES-256).</summary>
    public const int Size = 32;

    private readonly byte[] _material;

    /// <summary>Wraps key material.</summary>
    /// <param name="subject">The subject.</param>
    /// <param name="kind">Which key.</param>
    /// <param name="material">Exactly <see cref="Size"/> bytes; copied.</param>
    /// <exception cref="ArgumentException">The material is not 32 bytes.</exception>
    public PersonalDataKey(PersonalDataSubject subject, PersonalDataKeyKind kind, ReadOnlySpan<byte> material)
    {
        if (material.Length != Size)
        {
            throw new ArgumentException($"A personal data key has {Size} bytes.", nameof(material));
        }

        Subject = subject;
        Kind = kind;
        _material = material.ToArray();
    }

    /// <summary>The subject.</summary>
    public PersonalDataSubject Subject { get; }

    /// <summary>Which key.</summary>
    public PersonalDataKeyKind Kind { get; }

    /// <summary>The key material.</summary>
    public ReadOnlySpan<byte> Material => _material;
}

/// <summary>Where one of a subject's keys stands.</summary>
public enum PersonalDataKeyStatus
{
    /// <summary>Never created and never erased.</summary>
    None,

    /// <summary>The key exists.</summary>
    Active,

    /// <summary>Destroyed; a tombstone remains, so it is never created again.</summary>
    Erased,
}

/// <summary>
/// Keeps two data keys per subject and tenant (spec personal-data decision 4), <b>outside the tenant database</b> with
/// its own short backup retention, which bounds how long an erased person's data survives in backups. Used by the
/// kernel's storage, never by handlers. Locally a separate PostgreSQL database; in Azure a separate store of rows
/// wrapped by a Key Vault key (never one Key Vault key per person: soft-delete and purge protection keep deleted keys).
/// </summary>
public interface IPersonalDataKeyStore
{
    /// <summary>The key, created on first use; null when it was erased (never re-created).</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="subject">The subject.</param>
    /// <param name="kind">Which key.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task<PersonalDataKey?> GetOrCreateAsync(TenantId tenant, PersonalDataSubject subject, PersonalDataKeyKind kind, CancellationToken cancellationToken = default);

    /// <summary>The key; null when none was created or it was erased.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="subject">The subject.</param>
    /// <param name="kind">Which key.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task<PersonalDataKey?> FindAsync(TenantId tenant, PersonalDataSubject subject, PersonalDataKeyKind kind, CancellationToken cancellationToken = default);

    /// <summary>Where the key stands.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="subject">The subject.</param>
    /// <param name="kind">Which key.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task<PersonalDataKeyStatus> StatusAsync(TenantId tenant, PersonalDataSubject subject, PersonalDataKeyKind kind, CancellationToken cancellationToken = default);

    /// <summary>Destroys the key material and leaves a tombstone. Idempotent: true when the status changed.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="subject">The subject.</param>
    /// <param name="kind">Which key.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task<bool> EraseAsync(TenantId tenant, PersonalDataSubject subject, PersonalDataKeyKind kind, CancellationToken cancellationToken = default);

    /// <summary>
    /// Where several keys stand, with their material: what a plan or a page needs, in one round trip where the store can
    /// (spec personal-data PD63). Creates nothing. The default asks for each key in turn.
    /// </summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="keys">The keys.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    async Task<IReadOnlyDictionary<(PersonalDataSubject Subject, PersonalDataKeyKind Kind), PersonalDataKeyLookup>> FindManyAsync(
        TenantId tenant, IReadOnlyCollection<(PersonalDataSubject Subject, PersonalDataKeyKind Kind)> keys, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var found = new Dictionary<(PersonalDataSubject Subject, PersonalDataKeyKind Kind), PersonalDataKeyLookup>();
        foreach (var (subject, kind) in keys.Distinct())
        {
            var key = await FindAsync(tenant, subject, kind, cancellationToken).ConfigureAwait(false);
            found[(subject, kind)] = new PersonalDataKeyLookup(
                key is not null ? PersonalDataKeyStatus.Active : await StatusAsync(tenant, subject, kind, cancellationToken).ConfigureAwait(false),
                key);
        }

        return found;
    }

    /// <summary>
    /// The keys, each created on first use; a key that was erased maps to null (never re-created). In one round trip
    /// where the store can (spec personal-data PD63). The default asks for each key in turn.
    /// </summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="keys">The keys.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    async Task<IReadOnlyDictionary<(PersonalDataSubject Subject, PersonalDataKeyKind Kind), PersonalDataKey?>> GetOrCreateManyAsync(
        TenantId tenant, IReadOnlyCollection<(PersonalDataSubject Subject, PersonalDataKeyKind Kind)> keys, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var found = new Dictionary<(PersonalDataSubject Subject, PersonalDataKeyKind Kind), PersonalDataKey?>();
        foreach (var (subject, kind) in keys.Distinct())
        {
            found[(subject, kind)] = await GetOrCreateAsync(tenant, subject, kind, cancellationToken).ConfigureAwait(false);
        }

        return found;
    }
}

/// <summary>Where a key stands, and its material while it is active.</summary>
/// <param name="Status">Where it stands.</param>
/// <param name="Key">The key when <see cref="PersonalDataKeyStatus.Active"/>; otherwise null.</param>
public sealed record PersonalDataKeyLookup(PersonalDataKeyStatus Status, PersonalDataKey? Key);

/// <summary>One shredded key, as the kernel hands it to the erasure log.</summary>
/// <param name="Tenant">The tenant.</param>
/// <param name="Subject">The subject.</param>
/// <param name="Key">Which key was shredded.</param>
/// <param name="CommandId">The command that shredded it (<c>person-data.erase</c> or the document-key shredding).</param>
/// <param name="ErasedAt">When that command committed (UTC).</param>
public sealed record PersonalDataErasure(TenantId Tenant, PersonalDataSubject Subject, PersonalDataKeyKind Key, Guid CommandId, DateTimeOffset ErasedAt);

/// <summary>
/// One entry of the hash-chained erasure log (spec personal-data decision 7): <see cref="Hash"/> is the lowercase hex
/// SHA-256 of the UTF-8 text <c>{PreviousHash}\n{Sequence}|{tenant}|{kind}:{id}|{master|document}|{commandId}|{erasedAt
/// as yyyy-MM-ddTHH:mm:ss.fffffffZ}</c>; the first entry's previous hash is the header's.
/// </summary>
/// <param name="Sequence">The entry's position in the tenant's log, from 1.</param>
/// <param name="Erasure">The erasure.</param>
/// <param name="PreviousHash">The previous entry's hash, or the header's for the first entry.</param>
/// <param name="Hash">This entry's hash.</param>
public sealed record PersonalDataErasureLogEntry(long Sequence, PersonalDataErasure Erasure, string PreviousHash, string Hash);

/// <summary>
/// Where a tenant's erasure log stands: how many entries and the last hash (the header's hash, the lowercase hex
/// SHA-256 of <c>newday-erasure-log/v1/{tenant}</c>, when it has none). The tenant database keeps the head it last
/// wrote, so the kernel can tell a missing, older or different log at start.
/// </summary>
/// <param name="Tenant">The tenant.</param>
/// <param name="Count">The number of entries.</param>
/// <param name="Hash">The last entry's hash, or the header's.</param>
public sealed record PersonalDataErasureLogHead(TenantId Tenant, long Count, string Hash);

/// <summary>
/// The erasure log: every shredded key, hash-chained, kept outside the tenant database and backed up separately (design
/// doc Platform, "Personal data erasure"; spec personal-data decision 7). It fails closed: a tenant's log starts with a
/// header written when the tenant is created, and a missing header is never read as "no erasures".
/// </summary>
public interface IPersonalDataErasureLog
{
    /// <summary>Writes the tenant's header; returns the existing head when there is one.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task<PersonalDataErasureLogHead> CreateAsync(TenantId tenant, CancellationToken cancellationToken = default);

    /// <summary>The tenant's head; null when the log has no header for it (never created, or lost).</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="PersonalDataErasureLogException">The chain is broken.</exception>
    Task<PersonalDataErasureLogHead?> HeadAsync(TenantId tenant, CancellationToken cancellationToken = default);

    /// <summary>Appends an erasure; idempotent per tenant, subject and key (returns the existing entry).</summary>
    /// <param name="erasure">The erasure.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="PersonalDataErasureLogException">The tenant has no header, or the chain is broken.</exception>
    Task<PersonalDataErasureLogEntry> AppendAsync(PersonalDataErasure erasure, CancellationToken cancellationToken = default);

    /// <summary>Every entry of a tenant, oldest first.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="PersonalDataErasureLogException">The tenant has no header, or the chain is broken.</exception>
    Task<IReadOnlyList<PersonalDataErasureLogEntry>> ReadAsync(TenantId tenant, CancellationToken cancellationToken = default);

    /// <summary>
    /// The tenants the log has a header for. A database that names no tenant yet is checked against all of them, so it
    /// never adopts another database's erasures (spec personal-data PD55).
    /// </summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task<IReadOnlyList<TenantId>> TenantsAsync(CancellationToken cancellationToken = default);
}

/// <summary>Asks the retention slot how long an accounting record must be kept (spec personal-data decision 9).</summary>
/// <param name="Company">The company whose books hold the record.</param>
/// <param name="RecordDate">The journal entry's posting date.</param>
public sealed record RetentionRequest(CompanyId Company, DateOnly RecordDate);

/// <summary>What the module that owns a subject kind says about a subject (spec personal-data decisions 1 and 8).</summary>
/// <param name="NaturalPerson">False for a legal person (a company): its data is not personal data and it cannot be erased.</param>
/// <param name="Linked">Other subjects that are the same human, e.g. the customer a contact person is linked to.</param>
public sealed record PersonalDataSubjectFacts(bool NaturalPerson, IReadOnlyList<PersonalDataSubject> Linked);

/// <summary>Provider slots of personal-data handling.</summary>
public static class PersonalDataSlots
{
    /// <summary>
    /// The last day an accounting record must be kept (inclusive). Exclusive: the company's localization answers from its
    /// accounting law and the company's financial years. With no provider the kernel refuses to erase a subject with postings.
    /// </summary>
    public static readonly ProviderSlot<RetentionRequest, DateOnly> Retention = ProviderSlot.Exclusive<RetentionRequest, DateOnly>("person-data.retention");

    /// <summary>
    /// Facts about a subject. Chained from null: the module that owns the kind answers from the subject's record; null
    /// means no module knows the subject. A later provider keeps that the subject is a natural person and every linked
    /// subject, so an erasure reaches them (spec period-close erratum #909).
    /// </summary>
    public static readonly ProviderSlot<PersonalDataSubject, PersonalDataSubjectFacts?> Subjects =
        ProviderSlot.Chained<PersonalDataSubject, PersonalDataSubjectFacts?>(
            "person-data.subjects",
            _ => null,
            keeps: facts => (facts!.Linked ?? []).Select(l => new KeptAnswer($"linked subject {l}"))
                .Concat(facts.NaturalPerson ? [new KeptAnswer("natural person")] : []));
}

/// <summary>
/// Erases personal data of one human, as the set of subjects they are (spec personal-data PD15-PD34). Per subject: after
/// every retention period ended, both keys are shredded; during retention the master key is shredded, the document data
/// is restricted and the document key is shredded the day after retention ends. Only a person signed in within 15 minutes;
/// never a legal person or a subject with an open balance.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Subjects">The subjects, at least one (see <see cref="IPersonalDataExport.FindSubjectsAsync"/>).</param>
/// <param name="On">The day of the erasure: set by the kernel from its clock, never by a caller.</param>
[ContractName("person-data.erase")]
[RequiresReason]
[AllowedInArchivedCompany]
[RequiresRecentSignIn]
[Label("en", "Erase personal data")]
[Label("et", "Kustuta isikuandmed")]
public sealed record ErasePersonalData(
    Guid CommandId,
    [Label("en", "Subjects"), Label("et", "Andmesubjektid")] IReadOnlyList<PersonalDataSubjectRef> Subjects,
    [ServerFilled, ClockDate, Label("en", "Date"), Label("et", "Kuupäev")] DateOnly? On = null) : Command(CommandId);

/// <summary>Records that a person exported the personal data of a set of subjects (spec personal-data PD43); read it with <see cref="IPersonalDataExport"/>.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Subjects">The subjects, at least one.</param>
/// <param name="IncludeRestricted">True to include restricted document data (for an accounting obligation).</param>
/// <param name="On">The day of the export: set by the kernel from its clock.</param>
[ContractName("person-data.export")]
[RequiresRecentSignIn]
[AllowedInArchivedCompany]
[Label("en", "Export personal data")]
[Label("et", "Ekspordi isikuandmed")]
public sealed record ExportPersonalData(
    Guid CommandId,
    [Label("en", "Subjects"), Label("et", "Andmesubjektid")] IReadOnlyList<PersonalDataSubjectRef> Subjects,
    [Label("en", "Include restricted data"), Label("et", "Kaasa piiratud andmed")] bool IncludeRestricted = false,
    [ServerFilled, ClockDate, Label("en", "Date"), Label("et", "Kuupäev")] DateOnly? On = null) : Command(CommandId);

/// <summary>Shreds a subject's document key once retention has ended. Run by the kernel's maintenance as the system.</summary>
/// <param name="CommandId">The idempotency key (derived from the tenant and the subject).</param>
/// <param name="SubjectKind">The subject kind.</param>
/// <param name="SubjectId">The subject's id.</param>
/// <param name="On">The day: set by the kernel from its clock.</param>
[ContractName("person-data.shred-document-key")]
[InternalCommand]
[Label("en", "Shred document key")]
[Label("et", "Hävita dokumendivõti")]
public sealed record ShredPersonalDataDocumentKey(
    Guid CommandId,
    [Label("en", "Subject kind"), Label("et", "Andmesubjekti liik")] string SubjectKind,
    [Label("en", "Subject"), Label("et", "Andmesubjekt")] Guid SubjectId,
    [ServerFilled, ClockDate, Label("en", "Date"), Label("et", "Kuupäev")] DateOnly? On = null) : Command(CommandId);

/// <summary>Applies a log entry this database does not have (a restored backup); run by the kernel at start as the system.</summary>
/// <param name="CommandId">The idempotency key (derived from the tenant and the entry).</param>
/// <param name="SubjectKind">The subject kind.</param>
/// <param name="SubjectId">The subject's id.</param>
/// <param name="Key">Which key the entry shredded.</param>
/// <param name="ErasureCommandId">The original command.</param>
/// <param name="ErasedAt">When the original command committed.</param>
[ContractName("person-data.reapply-erasure")]
[InternalCommand]
[Label("en", "Apply an erasure again")]
[Label("et", "Rakenda kustutamine uuesti")]
public sealed record ReapplyPersonalDataErasure(
    Guid CommandId,
    [Label("en", "Subject kind"), Label("et", "Andmesubjekti liik")] string SubjectKind,
    [Label("en", "Subject"), Label("et", "Andmesubjekt")] Guid SubjectId,
    [Label("en", "Key"), Label("et", "Võti")] PersonalDataKeyKind Key,
    [Label("en", "Erasure"), Label("et", "Kustutamine")] Guid ErasureCommandId,
    [Label("en", "Erased at"), Label("et", "Kustutatud")] DateTimeOffset ErasedAt) : Command(CommandId);

/// <summary>A subject's personal data was erased: the master key is shredded.</summary>
/// <param name="SubjectKind">The subject kind.</param>
/// <param name="SubjectId">The subject's id.</param>
/// <param name="On">The day of the erasure.</param>
/// <param name="RestrictedUntil">
/// Null when the document key was shredded too (no retention running). Otherwise the last day of retention: until then
/// the document data is restricted, and the day after it the document key is shredded.
/// </param>
[ContractName("person-data.erased")]
[Label("en", "Personal data erased"), Label("et", "Isikuandmed kustutatud")]
public sealed record PersonalDataErased(string SubjectKind, Guid SubjectId, DateOnly On, DateOnly? RestrictedUntil) : Event;

/// <summary>A restricted subject's document key was shredded after retention ended.</summary>
/// <param name="SubjectKind">The subject kind.</param>
/// <param name="SubjectId">The subject's id.</param>
/// <param name="On">The day.</param>
[ContractName("person-data.document-key-shredded")]
[Label("en", "Document key shredded"), Label("et", "Dokumendivõti hävitatud")]
public sealed record PersonalDataDocumentKeyShredded(string SubjectKind, Guid SubjectId, DateOnly On) : Event;

/// <summary>A person exported a subject's personal data.</summary>
/// <param name="SubjectKind">The subject kind.</param>
/// <param name="SubjectId">The subject's id.</param>
/// <param name="On">The day.</param>
/// <param name="IncludeRestricted">Whether restricted document data was included.</param>
[ContractName("person-data.exported")]
[Label("en", "Personal data exported"), Label("et", "Isikuandmed eksporditud")]
public sealed record PersonalDataExported(string SubjectKind, Guid SubjectId, DateOnly On, bool IncludeRestricted) : Event;

/// <summary>A log entry was applied again to this database (after a restore).</summary>
/// <param name="SubjectKind">The subject kind.</param>
/// <param name="SubjectId">The subject's id.</param>
/// <param name="Key">Which key.</param>
/// <param name="ErasureCommandId">The original command.</param>
/// <param name="ErasedAt">When the original command committed.</param>
/// <param name="RestrictedUntil">
/// For the master key: the last day of retention when the erasure happened during retention, from this database's books
/// as of the erasure's day (the document data stays restricted until then, and maintenance shreds the document key the
/// day after, spec personal-data PD54); null otherwise and for the document key.
/// </param>
[ContractName("person-data.erasure-reapplied")]
[Label("en", "Erasure of personal data applied again"), Label("et", "Isikuandmete kustutamine uuesti rakendatud")]
public sealed record PersonalDataErasureReapplied(string SubjectKind, Guid SubjectId, PersonalDataKeyKind Key, Guid ErasureCommandId, DateTimeOffset ErasedAt, DateOnly? RestrictedUntil = null) : Event;

/// <summary>Where an exported value was found.</summary>
public static class PersonalDataSources
{
    /// <summary>A version of a master-data record.</summary>
    public const string Record = "record";

    /// <summary>A committed event.</summary>
    public const string Event = "event";

    /// <summary>A committed command as its audit record keeps it.</summary>
    public const string Command = "command";
}

/// <summary>One personal-data value held for a subject.</summary>
/// <param name="Subject">Whose value it is.</param>
/// <param name="Source">One of <see cref="PersonalDataSources"/>.</param>
/// <param name="Location">The record or stream (<c>category/key</c>), or the command id (<c>D</c> format).</param>
/// <param name="Version">The record version or the event's stream version; null for a command.</param>
/// <param name="Contract">The event's or command's contract name, or the record category.</param>
/// <param name="Member">The camel-case JSON path, e.g. <c>email</c> or <c>billing.address</c>.</param>
/// <param name="Value">The value, opened.</param>
/// <param name="Restricted">True for document data of a subject erased during retention.</param>
/// <param name="At">When the command was committed, for a reason or source label given with it (PD101, PD104); null otherwise.</param>
public sealed record PersonalDataItem(PersonalDataSubject Subject, string Source, string Location, long? Version, string Contract, string Member, string Value, bool Restricted = false, DateTimeOffset? At = null);

/// <summary>Everything a tenant holds about a set of subjects, machine-readable (spec personal-data PD42).</summary>
/// <param name="Subjects">The subjects, as asked.</param>
/// <param name="Items">Ordered by subject (text form), source, location, version and member.</param>
public sealed record PersonalDataExportDocument(IReadOnlyList<PersonalDataSubject> Subjects, IReadOnlyList<PersonalDataItem> Items);

/// <summary>Finds and reads personal data. Implemented by every kernel store.</summary>
public interface IPersonalDataExport
{
    /// <summary>
    /// Every personal-data value naming the subjects, opened. Without <paramref name="includeRestricted"/> restricted
    /// document data is left out; shredded data is never there.
    /// </summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="subjects">The subjects.</param>
    /// <param name="includeRestricted">True to include restricted document data.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task<PersonalDataExportDocument> ExportPersonalDataAsync(TenantId tenant, IReadOnlyList<PersonalDataSubject> subjects, bool includeRestricted = false, CancellationToken cancellationToken = default);

    /// <summary>
    /// The subjects that are one human in <paramref name="company"/> (spec personal-data PD44, decision 12 (aa)): every
    /// subject with a current sealed text equal to <paramref name="text"/> (trimmed, case-insensitive) that the company's
    /// <c>person-data.subjects</c> providers know, plus the subjects their facts link that those providers know too,
    /// ordered by text form. <c>person-data.export</c> run in that company accepts every subject returned;
    /// <c>person-data.erase</c> run there accepts them too, except that it refuses a legal person (PD78, PD81, PD82) and a linked subject that is already erased. A
    /// human known in two companies is found once per company; a company that knows no matching subject (also one that
    /// does not exist) gets an empty list.
    /// </summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company the export or erasure will run in.</param>
    /// <param name="text">An e-mail, phone, name or personal ID code.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="QueryRefusedException">A module cannot say what it knows: <see cref="PersonalDataErrorCodes.ProviderFailed"/> (PD110).</exception>
    Task<IReadOnlyList<PersonalDataSubject>> FindSubjectsAsync(TenantId tenant, CompanyId company, string text, CancellationToken cancellationToken = default);
}

/// <summary>Housekeeping of personal data: shreds document keys whose retention has ended. The host runs it daily; the kernel at start.</summary>
public interface IPersonalDataMaintenance
{
    /// <summary>Runs <c>person-data.shred-document-key</c> for every restricted subject whose retention ended before today (kernel clock).</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>How many document keys were shredded.</returns>
    Task<int> RunPersonalDataMaintenanceAsync(CancellationToken cancellationToken = default);
}

/// <summary>A sealed value names a subject whose key is neither present nor erased: a lost key. A fault, never the placeholder.</summary>
public sealed class PersonalDataKeyMissingException : Exception
{
    /// <summary>Creates the exception.</summary>
    public PersonalDataKeyMissingException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">The message, naming the subject.</param>
    public PersonalDataKeyMissingException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with an inner exception.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause.</param>
    public PersonalDataKeyMissingException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// The erasure log is missing, older than the database, different from it, or its chain is broken: the kernel refuses
/// to start (spec personal-data PD36-PD38) until the log is restored from its own backup.
/// </summary>
public sealed class PersonalDataErasureLogException : Exception
{
    /// <summary>Creates the exception.</summary>
    public PersonalDataErasureLogException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">What is wrong with the log.</param>
    public PersonalDataErasureLogException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with an inner exception.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause.</param>
    public PersonalDataErasureLogException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>The database holds data written before #51 (unsealed): the kernel refuses to start on it (spec personal-data PD45).</summary>
public sealed class PersonalDataMigrationException : Exception
{
    /// <summary>Creates the exception.</summary>
    public PersonalDataMigrationException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">The message.</param>
    public PersonalDataMigrationException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with an inner exception.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause.</param>
    public PersonalDataMigrationException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>Error codes of personal-data handling. Stable: never rename a shipped code.</summary>
public static class PersonalDataErrorCodes
{
    /// <summary>Only a signed-in person may erase or export personal data (rule <c>person-required</c>).</summary>
    [Text("en", "Only a person can erase or export personal data.")]
    [Text("et", "Isikuandmeid saab kustutada või eksportida ainult inimene.")]
    public const string PersonRequired = "personal-data.person-required";

    /// <summary>The command names no subject.</summary>
    [Text("en", "Name at least one person whose data to handle.")]
    [Text("et", "Nimeta vähemalt üks isik, kelle andmeid käsitleda.")]
    public const string NoSubjects = "personal-data.no-subjects";

    /// <summary>The subject kind is unknown, or nothing is held about the subject.</summary>
    [Text("en", "No personal data is held about this person.")]
    [Text("et", "Selle isiku kohta isikuandmeid ei hoita.")]
    public const string UnknownSubject = "personal-data.unknown-subject";

    /// <summary>The subject's personal data was already erased.</summary>
    [Text("en", "This person's data has already been erased.")]
    [Text("et", "Selle isiku andmed on juba kustutatud.")]
    public const string AlreadyErased = "personal-data.already-erased";

    /// <summary>The subject is a legal person (a company); its data is not personal data.</summary>
    [Text("en", "This is a company, not a natural person; its data is not erased.")]
    [Text("et", "See on ettevõte, mitte füüsiline isik; selle andmeid ei kustutata.")]
    public const string LegalPerson = "personal-data.legal-person";

    /// <summary>The subject still has an open balance in a company's books; <c>balance</c> names it.</summary>
    [Text("en", "This person still has an open balance of {balance:amount}; settle it before erasing the data.")]
    [Text("et", "Sellel isikul on veel avatud saldo {balance:amount}; tasakaalusta see enne andmete kustutamist.")]
    public const string OpenBalance = "personal-data.open-balance";

    /// <summary>The command would store new data naming an erased subject.</summary>
    [Text("en", "This person's data was erased; nothing new can be recorded about them.")]
    [Text("et", "Selle isiku andmed on kustutatud; tema kohta ei saa midagi uut salvestada.")]
    public const string SubjectErased = "personal-data.subject-erased";

    /// <summary>The kernel has no erasure log, so it cannot erase.</summary>
    [Text("en", "Erasure is not set up on this server.")]
    [Text("et", "Kustutamine pole selles serveris seadistatud.")]
    public const string ErasureLogMissing = "personal-data.erasure-log-missing";

    /// <summary>A journal entry's or line's text contains personal data of the step (ledger texts name parties by reference).</summary>
    [Text("en", "A ledger text would contain personal data.")]
    [Text("et", "Pearaamatu tekst sisaldaks isikuandmeid.")]
    public const string InLedgerText = "personal-data.in-ledger-text";

    /// <summary>
    /// A warning's message or arg contains, as whole words, a personal text (with a letter) the step seals; a warning names
    /// parties and people by kind, id and number only (spec docs/specs/command-warnings.md orchestrator decision 1). Rule
    /// <c>no-personal-data-in-warnings</c>, no field. The one way a warning refuses.
    /// </summary>
    [Text("en", "A warning would contain personal data.")]
    [Text("et", "Hoiatus sisaldaks isikuandmeid.")]
    public const string InWarning = "personal-data.in-warning";

    /// <summary>A list-index entry contains more than a short prefix of personal data.</summary>
    [Text("en", "A list index would contain personal data.")]
    [Text("et", "Loendi indeks sisaldaks isikuandmeid.")]
    public const string InListIndex = "personal-data.in-list-index";

    /// <summary>A subject's document key is not due for shredding: it was not erased during retention, or retention has not ended.</summary>
    [Text("en", "This person's document data is not due for shredding.")]
    [Text("et", "Selle isiku dokumendiandmete hävitamise aeg pole veel käes.")]
    [NextStep("en", "Wait until the day after the retention period ends; the daily maintenance shreds the key then.")]
    [NextStep("et", "Oota säilitustähtajale järgneva päevani; igapäevane hooldus hävitab võtme siis.")]
    public const string NotDue = "personal-data.not-due";

    /// <summary>
    /// A module could not say what it knows about a person, so finding, erasing or exporting is refused as a whole. Rule
    /// <c>provider-answers</c>; args <c>slot</c>, <c>provider</c>. Holds nothing of the person.
    /// </summary>
    [Text("en", "The module {provider} could not say what it knows about a person, so nothing was found, exported or erased.")]
    [Text("et", "Moodul {provider} ei saanud öelda, mida ta isiku kohta teab, seega midagi ei leitud, eksporditud ega kustutatud.")]
    [NextStep("en", "Update the module or have it repaired, or uninstall the extension, then try again.")]
    [NextStep("et", "Uuenda moodulit, lase see parandada või eemalda laiendus ja proovi siis uuesti.")]
    public const string ProviderFailed = "personal-data.provider-failed";
}

/// <summary>
/// Text comparisons for personal data (spec personal-data PD61, invoice-line-person-names decision 10): the whole-word,
/// case-insensitive match the kernel uses for <c>personal-data.in-warning</c> and <c>personal-data.in-ledger-text</c>, public
/// so modules can apply the same rule (the slot check of <c>projects.invoice-line-text</c>). The kernel's
/// checks call it from here.
/// </summary>
public static class PersonalDataText
{
    /// <summary>
    /// True when <paramref name="text"/> contains <paramref name="value"/> as whole words, ignoring case
    /// (<see cref="StringComparison.OrdinalIgnoreCase"/>): the match neither starts nor ends inside a word, so a person
    /// named "Sale" is not in "S-1 Sales". Does not test that <paramref name="value"/> holds a letter; callers do.
    /// </summary>
    /// <param name="text">The text searched.</param>
    /// <param name="value">The value looked for.</param>
    public static bool ContainsWords(string text, string value)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length == 0)
        {
            return false;
        }

        for (var at = text.IndexOf(value, StringComparison.OrdinalIgnoreCase); at >= 0; at = text.IndexOf(value, at + 1, StringComparison.OrdinalIgnoreCase))
        {
            var end = at + value.Length;
            if ((at == 0 || !char.IsLetterOrDigit(text[at - 1]) || !char.IsLetterOrDigit(value[0]))
                && (end == text.Length || !char.IsLetterOrDigit(text[end]) || !char.IsLetterOrDigit(value[^1])))
            {
                return true;
            }
        }

        return false;
    }
}
