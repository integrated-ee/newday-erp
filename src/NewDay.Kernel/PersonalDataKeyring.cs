using System.Text.Json;
using System.Text.Json.Nodes;

namespace NewDay.Kernel;

/// <summary>
/// A key store that also answers synchronously, one key per round trip: the last resort of a read that meets a key its
/// operation did not fetch ahead (the plan runner and the state views read synchronously).
/// </summary>
internal interface IPersonalDataKeyStoreSync
{
    (PersonalDataKeyStatus Status, PersonalDataKey? Key) Lookup(TenantId tenant, PersonalDataSubject subject, PersonalDataKeyKind kind);

    PersonalDataKey? GetOrCreate(TenantId tenant, PersonalDataSubject subject, PersonalDataKeyKind kind);
}

/// <summary>
/// The keys one operation (a plan, a read) seals and opens with (spec personal-data decision 3): fetched together, one
/// key-store round trip per batch (PD63), and cached for the operation only, so an erasure elsewhere is seen by the next
/// operation. A plan decides with <see cref="Deferring"/> on: a key it has not fetched reads as missing (the text as the
/// placeholder), the kernel fetches every key the decision missed in one round trip and decides again.
/// </summary>
internal sealed class PersonalDataKeyring
{
    // stub for tests (#811): docs/specs/provenance-shared-key.md "Public surface" (decisions 1, 3, 6 and 8).

    /// <summary>The stored form of one provenance text for its whole list: <c>pd1:</c> for one person, <c>pd2:</c> for more.</summary>
    /// <param name="text">The text with its people and key kinds, in sealing order.</param>
    public string SealShared(SharedPersonalText text) => throw new NotImplementedException("stub for tests (#811)");

    /// <summary>What an ordinary read shows of one stored provenance text: the text, or <c>[erased]</c>.</summary>
    /// <param name="text">The stored text with its exact people (keys given) or its candidates (keys null).</param>
    public string OpenShared(SharedPersonalText text) => throw new NotImplementedException("stub for tests (#811)");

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

    /// <summary>Fetches both keys of every subject whose personal data the stored JSON values hold, in one round trip.</summary>
    public Task FetchForAsync(IEnumerable<(string? Json, Type? Type)> stored, CancellationToken cancellationToken)
    {
        var subjects = new HashSet<PersonalDataSubject>();
        foreach (var (json, type) in stored)
        {
            if (json is null || type is null || !PersonalDataInventory.Holds(type) || !json.Contains(PersonalDataCipher.Prefix, StringComparison.Ordinal))
            {
                continue;
            }

            foreach (var text in PersonalDataInventory.Texts(JsonNode.Parse(json), type))
            {
                if (PersonalDataCipher.SealedWith(text.Value) is not null)
                {
                    subjects.Add(text.Subject);
                }
            }
        }

        return FetchAsync(subjects, cancellationToken);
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

    /// <summary>
    /// Opens one layer of a text sealed for one of several candidate subjects (a provenance sealed for some of the subjects
    /// its step named): the text, the placeholder (an erased or restricted subject), or null when the layer was not sealed
    /// for this subject (no such key, or it does not open with it), so the next candidate is tried.
    /// </summary>
    public string? OpenIfSealedFor(PersonalText text)
    {
        if (PersonalDataCipher.SealedWith(text.Value) is not { } kind)
        {
            return null;
        }

        // Only a key that opens the layer shows it was sealed for this subject: a missing or shredded key proves nothing,
        // so the caller tries the other candidates and reads the placeholder when none opens it.
        var (status, key, _) = Get(text.Subject, kind);
        if (status != PersonalDataKeyStatus.Active || key is null || !PersonalDataCipher.TryOpen(key, text.Subject, text.Path, text.Value, out _))
        {
            return null;
        }

        return Open(text with { Key = kind });
    }

    /// <summary>The stored JSON of a value: every personal text sealed.</summary>
    public string Serialize(object? value)
    {
        if (value is null || !PersonalDataInventory.Holds(value.GetType()))
        {
            return KernelJson.Serialize(value);
        }

        var node = JsonSerializer.SerializeToNode(value, value.GetType(), KernelJson.Options);
        PersonalDataInventory.Walk(node, value.GetType(), Seal);
        return node!.ToJsonString(KernelJson.Options);
    }

    /// <summary>A stored JSON value read as an ordinary read shows it.</summary>
    public object? Deserialize(string json, Type type) => PersonalDataViews.Deserialize(json, type, Open);

    /// <summary>A stored JSON value with every personal text opened as an ordinary read shows it, still as JSON.</summary>
    public JsonNode? OpenNode(string json, Type type)
    {
        var node = JsonNode.Parse(json);
        PersonalDataInventory.Walk(node, type, Open);
        return node;
    }
}
