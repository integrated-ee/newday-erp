namespace NewDay.Kernel;

/// <summary>
/// Read access to committed current state: master-data records, event-stream projections and
/// synchronous projection rows (everything a handler reads with <see cref="IReadContext.Get{TState}"/>).
/// Record reads, list queries and lookups read it; handlers never do (they read through their
/// <see cref="IReadContext"/>, which records the read set). Read-only; reads see committed data only.
/// </summary>
public interface IStateStore
{
    /// <summary>The committed state of one stream or record, or null when it has none.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="stream">The stream or record.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task<StateRow?> GetStateAsync(TenantId tenant, StreamId stream, CancellationToken cancellationToken = default);

    /// <summary>
    /// A page of the streams (or records) of one category whose key starts with <paramref name="keyPrefix"/>,
    /// in ordinal key order, each with its committed state. Streams without a state are left out.
    /// </summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="category">The category, e.g. <c>sales.customer</c>.</param>
    /// <param name="keyPrefix">Only keys starting with this text (ordinal); empty for every key, e.g. <c>{company}:</c> for one company.</param>
    /// <param name="after">Only keys after this one (ordinal); null for the first page.</param>
    /// <param name="limit">The most rows to return; at least 1.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="limit"/> is below 1.</exception>
    Task<IReadOnlyList<StateRow>> ListStatesAsync(TenantId tenant, string category, string keyPrefix, string? after, int limit, CancellationToken cancellationToken = default);

    /// <summary>
    /// One page of a list index partition (<c>IModuleBuilder.ListIndex</c>), in sort-key order (then
    /// stream key), each row with its committed state. Reads only the rows of the page (docs/specs/paged-read-models.md
    /// L4, L10): lists and lookups read through it instead of whole categories.
    /// </summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="read">The index, partition, direction, prefix, cursor and limit.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="ArgumentOutOfRangeException">The limit is below 1.</exception>
    /// <exception cref="InvalidOperationException">No list index has this name.</exception>
    Task<IReadOnlyList<ListIndexRow>> ListIndexAsync(TenantId tenant, ListIndexRead read, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This state store has no list indexes.");

    /// <summary>
    /// The last committed sequence of a company's number series: the <c>LastSequence</c> it was defined with plus one per
    /// committed draw; simulated draws never count. Null when the company has no series with this code. What the setup
    /// list of number series shows as the last and next number (docs/specs/ui-polish.md U46).
    /// </summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company.</param>
    /// <param name="series">The series code, e.g. <c>SI</c>.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task<long?> LastNumberAsync(TenantId tenant, CompanyId company, string series, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This state store has no number series.");
}

/// <summary>
/// A query refuses its request (e.g. a filter that needs another filter): the read surface answers 400 with
/// <see cref="Error"/>. Thrown by a query's read, never by handlers.
/// </summary>
public sealed class QueryRefusedException : Exception
{
    /// <summary>Creates the exception.</summary>
    public QueryRefusedException()
        : this(new TypedError("query.refused", "The query refused the request."))
    {
    }

    /// <summary>Creates the exception.</summary>
    /// <param name="message">The message.</param>
    public QueryRefusedException(string message)
        : this(new TypedError("query.refused", message))
    {
    }

    /// <summary>Creates the exception.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause.</param>
    public QueryRefusedException(string message, Exception innerException)
        : base(message, innerException) => Error = new TypedError("query.refused", message);

    /// <summary>Creates the exception for a typed error.</summary>
    /// <param name="error">The refusal.</param>
    public QueryRefusedException(TypedError error)
        : base(error?.Message) => Error = error ?? throw new ArgumentNullException(nameof(error));

    /// <summary>The refusal.</summary>
    public TypedError Error { get; }
}

/// <summary>
/// A read found more rows than its in-memory cap (<see cref="ReadScope.AllStatesAsync"/>). The read surface
/// answers it with a typed error instead of a list with rows silently missing.
/// </summary>
public sealed class ReadLimitExceededException : Exception
{
    /// <summary>Creates the exception.</summary>
    public ReadLimitExceededException()
        : this("unknown", 0)
    {
    }

    /// <summary>Creates the exception.</summary>
    /// <param name="message">The message.</param>
    public ReadLimitExceededException(string message)
        : base(message)
    {
        Category = "unknown";
    }

    /// <summary>Creates the exception.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause.</param>
    public ReadLimitExceededException(string message, Exception innerException)
        : base(message, innerException)
    {
        Category = "unknown";
    }

    /// <summary>Creates the exception for <paramref name="category"/> and its cap.</summary>
    /// <param name="category">The category read.</param>
    /// <param name="max">The cap.</param>
    public ReadLimitExceededException(string category, int max)
        : base(FormattableString.Invariant($"{category} has more than {max} rows for this company; this read cannot list them all yet."))
    {
        Category = category;
        Max = max;
    }

    /// <summary>The category read.</summary>
    public string Category { get; }

    /// <summary>The cap.</summary>
    public int Max { get; }
}

/// <summary>A stream's or record's committed state.</summary>
/// <param name="Stream">The stream or record.</param>
/// <param name="Version">Its version: events folded for a stream, saves for a record.</param>
/// <param name="State">The state, of the type registered for the category.</param>
public sealed record StateRow(StreamId Stream, long Version, object State);

/// <summary>
/// What a read (record read, query, lookup) works on: the caller's tenant and company and the kernel's
/// read stores. A read of a company-scoped definition must only return data of <see cref="Company"/>.
/// </summary>
/// <param name="Tenant">The caller's tenant.</param>
/// <param name="Company">The caller's company; empty for a tenant-wide read.</param>
/// <param name="State">Committed current state.</param>
/// <param name="ReadModels">Asynchronous read models, caught up to the last commit before each read.</param>
/// <param name="Explain">The kernel's explain service, for balances and entries of the company's ledger.</param>
public sealed record ReadScope(TenantId Tenant, CompanyId Company, IStateStore State, IReadModelStore ReadModels, IExplainService Explain)
{
    /// <summary>The key prefix of the company's streams: the company id in "D" format and a colon.</summary>
    public string CompanyPrefix => Company.Value.ToString("D") + ":";

    /// <summary>
    /// Today's date for reads that run "as of today" (e.g. an account's balance): the date at the host clock's instant in
    /// the company's time zone (<see cref="CompanyTime.Today"/>; the UTC date without one, and for tenant-wide reads). The
    /// host sets it per read (spec company-time-zone Z18–Z20); the default is the system clock's UTC date.
    /// </summary>
    public DateOnly Today { get; init; } = DateOnly.FromDateTime(TimeProvider.System.GetUtcNow().UtcDateTime);

    /// <summary>
    /// Who reads: the caller's actor, or null for an in-process read. A read that shows free text from outside (a reason,
    /// a source label) shows it to a person only (design rule 7; spec provenance-and-activity-log PV71).
    /// </summary>
    public Actor? Reader { get; init; }

    /// <summary>
    /// True when the reader sees untrusted text (a person, not over MCP; spec docs/specs/agent-redaction.md decision 1).
    /// False by default, so a scope built without it is a redacted reader's (decision 13).
    /// </summary>
    public bool SeesUntrustedText { get; init; }

    /// <summary>The company's IANA time zone for the read's dates (spec company-time-zone), or null for UTC.</summary>
    public string? TimeZone { get; init; }

    /// <summary>
    /// Opens read-side rule sessions over this scope's committed state (docs/specs/rule-bindings.md §3); null means
    /// built-in plus refinements and no bindings.
    /// </summary>
    public IReadSideRules? Rules { get; init; }

    /// <summary>
    /// Reads over committed state through the module catalog (provider slots), for a read that must ask a slot (e.g. the
    /// inventory setup warnings); null where the host has none. The read endpoints set it from the kernel.
    /// </summary>
    public ICommittedReads? Committed { get; init; }

    /// <summary>
    /// The company's collation for lists sorted in memory (docs/specs/list-usability-2.md section 7): what
    /// <see cref="TextCollations.Company"/> answers for <see cref="Company"/>. The read endpoints set it per read; null where
    /// nobody did (an in-process read), and <see cref="CollationAsync"/> then asks the slot.
    /// </summary>
    public TextCollation? Collation { get; init; }

    /// <summary>
    /// The company's collation: <see cref="Collation"/> when set, else the answer of <see cref="TextCollations.Company"/>
    /// over committed state (<see cref="Committed"/>), else <see cref="TextCollation.Invariant"/> (no reads to ask with, or
    /// a tenant-wide read). A list that sorts names in memory sorts them by it, so it orders them as an index would.
    /// </summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    public async Task<TextCollation> CollationAsync(CancellationToken cancellationToken = default)
    {
        if (Collation is { } known)
        {
            return known;
        }

        if (Company.Value == Guid.Empty || (Committed ?? ReadModels as ICommittedReads ?? State as ICommittedReads) is not { } committed)
        {
            return TextCollation.Invariant;
        }

        var context = new CommandContext(Tenant, Company, new Actor("read", ActorKind.System));
        return await committed.ReadCommittedAsync(
            context,
            reads => reads.Provide(TextCollations.Company, new CompanyCollationRequest(Company)) ?? TextCollation.Invariant,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The host's services, for a read that needs a platform store besides state (e.g. whether the company holds a stored
    /// file); null for an in-process read.
    /// </summary>
    public IServiceProvider? Services { get; init; }

    /// <summary>
    /// Every state of a category whose key starts with <paramref name="keyPrefix"/>, read in pages, in key
    /// order; at most <paramref name="max"/> rows (the rest are not read). Lists use
    /// <see cref="AllStatesWithinCapAsync"/>, which refuses rather than drops rows.
    /// </summary>
    /// <param name="category">The category.</param>
    /// <param name="keyPrefix">The key prefix, e.g. <see cref="CompanyPrefix"/>.</param>
    /// <param name="max">The most rows to read.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public async Task<IReadOnlyList<StateRow>> AllStatesAsync(string category, string keyPrefix, int max, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(category);
        ArgumentNullException.ThrowIfNull(keyPrefix);
        ArgumentOutOfRangeException.ThrowIfNegative(max);
        var rows = new List<StateRow>();
        string? after = null;

        while (rows.Count < max)
        {
            var request = Math.Min(PageSize, max - rows.Count);
            var page = await State.ListStatesAsync(Tenant, category, keyPrefix, after, request, cancellationToken).ConfigureAwait(false);
            rows.AddRange(page);
            if (page.Count < request)
            {
                break;
            }

            after = page[^1].Stream.Key;
        }

        return rows;
    }

    /// <summary>
    /// Like <see cref="AllStatesAsync"/>, but more than <paramref name="max"/> rows is an error, never a silently
    /// shorter list (slice-1-hardening review M3): the read surface answers it with <c>read.too-many-rows</c>.
    /// </summary>
    /// <param name="category">The category.</param>
    /// <param name="keyPrefix">The key prefix, e.g. <see cref="CompanyPrefix"/>.</param>
    /// <param name="max">The most rows a read may hold in memory.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="ReadLimitExceededException">The category has more than <paramref name="max"/> rows under the prefix.</exception>
    public async Task<IReadOnlyList<StateRow>> AllStatesWithinCapAsync(string category, string keyPrefix, int max, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(max);

        // One row past the cap tells "exactly max" from "more than max".
        var rows = await AllStatesAsync(category, keyPrefix, max + 1, cancellationToken).ConfigureAwait(false);
        return rows.Count > max ? throw new ReadLimitExceededException(category, max) : rows;
    }

    /// <summary>The balance of a party in the company's ledger (every account, primary ledger, debit positive); 0 when it has no lines.</summary>
    /// <param name="party">The party, e.g. <c>customer:{id}</c>.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public async Task<decimal> BalanceAsync(PartyRef party, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(party);
        var context = new CommandContext(Tenant, Company, new Actor("read", ActorKind.System));
        var explanation = await Explain.ExplainAsync(context, new ExplainRequest(new BalanceTarget(Party: party), MaxEntries: 1) { NameAccounts = false }, cancellationToken).ConfigureAwait(false);
        return explanation?.Amount ?? 0m;
    }

    /// <summary>
    /// The balances of several parties in the company's ledger (every account, primary ledger, debit positive), in one
    /// read: what a list shows for a page of rows, the same figure as <see cref="BalanceAsync"/> on each record.
    /// </summary>
    /// <param name="parties">The parties; each gets an entry, 0 when it has no lines.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public Task<IReadOnlyDictionary<PartyRef, decimal>> BalancesAsync(IReadOnlyCollection<PartyRef> parties, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(parties);
        var context = new CommandContext(Tenant, Company, new Actor("read", ActorKind.System));
        return Explain.PartyBalancesAsync(context, parties, cancellationToken);
    }

    /// <summary>
    /// The balances of several G/L accounts in the company's ledger (primary ledger, debit positive), in one read: what
    /// the chart of accounts shows for a page of rows, the same figure as explaining each account's balance.
    /// </summary>
    /// <param name="accounts">The account numbers; each gets an entry, 0 when it has no lines.</param>
    /// <param name="asOf">The last posting date included, or null for every line.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public Task<IReadOnlyDictionary<string, decimal>> AccountBalancesAsync(IReadOnlyCollection<string> accounts, DateOnly? asOf = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        return Explain.AccountBalancesAsync(ReadContext, accounts, asOf, cancellationToken);
    }

    /// <summary>One page of the journal lines on a G/L account of the company, newest posting first (see <see cref="IExplainService.AccountLinesAsync"/>).</summary>
    /// <param name="account">The account number.</param>
    /// <param name="limit">The most lines; at least 1.</param>
    /// <param name="after">The last line of the previous page, or null for the first page.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public Task<IReadOnlyList<AccountLine>> AccountLinesAsync(string account, int limit, AccountLineCursor? after = null, CancellationToken cancellationToken = default) =>
        Explain.AccountLinesAsync(ReadContext, account, limit, after, cancellationToken);

    private CommandContext ReadContext => new(Tenant, Company, new Actor("read", ActorKind.System));

    private const int PageSize = 500;
}

/// <summary>Whether a read definition is answered per company or for the whole tenant.</summary>
public enum ReadScopeKind
{
    /// <summary>Per company: the caller names a company it may read in, and only that company's data is returned.</summary>
    Company,

    /// <summary>Tenant-wide (e.g. the company list); never served by <c>/queries</c>.</summary>
    Tenant,
}

/// <summary>A reference to another record in a record view or a row: its id and a display label, e.g. <c>{ id, label: "Põhja Puit OÜ" }</c>.</summary>
/// <param name="Id">The referenced record's id (as its record read takes it).</param>
/// <param name="Label">What to show.</param>
public sealed record RecordRef(string Id, [AgentVisible("built by module code from visible members only (agent-redaction decision 8); AR100 sweeps every label")] string Label);

/// <summary>One record as its read returns it: the record's stream (its history), version and values.</summary>
/// <param name="Stream">The stream or record whose history is the record's history.</param>
/// <param name="Version">The current version.</param>
/// <param name="Values">The values: an instance of the definition's view type.</param>
/// <param name="Streams">All streams composing a multi-stream record (e.g. BOM alternatives, #528); null for single-stream records.</param>
public sealed record RecordSnapshot(StreamId Stream, long Version, object Values, IReadOnlyList<StreamId>? Streams = null);

/// <summary>A list of other records shown on a record: rows of <see cref="Query"/> whose filter <see cref="Filter"/> equals the record's id.</summary>
/// <param name="Id">Stable id of the list on the record.</param>
/// <param name="Query">The query's name.</param>
/// <param name="Filter">The query filter that receives the record's id.</param>
/// <param name="Labels">The list's title per language (at least <c>en</c>).</param>
/// <param name="Columns">The columns to show, in order; null for every visible column.</param>
public sealed record RelatedList(string Id, string Query, string Filter, IReadOnlyDictionary<string, string> Labels, IReadOnlyList<string>? Columns = null);

/// <summary>
/// A command offered on a record, prefilled from it. A prefill value is <c>$self</c> (a reference to the
/// record), <c>$today</c>, <c>$version</c> (the record version on screen), <c>$historyVersion</c> (on
/// <see cref="RecordReadDefinition.Restore"/> only: the History row's version), <c>=text</c> (the literal text after
/// the equals sign, e.g. <c>=sales-invoice</c> for a command that needs the record's kind), or the name of one of the
/// record's fields.
/// </summary>
/// <param name="Command">The command's contract name.</param>
/// <param name="Prefill">Command field name to source.</param>
/// <param name="Labels">The button's label per language, or null for the command's label.</param>
/// <param name="WhenField">Offered only when this field of the record equals <paramref name="WhenEquals"/>; null always.</param>
/// <param name="WhenEquals">The value <paramref name="WhenField"/> must have.</param>
/// <param name="UnlessField">Not offered while this field of the record has a value (e.g. "Create invoice" once the invoice exists); null never hides it.</param>
/// <param name="WhenPresentField">
/// Offered only while this field of the record has a value (e.g. "Send e-invoice" only on a credit memo of an invoice in
/// New Day); null never hides it.
/// </param>
/// <param name="Each">
/// One plan of <paramref name="Command"/> per row of a list read (docs/specs/operations-web.md "Each"), e.g. <i>Activate
/// all</i>; null for a single command.
/// </param>
public sealed record RecordAction(
    string Command,
    IReadOnlyDictionary<string, string> Prefill,
    IReadOnlyDictionary<string, string>? Labels = null,
    string? WhenField = null,
    string? WhenEquals = null,
    string? UnlessField = null,
    string? WhenPresentField = null,
    RecordActionEach? Each = null)
{
    /// <summary>
    /// True when the action's command refuses every non-person: required on an action whose prefill reads an untrusted
    /// member, and left out of a redacted reader's metadata (spec docs/specs/agent-redaction.md decision 7).
    /// </summary>
    public bool PersonOnly { get; init; }
}

/// <summary>
/// A record action that runs one plan of its command per row of a list (docs/specs/operations-web.md "Each"): the web reads
/// every page of <paramref name="Query"/> with <paramref name="Filters"/>, asks <paramref name="Asked"/> once, and builds
/// one step per row, simulated before it executes. UI metadata: <c>actions[].each: { query, filters, rowPrefill, asked }</c>.
/// </summary>
/// <param name="Query">The list read.</param>
/// <param name="Filters">Its filter values; <c>$self</c> is the record's id.</param>
/// <param name="RowPrefill">Command field to source: <c>$row.{member}</c>, or a record source as <see cref="RecordAction.Prefill"/>.</param>
/// <param name="Asked">Command fields asked once before the plan is built (a date defaults to today).</param>
public sealed record RecordActionEach(
    string Query,
    IReadOnlyDictionary<string, string> Filters,
    IReadOnlyDictionary<string, string> RowPrefill,
    IReadOnlyList<string> Asked);

/// <summary>
/// A file a record offers to download (docs/specs/bank-web.md BW51): the web app GETs <see cref="Route"/> with the token and
/// company and saves the bytes under the server's file name. UI metadata: <c>downloads: [{ id, route, label, hideWhen? }]</c>.
/// </summary>
/// <param name="Id">Stable id of the download on the record.</param>
/// <param name="Route">The server route; <c>{id}</c> is replaced by the record's id, URL-encoded.</param>
/// <param name="Labels">The button's label per language (at least <c>en</c>).</param>
/// <param name="UnlessField">Hidden while this field of the record equals <paramref name="UnlessEquals"/>; null always shown.</param>
/// <param name="UnlessEquals">The value that hides it.</param>
public sealed record RecordDownload(string Id, string Route, IReadOnlyDictionary<string, string> Labels, string? UnlessField = null, string? UnlessEquals = null);

/// <summary>
/// A record type served by <c>GET /records/{entity}/{id}</c>: how to read one record of the caller's
/// company and what the UI shows for it. Its fields, labels and hints are generated from the view type
/// (<see cref="LabelAttribute"/>, <see cref="ReferenceAttribute"/>, <see cref="MoneyAttribute"/>, …), so
/// the metadata is never written twice. Register with <see cref="IModuleBuilder.RecordRead"/>.
/// </summary>
public sealed record RecordReadDefinition
{
    private RecordReadDefinition(string entity, string category, Type viewType, Func<ReadScope, string, CancellationToken, Task<RecordSnapshot?>> read)
    {
        Entity = entity;
        Category = category;
        ViewType = viewType;
        Read = read;
    }

    /// <summary>The entity name used in routes and lookups, e.g. <c>customer</c>, <c>sales-invoice</c>.</summary>
    public string Entity { get; }

    /// <summary>The stream category of the record, e.g. <c>sales.customer</c>: its history, and events on such streams lead to it.</summary>
    public string Category { get; }

    /// <summary>The view type: one instance per record, its public properties are the fields.</summary>
    public Type ViewType { get; }

    /// <summary>Reads one record of the scope's company by id; null when there is none there.</summary>
    public Func<ReadScope, string, CancellationToken, Task<RecordSnapshot?>> Read { get; }

    /// <summary>
    /// Finds the stream of one record of the scope's company by id from state rows alone, never running
    /// <see cref="Read"/> (#745; the one exception is a type that falls back with <see cref="LocatedByRead"/>): the stream
    /// <c>Read(scope, id)?.Stream</c> names, or null when the read finds no record.
    /// Null (the default): the record's id is its stream key without the company prefix, as <see cref="RecordLink.Of"/>
    /// maps a stream back to an id; the probe reads the state row of each such key under the scope's company prefix in
    /// <see cref="Category"/> (the id itself, then the id escaped as a URI data string; for a type that says
    /// <see cref="GuidIds"/>, an id that parses as a GUID only in "D" format), at most two single rows, and scans nothing.
    /// A type whose read maps ids otherwise (normalises them, unescapes them, or composes several streams) declares its
    /// own, usually with <see cref="LocateRows"/>; a type that cannot always answer from state rows falls back to its full
    /// read with <see cref="LocatedByRead"/>.
    /// </summary>
    public Func<ReadScope, string, CancellationToken, Task<StreamId?>>? Locate { get; init; }

    /// <summary>
    /// True when the type's read takes any spelling of a GUID id (it parses the id and keys the record by the GUID in "D"
    /// format), so the key-form probe tries the GUID in "D" format too (#745 review M1). False (the default): the probe
    /// never normalises a GUID-shaped id; a read that keys free-form ids as sent (e.g. <c>planning-proposal-set</c>, partner
    /// records) finds an upper-case spelling of a lower-case id nowhere, and neither does the probe.
    /// </summary>
    public bool GuidIds { get; init; }

    /// <summary>
    /// Whether one record of the scope's company exists and which stream it is, read from its state row only (#745): what a
    /// provenance source or the activity log's record filter needs, without the work a full <see cref="Read"/> may do
    /// (committed reads, provider slots). Same answer as <c>Read(scope, id)?.Stream</c>; another company's or tenant's
    /// record is not found. Runs <see cref="Locate"/> when the type declares one, else the key-form probe described there;
    /// only a type declared with <see cref="LocatedByRead"/> may run its read.
    /// </summary>
    /// <param name="scope">The caller's company read scope.</param>
    /// <param name="id">The record's id, as <see cref="Read"/> takes it.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The record's stream, or null when the scope's company has no such record.</returns>
    public Task<StreamId?> LocateAsync(ReadScope scope, string id, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(id);
        return Locate is { } locate ? locate(scope, id, cancellationToken) : LocateByKeyAsync(scope, id, cancellationToken);
    }

    /// <summary>
    /// This record type with a <see cref="Locate"/> that falls back to the full <see cref="Read"/>: the explicit exception
    /// for a type whose existence cannot always be told from state rows (#745). The probe runs <paramref name="first"/>
    /// (a state-row probe, e.g. <see cref="LocateRows"/>) when given and returns what it locates; otherwise (or when it
    /// locates nothing) it runs the read and returns its snapshot's stream, so that existence check costs a full read, as
    /// it did before the probe. A read that fails for a reason of its own means "not located": null. A fault of the platform
    /// (<see cref="PlatformFaults"/>: a database that is away, a lost key, a cancellation) comes out, since nobody could look (#1062). Prefer <see cref="LocateRows"/> or a declared <see cref="Locate"/>.
    /// </summary>
    /// <param name="first">A state-row probe tried before the read; null to always run the read.</param>
    /// <returns>A copy of this definition whose probe ends in its read.</returns>
    public RecordReadDefinition LocatedByRead(Func<ReadScope, string, CancellationToken, Task<StreamId?>>? first = null)
    {
        var read = Read;
        return this with
        {
            Locate = async (scope, id, ct) =>
            {
                if (first is not null && await first(scope, id, ct).ConfigureAwait(false) is { } located)
                {
                    return located;
                }

                try
                {
                    return (await read(scope, id, ct).ConfigureAwait(false))?.Stream;
                }
#pragma warning disable CA1031 // A read that fails for its own reason shows nothing exists: "not located", as provenance sources always treated it.
                catch (Exception e) when (!PlatformFaults.Is(e))
#pragma warning restore CA1031
                {
                    return null;
                }
            },
        };
    }

    /// <summary>
    /// A <see cref="Locate"/> that reads the state row of each candidate stream in order and returns the first that has a
    /// state (and, when <paramref name="exists"/> is given, whose state it accepts); null when none does (#745). For a
    /// type whose read computes its stream from the id: the candidates are the streams the read would look at, in the
    /// order it looks.
    /// </summary>
    /// <param name="candidates">The streams the read would find the record at for this scope and id; empty for none.</param>
    /// <param name="exists">Whether a found state (with the id asked) is the record, as the read decides; null accepts any state.</param>
    /// <returns>The probe.</returns>
    public static Func<ReadScope, string, CancellationToken, Task<StreamId?>> LocateRows(
        Func<ReadScope, string, IEnumerable<StreamId>> candidates,
        Func<string, object, bool>? exists = null)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        return async (scope, id, ct) =>
        {
            foreach (var stream in candidates(scope, id))
            {
                if (await scope.State.GetStateAsync(scope.Tenant, stream, ct).ConfigureAwait(false) is { State: { } state }
                    && (exists is null || exists(id, state)))
                {
                    return stream;
                }
            }

            return null;
        };
    }

    /// <summary>The default probe: the state row of each key form of the id under the scope's company prefix.</summary>
    private async Task<StreamId?> LocateByKeyAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        foreach (var key in KeyForms(id))
        {
            var stream = StreamId.For(Category, scope.CompanyPrefix + key);
            if (await scope.State.GetStateAsync(scope.Tenant, stream, cancellationToken).ConfigureAwait(false) is { State: not null })
            {
                return stream;
            }
        }

        return null;
    }

    /// <summary>
    /// The stream key forms (without the company prefix) a record's id may have, at most two: for a type that says
    /// <see cref="GuidIds"/> and an id that parses as a GUID, only the GUID in "D" form (how its read keys it); otherwise
    /// the id as sent and its URI-escaped form (how numbers with reserved characters are keyed). A GUID-shaped id of any
    /// other type is never normalised: its read keys it as sent. A form holding '/' is no stream key and is left out.
    /// </summary>
    private IEnumerable<string> KeyForms(string id)
    {
        if (GuidIds && Guid.TryParse(id, out var guid))
        {
            yield return guid.ToString("D");
            yield break;
        }

        if (!id.Contains('/', StringComparison.Ordinal))
        {
            yield return id;
        }

        // The escaped form never holds '/' (it is escaped as %2F).
        var escaped = Uri.EscapeDataString(id);
        if (!string.Equals(escaped, id, StringComparison.Ordinal))
        {
            yield return escaped;
        }
    }

    /// <summary>The field shown as the title (camelCase name).</summary>
    public string TitleField { get; init; } = "name";

    /// <summary>The field holding the document number, or null.</summary>
    public string? NumberField { get; init; }

    /// <summary>The field shown as a status tag, or null.</summary>
    public string? StatusField { get; init; }

    /// <summary>True to show the History tab.</summary>
    public bool History { get; init; } = true;

    /// <summary>True to show the document's journal entries (explain of the number field).</summary>
    public bool Journal { get; init; }

    /// <summary>Lists of related records.</summary>
    public IReadOnlyList<RelatedList> Related { get; init; } = [];

    /// <summary>
    /// The document type whose rendered PDF the record shows (e.g. <c>sales-invoice</c>; <c>document</c> in the UI
    /// metadata), or null for a record that is not a rendered document. The record's id is the document number.
    /// </summary>
    public string? DocumentType { get; init; }

    /// <summary>True to show the record's attachments (<c>attachments</c> in the UI metadata).</summary>
    public bool Attachments { get; init; }

    /// <summary>Commands offered on the record.</summary>
    public IReadOnlyList<RecordAction> Actions { get; init; } = [];

    /// <summary>
    /// The command that sets the record back to an earlier version, offered on each History row but the
    /// current one ("Restore this version"); its prefill may use <c>$historyVersion</c>. Null: the record
    /// type cannot be restored (posted documents are corrected by reversal, design rule 4).
    /// </summary>
    public RecordAction? Restore { get; init; }

    /// <summary>Files the record offers to download, e.g. a payment file's pain.001 (docs/specs/bank-web.md BW51); empty for none.</summary>
    public IReadOnlyList<RecordDownload> Downloads { get; init; } = [];

    /// <summary>For partner-manifest records (#552): declared localized labels when <see cref="ViewType"/> is dynamic JSON; null for CLR view records.</summary>
    public IReadOnlyDictionary<string, string>? PartnerLabels { get; init; }

    /// <summary>For partner-manifest records (#552): declared field definitions when <see cref="ViewType"/> is dynamic JSON; null for CLR view records.</summary>
    public IReadOnlyList<PartnerFieldDefinition>? PartnerFields { get; init; }

    /// <summary>Named, localized field sections added on the generated record view (#553); empty for default flat layout.</summary>
    public IReadOnlyList<RecordSection> Sections { get; init; } = [];

    /// <summary>Preferred field order on the generated record view (#553); empty for default declaration order.</summary>
    public IReadOnlyList<string> FieldOrder { get; init; } = [];

    /// <summary>Display fields hidden on the generated record view (#553); never hides title, number or status fields.</summary>
    public IReadOnlyList<string> HiddenFields { get; init; } = [];

    /// <summary>Creates a record read.</summary>
    /// <typeparam name="TView">The view type.</typeparam>
    /// <param name="entity">The entity name: lowercase letters, digits and '-'.</param>
    /// <param name="category">The stream category of the record.</param>
    /// <param name="read">Reads one record of the scope's company by id; null when there is none.</param>
    /// <exception cref="ArgumentException">The entity name is malformed.</exception>
    public static RecordReadDefinition For<TView>(string entity, string category, Func<ReadScope, string, CancellationToken, Task<RecordSnapshot?>> read)
        where TView : class
    {
        ReadNames.CheckEntity(entity, nameof(entity));
        ArgumentException.ThrowIfNullOrWhiteSpace(category);
        ArgumentNullException.ThrowIfNull(read);
        return new RecordReadDefinition(entity, category, typeof(TView), read);
    }

    /// <summary>Creates a dynamic schema-driven record read for a WebAssembly partner module (#552).</summary>
    /// <param name="entity">The entity name.</param>
    /// <param name="category">The record stream category.</param>
    /// <param name="labels">Localized display labels.</param>
    /// <param name="fields">Declared record fields.</param>
    /// <param name="read">Reads one record of the scope's company by id; null when absent.</param>
    public static RecordReadDefinition ForPartner(
        string entity,
        string category,
        IReadOnlyDictionary<string, string> labels,
        IReadOnlyList<PartnerFieldDefinition> fields,
        Func<ReadScope, string, CancellationToken, Task<RecordSnapshot?>> read)
    {
        ReadNames.CheckEntity(entity, nameof(entity));
        ArgumentException.ThrowIfNullOrWhiteSpace(category);
        ArgumentNullException.ThrowIfNull(labels);
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(read);
        return new RecordReadDefinition(entity, category, typeof(System.Text.Json.Nodes.JsonObject), read)
        {
            PartnerLabels = labels,
            PartnerFields = fields,
        };
    }
}

/// <summary>A query request: equality filters (by filter name), the cursor of the previous page and the page size.</summary>
/// <param name="Filters">Filter name to value; only names the definition declares (<see cref="FilterAttribute"/>).</param>
/// <param name="After">The cursor of the previous page (<see cref="QueryPage.Next"/>), or null.</param>
/// <param name="Limit">The most rows, 1 to <see cref="QueryDefinition.MaxLimit"/>.</param>
public sealed record QueryRequest(IReadOnlyDictionary<string, string> Filters, string? After, int Limit)
{
    private static readonly IReadOnlyDictionary<string, QueryRange> NoRanges = new Dictionary<string, QueryRange>(StringComparer.Ordinal);

    /// <summary>
    /// The search text (<c>?q=</c>), trimmed; null or empty for no search. A row matches when the text from a word start of
    /// one of its <see cref="SearchableAttribute"/> members starts with it, case-insensitive, as lookups match
    /// (docs/specs/slice-4/list-usability.md LU10-LU13).
    /// </summary>
    public string? Search { get; init; }

    /// <summary>The order (<c>?sort=</c>), or null for the query's <see cref="QueryDefinition.DefaultSort"/> (LU20-LU26).</summary>
    public QuerySort? Sort { get; init; }

    /// <summary>The date ranges by <see cref="RangeFilterAttribute"/> member name (<c>?{field}From=&amp;{field}To=</c>), both ends inclusive (LU32, LU33).</summary>
    public IReadOnlyDictionary<string, QueryRange> Ranges { get; init; } = NoRanges;

    /// <summary>
    /// The amount ranges by <see cref="RangeFilterAttribute"/> <c>decimal</c> member name (<c>?{field}From=-12.40&amp;{field}To=0</c>),
    /// both ends inclusive (docs/specs/bank-web.md, open question 6).
    /// </summary>
    public IReadOnlyDictionary<string, QueryAmountRange> AmountRanges { get; init; } = new Dictionary<string, QueryAmountRange>(StringComparer.Ordinal);

    /// <summary>
    /// True when the reader sees untrusted text (spec docs/specs/agent-redaction.md decision 7); false by default, so a
    /// request built without it searches as a redacted reader.
    /// </summary>
    public bool SeesUntrustedText { get; init; }

    /// <summary>The value for a search over an untrusted member: the value for a reader that sees untrusted text, otherwise null.</summary>
    /// <param name="value">The untrusted member's value.</param>
    public string? Visible(string? value) => SeesUntrustedText ? value : null;
}

/// <summary>An amount range filter: both ends inclusive, either left out (docs/specs/bank-web.md).</summary>
/// <param name="From">The smallest amount, or null.</param>
/// <param name="To">The greatest amount, or null.</param>
public sealed record QueryAmountRange(decimal? From, decimal? To);

/// <summary>
/// The order of a list read: one <see cref="SortableAttribute"/> column, ascending or descending; ties by the document
/// number (or id) in the same direction, so a descending sort is exactly the reverse of the ascending one
/// (docs/specs/slice-4/list-usability.md LU2, LU21).
/// </summary>
/// <param name="Field">The column's camelCase name.</param>
/// <param name="Descending">True for the greatest first.</param>
public sealed record QuerySort(string Field, bool Descending)
{
    /// <summary>Reads the <c>sort</c> parameter: <c>name</c> ascending, <c>-name</c> descending.</summary>
    /// <param name="text">The parameter's text.</param>
    /// <exception cref="FormatException">Not a field name with an optional leading <c>-</c>.</exception>
    public static QuerySort Parse(string text)
    {
        if (text is null || !ReadNames.IsSort(text))
        {
            throw new FormatException($"'{text}' is not a sort: a column name, with a leading '-' for descending.");
        }

        return text[0] == '-' ? new QuerySort(text[1..], true) : new QuerySort(text, false);
    }

    /// <summary>The <c>sort</c> parameter's text: <c>name</c> or <c>-name</c>.</summary>
    public string ToParameter() => Descending ? "-" + Field : Field;
}

/// <summary>A date range filter: both ends inclusive, either left out (docs/specs/slice-4/list-usability.md LU32).</summary>
/// <param name="From">The first day, or null.</param>
/// <param name="To">The last day, or null.</param>
public sealed record QueryRange(DateOnly? From, DateOnly? To);

/// <summary>Which way a <see cref="SortableAttribute"/> column orders a query that names no sort.</summary>
public enum SortOrder
{
    /// <summary>Not the query's default order.</summary>
    None,

    /// <summary>The default order, smallest first.</summary>
    Ascending,

    /// <summary>The default order, greatest first (documents newest first).</summary>
    Descending,
}

/// <summary>A page of query rows.</summary>
/// <param name="Rows">The rows: instances of the definition's row type.</param>
/// <param name="Next">The cursor of the next page, or null when this is the last page.</param>
/// <param name="Summary">Optional query-level summary returned alongside the page (e.g. WIP account balance vs referenced WIP, #538).</param>
public sealed record QueryPage(IReadOnlyList<object> Rows, string? Next, object? Summary = null);

/// <summary>
/// A list query served by <c>GET /queries/{name}</c>: rows of one entity with equality filters and
/// keyset paging. Columns, labels and filters are generated from the row type; a property marked
/// <see cref="FilterAttribute"/> is a filter. Register with <see cref="IModuleBuilder.Query"/>.
/// </summary>
public sealed class QueryDefinition
{
    /// <summary>The default page size.</summary>
    public const int DefaultLimit = 100;

    /// <summary>The largest page size.</summary>
    public const int MaxLimit = 500;

    private QueryDefinition(string name, string entity, Type rowType, Func<ReadScope, QueryRequest, CancellationToken, Task<QueryPage>> read)
    {
        Name = name;
        Entity = entity;
        RowType = rowType;
        Read = read;
    }

    /// <summary>The query's name, shaped like a contract name, e.g. <c>customer.list</c>.</summary>
    public string Name { get; }

    /// <summary>The entity its rows are; a row's <c>id</c> opens that record.</summary>
    public string Entity { get; }

    /// <summary>The row type.</summary>
    public Type RowType { get; }

    /// <summary>Reads one page.</summary>
    public Func<ReadScope, QueryRequest, CancellationToken, Task<QueryPage>> Read { get; }

    /// <summary>Per company (default) or tenant-wide.</summary>
    public ReadScopeKind Scope { get; private init; } = ReadScopeKind.Company;

    /// <summary>The filter names: the camelCase names of the row properties marked <see cref="FilterAttribute"/>.</summary>
    public IReadOnlyList<string> Filters => _filters ??= ReadMembers.Of(RowType)
        .Where(m => m.Has<FilterAttribute>())
        .Select(m => m.Name)
        .ToArray();

    private IReadOnlyList<string>? _filters;

    /// <summary>
    /// The filters whose values are ids of a lookup's options, by filter name: <see cref="FilterAttribute.Lookup"/>, e.g.
    /// <c>customerId</c> → <c>customer</c> (docs/specs/filter-pickers.md FP1). Empty when the query has none.
    /// </summary>
    public IReadOnlyDictionary<string, string> FilterLookups { get; private init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>The camelCase names of the members marked <see cref="SearchableAttribute"/>: what <c>?q=</c> searches (LU1).</summary>
    public IReadOnlyList<string> Searchable { get; private init; } = [];

    /// <summary>The camelCase names of the members marked <see cref="SortableAttribute"/>: what <c>?sort=</c> takes (LU1).</summary>
    public IReadOnlyList<string> Sortable { get; private init; } = [];

    /// <summary>The camelCase names of the members marked <see cref="RangeFilterAttribute"/>: <c>?{name}From=</c> and <c>?{name}To=</c> (LU1).</summary>
    public IReadOnlyList<string> Ranges { get; private init; } = [];

    /// <summary>
    /// The members of <see cref="Ranges"/> that are amounts (<c>decimal</c>), not dates: their <c>?{name}From=</c> and
    /// <c>?{name}To=</c> take invariant decimal text and arrive in <see cref="QueryRequest.AmountRanges"/>
    /// (docs/specs/bank-web.md open question 6).
    /// </summary>
    public IReadOnlyList<string> AmountRanges { get; private init; } = [];

    /// <summary>The order of a read without <c>sort</c>: the member whose <see cref="SortableAttribute.Default"/> is set, or null (LU1, LU20).</summary>
    public QuerySort? DefaultSort { get; private init; }

    /// <summary>
    /// The camelCase name of the row member whose value is the id of the record a row opens, or null for the row's
    /// <c>Id</c> (docs/specs/operations-web.md "OpenField"); UI metadata <c>queries[].openField</c>. When the member carries
    /// <see cref="LinkAttribute"/>, the row opens the record the link names. A member the row type lacks fails contract
    /// generation.
    /// </summary>
    public string? OpenField { get; private init; }

    /// <summary>For partner-manifest queries (#552): declared localized labels when <see cref="RowType"/> is dynamic JSON; null for CLR row types.</summary>
    public IReadOnlyDictionary<string, string>? PartnerLabels { get; private init; }

    /// <summary>For partner-manifest queries (#552): declared column definitions when <see cref="RowType"/> is dynamic JSON; null for CLR row types.</summary>
    public IReadOnlyList<PartnerFieldDefinition>? PartnerColumns { get; private init; }

    /// <summary>This query with <see cref="OpenField"/> set.</summary>
    /// <param name="member">The camelCase name of the row member.</param>
    /// <exception cref="ArgumentException">The name is empty.</exception>
    public QueryDefinition WithOpenField(string member)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(member);
        return new QueryDefinition(Name, Entity, RowType, Read)
        {
            Scope = Scope,
            Searchable = Searchable,
            Sortable = Sortable,
            Ranges = Ranges,
            AmountRanges = AmountRanges,
            DefaultSort = DefaultSort,
            FilterLookups = FilterLookups,
            OpenField = member,
        };
    }

    private static bool IsDate(Type type) => type == typeof(DateOnly) || type == typeof(DateOnly?);

    private static bool IsAmount(Type type) => type == typeof(decimal) || type == typeof(decimal?);

    /// <summary>Creates a query.</summary>
    /// <typeparam name="TRow">The row type; needs a public <c>Id</c> property.</typeparam>
    /// <param name="name">The query name, shaped like a contract name.</param>
    /// <param name="entity">The entity its rows are.</param>
    /// <param name="read">Reads one page.</param>
    /// <param name="scope">Per company (default) or tenant-wide.</param>
    /// <exception cref="ArgumentException">A name is malformed, or the row type has no <c>Id</c>.</exception>
    public static QueryDefinition For<TRow>(string name, string entity, Func<ReadScope, QueryRequest, CancellationToken, Task<QueryPage>> read, ReadScopeKind scope = ReadScopeKind.Company)
        where TRow : class
    {
        ReadNames.CheckQuery(name, nameof(name));
        ReadNames.CheckEntity(entity, nameof(entity));
        ArgumentNullException.ThrowIfNull(read);
        if (typeof(TRow).GetProperty("Id") is null)
        {
            throw new ArgumentException($"Query '{name}': row type {typeof(TRow).Name} needs a public Id property.", nameof(read));
        }

        // Search, sort and ranges (docs/specs/slice-4/list-usability.md LU1, LU3): text is searched, dates are ranged, and
        // at most one member is the default order.
        var members = ReadMembers.Of(typeof(TRow));
        foreach (var m in members)
        {
            if (m.Has<SearchableAttribute>() && m.Property.PropertyType != typeof(string))
            {
                throw new ArgumentException($"Query '{name}': member '{m.Name}' is [Searchable] but is not text.", nameof(read));
            }

            // A range is a date range or an amount range (docs/specs/bank-web.md open question 6: [RangeFilter] on a decimal).
            if (m.Has<RangeFilterAttribute>() && !IsDate(m.Property.PropertyType) && !IsAmount(m.Property.PropertyType))
            {
                throw new ArgumentException($"Query '{name}': member '{m.Name}' is [RangeFilter] but is not a date or an amount.", nameof(read));
            }

            // A reference filter names an entity, and a filter is a select (options) or a picker (a lookup), never both
            // (docs/specs/filter-pickers.md FP2).
            if (m.Get<FilterAttribute>() is { Lookup: { } lookup })
            {
                if (!ReadNames.IsEntity(lookup))
                {
                    throw new ArgumentException(
                        $"Query '{name}': member '{m.Name}' is [Filter(Lookup = \"{lookup}\")] but '{lookup}' is not an entity name (lowercase letters, digits and '-').",
                        nameof(read));
                }

                if (m.Has<OptionAttribute>())
                {
                    throw new ArgumentException(
                        $"Query '{name}': member '{m.Name}' has both [Option] values and a lookup; a filter is a select or a picker, never both.",
                        nameof(read));
                }
            }
        }

        var defaults = members.Where(m => m.Get<SortableAttribute>() is { Default: not SortOrder.None }).ToArray();
        if (defaults.Length > 1)
        {
            throw new ArgumentException(
                $"Query '{name}': members '{string.Join("', '", defaults.Select(m => m.Name))}' are each the default order; at most one may be.",
                nameof(read));
        }

        return new QueryDefinition(name, entity, typeof(TRow), read)
        {
            Scope = scope,
            Searchable = [.. members.Where(m => m.Has<SearchableAttribute>()).Select(m => m.Name)],
            Sortable = [.. members.Where(m => m.Has<SortableAttribute>()).Select(m => m.Name)],
            Ranges = [.. members.Where(m => m.Has<RangeFilterAttribute>()).Select(m => m.Name)],
            AmountRanges = [.. members.Where(m => m.Has<RangeFilterAttribute>() && IsAmount(m.Property.PropertyType)).Select(m => m.Name)],
            DefaultSort = defaults.Length == 1 ? new QuerySort(defaults[0].Name, defaults[0].Get<SortableAttribute>()!.Default == SortOrder.Descending) : null,
            FilterLookups = members
                .Where(m => m.Get<FilterAttribute>() is { Lookup: not null })
                .ToDictionary(m => m.Name, m => m.Get<FilterAttribute>()!.Lookup!, StringComparer.Ordinal),
        };
    }

    /// <summary>Creates a dynamic schema-driven list query for a WebAssembly partner module (#552).</summary>
    /// <param name="name">The query contract name, e.g. <c>quality.inspection.list</c>.</param>
    /// <param name="entity">The entity its rows open.</param>
    /// <param name="labels">Localized labels.</param>
    /// <param name="columns">Declared column definitions.</param>
    /// <param name="defaultSort">Optional default sort order.</param>
    /// <param name="read">Reads one page.</param>
    public static QueryDefinition ForPartner(
        string name,
        string entity,
        IReadOnlyDictionary<string, string> labels,
        IReadOnlyList<PartnerFieldDefinition> columns,
        QuerySort? defaultSort,
        Func<ReadScope, QueryRequest, CancellationToken, Task<QueryPage>> read)
    {
        ReadNames.CheckQuery(name, nameof(name));
        ReadNames.CheckEntity(entity, nameof(entity));
        ArgumentNullException.ThrowIfNull(labels);
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(read);
        var filters = columns.Where(c => c.Filter).Select(c => c.Name).ToArray();
        var searchable = columns.Where(c => c.Searchable).Select(c => c.Name).ToArray();
        var sortable = columns.Where(c => c.Sortable).Select(c => c.Name).ToArray();
        var ranges = columns.Where(c => c.Range).Select(c => c.Name).ToArray();
        var amountRanges = columns.Where(c => c.Range && c.Kind == "number").Select(c => c.Name).ToArray();
        var filterLookups = columns
            .Where(c => c.Filter && !string.IsNullOrWhiteSpace(c.Reference))
            .ToDictionary(c => c.Name, c => c.Reference!, StringComparer.Ordinal);
        return new QueryDefinition(name, entity, typeof(System.Text.Json.Nodes.JsonObject), read)
        {
            Scope = ReadScopeKind.Company,
            _filters = filters,
            Searchable = searchable,
            Sortable = sortable,
            Ranges = ranges,
            AmountRanges = amountRanges,
            DefaultSort = defaultSort,
            FilterLookups = filterLookups,
            PartnerLabels = labels,
            PartnerColumns = columns,
        };
    }
}

/// <summary>An option of a lookup: what a reference field stores (<see cref="Id"/>) and shows.</summary>
/// <param name="Id">The value the reference stores, e.g. a customer id or a posting group code.</param>
/// <param name="Label">The display text.</param>
/// <param name="Detail">A second line, e.g. the registration number; null for none.</param>
public sealed record LookupOption(string Id, string Label, string? Detail = null);

/// <summary>
/// A lookup served by <c>GET /lookup/{entity}?q=</c>: the options of a reference field of the caller's
/// company that match a search text. Register with <see cref="IModuleBuilder.Lookup"/>.
/// </summary>
/// <param name="Entity">The entity name a <see cref="ReferenceAttribute"/> names, e.g. <c>customer-posting-group</c>.</param>
/// <param name="Search">Returns at most the given number of options matching the text (case-insensitive; empty text matches all), in display order.</param>
public sealed record LookupDefinition(string Entity, Func<ReadScope, string, int, CancellationToken, Task<IReadOnlyList<LookupOption>>> Search)
{
    /// <summary>The default number of options.</summary>
    public const int DefaultLimit = 20;

    /// <summary>The most options one search returns.</summary>
    public const int MaxLimit = 100;

    /// <summary>
    /// Set when the options are codes of a short, closed standard list (docs/specs/slice-4/parties.md section 8, #1014): what
    /// they are codes of, a type of the browser's <c>Intl.DisplayNames</c>, e.g. <c>region</c>. The options carry no names; a
    /// client names the codes in its own language. Such a list is answered whole when no limit is given. Null for every other
    /// lookup.
    /// </summary>
    public string? CodesOf { get; init; }

    /// <summary>
    /// True when the answer holds no company's data, whoever asks: then a member who names no company gets it too, e.g. in the
    /// form that creates the first company (#1014). The scope's company is empty in such a read. False by default: the lookup is
    /// refused without a company.
    /// </summary>
    public bool HoldsNoCompanyData { get; init; }

    /// <summary>
    /// The equality filters the lookup takes besides the text (<c>GET /lookup/{entity}?q=&amp;{filter}={value}</c>), e.g.
    /// <c>partyId</c> on the open items: a picker narrowed to what the form already says (docs/specs/ui-polish.md U30-U35).
    /// Empty for a lookup without filters; the read surface refuses any other parameter with <c>query.unknown-filter</c>.
    /// </summary>
    public IReadOnlyList<string> Filters { get; init; } = [];

    /// <summary>
    /// The search with filters: the options matching <see cref="LookupRequest.Text"/> (as <see cref="Search"/>) that also
    /// satisfy every filter of the request, in display order, at most <see cref="LookupRequest.Limit"/>. Null for a lookup
    /// without filters.
    /// </summary>
    public Func<ReadScope, LookupRequest, CancellationToken, Task<IReadOnlyList<LookupOption>>>? FilteredSearch { get; init; }

    /// <summary>
    /// Searches with the request's text, limit and filters: <see cref="FilteredSearch"/> when the request has filters,
    /// else <see cref="Search"/>. What <c>GET /lookup/{entity}</c> calls.
    /// </summary>
    /// <param name="scope">The read scope.</param>
    /// <param name="request">Text, limit and filters.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="ArgumentException">A filter the lookup does not declare in <see cref="Filters"/> (its name is the parameter name).</exception>
    public Task<IReadOnlyList<LookupOption>> SearchAsync(ReadScope scope, LookupRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(request);
        var filters = request.Filters ?? new Dictionary<string, string>();
        foreach (var name in filters.Keys)
        {
            if (!Filters.Contains(name, StringComparer.Ordinal))
            {
                throw new ArgumentException($"Lookup '{Entity}' has no filter '{name}'.", name);
            }
        }

        if (filters.Count == 0)
        {
            return Search(scope, request.Text ?? "", request.Limit, cancellationToken);
        }

        return FilteredSearch is { } filtered
            ? filtered(scope, request with { Text = request.Text ?? "", Filters = filters }, cancellationToken)
            : throw new InvalidOperationException($"Lookup '{Entity}' declares filters but has no filtered search.");
    }

    /// <summary>
    /// The options whose id starts with <paramref name="text"/>, or whose label or detail has a word starting with it
    /// (<see cref="ListKeys.Matches"/>: case-insensitive; empty text matches all), in the given order, at most
    /// <paramref name="limit"/>: the search of a lookup over a small category read whole. Lookups over a list index
    /// match the same way (<see cref="ListIndexReads.LookupAsync"/>; docs/specs/paged-read-models.md L24).
    /// </summary>
    /// <param name="options">The options in display order.</param>
    /// <param name="text">The search text.</param>
    /// <param name="limit">The most options.</param>
    public static IReadOnlyList<LookupOption> Match(IEnumerable<LookupOption> options, string text, int limit)
    {
        ArgumentNullException.ThrowIfNull(options);
        text ??= "";
        return options
            .Where(o => ListKeys.Matches(o, text))
            .Take(Math.Max(0, limit))
            .ToArray();
    }
}

/// <summary>A lookup search: the text, the most options and the lookup's filters (docs/specs/ui-polish.md U30-U35).</summary>
/// <param name="Text">The search text; empty matches all.</param>
/// <param name="Limit">The most options, 1 to <see cref="LookupDefinition.MaxLimit"/>.</param>
/// <param name="Filters">Filter name to value; only names the lookup declares (<see cref="LookupDefinition.Filters"/>).</param>
public sealed record LookupRequest(string Text, int Limit, IReadOnlyDictionary<string, string> Filters);

/// <summary>Keyset paging over rows a read sorted in memory (for small lists).</summary>
public static class QueryPaging
{
    /// <summary>
    /// The page of <paramref name="rows"/> after <paramref name="request"/>'s cursor: rows sorted by
    /// <paramref name="sortKey"/> (ordinal, unique per row), the first <see cref="QueryRequest.Limit"/> whose key
    /// is greater than the cursor, and the cursor of the next page when more follow. Cursors are opaque.
    /// </summary>
    /// <typeparam name="TRow">The row type.</typeparam>
    /// <param name="rows">Every row matching the filters, in any order.</param>
    /// <param name="sortKey">A unique, ordinal sort key per row.</param>
    /// <param name="request">The request.</param>
    /// <exception cref="FormatException">The request's cursor is not one this method made.</exception>
    public static QueryPage Page<TRow>(IEnumerable<TRow> rows, Func<TRow, string> sortKey, QueryRequest request)
        where TRow : class =>
        Page(rows, sortKey, request, descending: false);

    /// <summary>
    /// Like <see cref="Page{TRow}(IEnumerable{TRow}, Func{TRow, string}, QueryRequest)"/>, but with
    /// <paramref name="descending"/> the rows run from the greatest key down (documents newest first) and a
    /// page holds the keys less than the cursor.
    /// </summary>
    /// <typeparam name="TRow">The row type.</typeparam>
    /// <param name="rows">Every row matching the filters, in any order.</param>
    /// <param name="sortKey">A unique, ordinal sort key per row.</param>
    /// <param name="request">The request.</param>
    /// <param name="descending">True for greatest key first.</param>
    /// <exception cref="FormatException">The request's cursor is not one this method made.</exception>
    public static QueryPage Page<TRow>(IEnumerable<TRow> rows, Func<TRow, string> sortKey, QueryRequest request, bool descending)
        where TRow : class
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(sortKey);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentOutOfRangeException.ThrowIfLessThan(request.Limit, 1);
        var after = request.After is null ? null : Decode(request.After);
        var filtered = rows
            .Select(r => (Row: r, Key: sortKey(r)))
            .Where(r => after is null || (descending ? string.CompareOrdinal(r.Key, after) < 0 : string.CompareOrdinal(r.Key, after) > 0));
        var sorted = (descending ? filtered.OrderByDescending(r => r.Key, StringComparer.Ordinal) : filtered.OrderBy(r => r.Key, StringComparer.Ordinal))
            .Take(request.Limit + 1)
            .ToList();
        var more = sorted.Count > request.Limit;
        var page = sorted.Take(request.Limit).ToList();
        return new QueryPage(page.Select(r => (object)r.Row).ToArray(), more ? Encode(page[^1].Key) : null);
    }

    private const string CursorPrefix = "k1.";

    private static string Encode(string key) =>
        CursorPrefix + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(key)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string Decode(string cursor)
    {
        if (!cursor.StartsWith(CursorPrefix, StringComparison.Ordinal))
        {
            throw new FormatException("Not a cursor of this query.");
        }

        var text = cursor[CursorPrefix.Length..].Replace('-', '+').Replace('_', '/');
        text += (text.Length % 4) switch { 2 => "==", 3 => "=", 0 => "", _ => throw new FormatException("Not a cursor of this query.") };
        try
        {
            return new System.Text.UTF8Encoding(false, true).GetString(Convert.FromBase64String(text));
        }
        catch (Exception e) when (e is FormatException or ArgumentException)
        {
            throw new FormatException("Not a cursor of this query.", e);
        }
    }
}

/// <summary>Checks of read surface names.</summary>
internal static partial class ReadNames
{
    internal static void CheckEntity(string entity, string parameter)
    {
        if (entity is null || !EntityPattern().IsMatch(entity))
        {
            throw new ArgumentException($"Entity name '{entity}' must be lowercase letters, digits and '-', starting with a letter.", parameter);
        }
    }

    internal static bool IsEntity(string entity) => entity is not null && EntityPattern().IsMatch(entity);

    internal static void CheckQuery(string name, string parameter)
    {
        if (name is null || !QueryPattern().IsMatch(name))
        {
            throw new ArgumentException($"Query name '{name}' must be shaped like a contract name, e.g. 'customer.list'.", parameter);
        }
    }

    [System.Text.RegularExpressions.GeneratedRegex("^[a-z][a-z0-9-]*\\z", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex EntityPattern();

    internal static bool IsSort(string text) => SortPattern().IsMatch(text);

    [System.Text.RegularExpressions.GeneratedRegex("^-?[A-Za-z][A-Za-z0-9]*\\z", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex SortPattern();

    [System.Text.RegularExpressions.GeneratedRegex("^[a-z][a-z0-9-]*(\\.[a-z][a-z0-9-]*)+\\z", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex QueryPattern();
}

/// <summary>
/// The members of a view or row type as the read surface sees them: public instance properties in
/// declaration order, with the attributes on the property and on the primary constructor's parameter
/// of the same name (a positional record puts them on the parameter).
/// </summary>
public sealed class ReadMember
{
    private readonly Attribute[] _attributes;

    private ReadMember(System.Reflection.PropertyInfo property, Attribute[] attributes)
    {
        Property = property;
        _attributes = attributes;
        Name = System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(property.Name);
    }

    /// <summary>The property.</summary>
    public System.Reflection.PropertyInfo Property { get; }

    /// <summary>The camelCase (JSON) name.</summary>
    public string Name { get; }

    /// <summary>Every attribute of the member.</summary>
    public IReadOnlyList<Attribute> Attributes => _attributes;

    /// <summary>True when the member has an attribute of this type.</summary>
    /// <typeparam name="TAttribute">The attribute type.</typeparam>
    public bool Has<TAttribute>()
        where TAttribute : Attribute => _attributes.OfType<TAttribute>().Any();

    /// <summary>The first attribute of this type, or null.</summary>
    /// <typeparam name="TAttribute">The attribute type.</typeparam>
    public TAttribute? Get<TAttribute>()
        where TAttribute : Attribute => _attributes.OfType<TAttribute>().FirstOrDefault();

    /// <summary>Every attribute of this type.</summary>
    /// <typeparam name="TAttribute">The attribute type.</typeparam>
    public IEnumerable<TAttribute> All<TAttribute>()
        where TAttribute : Attribute => _attributes.OfType<TAttribute>();

    internal static ReadMember Create(System.Reflection.PropertyInfo property, System.Reflection.ParameterInfo? parameter) =>
        new(property, [.. property.GetCustomAttributes(inherit: false).OfType<Attribute>(), .. parameter?.GetCustomAttributes(inherit: false).OfType<Attribute>() ?? []]);
}

/// <summary>Reads the members of view and row types.</summary>
public static class ReadMembers
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, IReadOnlyList<ReadMember>> Cache = new();

    /// <summary>The public instance properties of <paramref name="type"/> in declaration order, with their attributes.</summary>
    /// <param name="type">A view or row type.</param>
    public static IReadOnlyList<ReadMember> Of(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return Cache.GetOrAdd(type, static t =>
        {
            var parameters = t.GetConstructors()
                .OrderByDescending(c => c.GetParameters().Length)
                .FirstOrDefault()?.GetParameters() ?? [];
            return t.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
                .Where(p => p.GetIndexParameters().Length == 0 && p.Name != "EqualityContract")
                .OrderBy(p => p.MetadataToken)
                .Select(p => ReadMember.Create(p, parameters.FirstOrDefault(a => string.Equals(a.Name, p.Name, StringComparison.OrdinalIgnoreCase))))
                .ToArray();
        });
    }
}

/// <summary>
/// An optional list member of a command whose empty value means "keep what is there" (docs/specs/production-web.md,
/// mechanism 3): a form leaves the member out when no line is left, instead of sending an empty list. UI metadata:
/// <c>keepWhenEmpty: true</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter, AllowMultiple = false, Inherited = false)]
public sealed class KeepWhenEmptyAttribute : Attribute;

/// <summary>The field is a reference to a record of another entity (a lookup in forms, a link on records).</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter, AllowMultiple = false, Inherited = false)]
public sealed class ReferenceAttribute : Attribute
{
    /// <summary>Declares the reference.</summary>
    /// <param name="entity">The referenced entity, e.g. <c>customer</c>.</param>
    public ReferenceAttribute(string entity)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entity);
        Entity = entity;
    }

    /// <summary>The referenced entity.</summary>
    public string Entity { get; }
}

/// <summary>The decimal is an amount of money, in the currency held by another field of the same record, or the company's base currency.</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter, AllowMultiple = false, Inherited = false)]
public sealed class MoneyAttribute : Attribute
{
    /// <summary>Declares the field as money.</summary>
    /// <param name="currencyField">The camelCase name of the field holding the currency code; null for the base currency.</param>
    public MoneyAttribute(string? currencyField = null) => CurrencyField = currencyField;

    /// <summary>The field holding the currency, or null.</summary>
    public string? CurrencyField { get; }
}

/// <summary>How prominent a field is on records and forms.</summary>
public enum FieldImportance
{
    /// <summary>A key fact (shown in the record header).</summary>
    Primary,

    /// <summary>The default.</summary>
    Secondary,

    /// <summary>Collapsed under "More fields".</summary>
    Tertiary,
}

/// <summary>Declares a field's importance.</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter, AllowMultiple = false, Inherited = false)]
public sealed class ImportanceAttribute : Attribute
{
    /// <summary>Declares the importance.</summary>
    /// <param name="importance">The importance.</param>
    public ImportanceAttribute(FieldImportance importance) => Importance = importance;

    /// <summary>The importance.</summary>
    public FieldImportance Importance { get; }
}

/// <summary>Clicking the amount explains the balance of the record (or row) as a party of this kind: <c>{ kind, id: the record's id }</c>.</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter, AllowMultiple = false, Inherited = false)]
public sealed class ExplainBalanceAttribute : Attribute
{
    /// <summary>Declares the explain target.</summary>
    /// <param name="partyKind">The party kind, e.g. <c>customer</c>.</param>
    public ExplainBalanceAttribute(string partyKind)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(partyKind);
        PartyKind = partyKind;
    }

    /// <summary>The party kind.</summary>
    public string PartyKind { get; }
}

/// <summary>Clicking the amount explains every entry of the document whose number is in another field.</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter, AllowMultiple = false, Inherited = false)]
public sealed class ExplainDocumentAttribute : Attribute
{
    /// <summary>Declares the explain target.</summary>
    /// <param name="numberField">The camelCase name of the field holding the document number.</param>
    public ExplainDocumentAttribute(string numberField)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(numberField);
        NumberField = numberField;
    }

    /// <summary>The field holding the document number.</summary>
    public string NumberField { get; }
}

/// <summary>
/// The field's value links to another record whose type and id are in two other fields of the same row
/// (docs/specs/general-journal-ui.md §4): <c>hints.link = { entityField, idField }</c> in the UI metadata. A row whose
/// entity field is empty shows the value as plain text. E.g. an account's journal line links its document number to
/// the record of the document that posted it.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter, AllowMultiple = false, Inherited = false)]
public sealed class LinkAttribute : Attribute
{
    /// <summary>Declares the link.</summary>
    /// <param name="entityField">The camelCase name of the field holding the linked record's entity.</param>
    /// <param name="idField">The camelCase name of the field holding the linked record's id.</param>
    public LinkAttribute(string entityField, string idField)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entityField);
        ArgumentException.ThrowIfNullOrWhiteSpace(idField);
        EntityField = entityField;
        IdField = idField;
    }

    /// <summary>The field holding the linked record's entity.</summary>
    public string EntityField { get; }

    /// <summary>The field holding the linked record's id.</summary>
    public string IdField { get; }
}

/// <summary>
/// A column holding a principal's id whose kind is in another column (spec provenance-and-activity-log PV79): a grid shows
/// the principal's name, tags an agent's row so it stands out, and marks the row with the kind.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter, AllowMultiple = false, Inherited = false)]
public sealed class ActorKindFieldAttribute : Attribute
{
    /// <summary>Declares the column holding the actor's kind.</summary>
    /// <param name="kindField">The camelCase name of the column holding the kind (<c>person</c>, <c>agent</c>, <c>plugin</c>, <c>system</c>).</param>
    public ActorKindFieldAttribute(string kindField)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kindField);
        KindField = kindField;
    }

    /// <summary>The column holding the kind.</summary>
    public string KindField { get; }
}

/// <summary>
/// A text column holding <c>{entity}/{id}</c> of a record (spec provenance-and-activity-log PV79): a grid shows it as a
/// link to <c>/records/{entity}/{id}</c> reading the record type's label and the id.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter, AllowMultiple = false, Inherited = false)]
public sealed class RecordLinkAttribute : Attribute;

/// <summary>
/// A read member that lists warnings (a list of <see cref="TypedError"/>, spec docs/specs/command-warnings.md CW35): the
/// metadata gives it type <c>lines</c> with the hint <c>warnings</c> and no fields, since every client knows the error
/// shape; a screen shows each warning's localized text. Any query row may carry one; the generator reports it on any
/// other type.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter, AllowMultiple = false, Inherited = false)]
public sealed class WarningsAttribute : Attribute;

/// <summary>
/// A text column holding a command's contract name: its options are the installed commands, labelled with the commands'
/// labels, generated with the contracts (spec provenance-and-activity-log section 5).
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter, AllowMultiple = false, Inherited = false)]
public sealed class CommandOptionsAttribute : Attribute;

/// <summary>
/// A list of stored errors (code, field, rule, args and suggested command, the members of <see cref="StoredError"/>):
/// a record shows each as its catalogue text and next step, filled from its args in the reader's language (#748), not as
/// a table of codes. Generated as the field's <c>hints.storedErrors</c>; its fields stay described.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter, AllowMultiple = false, Inherited = false)]
public sealed class StoredErrorsAttribute : Attribute;

/// <summary>The field is never shown in generated records and grids (e.g. an id).</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter, AllowMultiple = false, Inherited = false)]
public sealed class HiddenAttribute : Attribute;

/// <summary>The query row property is an equality filter of its query (<c>?name=value</c>).</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter, AllowMultiple = false, Inherited = false)]
public sealed class FilterAttribute : Attribute
{
    /// <summary>
    /// The lookup whose option ids are this filter's values, e.g. <c>customer</c> (<c>GET /lookup/customer</c>): the list's
    /// filter bar shows the filter as a picker over that lookup (docs/specs/filter-pickers.md section 1). Null for a filter
    /// without a picker.
    /// </summary>
    public string? Lookup { get; set; }

    /// <summary>
    /// The filter takes several values as one comma-separated parameter (<c>?itemNo=A,B</c>): the list's filter bar shows a
    /// multi-value picker (docs/specs/filter-pickers.md section 7, FP70); UI metadata <c>queries[].filterMultiple</c>.
    /// </summary>
    public bool Multiple { get; set; }

    /// <summary>
    /// The query reads nothing without this filter: the grid sends no request and asks for it until it is filled in
    /// (docs/specs/list-usability-2.md section 5, LV80); UI metadata <c>queries[].filterRequired</c>.
    /// </summary>
    public bool Required { get; set; }
}

/// <summary>The query row text property is searched by <c>?q=</c> (word starts, case-insensitive; docs/specs/slice-4/list-usability.md LU10).</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter, AllowMultiple = false, Inherited = false)]
public sealed class SearchableAttribute : Attribute;

/// <summary>The query row <see cref="DateOnly"/> property filters by a range: <c>?{name}From=yyyy-MM-dd&amp;{name}To=yyyy-MM-dd</c>, inclusive (LU32).</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter, AllowMultiple = false, Inherited = false)]
public sealed class RangeFilterAttribute : Attribute;

/// <summary>The query can be ordered by this row property (<c>?sort=name</c>, <c>?sort=-name</c>); one member may also be the default order (LU1, LU20).</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter, AllowMultiple = false, Inherited = false)]
public sealed class SortableAttribute : Attribute
{
    /// <summary>Declares a sortable column that is not the default order.</summary>
    public SortableAttribute()
        : this(SortOrder.None)
    {
    }

    /// <summary>Declares a sortable column and whether it is the query's default order.</summary>
    /// <param name="defaultOrder">The direction when the query names no sort; <see cref="SortOrder.None"/> when it is not the default.</param>
    public SortableAttribute(SortOrder defaultOrder) => Default = defaultOrder;

    /// <summary>The direction when the query names no sort; <see cref="SortOrder.None"/> when this is not the default.</summary>
    public SortOrder Default { get; }
}

/// <summary>
/// The query row member's values are fixed codes, never a person's text, though they are not offered as options (the list
/// keeps taking other values, e.g. a kind a module adds, or a stage a company defines): the kernel's personal-data check of
/// list index partitions masks each of them as the value of this filter, as it masks declared <see cref="OptionAttribute"/>
/// values (docs/specs/list-usability-2.md section 4). Not in the generated contracts.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter, AllowMultiple = false, Inherited = false)]
public sealed class FixedCodesAttribute : Attribute
{
    /// <summary>Declares the codes.</summary>
    /// <param name="codes">The codes, e.g. <c>e-invoice</c>.</param>
    public FixedCodesAttribute(params string[] codes) => Codes = codes ?? [];

    /// <summary>The codes.</summary>
    public IReadOnlyList<string> Codes { get; }
}

/// <summary>A text field takes one of fixed values; one attribute per value and language gives its label, e.g. <c>[Option("posted", "en", "Posted")]</c>.</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter, AllowMultiple = true, Inherited = false)]
public sealed class OptionAttribute : Attribute
{
    /// <summary>Declares a value and its label in one language.</summary>
    /// <param name="value">The value.</param>
    /// <param name="language">An ISO 639 language code.</param>
    /// <param name="text">The label.</param>
    public OptionAttribute(string value, string language, string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        Value = value;
        Language = ContractText.CheckLanguage(language);
        Text = text;
    }

    /// <summary>The value.</summary>
    public string Value { get; }

    /// <summary>The language.</summary>
    public string Language { get; }

    /// <summary>The label.</summary>
    public string Text { get; }
}
