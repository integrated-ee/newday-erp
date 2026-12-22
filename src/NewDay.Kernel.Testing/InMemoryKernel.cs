using System.Text.Json;

namespace NewDay.Kernel.Testing;

/// <summary>
/// A complete kernel in memory, for module tests. It runs the same <see cref="PlanRunner"/> as the
/// PostgreSQL kernel, so a module that passes here differs from production only in storage and
/// concurrency. Commands run one at a time under a lock, so phase-2 read-set conflicts cannot occur.
/// Async reactors are not run; test them directly. It keeps an audit record per committed command
/// (<see cref="Audit"/>) and implements <see cref="IKernelHistory"/>, so <see cref="Explainer"/> explains
/// its numbers and record histories the way production does. Versioned master-data records keep every
/// version (<see cref="RecordVersions"/>). Asynchronous read models are folded right after each commit,
/// so a test reads them at once; <see cref="RebuildReadModel"/> folds one again from the log.
/// </summary>
public sealed class InMemoryKernel : IKernel, IPlanLimits, IStateView, INumberSeriesView, IKernelHistory, IReadModelStore, IStateStore, ICommittedReads, IPersonalDataExport, IPersonalDataMaintenance
{
    private readonly Lock _gate = new();
    private readonly PlanRunner _runner;
    private readonly TimeProvider _time;
    private readonly Dictionary<StreamId, StreamSnapshot> _streams = [];

    // The tenant whose command first wrote each stream, so a list read answers only that tenant's streams, as the
    // PostgreSQL kernel's tenant-scoped read does. A seed has no tenant: its streams are every tenant's, as test setup
    // expects. The tenant of the write in progress is _writingTenant (null for a seed); the lock is held while it is set.
    private readonly Dictionary<StreamId, TenantId> _streamTenants = [];
    private TenantId? _writingTenant;
    private readonly List<RecordedEvent> _log = [];
    private readonly List<PostedEntry> _journal = [];
    // Series per company; a null company is a test-setup series shared by every company without its own.
    private readonly Dictionary<(CompanyId? Company, string Code), NumberSeriesDefinition> _series = [];
    private readonly Dictionary<(CompanyId? Company, string Code), long> _lastNumber = [];
    private readonly List<(TenantId Tenant, CompanyId Company)> _journalScope = [];
    private readonly List<AuditRecord> _audit = [];
    private readonly Dictionary<Guid, IReadOnlyList<ProvenanceSeal>> _auditSeals = [];
    private readonly Dictionary<(TenantId Tenant, CompanyId Company), Dictionary<BalanceKey, (decimal Debit, decimal Credit)>> _balances = [];
    private readonly Dictionary<(TenantId Tenant, CompanyId Company), Dictionary<string, (decimal Referenced, decimal Unreferenced)>> _costObjectBalances = [];
    private readonly Dictionary<Guid, (string Fingerprint, string Masked, ExecutionResult Result, TenantId Tenant, CompanyId Company)> _committedPlans = [];
    private readonly Dictionary<Guid, (string Fingerprint, string Masked, IReadOnlyList<StepResult> Steps)> _committedCommands = [];
    // Where each committed plan sits in the log (spec kernel-ids-audit §3, #270), recorded as it commits.
    private readonly Dictionary<Guid, (TenantId Tenant, PlanLogPositions Positions)> _planPositions = [];
    // Spec personal-data: the commands of the steps that named each subject (their journal entries are its books), the
    // tenant whose keys seal each subject, and the tenants whose erasure log has its header.
    private readonly Dictionary<PersonalDataSubject, HashSet<Guid>> _namedBy = [];
    private readonly Dictionary<PersonalDataSubject, TenantId> _subjectTenants = [];
    private readonly HashSet<TenantId> _logHeaders = [];
    private bool _erasures;
    private readonly List<StoredRecordVersion> _recordVersions = [];
    private readonly Dictionary<(StreamId Record, long Version), object?> _versionIndex = [];
    private readonly Dictionary<string, SortedDictionary<string, object>> _readModels = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _readModelPositions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _readModelApplied = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _readModelErrors = new(StringComparer.Ordinal);
    private readonly Dictionary<StreamId, IReadOnlyList<ListIndexPlacement>> _indexed = [];
    private readonly Dictionary<(string Index, string Partition), SortedSet<(string SortKey, string Key)>> _partitions = [];

    /// <summary>Creates a kernel with the given modules installed.</summary>
    /// <param name="modules">The modules, in hook order.</param>
    public InMemoryKernel(params IModule[] modules)
        : this(ModuleCatalog.Build(modules))
    {
    }

    /// <summary>Creates a kernel over a built catalog.</summary>
    /// <param name="catalog">The catalog.</param>
    /// <param name="time">Clock for <see cref="RecordedEvent.CommittedAt"/> and the step-up check (<see cref="RequiresRecentSignInAttribute"/>); handlers never see it. Defaults to the system clock.</param>
    public InMemoryKernel(ModuleCatalog catalog, TimeProvider? time = null)
        : this(catalog, time, new InMemoryPersonalDataKeyStore(), new InMemoryPersonalDataErasureLog())
    {
    }

    /// <summary>
    /// Creates a kernel over a built catalog with the given personal-data stores (spec personal-data decisions 4 and 7).
    /// The other constructors use a fresh <see cref="InMemoryPersonalDataKeyStore"/> and <see cref="InMemoryPersonalDataErasureLog"/>.
    /// </summary>
    /// <param name="catalog">The catalog.</param>
    /// <param name="time">The kernel's clock; the system clock when null.</param>
    /// <param name="personalDataKeys">The subjects' key store.</param>
    /// <param name="erasureLog">The erasure log; null to refuse erasure (<see cref="PersonalDataErrorCodes.ErasureLogMissing"/>).</param>
    public InMemoryKernel(ModuleCatalog catalog, TimeProvider? time, IPersonalDataKeyStore personalDataKeys, IPersonalDataErasureLog? erasureLog)
    {
        Catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _time = time ?? TimeProvider.System;
        PersonalDataKeys = personalDataKeys ?? throw new ArgumentNullException(nameof(personalDataKeys));
        ErasureLog = erasureLog;
        _runner = new PlanRunner(catalog, time: _time, hasErasureLog: erasureLog is not null);
    }

    /// <summary>The installed modules.</summary>
    public ModuleCatalog Catalog { get; }

    /// <summary>This kernel's memory of each company's collation (docs/specs/list-usability-2.md section 7).</summary>
    private CompanyCollationCache CollationCache => _collationCache ??= new CompanyCollationCache(Catalog);

    private CompanyCollationCache? _collationCache;

    /// <summary>The most steps one plan may take: <see cref="CommandPlan.DefaultMaxSteps"/>.</summary>
    public int MaxSteps => CommandPlan.DefaultMaxSteps;

    /// <summary>
    /// The most distinct names one plan may touch (docs/specs/slice-4/period-close.md decision 17, #318), as
    /// <c>PostgresKernelOptions.MaxPlanFootprint</c>; <see cref="CommandPlan.DefaultMaxPlanFootprint"/> unless set.
    /// </summary>
    public int MaxPlanFootprint
    {
        get => _maxPlanFootprint;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            _maxPlanFootprint = value;
            _runner = new PlanRunner(Catalog, time: _time, hasErasureLog: ErasureLog is not null, maxPlanFootprint: value);
        }
    }

    private readonly int _maxPlanFootprint = CommandPlan.DefaultMaxPlanFootprint;

    /// <summary>The kernel's clock now (the system clock unless one was given), e.g. for a recent sign-in.</summary>
    public DateTimeOffset UtcNow => _time.GetUtcNow();

    /// <summary>The subjects' key store (spec personal-data decision 4).</summary>
    public IPersonalDataKeyStore? PersonalDataKeys { get; }

    /// <summary>The erasure log (spec personal-data decision 7); null when erasure is refused.</summary>
    public IPersonalDataErasureLog? ErasureLog { get; }

    /// <inheritdoc />
    public Task<PersonalDataExportDocument> ExportPersonalDataAsync(TenantId tenant, IReadOnlyList<PersonalDataSubject> subjects, bool includeRestricted = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(subjects);
        var wanted = subjects.ToHashSet();
        lock (_gate)
        {
            var items = new List<PersonalDataItem>();
            void Add(object value, string source, string location, long? version, string contract, DateTimeOffset? at = null)
            {
                if (!PersonalDataInventory.Holds(value.GetType()))
                {
                    return;
                }

                var texts = new List<PersonalText>();
                var shared = new List<SharedPersonalText>();
                PersonalDataInventory.Transform(
                    value,
                    text =>
                    {
                        texts.Add(text);
                        return null;
                    },
                    text =>
                    {
                        shared.Add(text);
                        return null;
                    });
                foreach (var text in texts)
                {
                    if (!wanted.Contains(text.Subject) || text.Value == ErasedPersonalData.Placeholder)
                    {
                        continue;
                    }

                    var restricted = Status(text.Subject, PersonalDataKeyKind.Master) == PersonalDataKeyStatus.Erased;
                    var hidden = text.Key == PersonalDataKeyKind.Master
                        ? restricted
                        : Status(text.Subject, PersonalDataKeyKind.Document) == PersonalDataKeyStatus.Erased || (restricted && !includeRestricted);
                    if (!hidden)
                    {
                        items.Add(new PersonalDataItem(text.Subject, source, location, version, contract, text.Path, text.Value, restricted));
                    }
                }

                foreach (var text in shared)
                {
                    AddShared(text, source, location, version, contract, at);
                }
            }

            // A provenance text of several people, as the PostgreSQL kernel (spec provenance-shared-key decisions 10 and 11):
            // listed for each exported person of its list when nobody is erased; a restricted person's only with restricted
            // data and when that person is exported too; marked restricted when any of its people is.
            void AddShared(SharedPersonalText text, string source, string location, long? version, string contract, DateTimeOffset? at)
            {
                var exported = text.People.Where(p => wanted.Contains(p.Subject)).Select(p => p.Subject).Distinct().ToArray();
                if (exported.Length == 0 || SharedHidden(text, includeRestricted ? wanted : null, out var restricted))
                {
                    return;
                }

                foreach (var subject in exported)
                {
                    items.Add(new PersonalDataItem(subject, source, location, version, contract, text.Path, text.Value, restricted, at));
                }
            }

            foreach (var version in _recordVersions)
            {
                Add(version.State, PersonalDataSources.Record, version.Record.ToString(), version.Version, version.Record.Category);
            }

            foreach (var recorded in _log)
            {
                Add(recorded.Event, PersonalDataSources.Event, recorded.Stream.ToString(), recorded.Version, recorded.ContractName);
            }

            foreach (var audit in _audit.Where(a => a.Tenant == tenant))
            {
                Add(audit.Command, PersonalDataSources.Command, audit.CommandId.ToString("D"), null, audit.CommandName, audit.CommittedAt);
                if (audit.CommandName == ProvenanceSealing.CarrierCommand)
                {
                    continue;
                }

                // The reason and labels, for the people the PostgreSQL kernel seals them for (PD101).
                PersonalTextHolder[] people =
                [
                    .. (_auditSeals.GetValueOrDefault(audit.CommandId) ?? [])
                        .Select(s => (Subject: PersonalDataLedgers.Parse(s.Subject), s.Key))
                        .Where(s => s.Subject is not null)
                        .Select(s => new PersonalTextHolder(s.Subject!.Value, s.Key)),
                ];
                foreach (var (path, text) in ProvenanceSealing.Texts(audit.Provenance))
                {
                    AddShared(new SharedPersonalText(path, text, people), PersonalDataSources.Command, audit.CommandId.ToString("D"), null, audit.CommandName, audit.CommittedAt);
                }
            }

            return Task.FromResult(new PersonalDataExportDocument(
                subjects,
                [.. items
                    .OrderBy(i => i.Subject.ToString(), StringComparer.Ordinal)
                    .ThenBy(i => i.Source, StringComparer.Ordinal)
                    .ThenBy(i => i.Location, StringComparer.Ordinal)
                    .ThenBy(i => i.Version)
                    .ThenBy(i => i.Member, StringComparer.Ordinal)]));
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<PersonalDataSubject>> FindSubjectsAsync(TenantId tenant, CompanyId company, string text, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        var wanted = text.Trim();
        lock (_gate)
        {
            var matches = _streams
                .SelectMany(s => PersonalDataInventory.Texts(Hidden(s.Value.State)))
                .Where(t => t.Value != ErasedPersonalData.Placeholder && string.Equals(t.Value.Trim(), wanted, StringComparison.OrdinalIgnoreCase))
                .Select(t => t.Subject)
                .Distinct()
                .ToList();

            // Decisions 12 (x) and 12 (aa), PD78, PD81, PD82: only subjects the subjects providers know in the company the
            // export or erasure will run in, and the subjects their facts link by the same rule (as the PostgreSQL kernel).
            var reads = new RecordingReadContext(TestContexts.Default with { Tenant = tenant, Company = company }, new Unlocked(this, company, tenant), Catalog);
            var found = new HashSet<PersonalDataSubject>();
            foreach (var subject in matches)
            {
                if (reads.Provide(PersonalDataSlots.Subjects, subject) is not { } facts)
                {
                    continue;
                }

                found.Add(subject);
                foreach (var linked in facts.Linked.Where(l => reads.Provide(PersonalDataSlots.Subjects, l) is not null))
                {
                    found.Add(linked);
                }
            }

            IReadOnlyList<PersonalDataSubject> ordered = [.. found.OrderBy(s => s.ToString(), StringComparer.Ordinal)];
            return Task.FromResult(ordered);
        }
    }

    /// <inheritdoc />
    /// <remarks>Runs <c>person-data.shred-document-key</c> as the system for each restricted subject whose retention ended before today.</remarks>
    public Task<int> RunPersonalDataMaintenanceAsync(CancellationToken cancellationToken = default)
    {
        List<(PersonalDataSubject Subject, TenantId Tenant)> due;
        var today = DateOnly.FromDateTime(_time.GetUtcNow().UtcDateTime);
        lock (_gate)
        {
            due = [.. _streams
                .Where(s => s.Key.Category == PersonalDataStreams.SubjectCategory)
                .Select(s => s.Value.State)
                .OfType<PersonalDataSubjectState>()
                .Where(s => s.DocumentKeyDue(today))
                .Select(s => (s.Subject, _subjectTenants.GetValueOrDefault(s.Subject, TestContexts.Default.Tenant)))];
        }

        var shredded = 0;
        foreach (var (subject, tenant) in due)
        {
            var context = TestContexts.Default with { Tenant = tenant, Actor = new Actor("kernel", ActorKind.System), SignedInAt = null };
            var id = PersonalDataCommandIds.ShredDocumentKey(tenant, subject);
            if (Execute(context, CommandPlan.Of(new ShredPersonalDataDocumentKey(id, subject.Kind, subject.Id))) is { Committed: true, Duplicate: false })
            {
                shredded++;
            }
        }

        return Task.FromResult(shredded);
    }

    /// <summary>
    /// True when a provenance text of several people reads as erased in an export: one of them erased, or restricted and
    /// not allowed to open (<paramref name="restrictedMayOpen"/>); <paramref name="restricted"/> when one of them is
    /// restricted. The lock is held.
    /// </summary>
    private bool SharedHidden(SharedPersonalText text, HashSet<PersonalDataSubject>? restrictedMayOpen, out bool restricted)
    {
        restricted = false;
        foreach (var person in text.People)
        {
            var kind = person.Key ?? PersonalDataKeyKind.Master;
            var masterErased = Status(person.Subject, PersonalDataKeyKind.Master) == PersonalDataKeyStatus.Erased;
            if (kind == PersonalDataKeyKind.Master ? masterErased : Status(person.Subject, PersonalDataKeyKind.Document) == PersonalDataKeyStatus.Erased)
            {
                return true;
            }

            if (kind == PersonalDataKeyKind.Document && masterErased)
            {
                restricted = true;
                if (restrictedMayOpen is null || !restrictedMayOpen.Contains(person.Subject))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>Where one of a subject's keys stands, in the key store of the tenant that sealed for it; the lock is held.</summary>
    private PersonalDataKeyStatus Status(PersonalDataSubject subject, PersonalDataKeyKind kind) =>
        PersonalDataKeys!.StatusAsync(_subjectTenants.GetValueOrDefault(subject, TestContexts.Default.Tenant), subject, kind).GetAwaiter().GetResult();

    /// <summary>
    /// The placeholder for a text of an erased subject (master key shredded: everything; document key shredded: document
    /// data), else null: what an ordinary read shows (spec personal-data decision 5). The lock is held.
    /// </summary>
    private string? Hide(PersonalText text) =>
        !_erasures || text.Value == ErasedPersonalData.Placeholder ? null
        : Status(text.Subject, PersonalDataKeyKind.Master) == PersonalDataKeyStatus.Erased ? ErasedPersonalData.Placeholder
        : text.Key == PersonalDataKeyKind.Document && Status(text.Subject, PersonalDataKeyKind.Document) == PersonalDataKeyStatus.Erased ? ErasedPersonalData.Placeholder
        : null;

    /// <summary>A value as an ordinary read shows it (erased subjects' texts as the placeholder); the lock is held.</summary>
    private T Hidden<T>(T value) => _erasures ? PersonalDataInventory.Transform(value, Hide) : value;

    private StreamSnapshot Hidden(StreamSnapshot snapshot) => _erasures ? PersonalDataViews.Map(snapshot, Hide) : snapshot;

    private StepResult Hidden(StepResult step) => _erasures ? PersonalDataViews.Map(step, Hide) : step;

    /// <summary>
    /// An audit record as an ordinary read shows it: its command's personal texts, and its provenance's reason and labels
    /// when a subject its step named is erased or restricted (spec provenance-and-activity-log section 6); the lock is held.
    /// </summary>
    private AuditRecord Shown(AuditRecord audit)
    {
        if (!_erasures)
        {
            return audit;
        }

        var mapped = PersonalDataViews.Map(audit, Hide);
        // The same subjects and key kinds the PostgreSQL kernel seals the provenance with (ProvenanceSealing.SealsOf).
        var seals = _auditSeals.GetValueOrDefault(audit.CommandId) ?? [];
        return seals.Count == 0 ? mapped : mapped with { Provenance = ProvenanceSealing.Hide(audit.Provenance, seals, Hide) };
    }

    /// <summary>A stream's committed state as a decision or a read sees it: a subject's books derived from the journal; the lock is held.</summary>
    private StreamSnapshot Read(StreamId stream)
    {
        if (stream.Category != PersonalDataLedgers.Category)
        {
            return Hidden(_streams.GetValueOrDefault(stream));
        }

        if (PersonalDataLedgers.SubjectOf(stream) is not { } subject || !_namedBy.TryGetValue(subject, out var commands))
        {
            return StreamSnapshot.Empty;
        }

        return PersonalDataLedgers.Snapshot(subject, _journal.Select((e, i) => (Entry: e, Scope: _journalScope[i])).Where(x => commands.Contains(x.Entry.CommandId)).Select(x => (x.Scope.Company, x.Entry.Entry)));
    }

    /// <summary>
    /// Creates the keys a commit seals with (spec personal-data decision 4), writes the tenant's erasure log header on its
    /// first commit, and records which commands named which subject; before anything is stored. The lock is held.
    /// </summary>
    private void PrepareCommit(CommandContext context, IReadOnlyList<StepResult> steps, IEnumerable<object?> stored)
    {
        if (ErasureLog is { } log && _logHeaders.Add(context.Tenant))
        {
            log.CreateAsync(context.Tenant).GetAwaiter().GetResult();
        }

        var texts = steps.SelectMany(s => PersonalDataInventory.Texts(s.Command)
                .Concat(s.Events.SelectMany(e => PersonalDataInventory.Texts(e.Event)))
                .Concat(s.Records.SelectMany(r => PersonalDataInventory.Texts(r.State))))
            .Concat(stored.SelectMany(PersonalDataInventory.Texts));
        foreach (var (subject, kind) in texts.Select(t => (t.Subject, t.Key)).Distinct())
        {
            if (!_subjectTenants.TryGetValue(subject, out var tenant))
            {
                _subjectTenants[subject] = tenant = context.Tenant;
            }

            PersonalDataKeys!.GetOrCreateAsync(tenant, subject, kind).GetAwaiter().GetResult();
        }

        foreach (var step in steps)
        {
            foreach (var subject in PersonalDataLedgers.Named(step.Reads))
            {
                if (!_namedBy.TryGetValue(subject, out var commands))
                {
                    _namedBy[subject] = commands = [];
                }

                commands.Add(step.Command.CommandId);
                _subjectTenants.TryAdd(subject, context.Tenant);
            }
        }
    }

    /// <summary>
    /// After a commit: shreds the keys its erasures shredded and appends them to the erasure log (spec personal-data
    /// decisions 5 and 7), then lists the erased subjects' states again (their sort keys now come from the placeholder).
    /// </summary>
    private void ApplyErasures(CommandContext context, IReadOnlyList<StepResult> steps, DateTimeOffset now)
    {
        var any = false;
        foreach (var step in steps)
        {
            foreach (var emitted in step.Events)
            {
                var shred = emitted.Event switch
                {
                    PersonalDataErased e when e.RestrictedUntil is null => [(new PersonalDataSubject(e.SubjectKind, e.SubjectId), PersonalDataKeyKind.Master, true), (new PersonalDataSubject(e.SubjectKind, e.SubjectId), PersonalDataKeyKind.Document, true)],
                    PersonalDataErased e => [(new PersonalDataSubject(e.SubjectKind, e.SubjectId), PersonalDataKeyKind.Master, true)],
                    PersonalDataDocumentKeyShredded e => [(new PersonalDataSubject(e.SubjectKind, e.SubjectId), PersonalDataKeyKind.Document, true)],
                    PersonalDataErasureReapplied e => [(new PersonalDataSubject(e.SubjectKind, e.SubjectId), e.Key, false)],
                    _ => Array.Empty<(PersonalDataSubject Subject, PersonalDataKeyKind Key, bool Log)>(),
                };
                foreach (var (subject, key, logged) in shred)
                {
                    var tenant = _subjectTenants.GetValueOrDefault(subject, context.Tenant);
                    PersonalDataKeys!.EraseAsync(tenant, subject, key).GetAwaiter().GetResult();
                    if (logged && ErasureLog is { } log)
                    {
                        log.AppendAsync(new PersonalDataErasure(tenant, subject, key, step.Command.CommandId, now)).GetAwaiter().GetResult();
                    }

                    any = true;
                }
            }
        }

        if (!any)
        {
            return;
        }

        _erasures = true;
        foreach (var stream in _streams.Keys.Where(s => Catalog.HasListIndexes(s.Category)).ToArray())
        {
            Put(stream, _streams[stream]);
        }
    }

    /// <summary>Every committed event, in commit order.</summary>
    public IReadOnlyList<RecordedEvent> Log
    {
        get
        {
            lock (_gate)
            {
                return _erasures ? [.. _log.Select(e => PersonalDataViews.Map(e, Hide))] : [.. _log];
            }
        }
    }

    /// <summary>Every committed journal entry, in commit order.</summary>
    public IReadOnlyList<PostedEntry> Journal
    {
        get
        {
            lock (_gate)
            {
                return [.. _journal];
            }
        }
    }

    /// <summary>Every audit record, in commit order: one per committed command (follow-ups included).</summary>
    public IReadOnlyList<AuditRecord> Audit
    {
        get
        {
            lock (_gate)
            {
                return [.. _audit.Select(Shown)];
            }
        }
    }

    /// <summary>Every committed version of every versioned master-data record, in commit order.</summary>
    public IReadOnlyList<StoredRecordVersion> RecordVersions
    {
        get
        {
            lock (_gate)
            {
                return _erasures ? [.. _recordVersions.Select(v => PersonalDataViews.Map(v, Hide))] : [.. _recordVersions];
            }
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<StoredRecordVersion>> ReadRecordVersionsAsync(TenantId tenant, StreamId record, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            IReadOnlyList<StoredRecordVersion> found = _recordVersions.Where(v => v.Record == record).OrderBy(v => v.Version).Select(v => _erasures ? PersonalDataViews.Map(v, Hide) : v).ToArray();
            return Task.FromResult(found);
        }
    }

    /// <inheritdoc />
    public Task<long> ReadLatestRecordVersionAsync(TenantId tenant, StreamId record, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            long latest = 0;
            foreach (var v in _recordVersions)
            {
                if (v.Record == record && v.Version > latest)
                {
                    latest = v.Version;
                }
            }

            return Task.FromResult(latest);
        }
    }

    /// <inheritdoc />
    public StreamSnapshot LoadVersion(StreamId record, long version)
    {
        lock (_gate)
        {
            return _versionIndex.TryGetValue((record, version), out var state) ? Hidden(new StreamSnapshot(state, version)) : StreamSnapshot.Empty;
        }
    }

    /// <inheritdoc />
    public Task<TRow?> GetAsync<TRow>(string model, string key, CancellationToken cancellationToken = default)
        where TRow : class
    {
        CheckReadModel<TRow>(model);
        lock (_gate)
        {
            return Task.FromResult(Hidden(_readModels.GetValueOrDefault(model)?.GetValueOrDefault(key)) as TRow);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<ReadModelRow<TRow>>> ListAsync<TRow>(string model, string? after = null, int limit = 100, CancellationToken cancellationToken = default)
        where TRow : class
    {
        CheckReadModel<TRow>(model);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        lock (_gate)
        {
            IReadOnlyList<ReadModelRow<TRow>> rows = (_readModels.GetValueOrDefault(model) ?? [])
                .Where(r => after is null || string.CompareOrdinal(r.Key, after) > 0)
                .Take(limit)
                .Select(r => new ReadModelRow<TRow>(r.Key, (TRow)Hidden(r.Value)))
                .ToArray();
            return Task.FromResult(rows);
        }
    }

    /// <inheritdoc />
    public Task<ReadModelStatus> StatusAsync(string model, CancellationToken cancellationToken = default)
    {
        var info = Catalog.ReadModels.GetValueOrDefault(model) ?? throw new InvalidOperationException($"No read model is named '{model}'.");
        lock (_gate)
        {
            // Version 0 until the model has run (folded an event or been rebuilt), as on PostgreSQL.
            return Task.FromResult(new ReadModelStatus(
                model, _readModels.ContainsKey(model) ? info.Version : 0, _readModelPositions.GetValueOrDefault(model), _readModelErrors.GetValueOrDefault(model)));
        }
    }

    /// <summary>
    /// Throws away a read model's rows and folds them again from the event log. A fold that throws
    /// stops the model at the event before (see <see cref="ReadModelStatus.Error"/>), as on PostgreSQL.
    /// </summary>
    /// <param name="model">The read model's name.</param>
    public void RebuildReadModel(string model)
    {
        _ = Catalog.ReadModels.GetValueOrDefault(model) ?? throw new InvalidOperationException($"No read model is named '{model}'.");
        lock (_gate)
        {
            _readModels[model] = new SortedDictionary<string, object>(StringComparer.Ordinal);
            _readModelPositions[model] = 0;
            _readModelApplied[model] = 0;
            _readModelErrors.Remove(model);
            CatchUpReadModel(model);
        }
    }

    /// <inheritdoc />
    public Task<StateRow?> GetStateAsync(TenantId tenant, StreamId stream, CancellationToken cancellationToken = default)
    {
        var snapshot = Load(stream);
        return Task.FromResult(snapshot.State is { } state ? new StateRow(stream, snapshot.Version, state) : null);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<StateRow>> ListStatesAsync(TenantId tenant, string category, string keyPrefix, string? after, int limit, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(category);
        ArgumentNullException.ThrowIfNull(keyPrefix);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        lock (_gate)
        {
            IReadOnlyList<StateRow> rows = _streams
                .Where(s => s.Key.Category == category
                    && (!_streamTenants.TryGetValue(s.Key, out var owner) || owner == tenant)
                    && s.Key.Key.StartsWith(keyPrefix, StringComparison.Ordinal)
                    && (after is null || string.CompareOrdinal(s.Key.Key, after) > 0)
                    && s.Value.State is not null)
                .OrderBy(s => s.Key.Key, StringComparer.Ordinal)
                .Take(limit)
                .Select(s => new StateRow(s.Key, s.Value.Version, Hidden(s.Value.State)!))
                .ToArray();
            return Task.FromResult(rows);
        }
    }

    /// <inheritdoc />
    /// <remarks>Only a series the company defined (a test-setup series shared by every company is not the company's).</remarks>
    public Task<long?> LastNumberAsync(TenantId tenant, CompanyId company, string series, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(series);
        lock (_gate)
        {
            return Task.FromResult<long?>(_series.ContainsKey((company, series)) ? _lastNumber.GetValueOrDefault((company, series)) : null);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<ListIndexRow>> ListIndexAsync(TenantId tenant, ListIndexRead read, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentOutOfRangeException.ThrowIfLessThan(read.Limit, 1, nameof(read));
        var category = Catalog.ListIndexes.GetValueOrDefault(read.Index) ?? throw new InvalidOperationException($"No list index is named '{read.Index}'.");
        var prefix = read.Prefix ?? "";
        lock (_gate)
        {
            if (!_partitions.TryGetValue((read.Index, read.Partition), out var set) || set.Count == 0)
            {
                return Task.FromResult<IReadOnlyList<ListIndexRow>>([]);
            }

            var after = read.After is { } cursor ? (cursor.SortKey, cursor.StreamKey) : ((string, string)?)null;
            IEnumerable<(string SortKey, string Key)> ordered;
            if (!read.Descending)
            {
                // From the cursor, or the first key that can start with the prefix, to the end of the prefix's range.
                var from = after is { } a && IndexOrder.Compare(a, (prefix, "")) > 0 ? a : (prefix, "");
                ordered = IndexOrder.Compare(from, set.Max) > 0 ? [] : set.GetViewBetween(from, set.Max);
                ordered = ordered.Where(e => after is null || IndexOrder.Compare(e, after.Value) > 0).TakeWhile(e => e.SortKey.StartsWith(prefix, StringComparison.Ordinal));
            }
            else
            {
                // Greatest first, below the cursor; skip the keys above the prefix's range, stop below it.
                var to = after ?? set.Max;
                ordered = IndexOrder.Compare(set.Min, to) > 0 ? [] : set.GetViewBetween(set.Min, to).Reverse();
                ordered = ordered
                    .Where(e => after is null || IndexOrder.Compare(e, after.Value) < 0)
                    .SkipWhile(e => !e.SortKey.StartsWith(prefix, StringComparison.Ordinal) && ListIndexOrder.Compare(e.SortKey, prefix) > 0)
                    .TakeWhile(e => e.SortKey.StartsWith(prefix, StringComparison.Ordinal));
            }

            IReadOnlyList<ListIndexRow> rows = ordered
                .Take(read.Limit)
                .Select(e =>
                {
                    var stream = new StreamId(category, e.Key);
                    var snapshot = Hidden(_streams[stream]);
                    return new ListIndexRow(e.SortKey, new StateRow(stream, snapshot.Version, snapshot.State!));
                })
                .ToArray();
            return Task.FromResult(rows);
        }
    }

    /// <summary>An explain and record-history service over this kernel's history.</summary>
    public ExplainService Explainer() => new(Catalog, this);

    /// <inheritdoc />
    public Task<IReadOnlyDictionary<PartyRef, decimal>> SummarizePartyBalancesAsync(
        TenantId tenant, CompanyId company, IReadOnlyCollection<PartyRef> parties, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(parties);
        var wanted = parties.ToHashSet();
        lock (_gate)
        {
            IReadOnlyDictionary<PartyRef, decimal> balances = _journal
                .Where((_, i) => _journalScope[i] == (tenant, company))
                .SelectMany(e => e.Entry.Lines)
                .Where(l => l.Ledger is null && l.Party is not null && wanted.Contains(l.Party))
                .GroupBy(l => l.Party!)
                .ToDictionary(g => g.Key, g => g.Sum(l => l.Amount.Amount));
            return Task.FromResult(balances);
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// The kernel keeps the projection in its commit, as the PostgreSQL kernel does; every balance read (account balances,
    /// journal totals, the read batch) is the interface default over it (spec docs/specs/balance-projection.md).
    /// </remarks>
    public Task<IReadOnlyList<PeriodBalance>> ReadPeriodBalancesAsync(TenantId tenant, CompanyId company, PeriodBalanceQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        lock (_gate)
        {
            return Task.FromResult(_balances.TryGetValue((tenant, company), out var rows) ? BalanceReads.Select(rows, query) : (IReadOnlyList<PeriodBalance>)[]);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyDictionary<string, AccountCostObjectBalance>> SummarizeCostObjectBalancesAsync(
        TenantId tenant, CompanyId company, IReadOnlyCollection<string> accounts, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        lock (_gate)
        {
            var found = new Dictionary<string, AccountCostObjectBalance>(StringComparer.Ordinal);
            if (_costObjectBalances.TryGetValue((tenant, company), out var rows))
            {
                foreach (var account in accounts.Distinct(StringComparer.Ordinal))
                {
                    if (rows.TryGetValue(account, out var balance))
                    {
                        found[account] = new AccountCostObjectBalance(account, balance.Referenced, balance.Unreferenced);
                    }
                }
            }

            return Task.FromResult<IReadOnlyDictionary<string, AccountCostObjectBalance>>(found);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<PostedEntry>> FindEntriesNewestFirstAsync(
        TenantId tenant, CompanyId company, EntryQuery query, int limit, long? before = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        lock (_gate)
        {
            IReadOnlyList<PostedEntry> entries = _journal
                .Where((_, i) => _journalScope[i] == (tenant, company))
                .Where(e => (before is null || e.Sequence < before) && query.Matches(e))
                .OrderByDescending(e => e.Sequence)
                .Take(limit)
                .ToArray();
            return Task.FromResult(entries);
        }
    }

    /// <inheritdoc />
    public Task<EntryTotals> SummarizeEntriesAsync(TenantId tenant, CompanyId company, EntryQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        lock (_gate)
        {
            return Task.FromResult(query.Totals(_journal.Where((_, i) => _journalScope[i] == (tenant, company))));
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<PostedEntry>> FindEntriesAsync(
        TenantId tenant,
        CompanyId company,
        EntryQuery query,
        int limit,
        long? after = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        lock (_gate)
        {
            IReadOnlyList<PostedEntry> found = _journal
                .Where((entry, i) => _journalScope[i] == (tenant, company) && (after is null || entry.Sequence > after) && query.Matches(entry))
                .Take(limit)
                .ToArray();
            return Task.FromResult(found);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<AuditRecord>> FindAuditAsync(TenantId tenant, IReadOnlyCollection<Guid> commandIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(commandIds);
        var ids = commandIds.ToHashSet();
        lock (_gate)
        {
            IReadOnlyList<AuditRecord> found = _audit.Where(a => a.Tenant == tenant && ids.Contains(a.CommandId)).Select(Shown).ToArray();
            return Task.FromResult(found);
        }
    }

    /// <inheritdoc />
    public Task<ActivityPage> FindActivityAsync(
        TenantId tenant,
        CompanyId company,
        ActivityQuery query,
        int limit,
        string? after = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ActivityLog.CheckLimit(limit);
        var position = ActivityLog.After(after, company, query);
        lock (_gate)
        {
            var (index, residual) = ActivityLog.Split(query);

            // The streams each command changed: events in log order, then record versions, each stream once.
            var streams = new Dictionary<Guid, List<StreamId>>();
            foreach (var (command, stream) in _log.Select(e => (e.CommandId, e.Stream)).Concat(_recordVersions.Select(v => (v.CommandId, v.Record))))
            {
                if (!streams.TryGetValue(command, out var list))
                {
                    streams[command] = list = [];
                }

                if (!list.Contains(stream))
                {
                    list.Add(stream);
                }
            }

            IReadOnlyList<StreamId> StreamsOf(Guid command) => streams.TryGetValue(command, out var list) ? list : [];

            // The cursor's record must be one of this tenant's and company's; a commit-time range is read newest first by
            // commit time (then commit order), as the PostgreSQL kernel walks its index.
            var cursor = position is { } last ? _audit.FindLastIndex(a => a.CommandId == last && a.Tenant == tenant && a.Company == company) : _audit.Count;
            var byTime = index == ActivityLog.IndexKind.Range;
            var order = Enumerable.Range(0, _audit.Count).Where(i => _audit[i].Tenant == tenant && _audit[i].Company == company);
            order = byTime
                ? order.OrderByDescending(i => _audit[i].CommittedAt).ThenByDescending(i => i)
                    .Where(i => cursor < 0 ? false : cursor >= _audit.Count || (_audit[i].CommittedAt, i).CompareTo((_audit[cursor].CommittedAt, cursor)) < 0)
                : order.Reverse().Where(i => i < cursor);
            var positions = order.ToArray();

            IEnumerable<AuditRecord> Candidates()
            {
                foreach (var i in positions)
                {
                    var audit = _audit[i];

                    var indexed = index switch
                    {
                        ActivityLog.IndexKind.Record => StreamsOf(audit.CommandId).Contains(query.Record!.Value),
                        ActivityLog.IndexKind.Actor => audit.Actor.Id == query.ActorId,
                        ActivityLog.IndexKind.OnBehalfOf => audit.OnBehalfOf?.Id == query.OnBehalfOfId,
                        ActivityLog.IndexKind.Command => audit.CommandName == query.CommandName,
                        ActivityLog.IndexKind.Range => (query.From is not { } from || audit.CommittedAt >= from) && (query.To is not { } to || audit.CommittedAt < to),
                        _ => true,
                    };
                    if (indexed)
                    {
                        yield return audit;
                    }
                }
            }

            var (rows, next) = ActivityLog.Page(
                Candidates(),
                residual,
                a => ActivityLog.Matches(residual, a, StreamsOf(a.CommandId)),
                a => a.CommandId,
                company,
                query,
                limit);
            var entries = rows
                .Select(a => new ActivityEntry(
                    Shown(a),
                    StreamsOf(a.CommandId),
                    _journal.FirstOrDefault(e => e.CommandId == a.CommandId)?.Entry.DocumentNo))
                .ToArray();
            return Task.FromResult(new ActivityPage(entries, next));
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// Plans commit one at a time here, so <see cref="PlanLogPositions.Before"/> places a plan without events exactly and
    /// <paramref name="streams"/> are not needed (<see cref="PlanLogPositions.StreamsBefore"/> stays null).
    /// </remarks>
    public Task<IReadOnlyDictionary<Guid, PlanLogPositions>> FindPlanLogPositionsAsync(
        TenantId tenant, IReadOnlyCollection<Guid> planIds, IReadOnlyCollection<StreamId>? streams = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(planIds);
        lock (_gate)
        {
            IReadOnlyDictionary<Guid, PlanLogPositions> found = planIds
                .Distinct()
                .Where(id => _planPositions.TryGetValue(id, out var plan) && plan.Tenant == tenant)
                .ToDictionary(id => id, id => _planPositions[id].Positions);
            return Task.FromResult(found);
        }
    }

    /// <summary>
    /// Where a plan that just committed sits in the log: its steps' events are the ones appended after
    /// <paramref name="logBefore"/> events; commits are serial here, so the last event before it is the one at that count.
    /// </summary>
    private PlanLogPositions PlanPositions(IReadOnlyList<StepResult> steps, int logBefore, DateTimeOffset now)
    {
        var appended = _log.Skip(logBefore).ToLookup(e => e.CommandId, e => e.Position);
        var positions = steps
            .Select(s => appended[s.Command.CommandId].ToArray() is { Length: > 0 } own
                ? new PlanStepPositions(s.Command.CommandId, own.Min(), own.Max())
                : new PlanStepPositions(s.Command.CommandId, null, null))
            .ToArray();
        return new PlanLogPositions(positions, positions.Any(s => s.Last is not null) ? null : logBefore == 0 ? 0 : _log[logBefore - 1].Position, now);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<RecordedEvent>> FindEventsAsync(TenantId tenant, IReadOnlyCollection<Guid> commandIds, CancellationToken cancellationToken = default)
    {
        // The in-memory kernel holds one event log; streams are not partitioned by tenant.
        ArgumentNullException.ThrowIfNull(commandIds);
        var ids = commandIds.Where(id => id != Guid.Empty).ToHashSet();
        lock (_gate)
        {
            IReadOnlyList<RecordedEvent> found = _log.Where(e => ids.Contains(e.CommandId)).Select(e => _erasures ? PersonalDataViews.Map(e, Hide) : e).ToArray();
            return Task.FromResult(found);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyDictionary<RecordStreamQuery, StreamId>> FindRecordStreamsAsync(
        TenantId tenant, IReadOnlyCollection<RecordStreamQuery> queries, IReadOnlyCollection<string> categories, CancellationToken cancellationToken = default)
    {
        // Streams only: no payload is mapped or decrypted (the in-memory log holds one tenant's events).
        ArgumentNullException.ThrowIfNull(queries);
        ArgumentNullException.ThrowIfNull(categories);
        var ids = queries.Select(q => q.CommandId).Where(id => id != Guid.Empty).ToHashSet();
        lock (_gate)
        {
            return Task.FromResult(RecordStreamQuery.Choose(queries, categories, _log.Where(e => ids.Contains(e.CommandId)).Select(e => (e.CommandId, e.Position, e.Stream)).ToArray()));
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<RecordedEvent>> ReadStreamsAsync(TenantId tenant, IReadOnlyCollection<StreamId> streams, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(streams);
        var wanted = streams.ToHashSet();
        lock (_gate)
        {
            IReadOnlyList<RecordedEvent> found = _log.Where(e => wanted.Contains(e.Stream)).Select(e => _erasures ? PersonalDataViews.Map(e, Hide) : e).ToArray();
            return Task.FromResult(found);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<RecordedEvent>> ReadStreamAsync(TenantId tenant, StreamId stream, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            IReadOnlyList<RecordedEvent> found = _log.Where(e => e.Stream == stream).Select(e => _erasures ? PersonalDataViews.Map(e, Hide) : e).ToArray();
            return Task.FromResult(found);
        }
    }

    /// <summary>
    /// Defines (or redefines) a number series directly, without a command: test setup, like
    /// <see cref="Seed"/>. Executing <see cref="NewDay.Kernel.DefineNumberSeries"/> (<c>number-series.define</c>) defines one too.
    /// </summary>
    /// <param name="series">The definition.</param>
    /// <param name="lastSequence">The last sequence already used; the next draw gets this plus one.</param>
    /// <param name="company">
    /// The company; null for a series every company uses that has no series of this code of its own
    /// (with one shared counter), as module tests that do not care about companies expect.
    /// </param>
    public InMemoryKernel DefineNumberSeries(NumberSeriesDefinition series, long lastSequence = 0, CompanyId? company = null)
    {
        ArgumentNullException.ThrowIfNull(series);
        lock (_gate)
        {
            _series[(company, series.Code)] = series;
            _lastNumber[(company, series.Code)] = lastSequence;
        }

        return this;
    }

    /// <summary>
    /// Appends events directly, without a command: the "given" of a scenario. Test setup only; in
    /// production nothing writes events except the kernel running a command (design rule 1).
    /// </summary>
    /// <param name="stream">The stream.</param>
    /// <param name="events">The events, in order.</param>
    public InMemoryKernel Seed(StreamId stream, params Event[] events)
    {
        ArgumentNullException.ThrowIfNull(events);
        lock (_gate)
        {
            var overlay = new OverlayStateView(new Unlocked(this, DefaultCompany), Catalog);
            foreach (var e in events)
            {
                overlay.Append(stream, e, Guid.Empty);
            }

            Commit(overlay.Pending, [], Now(), null);
            CatchUpReadModels();
        }

        return this;
    }

    /// <summary>
    /// Seeds a versioned record state directly into the test store (for example, an older schema version before an
    /// upgrade migration runs); tests only, never production (design rule 1).
    /// </summary>
    /// <param name="record">The record stream id.</param>
    /// <param name="state">The record state to seed.</param>
    public InMemoryKernel SeedRecord(StreamId record, object state)
    {
        ArgumentNullException.ThrowIfNull(state);
        lock (_gate)
        {
            var current = _streams.GetValueOrDefault(record);
            var nextVersion = current.Version + 1;
            var stored = RoundTrip(record, state);
            Put(record, new StreamSnapshot(stored, nextVersion));
            StoreVersion(new StoredRecordVersion(record, nextVersion, stored!, Guid.Empty, Now()));
            CatchUpReadModels();
        }

        return this;
    }

    /// <summary>The current state of a stream, or null when it has no events.</summary>
    /// <typeparam name="TState">The state type registered for the stream's category.</typeparam>
    /// <param name="stream">The stream.</param>
    public TState? State<TState>(StreamId stream)
        where TState : class => (TState?)Load(stream).State;

    /// <summary>Every stream's state and version, in stream order (<see cref="KernelRebuild.InStreamOrder"/>): for comparing a kernel with its replay.</summary>
    public IReadOnlyDictionary<StreamId, StreamSnapshot> Streams()
    {
        lock (_gate)
        {
            return KernelRebuild.InStreamOrder(_streams.Select(s => KeyValuePair.Create(s.Key, Hidden(s.Value))));
        }
    }

    /// <summary>
    /// The last committed sequence of every number series, keyed by code for the company of
    /// <see cref="TestContexts.Default"/> (its own series, else the test-setup series shared by every
    /// company), by <c>{company}:{code}</c> for other companies, and by <c>*:{code}</c> for a shared
    /// series the default company does not use because it has its own.
    /// </summary>
    public IReadOnlyDictionary<string, long> NumberSeries()
    {
        lock (_gate)
        {
            // The code alone names what the default company draws from: its own series, else the shared one.
            return _lastNumber.ToDictionary(
                n => n.Key.Company is null
                    ? (_lastNumber.ContainsKey((DefaultCompany, n.Key.Code)) ? "*:" : "") + n.Key.Code
                    : n.Key.Company == DefaultCompany ? n.Key.Code : n.Key.Company + ":" + n.Key.Code,
                n => n.Value,
                StringComparer.Ordinal);
        }
    }

    /// <summary>
    /// Builds a new kernel by folding this kernel's event log from scratch (event streams and
    /// synchronous projection rows), copying the versioned records' change log, the journal, the
    /// audit trail and the committed plans and commands (a retry is a duplicate), and building the
    /// balance projection from the journal (spec balance-projection BP9).
    /// </summary>
    public InMemoryKernel Replay() => Replay(Catalog);

    /// <summary>
    /// <see cref="Replay()"/> into a kernel over another catalog, as a restart with different modules installed (e.g. a
    /// rule provider uninstalled, docs/specs/rule-bindings.md RB40). The log is folded with <paramref name="catalog"/>.
    /// </summary>
    /// <param name="catalog">The catalog of the new kernel.</param>
    public InMemoryKernel Replay(ModuleCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var copy = new InMemoryKernel(catalog, _time);
        lock (_gate)
        {
            // The copy keeps who wrote each stream; its seeds below would otherwise write as the default tenant.
            foreach (var (stream, tenant) in _streamTenants)
            {
                copy._streamTenants[stream] = tenant;
            }
        }

        foreach (var recorded in Log)
        {
            copy.Seed(recorded.Stream, recorded.Event);
        }

        lock (copy._gate)
        {
            foreach (var version in RecordVersions)
            {
                copy.StoreVersion(version);
            }

            // The counters of the series: their definitions come back with the log, the committed draws (kept outside
            // the streams, as the PostgreSQL kernel keeps them in its own table) are carried over.
            lock (_gate)
            {
                foreach (var (key, series) in _series)
                {
                    copy._series[key] = series;
                    copy._lastNumber[key] = _lastNumber.GetValueOrDefault(key);
                }

                // The journal is the truth of the balance projection: the copy keeps the entries (with their audit
                // records, for "known at" reads) and builds its projection from them alone.
                for (var i = 0; i < _journal.Count; i++)
                {
                    copy._journal.Add(_journal[i]);
                    copy._journalScope.Add(_journalScope[i]);
                    copy.AddToBalances(_journalScope[i], _journal[i].Entry);
                }

                copy._audit.AddRange(_erasures ? _audit.Select(a => PersonalDataViews.Map(a, Hide)) : _audit);

                // The idempotency log comes too, so a command retried on the copy is a duplicate, as on the original.
                foreach (var (id, plan) in _committedPlans)
                {
                    copy._committedPlans[id] = plan;
                }

                foreach (var (id, command) in _committedCommands)
                {
                    copy._committedCommands[id] = command;
                }

                // The replayed log keeps the order, and so the positions, of this one.
                foreach (var (id, plan) in _planPositions)
                {
                    copy._planPositions[id] = plan;
                }
            }
        }

        return copy;
    }

    /// <inheritdoc />
    public Task<T> ReadCommittedAsync<T>(CommandContext context, Func<IReadContext, T> read, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(read);
        lock (_gate)
        {
            return Task.FromResult(read(new RecordingReadContext(context, new Unlocked(this, context.Company, context.Tenant), Catalog)));
        }
    }

    /// <inheritdoc />
    public StreamSnapshot Load(StreamId stream)
    {
        lock (_gate)
        {
            return Read(stream);
        }
    }

    /// <inheritdoc />
    /// <remarks>Number series are per company; this is the series of the company of <see cref="TestContexts.Default"/>.</remarks>
    public NumberSeriesDefinition? Find(string code)
    {
        lock (_gate)
        {
            return _series.GetValueOrDefault(SeriesKey(DefaultCompany, code));
        }
    }

    /// <summary>The last sequence committed in a company's series; 0 when none.</summary>
    /// <param name="company">The company.</param>
    /// <param name="code">The series code.</param>
    public long LastSequence(CompanyId company, string code)
    {
        lock (_gate)
        {
            return _lastNumber.GetValueOrDefault(SeriesKey(company, code));
        }
    }

    /// <inheritdoc />
    /// <remarks>Number series are per company; this is the series of the company of <see cref="TestContexts.Default"/>.</remarks>
    public long LastSequence(string code) => LastSequence(DefaultCompany, code);

    /// <summary>Synchronous <see cref="SimulateAsync"/>.</summary>
    /// <param name="context">Tenant, company and actor.</param>
    /// <param name="plan">The plan.</param>
    public ExecutionResult Simulate(CommandContext context, CommandPlan plan) => Run(context, plan, ExecutionMode.Simulate);

    /// <summary>Synchronous <see cref="ExecuteAsync"/>.</summary>
    /// <param name="context">Tenant, company and actor.</param>
    /// <param name="plan">The plan.</param>
    public ExecutionResult Execute(CommandContext context, CommandPlan plan) => Run(context, plan, ExecutionMode.Execute);

    /// <inheritdoc />
    public Task<ExecutionResult> SimulateAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default) =>
        Task.FromResult(Simulate(context, plan));

    /// <inheritdoc />
    public Task<ExecutionResult> ExecuteAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default) =>
        Task.FromResult(Execute(context, plan));

    private ExecutionResult Run(CommandContext context, CommandPlan plan, ExecutionMode mode)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(plan);
        var fingerprint = Fingerprint(context, plan);
        lock (_gate)
        {
            if (_committedPlans.TryGetValue(plan.PlanId, out var stored))
            {
                // Spec personal-data decision 11: a retry naming an erased subject is compared on its other members only.
                return stored.Fingerprint == fingerprint || (NamesErased(plan.Commands) && stored.Masked == PersonalDataViews.MaskedPlanFingerprint(context, plan))
                    ? stored.Result with { Mode = mode, Committed = mode == ExecutionMode.Execute, Duplicate = true, Steps = [.. stored.Result.Steps.Select(Hidden)] }
                    : KernelIdempotency.Reused(plan, mode, plan.PlanId);
            }

            if (plan.LegacyId is { } legacyId
                && _committedPlans.TryGetValue(legacyId, out var legacy)
                && legacy.Tenant == context.Tenant
                && legacy.Company == context.Company)
            {
                // Spec kernel-ids-audit K9: the plan committed before its ids named the tenant; its command ids differ
                // by construction, so the fingerprint is not compared; it names a plan of this tenant and company only.
                return legacy.Result with { Mode = mode, Committed = mode == ExecutionMode.Execute, Duplicate = true, Steps = [.. legacy.Result.Steps.Select(Hidden)] };
            }

            // Every committed command id is an idempotency key too: a command retried on its own after
            // it committed inside a plan (or as a reactor follow-up) returns its stored step.
            var earlier = plan.Commands.Select(c => (Command: c, Found: _committedCommands.TryGetValue(c.CommandId, out var hit), Hit: hit)).ToArray();
            if (earlier.Any(e => e.Found))
            {
                var erased = NamesErased(plan.Commands);
                return earlier.All(e => e.Found && (e.Hit.Fingerprint == CommandFingerprint(context, e.Command)
                        || (erased && e.Hit.Masked == PersonalDataViews.MaskedCommandFingerprint(context, e.Command))))
                    ? new ExecutionResult(plan.PlanId, mode, mode == ExecutionMode.Execute, Duplicate: true, earlier.SelectMany(e => e.Hit.Steps).Select(Hidden).ToArray())
                    : KernelIdempotency.Reused(plan, mode, earlier.First(e => e.Found).Command.CommandId);
            }

            var unlocked = new Unlocked(this, context.Company, context.Tenant);
            var outcome = _runner.Run(context, plan, unlocked, unlocked, mode);
            if (outcome.Commits && outcome.ApprovalRunIds.FirstOrDefault(_committedCommands.ContainsKey) is var again && again != Guid.Empty)
            {
                // A step an approval runs whose id an earlier plan committed (the same trigger approved twice): refused, as
                // on PostgreSQL, and the approval stays pending (spec reactor-follow-up-policy decision 5).
                return KernelIdempotency.ReusedFollowUp(plan, mode, outcome, again);
            }

            var commit = mode == ExecutionMode.Execute && outcome.Commits;
            var result = outcome.ToResult(plan.PlanId, mode, commit);
            if (commit)
            {
                // A plan stored for approval commits as the kernel's approval request, under that request's own ids.
                var committing = outcome.CommitsAs ?? plan;
                if (outcome.Steps.FirstOrDefault(s => _committedCommands.ContainsKey(s.Command.CommandId)) is { } reused)
                {
                    // As the PostgreSQL kernel: a reactor's follow-up must not reuse a committed command id.
                    throw new InvalidOperationException(
                        $"A follow-up command of plan {committing.PlanId} reuses the id {reused.Command.CommandId} of a command committed earlier; reactors must derive ids that are unique.");
                }

                // Phase 2 of the real kernel, run here as a self-check: nothing changed since the decision,
                // so the whole read set must validate against committed state. A failure here means a
                // module (or the runner) records reads the PostgreSQL kernel could never validate.
                var changed = ReadSet.FindChanged(outcome.Steps.SelectMany(s => s.Reads), unlocked, unlocked);
                if (changed.Count > 0)
                {
                    throw new InvalidOperationException(
                        $"The read set does not validate against the unchanged state it was decided on: {string.Join(", ", changed)}. " +
                        "Check that values passed to IReadContext.Use have value equality.");
                }

                // Audit records are built before anything changes, so a failure leaves the kernel untouched;
                // they commit with the events and entries, as the PostgreSQL kernel does in one transaction.
                var now = Now();
                var audit = AuditTrail.Build(context, committing.PlanId, outcome.Steps, now, Catalog, outcome.Origins);
                foreach (var (series, advance) in outcome.NumberSeries)
                {
                    var key = SeriesKey(context.Company, series);
                    if (_lastNumber.GetValueOrDefault(key) != advance.Expected)
                    {
                        throw new InvalidOperationException($"Number series {series} moved during the decision.");
                    }

                    _lastNumber[key] = advance.New;
                }

                PrepareCommit(context, outcome.Steps, outcome.Projections.Select(p => p.State));
                var logBefore = _log.Count;
                Commit(outcome.Events, outcome.Steps, now, (context.Tenant, context.Company));
                _planPositions[committing.PlanId] = (context.Tenant, PlanPositions(outcome.Steps, logBefore, now));
                foreach (var saved in outcome.Records)
                {
                    var current = _streams.GetValueOrDefault(saved.Record);
                    if (saved.Version != current.Version + 1)
                    {
                        throw new InvalidOperationException($"Record {saved.Record} is at version {current.Version}, cannot save version {saved.Version}.");
                    }

                    StoreVersion(new StoredRecordVersion(saved.Record, saved.Version, RoundTrip(saved.Record, saved.State)!, saved.CommandId, now));
                }

                _audit.AddRange(audit);
                foreach (var step in outcome.Steps)
                {
                    _auditSeals[step.Command.CommandId] = ProvenanceSealing.SealsOf(step);
                }
                _committedPlans[committing.PlanId] = outcome.CommitsAs is null
                    ? (fingerprint, PersonalDataViews.MaskedPlanFingerprint(context, plan), result, context.Tenant, context.Company)
                    : (Fingerprint(context, committing), PersonalDataViews.MaskedPlanFingerprint(context, committing),
                        new ExecutionResult(committing.PlanId, ExecutionMode.Execute, true, false, outcome.Steps), context.Tenant, context.Company);
                var submitted = committing.Commands.ToDictionary(c => c.CommandId);
                for (var i = 0; i < outcome.Steps.Count; i++)
                {
                    // A submitted command keeps the follow-up steps its sync reactors added after it (up to the next
                    // submitted one), so a retry in a new plan returns them too (spec services J51), as on PostgreSQL.
                    var step = outcome.Steps[i];
                    var original = submitted.GetValueOrDefault(step.Command.CommandId);
                    var group = original is null
                        ? [step]
                        : outcome.Steps.Skip(i).Take(1).Concat(outcome.Steps.Skip(i + 1).TakeWhile(s => !submitted.ContainsKey(s.Command.CommandId))).ToArray();
                    // A command an approval ran is keyed as it was stored, so the requester's retry finds it.
                    var keyed = original ?? outcome.Origins.GetValueOrDefault(step.Command.CommandId)?.Submitted ?? step.Command;
                    _committedCommands[step.Command.CommandId] = (CommandFingerprint(context, keyed), PersonalDataViews.MaskedCommandFingerprint(context, keyed), group);
                }

                // After the commit is complete, as a subscriber would: a read model fold that throws
                // stalls only that model and never leaves the plan half committed.
                CatchUpReadModels();

                // Keys are shredded and the erasure log appended after the commit (spec personal-data decision 5).
                ApplyErasures(context, outcome.Steps, now);
            }

            return result;
        }
    }

    private static CompanyId DefaultCompany => TestContexts.Default.Company;

    /// <summary>True when a command names a subject whose master key is shredded; the lock is held.</summary>
    private bool NamesErased(IEnumerable<Command> commands) =>
        _erasures && PersonalDataViews.Subjects(commands).Any(s => Status(s, PersonalDataKeyKind.Master) == PersonalDataKeyStatus.Erased);

    /// <summary>The commit time at PostgreSQL's precision (microseconds), so both kernels store the same time.</summary>
    private DateTimeOffset Now()
    {
        var utc = _time.GetUtcNow().ToUniversalTime();
        return new DateTimeOffset(utc.Ticks - (utc.Ticks % 10), TimeSpan.Zero);
    }

    /// <summary>
    /// Stores a committed state and moves its list index entries with it, as the PostgreSQL kernel does in the commit
    /// transaction (docs/specs/paged-read-models.md L2, L3); the lock is held.
    /// </summary>
    private void Put(StreamId stream, StreamSnapshot snapshot)
    {
        _streams[stream] = snapshot;
        if (_writingTenant is { } tenant)
        {
            _streamTenants.TryAdd(stream, tenant);
        }
        if (!Catalog.HasListIndexes(stream.Category))
        {
            return;
        }

        if (_indexed.Remove(stream, out var old))
        {
            foreach (var placement in old)
            {
                _partitions[(placement.Index, placement.Partition)].Remove((placement.SortKey, stream.Key));
            }
        }

        // The plan runner refused invalid entries; only test setup (Seed) can still bring one.
        // Collated indexes in the collation of the stream's company, as the committed state answers it (list-usability-2
        // section 7); the lock is held, and the kernel reads its own state.
        var shown = Hidden(snapshot.State);
        var collations = CollationCache.For(this);
        if (Catalog.CheckListIndexEntries(stream, shown, collations) is { } invalid)
        {
            throw new InvalidOperationException(invalid.Message);
        }

        var placements = Catalog.ListIndexEntries(stream, shown, collations);
        foreach (var placement in placements)
        {
            if (!_partitions.TryGetValue((placement.Index, placement.Partition), out var rows))
            {
                _partitions[(placement.Index, placement.Partition)] = rows = new SortedSet<(string SortKey, string Key)>(IndexOrder);
            }

            rows.Add((placement.SortKey, stream.Key));
        }

        _indexed[stream] = placements;
    }

    /// <summary>List index order: sort key, then stream key, both by code point (PostgreSQL's COLLATE "C").</summary>
    private static readonly Comparer<(string SortKey, string Key)> IndexOrder = Comparer<(string SortKey, string Key)>.Create((a, b) =>
    {
        var c = ListIndexOrder.Compare(a.SortKey, b.SortKey);
        return c != 0 ? c : ListIndexOrder.Compare(a.Key, b.Key);
    });

    /// <summary>Stores a committed record version as current state and in the change log; the lock is held.</summary>
    private void StoreVersion(StoredRecordVersion version)
    {
        // Rows folded from record saves (ADR 0023), from the committed state before, as the PostgreSQL kernel folds them.
        var current = _streams.GetValueOrDefault(version.Record);
        foreach (var (row, apply) in Catalog.RecordProjectionsOf(version.Record, current.State, version.State))
        {
            var before = _streams.GetValueOrDefault(row);
            Put(row, new StreamSnapshot(RoundTrip(row, apply(before.State)), before.Version + 1));
        }

        Put(version.Record, new StreamSnapshot(version.State, version.Version));
        _recordVersions.Add(version);
        _versionIndex[(version.Record, version.Version)] = version.State;
        if (version.Version == 1)
        {
            // A new record: the directories that list its category list its key (ADR 0022), as the PostgreSQL kernel does.
            foreach (var row in Catalog.RecordDirectoryRowsOf(version.Record))
            {
                var before = _streams.GetValueOrDefault(row);
                Put(row, new StreamSnapshot(RecordKeys.Add(before.State as RecordKeys, version.Record.Key), before.Version + 1));
            }
        }
    }

    private void CheckReadModel<TRow>(string model)
    {
        var info = Catalog.ReadModels.GetValueOrDefault(model) ?? throw new InvalidOperationException($"No read model is named '{model}'.");
        if (!typeof(TRow).IsAssignableFrom(info.RowType))
        {
            throw new InvalidOperationException($"Read model '{model}' holds {info.RowType.Name}, not {typeof(TRow).Name}.");
        }
    }

    /// <summary>Stores a read model row through JSON, as the PostgreSQL kernel does.</summary>
    private object RoundTripRow(string model, object row) =>
        JsonSerializer.Deserialize(KernelJson.Serialize(row), Catalog.ReadModels[model].RowType, KernelJson.Options)!;

    /// <summary>Folds the committed events not yet applied into every read model that has not failed; the lock is held.</summary>
    private void CatchUpReadModels()
    {
        foreach (var model in Catalog.ReadModels.Keys)
        {
            if (!_readModelErrors.ContainsKey(model))
            {
                CatchUpReadModel(model);
            }
        }
    }

    /// <summary>
    /// Folds the events after the model's position, one at a time; an event's changes are stored only
    /// when its fold returns. A fold that throws records the error and stops the model there.
    /// </summary>
    private void CatchUpReadModel(string model)
    {
        if (!_readModels.TryGetValue(model, out var rows))
        {
            _readModels[model] = rows = new SortedDictionary<string, object>(StringComparer.Ordinal);
        }

        for (var i = _readModelApplied.GetValueOrDefault(model); i < _log.Count; i++)
        {
            var batch = new ReadModelBatch(key => rows.GetValueOrDefault(key));
            List<KeyValuePair<string, object?>> changes;
            try
            {
                Catalog.ApplyReadModel(model, _log[i], batch);
                changes = batch.Changes.Select(c => new KeyValuePair<string, object?>(c.Key, c.Value is null ? null : RoundTripRow(model, c.Value))).ToList();
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                _readModelErrors[model] = $"Event at position {_log[i].Position} ({_log[i].ContractName}): {e.GetType().Name}: {e.Message}";
                return;
            }

            foreach (var (key, row) in changes)
            {
                if (row is null)
                {
                    rows.Remove(key);
                }
                else
                {
                    rows[key] = row;
                }
            }

            _readModelApplied[model] = i + 1;
            _readModelPositions[model] = _log[i].Position;
        }
    }

    /// <summary>The key of a company's series: its own, else the shared test-setup series of that code.</summary>
    private (CompanyId? Company, string Code) SeriesKey(CompanyId company, string code) =>
        _series.ContainsKey((company, code)) ? (company, code) : (null, code);

    /// <summary>
    /// Stores state as the PostgreSQL kernel does, through JSON, so a state type that does not survive
    /// the round trip fails in module tests rather than losing data in production.
    /// </summary>
    private object? RoundTrip(StreamId stream, object? state) =>
        state is null ? null : JsonSerializer.Deserialize(KernelJson.Serialize(state), Catalog.StateType(stream.Category)!, KernelJson.Options);

    private static string CommandFingerprint(CommandContext context, Command command) => KernelIdempotency.CommandFingerprint(context, command);

    private static string Fingerprint(CommandContext context, CommandPlan plan) => KernelIdempotency.PlanFingerprint(context, plan);

    /// <summary>Adds an entry's primary-ledger lines to the balance projection of its company; the caller holds the lock.</summary>
    private void AddToBalances((TenantId Tenant, CompanyId Company) scope, JournalEntry entry)
    {
        if (!_balances.TryGetValue(scope, out var rows))
        {
            _balances[scope] = rows = [];
        }

        if (!_costObjectBalances.TryGetValue(scope, out var costObjectRows))
        {
            _costObjectBalances[scope] = costObjectRows = new Dictionary<string, (decimal Referenced, decimal Unreferenced)>(StringComparer.Ordinal);
        }

        foreach (var line in entry.Lines.Where(l => l.Ledger is null))
        {
            var key = BalanceKey.Of(entry, line);
            rows[key] = BalanceReads.Add(rows.GetValueOrDefault(key), line.Amount.Amount);
            var current = costObjectRows.GetValueOrDefault(line.Account);
            costObjectRows[line.Account] = line.CostObject is not null
                ? (current.Referenced + line.Amount.Amount, current.Unreferenced)
                : (current.Referenced, current.Unreferenced + line.Amount.Amount);
        }
    }

    /// <summary>
    /// Reads the kernel's dictionaries without taking the lock, number series of one company and the ledger of one tenant
    /// (every tenant's when null); used only while the lock is held.
    /// </summary>
    private sealed class Unlocked(InMemoryKernel kernel, CompanyId company, TenantId? tenant = null) : IStateView, INumberSeriesView, ILedgerBalanceView
    {
        public LedgerBalanceRows LedgerBalances(CompanyId ledgerCompany, DateOnly from, DateOnly to, ClosingEntries mode) =>
            LedgerBalanceSums.Sum(
                [],
                kernel._journal.Where((_, i) => kernel._journalScope[i].Company == ledgerCompany && (tenant is null || kernel._journalScope[i].Tenant == tenant)).Select(e => e.Entry),
                from,
                to,
                mode);

        public StreamSnapshot Load(StreamId stream) => kernel.Read(stream);

        public StreamSnapshot LoadVersion(StreamId record, long version) =>
            kernel._versionIndex.TryGetValue((record, version), out var state) ? kernel.Hidden(new StreamSnapshot(state, version)) : StreamSnapshot.Empty;

        public NumberSeriesDefinition? Find(string code) => kernel._series.GetValueOrDefault(kernel.SeriesKey(company, code));

        public long LastSequence(string code) => kernel._lastNumber.GetValueOrDefault(kernel.SeriesKey(company, code));
    }

    private void Commit(IReadOnlyList<PendingEvent> events, IReadOnlyList<StepResult> steps, DateTimeOffset now, (TenantId Tenant, CompanyId Company)? scope)
    {
        _writingTenant = scope?.Tenant;
        foreach (var e in events)
        {
            var current = _streams.GetValueOrDefault(e.Stream);
            if (e.Version != current.Version + 1)
            {
                throw new InvalidOperationException($"Stream {e.Stream} is at {current.Version}, cannot append version {e.Version}.");
            }

            var after = RoundTrip(e.Stream, Catalog.Apply(e.Stream, current.State, e.Event));
            Put(e.Stream, new StreamSnapshot(after, e.Version));
            foreach (var (row, apply) in Catalog.SyncProjectionsOf(e.Stream, e.Event, current.State, after))
            {
                if (ModuleCatalog.FoldRow(_streams.GetValueOrDefault(row), state => RoundTrip(row, apply(state))) is not { } folded)
                {
                    // Nothing to null: no row is created (docs/specs/kernel-ids-audit.md section 3a, #627).
                    continue;
                }

                Put(row, folded);
                if (Catalog.KeepsVersions(row.Category))
                {
                    // Every version of the row is kept (ADR 0036), as the PostgreSQL kernel keeps it in projection_row_version;
                    // a fold of an existing row to null is a version too.
                    _versionIndex[(row, folded.Version)] = folded.State;
                }
            }

            _log.Add(new RecordedEvent(e.Stream, e.Version, _log.Count + 1, e.CommandId, e.ContractName, e.Event, now));
            if (e.Event is NumberSeriesDefined defined)
            {
                // The kernel keeps a series' counter outside its stream, as the PostgreSQL kernel does.
                var key = (Kernel.NumberSeries.ParseDefinition(e.Stream).Company, defined.Code);
                _series[key] = new NumberSeriesDefinition(defined.Code, defined.Prefix, defined.Width);
                _lastNumber[key] = defined.LastSequence;
            }
        }

        foreach (var step in steps)
        {
            foreach (var entry in step.JournalEntries)
            {
                var posted = scope ?? throw new InvalidOperationException("Journal entries commit only with a command context.");
                _journal.Add(new PostedEntry(_journal.Count + 1, step.Command.CommandId, entry));
                _journalScope.Add(posted);
                AddToBalances(posted, entry);
            }
        }
    }
}
