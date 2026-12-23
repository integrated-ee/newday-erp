using System.Text.Json;
using System.Text.Json.Nodes;

namespace NewDay.Kernel;

/// <summary>
/// A key store that also answers synchronously: the last resort of a read that meets a key its operation did not fetch
/// ahead (the plan runner and the state views read synchronously).
/// </summary>
internal interface IPersonalDataKeyStoreSync
{
    /// <summary>One key, in one round trip.</summary>
    (PersonalDataKeyStatus Status, PersonalDataKey? Key) Lookup(TenantId tenant, PersonalDataSubject subject, PersonalDataKeyKind kind);

    /// <summary>
    /// Several keys in one round trip, as <see cref="IPersonalDataKeyStore.FindManyAsync"/>: the keys of everybody a
    /// provenance text names (spec provenance-shared-key decision 13). Creates nothing.
    /// </summary>
    IReadOnlyDictionary<(PersonalDataSubject Subject, PersonalDataKeyKind Kind), PersonalDataKeyLookup> LookupMany(
        TenantId tenant, IReadOnlyCollection<(PersonalDataSubject Subject, PersonalDataKeyKind Kind)> keys);

    /// <summary>One key, created on first use; null when it was erased.</summary>
    PersonalDataKey? GetOrCreate(TenantId tenant, PersonalDataSubject subject, PersonalDataKeyKind kind);
}

/// <summary>
/// The keys one operation (a plan, a read) seals and opens with (spec personal-data decision 3): fetched together, one
/// key-store round trip per batch (PD63), and cached for the operation only, so an erasure elsewhere is seen by the next
/// operation. A plan decides with <see cref="Deferring"/> on: a key it has not fetched reads as missing (the text as the
/// placeholder), the kernel fetches every key the decision missed in one round trip and decides again. A provenance text
/// is sealed and opened once for everybody it concerns (<see cref="SealShared"/>, <see cref="OpenShared(SharedPersonalText)"/>,
/// spec provenance-shared-key decisions 1, 3, 6, 8 and 13).
/// </summary>
internal sealed class PersonalDataKeyring
{
    private readonly IPersonalDataKeyStore _store;
    private readonly Func<TenantId> _tenant;
    private readonly Func<CancellationToken, ValueTask<TenantId>> _tenantAsync;
    private readonly Dictionary<(PersonalDataSubject, PersonalDataKeyKind), (PersonalDataKeyStatus Status, byte[]? Key)> _cache = [];
    private readonly HashSet<PersonalDataSubject> _erasing = [];
    private readonly HashSet<PersonalDataSubject> _missed = [];
    private readonly HashSet<(PersonalDataSubject, PersonalDataKeyKind)> _refetched = [];
    private TenantId? _resolved;

    /// <param name="store">The key store.</param>
    /// <param name="tenant">The tenant, resolved when the first key is needed.</param>
    /// <param name="tenantAsync">The same, without blocking.</param>
    public PersonalDataKeyring(IPersonalDataKeyStore store, Func<TenantId> tenant, Func<CancellationToken, ValueTask<TenantId>> tenantAsync)
    {
        _store = store;
        _tenant = tenant;
        _tenantAsync = tenantAsync;
    }

    /// <summary>
    /// While true, a key that is not fetched yet is not looked up: the text it seals reads as the placeholder and the
    /// subject is noted (<see cref="HasMissed"/>), so the caller fetches them together and runs again.
    /// </summary>
    public bool Deferring { get; set; }

    /// <summary>True when a read while <see cref="Deferring"/> met a key that is not fetched.</summary>
    public bool HasMissed => _missed.Count > 0;

    /// <summary>How many reads met a key that was not fetched, ever: a value read meanwhile is incomplete and is read again.</summary>
    public int Misses { get; private set; }

    private TenantId Tenant => _resolved ??= _tenant();

    private async ValueTask<TenantId> TenantAsync(CancellationToken cancellationToken) => _resolved ??= await _tenantAsync(cancellationToken).ConfigureAwait(false);

    /// <summary>Treats the subjects as erased (their keys are about to be shredded by the commit in progress).</summary>
    public void Erasing(IEnumerable<PersonalDataSubject> subjects) => _erasing.UnionWith(subjects);

    /// <summary>
    /// Fetches both keys of every subject a deferred read missed, in one round trip, and forgets the misses. True when the
    /// fetch found a key that exists or was erased: reading again can open more than before. False when every key it
    /// fetched is missing from the store: the caller reads once more without deferring, so a lost key is a fault
    /// (<see cref="PersonalDataKeyMissingException"/>), never another round (spec personal-data PD64).
    /// </summary>
    public async Task<bool> FetchMissedAsync(CancellationToken cancellationToken)
    {
        var missed = _missed.ToArray();
        _missed.Clear();
        await FetchAsync(missed, cancellationToken).ConfigureAwait(false);
        return missed.Any(s => _cache.TryGetValue((s, PersonalDataKeyKind.Master), out var m) && m.Status != PersonalDataKeyStatus.None
            || _cache.TryGetValue((s, PersonalDataKeyKind.Document), out var d) && d.Status != PersonalDataKeyStatus.None);
    }

    /// <summary>
    /// Fetches both keys of every subject whose personal data the stored JSON values hold, in one round trip: texts in either
    /// sealed form, a provenance text for each person of its list (spec provenance-shared-key decision 13).
    /// </summary>
    public Task FetchForAsync(IEnumerable<(string? Json, Type? Type)> stored, CancellationToken cancellationToken) =>
        FetchAsync(SubjectsSealedIn(stored), cancellationToken);

    /// <summary>
    /// The subjects whose sealed personal data the stored JSON values hold: texts in either sealed form, a provenance text
    /// for each person of its list.
    /// </summary>
    public static IReadOnlySet<PersonalDataSubject> SubjectsSealedIn(IEnumerable<(string? Json, Type? Type)> stored)
    {
        var subjects = new HashSet<PersonalDataSubject>();
        foreach (var (json, type) in stored)
        {
            if (json is null || type is null || !PersonalDataInventory.Holds(type)
                || (!json.Contains(PersonalDataCipher.Prefix, StringComparison.Ordinal) && !json.Contains(PersonalDataSharedCipher.Prefix, StringComparison.Ordinal)))
            {
                continue;
            }

            foreach (var text in PersonalDataInventory.Texts(JsonNode.Parse(json), type))
            {
                if (ProvenanceSealing.HasSealedForm(text.Value))
                {
                    subjects.Add(text.Subject);
                }
            }
        }

        return subjects;
    }

    /// <summary>Fetches both keys of the subjects not fetched yet, in one round trip (none when all are).</summary>
    public async Task FetchAsync(IEnumerable<PersonalDataSubject> subjects, CancellationToken cancellationToken)
    {
        var wanted = subjects
            .Distinct()
            .SelectMany(s => new[] { (s, PersonalDataKeyKind.Master), (s, PersonalDataKeyKind.Document) })
            .Where(k => !_cache.ContainsKey(k))
            .ToArray();
        if (wanted.Length == 0)
        {
            return;
        }

        var found = await _store.FindManyAsync(await TenantAsync(cancellationToken).ConfigureAwait(false), wanted, cancellationToken).ConfigureAwait(false);
        foreach (var key in wanted)
        {
            var lookup = found.GetValueOrDefault(key);
            _cache[key] = lookup?.Key is { } material ? (PersonalDataKeyStatus.Active, material.Material.ToArray()) : (lookup?.Status ?? PersonalDataKeyStatus.None, null);
        }
    }

    /// <summary>Creates the keys a commit seals with, before it writes (never in a simulation), in one round trip.</summary>
    public async Task CreateAsync(IEnumerable<(PersonalDataSubject Subject, PersonalDataKeyKind Kind)> keys, CancellationToken cancellationToken)
    {
        var wanted = keys
            .Distinct()
            .Where(k => !_cache.TryGetValue(k, out var cached) || cached.Status == PersonalDataKeyStatus.None)
            .ToArray();
        if (wanted.Length == 0)
        {
            return;
        }

        var created = await _store.GetOrCreateManyAsync(await TenantAsync(cancellationToken).ConfigureAwait(false), wanted, cancellationToken).ConfigureAwait(false);
        foreach (var key in wanted)
        {
            _cache[key] = created.GetValueOrDefault(key) is { } material ? (PersonalDataKeyStatus.Active, material.Material.ToArray()) : (PersonalDataKeyStatus.Erased, null);
        }
    }

    /// <summary>
    /// Where a key stands and its material, from the cache, or else from the store (one round trip); while
    /// <see cref="Deferring"/>, not from the store: <c>Known</c> false and the subject noted.
    /// </summary>
    private (PersonalDataKeyStatus Status, byte[]? Key, bool Known) Get(PersonalDataSubject subject, PersonalDataKeyKind kind)
    {
        if (_cache.TryGetValue((subject, kind), out var cached))
        {
            return (cached.Status, cached.Key, true);
        }

        if (Deferring)
        {
            _missed.Add(subject);
            Misses++;
            return (PersonalDataKeyStatus.None, null, false);
        }

        var (status, key) = _store is IPersonalDataKeyStoreSync sync
            ? sync.Lookup(Tenant, subject, kind)
            : LookupBlocking(subject, kind);
        var result = (status, key?.Material.ToArray());
        _cache[(subject, kind)] = result;
        return (result.status, result.Item2, true);
    }

    /// <summary>A store without a synchronous path (a test double): the last resort of a read nothing fetched ahead.</summary>
    private (PersonalDataKeyStatus Status, PersonalDataKey? Key) LookupBlocking(PersonalDataSubject subject, PersonalDataKeyKind kind)
    {
        var found = _store.FindManyAsync(Tenant, [(subject, kind)]).GetAwaiter().GetResult().GetValueOrDefault((subject, kind));
        return (found?.Key is not null ? PersonalDataKeyStatus.Active : found?.Status ?? PersonalDataKeyStatus.None, found?.Key);
    }

    /// <summary>True when the subject's master key is shredded (or the commit in progress erases it).</summary>
    public bool IsErased(PersonalDataSubject subject) => _erasing.Contains(subject) || Get(subject, PersonalDataKeyKind.Master).Status == PersonalDataKeyStatus.Erased;

    /// <summary>The sealed form of a text; the placeholder when the key is shredded; created when it does not exist yet.</summary>
    public string? Seal(PersonalText text)
    {
        var (status, key, _) = Get(text.Subject, text.Key);
        if (status == PersonalDataKeyStatus.None)
        {
            var created = _store is IPersonalDataKeyStoreSync sync
                ? sync.GetOrCreate(Tenant, text.Subject, text.Key)
                : _store.GetOrCreateAsync(Tenant, text.Subject, text.Key).GetAwaiter().GetResult();
            (status, key) = created is null ? (PersonalDataKeyStatus.Erased, null) : (PersonalDataKeyStatus.Active, created.Material.ToArray());
            _cache[(text.Subject, text.Key)] = (status, key);
        }

        return status == PersonalDataKeyStatus.Active && !_erasing.Contains(text.Subject)
            ? PersonalDataCipher.Seal(key, text.Key, text.Subject, text.Path, text.Value)
            : ErasedPersonalData.Placeholder;
    }

    /// <summary>The sealed form when every key exists and none is shredded; else null (the value cannot be sealed as it was).</summary>
    public string? SealIfKnown(PersonalText text)
    {
        var (status, key, _) = Get(text.Subject, text.Key);
        return status == PersonalDataKeyStatus.Active ? PersonalDataCipher.Seal(key, text.Key, text.Subject, text.Path, text.Value) : null;
    }

    /// <summary>
    /// What an ordinary read shows of a stored text (spec personal-data decision 5): the opened text, or the placeholder
    /// when the master key is shredded (all of the subject's data) or the document key is (document data). A sealed text
    /// whose key is neither present nor shredded is a fault.
    /// </summary>
    public string? Open(PersonalText text) => Open(text, includeRestricted: false, out _);

    /// <summary>Opens a stored text; with <paramref name="includeRestricted"/> restricted document data opens too.</summary>
    public string? Open(PersonalText text, bool includeRestricted, out bool restricted)
    {
        restricted = false;
        var sealedWith = PersonalDataCipher.SealedWith(text.Value);
        if (sealedWith is not { } kind)
        {
            return null;
        }

        // A sealed text proves its key was created: a key this operation saw missing (a commit elsewhere may have created it
        // since) is fetched again, once per keyring. Missing again, it is lost: Get answers from the cache, even while
        // deferring, and the text below is a fault (PD64), so a decision never waits for a key that will not come.
        if (_cache.TryGetValue((text.Subject, kind), out var seen) && seen.Status == PersonalDataKeyStatus.None && _refetched.Add((text.Subject, kind)))
        {
            _cache.Remove((text.Subject, PersonalDataKeyKind.Master));
            _cache.Remove((text.Subject, PersonalDataKeyKind.Document));
        }

        var master = Get(text.Subject, PersonalDataKeyKind.Master);
        var (status, key, known) = kind == PersonalDataKeyKind.Master ? master : Get(text.Subject, kind);
        if (!master.Known || !known)
        {
            // Deferred: the decision runs again once the keys are fetched.
            return ErasedPersonalData.Placeholder;
        }

        var masterErased = _erasing.Contains(text.Subject) || master.Status == PersonalDataKeyStatus.Erased;
        if (kind == PersonalDataKeyKind.Master && masterErased)
        {
            return ErasedPersonalData.Placeholder;
        }

        if (status == PersonalDataKeyStatus.Erased)
        {
            return ErasedPersonalData.Placeholder;
        }

        if (kind == PersonalDataKeyKind.Document && masterErased)
        {
            restricted = true;
            if (!includeRestricted)
            {
                return ErasedPersonalData.Placeholder;
            }
        }

        if (key is null)
        {
            throw new PersonalDataKeyMissingException($"The {(kind == PersonalDataKeyKind.Master ? "master" : "document")} key of {text.Subject} is missing although it was never erased; restore the key store.");
        }

        return PersonalDataCipher.TryOpen(key, text.Subject, text.Path, text.Value, out var plaintext)
            ? plaintext
            : throw new PersonalDataKeyMissingException($"A sealed value of {text.Subject} at '{text.Path}' does not open with its key; the key store does not match the data.");
    }

    /// <summary>The stored JSON of a value: every personal text sealed.</summary>
    public string Serialize(object? value)
    {
        if (value is null || !PersonalDataInventory.Holds(value.GetType()))
        {
            return KernelJson.Serialize(value);
        }

        var node = JsonSerializer.SerializeToNode(value, value.GetType(), KernelJson.Options);
        PersonalDataInventory.Walk(node, value.GetType(), Seal, SealShared);
        return node!.ToJsonString(KernelJson.Options);
    }

    /// <summary>A stored JSON value read as an ordinary read shows it.</summary>
    public object? Deserialize(string json, Type type) => PersonalDataViews.Deserialize(json, type, Open, OpenShared);

    /// <summary>A stored JSON value with every personal text opened as an ordinary read shows it, still as JSON.</summary>
    public JsonNode? OpenNode(string json, Type type)
    {
        var node = JsonNode.Parse(json);
        PersonalDataInventory.Walk(node, type, Open, OpenShared);
        return node;
    }

    // ---- A provenance text of everybody it concerns (spec provenance-shared-key) ----------------------------------------

    /// <summary>
    /// The stored form of one provenance text for its whole list (decision 1): <c>pd1:</c> for one person, <c>pd2:</c> for
    /// two or more, with the keys this operation holds (created when they do not exist yet). <c>[erased]</c> when a
    /// person's key is shredded or the commit in progress erases the person (decision 8), and for a text that already has
    /// a sealed form (decision 3); an <c>[erased]</c> text is kept, never sealed.
    /// </summary>
    /// <param name="text">The text with its people and key kinds, in sealing order.</param>
    /// <exception cref="ArgumentException">A person has no key kind.</exception>
    public string SealShared(SharedPersonalText text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Value == ErasedPersonalData.Placeholder || text.People.Count == 0)
        {
            return text.Value;
        }

        if (ProvenanceSealing.HasSealedForm(text.Value))
        {
            return ErasedPersonalData.Placeholder;
        }

        var people = new (PersonalDataSubject Subject, PersonalDataKeyKind Kind)[text.People.Count];
        for (var i = 0; i < people.Length; i++)
        {
            people[i] = (text.People[i].Subject, text.People[i].Key
                ?? throw new ArgumentException($"A text is sealed for people with their key kinds; {text.People[i].Subject} has none.", nameof(text)));
        }

        if (people.Length == 1)
        {
            return Seal(new PersonalText(people[0].Subject, people[0].Kind, text.Path, text.Value)) ?? ErasedPersonalData.Placeholder;
        }

        KeysToSealWith(people);
        var holders = new SharedKeyHolder[people.Length];
        for (var i = 0; i < people.Length; i++)
        {
            var (subject, kind) = people[i];
            if (!_cache.TryGetValue((subject, kind), out var cached) || cached.Status != PersonalDataKeyStatus.Active || cached.Key is null || _erasing.Contains(subject))
            {
                return ErasedPersonalData.Placeholder;
            }

            holders[i] = new SharedKeyHolder(subject, kind, cached.Key);
        }

        return PersonalDataSharedCipher.Seal(text.Path, text.Value, holders);
    }

    /// <summary>
    /// What an ordinary read shows of one stored provenance text: the text, or <c>[erased]</c> (decisions 3, 6 and 8). With
    /// its exact people (keys given, an approval) a lost key, letters that do not match the list or a text that does not
    /// open is a fault (<see cref="PersonalDataKeyMissingException"/>); with candidates (keys null, an audit record's
    /// reads) each is <c>[erased]</c>. An erased or restricted person reads <c>[erased]</c> first, whatever else is wrong.
    /// A plain text is kept.
    /// </summary>
    /// <param name="text">The stored text with its exact people (keys given) or its candidates (keys null).</param>
    /// <exception cref="PersonalDataKeyMissingException">The exact list's text cannot be opened though nobody is erased.</exception>
    public string OpenShared(SharedPersonalText text) => OpenShared(text, null, out _);

    /// <summary>
    /// As <see cref="OpenShared(SharedPersonalText)"/>, for an export (spec provenance-shared-key decision 10): a person
    /// whose master key is shredded and whose document key is kept (restricted) opens their document share only when
    /// <paramref name="restrictedMayOpen"/> holds them.
    /// </summary>
    /// <param name="text">The stored text.</param>
    /// <param name="restrictedMayOpen">The restricted people whose share may open; null: none.</param>
    /// <param name="restricted">True when one of the text's people is restricted.</param>
    public string OpenShared(SharedPersonalText text, IReadOnlySet<PersonalDataSubject>? restrictedMayOpen, out bool restricted) =>
        OpenShared(text, restrictedMayOpen, out restricted, out _);

    /// <summary>As the other overload; also says whom the text is sealed for, which of an audit record's candidates only opening tells.</summary>
    /// <param name="text">The stored text.</param>
    /// <param name="restrictedMayOpen">The restricted people whose share may open; null: none.</param>
    /// <param name="restricted">True when one of the text's people is restricted.</param>
    /// <param name="people">The people the text is sealed for; empty when none of an audit record's candidates open it.</param>
    internal string OpenShared(SharedPersonalText text, IReadOnlySet<PersonalDataSubject>? restrictedMayOpen, out bool restricted, out IReadOnlyList<PersonalDataSubject> people)
    {
        ArgumentNullException.ThrowIfNull(text);
        restricted = false;
        people = [.. text.People.Select(p => p.Subject)];
        var shared = PersonalDataSharedCipher.SealedWith(text.Value);
        if (shared is null && PersonalDataCipher.SealedWith(text.Value) is null)
        {
            return text.Value;
        }

        if (text.People.Count == 0)
        {
            return ErasedPersonalData.Placeholder;
        }

        return text.People.All(p => p.Key is not null)
            ? OpenExact(text, shared, restrictedMayOpen, out restricted)
            : OpenAmongCandidates(text, shared, restrictedMayOpen, out restricted, out people);
    }

    /// <summary>An approval's text: everybody is known with their key kind (decision 6).</summary>
    private string OpenExact(SharedPersonalText text, IReadOnlyList<PersonalDataKeyKind>? shared, IReadOnlySet<PersonalDataSubject>? restrictedMayOpen, out bool restricted)
    {
        restricted = false;
        var people = text.People.Select(p => (p.Subject, Kind: p.Key!.Value)).ToArray();

        // A sealed text proves its keys were created: a key this operation saw missing (a commit elsewhere may have created
        // it since) is fetched again, once per keyring, with the others in one call.
        foreach (var (subject, kind) in people)
        {
            if (_cache.TryGetValue((subject, kind), out var seen) && seen.Status == PersonalDataKeyStatus.None && _refetched.Add((subject, kind)))
            {
                _cache.Remove((subject, PersonalDataKeyKind.Master));
                _cache.Remove((subject, PersonalDataKeyKind.Document));
            }
        }

        if (!Ready(people.Select(p => p.Subject)))
        {
            // Deferred: the decision runs again once the keys are fetched.
            return ErasedPersonalData.Placeholder;
        }

        // First, anybody erased or restricted: this wins over a lost key or a text that does not open.
        foreach (var (subject, kind) in people)
        {
            var masterErased = _erasing.Contains(subject) || _cache[(subject, PersonalDataKeyKind.Master)].Status == PersonalDataKeyStatus.Erased;
            if ((kind == PersonalDataKeyKind.Master && masterErased) || _cache[(subject, kind)].Status == PersonalDataKeyStatus.Erased)
            {
                return ErasedPersonalData.Placeholder;
            }

            if (kind == PersonalDataKeyKind.Document && masterErased)
            {
                restricted = true;
                if (restrictedMayOpen is null || !restrictedMayOpen.Contains(subject))
                {
                    return ErasedPersonalData.Placeholder;
                }
            }
        }

        var keys = new byte[people.Length][];
        for (var i = 0; i < people.Length; i++)
        {
            var (subject, kind) = people[i];
            keys[i] = _cache[(subject, kind)].Key
                ?? throw new PersonalDataKeyMissingException($"The {KindName(kind)} key of {subject} is missing although it was never erased; restore the key store.");
        }

        if (shared is not null)
        {
            if (shared.Count != people.Length || !shared.SequenceEqual(people.Select(p => p.Kind)))
            {
                throw new PersonalDataKeyMissingException($"A sealed value at '{text.Path}' names {shared.Count} people or other key kinds than the {people.Length} it is listed for; the stored data does not match.");
            }

            var holders = people.Select((p, i) => new SharedKeyHolder(p.Subject, p.Kind, keys[i])).ToArray();
            return PersonalDataSharedCipher.TryOpen(text.Path, text.Value, holders, out var plaintext)
                ? Shown(plaintext)
                : throw new PersonalDataKeyMissingException($"A sealed value at '{text.Path}' does not open with the keys of the people it is listed for; the key store does not match the data.");
        }

        // The old form (before #811): one layer per person, the last person's outermost; each person opens their own layer.
        var current = text.Value;
        for (var i = people.Length - 1; i >= 0; i--)
        {
            var (subject, kind) = people[i];
            if (PersonalDataCipher.SealedWith(current) != kind)
            {
                throw new PersonalDataKeyMissingException($"A sealed value at '{text.Path}' has fewer layers or other key kinds than the {people.Length} people it is listed for; the stored data does not match.");
            }

            if (!PersonalDataCipher.TryOpen(keys[i], subject, text.Path, current, out var opened))
            {
                throw new PersonalDataKeyMissingException($"A sealed value of {subject} at '{text.Path}' does not open with its key; the key store does not match the data.");
            }

            current = opened;
        }

        return Shown(current);
    }

    /// <summary>
    /// An audit record's text: its candidates are the people its step read, in sealing order, some of whom it was not
    /// sealed for (decision 6). Every failure reads <c>[erased]</c>.
    /// </summary>
    private string OpenAmongCandidates(SharedPersonalText text, IReadOnlyList<PersonalDataKeyKind>? shared, IReadOnlySet<PersonalDataSubject>? restrictedMayOpen, out bool restricted, out IReadOnlyList<PersonalDataSubject> people)
    {
        restricted = false;
        people = [];
        var candidates = text.People.Select(p => p.Subject).ToArray();
        if (!Ready(candidates))
        {
            return ErasedPersonalData.Placeholder;
        }

        string? opened;
        IEnumerable<(PersonalDataSubject Subject, PersonalDataKeyKind Kind)> found;
        if (shared is not null)
        {
            // Share i is tried with the candidates after the one that opened share i - 1: about two attempts per candidate.
            if (PersonalDataSharedCipher.Find(text.Path, text.Value, candidates, ActiveKey) is not { } holders)
            {
                return ErasedPersonalData.Placeholder;
            }

            found = holders.Select(h => (h.Subject, h.Kind));
            opened = PersonalDataSharedCipher.TryOpen(text.Path, text.Value, holders, out var plaintext) ? plaintext : null;
        }
        else
        {
            // The old form: layers from the outside in, each opened by a candidate before the one that opened the last.
            var layers = new List<(PersonalDataSubject Subject, PersonalDataKeyKind Kind)>();
            var current = text.Value;
            var limit = candidates.Length;
            while (PersonalDataCipher.SealedWith(current) is { } kind)
            {
                string? layer = null;
                for (var j = limit - 1; j >= 0 && layer is null; j--)
                {
                    if (ActiveKey(candidates[j], kind) is { } key && PersonalDataCipher.TryOpen(key.Span, candidates[j], text.Path, current, out var inner))
                    {
                        layer = inner;
                        limit = j;
                        layers.Add((candidates[j], kind));
                    }
                }

                if (layer is null)
                {
                    return ErasedPersonalData.Placeholder;
                }

                current = layer;
            }

            found = layers;
            opened = current;
        }

        foreach (var (subject, kind) in found)
        {
            var masterErased = _erasing.Contains(subject) || _cache[(subject, PersonalDataKeyKind.Master)].Status == PersonalDataKeyStatus.Erased;
            if (kind == PersonalDataKeyKind.Master && masterErased)
            {
                return ErasedPersonalData.Placeholder;
            }

            if (kind == PersonalDataKeyKind.Document && masterErased)
            {
                restricted = true;
                if (restrictedMayOpen is null || !restrictedMayOpen.Contains(subject))
                {
                    return ErasedPersonalData.Placeholder;
                }
            }
        }

        if (opened is null)
        {
            return ErasedPersonalData.Placeholder;
        }

        people = [.. found.Select(f => f.Subject)];
        return Shown(opened);
    }

    /// <summary>
    /// True when one of the people is erased, wholly or during retention: why a text sealed for some of them may not open.
    /// Only for people whose keys were fetched.
    /// </summary>
    internal bool AnyErased(IEnumerable<PersonalDataSubject> people) =>
        people.Any(p => _erasing.Contains(p)
            || _cache[(p, PersonalDataKeyKind.Master)].Status == PersonalDataKeyStatus.Erased
            || _cache[(p, PersonalDataKeyKind.Document)].Status == PersonalDataKeyStatus.Erased);

    /// <summary>Forgets the keys the store did not have, so the next fetch asks again: a commit elsewhere may have created them since.</summary>
    internal void ForgetMissing()
    {
        foreach (var key in _cache.Where(k => k.Value.Status == PersonalDataKeyStatus.None).Select(k => k.Key).ToArray())
        {
            _cache.Remove(key);
        }
    }

    /// <summary>What comes out of a sealed text: never opened again; when it still has a sealed form, <c>[erased]</c> (PV104).</summary>
    private static string Shown(string opened) => ProvenanceSealing.HasSealedForm(opened) ? ErasedPersonalData.Placeholder : opened;

    /// <summary>A person's key of one kind when this operation holds it (the cache); else null.</summary>
    private ReadOnlyMemory<byte>? ActiveKey(PersonalDataSubject subject, PersonalDataKeyKind kind) =>
        _cache.TryGetValue((subject, kind), out var cached) && cached.Status == PersonalDataKeyStatus.Active && cached.Key is { } key ? key : null;

    /// <summary>
    /// Both keys of every person not fetched yet, in one call (decision 13); true when the cache holds them all. While
    /// <see cref="Deferring"/>, not from the store: every such person is noted (<see cref="HasMissed"/>) and false, so the
    /// caller fetches them together and runs again.
    /// </summary>
    private bool Ready(IEnumerable<PersonalDataSubject> people)
    {
        var missing = people
            .Distinct()
            .Where(s => !_cache.ContainsKey((s, PersonalDataKeyKind.Master)) || !_cache.ContainsKey((s, PersonalDataKeyKind.Document)))
            .ToArray();
        if (missing.Length == 0)
        {
            return true;
        }

        if (Deferring)
        {
            _missed.UnionWith(missing);
            Misses++;
            return false;
        }

        FetchNow(missing);
        return true;
    }

    /// <summary>Both keys of the people not in the cache, in one call to the store.</summary>
    private void FetchNow(IEnumerable<PersonalDataSubject> people)
    {
        var wanted = people
            .Distinct()
            .SelectMany(s => new[] { (s, PersonalDataKeyKind.Master), (s, PersonalDataKeyKind.Document) })
            .Where(k => !_cache.ContainsKey(k))
            .ToArray();
        if (wanted.Length == 0)
        {
            return;
        }

        var found = _store is IPersonalDataKeyStoreSync sync
            ? sync.LookupMany(Tenant, wanted)
            : _store.FindManyAsync(Tenant, wanted).GetAwaiter().GetResult();
        foreach (var key in wanted)
        {
            var lookup = found.GetValueOrDefault(key);
            _cache[key] = lookup?.Key is { } material ? (PersonalDataKeyStatus.Active, material.Material.ToArray()) : (lookup?.Status ?? PersonalDataKeyStatus.None, null);
        }
    }

    /// <summary>
    /// The keys a text of several people is sealed with: fetched together when this operation does not hold them (a
    /// commit created them before it writes), and created where none exists yet.
    /// </summary>
    private void KeysToSealWith(IReadOnlyList<(PersonalDataSubject Subject, PersonalDataKeyKind Kind)> keys)
    {
        if (keys.All(k => _cache.TryGetValue(k, out var cached) && cached.Status != PersonalDataKeyStatus.None))
        {
            return;
        }

        FetchNow(keys.Where(k => !_cache.ContainsKey(k)).Select(k => k.Subject));
        var missing = keys.Where(k => !_cache.TryGetValue(k, out var cached) || cached.Status == PersonalDataKeyStatus.None).Distinct().ToArray();
        if (missing.Length == 0)
        {
            return;
        }

        if (_store is IPersonalDataKeyStoreSync sync)
        {
            foreach (var (subject, kind) in missing)
            {
                _cache[(subject, kind)] = sync.GetOrCreate(Tenant, subject, kind) is { } key ? (PersonalDataKeyStatus.Active, key.Material.ToArray()) : (PersonalDataKeyStatus.Erased, null);
            }

            return;
        }

        var created = _store.GetOrCreateManyAsync(Tenant, missing).GetAwaiter().GetResult();
        foreach (var key in missing)
        {
            _cache[key] = created.GetValueOrDefault(key) is { } material ? (PersonalDataKeyStatus.Active, material.Material.ToArray()) : (PersonalDataKeyStatus.Erased, null);
        }
    }

    private static string KindName(PersonalDataKeyKind kind) => kind == PersonalDataKeyKind.Master ? "master" : "document";
}
