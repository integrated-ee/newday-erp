namespace NewDay.Kernel;

/// <summary>
/// A unit of functionality: Finance, Sales, a localization such as an EU or a country package.
/// Every module, ours or a partner's, registers through the same <see cref="IModuleBuilder"/> (design
/// rule 6), so the core never references a country: a localization module plugs into slots and hooks
/// the core declares.
/// </summary>
public interface IModule
{
    /// <summary>The module's stable name, lowercase dotted, e.g. <c>finance</c>. Contract names of its commands and events start with it.</summary>
    string Name { get; }

    /// <summary>Registers the module's commands, events, projections, hooks and packs. Called once at startup; must be deterministic.</summary>
    /// <param name="builder">The builder.</param>
    void Register(IModuleBuilder builder);
}

/// <summary>
/// What a module can register. Registration order is the run order of hooks of the same kind, and
/// modules register in the order the host lists them. The kernel checks the whole catalog at startup:
/// one handler per command, a contract name on every command and event, one projection per category,
/// at most one provider for an exclusive slot, and that every country pack's dependencies are installed.
/// </summary>
public interface IModuleBuilder
{
    /// <summary>The name of the module currently registering.</summary>
    string ModuleName { get; }

    /// <summary>Registers the handler of a command type. Each command type has exactly one handler.</summary>
    /// <typeparam name="TCommand">The command type; needs a <see cref="ContractNameAttribute"/>.</typeparam>
    /// <param name="handler">The handler.</param>
    IModuleBuilder Handle<TCommand>(ICommandHandler<TCommand> handler)
        where TCommand : Command;

    /// <summary>Registers a handler given as a pure function.</summary>
    /// <typeparam name="TCommand">The command type; needs a <see cref="ContractNameAttribute"/>.</typeparam>
    /// <param name="handler">The handler.</param>
    IModuleBuilder Handle<TCommand>(Func<TCommand, IReadContext, Decision> handler)
        where TCommand : Command;

    /// <summary>Registers an event type so it can be emitted, stored and replayed.</summary>
    /// <typeparam name="TEvent">The event type; needs a <see cref="ContractNameAttribute"/>.</typeparam>
    IModuleBuilder Event<TEvent>()
        where TEvent : Event;

    /// <summary>
    /// Registers the projection of a stream category: a pure fold from the current state (null before
    /// the first event) and one event to the next state. Handlers read the result with
    /// <see cref="IReadContext.Get{TState}"/>. Replaying the stream's events must give the same state.
    /// </summary>
    /// <typeparam name="TState">
    /// The state type: an immutable record that System.Text.Json can write and read (the kernel stores
    /// it in a projection table). The category <c>number-series</c> is reserved.
    /// </typeparam>
    /// <param name="category">The stream category, e.g. <c>finance.account</c>.</param>
    /// <param name="apply">The fold; return the state unchanged for events it does not handle.</param>
    IModuleBuilder Projection<TState>(string category, Func<TState?, Event, TState?> apply)
        where TState : class;

    /// <summary>
    /// Registers a category of versioned master data or settings (a customer, an account, a posting
    /// group): a table with a change log, not an event stream (design doc, "Event-sourcing boundary").
    /// Handlers save whole new versions with <see cref="Decision.Save{TState}"/> and read the current one
    /// with <see cref="IReadContext.Get{TState}"/> and earlier ones with
    /// <see cref="IReadContext.GetVersion{TState}"/>. Every version keeps the command that saved it, so
    /// the record's history lists actor, time, command, before and after, and
    /// <see cref="RestoreRecordVersion"/> sets it back. Events cannot be appended to a record category.
    /// The state type says with <see cref="LabelAttribute"/> what a person calls the record, unless a
    /// <see cref="RecordRead"/> of the category does: an approval names it (#1027).
    /// </summary>
    /// <typeparam name="TState">The state type: an immutable record that System.Text.Json can write and read.</typeparam>
    /// <param name="category">The category, e.g. <c>customer</c>; one registration per category across projections and records.</param>
    IModuleBuilder Record<TState>(string category)
        where TState : class;

    /// <summary>
    /// Registers a category of internal rows (ADR 0038): keyed rows a module's handlers save whole with
    /// <see cref="Decision.Save{TState}"/> and read with <see cref="IReadContext.Get{TState}"/>, stored like a record's,
    /// but not master data: <see cref="RestoreRecordVersion"/> refuses them (<c>record.not-a-record</c>) and their history
    /// lists no saved versions. For bookkeeping rows of a worker, e.g. a cost layer, that a person never edits or sets back.
    /// The default registers an ordinary record (for builders that do not tell the two apart).
    /// </summary>
    /// <typeparam name="TState">The row type: an immutable record that System.Text.Json can write and read.</typeparam>
    /// <param name="category">The category; one registration per category across projections and records.</param>
    IModuleBuilder InternalRecord<TState>(string category)
        where TState : class => Record<TState>(category);

    /// <summary>
    /// Registers a record directory (ADR 0022): a synchronous row per group (e.g. per company) that lists the keys of
    /// the records of <paramref name="recordCategory"/> in the group, so a handler or provider can go through every
    /// record of a company (a handler reads streams by key and cannot list a category). The kernel adds a record's key
    /// to the row <c>{category}/{group(record)}</c> in the commit that saves the record's first version; the row
    /// (<see cref="RecordKeys"/>) keeps the keys in ordinal order and its version counts them, so a rebuild from the
    /// records gives identical rows. A handler reads it with <see cref="IReadContext.Get{TState}"/>; creating a record
    /// of the group and a decision that read the row conflict like two writers of one stream.
    /// </summary>
    /// <param name="category">The directory's category, e.g. <c>projects.directory</c>.</param>
    /// <param name="recordCategory">The record category it lists; registered with <see cref="Record{TState}"/>.</param>
    /// <param name="group">A pure function from a record to its group key (the row key), or null to leave it out.</param>
    IModuleBuilder RecordDirectory(string category, string recordCategory, Func<StreamId, string?> group);

    /// <summary>
    /// Registers a synchronous projection keyed by something other than the event's own stream, for
    /// data commands validate against, e.g. credit used per customer folded from invoice and payment
    /// events. The kernel folds every committed event of type <typeparamref name="TEvent"/> into the row
    /// <c>{category}/{key(event)}</c> in the commit transaction, so a handler reads it with
    /// <see cref="IReadContext.Get{TState}"/> and two commands that change the same row conflict like two
    /// writers of one stream. The row's version counts the events folded into it. Replaying the event
    /// log rebuilds identical rows. Only the kernel writes these rows: events cannot be appended to the category.
    /// </summary>
    /// <typeparam name="TEvent">The event type folded.</typeparam>
    /// <typeparam name="TState">The row type: an immutable record that System.Text.Json can write and read.</typeparam>
    /// <param name="category">The projection's category, e.g. <c>sales.credit-used</c>.</param>
    /// <param name="key">A pure function from the event to the row key, or null when the event does not touch the projection.</param>
    /// <param name="apply">The pure fold: the row (null before the first event) and the event to the next row.</param>
    IModuleBuilder SyncProjection<TEvent, TState>(string category, Func<TEvent, string?> key, Func<TState?, TEvent, TState?> apply)
        where TEvent : Event
        where TState : class;

    /// <summary>
    /// Registers a synchronous projection like the overload keyed by the event alone,
    /// whose row key may also depend on the stream the event is appended to: e.g. the company part of a
    /// <c>{company}:{number}</c> key, so rows of different companies in one tenant never mix.
    /// </summary>
    /// <typeparam name="TEvent">The event type folded.</typeparam>
    /// <typeparam name="TState">The row type: an immutable record that System.Text.Json can write and read.</typeparam>
    /// <param name="category">The projection's category.</param>
    /// <param name="key">A pure function from the event's stream and the event to the row key, or null when the event does not touch the projection.</param>
    /// <param name="apply">The pure fold: the row (null before the first event) and the event to the next row.</param>
    IModuleBuilder SyncProjection<TEvent, TState>(string category, Func<StreamId, TEvent, string?> key, Func<TState?, TEvent, TState?> apply)
        where TEvent : Event
        where TState : class;

    /// <summary>
    /// Registers a synchronous projection folded from several event types into one category (ADR 0015, ADR 0017), whose fold also
    /// sees the state of the stream the event is appended to, before and after the event: e.g. a project's figures
    /// folded from its entries' approvals, where the approval event names the entry and the entry's state has the hours
    /// and amounts. Like the single-event overloads, the row is written only by the kernel in the commit transaction, a
    /// handler reads it with <see cref="IReadContext.Get{TState}"/>, and replaying the event log (which rebuilds every
    /// stream's state in order) rebuilds identical rows. One registration per category.
    /// </summary>
    /// <typeparam name="TState">The row type: an immutable record that System.Text.Json can write and read.</typeparam>
    /// <param name="category">The projection's category.</param>
    /// <param name="eventTypes">The event types folded; at least one, each once, each an <see cref="Event"/>.</param>
    /// <param name="key">A pure function from the event's stream and the event to the row key, or null when the event does not touch the projection.</param>
    /// <param name="apply">The pure fold: the row (null before the first event) and the event with its stream's states to the next row.</param>
    IModuleBuilder SyncProjection<TState>(string category, IReadOnlyCollection<Type> eventTypes, Func<StreamId, Event, string?> key, Func<TState?, SyncFoldInput, TState?> apply)
        where TState : class;

    /// <summary>
    /// Registers a synchronous projection in which one event may change several rows (ADR 0018), e.g. a posted
    /// document whose tax lines fall in two tax months adds each line to its own month's row. The kernel folds every
    /// committed event of type <typeparamref name="TEvent"/> into the row <c>{category}/{key}</c> of each distinct key
    /// <paramref name="keys"/> gives (none when it gives none), in the commit transaction, like the single-key overloads:
    /// a handler reads a row with <see cref="IReadContext.Get{TState}"/>, two commands that change a common row
    /// conflict, each row's version counts the events folded into it, and replay rebuilds identical rows.
    /// </summary>
    /// <typeparam name="TEvent">The event type folded.</typeparam>
    /// <typeparam name="TState">The row type: an immutable record that System.Text.Json can write and read.</typeparam>
    /// <param name="category">The projection's category.</param>
    /// <param name="keys">A pure function from the event's stream and the event to the keys of the rows it changes; empty when it changes none.</param>
    /// <param name="apply">The pure fold of one row: its key, the row (null before its first event) and the event to the next row.</param>
    IModuleBuilder SyncProjectionByKeys<TEvent, TState>(string category, Func<StreamId, TEvent, IReadOnlyList<string>> keys, Func<string, TState?, TEvent, TState?> apply)
        where TEvent : Event
        where TState : class;

    /// <summary>
    /// Registers a synchronous projection that folds several event types and in which one event may change several rows,
    /// as <see cref="SyncProjectionByKeys{TEvent, TState}"/> for each of <paramref name="eventTypes"/>. With
    /// <paramref name="keepVersions"/> the kernel also keeps every version of every row (ADR 0036), e.g. a lot row whose
    /// measured attributes are corrected: the kernel's <c>LoadVersion</c> then answers for the row as for a record,
    /// while movements still fold into it in the commit without a version read. One registration per category.
    /// </summary>
    /// <typeparam name="TState">The row type: an immutable record that System.Text.Json can write and read.</typeparam>
    /// <param name="category">The projection's category.</param>
    /// <param name="eventTypes">The event types folded; at least one, each once, each an <see cref="Event"/>.</param>
    /// <param name="keys">A pure function from the event's stream and the event to the keys of the rows it changes; empty when it changes none.</param>
    /// <param name="apply">The pure fold of one row: its key, the row (null before its first event) and the event to the next row.</param>
    /// <param name="keepVersions">True to keep every version of every row.</param>
    IModuleBuilder SyncProjectionByKeys<TState>(string category, IReadOnlyCollection<Type> eventTypes, Func<StreamId, Event, IReadOnlyList<string>> keys, Func<string, TState?, Event, TState?> apply, bool keepVersions = false)
        where TState : class;

    /// <summary>
    /// Registers a synchronous projection whose row keys depend on the state of the stream the event is appended to
    /// (docs/specs/slice-4/period-close.md decision 20, #318): the key function sees the <see cref="SyncFoldInput"/> (the
    /// stream, the event, and the stream's state before and after it) and returns zero or more row keys, so one event can
    /// take an item out of one row and put it into another; the fold of each row gets its key and the same input. Same
    /// guarantees as the other synchronous projections: written by the kernel in the commit transaction (simulate folds in
    /// the plan's overlay), in the read set of whoever reads a row, rebuilt identically by replay and
    /// <c>RebuildProjectionsAsync</c>. A key function returns no key for an event that changes nothing a row stores, so
    /// such an event writes no row. One registration per category.
    /// </summary>
    /// <typeparam name="TState">The row type: an immutable record that System.Text.Json can write and read.</typeparam>
    /// <param name="category">The projection's category.</param>
    /// <param name="eventTypes">The event types folded; at least one, each once, each an <see cref="Event"/>.</param>
    /// <param name="keys">A pure function from the event with its stream's states to the keys of the rows it changes; empty when it changes none.</param>
    /// <param name="apply">The pure fold of one row: its key, the row (null before its first fold) and the input to the next row (null removes it).</param>
    IModuleBuilder SyncProjectionByKeys<TState>(string category, IReadOnlyCollection<Type> eventTypes, Func<SyncFoldInput, IReadOnlyList<string>> keys, Func<string, TState?, SyncFoldInput, TState?> apply)
        where TState : class;

    /// <summary>
    /// Registers a synchronous projection folded from the saved versions of a record category (ADR 0023 item 6), e.g.
    /// the customers that have one VAT number: master data publish no events (ADR 0006 item 4), so a handler that must
    /// find records by a value reads such rows. Whenever a version of a record of <paramref name="recordCategory"/> is
    /// saved, the kernel folds it into the row <c>{category}/{key}</c> of each distinct key <paramref name="keys"/> gives,
    /// in the same plan (a later step sees it) and the same commit transaction, exactly as an event-keyed synchronous
    /// projection: a handler reads a row with <see cref="IReadContext.Get{TState}"/>, two commands that change a common row
    /// conflict, a row's version counts the saves folded into it, and a rebuild from the records' change log gives identical
    /// rows. Only the kernel writes these rows. One registration per category.
    /// </summary>
    /// <typeparam name="TRecord">The record's state type, as registered with <see cref="Record{TState}"/>.</typeparam>
    /// <typeparam name="TState">The row type: an immutable record that System.Text.Json can write and read.</typeparam>
    /// <param name="category">The projection's category.</param>
    /// <param name="recordCategory">The record category folded.</param>
    /// <param name="keys">A pure function from the record, its state before the save (null for version 1) and after to the keys of the rows the save changes; empty when it changes none.</param>
    /// <param name="apply">The pure fold of one row: its key, the row (null before its first fold), the record and its states before and after.</param>
    IModuleBuilder RecordProjection<TRecord, TState>(
        string category,
        string recordCategory,
        Func<StreamId, TRecord?, TRecord, IReadOnlyList<string>> keys,
        Func<string, TState?, StreamId, TRecord?, TRecord, TState?> apply)
        where TRecord : class
        where TState : class;

    /// <summary>
    /// Registers an asynchronous read model: rows for views, lists and reports, maintained after commit
    /// by a subscriber from the event log in commit order, and rebuilt from the log when
    /// <paramref name="version"/> changes. <paramref name="apply"/> is pure: it folds one committed event
    /// into the rows, so a rebuild gives identical rows.
    /// </summary>
    /// <typeparam name="TRow">The row type: an immutable record that System.Text.Json can write and read.</typeparam>
    /// <param name="name">The read model's stable name, shaped like a contract name, e.g. <c>sales.open-invoices</c>.</param>
    /// <param name="version">The definition's version, from 1; raise it when <paramref name="apply"/> changes, so the rows are rebuilt.</param>
    /// <param name="apply">Folds one committed event into the rows; ignores events it does not use.</param>
    IModuleBuilder ReadModel<TRow>(string name, int version, Action<RecordedEvent, IReadModelRows<TRow>> apply)
        where TRow : class;

    /// <summary>
    /// Registers a list index over the committed states of <paramref name="category"/> (an event-sourced projection, a
    /// record category or a keyed synchronous projection, of any module): a pure function from a stream and its state
    /// to the entries that list it (none to leave the index). The kernel writes the entries in the commit transaction of
    /// every change of a state of the category, moves them when they change, and rebuilds them with the states, so
    /// lists and lookups page through <see cref="IStateStore.ListIndexAsync"/> in sort order without reading the whole
    /// category (docs/specs/paged-read-models.md L1-L12). Simulate writes nothing.
    /// </summary>
    /// <typeparam name="TState">The category's state type.</typeparam>
    /// <param name="name">The index name, shaped like a contract name and unique, e.g. <c>sales.invoice-list</c>.</param>
    /// <param name="category">The indexed category.</param>
    /// <param name="entries">The pure entries of a state; empty to leave it out.</param>
    /// <remarks>The index's definition version is 1; see the overload with a version.</remarks>
    IModuleBuilder ListIndex<TState>(string name, string category, Func<StreamId, TState, IReadOnlyList<ListIndexEntry>> entries)
        where TState : class;

    /// <summary>
    /// Registers a list index (see the overload without a version) with its definition version: raise it whenever the
    /// entries function changes what it lists (keys, partitions, which states), and a database that built the index at
    /// another version rebuilds it from the stored states on the kernel's next start (ADR 0015 item 4).
    /// </summary>
    /// <typeparam name="TState">The category's state type.</typeparam>
    /// <param name="name">The index name, shaped like a contract name and unique, e.g. <c>sales.invoice-list</c>.</param>
    /// <param name="version">The definition version, at least 1.</param>
    /// <param name="category">The indexed category.</param>
    /// <param name="entries">The pure entries of a state; empty to leave it out.</param>
    IModuleBuilder ListIndex<TState>(string name, int version, string category, Func<StreamId, TState, IReadOnlyList<ListIndexEntry>> entries)
        where TState : class;

    /// <summary>
    /// Registers a list index whose keys hold text in the company's language order (docs/specs/list-usability-2.md section
    /// 7, #327): like the overload without a collation, with the collation of the state's company (the answer of
    /// <see cref="TextCollations.Company"/> for the company of the stream key, <c>{company}:…</c>; the invariant collation
    /// for a stream of no company), resolved by the kernel when it writes the entries, so a page stays one index range
    /// read. Keys spell names with <see cref="ListKeys.Text(string?, TextCollation)"/> or
    /// <see cref="ListKeys.PersonalText(string?, TextCollation)"/>. A change of what a company collates by (a pack
    /// installed later) reaches the written keys when the index is rebuilt: raise <paramref name="version"/>.
    /// </summary>
    /// <typeparam name="TState">The category's state type.</typeparam>
    /// <param name="name">The index name, shaped like a contract name and unique.</param>
    /// <param name="version">The definition version, at least 1.</param>
    /// <param name="category">The indexed category.</param>
    /// <param name="entries">The pure entries of a state in a collation; empty to leave it out.</param>
    IModuleBuilder ListIndex<TState>(string name, int version, string category, Func<StreamId, TState, TextCollation, IReadOnlyList<ListIndexEntry>> entries)
        where TState : class =>
        ListIndex<TState>(name, version, category, (stream, state) => entries(stream, state, TextCollation.Invariant));

    /// <summary>
    /// Registers a search source: how the records of one type are found by global search (docs/specs/global-search.md).
    /// The entity must be a record type registered with a record read on the same category, and has one source.
    /// </summary>
    /// <param name="definition">The source.</param>
    IModuleBuilder Search(SearchDefinition definition);

    /// <summary>Registers a defaulter for a command type (any module may add one).</summary>
    /// <typeparam name="TCommand">The command type.</typeparam>
    /// <param name="defaulter">The defaulter.</param>
    IModuleBuilder Default<TCommand>(ICommandDefaulter<TCommand> defaulter)
        where TCommand : Command;

    /// <summary>
    /// Registers a defaulter for a command type declaring the command fields it owns (spec docs/specs/wasm-plugin-host.md WPH24).
    /// Two modules claiming the same <c>(command, field)</c> fail catalog build at startup / install time.
    /// </summary>
    /// <typeparam name="TCommand">The command type.</typeparam>
    /// <param name="defaulter">The defaulter.</param>
    /// <param name="fields">The command field names this defaulter sets (case-insensitive).</param>
    IModuleBuilder Default<TCommand>(ICommandDefaulter<TCommand> defaulter, IReadOnlyList<string> fields)
        where TCommand : Command => Default(defaulter);

    /// <summary>Registers a validator for a command type (any module may add one).</summary>
    /// <typeparam name="TCommand">The command type.</typeparam>
    /// <param name="validator">The validator.</param>
    IModuleBuilder Validate<TCommand>(ICommandValidator<TCommand> validator)
        where TCommand : Command;

    /// <summary>
    /// Registers a validator for a command type as enforcing or advisory (spec docs/specs/wasm-plugin-host.md WPH23).
    /// Advisory validators attach their errors to <see cref="StepResult.Warnings"/> and never refuse the command.
    /// </summary>
    /// <typeparam name="TCommand">The command type.</typeparam>
    /// <param name="validator">The validator.</param>
    /// <param name="mode">Whether failures refuse the command or warn.</param>
    IModuleBuilder Validate<TCommand>(ICommandValidator<TCommand> validator, ValidatorMode mode)
        where TCommand : Command => Validate(validator);

    /// <summary>Registers a contributor for a command type (any module may add one).</summary>
    /// <typeparam name="TCommand">The command type.</typeparam>
    /// <param name="contributor">The contributor.</param>
    IModuleBuilder Contribute<TCommand>(IContributor<TCommand> contributor)
        where TCommand : Command;

    /// <summary>
    /// Declares derived policy facts of a command (spec docs/specs/policy-order-totals.md decision 1): a typed record
    /// computed by a pure function from the decided command, read by policy conditions as <c>derived.&lt;name&gt;</c>.
    /// Any module may declare facts on any command.
    /// </summary>
    /// <typeparam name="TCommand">The command type.</typeparam>
    /// <typeparam name="TFacts">The facts record: a sealed record with a contract name and scalar, labelled members.</typeparam>
    /// <param name="facts">The facts.</param>
    /// <remarks>
    /// The catalog refuses a facts record that is not a sealed record with a <c>[ContractName]</c> and en and et labels,
    /// a member that is not a scalar (<c>decimal</c>, <c>int</c>, <c>bool</c>, <c>DateOnly</c>, <c>string</c> or their
    /// nullable forms) with en and et labels, a <c>string</c> member without <c>[Reference]</c> or <c>[Option]</c>, a
    /// <c>[Money]</c> member that does not name its currency member, personal data, and a member name another facts
    /// declaration on the same command already has.
    /// </remarks>
    IModuleBuilder PolicyFacts<TCommand, TFacts>(IPolicyFacts<TCommand, TFacts> facts)
        where TCommand : Command
        where TFacts : class;

    /// <summary>Fills an exclusive provider slot.</summary>
    /// <typeparam name="TRequest">The slot's request type.</typeparam>
    /// <typeparam name="TResult">The slot's result type.</typeparam>
    /// <param name="slot">The slot; must be <see cref="SlotMode.Exclusive"/>.</param>
    /// <param name="provider">The provider.</param>
    IModuleBuilder Provide<TRequest, TResult>(ProviderSlot<TRequest, TResult> slot, IProvider<TRequest, TResult> provider);

    /// <summary>
    /// Declares a provider slot's request and result types on the catalog without filling it yet, so by-name providers
    /// (such as WebAssembly plugins, #35) can bind to the slot even when no in-process provider is registered.
    /// </summary>
    /// <typeparam name="TRequest">The slot's request type.</typeparam>
    /// <typeparam name="TResult">The slot's result type.</typeparam>
    /// <param name="slot">The slot.</param>
    IModuleBuilder DeclareSlot<TRequest, TResult>(ProviderSlot<TRequest, TResult> slot) => this;

    /// <summary>Adds a step to a chained provider slot.</summary>
    /// <typeparam name="TRequest">The slot's request type.</typeparam>
    /// <typeparam name="TResult">The slot's result type.</typeparam>
    /// <param name="slot">The slot; must be <see cref="SlotMode.Chained"/>.</param>
    /// <param name="provider">The provider.</param>
    IModuleBuilder Provide<TRequest, TResult>(ProviderSlot<TRequest, TResult> slot, IChainedProvider<TRequest, TResult> provider);

    /// <summary>
    /// Adds an unnamed step to a chained slot as an ordinary or a statutory refinement (docs/specs/rule-bindings.md
    /// decisions 2, 6 and 14). The two-argument overload is <see cref="Refinement.Ordinary"/>. On a decision rule, ordinary
    /// refinements run before the bound provider and statutory refinements after it.
    /// </summary>
    /// <typeparam name="TRequest">The slot's request type.</typeparam>
    /// <typeparam name="TResult">The slot's result type.</typeparam>
    /// <param name="slot">The slot; must be <see cref="SlotMode.Chained"/>.</param>
    /// <param name="provider">The provider.</param>
    /// <param name="refinement">Ordinary or statutory.</param>
    IModuleBuilder Provide<TRequest, TResult>(ProviderSlot<TRequest, TResult> slot, IChainedProvider<TRequest, TResult> provider, Refinement refinement);

    /// <summary>
    /// Declares a chained slot this module owns a decision rule (docs/specs/rule-bindings.md decision 1): a company can
    /// bind it to a named provider with <c>rule-binding.set</c>. Also declares the extension point whose code is the
    /// slot's name. The request and result types must be sealed records with contract names (decision 17).
    /// </summary>
    /// <typeparam name="TRequest">The slot's request type; names its company.</typeparam>
    /// <typeparam name="TResult">The slot's result type.</typeparam>
    /// <param name="slot">The slot; must be <see cref="SlotMode.Chained"/>.</param>
    /// <param name="title">The rule's display name by language code; <c>en</c> and <c>et</c>.</param>
    /// <param name="description">What the rule decides, by language code.</param>
    IModuleBuilder DecisionRule<TRequest, TResult>(
        ProviderSlot<TRequest, TResult> slot,
        IReadOnlyDictionary<string, string> title,
        IReadOnlyDictionary<string, string> description)
        where TRequest : IRuleRequest;

    /// <summary>
    /// Registers a named rule provider on a decision rule (docs/specs/rule-bindings.md decision 2). It runs only for a
    /// company whose binding names it.
    /// </summary>
    /// <typeparam name="TRequest">The slot's request type.</typeparam>
    /// <typeparam name="TResult">The slot's result type.</typeparam>
    /// <param name="slot">The slot; must be <see cref="SlotMode.Chained"/>.</param>
    /// <param name="definition">The provider's name, title and description.</param>
    /// <param name="provider">The provider.</param>
    IModuleBuilder Rule<TRequest, TResult>(ProviderSlot<TRequest, TResult> slot, RuleProviderDefinition definition, IChainedProvider<TRequest, TResult> provider);

    /// <summary>Registers a reactor that runs in the same transaction.</summary>
    /// <typeparam name="TEvent">The event type.</typeparam>
    /// <param name="reactor">The reactor.</param>
    IModuleBuilder React<TEvent>(ISyncReactor<TEvent> reactor)
        where TEvent : Event;

    /// <summary>Registers a reactor that runs after commit.</summary>
    /// <typeparam name="TEvent">The event type.</typeparam>
    /// <param name="reactor">The reactor.</param>
    IModuleBuilder React<TEvent>(IAsyncReactor<TEvent> reactor)
        where TEvent : Event;

    /// <summary>
    /// Registers an explainer that adds facts to journal lines in explanations (e.g. the tax category,
    /// rate and base of a tax line). Explainers run in registration order.
    /// </summary>
    /// <param name="explainer">The explainer.</param>
    IModuleBuilder Explain(ILineExplainer explainer);

    /// <summary>
    /// Names the G/L accounts journal lines post to, for display beside the number in command results and explanations
    /// (ADR 0013). The ledger keeps account numbers only; the kernel reads the account's state on the read side: in a
    /// command result as the plan stands after the posting step (earlier steps included), in an explanation as the
    /// account's stream stood when the entry was posted. At most one module registers it (the one that owns the chart
    /// of accounts); without one, lines carry no names.
    /// </summary>
    /// <typeparam name="TState">The account stream's state type: the type registered for <paramref name="category"/>.</typeparam>
    /// <param name="category">The event-sourced category of account streams, e.g. <c>finance.account</c>; checked when the catalog is built.</param>
    /// <param name="key">The stream key of an account of a company, or null when the number cannot be an account.</param>
    /// <param name="name">The name of an account in a state.</param>
    IModuleBuilder AccountNames<TState>(string category, Func<CompanyId, string, string?> key, Func<TState, string?> name)
        where TState : class;

    /// <summary>
    /// Offers one of the kernel's built-in commands (e.g. <c>period.reopen</c>) on the contract surfaces
    /// (REST, MCP, UI metadata), which list only module commands otherwise (ADR 0006 item 5). Its scope
    /// still comes from the scope catalog.
    /// </summary>
    /// <typeparam name="TCommand">A kernel command type.</typeparam>
    IModuleBuilder Surface<TCommand>()
        where TCommand : Command;

    /// <summary>
    /// Names the command people run to open the accounting periods a posting date needs (e.g. finance's
    /// <c>company.open-fiscal-year</c>), which the kernel suggests with <c>period.not-open</c> (spec
    /// <c>docs/specs/explain-palette-et.md</c> decision 12). At most one module names it; without one the kernel
    /// suggests its own <c>period.open</c>.
    /// </summary>
    /// <typeparam name="TCommand">A command this module handles.</typeparam>
    IModuleBuilder PeriodOpener<TCommand>()
        where TCommand : Command;

    /// <summary>
    /// Registers one of this module's commands as a closing command (docs/specs/year-end-close.md decision 6): only such
    /// commands may post an entry marked <see cref="JournalEntry.Closing"/>; the plan runner refuses any other with
    /// <c>kernel.closing-entry-not-allowed</c> (rule <c>closing-command</c>), and a closing entry with a line on a
    /// parallel ledger with the same code (rule <c>closing-primary-ledger</c>).
    /// </summary>
    /// <typeparam name="TCommand">A command this module handles.</typeparam>
    IModuleBuilder ClosingEntries<TCommand>()
        where TCommand : Command;

    /// <summary>
    /// Declares the members of one of this module's commands that its <see cref="IScheduledInput"/> fills when the
    /// command runs on a schedule (e.g. the rate date and rates an import fetches), so a schedule's arguments need not
    /// give them; every other required member must be given when the schedule is saved (spec currencies X8). The input
    /// sets each of them on every command it returns, whatever the arguments give (X93). The input itself lives in the
    /// host; this is only its description, so saving a schedule stays pure.
    /// </summary>
    /// <typeparam name="TCommand">A command type this module handles.</typeparam>
    /// <param name="filledMembers">The members the input fills, by their C# or JSON name.</param>
    IModuleBuilder ScheduledInput<TCommand>(params string[] filledMembers)
        where TCommand : Command;

    /// <summary>
    /// Registers a record type the read surface serves (<c>GET /records/{entity}/{id}</c>) with its UI
    /// metadata. Entity names are unique across modules.
    /// </summary>
    /// <param name="record">The record read.</param>
    IModuleBuilder RecordRead(RecordReadDefinition record);

    /// <summary>Registers a list query (<c>GET /queries/{name}</c>). Query names are unique across modules.</summary>
    /// <param name="query">The query.</param>
    IModuleBuilder Query(QueryDefinition query);

    /// <summary>
    /// Declares a kind of input a caller may name as a source of its command's provenance besides the record entities
    /// (spec provenance-and-activity-log section 1), e.g. <c>bank-entry</c>, with how to tell that one exists in the
    /// caller's company. Kind names are unique and never one of the kinds only the kernel and its workers vouch for.
    /// </summary>
    /// <param name="kind">The source kind.</param>
    IModuleBuilder SourceKind(SourceKindDefinition kind);

    /// <summary>
    /// Adds related lists and actions to a record another module registers (e.g. the payments module adds
    /// the customer's open items and "Record payment" to the sales module's customer record), so the owning
    /// module never has to know the module that extends it. Applied after every module registered. A record no
    /// installed module registers is skipped with a notice (its module may not be installed); a related list id or an
    /// action command the record already has is a catalog problem.
    /// </summary>
    /// <param name="entity">The record's entity name, e.g. <c>customer</c>.</param>
    /// <param name="related">Related lists to append; null for none.</param>
    /// <param name="actions">Actions to append; null for none.</param>
    IModuleBuilder ExtendRecord(string entity, IReadOnlyList<RelatedList>? related = null, IReadOnlyList<RecordAction>? actions = null);

    /// <summary>Registers a lookup (<c>GET /lookup/{entity}</c>). Lookup entity names are unique across modules.</summary>
    /// <param name="lookup">The lookup.</param>
    IModuleBuilder Lookup(LookupDefinition lookup);

    /// <summary>
    /// Registers a view: a designed layout or list as data (<c>GET /views</c>), a JSON object with a
    /// unique string <c>id</c> (web ADR 0004 item 8). The web app validates it against the contracts.
    /// </summary>
    /// <param name="viewJson">The view as JSON.</param>
    /// <exception cref="ArgumentException">Not a JSON object with a non-empty string <c>id</c>.</exception>
    IModuleBuilder View(string viewJson);

    /// <summary>
    /// Adds palette keywords to another module's view (e.g. a localization adds its country's names for a page view of a
    /// country-neutral module, spec vat-returns-web): appended to the view's <c>keywords</c> per language, without
    /// duplicates, in module order. Ignored when no installed module registers a view with <paramref name="viewId"/>.
    /// </summary>
    /// <param name="viewId">The view's id.</param>
    /// <param name="keywords">The words per language code, e.g. <c>en</c>, <c>et</c>.</param>
    /// <exception cref="ArgumentException">The id is empty.</exception>
    IModuleBuilder ViewKeywords(string viewId, IReadOnlyDictionary<string, IReadOnlyList<string>> keywords);

    /// <summary>
    /// Extends another module's record read with actions, related lists, named field sections, field order and hidden
    /// fields (#553, spec <c>docs/specs/ui-extensions.md</c>). Ignored with a notice when no installed module registers
    /// <paramref name="entity"/>.
    /// </summary>
    /// <param name="entity">Target entity name.</param>
    /// <param name="extension">The UI extension to merge onto the record.</param>
    IModuleBuilder ExtendRecord(string entity, RecordExtension extension) =>
        throw new NotSupportedException("ExtendRecord(entity, RecordExtension) is not implemented by this builder.");

    /// <summary>
    /// Extends a registered grid or form view with column additions/relabels/hiding/reordering, toolbar list actions,
    /// filter-bar fields or form sections (#553, spec <c>docs/specs/ui-extensions.md</c>). Ignored with a notice when no
    /// installed module registers the target view.
    /// </summary>
    /// <param name="extension">The view extension to merge into the view JSON.</param>
    IModuleBuilder ExtendView(ViewExtension extension) =>
        throw new NotSupportedException("ExtendView(ViewExtension) is not implemented by this builder.");

    /// <summary>Declares that this module is a localization pack for a country or a group of countries.</summary>
    /// <param name="pack">The pack.</param>
    IModuleBuilder CountryPack(CountryPack pack);

    /// <summary>
    /// Declares an HTTP endpoint this module serves outside the generic surface, so the generated OpenAPI describes it
    /// from its records (design rule 5). Metadata only: the route is mapped by the host or the module's hook. Method,
    /// path parameters, duplicate method and path, and duplicate operation ids are checked with the catalog.
    /// </summary>
    /// <param name="endpoint">The endpoint's contract.</param>
    IModuleBuilder Endpoint(EndpointContract endpoint);

    /// <summary>
    /// Says what the module is: its version, title and description, shown on the System and modules page (spec
    /// <c>docs/specs/system-modules.md</c>). At most once per module.
    /// </summary>
    /// <param name="about">The module's version, title and description.</param>
    IModuleBuilder About(ModuleAbout about);

    /// <summary>Declares an extension point this module owns (spec system-modules §1). Codes are unique across modules.</summary>
    /// <param name="point">The extension point.</param>
    IModuleBuilder ExtensionPoint(ExtensionPointDefinition point);

    /// <summary>
    /// Declares that this module fills an extension point (spec system-modules §1). Resolved after every module registered;
    /// a point no installed module declares is left out with a notice.
    /// </summary>
    /// <param name="provision">The point and what the module provides there.</param>
    IModuleBuilder Provides(ExtensionPointProvision provision);

    /// <summary>Registers how a company's country and applied packs are read (spec system-modules §1). At most one module registers it.</summary>
    /// <param name="reader">The reader.</param>
    IModuleBuilder CompanyCountryPacks(ICompanyCountryPacks reader);

    /// <summary>
    /// Registers a validator targeting a command by contract name (resolved after all modules register, so sandboxed
    /// plugin adapters need no compile-time reference to business modules; spec docs/specs/wasm-plugin-host.md).
    /// </summary>
    /// <param name="commandName">The target command's contract name, e.g. <c>sales.post-invoice</c>.</param>
    /// <param name="validator">Pure validator function.</param>
    /// <param name="mode">Enforcing (default) or advisory.</param>
    IModuleBuilder ValidateByName(string commandName, Func<Command, IReadContext, IEnumerable<TypedError>> validator, ValidatorMode mode = ValidatorMode.Enforcing) =>
        throw new NotSupportedException("This module builder does not support by-name hook registration.");

    /// <summary>Registers a defaulter targeting a command by contract name, with optional owned field names for conflict detection.</summary>
    /// <param name="commandName">The target command's contract name.</param>
    /// <param name="defaulter">Pure defaulter function.</param>
    /// <param name="fields">Optional command field names this defaulter claims.</param>
    IModuleBuilder DefaultByName(string commandName, Func<Command, IReadContext, Command> defaulter, IReadOnlyList<string>? fields = null) =>
        throw new NotSupportedException("This module builder does not support by-name hook registration.");

    /// <summary>Registers a contributor targeting a command by contract name.</summary>
    /// <param name="commandName">The target command's contract name.</param>
    /// <param name="contributor">Pure contributor function.</param>
    IModuleBuilder ContributeByName(string commandName, Func<Command, Decision, IReadContext, Contribution> contributor) =>
        throw new NotSupportedException("This module builder does not support by-name hook registration.");

    /// <summary>
    /// Registers an exclusive or chained provider targeting a declared slot by name. The catalog resolves the slot's
    /// request and result types after all modules register.
    /// </summary>
    /// <param name="slotName">The slot name.</param>
    /// <param name="mode">Exclusive or chained.</param>
    /// <param name="provider">Function receiving <c>(request, previousOrNull, reads)</c> and returning the result.</param>
    IModuleBuilder ProvideByName(string slotName, SlotMode mode, Func<object, object?, IReadContext, object> provider) =>
        throw new NotSupportedException("This module builder does not support by-name hook registration.");

    /// <summary>Registers a named rule provider on a declared decision rule by slot name (ADR 0041).</summary>
    /// <param name="slotName">The decision rule slot name.</param>
    /// <param name="definition">The provider's name, title and description.</param>
    /// <param name="provider">Function receiving <c>(request, previous, reads)</c> and returning the refined result.</param>
    IModuleBuilder RuleByName(string slotName, RuleProviderDefinition definition, Func<object, object?, IReadContext, object> provider) =>
        throw new NotSupportedException("This module builder does not support by-name hook registration.");

    /// <summary>Registers a synchronous reactor targeting an event by contract name.</summary>
    /// <param name="eventName">The target event's contract name.</param>
    /// <param name="reactor">Pure reactor function returning follow-up commands.</param>
    IModuleBuilder ReactByName(string eventName, Func<Event, IReadContext, IEnumerable<Command>> reactor) =>
        throw new NotSupportedException("This module builder does not support by-name hook registration.");

    /// <summary>
    /// Registers a callback invoked once the catalog has collected every module's commands, events, categories and
    /// slots, so dynamic adapters (such as WebAssembly plugin hosts) can resolve registered CLR types by contract name.
    /// </summary>
    /// <param name="callback">Receives the read-only catalog type lookup.</param>
    IModuleBuilder OnCatalogBuilt(Action<ICatalogTypeLookup> callback) => this;

    /// <summary>Registers a manifest-driven partner command (#552, spec <c>docs/specs/wasm-partner-modules.md</c>).</summary>
    /// <param name="definition">Command contract metadata and field schema.</param>
    /// <param name="handler">Pure handler returning a <see cref="Decision"/>.</param>
    IModuleBuilder PartnerCommand(PartnerCommandDefinition definition, Func<PartnerCommand, IReadContext, Decision> handler) =>
        throw new NotSupportedException("This module builder does not support partner commands.");

    /// <summary>Registers a manifest-driven partner event (#552).</summary>
    /// <param name="definition">Event contract metadata, schema version and field schema.</param>
    IModuleBuilder PartnerEvent(PartnerEventDefinition definition) =>
        throw new NotSupportedException("This module builder does not support partner events.");

    /// <summary>Registers a manifest-driven versioned partner record category with optional schema migrations (#552).</summary>
    /// <param name="definition">Record category metadata, schema version, fields and migrations.</param>
    IModuleBuilder PartnerRecord(PartnerRecordDefinition definition) =>
        throw new NotSupportedException("This module builder does not support partner records.");
}

/// <summary>
/// Read-only lookup of registered contract types and slots on a built <c>ModuleCatalog</c>, used by dynamic plugin
/// adapters without coupling them to concrete business module assemblies.
/// </summary>
public interface ICatalogTypeLookup
{
    /// <summary>The state CLR type registered for a stream, record or sync-projection category, or null.</summary>
    /// <param name="category">The stream category.</param>
    Type? StateType(string category);

    /// <summary>True when <paramref name="category"/> is a versioned record category.</summary>
    /// <param name="category">The category.</param>
    bool IsRecord(string category);

    /// <summary>The command CLR type for a contract name, or null.</summary>
    /// <param name="contractName">The command contract name.</param>
    Type? CommandType(string contractName);

    /// <summary>
    /// True when a caller outside the server can send <paramref name="commandName"/>: a module's or a partner's command, or one
    /// of the kernel's that a module offers (<see cref="IModuleBuilder.Surface{TCommand}"/>), and not one that only the platform
    /// sends (<see cref="InternalCommandAttribute"/>). A plugin sends no other (spec <c>docs/specs/wasm-plugin-host.md</c>, WPH38).
    /// </summary>
    /// <param name="commandName">The command contract name.</param>
    bool IsOffered(string commandName) => false;

    /// <summary>The event CLR type for a contract name, or null.</summary>
    /// <param name="contractName">The event contract name.</param>
    Type? EventType(string contractName);

    /// <summary>Describes a registered provider slot, or null when unknown.</summary>
    /// <param name="name">The slot name.</param>
    SlotDescription? DescribeSlot(string name);

    /// <summary>True when an exclusive slot already has a registered provider in the catalog.</summary>
    /// <param name="slotName">The slot name.</param>
    bool HasExclusiveProvider(string slotName);

    /// <summary>True when any installed module already claims defaulter ownership of <paramref name="field"/> on <paramref name="commandName"/>.</summary>
    /// <param name="commandName">The command contract name.</param>
    /// <param name="field">The command field name (case-insensitive).</param>
    bool HasDefaulterFieldClaim(string commandName, string field) => false;

    /// <summary>The request and result CLR types of a registered slot, or null when unknown.</summary>
    /// <param name="slotName">The slot name.</param>
    (SlotMode Mode, Type RequestType, Type ResultType)? SlotTypes(string slotName);

    /// <summary>The partner record definition for <paramref name="category"/>, or null when not a partner record.</summary>
    /// <param name="category">The stream category.</param>
    PartnerRecordDefinition? PartnerRecordOf(string category) => null;

    /// <summary>True when <paramref name="eventName"/> is a registered partner event.</summary>
    /// <param name="eventName">The event contract name.</param>
    bool IsPartnerEvent(string eventName) => false;

    /// <summary>True when <paramref name="commandName"/> is a registered partner command.</summary>
    /// <param name="commandName">The command contract name.</param>
    bool IsPartnerCommand(string commandName) => PartnerCommandOf(commandName) is not null;

    /// <summary>The partner command definition for <paramref name="commandName"/>, or null when not a partner command.</summary>
    /// <param name="commandName">The command contract name.</param>
    PartnerCommandDefinition? PartnerCommandOf(string commandName) => null;
}

/// <summary>
/// A localization pack: the rules, formats and integrations of one country or a group of countries
/// (e.g. a regional pack shared by several country packs). Only localization modules declare packs.
/// </summary>
/// <param name="Code">The pack code: an ISO 3166-1 alpha-2 country code, or a group code.</param>
/// <param name="Name">Display name in English.</param>
/// <param name="DependsOn">Codes of packs this pack builds on; they must be installed too.</param>
public sealed record CountryPack(string Code, string Name, IReadOnlyList<string> DependsOn)
{
    /// <summary>
    /// The version of the pack's setup content (what <c>countrypack.apply</c> records), from 1; null when the pack has no
    /// setup content (spec <c>docs/specs/system-modules.md</c>).
    /// </summary>
    public int? Version { get; init; }
}

/// <summary>
/// What the fold of a multi-event synchronous projection (<see cref="IModuleBuilder.SyncProjection{TState}(string, IReadOnlyCollection{Type}, Func{StreamId, Event, string}, Func{TState, SyncFoldInput, TState})"/>)
/// sees: the event, the stream it is appended to, and that stream's state before and after the event.
/// </summary>
/// <param name="Stream">The stream the event is appended to.</param>
/// <param name="Event">The event.</param>
/// <param name="Before">The stream's state before the event (null for its first event).</param>
/// <param name="After">The stream's state after the event, as its projection folds it.</param>
public sealed record SyncFoldInput(StreamId Stream, Event Event, object? Before, object? After);

/// <summary>How account numbers get their names (<see cref="IModuleBuilder.AccountNames{TState}"/>).</summary>
/// <param name="Module">The module that registered it.</param>
/// <param name="Category">The category of account streams.</param>
/// <param name="StateType">The state type the module named; the catalog checks it is the category's.</param>
/// <param name="Key">The stream key of an account of a company, or null when the number cannot be an account.</param>
/// <param name="Name">The account's name in a state of its stream, or null for no state or no name.</param>
public sealed record AccountNameSource(string Module, string Category, Type StateType, Func<CompanyId, string, string?> Key, Func<object?, string?> Name)
{
    /// <summary>The stream of an account of a company, or null when the number cannot be an account.</summary>
    /// <param name="company">The company.</param>
    /// <param name="account">The account number.</param>
    public StreamId? Stream(CompanyId company, string account) => Key(company, account) is { } key ? StreamId.For(Category, key) : null;
}
