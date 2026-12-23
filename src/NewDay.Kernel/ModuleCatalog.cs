using System.Collections.Frozen;
using System.Collections.ObjectModel;

namespace NewDay.Kernel;

/// <summary>
/// Everything the installed modules registered, checked as a whole. Built once at startup with
/// <see cref="Build"/>; immutable afterwards and safe to share between threads. Every kernel
/// implementation (in-memory for tests, PostgreSQL for production) runs commands from a catalog.
/// </summary>
public sealed partial class ModuleCatalog
{
    private readonly Dictionary<Type, HandlerRegistration> _handlers = [];
    private readonly Dictionary<Type, string> _eventNames = [];
    private readonly Dictionary<Type, string> _eventModules = [];
    private readonly Dictionary<string, Type> _eventTypes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ProjectionRegistration> _projections = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Type> _records = new(StringComparer.Ordinal);
    private readonly HashSet<string> _internalRecords = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SyncProjectionRegistration> _syncProjections = new(StringComparer.Ordinal);
    private readonly Dictionary<Type, List<SyncProjectionRegistration>> _syncProjectionsByEvent = [];
    private readonly Dictionary<string, List<RecordDirectoryRegistration>> _directoriesByRecord = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<RecordProjectionRegistration>> _recordProjectionsByRecord = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ReadModelRegistration> _readModels = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ListIndexRegistration> _listIndexes = new(StringComparer.Ordinal);
    private readonly List<SearchDefinition> _searches = [];
    private readonly Dictionary<string, ListIndexRegistration[]> _listIndexesByCategory = new(StringComparer.Ordinal);
    private IReadOnlyDictionary<string, ReadModelInfo>? _readModelInfos;
    private IReadOnlySet<string>? _personalDataKinds;
    private HashSet<string>? _customFieldEntities;
    private FrozenSet<string>? _attachmentCategories;
    private readonly Dictionary<Type, List<Func<Command, IReadContext, Command>>> _defaulters = [];
    private readonly Dictionary<Type, List<Func<Command, IReadContext, IEnumerable<TypedError>>>> _validators = [];
    private readonly Dictionary<Type, List<RegisteredContributor>> _contributors = [];
    private readonly Dictionary<string, SlotRegistration> _slots = new(StringComparer.Ordinal);
    private readonly Dictionary<Type, List<Func<Event, IReadContext, IEnumerable<Command>>>> _syncReactors = [];
    private readonly Dictionary<Type, List<object>> _asyncReactors = [];
    private readonly List<string> _modules = [];
    private readonly List<System.Reflection.Assembly> _moduleAssemblies = [];
    private readonly List<CountryPack> _countryPacks = [];
    private readonly List<ILineExplainer> _lineExplainers = [];
    private AccountNameSource? _accountNames;
    private (string Module, string Command)? _periodOpener;
    private readonly HashSet<Type> _closingCommands = [];
    private readonly List<string> _problems = [];
    private readonly List<string> _notices = [];
    private readonly HashSet<Type> _kernelEvents = [];
    private readonly HashSet<Type> _surfaced = [];
    private readonly Dictionary<Type, HashSet<string>> _scheduledInputMembers = [];
    private readonly List<RecordReadDefinition> _recordReads = [];
    private readonly List<QueryDefinition> _queries = [];
    private readonly List<SourceKindDefinition> _sourceKinds = [];
    private readonly List<LookupDefinition> _lookups = [];
    private readonly List<string> _views = [];
    private readonly HashSet<string> _viewIds = new(StringComparer.Ordinal);
    private readonly List<(string ViewId, IReadOnlyDictionary<string, IReadOnlyList<string>> Keywords)> _viewKeywords = [];
    private readonly List<RegisteredEndpoint> _endpoints = [];
    private readonly List<(string Module, string Entity, IReadOnlyList<RelatedList> Related, IReadOnlyList<RecordAction> Actions)> _recordExtensions = [];
    private readonly Dictionary<string, string> _moduleFeatures = new(StringComparer.Ordinal);
    private readonly Dictionary<Type, string> _features = [];
    private readonly List<(string Module, string What, Func<bool> Owned)> _hooks = [];
    private readonly Dictionary<string, string> _categoryModules = new(StringComparer.Ordinal);

    private ModuleCatalog()
    {
    }

    /// <summary>
    /// The installed modules' names, in registration order. The kernel's built-in commands (periods,
    /// number series), which every catalog contains, are not a module and are not listed.
    /// </summary>
    public IReadOnlyList<string> Modules => _modules;

    /// <summary>
    /// The assemblies of the installed modules, each once, in registration order: where the contract generator finds the
    /// texts of their codes (ADR 0016), also for a module that declares error codes but no command or event (a localization).
    /// </summary>
    public IReadOnlyList<System.Reflection.Assembly> ModuleAssemblies => _moduleAssemblies;

    /// <summary>
    /// What the catalog left out without failing, e.g. a module's extension of a record no installed module registers
    /// (payments extends purchasing's vendor record, and a distribution may ship payments without purchasing). The host
    /// logs them at startup.
    /// </summary>
    public IReadOnlyList<string> Notices => _notices;

    /// <summary>The installed country packs.</summary>
    public IReadOnlyList<CountryPack> CountryPacks => _countryPacks;

    /// <summary>The registered line explainers, in registration order.</summary>
    public IReadOnlyList<ILineExplainer> LineExplainers => _lineExplainers;

    /// <summary>How account numbers get their names, or null when no installed module names accounts (ADR 0013).</summary>
    public AccountNameSource? AccountNames => _accountNames;

    /// <summary>
    /// The contract name of the command that opens the periods a posting date needs, suggested with
    /// <c>period.not-open</c>: the one a module named with <see cref="IModuleBuilder.PeriodOpener{TCommand}"/>, else
    /// the kernel's <c>period.open</c>.
    /// </summary>
    public string PeriodOpenerCommand => _periodOpener?.Command ?? ContractNameAttribute.Of(typeof(OpenPeriod))!;

    /// <summary>
    /// True when a module registered <paramref name="commandType"/> with <see cref="IModuleBuilder.ClosingEntries{TCommand}"/>:
    /// only such a command may post an entry marked <see cref="JournalEntry.Closing"/> (docs/specs/year-end-close.md decision 6).
    /// </summary>
    /// <param name="commandType">A command type.</param>
    public bool IsClosingCommand(Type commandType) => _closingCommands.Contains(commandType);

    /// <summary>
    /// The names of <paramref name="accounts"/> of a company in <paramref name="state"/>, e.g. a plan's overlay after a
    /// posting step; an account without a stream state or a name is left out. Reads through the view without recording
    /// a read: a name is shown, never decided on.
    /// </summary>
    /// <param name="company">The company.</param>
    /// <param name="accounts">The account numbers.</param>
    /// <param name="state">The state to read.</param>
    public IReadOnlyDictionary<string, string> NameAccounts(CompanyId company, IEnumerable<string> accounts, IStateView state)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        ArgumentNullException.ThrowIfNull(state);
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        if (_accountNames is not { } source)
        {
            return names;
        }

        foreach (var account in accounts.Distinct(StringComparer.Ordinal))
        {
            if (source.Stream(company, account) is { } stream && source.Name(state.Load(stream).State) is { } name)
            {
                names[account] = name;
            }
        }

        return names;
    }

    /// <summary>The command types the installed modules registered and their contract names (not the kernel's built-ins; see <see cref="KernelCommands"/>).</summary>
    public IReadOnlyDictionary<Type, string> Commands =>
        _handlers.Where(h => h.Value.Module != KernelModule.ModuleName).ToDictionary(h => h.Key, h => h.Value.ContractName);

    /// <summary>
    /// The module that registered a command (its handler) or an event type: the contract's owner, which need not be
    /// the module its name starts with (e.g. the CRM module owns <c>sales.issue-quote</c>). Null for an unknown type
    /// and for the kernel's built-in commands and events, which no module owns.
    /// </summary>
    /// <param name="contractType">A command or event type.</param>
    public string? ModuleOf(Type contractType)
    {
        var module = contractType is null ? null
            : _handlers.TryGetValue(contractType, out var handler) ? handler.Module
            : _eventModules.GetValueOrDefault(contractType);
        return module == KernelModule.ModuleName ? null : module;
    }

    /// <summary>
    /// The preview feature a command belongs to (spec <c>docs/specs/slice-4/feature-flags.md</c>): the
    /// <see cref="FeatureAttribute"/> on the command record, else the one on the module class that handles it; null when
    /// neither declares one (and for unknown types and the kernel's built-ins).
    /// </summary>
    /// <param name="commandType">A command type.</param>
    public string? FeatureOf(Type commandType) => commandType is not null && _features.TryGetValue(commandType, out var feature) ? feature : null;

    /// <summary>The event types the installed modules registered and their contract names (not the kernel's built-ins; see <see cref="KernelEvents"/>).</summary>
    public IReadOnlyDictionary<Type, string> Events =>
        new ReadOnlyDictionary<Type, string>(_eventNames.Where(e => !_kernelEvents.Contains(e.Key)).ToDictionary(e => e.Key, e => e.Value));

    /// <summary>
    /// The kernel's built-in commands, which every catalog contains (<c>period.*</c>,
    /// <c>number-series.define</c>), and their contract names. They run like any command; listed apart
    /// so a surface chooses whether to expose them.
    /// </summary>
    public IReadOnlyDictionary<Type, string> KernelCommands =>
        _handlers.Where(h => h.Value.Module == KernelModule.ModuleName).ToDictionary(h => h.Key, h => h.Value.ContractName);

    /// <summary>The kernel's built-in commands a module offers on the contract surfaces (<see cref="IModuleBuilder.Surface{TCommand}"/>).</summary>
    public IReadOnlyDictionary<Type, string> SurfacedKernelCommands =>
        _handlers.Where(h => h.Value.Module == KernelModule.ModuleName && _surfaced.Contains(h.Key)).ToDictionary(h => h.Key, h => h.Value.ContractName);

    /// <summary>The kernel's built-in events and their contract names.</summary>
    public IReadOnlyDictionary<Type, string> KernelEvents =>
        _eventNames.Where(e => _kernelEvents.Contains(e.Key)).ToDictionary(e => e.Key, e => e.Value);

    /// <summary>The registered projection categories and their state types.</summary>
    public IReadOnlyDictionary<string, Type> Projections => _projections.ToDictionary(p => p.Key, p => p.Value.StateType, StringComparer.Ordinal);

    /// <summary>The versioned master-data record categories and their state types (<see cref="IModuleBuilder.Record{TState}"/>).</summary>
    public IReadOnlyDictionary<string, Type> Records => new ReadOnlyDictionary<string, Type>(_records);

    /// <summary>The synchronous projection categories keyed by event data and their row types (<c>IModuleBuilder.SyncProjection</c>).</summary>
    public IReadOnlyDictionary<string, Type> SyncProjections => _syncProjections.ToDictionary(p => p.Key, p => p.Value.StateType, StringComparer.Ordinal);

    /// <summary>The list indexes (<c>IModuleBuilder.ListIndex</c>) and the category each one indexes, by name.</summary>
    public IReadOnlyDictionary<string, string> ListIndexes => _listIndexes.ToDictionary(i => i.Key, i => i.Value.Category, StringComparer.Ordinal);

    /// <summary>The definition version of each list index, by name (1 unless the module gave one).</summary>
    public IReadOnlyDictionary<string, int> ListIndexVersions => _listIndexes.ToDictionary(i => i.Key, i => i.Value.Version, StringComparer.Ordinal);

    /// <summary>The list indexes keyed by the company's collation (registered with a collation argument).</summary>
    public IReadOnlySet<string> CollatedListIndexes => _listIndexes.Where(i => i.Value.Collated).Select(i => i.Key).ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// What the collated list indexes' keys depend on besides their definition (docs/specs/list-usability-2.md section 7):
    /// the providers of <see cref="TextCollations.Company"/> in order, each as its module and type and the names and
    /// versions of the collations it declares (<see cref="ITextCollationSource"/>). Empty when no module provides one, as
    /// for an index built before #327. The PostgreSQL kernel records it per collated index and rebuilds the index when it
    /// changes, so written keys always equal a replay's.
    /// </summary>
    public string CollationFingerprint => _collationFingerprint ??= ComputeCollationFingerprint();

    private string? _collationFingerprint;

    private string ComputeCollationFingerprint()
    {
        if (!_slots.TryGetValue(TextCollations.Company.Name, out var slot) || slot.Providers.Count == 0)
        {
            return "";
        }

        return string.Join(';', slot.Providers.Zip(slot.ProviderModules, (provider, module) =>
            module + ":" + provider.GetType().FullName
            + (provider is ITextCollationSource source
                ? "[" + string.Join(',', source.Collations.Select(c => FormattableString.Invariant($"{c.Name}@{c.Version}"))) + "]"
                : "")));
    }

    /// <summary>True when a list index indexes the states of the category.</summary>
    /// <param name="category">The category.</param>
    public bool HasListIndexes(string category) => category is not null && _listIndexesByCategory.ContainsKey(category);

    /// <summary>
    /// Where a state is listed: the entries of every list index over the stream's category, as the indexes' pure
    /// functions give them (none for a null state), the collated indexes in <see cref="TextCollation.Invariant"/> (a company
    /// without a language collation). The kernel stores what
    /// <see cref="ListIndexEntries(StreamId, object?, Func{StreamId, TextCollation})"/> gives with the company's collation.
    /// </summary>
    /// <param name="stream">The stream, record or synchronous projection row.</param>
    /// <param name="state">Its state, or null.</param>
    public IReadOnlyList<ListIndexPlacement> ListIndexEntries(StreamId stream, object? state) => ListIndexEntries(stream, state, null);

    /// <summary>
    /// Where a state is listed: the entries of every list index over the stream's category, as the indexes' pure
    /// functions give them (none for a null state), a collated index's in the collation of the stream's company
    /// (docs/specs/list-usability-2.md section 7). The kernel stores exactly these in the commit of the state.
    /// </summary>
    /// <param name="stream">The stream, record or synchronous projection row.</param>
    /// <param name="state">Its state, or null.</param>
    /// <param name="collations">The collation of a stream's company (<see cref="Collations"/>); null for the invariant one.</param>
    public IReadOnlyList<ListIndexPlacement> ListIndexEntries(StreamId stream, object? state, Func<StreamId, TextCollation>? collations) =>
        Entries(stream, state, collations, null, null, out _);

    /// <summary>
    /// <see cref="ListIndexEntries(StreamId, object?, Func{StreamId, TextCollation})"/>, and the index whose collated key
    /// held a NUL or <see cref="ListKeys.Separator"/> (a broken collation), or null. <paramref name="search"/> is told what the
    /// personal-data check of the search indexes needs (docs/specs/global-search.md decision 3). <paramref name="only"/> names
    /// the indexes to give entries of; null for all.
    /// </summary>
    private List<ListIndexPlacement> Entries(
        StreamId stream, object? state, Func<StreamId, TextCollation>? collations, IReadOnlySet<string>? only, SearchFindings? search, out string? brokenCollation)
    {
        brokenCollation = null;
        if (state is null || !_listIndexesByCategory.TryGetValue(stream.Category, out var indexes))
        {
            return [];
        }

        var placements = new List<ListIndexPlacement>();
        GuardedCollation? collation = null;
        foreach (var index in indexes)
        {
            if (only is not null && !only.Contains(index.Name))
            {
                continue;
            }

            if (index.Search is { } source)
            {
                var card = source.CardOf(stream, state);
                if (!source.PersonalTerms && card?.Terms.Any(t => t.Personal) == true)
                {
                    // A faulty card gives no entry at all: a search would never read the undeclared term's group.
                    search?.Undeclared.Add(index.Name);
                    continue;
                }

                foreach (var placed in SearchIndex.Entries(stream, card))
                {
                    var placement = new ListIndexPlacement(index.Name, placed.Entry.Partition, placed.Entry.SortKey);
                    placements.Add(placement);
                    if (placed.Open)
                    {
                        search?.Open.Add(placement);
                    }
                }

                continue;
            }

            if (index.Collated)
            {
                collation ??= new GuardedCollation(collations?.Invoke(stream) ?? TextCollation.Invariant);
                collation.Broken = false;
            }

            foreach (var entry in index.Entries(stream, state, index.Collated ? collation! : TextCollation.Invariant) ?? [])
            {
                placements.Add(new ListIndexPlacement(index.Name, entry?.Partition ?? "", entry?.SortKey ?? ""));
            }

            if (index.Collated && collation!.Broken)
            {
                brokenCollation ??= index.Name;
            }
        }

        return placements;
    }

    /// <summary>
    /// A company collation that notes a key holding a C0 control character: NUL, <see cref="ListKeys.Separator"/> or
    /// <see cref="ListKeys.FixedMark"/> (personal-data decision 13, review M3), which no collation key may.
    /// </summary>
    private sealed class GuardedCollation(TextCollation inner) : TextCollation(inner.Name, inner.Version)
    {
        public bool Broken { get; set; }

        public override string SortKey(string? text)
        {
            var key = inner.SortKey(text) ?? "";
            if (key.Any(c => c < ' '))
            {
                Broken = true;
            }

            return key;
        }
    }

    /// <summary>
    /// The collation of each stream's company as <paramref name="state"/> answers <see cref="TextCollations.Company"/>
    /// (docs/specs/list-usability-2.md section 7): the company is the stream key's first part (<c>{company}:…</c>); a
    /// stream of no company is invariant. Asked once per company and remembered by the returned function, so use one per
    /// commit or rebuild. The providers read through <paramref name="state"/> (e.g. the company's country); nothing is
    /// recorded: the collation is configuration of the company, and an index whose keys it changes is rebuilt when
    /// <see cref="CollationFingerprint"/> changes.
    /// </summary>
    /// <param name="state">What the providers read: the committed state with the commit's own changes.</param>
    public Func<StreamId, TextCollation> Collations(IStateView state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var known = new Dictionary<Guid, TextCollation>();
        return stream =>
        {
            if (!Guid.TryParse(ListKeys.Company(stream), System.Globalization.CultureInfo.InvariantCulture, out var company))
            {
                return TextCollation.Invariant;
            }

            if (!known.TryGetValue(company, out var collation))
            {
                known[company] = collation = CompanyCollation(new CompanyId(company), state);
            }

            return collation;
        };
    }

    /// <summary>The answer of <see cref="TextCollations.Company"/> for <paramref name="company"/> over <paramref name="state"/>.</summary>
    /// <param name="company">The company.</param>
    /// <param name="state">What the providers read.</param>
    public TextCollation CompanyCollation(CompanyId company, IStateView state) => CompanyCollation(company, state, out _);

    /// <summary>
    /// <see cref="CompanyCollation(CompanyId, IStateView)"/>, and whether the answer may be remembered: every stream the
    /// providers read exists (the company is there), so the answer, read from data that never changes for a company
    /// (<see cref="TextCollations.Company"/>), stays the same.
    /// </summary>
    /// <param name="company">The company.</param>
    /// <param name="state">What the providers read.</param>
    /// <param name="settled">True when the answer may be remembered.</param>
    public TextCollation CompanyCollation(CompanyId company, IStateView state, out bool settled) => CompanyCollation(company, state, state, out settled);

    /// <summary>
    /// <see cref="CompanyCollation(CompanyId, IStateView, out bool)"/>, settled only when every stream the providers read
    /// exists in <paramref name="committed"/>: a commit's own rows (not yet committed, and maybe rolled back) never make
    /// an answer one to remember.
    /// </summary>
    /// <param name="company">The company.</param>
    /// <param name="state">What the providers read.</param>
    /// <param name="committed">The committed state the streams read must exist in.</param>
    /// <param name="settled">True when the answer may be remembered.</param>
    public TextCollation CompanyCollation(CompanyId company, IStateView state, IStateView committed, out bool settled)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(committed);
        if (SlotProviders(TextCollations.Company.Name, SlotMode.Chained).Count == 0)
        {
            settled = true;
            return TextCollation.Invariant;
        }

        var reads = new RecordingReadContext(new CommandContext(new TenantId(Guid.Empty), company, CollationActor), state, this);
        var collation = reads.Provide(TextCollations.Company, new CompanyCollationRequest(company)) ?? TextCollation.Invariant;
        settled = reads.Reads.Select(r => r.Stream).Distinct().All(stream => committed.Load(stream).Version > 0);
        return collation;
    }

    /// <summary>Who asks the collation slot when the kernel writes list index entries.</summary>
    private static readonly Actor CollationActor = new("kernel", ActorKind.System);

    /// <summary>
    /// The refusal of a state whose list index entries cannot be stored (docs/specs/paged-read-models.md L8): an empty
    /// partition or sort key, a NUL character in either, or the same entry twice in one index; null when they are valid.
    /// </summary>
    /// <param name="stream">The stream, record or synchronous projection row.</param>
    /// <param name="state">Its state, or null.</param>
    internal TypedError? CheckListIndexEntries(StreamId stream, object? state) => CheckListIndexEntries(stream, state, null);

    /// <summary>
    /// <see cref="CheckListIndexEntries(StreamId, object?)"/> of the entries the kernel would store, with the collation of
    /// the stream's company (<see cref="ListIndexEntries(StreamId, object?, Func{StreamId, TextCollation})"/>).
    /// </summary>
    /// <param name="stream">The stream, record or synchronous projection row.</param>
    /// <param name="state">Its state, or null.</param>
    /// <param name="collations">The collation of a stream's company; null for the invariant one.</param>
    public TypedError? CheckListIndexEntries(StreamId stream, object? state, Func<StreamId, TextCollation>? collations)
    {
        var seen = new HashSet<ListIndexPlacement>();
        var search = new SearchFindings();
        var placements = Entries(stream, state, collations, null, search, out var brokenCollation);
        if (brokenCollation is not null)
        {
            // A collation key with the separator would merge with the next key part, one with NUL cannot be stored, and one with
            // the fixed mark (U+0003) could write a closed run of a person's digits that the personal-data check masks.
            return new TypedError(
                KernelErrorCodes.InvalidIndexKey,
                $"List index '{brokenCollation}' would list {stream} under a collation key holding a control character (NUL, the key separator U+0001 or the fixed mark U+0003); the company's collation is broken.",
                rule: "index-key-valid");
        }

        foreach (var placement in placements)
        {
            var problem = placement.Partition.Length == 0 ? "an empty partition"
                : placement.SortKey.Length == 0 ? "an empty sort key"
                : placement.Partition.Contains('\0', StringComparison.Ordinal) || placement.SortKey.Contains('\0', StringComparison.Ordinal) ? "a NUL character"
                : ListKeys.HasLoneSurrogate(placement.Partition) || ListKeys.HasLoneSurrogate(placement.SortKey) ? "half a character (a lone surrogate)"
                : !seen.Add(placement) ? "the same entry twice"
                : null;
            if (problem is not null)
            {
                // A lone surrogate has no UTF-8: PostgreSQL could not store the entry, so its commit would fail after a
                // simulation succeeded. Refusing it here keeps simulate and execute (and both kernels) alike.
                return new TypedError(
                    KernelErrorCodes.InvalidIndexKey,
                    $"List index '{placement.Index}' would list {stream} under {problem}; an entry needs a non-empty partition and sort key of whole characters without NUL, once per state.",
                    rule: "index-key-valid");
            }
        }

        // Spec personal-data decision 3: a list index keeps at most a short prefix of a person's data.
        return PersonalDataRules.CheckListIndex(stream, state, [.. seen.Where(p => !IsSearch(p))], _queryLabels, PartitionCodes)
            ?? (search.Undeclared.FirstOrDefault() is { } undeclared ? PersonalDataRules.UndeclaredSearchTerm(stream, undeclared) : null)
            ?? PersonalDataRules.CheckSearchIndex(stream, state, [.. seen.Where(p => IsSearch(p) && !search.Open.Contains(p))]);
    }

    /// <summary>What <see cref="Entries"/> finds out about a state's search indexes besides their entries.</summary>
    private sealed class SearchFindings
    {
        /// <summary>The entries whose key a term declared not personal gives: plaintext in the stored state, so the check skips them.</summary>
        public HashSet<ListIndexPlacement> Open { get; } = [];

        /// <summary>The indexes whose card returned a personal term although its source declares none (<see cref="SearchDefinition.PersonalTerms"/>).</summary>
        public List<string> Undeclared { get; } = [];
    }

    private static bool IsSearch(ListIndexPlacement placement) => placement.Index.StartsWith(SearchIndex.NamePrefix, StringComparison.Ordinal);

    /// <summary>
    /// <see cref="ListIndexEntries(StreamId, object?, Func{StreamId, TextCollation})"/> for a rebuild from stored states, which
    /// has no command to refuse: a state whose search card a commit would refuse is left out of that search index and given to
    /// <paramref name="refused"/>, the other states and indexes are built (docs/specs/global-search.md decision 3). An index
    /// that is not built is neither computed nor checked, so a state is not reported as left out of an index nobody rebuilds.
    /// </summary>
    /// <param name="stream">The stream, record or synchronous projection row.</param>
    /// <param name="state">Its state, or null.</param>
    /// <param name="collations">The collation of a stream's company.</param>
    /// <param name="only">The indexes that are built, or null for all.</param>
    /// <param name="refused">Told the search index and the stream left out of it.</param>
    internal IReadOnlyList<ListIndexPlacement> ListIndexEntriesForRebuild(
        StreamId stream, object? state, Func<StreamId, TextCollation>? collations, IReadOnlySet<string>? only, Action<string, StreamId> refused)
    {
        var search = new SearchFindings();
        var placements = Entries(stream, state, collations, only, search, out _);
        search.Undeclared.ForEach(index => refused(index, stream));
        foreach (var index in placements.Where(IsSearch).GroupBy(p => p.Index, StringComparer.Ordinal).ToArray())
        {
            if (PersonalDataRules.CheckSearchIndex(stream, state, [.. index.Where(p => !search.Open.Contains(p))]) is not null)
            {
                placements.RemoveAll(p => p.Index == index.Key);
                refused(index.Key, stream);
            }
        }

        return placements;
    }

    /// <summary>
    /// The filter names and sort columns the installed queries' rows declare (<see cref="FilterAttribute"/>,
    /// <see cref="RangeFilterAttribute"/>, <see cref="SortableAttribute"/>), as list index partitions spell them: the member's
    /// name (<c>status</c>, <c>partyName</c>), and for an id or number reference its stem in kebab case (<c>partyId</c>:
    /// <c>party</c>, <c>companyContactId</c>: <c>company-contact</c>, <c>invoiceNo</c>: <c>invoice</c>). Only these are
    /// labels to the personal-data check of list index partitions; any other name in a partition is checked as text. With a
    /// search source installed also the partitions of the <c>search.*</c> indexes (<c>codes</c>, <c>starts</c>, <c>words</c>),
    /// which are labels in those indexes only (docs/specs/global-search.md GS45).
    /// </summary>
    public IReadOnlySet<string> PartitionLabels { get; private set; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>The labels of <see cref="PartitionLabels"/> that the installed queries declare: those of the modules' own indexes.</summary>
    private IReadOnlySet<string> _queryLabels = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>
    /// Per declared filter (as <see cref="PartitionLabels"/> spells it) the fixed codes its value may be: the member's
    /// <see cref="OptionAttribute"/> values and <see cref="FixedCodesAttribute"/> codes, ignoring case. Such a value of that
    /// filter is masked by the personal-data check of list index partitions; the same text as another filter's value is not.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlySet<string>> PartitionCodes { get; private set; } = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);

    /// <summary>
    /// A partition of a module's list index with what cannot be personal data masked (the queries' <see cref="PartitionLabels"/>,
    /// <see cref="PartitionCodes"/>, GUIDs, <c>|words</c>): what the personal-data check searches for a person's text.
    /// </summary>
    /// <param name="partition">The partition.</param>
    public string MaskListIndexPartition(string partition)
    {
        ArgumentNullException.ThrowIfNull(partition);
        return PersonalDataRules.MaskPartition(partition, _queryLabels, PartitionCodes);
    }

    /// <summary>Builds <see cref="PartitionLabels"/> and <see cref="PartitionCodes"/> from the installed queries, once.</summary>
    private void BuildPartitionVocabulary()
    {
        var labels = new HashSet<string>(StringComparer.Ordinal);
        var codes = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var member in _queries.SelectMany(q => ReadMembers.Of(q.RowType)))
        {
            if (!member.Has<FilterAttribute>() && !member.Has<RangeFilterAttribute>() && !member.Has<SortableAttribute>())
            {
                continue;
            }

            var values = member.Has<FilterAttribute>()
                ? member.All<OptionAttribute>().Select(o => o.Value).Concat(member.All<FixedCodesAttribute>().SelectMany(f => f.Codes)).ToArray()
                : [];
            foreach (var label in LabelsOf(member.Name))
            {
                labels.Add(label);
                if (values.Length > 0)
                {
                    if (!codes.TryGetValue(label, out var set))
                    {
                        codes[label] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    }

                    set.UnionWith(values);
                }
            }
        }

        _queryLabels = labels;
        PartitionLabels = _searches.Count == 0 ? labels : new HashSet<string>(labels.Concat(SearchIndex.Partitions), StringComparer.Ordinal);
        PartitionCodes = codes.ToDictionary(c => c.Key, c => (IReadOnlySet<string>)c.Value, StringComparer.Ordinal);
    }

    private static IEnumerable<string> LabelsOf(string member)
    {
        yield return member;
        foreach (var suffix in new[] { "Id", "No" })
        {
            if (member.Length > suffix.Length && member.EndsWith(suffix, StringComparison.Ordinal))
            {
                yield return System.Text.Json.JsonNamingPolicy.KebabCaseLower.ConvertName(member[..^suffix.Length]);
            }
        }
    }

    /// <summary>
    /// The subject kinds the installed modules hold personal data about: every kind a <see cref="PersonalDataAttribute"/>
    /// names in a command, event, state or read-model row (spec personal-data decision 5).
    /// </summary>
    public IReadOnlySet<string> PersonalDataKinds =>
        _personalDataKinds ??= PersonalDataInventory.Kinds(
            _handlers.Keys.Concat(_eventNames.Keys).Concat(_projections.Values.Select(p => p.StateType)).Concat(_records.Values)
                .Concat(_syncProjections.Values.Select(p => p.StateType)).Concat(_readModels.Values.Select(r => r.Info.RowType)));

    /// <summary>The asynchronous read models, by name.</summary>
    public IReadOnlyDictionary<string, ReadModelInfo> ReadModels =>
        _readModelInfos ??= _readModels.ToDictionary(r => r.Key, r => r.Value.Info, StringComparer.Ordinal);

    /// <summary>The record types the read surface serves, in registration order.</summary>
    public IReadOnlyList<RecordReadDefinition> RecordReads => _recordReads;

    /// <summary>
    /// True when a record read of an installed module shows attachments on records of <paramref name="category"/>
    /// (<see cref="RecordReadDefinition.Attachments"/>): the categories a file may be attached to (#407), what
    /// <see cref="IReadContext.TakesAttachments"/> answers. Each module sets the flag on its own record reads.
    /// </summary>
    /// <param name="category">The stream category.</param>
    public bool TakesAttachments(string category) =>
        (_attachmentCategories ??= _recordReads.Where(r => r.Attachments).Select(r => r.Category).ToFrozenSet(StringComparer.Ordinal)).Contains(category);

    /// <summary>
    /// The entities a company can add custom fields to: those with a custom field slot on a command of an installed
    /// module (spec <c>docs/specs/slice-4/custom-fields.md</c> decision 2), e.g. <c>customer</c>, <c>vendor</c>, <c>sales-invoice</c>.
    /// </summary>
    public IReadOnlySet<string> CustomFieldEntities =>
        _customFieldEntities ??= _handlers.Keys.Select(CustomFieldSlot.Of).OfType<CustomFieldSlot>().Select(s => s.Entity).ToHashSet(StringComparer.Ordinal);

    /// <summary>The list queries, in registration order.</summary>
    public IReadOnlyList<QueryDefinition> Queries => _queries;

    /// <summary>
    /// The kinds of input a caller may name as a provenance source besides the record entities, in registration order
    /// (spec provenance-and-activity-log section 1).
    /// </summary>
    public IReadOnlyList<SourceKindDefinition> SourceKinds => _sourceKinds;

    /// <summary>
    /// The queries the kernel serves in every catalog besides the modules' (<see cref="Queries"/>): the activity log
    /// <c>activity.list</c> (spec provenance-and-activity-log section 5). Its grid view ships with
    /// <see cref="ActivityLogModule"/>.
    /// </summary>
    public IReadOnlyList<QueryDefinition> KernelQueries { get; } = [ActivityReads.Query()];

    /// <summary>The search sources, in registration order (docs/specs/global-search.md); each has the list index <c>search.{entity}</c>.</summary>
    public IReadOnlyList<SearchDefinition> Searches => _searches;

    /// <summary>The lookups, in registration order.</summary>
    public IReadOnlyList<LookupDefinition> Lookups => _lookups;

    /// <summary>The views (designed layouts and lists as JSON objects), in registration order.</summary>
    public IReadOnlyList<string> Views => _views;

    /// <summary>The declared HTTP endpoint contracts (<see cref="IModuleBuilder.Endpoint"/>), in registration order.</summary>
    public IReadOnlyList<RegisteredEndpoint> Endpoints => _endpoints;

    /// <summary>
    /// Registers every module, in order, and checks the result.
    /// </summary>
    /// <param name="modules">The modules, in the order their hooks should run.</param>
    /// <exception cref="ModuleCatalogException">The registrations are inconsistent; the message lists every problem.</exception>
    public static ModuleCatalog Build(IEnumerable<IModule> modules)
    {
        ArgumentNullException.ThrowIfNull(modules);
        var catalog = new ModuleCatalog();
        new KernelModule(catalog).Register(new Builder(catalog, KernelModule.ModuleName));
        foreach (var module in modules)
        {
            ArgumentNullException.ThrowIfNull(module);
            if (module.Name == KernelModule.ModuleName)
            {
                catalog._problems.Add($"Module name '{module.Name}' is reserved for the kernel's built-in commands.");
                continue;
            }

            if (catalog._modules.Contains(module.Name, StringComparer.Ordinal))
            {
                catalog._problems.Add($"Module '{module.Name}' is installed twice.");
                continue;
            }

            catalog._modules.Add(module.Name);
            catalog._moduleTypes[module.Name] = module.GetType();
            if (module is IPartnerModule)
            {
                catalog._partnerModules.Add(module.Name);
            }

            if (FeatureAttribute.Of(module.GetType()) is { } feature)
            {
                catalog._moduleFeatures[module.Name] = feature;
            }

            if (!catalog._moduleAssemblies.Contains(module.GetType().Assembly))
            {
                catalog._moduleAssemblies.Add(module.GetType().Assembly);
            }

            module.Register(new Builder(catalog, module.Name));
        }

        catalog.ResolveNamedHooks();
        catalog.CheckHostSlots();
        catalog.ApplyRecordExtensions();
        catalog.ApplyRecordUiExtensions();
        catalog.ApplyViewKeywords();
        catalog.ApplyViewExtensions();
        catalog.BuildPartitionVocabulary();
        catalog.CheckRecordProjections();
        catalog.CheckListIndexes();
        catalog.CheckSearches();
        catalog.CheckRecordDirectories();
        catalog.CheckCountryPacks();
        catalog.CheckAccountNames();
        catalog.CheckFeatures();
        catalog.CheckArchiveExemptions();
        catalog.CheckReasonMembers();
        catalog.BuildPersonOnly();
        catalog.CheckEndpointCommands();
        catalog.CheckPolicyFacts();
        catalog.BuildRules();
        catalog.BuildInstalledModules();
        if (catalog._problems.Count > 0)
        {
            throw new ModuleCatalogException(catalog._problems);
        }

        // A pending approval stores its commands as JSON; the inventory reads them as these types (personal-data 12 (v)).
        PersonalDataInventory.RegisterCommands(catalog._handlers.Select(h => KeyValuePair.Create(h.Key, h.Value.ContractName)));
        catalog.NotifyCatalogBuilt();
        return catalog;
    }

    /// <summary>The contract name of a registered command type, or null.</summary>
    /// <param name="commandType">The command type.</param>
    public string? CommandName(Type commandType) => _handlers.TryGetValue(commandType, out var h) ? h.ContractName : null;

    /// <summary>The command type registered under a contract name, or null; used to read stored commands (e.g. audit records).</summary>
    /// <param name="contractName">The contract name.</param>
    public Type? CommandType(string contractName) => _handlers.FirstOrDefault(h => string.Equals(h.Value.ContractName, contractName, StringComparison.Ordinal)).Key;

    /// <summary>The contract name of a registered event type, or null.</summary>
    /// <param name="eventType">The event type.</param>
    public string? EventName(Type eventType) => _eventNames.GetValueOrDefault(eventType);

    /// <summary>The event type registered under a contract name, or null; used to deserialize stored events.</summary>
    /// <param name="contractName">The contract name.</param>
    public Type? EventType(string contractName) => _eventTypes.GetValueOrDefault(contractName);

    /// <summary>The state type of a category (an event-sourced projection, a versioned record or a synchronous projection), or null when none is registered.</summary>
    /// <param name="category">The stream category.</param>
    public Type? StateType(string category) =>
        _projections.TryGetValue(category, out var p) ? p.StateType
        : _records.TryGetValue(category, out var r) ? r
        : _syncProjections.TryGetValue(category, out var d) ? d.StateType
        : null;

    /// <summary>
    /// True when a command type is on the contract surfaces: a module's command, or a kernel built-in a
    /// module offers with <see cref="IModuleBuilder.Surface{TCommand}"/>.
    /// </summary>
    /// <param name="commandType">The command type.</param>
    public bool IsSurfaced(Type commandType) =>
        _handlers.TryGetValue(commandType, out var h) && (h.Module != KernelModule.ModuleName || _surfaced.Contains(commandType));

    /// <summary>
    /// The members of a command that its scheduled input fills (<see cref="IModuleBuilder.ScheduledInput{TCommand}"/>),
    /// compared case-insensitively; empty when it has no scheduled input.
    /// </summary>
    /// <param name="commandType">The command type.</param>
    public IReadOnlySet<string> ScheduledInputMembers(Type commandType) =>
        _scheduledInputMembers.TryGetValue(commandType, out var members) ? members : NoMembers;

    /// <summary>The command types with a declared scheduled input (<see cref="IModuleBuilder.ScheduledInput{TCommand}"/>): the host must register an <see cref="IScheduledInput"/> for each.</summary>
    public IReadOnlyCollection<Type> ScheduledInputCommands => _scheduledInputMembers.Keys;

    private static readonly IReadOnlySet<string> NoMembers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>True when the category holds versioned master-data records.</summary>
    /// <param name="category">The category.</param>
    public bool IsRecord(string category) => _records.ContainsKey(category);

    /// <summary>True when the record category holds internal rows (ADR 0038): stored like records, not master data.</summary>
    /// <param name="category">The category.</param>
    public bool IsInternalRecord(string category) => _internalRecords.Contains(category);

    /// <summary>True when the category holds rows of a synchronous projection keyed by event data.</summary>
    /// <param name="category">The category.</param>
    public bool IsSyncProjection(string category) => _syncProjections.ContainsKey(category);

    /// <summary>True when the category holds rows of a synchronous projection whose every version the kernel keeps (ADR 0036).</summary>
    /// <param name="category">The category.</param>
    public bool KeepsVersions(string category) => _syncProjections.TryGetValue(category, out var registration) && registration.KeepVersions;

    /// <summary>True when events may be appended to the category: it has an event-sourced projection.</summary>
    /// <param name="category">The category.</param>
    public bool IsEventStream(string category) => _projections.ContainsKey(category);

    /// <summary>
    /// The synchronous projection rows an event changes and, for each, the fold from the row's state
    /// before the event to its state after.
    /// </summary>
    /// <param name="stream">The stream the event is appended to.</param>
    /// <param name="event">The event.</param>
    /// <param name="before">The stream's state before the event (null for its first event).</param>
    /// <param name="after">The stream's state after the event, as its projection folds it.</param>
    public IEnumerable<(StreamId Row, Func<object?, object?> Apply)> SyncProjectionsOf(StreamId stream, Event @event, object? before, object? after)
    {
        ArgumentNullException.ThrowIfNull(@event);
        if (!_syncProjectionsByEvent.TryGetValue(@event.GetType(), out var registrations))
        {
            return [];
        }

        var input = new SyncFoldInput(stream, @event, before, after);
        var rows = new List<(StreamId, Func<object?, object?>)>();
        foreach (var registration in registrations)
        {
            foreach (var key in registration.Keys(input).Distinct(StringComparer.Ordinal))
            {
                rows.Add((StreamId.For(registration.Category, key), state => registration.Apply(key, state, input)));
            }
        }

        return rows;
    }

    /// <summary>
    /// Folds one event into a synchronous projection row (one of <see cref="SyncProjectionsOf"/>): the row's next snapshot,
    /// version plus one; or null, "write nothing", when the row does not exist (version 0) and the fold leaves it null
    /// (docs/specs/kernel-ids-audit.md section 3a, #627). A row that exists and folds to null is a version with a null
    /// state. Every path that folds these rows (commits, the plan overlay, rebuilds) goes through this.
    /// </summary>
    /// <param name="before">The row before the event.</param>
    /// <param name="apply">The fold from the row's state before the event to its state after.</param>
    public static StreamSnapshot? FoldRow(StreamSnapshot before, Func<object?, object?> apply)
    {
        ArgumentNullException.ThrowIfNull(apply);
        var state = apply(before.State);
        return before.Version == 0 && state is null ? null : new StreamSnapshot(state, before.Version + 1);
    }

    /// <summary>The record directories (<see cref="IModuleBuilder.RecordDirectory"/>): each directory's category and the record category it lists.</summary>
    public IReadOnlyDictionary<string, string> RecordDirectories =>
        _directoriesByRecord.Values.SelectMany(l => l).ToDictionary(d => d.Category, d => d.RecordCategory, StringComparer.Ordinal);

    /// <summary>The record directory rows that list <paramref name="record"/> (ADR 0022); none when no directory lists its category.</summary>
    /// <param name="record">A record.</param>
    public IEnumerable<StreamId> RecordDirectoryRowsOf(StreamId record) =>
        _directoriesByRecord.TryGetValue(record.Category, out var directories)
            ? directories.Select(d => d.Group(record) is { } group ? StreamId.For(d.Category, group) : (StreamId?)null).OfType<StreamId>().Distinct().ToArray()
            : [];

    /// <summary>
    /// The synchronous projection rows a record save changes (<c>IModuleBuilder.RecordProjection</c>, ADR 0023) and, for
    /// each, the fold from the row's state before the save to its state after.
    /// </summary>
    /// <param name="record">The record saved.</param>
    /// <param name="before">The record's state before the save (null for version 1).</param>
    /// <param name="after">The state saved.</param>
    public IEnumerable<(StreamId Row, Func<object?, object?> Apply)> RecordProjectionsOf(StreamId record, object? before, object after)
    {
        ArgumentNullException.ThrowIfNull(after);
        if (!_recordProjectionsByRecord.TryGetValue(record.Category, out var registrations))
        {
            return [];
        }

        var rows = new List<(StreamId, Func<object?, object?>)>();
        foreach (var registration in registrations)
        {
            foreach (var key in registration.Keys(record, before, after).Distinct(StringComparer.Ordinal))
            {
                rows.Add((StreamId.For(registration.Category, key), state => registration.Apply(key, state, record, before, after)));
            }
        }

        return rows;
    }

    /// <summary>
    /// The synchronous projection rows an event changes. A row of a state-aware keyed projection (the
    /// <see cref="SyncFoldInput"/> overload of <c>IModuleBuilder.SyncProjectionByKeys</c>, docs/specs/slice-4/period-close.md
    /// decision 20, ADR 0045) is keyed by the stream's states before and after the event, so every caller passes them.
    /// </summary>
    /// <param name="stream">The stream the event is appended to.</param>
    /// <param name="event">The event.</param>
    /// <param name="before">The stream's state before the event (null for its first event).</param>
    /// <param name="after">The stream's state after the event, as its projection folds it.</param>
    public IEnumerable<StreamId> SyncProjectionRowsOf(StreamId stream, Event @event, object? before, object? after)
    {
        ArgumentNullException.ThrowIfNull(@event);
        return RowsOf(new SyncFoldInput(stream, @event, before, after), stateAware: true);
    }

    /// <summary>
    /// The synchronous projection rows an event changes, for a caller that does not know the stream's states. Only
    /// projections whose keys are a function of the stream and the event can be routed so: when a state-aware keyed
    /// projection (ADR 0045) folds the event, this throws instead of routing it by null states; use
    /// <see cref="SyncProjectionRowsOf(StreamId, Event, object, object)"/> with the states then.
    /// </summary>
    /// <param name="stream">The stream the event is appended to.</param>
    /// <param name="event">The event.</param>
    /// <exception cref="InvalidOperationException">A state-aware keyed projection folds the event.</exception>
    public IEnumerable<StreamId> SyncProjectionRowsOf(StreamId stream, Event @event)
    {
        ArgumentNullException.ThrowIfNull(@event);
        return RowsOf(new SyncFoldInput(stream, @event, null, null), stateAware: false);
    }

    /// <summary>True when a state-aware keyed projection (ADR 0045) folds <paramref name="event"/>: its rows depend on the stream's states.</summary>
    /// <param name="event">The event.</param>
    internal bool KeysReadStates(Event @event) =>
        _syncProjectionsByEvent.TryGetValue(@event.GetType(), out var registrations) && registrations.Any(r => r.StateAwareKeys);

    private List<StreamId> RowsOf(SyncFoldInput input, bool stateAware)
    {
        var rows = new List<StreamId>();
        if (!_syncProjectionsByEvent.TryGetValue(input.Event.GetType(), out var registrations))
        {
            return rows;
        }

        foreach (var registration in registrations)
        {
            if (registration.StateAwareKeys && !stateAware)
            {
                throw new InvalidOperationException(
                    $"Synchronous projection '{registration.Category}' keys {input.Event.GetType().Name} by the states of {input.Stream}; pass them to route it.");
            }

            foreach (var key in registration.Keys(input).Distinct(StringComparer.Ordinal))
            {
                rows.Add(StreamId.For(registration.Category, key));
            }
        }

        return rows;
    }

    /// <summary>Folds one committed event into a read model's rows (see <see cref="IModuleBuilder.ReadModel{TRow}"/>).</summary>
    /// <param name="name">The read model's name.</param>
    /// <param name="recorded">The committed event.</param>
    /// <param name="rows">The rows, with the changes collected so far.</param>
    /// <exception cref="InvalidOperationException">No read model has this name.</exception>
    public void ApplyReadModel(string name, RecordedEvent recorded, ReadModelBatch rows)
    {
        ArgumentNullException.ThrowIfNull(recorded);
        ArgumentNullException.ThrowIfNull(rows);
        if (!_readModels.TryGetValue(name, out var registration))
        {
            throw new InvalidOperationException($"No read model is named '{name}'.");
        }

        registration.Apply(recorded, rows);
    }

    /// <summary>Folds one event into a stream's state with the category's projection.</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="state">The state before the event (null before the first).</param>
    /// <param name="event">The event.</param>
    /// <exception cref="InvalidOperationException">No projection is registered for the category.</exception>
    public object? Apply(StreamId stream, object? state, Event @event)
    {
        if (!_projections.TryGetValue(stream.Category, out var projection))
        {
            throw new InvalidOperationException($"No projection is registered for stream category '{stream.Category}'.");
        }

        return projection.Apply(state, @event);
    }

    /// <summary>The async reactors registered for an event type, for the subscriber that delivers committed events.</summary>
    /// <param name="eventType">The event type.</param>
    public IReadOnlyList<object> AsyncReactors(Type eventType) => _asyncReactors.TryGetValue(eventType, out var list) ? list : [];

    internal bool TryGetHandler(Type commandType, out HandlerRegistration handler) => _handlers.TryGetValue(commandType, out handler!);

    internal IReadOnlyList<Func<Command, IReadContext, Command>> Defaulters(Type commandType) => _defaulters.TryGetValue(commandType, out var l) ? l : [];

    internal IReadOnlyList<Func<Command, IReadContext, IEnumerable<TypedError>>> Validators(Type commandType) => _validators.TryGetValue(commandType, out var l) ? l : [];

    internal IReadOnlyList<RegisteredContributor> Contributors(Type commandType) => _contributors.TryGetValue(commandType, out var l) ? l : [];

    internal IReadOnlyList<Func<Event, IReadContext, IEnumerable<Command>>> SyncReactors(Type eventType) => _syncReactors.TryGetValue(eventType, out var l) ? l : [];

    internal IReadOnlyList<object> SlotProviders(string slotName, SlotMode mode)
    {
        if (!_slots.TryGetValue(slotName, out var slot))
        {
            return [];
        }

        return slot.Mode == mode ? slot.Providers : throw new InvalidOperationException($"Slot '{slotName}' was registered as {slot.Mode}, used as {mode}.");
    }

    /// <summary>The module of the provider at <paramref name="index"/> of <see cref="SlotProviders"/>.</summary>
    internal string SlotProviderModule(string slotName, int index) => _slots[slotName].ProviderModules[index];

    /// <summary>Appends the related lists and actions modules added to other modules' records (<c>IModuleBuilder.ExtendRecord</c>).</summary>
    /// <summary>Appends the keywords modules added to other modules' views (<see cref="IModuleBuilder.ViewKeywords"/>).</summary>
    private void ApplyViewKeywords()
    {
        foreach (var group in _viewKeywords.GroupBy(k => k.ViewId, StringComparer.Ordinal))
        {
            var index = _views.FindIndex(v => ViewId(v) == group.Key);
            if (index < 0)
            {
                continue;
            }

            if (System.Text.Json.Nodes.JsonNode.Parse(_views[index]) is not System.Text.Json.Nodes.JsonObject view)
            {
                continue;
            }

            if (view["keywords"] is not System.Text.Json.Nodes.JsonObject keywords)
            {
                keywords = [];
                view["keywords"] = keywords;
            }

            foreach (var (language, words) in group.SelectMany(g => g.Keywords))
            {
                if (keywords[language] is not System.Text.Json.Nodes.JsonArray list)
                {
                    list = [];
                    keywords[language] = list;
                }

                foreach (var word in words.Where(w => !string.IsNullOrWhiteSpace(w)))
                {
                    if (!list.Any(n => n?.GetValue<string>() == word))
                    {
                        list.Add(word);
                    }
                }
            }

            _views[index] = view.ToJsonString();
        }
    }

    private static string? ViewId(string viewJson)
    {
        using var document = System.Text.Json.JsonDocument.Parse(viewJson);
        return document.RootElement.TryGetProperty("id", out var id) && id.ValueKind == System.Text.Json.JsonValueKind.String ? id.GetString() : null;
    }

    private void ApplyRecordExtensions()
    {
        foreach (var (module, entity, related, actions) in _recordExtensions)
        {
            var index = _recordReads.FindIndex(r => r.Entity == entity);
            if (index < 0)
            {
                // The record's module may simply not be installed; a misspelt name looks the same, so it is a notice.
                _notices.Add($"Module '{module}' extends record '{entity}', which no installed module registers; the extension is skipped.");
                continue;
            }

            var record = _recordReads[index];
            foreach (var list in related.Where(l => record.Related.Any(r => r.Id == l.Id)))
            {
                _problems.Add($"Module '{module}' adds related list '{list.Id}' to record '{entity}', which already has one with that id.");
            }

            foreach (var action in actions.Where(a => record.Actions.Any(r => r.Command == a.Command)))
            {
                _problems.Add($"Module '{module}' adds action '{action.Command}' to record '{entity}', which already offers it.");
            }

            _recordReads[index] = record with { Related = [.. record.Related, .. related], Actions = [.. record.Actions, .. actions] };
        }
    }

    /// <summary>A record projection folds a registered record category of its record type.</summary>
    private void CheckRecordProjections()
    {
        foreach (var registration in _recordProjectionsByRecord.Values.SelectMany(r => r))
        {
            if (!_records.TryGetValue(registration.RecordCategory, out var type))
            {
                _problems.Add($"Record projection '{registration.Category}' of module '{registration.Module}' folds record category '{registration.RecordCategory}', which no installed module registers.");
            }
            else if (type != registration.RecordType)
            {
                _problems.Add($"Record projection '{registration.Category}' of module '{registration.Module}' reads {registration.RecordType.Name}, but record category '{registration.RecordCategory}' holds {type.Name}.");
            }
        }
    }

    /// <summary>A list index indexes a registered category as its state type; groups the indexes by category.</summary>
    private void CheckListIndexes()
    {
        foreach (var index in _listIndexes.Values)
        {
            var type = StateType(index.Category);
            if (type is null)
            {
                _problems.Add($"List index '{index.Name}' of module '{index.Module}' indexes category '{index.Category}', which no installed module registers.");
            }
            else if (type != index.StateType)
            {
                _problems.Add($"List index '{index.Name}' of module '{index.Module}' reads {index.StateType.Name}, but category '{index.Category}' holds {type.Name}.");
            }
        }

        foreach (var group in _listIndexes.Values.GroupBy(i => i.Category, StringComparer.Ordinal))
        {
            _listIndexesByCategory[group.Key] = [.. group.OrderBy(i => i.Name, StringComparer.Ordinal)];
        }
    }

    /// <summary>A search source's entity is a record type read on the same category, so every hit opens a record (docs/specs/global-search.md GS1).</summary>
    private void CheckSearches()
    {
        foreach (var source in _searches)
        {
            var record = _recordReads.FirstOrDefault(r => r.Entity == source.Entity);
            if (record is null)
            {
                _problems.Add($"Search source '{source.Entity}' has no record read; only a record type can be searched.");
            }
            else if (record.Category != source.Category)
            {
                _problems.Add($"Search source '{source.Entity}' is over category '{source.Category}', but its record read is over '{record.Category}'.");
            }
        }
    }

    /// <summary>
    /// Gives every handled command its feature (spec feature-flags FF23, FF24): the one on the command record, else the
    /// one on its module's class; a command may not declare a feature other than its module's, a kernel command none (FF42),
    /// and a flagged module may hook only the commands it handles, the events it registers and the categories it claims
    /// (FF24, FF24a-h): no providers, read models or account names, so a tenant without the flag never runs its code.
    /// </summary>
    private void CheckFeatures()
    {
        foreach (var (type, handler) in _handlers.Where(h => h.Value.Module == KernelModule.ModuleName && FeatureAttribute.Of(h.Key) is not null))
        {
            // FF42: a kernel command is never switched off (feature.enable least of all).
            _problems.Add($"Kernel command '{handler.ContractName}' declares feature '{FeatureAttribute.Of(type)}'; kernel commands never belong to a feature.");
        }

        foreach (var (type, handler) in _handlers.Where(h => h.Value.Module != KernelModule.ModuleName))
        {
            var own = FeatureAttribute.Of(type);
            var ofModule = _moduleFeatures.GetValueOrDefault(handler.Module);
            if (own is not null && ofModule is not null && own != ofModule)
            {
                _problems.Add($"Command '{handler.ContractName}' declares feature '{own}', but its module '{handler.Module}' is flagged '{ofModule}'; a command belongs to at most one feature.");
            }
            else if ((own ?? ofModule) is { } feature)
            {
                _features[type] = feature;
            }
        }

        foreach (var (module, what, owned) in _hooks)
        {
            if (_moduleFeatures.TryGetValue(module, out var feature) && !owned())
            {
                _problems.Add($"Module '{module}' is flagged '{feature}' and registers {what}; a flagged module may hook only its own commands, events and categories, so a tenant without the feature never runs its code.");
            }
        }
    }

    /// <summary>
    /// Only kernel commands may be accepted in an archived company (spec company-archive CA26, decision 4): a module
    /// command that carries <see cref="AllowedInArchivedCompanyAttribute"/> would let a module open a hole in the gate.
    /// </summary>
    private void CheckArchiveExemptions()
    {
        foreach (var handler in _handlers.Where(h => h.Value.Module != KernelModule.ModuleName && AllowedInArchivedCompanyAttribute.IsOn(h.Key)).Select(h => h.Value))
        {
            _problems.Add($"Command '{handler.ContractName}' of module '{handler.Module}' carries [AllowedInArchivedCompany]; only kernel commands may be accepted in an archived company.");
        }
    }

    /// <summary>
    /// A <see cref="RequiresReasonAttribute.Member"/> names a text member of its command (spec provenance-and-activity-log
    /// PV42): a misspelt member would make the reason impossible to give in the command.
    /// </summary>
    private void CheckReasonMembers()
    {
        foreach (var (type, handler) in _handlers)
        {
            if (ReasonRules.MemberProblem(type, handler.ContractName) is { } problem)
            {
                _problems.Add(problem);
            }
        }
    }

    /// <summary>Account names fold an event-sourced category whose state is the type the module named (ADR 0013).</summary>
    private void CheckAccountNames()
    {
        if (_accountNames is not { } source)
        {
            return;
        }

        if (!_projections.TryGetValue(source.Category, out var projection))
        {
            _problems.Add($"Module '{source.Module}' names accounts from category '{source.Category}', which is not an event-sourced projection.");
        }
        else if (projection.StateType != source.StateType)
        {
            _problems.Add($"Module '{source.Module}' names accounts from category '{source.Category}' as {source.StateType.Name}, but its state is {projection.StateType.Name}.");
        }
    }

    /// <summary>The HTTP methods an endpoint contract may declare (spec <c>docs/specs/platform-hooks-invites.md</c> Q30).</summary>
    private static readonly string[] EndpointMethods = ["GET", "POST", "PUT", "PATCH", "DELETE"];

    /// <summary>
    /// What is wrong with an endpoint contract <paramref name="module"/> declares, against itself and the endpoints
    /// declared before it: its method, its path, its path parameters, a duplicate method and path or operation id (#285).
    /// </summary>
    private List<string> EndpointProblems(string module, EndpointContract endpoint)
    {
        var problems = new List<string>();
        var operation = endpoint.OperationId;
        if (!EndpointMethods.Contains(endpoint.Method, StringComparer.Ordinal))
        {
            problems.Add($"Module '{module}' declares endpoint '{operation}' with method '{endpoint.Method}'; use one of {string.Join(", ", EndpointMethods)}.");
        }

        if (string.IsNullOrEmpty(endpoint.Path) || endpoint.Path[0] != '/')
        {
            problems.Add($"Module '{module}' declares endpoint '{operation}' with path '{endpoint.Path}', which does not start with '/'.");
        }

        if (string.IsNullOrWhiteSpace(operation))
        {
            problems.Add($"Module '{module}' declares endpoint {endpoint.Method} {endpoint.Path} without an operation id.");
        }

        var inPath = System.Text.RegularExpressions.Regex.Matches(endpoint.Path ?? "", @"\{([^{}]*)\}")
            .Select(m => m.Groups[1].Value)
            .ToArray();
        var declared = endpoint.Parameters.Select(p => p.Name).ToArray();
        foreach (var missing in inPath.Where(n => !declared.Contains(n, StringComparer.Ordinal)).Distinct(StringComparer.Ordinal))
        {
            problems.Add($"Module '{module}' declares endpoint '{operation}' with path parameter '{{{missing}}}' in '{endpoint.Path}' but no parameter '{missing}'.");
        }

        foreach (var extra in declared.Where(n => !inPath.Contains(n, StringComparer.Ordinal)).Distinct(StringComparer.Ordinal))
        {
            problems.Add($"Module '{module}' declares endpoint '{operation}' with parameter '{extra}', which is not in its path '{endpoint.Path}'.");
        }

        foreach (var twice in declared.GroupBy(n => n, StringComparer.Ordinal).Where(g => g.Count() > 1))
        {
            problems.Add($"Module '{module}' declares endpoint '{operation}' with parameter '{twice.Key}' twice.");
        }

        var statuses = endpoint.Refusals.Select(r => r.Status).ToArray();
        foreach (var status in statuses.Where(s => s is < 400 or > 599).Distinct())
        {
            problems.Add($"Module '{module}' declares endpoint '{operation}' with refusal status {status}; refusals are 4xx or 5xx.");
        }

        foreach (var twice in statuses.GroupBy(s => s).Where(g => g.Count() > 1))
        {
            problems.Add($"Module '{module}' declares endpoint '{operation}' with refusal status {twice.Key} twice.");
        }

        // Routes match paths case-insensitively and whatever their parameters are called, so /toy/{a} and /TOY/{b} are
        // one route (spec Q37).
        var route = RouteShape(endpoint.Path ?? "");
        if (_endpoints.FirstOrDefault(e => string.Equals(e.Contract.Method, endpoint.Method, StringComparison.Ordinal)
            && string.Equals(RouteShape(e.Contract.Path), route, StringComparison.OrdinalIgnoreCase)) is { } samePath)
        {
            problems.Add(samePath.Contract.Path == endpoint.Path
                ? $"Endpoint {endpoint.Method} {endpoint.Path} is declared twice (modules '{samePath.Module}' and '{module}')."
                : $"Endpoint {endpoint.Method} {endpoint.Path} of module '{module}' is the same route as {samePath.Contract.Method} {samePath.Contract.Path} of module '{samePath.Module}'.");
        }

        if (_endpoints.FirstOrDefault(e => string.Equals(e.Contract.OperationId, operation, StringComparison.Ordinal)) is { } sameOperation)
        {
            problems.Add($"Endpoint operation id '{operation}' is declared twice (modules '{sameOperation.Module}' and '{module}').");
        }

        problems.AddRange(RouteDeclarationProblems(module, endpoint, declared));
        return problems;
    }

    /// <summary>The methods that change state: never an agent's read tool (design rule 1: state changes are commands).</summary>
    private static readonly string[] StateChangingMethods = ["PUT", "PATCH", "DELETE"];

    /// <summary>
    /// What is wrong with an endpoint's query record, route operation and agent readability (spec
    /// <c>docs/specs/generated-module-routes.md</c>, GR5): a query member named like a path parameter; a blank operation;
    /// an agent-readable endpoint that changes state, has no operation, has an operation id that is no tool name, or whose
    /// arguments (path parameters, query members, body members: one flat object) share a name.
    /// </summary>
    private static List<string> RouteDeclarationProblems(string module, EndpointContract endpoint, string[] pathParameters)
    {
        var problems = new List<string>();
        var operation = endpoint.OperationId;
        var query = endpoint.Query is { } queryType ? WireMembers(queryType) : [];
        foreach (var clash in query.Where(m => pathParameters.Contains(m, StringComparer.Ordinal)).Distinct(StringComparer.Ordinal))
        {
            problems.Add($"Module '{module}' declares endpoint '{operation}' with query member '{clash}', which is also a path parameter of '{endpoint.Path}'.");
        }

        if (endpoint.Operation is { } named && string.IsNullOrWhiteSpace(named))
        {
            problems.Add($"Module '{module}' declares endpoint '{operation}' with an empty route operation; name it (e.g. reporting.read) or leave it out.");
        }

        if (endpoint.Command is { } command && string.IsNullOrWhiteSpace(command))
        {
            problems.Add($"Module '{module}' declares endpoint '{operation}' with an empty command; name the command whose permission the route checks or leave it out.");
        }

        if (endpoint.Operation is not null && endpoint.Command is not null)
        {
            // MapContract checks one of them; a declaration naming both would claim a check the route never makes.
            problems.Add($"Module '{module}' declares endpoint '{operation}' with both a route operation and a command; name exactly one of them.");
        }

        problems.AddRange(FileDeclarationProblems(module, endpoint, query));
        if (!endpoint.AgentReadable && !endpoint.AgentWritable)
        {
            return problems;
        }

        var kind = endpoint.AgentWritable ? "agent-writable" : "agent-readable";
        if (endpoint.AgentReadable && endpoint.AgentWritable)
        {
            problems.Add($"Module '{module}' declares endpoint '{operation}' as both agent-readable and agent-writable; a tool either only reads or changes state through commands.");
        }

        if (endpoint.AgentReadable && StateChangingMethods.Contains(endpoint.Method, StringComparer.Ordinal))
        {
            problems.Add($"Module '{module}' declares endpoint '{operation}' as agent-readable with method {endpoint.Method}, which changes state; state changes are commands.");
        }

        if (endpoint.AgentWritable && !string.Equals(endpoint.Method, "POST", StringComparison.Ordinal))
        {
            problems.Add($"Module '{module}' declares endpoint '{operation}' as agent-writable with method {endpoint.Method}; an agent-writable route is a POST.");
        }

        if (endpoint.Operation is null && endpoint.Command is null)
        {
            problems.Add($"Module '{module}' declares endpoint '{operation}' as {kind} without a route operation or a command; an agent tool must be authorized per caller.");
        }

        if (string.IsNullOrEmpty(operation) || !ToolNamePattern().IsMatch(operation))
        {
            problems.Add($"Module '{module}' declares endpoint '{operation}' as {kind}, but its operation id is no tool name (1 to 64 of a-z, 0-9 and '_').");
        }

        var body = endpoint.Request is { } bodyType ? WireMembers(bodyType) : [];
        foreach (var clash in body.Where(m => query.Contains(m, StringComparer.Ordinal)).Distinct(StringComparer.Ordinal))
        {
            problems.Add($"Module '{module}' declares {kind} endpoint '{operation}' whose body and query both have '{clash}'; a tool's arguments are one object.");
        }

        foreach (var clash in body.Where(m => pathParameters.Contains(m, StringComparer.Ordinal)).Distinct(StringComparer.Ordinal))
        {
            problems.Add($"Module '{module}' declares {kind} endpoint '{operation}' whose body member '{clash}' is also a path parameter; a tool's arguments are one object.");
        }

        return problems;
    }

    /// <summary>The arguments an upload tool adds for the file (spec docs/specs/mcp-parity.md decision 5); no form or query member may have these names.</summary>
    private static readonly string[] UploadArguments = ["fileName", "content"];

    /// <summary>
    /// What is wrong with an endpoint's file declarations (spec <c>docs/specs/mcp-parity.md</c> decision 8): an upload on
    /// a method other than POST, without a positive limit or file field, with a JSON body too, or whose form or query has
    /// a member named like the tool's file arguments; a file answer with a response record too or without a media type.
    /// </summary>
    private static List<string> FileDeclarationProblems(string module, EndpointContract endpoint, string[] query)
    {
        var problems = new List<string>();
        var operation = endpoint.OperationId;
        if (endpoint.Upload is { } upload)
        {
            if (!string.Equals(endpoint.Method, "POST", StringComparison.Ordinal))
            {
                problems.Add($"Module '{module}' declares endpoint '{operation}' with an upload and method {endpoint.Method}; an upload is a POST.");
            }

            if (upload.MaxBytes <= 0)
            {
                problems.Add($"Module '{module}' declares endpoint '{operation}' with an upload limit of {upload.MaxBytes} bytes; give the largest file in bytes, above 0.");
            }

            if (string.IsNullOrWhiteSpace(upload.Field))
            {
                problems.Add($"Module '{module}' declares endpoint '{operation}' with an upload without a file field; name the multipart field of the file.");
            }

            if (endpoint.Request is not null)
            {
                problems.Add($"Module '{module}' declares endpoint '{operation}' with an upload and a JSON request body; a multipart route has no JSON body (put the other fields in the upload's form).");
            }

            var form = upload.Form is { } formType ? WireMembers(formType) : [];
            foreach (var clash in form.Concat(query).Where(m => UploadArguments.Contains(m, StringComparer.Ordinal)).Distinct(StringComparer.Ordinal))
            {
                problems.Add($"Module '{module}' declares upload endpoint '{operation}' whose form or query has a member '{clash}', which the upload tool's own file arguments use; rename it.");
            }
        }

        if (endpoint.Binary is { } binary)
        {
            if (endpoint.Response is not null)
            {
                problems.Add($"Module '{module}' declares endpoint '{operation}' with a file answer and a response record; a file answer has no JSON record.");
            }

            if (binary.MediaTypes is not { Count: > 0 } types || types.Any(string.IsNullOrWhiteSpace))
            {
                problems.Add($"Module '{module}' declares endpoint '{operation}' with a file answer without a media type; name the media types it may have.");
            }
        }

        return problems;
    }

    /// <summary>
    /// A declared endpoint's command must be a command on the contract surfaces, since the route checks its permission
    /// (spec <c>docs/specs/mcp-parity.md</c> decision 8); checked once every module has registered its commands.
    /// </summary>
    private void CheckEndpointCommands()
    {
        var commands = Commands.Values.Concat(SurfacedKernelCommands.Values).ToHashSet(StringComparer.Ordinal);
        foreach (var (module, endpoint) in _endpoints)
        {
            if (endpoint.Command is { Length: > 0 } command && !string.IsNullOrWhiteSpace(command) && !commands.Contains(command))
            {
                _problems.Add($"Module '{module}' declares endpoint '{endpoint.OperationId}' authorized by command '{command}', which no installed module registers.");
            }
        }
    }

    /// <summary>A record's wire member names, in declaration order: its public properties, camelCase unless named with <c>[JsonPropertyName]</c>.</summary>
    private static string[] WireMembers(Type record) =>
        [.. record.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Where(p => p.GetIndexParameters().Length == 0)
            .OrderBy(p => p.MetadataToken)
            .Select(p => p.GetCustomAttributes(typeof(System.Text.Json.Serialization.JsonPropertyNameAttribute), inherit: true)
                .OfType<System.Text.Json.Serialization.JsonPropertyNameAttribute>().FirstOrDefault()?.Name
                ?? System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(p.Name))];

    [System.Text.RegularExpressions.GeneratedRegex("^[a-z0-9_]{1,64}\\z", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex ToolNamePattern();

    /// <summary>A route template with every <c>{name}</c> as <c>{}</c>.</summary>
    private static string RouteShape(string path) => System.Text.RegularExpressions.Regex.Replace(path, @"\{[^{}]*\}", "{}");

    private void CheckCountryPacks()
    {
        var codes = _countryPacks.Select(p => p.Code).ToHashSet(StringComparer.Ordinal);
        foreach (var pack in _countryPacks)
        {
            foreach (var missing in pack.DependsOn.Where(d => !codes.Contains(d)))
            {
                _problems.Add($"Country pack '{pack.Code}' depends on pack '{missing}', which is not installed.");
            }
        }
    }

    private string? ContractNameOf(Type type, string kind)
    {
        var name = ContractNameAttribute.Of(type);
        if (name is null)
        {
            _problems.Add($"{kind} {type.FullName} has no [ContractName].");
        }

        if (!type.IsSealed)
        {
            _problems.Add($"{kind} {type.FullName} must be a sealed record.");
        }

        return name;
    }

    internal sealed record HandlerRegistration(string Module, string ContractName, Func<Command, IReadContext, Decision> Handle);

    private sealed record ProjectionRegistration(string Module, Type StateType, Func<object?, Event, object?> Apply);

    /// <summary>
    /// A synchronous projection: the rows (keys) an event changes (ADR 0018) and the fold of one row, given its key and
    /// the event with its stream's states before and after it (ADR 0017).
    /// </summary>
    private sealed record SyncProjectionRegistration(string Module, string Category, Type StateType, Func<SyncFoldInput, IReadOnlyList<string>> Keys, Func<string, object?, SyncFoldInput, object?> Apply)
    {
        /// <summary>True when the kernel keeps every version of every row (ADR 0036).</summary>
        public bool KeepVersions { get; init; }

        /// <summary>True when the row keys read the stream's states before and after the event (ADR 0045).</summary>
        public bool StateAwareKeys { get; init; }
    }

    /// <summary>A record directory: its category, the record category it lists and the group (row key) of a record.</summary>
    private sealed record RecordDirectoryRegistration(string Category, string RecordCategory, Func<StreamId, string?> Group);

    /// <summary>Every record directory lists a record category.</summary>
    private void CheckRecordDirectories()
    {
        foreach (var directory in _directoriesByRecord.Values.SelectMany(l => l).Where(d => !_records.ContainsKey(d.RecordCategory)))
        {
            _problems.Add($"Record directory '{directory.Category}' lists '{directory.RecordCategory}', which is not a record category.");
        }
    }

    private sealed record RecordProjectionRegistration(
        string Module, string Category, string RecordCategory, Type RecordType, Func<StreamId, object?, object, IReadOnlyList<string>> Keys, Func<string, object?, StreamId, object?, object, object?> Apply);

    private sealed record ReadModelRegistration(ReadModelInfo Info, Action<RecordedEvent, ReadModelBatch> Apply);

    private sealed record ListIndexRegistration(string Module, string Name, int Version, string Category, Type StateType, Func<StreamId, object, TextCollation, IReadOnlyList<ListIndexEntry>> Entries, bool Collated)
    {
        /// <summary>The source of a <c>search.{entity}</c> index, whose entries are <see cref="SearchIndex.Entries"/> of its card; null for a module's index.</summary>
        public SearchDefinition? Search { get; init; }
    }

    /// <summary>Claims a category for one registration; false (and a problem) when it is taken or reserved.</summary>
    private bool ClaimCategory(string category, string module)
    {
        _ = StreamId.For(category, "check"); // validates the category
        if (category == NumberRead.Category)
        {
            _problems.Add($"Stream category '{category}' is reserved for the kernel's number series.");
            return false;
        }

        if (_projections.ContainsKey(category) || _records.ContainsKey(category) || _syncProjections.ContainsKey(category))
        {
            _problems.Add($"Stream category '{category}' has two projections.");
            return false;
        }

        _categoryModules[category] = module;
        return true;
    }

    /// <summary>Notes a hook of <paramref name="module"/> on a command, for the feature check (FF24).</summary>
    private void HookCommand(string module, string kind, Type command) =>
        _hooks.Add((module, $"a {kind} for '{ContractNameAttribute.Of(command) ?? command.Name}', a command it does not handle",
            () => _handlers.TryGetValue(command, out var h) && h.Module == module));

    /// <summary>Notes a hook of <paramref name="module"/> on an event, for the feature check (FF24).</summary>
    private void HookEvent(string module, string kind, Type @event) =>
        _hooks.Add((module, $"a {kind} for '{ContractNameAttribute.Of(@event) ?? @event.Name}', an event it does not register",
            () => _eventModules.GetValueOrDefault(@event) == module));

    private sealed record SlotRegistration(SlotMode Mode, Type RequestType, Type ResultType, List<object> Providers)
    {
        /// <summary>The module of each unnamed provider in <see cref="Providers"/>, in the same order.</summary>
        public List<string> ProviderModules { get; } = [];

        /// <summary>Statutory refinements (docs/specs/rule-bindings.md decision 14), in registration order.</summary>
        public List<(string Module, object Provider)> Statutory { get; } = [];

        /// <summary>Named rule providers (decision 2), in registration order.</summary>
        public List<(string Module, RuleProviderDefinition Definition, object Provider)> Named { get; } = [];

        /// <summary>The module that declared the slot a decision rule and its extension point; null when no module did.</summary>
        public (string Module, ExtensionPointDefinition Point)? Rule { get; set; }
    }

    private sealed class Builder(ModuleCatalog catalog, string moduleName) : IModuleBuilder
    {
        public string ModuleName => moduleName;

        // Rule bindings (docs/specs/rule-bindings.md decisions 1, 2, 14 and 17): see ModuleCatalog.Rules.cs.
        public IModuleBuilder Provide<TRequest, TResult>(ProviderSlot<TRequest, TResult> slot, IChainedProvider<TRequest, TResult> provider, Refinement refinement)
        {
            if (refinement == Refinement.Ordinary)
            {
                return Provide(slot, provider);
            }

            ArgumentNullException.ThrowIfNull(slot);
            ArgumentNullException.ThrowIfNull(provider);
            catalog._hooks.Add((moduleName, $"a statutory refinement of slot '{slot.Name}', which other modules' commands call", () => false));
            if (catalog.RuleSlot(moduleName, slot, "registers a statutory refinement on") is { } registration)
            {
                registration.Statutory.Add((moduleName, provider));
            }

            return this;
        }

        public IModuleBuilder DecisionRule<TRequest, TResult>(ProviderSlot<TRequest, TResult> slot, IReadOnlyDictionary<string, string> title, IReadOnlyDictionary<string, string> description)
            where TRequest : IRuleRequest
        {
            ArgumentNullException.ThrowIfNull(slot);
            catalog.DeclareRule(moduleName, slot, title, description);
            return this;
        }

        public IModuleBuilder Rule<TRequest, TResult>(ProviderSlot<TRequest, TResult> slot, RuleProviderDefinition definition, IChainedProvider<TRequest, TResult> provider)
        {
            ArgumentNullException.ThrowIfNull(slot);
            ArgumentNullException.ThrowIfNull(definition);
            ArgumentNullException.ThrowIfNull(provider);
            catalog._hooks.Add((moduleName, $"rule provider '{definition.Name}' of slot '{slot.Name}', which other modules' commands call", () => false));
            catalog.AddRuleProvider(moduleName, slot, definition, provider);
            return this;
        }

        public IModuleBuilder Handle<TCommand>(ICommandHandler<TCommand> handler)
            where TCommand : Command
        {
            ArgumentNullException.ThrowIfNull(handler);
            return Handle<TCommand>(handler.Handle);
        }

        public IModuleBuilder Handle<TCommand>(Func<TCommand, IReadContext, Decision> handler)
            where TCommand : Command
        {
            ArgumentNullException.ThrowIfNull(handler);
            var name = catalog.ContractNameOf(typeof(TCommand), "Command");
            if (catalog._handlers.TryGetValue(typeof(TCommand), out var existing))
            {
                catalog._problems.Add($"Command {typeof(TCommand).Name} has two handlers (modules '{existing.Module}' and '{moduleName}').");
            }
            else if (name is not null && (catalog._handlers.Values.Any(h => h.ContractName == name) || catalog._partnerCommands.ContainsKey(name)))
            {
                catalog._problems.Add($"Contract name '{name}' is used by two commands.");
            }
            else if (name is not null)
            {
                catalog._handlers[typeof(TCommand)] = new(moduleName, name, (c, r) => handler((TCommand)c, r));
            }

            return this;
        }

        public IModuleBuilder Event<TEvent>()
            where TEvent : Event
        {
            var name = catalog.ContractNameOf(typeof(TEvent), "Event");
            if (name is null || catalog._eventNames.ContainsKey(typeof(TEvent)))
            {
                return this;
            }

            if (catalog._partnerEvents.ContainsKey(name) || !catalog._eventTypes.TryAdd(name, typeof(TEvent)))
            {
                catalog._problems.Add($"Contract name '{name}' is used by two events.");
                return this;
            }

            catalog._eventNames[typeof(TEvent)] = name;
            catalog._eventModules[typeof(TEvent)] = moduleName;
            if (moduleName == KernelModule.ModuleName)
            {
                catalog._kernelEvents.Add(typeof(TEvent));
            }

            return this;
        }

        public IModuleBuilder Projection<TState>(string category, Func<TState?, Event, TState?> apply)
            where TState : class
        {
            ArgumentNullException.ThrowIfNull(apply);
            if (catalog.ClaimCategory(category, moduleName))
            {
                catalog._projections[category] = new(moduleName, typeof(TState), (s, e) => apply((TState?)s, e));
            }

            return this;
        }

        public IModuleBuilder Record<TState>(string category)
            where TState : class
        {
            if (catalog.ClaimCategory(category, moduleName))
            {
                catalog._records[category] = typeof(TState);
            }

            return this;
        }

        public IModuleBuilder InternalRecord<TState>(string category)
            where TState : class
        {
            Record<TState>(category);
            if (catalog._records.ContainsKey(category))
            {
                catalog._internalRecords.Add(category);
            }

            return this;
        }

        public IModuleBuilder RecordDirectory(string category, string recordCategory, Func<StreamId, string?> group)
        {
            ArgumentNullException.ThrowIfNull(recordCategory);
            ArgumentNullException.ThrowIfNull(group);
            if (catalog.ClaimCategory(category, moduleName))
            {
                // A synchronous projection category no event folds: its rows are written only by the kernel (when a
                // record's first version commits), protected from handlers, and built for an existing database like one.
                catalog._syncProjections[category] = new SyncProjectionRegistration(moduleName, category, typeof(RecordKeys), _ => [], (_, s, _) => s);
                Add(catalog._directoriesByRecord, recordCategory, new RecordDirectoryRegistration(category, recordCategory, group));
            }

            return this;
        }

        public IModuleBuilder SyncProjection<TEvent, TState>(string category, Func<TEvent, string?> key, Func<TState?, TEvent, TState?> apply)
            where TEvent : Event
            where TState : class
        {
            ArgumentNullException.ThrowIfNull(key);
            return SyncProjection<TEvent, TState>(category, (_, e) => key(e), apply);
        }

        public IModuleBuilder SyncProjection<TEvent, TState>(string category, Func<StreamId, TEvent, string?> key, Func<TState?, TEvent, TState?> apply)
            where TEvent : Event
            where TState : class
        {
            ArgumentNullException.ThrowIfNull(key);
            ArgumentNullException.ThrowIfNull(apply);
            Register<TEvent, TState>(
                category,
                (stream, e) => key(stream, e) is { } one ? [one] : [],
                (_, s, e) => apply(s, e));
            return this;
        }

        public IModuleBuilder SyncProjectionByKeys<TEvent, TState>(string category, Func<StreamId, TEvent, IReadOnlyList<string>> keys, Func<string, TState?, TEvent, TState?> apply)
            where TEvent : Event
            where TState : class
        {
            ArgumentNullException.ThrowIfNull(keys);
            ArgumentNullException.ThrowIfNull(apply);
            Register(category, keys, apply);
            return this;
        }

        private void Register<TEvent, TState>(string category, Func<StreamId, TEvent, IReadOnlyList<string>> keys, Func<string, TState?, TEvent, TState?> apply)
            where TEvent : Event
            where TState : class
        {
            if (!catalog.ClaimCategory(category, moduleName))
            {
                return;
            }

            var registration = new SyncProjectionRegistration(
                moduleName, category, typeof(TState), input => keys(input.Stream, (TEvent)input.Event) ?? [], (k, s, input) => apply(k, (TState?)s, (TEvent)input.Event));
            catalog._syncProjections[category] = registration;
            Add(catalog._syncProjectionsByEvent, typeof(TEvent), registration);
            catalog.HookEvent(moduleName, $"synchronous projection '{category}'", typeof(TEvent));
        }

        public IModuleBuilder RecordProjection<TRecord, TState>(
            string category,
            string recordCategory,
            Func<StreamId, TRecord?, TRecord, IReadOnlyList<string>> keys,
            Func<string, TState?, StreamId, TRecord?, TRecord, TState?> apply)
            where TRecord : class
            where TState : class
        {
            ArgumentNullException.ThrowIfNull(recordCategory);
            ArgumentNullException.ThrowIfNull(keys);
            ArgumentNullException.ThrowIfNull(apply);
            if (!catalog.ClaimCategory(category, moduleName))
            {
                return this;
            }

            catalog._syncProjections[category] = new SyncProjectionRegistration(moduleName, category, typeof(TState), _ => [], (_, s, _) => s);
            Add(
                catalog._recordProjectionsByRecord,
                recordCategory,
                new RecordProjectionRegistration(
                    moduleName,
                    category,
                    recordCategory,
                    typeof(TRecord),
                    (record, before, after) => keys(record, (TRecord?)before, (TRecord)after) ?? [],
                    (key, row, record, before, after) => apply(key, (TState?)row, record, (TRecord?)before, (TRecord)after)));
            return this;
        }

        public IModuleBuilder SyncProjection<TState>(string category, IReadOnlyCollection<Type> eventTypes, Func<StreamId, Event, string?> key, Func<TState?, SyncFoldInput, TState?> apply)
            where TState : class
        {
            ArgumentNullException.ThrowIfNull(eventTypes);
            ArgumentNullException.ThrowIfNull(key);
            ArgumentNullException.ThrowIfNull(apply);
            if (eventTypes.Count == 0 || eventTypes.Any(t => t is null || !typeof(Event).IsAssignableFrom(t) || t.IsAbstract) || eventTypes.Distinct().Count() != eventTypes.Count)
            {
                catalog._problems.Add($"Synchronous projection '{category}' must name at least one concrete event type, each once.");
                return this;
            }

            if (!catalog.ClaimCategory(category, moduleName))
            {
                return this;
            }

            var registration = new SyncProjectionRegistration(
                moduleName, category, typeof(TState), input => key(input.Stream, input.Event) is { } one ? [one] : [], (_, s, input) => apply((TState?)s, input));
            catalog._syncProjections[category] = registration;
            foreach (var type in eventTypes)
            {
                Add(catalog._syncProjectionsByEvent, type, registration);
                catalog.HookEvent(moduleName, $"synchronous projection '{category}'", type);
            }

            return this;
        }

        public IModuleBuilder SyncProjectionByKeys<TState>(string category, IReadOnlyCollection<Type> eventTypes, Func<StreamId, Event, IReadOnlyList<string>> keys, Func<string, TState?, Event, TState?> apply, bool keepVersions = false)
            where TState : class
        {
            ArgumentNullException.ThrowIfNull(eventTypes);
            ArgumentNullException.ThrowIfNull(keys);
            ArgumentNullException.ThrowIfNull(apply);
            if (eventTypes.Count == 0 || eventTypes.Any(t => t is null || !typeof(Event).IsAssignableFrom(t) || t.IsAbstract) || eventTypes.Distinct().Count() != eventTypes.Count)
            {
                catalog._problems.Add($"Synchronous projection '{category}' must name at least one concrete event type, each once.");
                return this;
            }

            if (!catalog.ClaimCategory(category, moduleName))
            {
                return this;
            }

            var registration = new SyncProjectionRegistration(
                moduleName, category, typeof(TState), input => keys(input.Stream, input.Event) ?? [], (k, s, input) => apply(k, (TState?)s, input.Event))
            {
                KeepVersions = keepVersions,
            };
            catalog._syncProjections[category] = registration;
            foreach (var type in eventTypes)
            {
                Add(catalog._syncProjectionsByEvent, type, registration);
                catalog.HookEvent(moduleName, $"synchronous projection '{category}'", type);
            }

            return this;
        }

        public IModuleBuilder SyncProjectionByKeys<TState>(string category, IReadOnlyCollection<Type> eventTypes, Func<SyncFoldInput, IReadOnlyList<string>> keys, Func<string, TState?, SyncFoldInput, TState?> apply)
            where TState : class
        {
            ArgumentNullException.ThrowIfNull(eventTypes);
            ArgumentNullException.ThrowIfNull(keys);
            ArgumentNullException.ThrowIfNull(apply);
            if (eventTypes.Count == 0 || eventTypes.Any(t => t is null || !typeof(Event).IsAssignableFrom(t) || t.IsAbstract) || eventTypes.Distinct().Count() != eventTypes.Count)
            {
                catalog._problems.Add($"Synchronous projection '{category}' must name at least one concrete event type, each once.");
                return this;
            }

            if (!catalog.ClaimCategory(category, moduleName))
            {
                return this;
            }

            // The keys see the appended stream's states before and after the event (period-close decision 20, #318), so
            // one event can take an item out of one row and put it into another although it names neither.
            var registration = new SyncProjectionRegistration(moduleName, category, typeof(TState), input => keys(input) ?? [], (k, s, input) => apply(k, (TState?)s, input))
            {
                StateAwareKeys = true,
            };
            catalog._syncProjections[category] = registration;
            foreach (var type in eventTypes)
            {
                Add(catalog._syncProjectionsByEvent, type, registration);
                catalog.HookEvent(moduleName, $"synchronous projection '{category}'", type);
            }

            return this;
        }

        public IModuleBuilder ReadModel<TRow>(string name, int version, Action<RecordedEvent, IReadModelRows<TRow>> apply)
            where TRow : class
        {
            ArgumentNullException.ThrowIfNull(apply);
            catalog._hooks.Add((moduleName, $"read model '{name}', which folds every event of the tenant", () => false));
            if (!ContractNameAttribute.IsValid(name))
            {
                catalog._problems.Add($"Read model name '{name}' must look like a contract name, e.g. 'sales.open-invoices'.");
            }
            else if (version < 1)
            {
                catalog._problems.Add($"Read model '{name}' needs a version of at least 1.");
            }
            else if (catalog._readModels.ContainsKey(name))
            {
                catalog._problems.Add($"Read model '{name}' is registered twice.");
            }
            else
            {
                catalog._readModels[name] = new(
                    new ReadModelInfo(name, version, typeof(TRow), moduleName),
                    (e, rows) => apply(e, new ReadModelBatch.Typed<TRow>(rows, name)));
            }

            return this;
        }

        public IModuleBuilder Default<TCommand>(ICommandDefaulter<TCommand> defaulter)
            where TCommand : Command => Default(defaulter, []);

        public IModuleBuilder Default<TCommand>(ICommandDefaulter<TCommand> defaulter, IReadOnlyList<string> fields)
            where TCommand : Command
        {
            ArgumentNullException.ThrowIfNull(defaulter);
            ArgumentNullException.ThrowIfNull(fields);
            catalog.ClaimDefaulterFields(moduleName, typeof(TCommand), ContractNameAttribute.Of(typeof(TCommand)) ?? typeof(TCommand).Name, fields);
            Add(catalog._defaulters, typeof(TCommand), (c, r) => defaulter.Default((TCommand)c, r));
            catalog.HookCommand(moduleName, "defaulter", typeof(TCommand));
            return this;
        }

        public IModuleBuilder Validate<TCommand>(ICommandValidator<TCommand> validator)
            where TCommand : Command => Validate(validator, ValidatorMode.Enforcing);

        public IModuleBuilder Validate<TCommand>(ICommandValidator<TCommand> validator, ValidatorMode mode)
            where TCommand : Command
        {
            ArgumentNullException.ThrowIfNull(validator);
            var target = mode == ValidatorMode.Advisory ? catalog._advisoryValidators : catalog._validators;
            Add(target, typeof(TCommand), (c, r) => validator.Validate((TCommand)c, r));
            catalog.HookCommand(moduleName, "validator", typeof(TCommand));
            return this;
        }

        public IModuleBuilder Contribute<TCommand>(IContributor<TCommand> contributor)
            where TCommand : Command
        {
            ArgumentNullException.ThrowIfNull(contributor);
            Add(catalog._contributors, typeof(TCommand), new RegisteredContributor(moduleName, (c, d, r) => contributor.Contribute((TCommand)c, d, r)));
            catalog.HookCommand(moduleName, "contributor", typeof(TCommand));
            return this;
        }

        public IModuleBuilder PolicyFacts<TCommand, TFacts>(IPolicyFacts<TCommand, TFacts> facts)
            where TCommand : Command
            where TFacts : class
        {
            catalog.AddPolicyFacts(moduleName, facts);
            return this;
        }

        public IModuleBuilder Provide<TRequest, TResult>(ProviderSlot<TRequest, TResult> slot, IProvider<TRequest, TResult> provider)
        {
            catalog._hooks.Add((moduleName, $"a provider of slot '{slot?.Name}', which other modules' commands call", () => false));
            return AddProvider(slot!, SlotMode.Exclusive, provider);
        }

        public IModuleBuilder DeclareSlot<TRequest, TResult>(ProviderSlot<TRequest, TResult> slot)
        {
            ArgumentNullException.ThrowIfNull(slot);
            if (!catalog._slots.TryGetValue(slot.Name, out var registration))
            {
                catalog._slots[slot.Name] = new(slot.Mode, typeof(TRequest), typeof(TResult), []);
            }
            else if (registration.Mode != slot.Mode || registration.RequestType != typeof(TRequest) || registration.ResultType != typeof(TResult))
            {
                catalog._problems.Add($"Slot '{slot.Name}' is declared twice with different types or modes (module '{moduleName}').");
            }

            return this;
        }

        public IModuleBuilder Provide<TRequest, TResult>(ProviderSlot<TRequest, TResult> slot, IChainedProvider<TRequest, TResult> provider)
        {
            catalog._hooks.Add((moduleName, $"a provider of slot '{slot?.Name}', which other modules' commands call", () => false));
            return AddProvider(slot!, SlotMode.Chained, provider);
        }

        public IModuleBuilder React<TEvent>(ISyncReactor<TEvent> reactor)
            where TEvent : Event
        {
            ArgumentNullException.ThrowIfNull(reactor);
            Add(catalog._syncReactors, typeof(TEvent), (e, r) => reactor.React((TEvent)e, r));
            catalog.HookEvent(moduleName, "reactor", typeof(TEvent));
            return this;
        }

        public IModuleBuilder React<TEvent>(IAsyncReactor<TEvent> reactor)
            where TEvent : Event
        {
            ArgumentNullException.ThrowIfNull(reactor);
            Add(catalog._asyncReactors, typeof(TEvent), reactor);
            catalog.HookEvent(moduleName, "reactor", typeof(TEvent));
            return this;
        }

        public IModuleBuilder ListIndex<TState>(string name, string category, Func<StreamId, TState, IReadOnlyList<ListIndexEntry>> entries)
            where TState : class => ListIndex(name, 1, category, entries);

        public IModuleBuilder ListIndex<TState>(string name, int version, string category, Func<StreamId, TState, IReadOnlyList<ListIndexEntry>> entries)
            where TState : class
        {
            ArgumentNullException.ThrowIfNull(entries);
            return AddListIndex<TState>(name, version, category, (stream, state, _) => entries(stream, state), collated: false);
        }

        public IModuleBuilder ListIndex<TState>(string name, int version, string category, Func<StreamId, TState, TextCollation, IReadOnlyList<ListIndexEntry>> entries)
            where TState : class
        {
            ArgumentNullException.ThrowIfNull(entries);
            return AddListIndex(name, version, category, entries, collated: true);
        }

        private Builder AddListIndex<TState>(string name, int version, string category, Func<StreamId, TState, TextCollation, IReadOnlyList<ListIndexEntry>> entries, bool collated)
            where TState : class
        {
            if (version < 1)
            {
                catalog._problems.Add($"List index '{name}' of module '{moduleName}' has version {version}; versions start at 1.");
            }
            else if (!ContractNameAttribute.IsValid(name))
            {
                catalog._problems.Add($"List index name '{name}' of module '{moduleName}' must look like a contract name, e.g. 'sales.invoice-list'.");
            }
            else if (name.StartsWith(SearchIndex.NamePrefix, StringComparison.Ordinal))
            {
                catalog._problems.Add($"List index name '{name}' of module '{moduleName}' starts with '{SearchIndex.NamePrefix}', which is reserved for the kernel's search indexes; register a search source instead.");
            }
            else if (catalog._listIndexes.TryGetValue(name, out var existing))
            {
                catalog._problems.Add($"List index '{name}' is registered twice (modules '{existing.Module}' and '{moduleName}').");
            }
            else
            {
                catalog._listIndexes[name] = new(moduleName, name, version, category, typeof(TState), (stream, state, collation) => state is TState typed ? entries(stream, typed, collation) : [], collated);
                catalog._hooks.Add((moduleName, $"list index '{name}' over category '{category}', which it does not register",
                    () => catalog._categoryModules.GetValueOrDefault(category) == moduleName));
            }

            return this;
        }

        public IModuleBuilder Explain(ILineExplainer explainer)
        {
            ArgumentNullException.ThrowIfNull(explainer);
            catalog._lineExplainers.Add(explainer);
            return this;
        }

        public IModuleBuilder AccountNames<TState>(string category, Func<CompanyId, string, string?> key, Func<TState, string?> name)
            where TState : class
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(category);
            ArgumentNullException.ThrowIfNull(key);
            ArgumentNullException.ThrowIfNull(name);
            if (catalog._accountNames is { } existing)
            {
                catalog._problems.Add($"Module '{moduleName}' names accounts, but module '{existing.Module}' already does.");
                return this;
            }

            catalog._accountNames = new AccountNameSource(moduleName, category, typeof(TState), key, state => state is TState typed ? name(typed) : null);
            catalog._hooks.Add((moduleName, "account names, which every posting reads", () => false));
            return this;
        }

        public IModuleBuilder ScheduledInput<TCommand>(params string[] filledMembers)
            where TCommand : Command
        {
            ArgumentNullException.ThrowIfNull(filledMembers);
            if (!catalog._handlers.TryGetValue(typeof(TCommand), out var handler) || handler.Module != moduleName)
            {
                catalog._problems.Add($"Module '{moduleName}' declares a scheduled input of {typeof(TCommand).Name}, which it does not handle.");
                return this;
            }

            var parameters = typeof(TCommand).GetConstructors().SelectMany(c => c.GetParameters()).Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var member in filledMembers)
            {
                if (member is null || !parameters.Contains(member))
                {
                    catalog._problems.Add($"Module '{moduleName}' declares that the scheduled input of {typeof(TCommand).Name} fills '{member}', which the command does not have.");
                }
            }

            catalog._scheduledInputMembers[typeof(TCommand)] = new HashSet<string>(filledMembers.Where(m => m is not null), StringComparer.OrdinalIgnoreCase);
            return this;
        }

        public IModuleBuilder Surface<TCommand>()
            where TCommand : Command
        {
            if (!catalog._handlers.TryGetValue(typeof(TCommand), out var handler) || handler.Module != KernelModule.ModuleName)
            {
                catalog._problems.Add($"Module '{moduleName}' surfaces {typeof(TCommand).Name}, which is not a kernel command.");
            }
            else
            {
                catalog._surfaced.Add(typeof(TCommand));
            }

            return this;
        }

        public IModuleBuilder PeriodOpener<TCommand>()
            where TCommand : Command
        {
            if (!catalog._handlers.TryGetValue(typeof(TCommand), out var handler) || handler.Module != moduleName)
            {
                catalog._problems.Add($"Module '{moduleName}' names {typeof(TCommand).Name} as the period opener, but does not handle it.");
            }
            else if (catalog._periodOpener is { } existing)
            {
                catalog._problems.Add($"Module '{moduleName}' names a period opener, but module '{existing.Module}' already does.");
            }
            else
            {
                catalog._periodOpener = (moduleName, handler.ContractName);
            }

            return this;
        }

        public IModuleBuilder ClosingEntries<TCommand>()
            where TCommand : Command
        {
            if (!catalog._handlers.TryGetValue(typeof(TCommand), out var handler) || handler.Module != moduleName)
            {
                catalog._problems.Add($"Module '{moduleName}' registers {typeof(TCommand).Name} as a closing command, but does not handle it.");
            }
            else
            {
                catalog._closingCommands.Add(typeof(TCommand));
            }

            return this;
        }

        public IModuleBuilder Search(SearchDefinition definition)
        {
            ArgumentNullException.ThrowIfNull(definition);
            if (catalog._searches.Any(s => s.Entity == definition.Entity))
            {
                catalog._problems.Add($"Search source '{definition.Entity}' is registered twice (second from module '{moduleName}').");
                return this;
            }

            catalog._searches.Add(definition);

            // The kernel owns the index: its name is reserved and its layout is SearchIndex's; the module declares the card.
            var name = SearchIndex.Name(definition.Entity);
            catalog._listIndexes[name] = new(moduleName, name, SearchIndex.Version(definition), definition.Category, definition.StateType, (_, _, _) => [], Collated: false) { Search = definition };
            catalog._hooks.Add((moduleName, $"search source '{definition.Entity}' over category '{definition.Category}', which it does not register",
                () => catalog._categoryModules.GetValueOrDefault(definition.Category) == moduleName));
            return this;
        }

        public IModuleBuilder RecordRead(RecordReadDefinition record)
        {
            ArgumentNullException.ThrowIfNull(record);
            if (catalog._recordReads.Any(r => r.Entity == record.Entity))
            {
                catalog._problems.Add($"Record read '{record.Entity}' is registered twice (second from module '{moduleName}').");
            }
            else
            {
                catalog._recordReads.Add(record);
            }

            return this;
        }

        public IModuleBuilder ExtendRecord(string entity, IReadOnlyList<RelatedList>? related = null, IReadOnlyList<RecordAction>? actions = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(entity);
            catalog._recordExtensions.Add((moduleName, entity, related ?? [], actions ?? []));
            return this;
        }

        public IModuleBuilder ExtendRecord(string entity, RecordExtension extension)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(entity);
            ArgumentNullException.ThrowIfNull(extension);
            catalog._recordUiExtensions.Add((moduleName, entity, extension));
            return this;
        }

        public IModuleBuilder ExtendView(ViewExtension extension)
        {
            ArgumentNullException.ThrowIfNull(extension);
            ArgumentException.ThrowIfNullOrWhiteSpace(extension.ViewId);
            catalog._viewUiExtensions.Add((moduleName, extension));
            return this;
        }

        public IModuleBuilder Query(QueryDefinition query)
        {
            ArgumentNullException.ThrowIfNull(query);
            if (catalog._queries.Any(q => q.Name == query.Name))
            {
                catalog._problems.Add($"Query '{query.Name}' is registered twice (second from module '{moduleName}').");
            }
            else
            {
                catalog._queries.Add(query);
            }

            return this;
        }

        public IModuleBuilder SourceKind(SourceKindDefinition kind)
        {
            ArgumentNullException.ThrowIfNull(kind);
            ArgumentNullException.ThrowIfNull(kind.Exists, nameof(kind));
            if (kind.Kind is null || !System.Text.RegularExpressions.Regex.IsMatch(kind.Kind, @"^[a-z][a-z0-9-]*\z",System.Text.RegularExpressions.RegexOptions.CultureInvariant))
            {
                catalog._problems.Add($"Source kind '{kind.Kind}' of module '{moduleName}' must be lowercase letters, digits and '-', starting with a letter.");
            }
            else if (SourceKindDefinition.Vouched.Contains(kind.Kind, StringComparer.Ordinal))
            {
                catalog._problems.Add($"Source kind '{kind.Kind}' of module '{moduleName}' is one the kernel vouches for; a caller can never name it.");
            }
            else if (catalog._sourceKinds.Any(k => k.Kind == kind.Kind))
            {
                catalog._problems.Add($"Source kind '{kind.Kind}' is registered twice (second from module '{moduleName}').");
            }
            else
            {
                catalog._sourceKinds.Add(kind);
            }

            return this;
        }

        public IModuleBuilder Lookup(LookupDefinition lookup)
        {
            ArgumentNullException.ThrowIfNull(lookup);
            if (catalog._lookups.Any(l => l.Entity == lookup.Entity))
            {
                catalog._problems.Add($"Lookup '{lookup.Entity}' is registered twice (second from module '{moduleName}').");
            }
            else
            {
                catalog._lookups.Add(lookup);
            }

            return this;
        }

        public IModuleBuilder View(string viewJson)
        {
            ArgumentNullException.ThrowIfNull(viewJson);
            string? id;
            try
            {
                using var document = System.Text.Json.JsonDocument.Parse(viewJson);
                id = document.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                    && document.RootElement.TryGetProperty("id", out var value)
                    && value.ValueKind == System.Text.Json.JsonValueKind.String
                    ? value.GetString()
                    : null;
            }
            catch (System.Text.Json.JsonException e)
            {
                throw new ArgumentException($"View of module '{moduleName}' is not valid JSON: {e.Message}", nameof(viewJson), e);
            }

            if (string.IsNullOrEmpty(id))
            {
                throw new ArgumentException($"A view of module '{moduleName}' is not a JSON object with a string 'id'.", nameof(viewJson));
            }

            if (!catalog._viewIds.Add(id))
            {
                catalog._problems.Add($"View '{id}' is registered twice (second from module '{moduleName}').");
            }
            else
            {
                catalog._views.Add(viewJson);
            }

            return this;
        }

        public IModuleBuilder ViewKeywords(string viewId, IReadOnlyDictionary<string, IReadOnlyList<string>> keywords)
        {
            ArgumentException.ThrowIfNullOrEmpty(viewId);
            ArgumentNullException.ThrowIfNull(keywords);
            catalog._viewKeywords.Add((viewId, keywords));
            return this;
        }

        public IModuleBuilder Endpoint(EndpointContract endpoint)
        {
            ArgumentNullException.ThrowIfNull(endpoint);
            ArgumentNullException.ThrowIfNull(endpoint.Parameters, nameof(endpoint));
            ArgumentNullException.ThrowIfNull(endpoint.Refusals, nameof(endpoint));
            var problems = catalog.EndpointProblems(moduleName, endpoint);
            catalog._problems.AddRange(problems);
            if (problems.Count == 0)
            {
                catalog._endpoints.Add(new RegisteredEndpoint(moduleName, endpoint));
            }

            return this;
        }

        public IModuleBuilder About(ModuleAbout about)
        {
            catalog.DeclareAbout(moduleName, about);
            return this;
        }

        public IModuleBuilder ExtensionPoint(ExtensionPointDefinition point)
        {
            catalog.DeclareExtensionPoint(moduleName, point);
            return this;
        }

        public IModuleBuilder Provides(ExtensionPointProvision provision)
        {
            catalog.DeclareProvision(moduleName, provision);
            return this;
        }

        public IModuleBuilder CompanyCountryPacks(ICompanyCountryPacks reader)
        {
            catalog.DeclareCompanyCountryPacks(moduleName, reader);
            return this;
        }

        public IModuleBuilder ValidateByName(string commandName, Func<Command, IReadContext, IEnumerable<TypedError>> validator, ValidatorMode mode = ValidatorMode.Enforcing)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(commandName);
            ArgumentNullException.ThrowIfNull(validator);
            catalog._pendingNamedHooks.Add(new PendingValidator(moduleName, commandName, validator, mode));
            return this;
        }

        public IModuleBuilder DefaultByName(string commandName, Func<Command, IReadContext, Command> defaulter, IReadOnlyList<string>? fields = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(commandName);
            ArgumentNullException.ThrowIfNull(defaulter);
            catalog._pendingNamedHooks.Add(new PendingDefaulter(moduleName, commandName, defaulter, fields));
            return this;
        }

        public IModuleBuilder ContributeByName(string commandName, Func<Command, Decision, IReadContext, Contribution> contributor)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(commandName);
            ArgumentNullException.ThrowIfNull(contributor);
            catalog._pendingNamedHooks.Add(new PendingContributor(moduleName, commandName, contributor));
            return this;
        }

        public IModuleBuilder ProvideByName(string slotName, SlotMode mode, Func<object, object?, IReadContext, object> provider)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(slotName);
            ArgumentNullException.ThrowIfNull(provider);
            catalog._pendingNamedHooks.Add(new PendingProvider(moduleName, slotName, mode, provider));
            return this;
        }

        public IModuleBuilder RuleByName(string slotName, RuleProviderDefinition definition, Func<object, object?, IReadContext, object> provider)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(slotName);
            ArgumentNullException.ThrowIfNull(definition);
            ArgumentNullException.ThrowIfNull(provider);
            catalog._pendingNamedHooks.Add(new PendingRuleProvider(moduleName, slotName, definition, provider));
            return this;
        }

        public IModuleBuilder ReactByName(string eventName, Func<Event, IReadContext, IEnumerable<Command>> reactor)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(eventName);
            ArgumentNullException.ThrowIfNull(reactor);
            catalog._pendingNamedHooks.Add(new PendingSyncReactor(moduleName, eventName, reactor));
            return this;
        }

        public IModuleBuilder OnCatalogBuilt(Action<ICatalogTypeLookup> callback)
        {
            ArgumentNullException.ThrowIfNull(callback);
            catalog._onCatalogBuilt.Add(callback);
            return this;
        }

        public IModuleBuilder PartnerCommand(PartnerCommandDefinition definition, Func<PartnerCommand, IReadContext, Decision> handler)
        {
            ArgumentNullException.ThrowIfNull(definition);
            ArgumentNullException.ThrowIfNull(handler);
            catalog.RegisterPartnerCommand(moduleName, definition, handler);
            return this;
        }

        public IModuleBuilder PartnerEvent(PartnerEventDefinition definition)
        {
            ArgumentNullException.ThrowIfNull(definition);
            catalog.RegisterPartnerEvent(moduleName, definition);
            return this;
        }

        public IModuleBuilder PartnerRecord(PartnerRecordDefinition definition)
        {
            ArgumentNullException.ThrowIfNull(definition);
            catalog.RegisterPartnerRecord(moduleName, definition);
            return this;
        }

        public IModuleBuilder CountryPack(CountryPack pack)
        {
            ArgumentNullException.ThrowIfNull(pack);
            if (catalog._countryPacks.Any(p => p.Code == pack.Code))
            {
                catalog._problems.Add($"Country pack '{pack.Code}' is installed twice.");
            }
            else
            {
                if (pack.Version is < 1)
                {
                    catalog._problems.Add($"Module '{moduleName}' declares country pack '{pack.Code}' with version {pack.Version}; pack versions start at 1.");
                }

                catalog._countryPacks.Add(pack);
                catalog._packModules[pack.Code] = moduleName;
            }

            return this;
        }

        private static void Add<TKey, T>(Dictionary<TKey, List<T>> map, TKey key, T value)
            where TKey : notnull
        {
            if (!map.TryGetValue(key, out var list))
            {
                map[key] = list = [];
            }

            list.Add(value);
        }

        private Builder AddProvider<TRequest, TResult>(ProviderSlot<TRequest, TResult> slot, SlotMode mode, object provider)
        {
            ArgumentNullException.ThrowIfNull(slot);
            ArgumentNullException.ThrowIfNull(provider);
            if (slot.Mode != mode)
            {
                catalog._problems.Add($"Module '{moduleName}' registered a {mode} provider for {slot.Mode} slot '{slot.Name}'.");
                return this;
            }

            if (!catalog._slots.TryGetValue(slot.Name, out var registration))
            {
                catalog._slots[slot.Name] = registration = new(mode, typeof(TRequest), typeof(TResult), []);
            }
            else if (registration.Mode != mode || registration.RequestType != typeof(TRequest) || registration.ResultType != typeof(TResult))
            {
                catalog._problems.Add($"Slot '{slot.Name}' is declared twice with different types or modes (module '{moduleName}').");
                return this;
            }

            if (mode == SlotMode.Exclusive && registration.Providers.Count > 0)
            {
                catalog._problems.Add($"Exclusive slot '{slot.Name}' has more than one provider (second from module '{moduleName}').");
                return this;
            }

            registration.Providers.Add(provider);
            registration.ProviderModules.Add(moduleName);
            return this;
        }
    }
}

/// <summary>One entry of a state in a list index: the index, the partition and the sort key (docs/specs/paged-read-models.md).</summary>
/// <param name="Index">The list index's name.</param>
/// <param name="Partition">The partition.</param>
/// <param name="SortKey">The sort key.</param>
public sealed record ListIndexPlacement(string Index, string Partition, string SortKey);

/// <summary>An asynchronous read model as registered.</summary>
/// <param name="Name">The read model's name.</param>
/// <param name="Version">The definition's version.</param>
/// <param name="RowType">The row type.</param>
/// <param name="Module">The module that registered it.</param>
public sealed record ReadModelInfo(string Name, int Version, Type RowType, string Module);

/// <summary>
/// The rows of one read model while a kernel store folds events into them: a read goes to the store
/// (through the load function) unless the batch already changed the row, and changes collect until
/// the store writes them.
/// </summary>
public sealed class ReadModelBatch
{
    private readonly Func<string, object?> _load;
    private readonly Dictionary<string, object?> _changes = new(StringComparer.Ordinal);
    private readonly List<string> _order = [];

    /// <summary>Creates a batch.</summary>
    /// <param name="load">Loads a stored row by key; null when there is none.</param>
    public ReadModelBatch(Func<string, object?> load) => _load = load ?? throw new ArgumentNullException(nameof(load));

    /// <summary>Every changed row in order of first change: the row, or null when it was deleted.</summary>
    public IReadOnlyList<KeyValuePair<string, object?>> Changes => _order.Select(k => new KeyValuePair<string, object?>(k, _changes[k])).ToArray();

    /// <summary>The row with this key as the batch sees it.</summary>
    /// <param name="key">The key.</param>
    public object? Get(string key) => _changes.TryGetValue(key, out var row) ? row : _load(key);

    /// <summary>Records a new row, or a deletion when <paramref name="row"/> is null.</summary>
    /// <param name="key">The key; non-empty.</param>
    /// <param name="row">The row, or null.</param>
    public void Set(string key, object? row)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        if (!_changes.ContainsKey(key))
        {
            _order.Add(key);
        }

        _changes[key] = row;
    }

    /// <summary>Forgets the changes, e.g. after the store wrote them.</summary>
    public void Clear()
    {
        _changes.Clear();
        _order.Clear();
    }

    internal sealed class Typed<TRow>(ReadModelBatch batch, string model) : IReadModelRows<TRow>
        where TRow : class
    {
        public TRow? Get(string key) => batch.Get(key) switch
        {
            null => null,
            TRow row => row,
            var other => throw new InvalidOperationException($"Read model '{model}' holds {other.GetType().Name}, not {typeof(TRow).Name}."),
        };

        public void Put(string key, TRow row)
        {
            ArgumentNullException.ThrowIfNull(row);
            batch.Set(key, row);
        }

        public void Delete(string key) => batch.Set(key, null);
    }
}

/// <summary>Thrown at startup when module registrations are inconsistent.</summary>
public sealed class ModuleCatalogException : Exception
{
    /// <summary>Creates the exception.</summary>
    public ModuleCatalogException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">The message.</param>
    public ModuleCatalogException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and an inner exception.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause.</param>
    public ModuleCatalogException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Creates the exception listing every problem.</summary>
    /// <param name="problems">The problems found.</param>
    public ModuleCatalogException(IReadOnlyList<string> problems)
        : base("Module registration is inconsistent:" + Environment.NewLine + string.Join(Environment.NewLine, (problems ?? []).Select(p => " - " + p))) =>
        Problems = problems ?? [];

    /// <summary>Every problem found.</summary>
    public IReadOnlyList<string> Problems { get; } = [];
}
