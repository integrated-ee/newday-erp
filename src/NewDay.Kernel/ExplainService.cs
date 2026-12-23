using System.Text.Json;

namespace NewDay.Kernel;

/// <summary>
/// The kernel's explain and record-history service, over any kernel's committed history. Hosts
/// register one instance per kernel and expose it to REST, MCP and the UI as
/// <see cref="IExplainService"/> and <see cref="IRecordHistory"/>. It only reads; explaining a number
/// never changes anything.
/// </summary>
public sealed class ExplainService : IExplainService, IRecordHistory
{
    private readonly ModuleCatalog _catalog;
    private readonly IKernelHistory _history;

    /// <summary>Creates the service.</summary>
    /// <param name="catalog">The installed modules: line explainers and projections.</param>
    /// <param name="history">The kernel's committed history.</param>
    public ExplainService(ModuleCatalog catalog, IKernelHistory history)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _history = history ?? throw new ArgumentNullException(nameof(history));
    }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<PartyRef, decimal>> PartyBalancesAsync(CommandContext context, IReadOnlyCollection<PartyRef> parties, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(parties);
        var found = await _history.SummarizePartyBalancesAsync(context.Tenant, context.Company, parties, cancellationToken).ConfigureAwait(false);
        return parties.Distinct().ToDictionary(p => p, p => found.GetValueOrDefault(p));
    }

    /// <inheritdoc />
    public Task<StockBalances> StockBalancesAsync(CommandContext context, string account, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrEmpty(account);
        return _history.SummarizeStockBalancesAsync(context.Tenant, context.Company, account, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<string, decimal>> AccountBalancesAsync(CommandContext context, IReadOnlyCollection<string> accounts, DateOnly? asOf = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(accounts);
        var found = await _history.SummarizeAccountBalancesAsync(context.Tenant, context.Company, accounts, asOf, cancellationToken).ConfigureAwait(false);
        return accounts.Distinct(StringComparer.Ordinal).ToDictionary(a => a, a => found.GetValueOrDefault(a), StringComparer.Ordinal);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<string, AccountCostObjectBalance>> AccountCostObjectBalancesAsync(
        CommandContext context, IReadOnlyCollection<string> accounts, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(accounts);
        var found = await _history.SummarizeCostObjectBalancesAsync(context.Tenant, context.Company, accounts, cancellationToken).ConfigureAwait(false);
        return accounts.Distinct(StringComparer.Ordinal)
            .ToDictionary(a => a, a => found.GetValueOrDefault(a) ?? new AccountCostObjectBalance(a, 0m, 0m), StringComparer.Ordinal);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<JournalAccountTotals>> SummarizeJournalAsync(CommandContext context, JournalLineQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(query);
        return _history.SummarizeJournalAsync(context.Tenant, context.Company, query, cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<JournalLineRow>> FindJournalLinesAsync(
        CommandContext context, JournalLineQuery query, JournalLineOrder order, int limit, JournalLineCursor? after = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(query);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        return _history.FindJournalLinesAsync(context.Tenant, context.Company, query, order, limit, after, cancellationToken);
    }

    /// <inheritdoc />
    public Task<JournalReadResult> ReadJournalBatchAsync(CommandContext context, JournalReadBatch batch, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(batch);
        return _history.ReadJournalBatchAsync(context.Tenant, context.Company, batch, cancellationToken);
    }

    /// <inheritdoc />
    public Task<long> JournalPositionAsync(CommandContext context, DateTimeOffset? knownAt, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        return _history.JournalPositionAsync(context.Tenant, context.Company, knownAt, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<AccountLine>> AccountLinesAsync(CommandContext context, string account, int limit, AccountLineCursor? after = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrEmpty(account);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        var query = new EntryQuery(Account: account);
        var lines = new List<(PostedEntry Entry, AccountLine Line)>();
        long? before = after is null ? null : after.Sequence + 1; // the cursor's own entry may have lines left
        while (lines.Count < limit)
        {
            var entries = await _history
                .FindEntriesNewestFirstAsync(context.Tenant, context.Company, query, limit + 1, before, cancellationToken)
                .ConfigureAwait(false);
            lines.AddRange(entries
                .SelectMany(e => Enumerable.Range(0, e.Entry.Lines.Count)
                    .Where(i => query.MatchesLine(e.Entry.Lines[i]))
                    .Select(i => (e, AccountLine.Of(e.Sequence, e.Entry.PostingDate, e.Entry.DocumentNo, e.Entry.Description, i, e.Entry.Lines[i]))))
                .Where(l => after is null || after.Precedes(l.Item2)));
            if (entries.Count < limit + 1)
            {
                break;
            }

            before = entries[^1].Sequence;
        }

        var page = lines.Take(limit).ToArray();
        return await WithNamesAndSourcesAsync(context, page, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The account lines with their party's name after the stored text (ADR 0024, <see cref="JournalLineText"/>), read
    /// now from the posting commands' audit records and events, the resolution explain uses (only for commands with a
    /// party line, as before); and with the record of the document that posted each entry (<see cref="AccountLine.Source"/>,
    /// docs/specs/general-journal-ui.md §4): its posting command's event on a record type's stream, the one keyed by the
    /// entry's document number when there is one (a settlement's unapply posts under one document and appends to others),
    /// else the first. The sources are one narrow read of streams only (<see cref="IKernelHistory.FindRecordStreamsAsync"/>,
    /// no payloads), one row per entry: O(page), never per line and never a whole large command's events.
    /// </summary>
    private async Task<IReadOnlyList<AccountLine>> WithNamesAndSourcesAsync(CommandContext context, (PostedEntry Entry, AccountLine Line)[] page, CancellationToken cancellationToken)
    {
        if (page.Length == 0)
        {
            return [];
        }

        var named = page.Where(x => x.Entry.Entry.Lines[x.Line.Index].Party is not null && _catalog.LineExplainers.Count > 0).ToArray();
        var events = new Dictionary<Guid, IReadOnlyList<RecordedEvent>>();
        var audits = new Dictionary<Guid, AuditRecord>();
        if (named.Length > 0)
        {
            var commandIds = named.Select(x => x.Entry.CommandId).Distinct().ToArray();
            audits = ByCommand(await _history.FindAuditAsync(context.Tenant, commandIds, cancellationToken).ConfigureAwait(false));
            events = (await _history.FindEventsAsync(context.Tenant, commandIds, cancellationToken).ConfigureAwait(false))
                .GroupBy(e => e.CommandId)
                .ToDictionary(g => g.Key, g => (IReadOnlyList<RecordedEvent>)[.. g]);
        }

        var categories = _catalog.RecordReads.Select(r => r.Category).Distinct(StringComparer.Ordinal).ToArray();
        var queries = page.Select(x => SourceQuery(context.Company, x.Entry)).Distinct().ToArray();
        var streams = categories.Length == 0
            ? new Dictionary<RecordStreamQuery, StreamId>()
            : await _history.FindRecordStreamsAsync(context.Tenant, queries, categories, cancellationToken).ConfigureAwait(false);
        return [.. page.Select(x =>
        {
            var result = x.Line;
            var line = x.Entry.Entry.Lines[x.Line.Index];
            if (line.Party is not null && audits.GetValueOrDefault(x.Entry.CommandId) is { } audit
                && PartyLineNames.Of(_catalog, new LineExplainContext(x.Entry, x.Line.Index, audit, events.GetValueOrDefault(x.Entry.CommandId) ?? [])) is { } name)
            {
                result = result with { Description = JournalLineText.Display(result.Description, name) };
            }

            return streams.TryGetValue(SourceQuery(context.Company, x.Entry), out var stream)
                ? result with { Source = RecordLink.Of(stream, _catalog.RecordReads) }
                : result;
        })];
    }

    /// <summary>The source query of an entry: its command, preferring the stream keyed by its document number in the company.</summary>
    private static RecordStreamQuery SourceQuery(CompanyId company, PostedEntry entry) =>
        new(entry.CommandId, entry.Entry.DocumentNo is { Length: > 0 } no ? company.Value.ToString("D") + ":" + Uri.EscapeDataString(no) : null);

    /// <inheritdoc />
    public async Task<Explanation?> ExplainAsync(CommandContext context, ExplainRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        if (request.MaxEntries < 1 || request.MaxEntries > ExplainRequest.MaxEntriesLimit)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                request.MaxEntries,
                $"MaxEntries must be between 1 and {ExplainRequest.MaxEntriesLimit}.");
        }

        var (query, line) = Plan(request.Target);
        EntryTotals totals;
        (PostedEntry Entry, int[] Lines)[] page;
        var truncated = false;
        if (line is { } index)
        {
            var entry = (await _history.FindEntriesAsync(context.Tenant, context.Company, query, 1, null, cancellationToken).ConfigureAwait(false))
                .FirstOrDefault(e => e.Sequence == query.Sequence);
            if (entry is null || index < 0 || index >= entry.Entry.Lines.Count)
            {
                return null;
            }

            var amount = entry.Entry.Lines[index].Amount;
            totals = new EntryTotals(1, amount.Amount, amount.Currency.Code);
            page = [(entry, [index])];
        }
        else
        {
            // The page first: when it holds every matching entry (a first page, not truncated), the totals come from it and
            // the aggregate is not read, so a small explanation reads each entry once (#515 E93).
            var found = await _history
                .FindEntriesAsync(context.Tenant, context.Company, query, request.MaxEntries + 1, request.After, cancellationToken)
                .ConfigureAwait(false);
            truncated = found.Count > request.MaxEntries;
            totals = request.After is null && !truncated
                ? query.Totals(found)
                : await _history.SummarizeEntriesAsync(context.Tenant, context.Company, query, cancellationToken).ConfigureAwait(false);
            if (totals.EntryCount == 0)
            {
                return request.Target is BalanceTarget ? new Explanation(request.Target, 0m, null, 0, false, []) : null;
            }

            page = found
                .Take(request.MaxEntries)
                .Select(e => (e, Enumerable.Range(0, e.Entry.Lines.Count).Where(i => query.MatchesLine(e.Entry.Lines[i])).ToArray()))
                .ToArray();
        }

        var commandIds = page.Select(x => x.Entry.CommandId).Distinct().ToArray();
        IReadOnlyList<AuditRecord> audits = [];
        IReadOnlyList<RecordedEvent> events = [];
        if (commandIds.Length > 0)
        {
            audits = await _history.FindAuditAsync(context.Tenant, commandIds, cancellationToken).ConfigureAwait(false);
            events = await _history.FindEventsAsync(context.Tenant, commandIds, cancellationToken).ConfigureAwait(false);
        }

        var auditById = ByCommand(audits);
        var eventsById = events.GroupBy(e => e.CommandId).ToDictionary(g => g.Key, g => (IReadOnlyList<RecordedEvent>)[.. g]);
        var accountNames = request.NameAccounts
            ? await AccountNamesAsync(context, page.SelectMany(x => x.Lines.Select(i => x.Entry.Entry.Lines[i].Account)), cancellationToken).ConfigureAwait(false)
            : null;
        var names = accountNames?.Fold;

        // Only a posting that appended no events needs its plan: one with events is cut off at its own last event.
        var quietPlans = names is null
            ? []
            : audits.Where(a => !eventsById.ContainsKey(a.CommandId)).Select(a => a.PlanId).Distinct().ToArray();
        var plans = quietPlans.Length == 0
            ? new Dictionary<Guid, PlanLogPositions>()
            : await _history.FindPlanLogPositionsAsync(context.Tenant, quietPlans, accountNames!.Value.Streams, cancellationToken).ConfigureAwait(false);
        var explained = page.Select(x =>
        {
            var audit = auditById.GetValueOrDefault(x.Entry.CommandId)
                ?? throw new InvalidOperationException(
                    $"Journal entry {x.Entry.Sequence} has no audit record for command {x.Entry.CommandId}; every committed command must have one.");
            var commandEvents = eventsById.GetValueOrDefault(x.Entry.CommandId) ?? [];
            var cutoff = names is null ? default : NameCutoff(audit, commandEvents, plans);
            var lines = x.Lines
                .Select(i => new ExplainedLine(
                    i,
                    x.Entry.Entry.Lines[i],
                    Facts(x.Entry, i, audit, commandEvents),
                    names?.At(x.Entry.Entry.Lines[i].Account, cutoff),
                    x.Entry.Entry.Closing))
                .ToArray();
            return new ExplainedEntry(
                x.Entry.Sequence,
                x.Entry.Entry.PostingDate,
                x.Entry.Entry.DocumentNo,
                x.Entry.Entry.Description,
                lines.Sum(l => l.Line.Amount.Amount),
                lines,
                Trace(audit, commandEvents, request.IncludeFreeText),
                x.Entry.Entry.Closing,
                x.Entry.Entry.Kind);
        }).ToArray();

        return new Explanation(request.Target, totals.Amount, totals.Currency, totals.EntryCount, truncated, explained);
    }

    /// <inheritdoc />
    public async Task<RecordHistory> GetHistoryAsync(CommandContext context, HistoryRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        var record = request.Record;
        if (_catalog.IsInternalRecord(record.Category))
        {
            // An internal row (ADR 0038) is not master data: it has no history to show or set back, only its current version.
            var latest = await _history.ReadLatestRecordVersionAsync(context.Tenant, record, cancellationToken).ConfigureAwait(false);
            return new RecordHistory(record, latest, []);
        }

        if (_catalog.IsRecord(record.Category))
        {
            return await GetRecordVersionsAsync(context, request, cancellationToken).ConfigureAwait(false);
        }

        var events = await _history.ReadStreamAsync(context.Tenant, record, cancellationToken).ConfigureAwait(false);
        var commandIds = events.Select(e => e.CommandId).Where(id => id != Guid.Empty).Distinct().ToArray();
        var audits = commandIds.Length == 0
            ? new Dictionary<Guid, AuditRecord>()
            : ByCommand(await _history.FindAuditAsync(context.Tenant, commandIds, cancellationToken).ConfigureAwait(false));

        var changes = new List<RecordChange>();
        object? state = null;
        long version = 0;
        var i = 0;
        while (i < events.Count)
        {
            // Consecutive events of one command form one change.
            var commandId = events[i].CommandId;
            var before = state;
            var from = version;
            var names = new List<string>();
            var at = events[i].CommittedAt;
            while (i < events.Count && events[i].CommandId == commandId)
            {
                state = _catalog.Apply(record, state, events[i].Event);
                version = events[i].Version;
                at = events[i].CommittedAt;
                names.Add(events[i].ContractName);
                i++;
            }

            var audit = commandId == Guid.Empty ? null : audits.GetValueOrDefault(commandId);
            changes.Add(Shown(request.IncludeFreeText, new RecordChange(
                from,
                version,
                commandId,
                audit?.CommandName,
                audit?.Actor,
                audit?.OnBehalfOf,
                request.IncludeFreeText ? audit?.Provenance.Reason : null,
                at,
                names,
                before,
                state,
                Diff(before, state))
            {
                Warnings = audit?.Warnings ?? [],
            }));
        }

        return new RecordHistory(record, version, changes);
    }

    /// <summary>
    /// The history of a versioned master-data record, from its change log: one change per command,
    /// before and after being the versions around it. A record has no events, so a change lists none.
    /// </summary>
    private async Task<RecordHistory> GetRecordVersionsAsync(CommandContext context, HistoryRequest request, CancellationToken cancellationToken)
    {
        var versions = await _history.ReadRecordVersionsAsync(context.Tenant, request.Record, cancellationToken).ConfigureAwait(false);
        var commandIds = versions.Select(v => v.CommandId).Where(id => id != Guid.Empty).Distinct().ToArray();
        var audits = commandIds.Length == 0
            ? new Dictionary<Guid, AuditRecord>()
            : ByCommand(await _history.FindAuditAsync(context.Tenant, commandIds, cancellationToken).ConfigureAwait(false));

        var changes = new List<RecordChange>();
        object? state = null;
        long version = 0;
        var i = 0;
        while (i < versions.Count)
        {
            var commandId = versions[i].CommandId;
            var before = state;
            var from = version;
            var at = versions[i].CommittedAt;
            while (i < versions.Count && versions[i].CommandId == commandId)
            {
                state = versions[i].State;
                version = versions[i].Version;
                at = versions[i].CommittedAt;
                i++;
            }

            var audit = commandId == Guid.Empty ? null : audits.GetValueOrDefault(commandId);
            changes.Add(Shown(request.IncludeFreeText, new RecordChange(
                from,
                version,
                commandId,
                audit?.CommandName,
                audit?.Actor,
                audit?.OnBehalfOf,
                request.IncludeFreeText ? audit?.Provenance.Reason : null,
                at,
                [],
                before,
                state,
                Diff(before, state))
            {
                Warnings = audit?.Warnings ?? [],
            }));
        }

        return new RecordHistory(request.Record, version, changes);
    }

    /// <summary>
    /// The account streams of a page's accounts, read in one batch, as a fold and the streams it covers; null when no
    /// module names accounts.
    /// </summary>
    private async Task<(AccountNameFold Fold, StreamId[] Streams)?> AccountNamesAsync(CommandContext context, IEnumerable<string> accounts, CancellationToken cancellationToken)
    {
        if (_catalog.AccountNames is not { } source)
        {
            return null;
        }

        var streams = AccountNameFold.Streams(source, context.Company, accounts);
        var events = streams.Count == 0
            ? []
            : await _history.ReadStreamsAsync(context.Tenant, streams.Keys, cancellationToken).ConfigureAwait(false);
        return (new AccountNameFold(_catalog, source, AccountNameFold.Histories(streams, events)), [.. streams.Keys]);
    }

    /// <summary>
    /// The cut-off of a posting's account names (ADR 0013, spec kernel-ids-audit §3, #270): its step's, as the command
    /// result and a retry have it (<see cref="AccountNameCutoff.ForStep"/>), the same for every target. A posting with
    /// events is cut off at its last event, which takes in a rename earlier in its plan (a plan appends its steps' events
    /// in step order, so that is also the last event of its step or an earlier one); one without at an earlier step's
    /// last event or what was committed before its plan, never at a later step's rename or a later plan's at the same
    /// instant. A history that cannot place the plan (a test double without
    /// <see cref="IKernelHistory.FindPlanLogPositionsAsync"/>, or the PostgreSQL kernel asked under another tenant than
    /// the plan's) gets the cut-off of a plan of this step alone: its commit time.
    /// </summary>
    private static AccountNameCutoff NameCutoff(
        AuditRecord audit, IReadOnlyList<RecordedEvent> postingEvents, IReadOnlyDictionary<Guid, PlanLogPositions> plans)
    {
        if (postingEvents.Count == 0
            && plans.GetValueOrDefault(audit.PlanId) is { } plan
            && plan.StepOf(audit.CommandId) is var step and >= 0)
        {
            return AccountNameCutoff.ForStep(plan, step);
        }

        var alone = new PlanLogPositions(
            [new PlanStepPositions(audit.CommandId, postingEvents.Count == 0 ? null : postingEvents.Min(e => e.Position), postingEvents.Count == 0 ? null : postingEvents.Max(e => e.Position))],
            null,
            audit.CommittedAt);
        return AccountNameCutoff.ForStep(alone, 0);
    }

    private static (EntryQuery Query, int? Line) Plan(ExplainTarget? target)
    {
        switch (target)
        {
            case BalanceTarget b:
                if (b.Account is null && b.Party is null)
                {
                    throw new ArgumentException("A balance needs an account, a party or both.", nameof(target));
                }

                if (b.From is { } from && b.To is { } to && from > to)
                {
                    throw new ArgumentException("The balance's From date is after its To date.", nameof(target));
                }

                if (b.WithoutCostObject && b.CostObject is not null)
                {
                    throw new ArgumentException("A balance cannot filter by both a cost object and withoutCostObject.", nameof(target));
                }

                return (new EntryQuery(Account: b.Account, Party: b.Party, From: b.From, To: b.To, Stock: b.Stock, CostObject: b.CostObject, CommandId: b.CommandId, ClosingEntries: b.ClosingEntries, WithoutCostObject: b.WithoutCostObject), null);
            case EntryTarget e:
                return (new EntryQuery(Sequence: e.Sequence), null);
            case JournalLineTarget l:
                return (new EntryQuery(Sequence: l.Sequence), l.Line);
            case DocumentTarget d:
                if (string.IsNullOrWhiteSpace(d.DocumentNo))
                {
                    throw new ArgumentException("A document target needs a document number.", nameof(target));
                }

                return (new EntryQuery(DocumentNo: d.DocumentNo), null);
            case null:
                throw new ArgumentException("An explain request needs a target.", nameof(target));
            default:
                throw new ArgumentException($"Unknown explain target {target.GetType().Name}.", nameof(target));
        }
    }

    // A command id has one audit record per tenant; take the first defensively rather than fail on a store bug.
    private static Dictionary<Guid, AuditRecord> ByCommand(IEnumerable<AuditRecord> audits) =>
        audits.GroupBy(a => a.CommandId).ToDictionary(g => g.Key, g => g.First());

    private static CommandTrace Trace(AuditRecord audit, IReadOnlyList<RecordedEvent> events, bool includeFreeText) => new(
        audit.CommandId,
        audit.CommandName,
        audit.PlanId,
        audit.Actor,
        audit.OnBehalfOf,
        audit.CommittedAt,
        includeFreeText ? audit.Provenance.Reason : null,
        includeFreeText ? audit.Provenance.Sources : WithoutLabels(audit.Provenance.Sources),
        audit.PolicyDecisions,
        audit.Reads,
        events.Select(e => new EventRef(e.Stream, e.Version, e.ContractName)).ToArray())
    {
        Warnings = audit.Warnings,
    };

    private ExplainFact[] Facts(PostedEntry entry, int line, AuditRecord audit, IReadOnlyList<RecordedEvent> events)
    {
        if (_catalog.LineExplainers.Count == 0)
        {
            return [];
        }

        var context = new LineExplainContext(entry, line, audit, events) { DescribeSlot = _catalog.DescribeSlot };
        var facts = new List<ExplainFact>();
        foreach (var explainer in _catalog.LineExplainers)
        {
            try
            {
                facts.AddRange(explainer.Explain(context) ?? []);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                throw new InvalidOperationException(
                    $"Line explainer {explainer.GetType().FullName} failed on line {line} of journal entry {entry.Sequence}: {e.Message}", e);
            }
        }

        return [.. facts];
    }

    private static SourceReference[] WithoutLabels(IReadOnlyList<SourceReference> sources) =>
        [.. sources.Select(s => s.Label is null ? s : s with { Label = null })];

    /// <summary>
    /// A change as its reader asked for it. An approval keeps the provenance of the plan it holds, and that reason and those
    /// source labels are free text like an audit record's: they too are given only when free text is asked for (ADR 0005
    /// decision 2). A field left out keeps its name, without its text (spec agent-redaction decision 6). The source ids are
    /// <see cref="SourceIds.Shown"/> for every reader, as in the activity log (decision 8, #977).
    /// </summary>
    private static RecordChange Shown(bool includeFreeText, RecordChange change)
    {
        var (before, after) = (Shown(includeFreeText, change.Before), Shown(includeFreeText, change.After));
        if (ReferenceEquals(before, change.Before) && ReferenceEquals(after, change.After))
        {
            return change;
        }

        var old = Flatten(before).ToDictionary(f => f.Field, f => f.Value, StringComparer.Ordinal);
        var now = Flatten(after).ToDictionary(f => f.Field, f => f.Value, StringComparer.Ordinal);
        return change with
        {
            Before = before,
            After = after,
            Fields = [.. change.Fields.Select(f => f with { Before = old.GetValueOrDefault(f.Field), After = now.GetValueOrDefault(f.Field) })],
        };
    }

    private static object? Shown(bool includeFreeText, object? state) =>
        state is ApprovalState { Provenance: { } given } approval
            ? approval with
            {
                Provenance = new Provenance(
                    includeFreeText ? given.Reason : null,
                    [.. given.Sources.Select(s => s with { Id = SourceIds.Shown(s.Kind, s.Id), Label = includeFreeText ? s.Label : null })])
                {
                    Vouched = given.Vouched,
                },
            }
            : state;

    private static FieldChange[] Diff(object? before, object? after)
    {
        var old = Flatten(before);
        var now = Flatten(after);
        var oldByField = old.ToDictionary(f => f.Field, f => f.Value, StringComparer.Ordinal);
        var nowByField = now.ToDictionary(f => f.Field, f => f.Value, StringComparer.Ordinal);
        var fields = now.Select(f => f.Field).Concat(old.Select(f => f.Field).Where(f => !nowByField.ContainsKey(f)));
        return fields
            .Select(f => new FieldChange(f, oldByField.GetValueOrDefault(f), nowByField.GetValueOrDefault(f)))
            .Where(c => !string.Equals(c.Before, c.After, StringComparison.Ordinal))
            .ToArray();
    }

    private static List<(string Field, string? Value)> Flatten(object? state)
    {
        var fields = new List<(string, string?)>();
        if (state is not null)
        {
            // Canonical JSON, so an equal value written with another scale (14.0, 14.00) is no change.
            Flatten(JsonSerializer.SerializeToElement(state, state.GetType(), KernelJson.CanonicalOptions), string.Empty, fields);
        }

        return fields;
    }

    private static void Flatten(JsonElement element, string path, List<(string, string?)> into)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    Flatten(property.Value, path.Length == 0 ? property.Name : path + "." + property.Name, into);
                }

                break;
            case JsonValueKind.Null or JsonValueKind.Undefined:
                into.Add((path, null));
                break;
            case JsonValueKind.String:
                into.Add((path, element.GetString()));
                break;
            default:
                into.Add((path, element.GetRawText()));
                break;
        }
    }
}
