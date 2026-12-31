# Kernel.Abstractions (`src/NewDay.Kernel.Abstractions`)

> The public contract every module, localization, host and test codes against: what a command, event, decision,
> stream, journal entry and typed error are, the hooks a module may register, provider slots, the read context, the
> read surface definitions, and the records of the kernel's own built-in commands. It holds types and pure helpers
> only; nothing here runs a plan or touches a database (that is [Kernel](Kernel.md)). It has no project or package
> dependencies, and its root namespace is `NewDay.Kernel`. Modules reference this project, not the kernel, so a
> module cannot reach the kernel's internals.

**Specs:** [kernel-ids-audit](../../specs/kernel-ids-audit.md), [paged-read-models](../../specs/paged-read-models.md),
[provenance-and-activity-log](../../specs/provenance-and-activity-log.md), [platform-hooks-invites](../../specs/platform-hooks-invites.md),
[system-modules](../../specs/system-modules.md), [slice-4/ui-hints](../../specs/slice-4/ui-hints.md),
[slice-4/custom-fields](../../specs/slice-4/custom-fields.md), [slice-4/policy-engine](../../specs/slice-4/policy-engine.md),
[slice-4/personal-data](../../specs/slice-4/personal-data.md), [slice-4/feature-flags](../../specs/slice-4/feature-flags.md),
[agent-journals](../../specs/agent-journals.md).
**ADRs:** [0001](../../adr/0001-solution-foundation.md), [0006](../../adr/0006-master-data-projections-simulate.md),
[0015](../../adr/0015-list-indexes.md), [0016 UI texts as code attributes](../../adr/0016-ui-texts-as-code-attributes.md),
[0017](../../adr/0017-multi-event-projections-and-follow-up-retries.md), [0018](../../adr/0018-multi-key-sync-projections.md),
[0022](../../adr/0022-record-directories.md), [0023](../../adr/0023-kernel-warnings.md).
**Reference:** the built-in commands it declares are listed under [period](../reference/period.md),
[schedule](../reference/schedule.md), [feature](../reference/feature.md), [policy](../reference/policy.md),
[approval](../reference/approval.md), [notice](../reference/notice.md), [schema](../reference/schema.md) (generated).

## Concepts

- **`Command`** (`Contracts.cs`): `abstract record Command(Guid CommandId)`. Modules declare `sealed record`s with
  `[ContractName("module.verb-noun")]`; the name is the REST route, MCP tool, schema and stored type and never changes.
  `CommandId` is the idempotency key. `[InternalCommand]` marks commands only the platform issues. With
  `ApproverOperation` it names the route operation a person needs to approve the command when it waits for an approval
  (#503: `documents.set-company-logo` only, `ApproverOperationTests` lists them); without it nobody can approve it.
- **Partner contracts (`PartnerContracts.cs`, #552):** `PartnerCommand`, `PartnerEvent`, `PartnerRecordState`,
  `PartnerFieldDefinition`, `PartnerRecordMigration` / `PartnerRecordMigrator` (deterministic sequential schema upcast),
  and `PartnerCommandDefinition` / `PartnerEventDefinition` / `PartnerRecordDefinition` let sandboxed partner modules
  register manifest-driven records, commands and events onto `IModuleBuilder` without CLR types per contract.
  `IPartnerModule` marks a module whose code is a partner's: the kernel lets it write only what it declares itself, also when
  it declares nothing (#1012).
- **UI extensions (`UiExtensions.cs`, `ViewExtensionApplier.cs`, #553):** `RecordSection`, `RecordExtension`,
  `ViewColumnExtension`, `ViewListActionExtension`, `ViewFormSectionExtension`, `ViewExtension`, and pure
  `ViewExtensionApplier.Apply` let modules, Wasm partner manifests and companies add actions, sections and layout
  changes onto generated record, grid and form views through metadata (design rule 5).
- **`Event`**: `abstract record Event`, business data only; stream, version, position and commit time travel in
  `RecordedEvent`.
- **`StreamId`** (`StreamId.cs`): `category/key`; category is lowercase letters, digits, dots and hyphens, key any
  text without `/`. The unit of state, locking and read-set validation.
- **`Decision`** (`Decision.cs`): immutable result of a handler: events (`Emit`, `AndEmit`), record versions (`Save`,
  `AndSave`), journal entries (`Post`, `AndPost`), warnings (`AndWarn`) or errors (`Refuse`). `WithNumber` /
  `WithNumbers` return a pending decision with a pure continuation the kernel calls with the drawn numbers; the
  continuation may run more than once. Since #549 the public overloads take a `ChosenSeries` (one per number), which
  only `Numbering.SeriesFor` makes; the string overloads are internal (visible to the kernel and
  `NewDay.Kernel.Testing`, whose `TestDecisions` gives test modules `Decision.WithNumber(string, …)` back).
- **`IKernel`** (`IKernel.cs`): `SimulateAsync` and `ExecuteAsync` of a `CommandPlan`; both return an
  `ExecutionResult` (plan id, mode, committed, duplicate, `StepResult`s with events, entries, numbers, records,
  warnings, account names, errors and reads, and the `PolicyDecision`, whose `FollowUp` (`PolicyFollowUp`, #562) names
  the sync-reactor follow-up that set the level).
- **`CommandContext`** (`Context.cs`): tenant, company, actor (`Person`, `Agent`, `Plugin`, `System`), correlation id,
  on-behalf-of, provenance, authentication methods, token scopes, sign-in time. Filled from the session, never from the
  payload. `Provenance` (reason and `SourceReference`s) is evidence for the audit trail, never input to a decision.
  Neither holds U+0000, which PostgreSQL `text` and `jsonb` cannot store (#201): `Provenance`'s constructor refuses it in
  the reason, and `SourceReference` refuses it in the id, content hash and label, in the constructor and in the `init`
  accessors (so a `with` copy is checked too), with an `ArgumentException` naming the parameter (`reason`, `Id`,
  `ContentHash`, `Label`). The check runs before blank-text handling, so `"  \0  "` is refused, not dropped. Every other
  character, other control characters included, is kept as given; a surface's `plain-text` rule is separate.
  `ProvenanceText` is the one rule: `HasNul(text)`, and `WithoutNul(text)`, which replaces each U+0000 with U+FFFD
  (`ProvenanceText.Replacement`), same length, otherwise unchanged, for text from outside that is only shown (a
  sender's file name as a label) before it becomes provenance.
- **`TypedError`** (`TypedError.cs`): code, message, field, rule, `SuggestedCommand`, args. `KernelErrorCodes` lists
  the kernel's codes; `ReasonInvalid` (`provenance.invalid-reason`, the envelope's and a schedule's code too) refuses a
  marked command's reason member the rules of `provenance.reason` do not take (#201).
- **Journal** (`Posting.cs`): `Currency`, `Money`, `Dimensions` (four global dimensions and a dimension set id),
  `JournalLine` (account, amount in accounting currency with debit positive, dimensions, tax date, source amount,
  ledger, description, `PartyRef`, `StockRef` — the item and location an inventory line's value belongs to, #140;
  `JournalEntryBuilder.Debit`/`Credit` take it as `stock:`), `JournalEntry` (posting date, lines, document number, description; `Check` refuses
  no lines, mixed currencies, or a ledger not summing to zero), `JournalEntryBuilder`, `UnbalancedEntryException`.
- **Read set** (`Reads.cs`): `IReadContext` with `Get<TState>`, `GetWithVersion<TState>` (the state and the stream's
  version, the number of events it holds or saves for a record, recorded like `Get`; #610), `GetVersion<TState>`, `Use<TState,TValue>` (a value
  read), `Provide(slot, request)`, `Context`; recorded as `VersionRead`, `ValueRead`, `NumberRead`. `GetWithVersion` lets a
  handler compare a version an earlier read saw without folding a counter into the state (a counter added to a fold later
  would be missing from states already stored, so stored and replayed states would differ).
  `Exists(stream)` (#407): whether the stream has state as the command sees it, earlier steps of the plan included,
  without a state type; recorded as a `ValueRead` of the predicate "exists", not the version (a stream an earlier step
  wrote is recorded at its committed version, as `Use` does); a category no module stores state under is false and
  records nothing. It says that a stream has state, not which plan created it: a key that a posting draws from a number
  series can belong to another plan's record by the time the plan is decided again, so naming a record an earlier step
  creates is safe only for keys the caller chooses (#856). `TakesAttachments(category)` (#407): whether a record read of
  an installed module marks the category `RecordReadDefinition.Attachments`; catalog configuration like `DescribeSlot`,
  so it records nothing. Both have defaults, so other implementations of `IReadContext` keep compiling: `Exists` reads
  through `Use`, and `TakesAttachments` throws `NotSupportedException` like `GetWithVersion`, never answering a "no" a
  context without a catalog does not know (`ExistsAndTakesAttachmentsDefaultTests`). The modules' own wrappers
  (`CountingReads` in Inventory, `LoadedReads` in Planning) implement both. `ExistsReadTests` covers the kernel's
  implementation.
  `ICommittedReads.ReadCommittedAsync` runs a read function over committed state outside a command.
  `Prefetch(streams)` is a hint that these streams are about to be read (#786,
  [ADR 0047](../../adr/0047-prefetch-hint.md)): a store that pays a round trip per read loads them together, at most
  `MaxPrefetch` (1000) per call. It records nothing and changes no answer; a stream named and not read has no effect. The
  default implementation does nothing. Plugins cannot call it.

## Streams and state

The project defines the stream ids of the kernel's built-in state; the kernel stores them (see
[Kernel](Kernel.md#streams-and-state)):

| Helper | Stream |
|---|---|
| `Periods.Calendar(company)` | `period/{company}` |
| `NumberSeries.Definition(company, code)` | `number-series.definition/{company}:{code}` |
| `Numbering.Prefixes(company)` | `number-series.prefixes/{company}` |
| `Schedules.Record(company, code)`, `Schedules.Runs(…)` | `schedule/{company}:{code}`, `schedule-run/{company}:{code}` |
| `FeatureFlags.RecordOf(tenant)`, `RingRecordOf(tenant)` | `feature-set/{tenant}`, `release-ring/{tenant}` |
| `Policies.Record(company)` | `policy/{company}` |
| `SecondPerson.Record(company)` | `second-person/{company}` |
| `Approvals.Stream(company, id)`, `Notices.Stream(company, id)` | `approval/{company}:{id}`, `notice/{company}:{id}` |
| `CustomFields.Record(company, entity)` | `schema.fields/{company}:{entity}` |
| `PersonalDataSubject.Stream` | `person-data.subject/{kind}:{id}` |

`DerivedIds` derives UUID version 8 ids from the SHA-256 of `{kind}\n{tenant}\n{parts…}` for ids the kernel and
modules create themselves (pack steps, fiscal-year periods, seed plans, schedule occurrences), so an id names its
tenant; `DerivedIds.IsReserved` lets the gateway refuse client-sent version 8 ids (`kernel.reserved-id`).

## Commands

The project declares, but does not handle, the kernel's built-in commands and events. Handlers are in the kernel.
Each has a `[Label]` in English and Estonian (#1022), also those no surface offers: a history or an approval names them.

| Area | Commands | Events |
|---|---|---|
| Periods (`Periods.cs`) | `period.open`, `period.soft-close`, `period.close`, `period.reopen` (`[RequiresReason]`) | `period.opened`, `period.soft-closed`, `period.closed`, `period.reopened` |
| Number series (`NumberSeries.cs`, `Numbering.cs`) | `number-series.define` (implements `IPersonCommitRule`; `lastSequence` hint), `number-series.index-prefixes` (`[InternalCommand]`, #549) | `number-series.defined` |
| Records (`Records.cs`) | `record.restore-version` | — |
| Schedules (`Schedules.cs`) | `schedule.create`, `schedule.update`, `schedule.pause`, `schedule.resume`, `schedule.record-run` (`[InternalCommand]`) | `schedule.run-recorded` |
| Features (`Features.cs`) | `feature.enable`, `feature.disable`, `release-ring.set` (all `[RequiresReason]`) | — (records) |
| Policies (`Policies.cs`) | `policy.update` (`[RequiresRecentSignIn]`), `policy.set-second-person` (`SecondPerson.cs`, #1107: signed-in person, recent sign-in, reason), `approval.request`, `approval.approve`, `approval.reject` (each `RejectionReason` has a label, `[Option]`, since #116), `notice.dismiss` | `approval.requested` (with `followUps` since #562, `facts`, `PolicyFactsEntry`, since #566, `requestedBySignedInPerson` since #813, and `ownPersonMayApprove` since #1105), `approval.approved`, `approval.rejected`, `notice.raised`, `notice.dismissed` |
| Custom fields (`CustomFields.cs`) | `schema.add-field`, `schema.update-field`, `schema.remove-field` | — (records) |
| Personal data (`PersonalData.cs`) | `person-data.erase`, `person-data.export` (`[RequiresRecentSignIn]`), `person-data.shred-document-key`, `person-data.reapply-erasure` (`[InternalCommand]`) | `person-data.erased`, `person-data.document-key-shredded`, `person-data.exported`, `person-data.erasure-reapplied` |

`PeriodCalendar.Check(calendar, date, command)` says whether a command may post on a date;
`PeriodCalendar.EntryDate(calendar, date, command)` gives the date a cost command's entry posts on: the date, or the
first later day a period (open, or soft-closed allowing the command) accepts it, null when none does. `cost.adjust` and
`production.adjust-cost` share it (review N6).

Error code classes live next to them: `PeriodErrorCodes` (`period.*`), `NumberSeriesErrorCodes`, `RecordErrorCodes`,
`ScheduleErrorCodes`, `FeatureErrorCodes`, `PolicyErrorCodes`, `ApprovalErrorCodes`, `NoticeErrorCodes`,
`CustomFieldErrorCodes`, `PersonalDataErrorCodes` (`personal-data.*`; `personal-data.provider-failed` also comes from
`IPersonalDataExport.FindSubjectsAsync` as a `QueryRefusedException`, #969), `AccessErrorCodes` (`auth.unauthenticated`,
`auth.missing-scope`, `auth.not-permitted`, `auth.no-membership`, `auth.unknown-command`, `auth.company-required`,
`auth.internal-command`).

Command-level attributes: `[RequiresReason]` (persons and services must give a reason; agents always must),
`[RequiresRecentSignIn]` (a person signed in within `Window` = 15 minutes; never as a follow-up),
`[RequiresSignedInPerson(Code, Rule)]` (`PersonOnly.cs`, #813, [ADR 0063](../../adr/0063-person-only-commands.md): only a
person signed in now, i.e. `ActorKind.Person` with a known `SignedInAt` and no window, never as a follow-up, never from a
schedule; refused with the command's own `Code`, `Rule` and optional `Field`, no args; without arguments
`kernel.signed-in-person-required`, rule `signed-in-person`; a follow-up gets `kernel.person-only-in-follow-up`, rule
`person-only-not-follow-up`; helpers `IsOn`, `Of`, `IsSignedInPerson`, `Refusal`, `FollowUpRefusal`; the fourteen
commands that declare it are listed in [Kernel](Kernel.md#commands-only-a-person-signed-in-now-may-run-813-adr-0063)),
`[ClockDate]` (the kernel sets the member to its date), `[ServerFilled]` (left out of the contract, filled by the server),
`[Feature]` (gated by a feature flag), `[ConsequenceClass]` (what the policy engine treats as consequential: the classes of data that
never change by themselves from a document, and `ManualJournal`, #1105, which makes an agent's command always wait),
`[CustomFields]` (the custom values slot), and `ICreatesCompany` (a command that creates a company runs in its context).

## Events

`RecordedEvent` is how committed events reach subscribers and reactors: stream, version, position, command id, contract
name, event and commit time. Nothing in this project consumes events.

## Read side

Definitions the read surface and the web app are generated from (`ReadSurface.cs`, `ListIndexes.cs`,
`ListIndexReads.cs`, `ListPaging.cs`, `ReadModels.cs`, `JournalReads.cs`, `Explain.cs`, `Activity.cs`, `Audit.cs`):

- `RecordReadDefinition` (`GET /records/{entity}/{id}`), `QueryDefinition` (`GET /queries/{name}`),
  `LookupDefinition` (`GET /lookup/{entity}`; `CodesOf` marks a list of standard codes, `HoldsNoCompanyData` one that is answered without a company, #1014), `RelatedList`, `RecordAction`, `RecordDownload`, with field attributes
  `[Reference]`, `[Money]`, `[Importance]`, `[Link]`, `[RecordLink]`, `[ExplainBalance]`, `[ExplainDocument]`,
  `[Filter]`, `[Searchable]`, `[RangeFilter]`, `[Sortable]`, `[FixedCodes]`, `[Option]`, `[Hidden]`,
  `[CommandOptions]`, `[ActorKindField]`. `[Filter]` has `Multiple` (the filter takes several values, sent
  comma-separated; spec filter-pickers FP70) and `Required` (the query needs it before it reads; list-usability-2
  LV80), both false by default; the read itself parses and refuses the values. `QueryDefinition.WithOpenField(member)` names the row member a list row
  opens (the record of the column's reference or `[Link]`; spec operations-web, OW17). `RecordAction` may carry
  `Each` (`RecordActionEach(query, filters, rowPrefill, asked)`): the web reads the list query with the filters
  (`$self` = the record's id) and runs one plan with a step per row, its command prefilled from the row (OW55).
- **Record existence probe (#745).** `RecordReadDefinition.LocateAsync(scope, id)` answers whether one record of the
  scope's company exists and which stream it is, reading state rows of `scope.State` for `scope.Tenant` only and, except
  for the one type below, never running `Read` (which may ask committed reads, provider slots, read models or explain): it
  returns what `Read(scope, id)?.Stream` would. A type that declares no `Locate` gets the key-form probe: the state row of
  `{company}:{key}` in `Category` for the id as sent, then its URI-escaped form, at most two single-row reads, a form
  holding '/' skipped, no scan. A GUID-shaped id is never normalised unless the type says `GuidIds = true` (its read
  parses the id as a GUID and keys it in "D" format); then any spelling the read takes (upper case, "N", braces) is probed
  once, in "D" form. Types that say `GuidIds`: `customer`, `vendor`, `contact`, `opportunity`, `interaction`,
  `sales-quote`, `resource`, `project-entry`, `bank-entry`, `payment-file`, `bank-import-proposal`, `inbox-item` and
  `inbound-e-invoice`; free-form ids keyed as sent (`planning-proposal-set`, partner WebAssembly records, keyed
  `{company}:{id}`) do not. The key-form probe matches a read that keys by the id, by the id escaped, or by the id
  unescaped and escaped again, for the id as `RecordLink.Of` gives it and its escaped spelling. A type whose read maps ids
  otherwise declares `Locate`, usually with `RecordReadDefinition.LocateRows(candidates, exists)` (the state row of each
  candidate stream in the read's order, the first whose state exists and is accepted). A type whose key does not start
  with `{company}:` must declare one. Types that declare `Locate`: `stock-lot` (raw, then unescaped `{item}:{lot}`, shared
  with the read), `bom` (alternative 1 by one row read, else the first alternative of the item from a bounded scan, as the
  read orders them), `production-order` and `production-posting` (raw, then unescaped), `accounting-period` (a row of the
  company's period calendar, a stream outside its category), `fiscal-year` (the fiscal year's finance row, shown at its
  year-end stream), `project-billing-settings` (one record per company keyed by the company alone: every id),
  `tax-treatment-mapping` (`eu` and `non-eu` only) and `company-bank-account` and `bank-statement` (key parts escaped as
  sent, never unescaped first). The one exception to "never runs the read" is `definition.LocatedByRead(first)`: it runs
  the state-row probe `first` and, when that locates nothing, the full read, a read that fails for its own reason meaning
  "not located" (null); a fault of the platform (`PlatformFaults`) comes out (#1062). Only `tax-return-start` uses it: a return whose first period was recorded is located from its state row; a
  return its localization defines but nobody changed (a company created before first periods were recorded) has no row,
  and its read answers it through committed reads and the definitions slot. The probe is what provenance sources and the
  activity log's record filter use (Contracts, Kernel). The conformance test over the three demo companies
  (`NewDay.DemoData.Tests` `RecordProbeConformance`) compares probe and read for the record types that have state rows
  under `{company}:` in their own category, for several spellings of each id; types keyed otherwise (`accounting-period`,
  `project-billing-settings`) rely on their declared `Locate`, covered by review and their reads' shared helpers.
- `IStateStore` (states, list index pages, last numbers), `ReadScope` (with `Committed`, the kernel's
  `ICommittedReads` for a read that asks a provider slot; the read endpoints set it), `RecordSnapshot` (with optional `Streams` for multi-stream records, #528), `QueryRequest`/`QueryPage` (with optional `Summary`, #538), `BalanceTarget.WithoutCostObject` and `AccountCostObjectBalance` / `IExplainService.AccountCostObjectBalancesAsync`, refusals
  `QueryRefusedException` and `ReadLimitExceededException`.
- `ListIndexEntry` (partition, sort key), `ListIndexRead`, `ListKeys` and `ListIndexReads` (shared paging rules).
  `ListIndexPage.SortKeys` gives each row's index sort key, so an index with several entries per stream (the stock
  ledger, one per line) can page through `PageAsync` with its query-bound cursor.
- `IReadModelRows<TRow>`, `IReadModelStore`, `ReadModelStatus`.
- `JournalLineQuery`, `JournalReadBatch`, `PeriodBalanceQuery` and their rows (the balance projection reads).
- `IExplainService`, `IRecordHistory` (`HistoryRequest.IncludeFreeText`: the commands' reasons, and the reason and source labels
  an approval keeps of its plan), `ExplainRequest` with targets `BalanceTarget` (also `BalanceTarget.Stock`: an
  account's lines of one stock reference; `BalanceTarget.CostObject`: the lines of one cost object, ADR 0039; `BalanceTarget.CommandId`: the entries
  one command posted, erratum E86), `EntryTarget`,
  `JournalLineTarget`, `DocumentTarget`, the `Explanation` model, `ILineExplainer`. `LineExplainContext.DescribeSlot`
  (init, set by the kernel's explain service) describes a slot as the catalog knows it, and `RuleProviderTitle(slot,
  provider)` gives a rule provider's English title or its raw name, so a fact can name who answered a decision rule
  (#549, `document.due-date-rule`). `StockBalancesAsync(context,
  account)` returns `StockBalances`: the account's balance per stock reference and the part without one (the
  inventory setup page's legacy balance, spec inventory).
- `AuditRecord` with `AuditRead`s and `PolicyDecisionRecord`s; `ActivityQuery`/`ActivityPage`. Since #324
  `AuditRecord.Warnings` keeps the step's warnings (init, default empty), `ActivityQuery.HasWarnings` filters on them,
  and `CommandTrace.Warnings` / `RecordChange.Warnings` return them in explain and history
  ([command-warnings](../../specs/command-warnings.md), ADR 0023). `[Warnings]` (`ReadSurface.cs`) marks a read member
  that is a list of `TypedError` to show with the shared warning renderer; `PersonalDataErrorCodes.InWarning`
  (`personal-data.in-warning`) is the refusal of a warning that would store a sealed value.
- `[KeepWhenEmpty]` (`ReadSurface.cs`, #517) marks an optional lines member of a command whose empty list means "keep
  the stored lines": the web leaves an empty grid out instead of sending `[]` (`production.change-order`'s components
  and operations).
- `[StoredErrors]` (`ReadSurface.cs`, #748) marks a read member that lists stored errors (the members of `StoredError`:
  code, field, rule, args, suggested command; e.g. a contract's billing errors): a record shows each by its catalogue
  text and next step in the reader's language, filled from its args, never as a table of codes.

Contract metadata attributes used by the generator (`ContractMetadata.cs`, `UiHints.cs`, `ServerTexts.cs`):
`[Label]`, `[Hint]`, `[MaxTextLength]`, `[Scale]`, `[RequiredInContract]`, `[OptionalInContract]`, `[FieldGroup]`,
`[GroupLabel]`, `[Widget]`, `[NewId]`, `[RequiredUnless]`, `[HiddenItemMembers]`, and on error code constants `[Text]`,
`[NextStep]`, `[ArgText]`, `[FactKind]`, `[FactValue]`, `[Keywords]`. `Optional<T>` distinguishes "not given" from "null"
in update commands. `[RequiredUnless(members)]` (#468) says an optional member must be filled in a form while none of the
named members of its record has a value (a purchase line's account unless it names a receipt, return or charge);
`[HiddenItemMembers(members)]` (#468) on a list of records hides those members of its items in that command only (the
standalone purchase credit memo's receipt cells). Both take `nameof` names and refuse an empty list.

## Extension points

What a module can register (`IModuleBuilder`, `Modules.cs`):

| Method | What it registers |
|---|---|
| `Handle<T>` | the one handler of a command |
| `Event<T>` | an event type |
| `Projection<TState>(category, apply)` | the fold of an event stream category |
| `Record<TState>(category)` | a versioned master-data category |
| `InternalRecord<TState>(category)` | rows saved whole like records but not master data: no restore, a history with no changes (ADR 0038); defaults to `Record` |
| `RecordDirectory`, `RecordProjection` | rows listing a group's record keys; rows folded from record versions |
| `SyncProjection` (3 overloads), `SyncProjectionByKeys` | rows folded from events in the commit, keyed by the event, the stream, or several keys |
| `ReadModel<TRow>(name, version, apply)` | an asynchronous read model |
| `ListIndex<TState>` | sorted, partitioned list entries over a category's states |
| `Search(definition)` | a record type's source for the global search ([below](#global-search-122)) |
| `Default`, `Validate`, `Contribute` | command hooks (any module, any command); `Default` supports declared field ownership for conflict checks; `Validate` supports `ValidatorMode` (`Enforcing`, `Advisory`) |
| `Provide`, `DeclareSlot` | a provider for a slot (exclusive or chained), or declaring slot types without filling it yet |
| `ValidateByName`, `DefaultByName`, `ContributeByName`, `ProvideByName`, `RuleByName`, `ReactByName`, `OnCatalogBuilt` | by-contract-name hook registration and `ICatalogTypeLookup` for dynamic/Wasm plugin adapters (#35) |
| `React` (sync or async) | an event reactor |
| `Explain(ILineExplainer)` | facts on explained journal lines |
| `AccountNames` | how account numbers get names (one module) |
| `Surface<T>`, `PeriodOpener<T>`, `ScheduledInput<T>` | offer a kernel command; name the period opener; members a scheduled input fills |
| `RecordRead`, `Query`, `Lookup`, `View`, `ViewKeywords`, `ExtendRecord`, `SourceKind`, `Endpoint` | the read surface and declared HTTP endpoints |

`EndpointContract` (`EndpointContracts.cs`) declares a module's HTTP route: method, path, operation id, records of the
body, answer and query (`Query`), path parameters, refusals, the route operation that authorizes it (`Operation`) and
whether agents may use it (`AgentReadable`). Since [mcp-parity](../../specs/mcp-parity.md) decision 8 (#578) it has four
more init members, all optional: `Command` (the command whose permission authorizes the route instead of a route
operation), `AgentWritable` (a POST that changes state only through commands: an MCP tool that is not read-only),
`Upload` (`EndpointUpload(Field, MaxBytes, Form)`: a multipart file and the record of the other form fields) and
`Binary` (`EndpointBinary(MediaTypes)`: the 200 answer is a file). `OperationLabels` says in each language what the
operation is called where a person reads of it (approval-review-card RVA37, #116); the operation of an
`InternalCommandAttribute.ApproverOperation` needs it. The catalog's checks are in Kernel.md. `MetaTools`
(`Access.cs`) names the non-command MCP tools: `simulate`, `explain`, `execute_plan`.
| `CountryPack`, `About`, `ExtensionPoint`, `Provides`, `CompanyCountryPacks` | packs and the System and modules page |

Hook interfaces (`Hooks.cs`): `ICommandHandler<T>`, `ICommandDefaulter<T>`, `ICommandValidator<T>`, `IContributor<T>`
(returns a `Contribution`: events, journal entries, errors and, since manufacturing M4 (#523, erratum E65), `Records`,
versions of the contributing module's own records that the kernel saves and checks as a handler's), `IProvider<TReq,TRes>`, `IChainedProvider<TReq,TRes>`, `ISyncReactor<TEvent>`,
`IAsyncReactor<TEvent>`. All but the async reactor must be pure. Provider slots: `ProviderSlot.Exclusive(name)` and
`ProviderSlot.Chained(name, initial)`; slot names follow the contract name format. A chained slot whose answers protect
something also gives `keeps` (#909): the `KeptAnswer(name, weight)`s an answer reports, which no later provider may take
back or weaken (`KeepsEarlierAnswers`, `CheckKept`; `KeptAnswer.OfErrors` for errors by code and field). The kernel checks
it after each step (`kernel.provider-dropped-answer`, `kernel.provider-answer-invalid`, see [Kernel](Kernel.md#extension-points)). Here `period.close-blockers`
keeps every blocker, a hard one hard; `person-data.subjects` that the subject is a natural person, and every linked
subject; `company.member` that a membership is revoked. Slots declared here:
`PeriodSlots.CloseBlockers` (`period.close-blockers`), `PersonalDataSlots` (`person-data.subjects`,
`person-data.retention`), `CompanyTime` (`company.time-zone`, `company.default-time-zone`), and `KernelSlots.CompanyMember`
(`company.member`, chained from null, #140 A2): `CompanyMemberRequest(company, personId)` → `CompanyMembership(personId,
status)` with `MembershipStatus` `Active` or `Revoked`, answered by the host's identity module (a test registers a fixed
list, in a module marked `IHostModule`). `HostSlots` (`HostSlots.cs`, [inventory](../../specs/inventory.md) erratum #945) is the
closed list of slots only the host fills, `company.member` today: `IHostModule` marks a module as the host's, which is a
statement about trusted in-process code and not a protection against hostile .NET code. `KernelSlots.PersonLookup` (`person`) names the person picker lookup the host registers, for `[Reference]` on
person-id fields (inventory counts' `countedBy`).

A person's data export is read with `IPersonalDataExport` (`PersonalData.cs`): a `PersonalDataExportDocument` of
`PersonalDataItem`s. `At` is set for the reason and source labels of a command only: the time it was committed (#815).

Platform seams (`Platform.cs`, `Access.cs`, `Schedules.cs`): `IBlobStore` (with `BlobKey`), `ISecretStore`,
`ICommandAccess` (the host's authorizer; `AccessDecision`), `ISchedulePrincipals` (may a schedule's principal, or via `RefusalOfAsync` whoever asked for a plan that approves another approval, run a command now, #921), `IScheduledInput` (its result
`ScheduledInputResult`: a filled command, errors, or since planning P3 `Nothing(reason)` with the reason as `Skip`),
`IPersonalDataKeyStore`, `IPersonalDataErasureLog`. Each has a local implementation in the host or the kernel, so
nothing needs Azure.

## Workers and integrations

None.

## Invariants

- A contract name is lowercase dot-separated segments (`^[a-z][a-z0-9-]*(\.[a-z][a-z0-9-]*)+$`); checked in the
  attribute's constructor.
- A plan has at least one command and distinct command ids (`CommandPlan` constructor).
- A plan takes at most `CommandPlan.DefaultMaxSteps` (250, reactor follow-ups included; 100 before ADR 0032) steps by
  default. A kernel that knows its own limit implements `IPlanLimits.MaxSteps`, which the UI metadata states as
  `limits.planMaxSteps` so a client never copies the number (spec operations-web OW58, OW59).
- A plan touches at most `CommandPlan.DefaultMaxPlanFootprint` (5,000) distinct names by default (streams read or
  written, records, synchronous rows, number series, the period calendar; #318, spec period-close decision 17); a
  kernel reports its own as `IPlanLimits.MaxPlanFootprint` (not in the UI metadata). Over it a plan is refused
  `kernel.plan-too-large`; a full database lock table gives `kernel.locks-exhausted` (decision 18). Both codes are in
  `KernelErrorCodes` with en/et texts. `PlanFootprintExceededException` (`Rules.cs`, with `Limit`) is how the kernel
  stops a read past the limit; rule providers, policy facts and the Wasm host let it through (see Kernel.md).
- `CommandPlan.AddOnly` and `[AddOnlyPlan]` (#505): the kernel refuses `kernel.add-only-violation`,
  `kernel.add-only-plan-required` and `kernel.add-only-plan-invalid` (`TypedError`, en/et texts); see Kernel.md.
  `AppliedCountryPack` carries `Auto` (`AppliedPackAutoUpdate`: from and to version, `PackAddition`s, held keys,
  `PackReason`s, acknowledged) and `HeldNow` for the System modules page. The vouched source kind `country-pack`
  (`SourceKindDefinition.Vouched`) names the pack version an automatic update came from.
- A `Decision` is immutable; nothing can be added to a refused or pending decision; a continuation may not ask for
  more numbers.
- `JournalEntry` cannot be built unbalanced (`UnbalancedEntryException`).

Tests: `tests/NewDay.Kernel.Tests/PrimitiveTests.cs`, `DecisionWarningTests.cs`, `DerivedIdTests.cs`,
`DerivedIdPinTests.cs`, `CompanyTimeTests.cs`.

## Synchronous projections that keep their versions (#151)

`IModuleBuilder.SyncProjectionByKeys<TState>(category, eventTypes, keys, apply, keepVersions = false)` registers a
synchronous projection that folds several event types, each event changing the rows of the keys it gives. With
`keepVersions` the kernel keeps every version of every row, so `LoadVersion` answers for them as for records (ADR 0036).

Since #318 (spec [period close](../../specs/slice-4/period-close.md) decision 20) an overload takes a key function
and a fold of `SyncFoldInput` (the stream, the event, and the stream's state before and after it): the keys may depend
on the state, so an event can move an item between rows, and an event that changes nothing a row stores gives no key
and writes no row. Same guarantees as the other synchronous projections (commit-time fold, read set, identical
replay); no `keepVersions`.

## Cost objects on journal lines (#151)

`JournalLine` has two trailing optional members: `CostObject` (`CostObjectRef(Kind, Id)`, kind `production-order` from
`CostObjectKinds`), which names what a line's amount belongs to so WIP is totalled per production order, and
`EarlierSale`, set on cost adjustment lines on cost of goods sold that adjust a sale of an earlier period.

## Closing entries (#71, ADR 0040)

Spec: [year-end close](../../specs/year-end-close.md), increment A.

- `JournalEntry.Closing` marks a closing entry; `Reverse` keeps it. `IModuleBuilder.ClosingEntries<TCommand>()`
  registers the commands allowed to post one (the kernel refuses others with `kernel.closing-entry-not-allowed`).
- `ClosingEntries` (`Include`, `Exclude`, `Only`) is a parameter of `JournalLineQuery`, `PeriodBalanceQuery` and
  `BalanceTarget`; `ClosingEntriesModes.Counts` says whether an entry counts. `JournalLineRow`, `PeriodBalance`,
  `ExplainedEntry` and `ExplainedLine` carry the mark.
- `IReadContext.LedgerBalances(from, to, closingEntries)` gives a handler the non-zero net per (account, global slots)
  of the primary ledger, sorted, as `LedgerBalanceRows`, recorded as `LedgerBalanceRead` with a canonical text and its
  SHA-256 for the audit trail. Read contexts that do not read balances throw `NotSupportedException`.

## The kind of an entry (#277, ADR 0044)

Spec: [payments §6, "The entry says what kind it is"](../../specs/slice-2/payments.md); decision record
[ADR 0044](../../adr/0044-journal-entry-kind.md).

- `JournalEntry.Kind` is an optional code the posting module owns (for example `payments.payment`), the constructor's
  last optional parameter after `closing`. The kernel stores it, returns it on every read and gives it no meaning.
  `Reverse` keeps it, as it keeps `Closing`; `JournalEntryBuilder.Kind(code)` sets it.
- **Form.** Only null means "no kind". Anything else must match `^[a-z][a-z0-9-]*(\.[a-z][a-z0-9-]*)+$` (ASCII, no
  trailing newline) and be at most 64 characters; the constructor (and so `JournalEntryBuilder.Build`) throws
  `ArgumentException` otherwise, after the balance check. An empty or whitespace kind is malformed.
- `ExplainedEntry.Kind` carries it on explain. `JournalLine`, `JournalLineRow`, `ExplainedLine` and `PeriodBalance` do
  not.
- **Known limit.** The kernel does not check that the first segment names the module that built the entry: a module
  can post entries inside another module's command (payments in a credit memo command).

## Decision rules and rule bindings (#549, ADR 0041)

Spec: [rule bindings](../../specs/rule-bindings.md); decision record [ADR 0041](../../adr/0041-replaceable-decision-rules.md).

- **Declaring a rule.** `IModuleBuilder.DecisionRule(slot, title, description)` marks a chained slot whose initial
  value is the built-in rule as a decision rule: a company may bind it to a named provider. The request implements
  `IRuleRequest` (it names its `Company`); request and result are sealed records with a `[ContractName]` and no
  `double`, `float`, `object`, delegate or interface member other than `IReadOnlyList<T>` and
  `IReadOnlyDictionary<string, T>`, because their schemas are published. `ProviderSlot.Chained(name, initial, check)`
  takes an optional result check (`Check(request, result)`, null when valid) that runs after every provider step.
- **Providers.** `IModuleBuilder.Rule(slot, RuleProviderDefinition, provider)` registers a named provider (name, title,
  description); it runs only for a company whose binding names it. `Provide(slot, provider, Refinement.Ordinary)` runs
  before the bound provider and `Refinement.Statutory` after it, for every company; a plain `Provide` on a rule is an
  ordinary refinement. A provider may implement `IRulePrefetch<TRequest>` to name the streams it will read, so a
  read-side session loads them in one batch.
- **Binding.** `SetRuleBinding` (`rule-binding.set`: `slot`, `provider`, optional `reason` of at most `RuleBindings.MaxReasonLength` = 200 characters, carried as `maxLength`)
  sets the versioned kernel record `RuleBindings.RecordOf(company, slot)` = `rule-binding/{company:D}:{slot}`, state
  `RuleBindingState(Slot, Provider)`; `RuleBindings.BuiltIn` (`built-in`) names the built-in rule. Errors:
  `RuleBindingErrorCodes` (`rule-binding.needs-person`, `slot-unknown`, `slot-not-bindable`, `provider-unknown`,
  `reason-too-long`, `restore-not-supported`) and the kernel codes `kernel.rule-company-mismatch`,
  `kernel.rule-provider-missing`, `kernel.rule-provider-failed`, `kernel.rule-result-invalid`,
  `kernel.rule-reads-exceeded`, each with en/et text and a suggested `rule-binding.set`.
- **Exceptions.** `RuleRefusedException` carries a rule's `TypedError`; `StreamNotLoadedException` (now shared, public)
  says a read-side view has not loaded a stream yet. Both pass through every provider step untouched, as do
  `MissingProviderException` and `OperationCanceledException`. `PlatformFaults.Is` names what the plugin host, the rule
  engine, a policy's figures, the search for a person and the look-up of a source (#1062) let through because it is not the hook's fault: these signals, a database error or timeout and a
  lost key (#1026). A pattern that takes too long to match (`RegexMatchTimeoutException`) is not among them.
- **Read side.** `ReadScope.Rules` (`IReadSideRules`) opens an `IRuleSession` for the slots a read-side computation
  asks: `IsBuiltIn`, `BoundProvider` (the provider the binding loaded at open names; null for none or `built-in`; #549),
  `NeedsDiscovery`, `BeginPass`, `Provide`, `LoadPendingAsync` and `Reads`. Null means the built-in
  rule plus refinements and no bindings. `IReadContext.DescribeSlot(name)` returns a `SlotDescription` (mode, whether
  it is a rule, its named providers, and since #549 `RuleProviderTitles`: each named provider's title per language,
  null when the slot has none), null by default.
- **The number series rule** (`Numbering.cs`; [reservation, due date and numbering rules](../../specs/reservation-due-date-numbering-rules.md)
  Model §3). `KernelSlots.SeriesChoice` = `numbering.series` (`NumberSeriesRequest`: company, document kind, default
  series, command, document date, posting date, party, location, currency; `NumberSeriesResult(Series)`), with the
  check `Numbering.Check` (the default or `{default}.{suffix}`). `reads.SeriesFor(request)` asks it and returns a
  `ChosenSeries`; an answer other than the default must be listed as `Member` in `number-series.prefixes/{company}`
  (`NumberSeriesPrefixesState`, `NumberSeriesPrefix`, `NumberSeriesKind`), else it throws `RuleRefusedException`
  (`kernel.rule-result-invalid`, problem `Numbering.NotCheckedMember`). `Numbering.Collide`, `IsMemberCode`,
  `InFamily` and `TryFindCollision` are the family rules the kernel's `number-series.define` uses; new error codes
  `number-series.prefix-collides` and `number-series.prefixes-not-indexed`.
- **`IPersonCommitRule` (`PersonCommitRule.cs`, #549 decision 26).** A command that only a person commits in some cases
  implements `TypedError? PersonRequired()`: pure, from the command's own members, never throws. The kernel evaluates it
  for agent and plugin run contexts (execute refuses before any hook; simulate adds the error as a warning, also on a
  refused step, `StepResult.Warnings`). `DefineNumberSeries` implements it with `number-series.needs-person` (field
  `code` for a member, else `lastSequence`; rule `person-required`).

## Derived policy facts (#566)

Spec [policy-order-totals](../../specs/policy-order-totals.md). `IPolicyFacts<TCommand, TFacts>` (`PolicyFacts.cs`):
`TFacts Derive(TCommand decided, IReadContext reads)`, pure, reads through the context. `IModuleBuilder.PolicyFacts`
registers one on a command; it is an interface member without a default (the kernel's catalog builder implements it).
`PolicyFactsEntry` is a stored facts record of an approval; `ApprovalRequested`, `ApprovalState` and `RequestApproval`
carry `Facts`. `ApprovalRequested` and `ApprovalState` also carry `RequestedBySignedInPerson` (#813, trailing and
optional): true when a person signed in asked, false otherwise, null on an approval stored before it, which never runs
a command declared `[RequiresSignedInPerson]`. Since #1105 both also carry `OwnPersonMayApprove` (trailing and optional; null
means no), and `Approvals.OwnPersonMayApprove(approval, actor)` answers whether this actor is the person the asking agent acts
for and may approve the waiting request: the kernel and the read of a request ask the same question. `RequestApproval` does
not carry either flag. New codes: `ApprovalErrorCodes.FactsChanged` (`approval.facts-changed`) and
`KernelErrorCodes.PolicyFactsFailed` (`kernel.policy-facts-failed`), with en and et texts.

## Whether a company needs a second person (#1107)

Spec: [second-person-setting](../../specs/second-person-setting.md). `SecondPersonState(Required)` is the record; `SecondPerson.IsRequired(reads,
company)` is how every rule asks. No record means required, and the read is recorded also when there is none, so a setting
committed meanwhile makes the kernel decide again. `Approvals.IsOwn(approval, actor)` says whether a request is the actor's or
their agent's, and `Approvals.OwnMayApprove(approval, actor, secondPersonRequired)` whether they may approve it: the read of a
request uses both.

## Whole-word matching of personal data (#508)

Spec [invoice-line-person-names](../../specs/invoice-line-person-names.md) (decision 10). `PersonalDataText.ContainsWords(text, value)`: true when `value` occurs in `text` as whole
words (the characters on either side are not letters or digits; ordinal, case-insensitive, any culture's letters;
empty value gives false). Used by the kernel's personal-data checks and by the check of `projects.invoice-line-text`.

## Read trust attributes (#576)

Spec [agent-redaction](../../specs/agent-redaction.md), [ADR 0042](../../adr/0042-untrusted-text-for-persons-only.md). `[UntrustedText(source)]` marks a member whose text came from outside (a file, an e-mail, a bank
statement, an e-invoice); `[AgentVisible(reason)]` marks a member or type every reader may see
(`TrustReasons.CompanyText` for text entered by a principal or built by the system). The architecture tests require
every text member of a read type to carry one of them. `[StoredArguments(commandMember)]` marks a JSON member that holds the
fields of the command named by that sibling (`ScheduledStep.Arguments`), or a text member that holds them as JSON text
(`ScheduleStepView.Arguments`): a redacted reader gets them by that command's own
markers, or not at all. It says nothing about personal data, unlike `[PersonalDataCommand]`, which does the same for a
whole stored command (`ProposedStep.Input`) and also tells what to seal. `ReadScope.SeesUntrustedText` and
`QueryRequest.SeesUntrustedText` default to false (fail closed); `ListPaging` searches untrusted members only when it is
true, and `QueryRequest.Visible(v)` returns null otherwise. `RecordAction.PersonOnly` marks an action a redacted reader
does not get. `TypedError.QuotesOutside` (set by `UntrustedErrors.QuotesOutsideText()`, not part of equality or the
wire) marks an error whose message quotes an outside file. `SourceIds.OfEmail` stores an e-mail source id as
`sha256:` plus the hex SHA-256 of its Message-ID; `SourceIds.Shown` maps any other stored e-mail id (an older raw one, or one that only starts with `sha256:`) to that form on read.
`Provenance.Reason` and `SourceReference.Label` are untrusted.

## Archived companies (#699, [ADR 0043](../../adr/0043-company-archive-gate.md))

`CompanyArchive.cs` ([company-archive](../../specs/company-archive.md)): the commands `ArchiveCompany` (`company.archive`) and `UnarchiveCompany`
(`company.unarchive`), both `[RequiresReason]` with no company id, and `UnarchiveCompany` also
`[RequiresSignedInPerson(CompanyArchiveErrorCodes.UnarchiveNeedsPerson, "person-required")]` (#859: the kernel refuses
anyone but a person signed in now before the handler); the record state `CompanyArchiveState(Archived)`;
`[AllowedInArchivedCompany]` (`IsOn(Type)`), which only kernel commands may carry (the two archive commands,
`person-data.erase`, `person-data.export`; the answer to a waiting request to unarchive passes the gate without it, #885);
`CompanyArchiveErrorCodes` (`company.archived`,
`company.unarchive-needs-person`, `company.archive-restore-not-supported`, `company.nobody-can-unarchive` and the warning
`company.unarchive-depends-on-policy` (#994), with en/et texts and next steps). The
static `CompanyArchive` gives the record id (`company-archive/{company}`), `IsArchived(reads, company)` (a value read
inside a handler or the gate, so it joins the read set), the gate's error, and for passes outside a handler
`ArchivedAsync` (every archived company of a tenant, paged), `IsArchivedAsync` and `LeaveArchivedOutAsync` (the one
filter every pass the system starts on its own uses).

## Transient results (#318)

`ExecutionResult.IsTransient`: true when the plan did not commit and a step has a `kernel.locks-exhausted` error
([period close](../../specs/slice-4/period-close.md) decision 18, "as with a conflict"); false for a commit, a duplicate, a simulation that succeeded and every other refusal,
`kernel.plan-too-large` included. `TransientResultException` (standard constructors, plus one from the result, which it
keeps as `Result`) and `TransientResultException.ThrowIfTransient(result)` are how a worker that records refusals for
good hands such a result back to its subscriber for a redelivery; see [Kernel](Kernel.md).

## Known limits and follow-ups

- `ActorKind.Plugin` exists but no plugin runtime does.
- `JournalLine.Ledger` is reserved for parallel ledgers; only the primary ledger (`null`) is used.
- `IAsyncReactor` is declared but not dispatched by the server (see [Kernel](Kernel.md#known-limits-and-follow-ups)).

## Language-aware order and accent-insensitive search (#327)

Spec [list-usability-2 section 7](../../specs/list-usability-2.md); index rebuilds per [ADR 0015](../../adr/0015-list-indexes.md) item 4.

- **`TextCollation`**: a named, pure function from a text to a sort key whose code point order (`ListIndexOrder`,
  PostgreSQL `COLLATE "C"`) is a language's alphabetical order, case ignored; a key never holds a C0 control
  character (NUL, `ListKeys.Separator`, `ListKeys.FixedMark`; #752). The core ships only `TextCollation.Invariant` (name `invariant`), whose key is exactly
  `ListKeys.Text` (upper-cased invariant, ordinal), so a company without a language collation keeps today's order. The
  core names no language.
- **Slot `company.collation`** (`TextCollations.Company`, chained, request `CompanyCollationRequest(Company)`, initial
  `TextCollation.Invariant`): a localization pack answers for the companies of its country; a later provider wins.
- **Collated list indexes**: `IModuleBuilder.ListIndex<TState>(name, version, category, (stream, state, collation) => …)`
  gives the entries function the collation of the stream's company (resolved by the kernel when it writes entries). The
  default interface implementation passes the invariant collation. Keys spell names with
  `ListKeys.Text(text, collation)` and `ListKeys.PersonalText(text, collation)` (three-character prefix of a person's
  name, personal-data decision 3); with the invariant collation both equal the one-argument forms (`PersonalText` exactly for a composed text).
- **Accent-insensitive search**: `ListKeys.SearchFold` removes the marks Unicode canonical decomposition (NFD) separates
  and upper-cases (`Põhja` → `POHJA`); letters without a decomposition (ø, ł, æ, ß) stay. `SearchText`, `Matches`,
  `SearchMatches` and the lookup word keys (`SearchKeys`, `Lookup`, `PersonalLookup`) are folded, so a search without
  accents finds accented names and a lookup search stays a prefix read; the word-start rule is unchanged.
- **Lists sorted in memory**: `ReadScope.Collation` (set by the read endpoints per read) and
  `ReadScope.CollationAsync` (that, else the slot over `Committed`, else invariant). `ListPaging.Page` sorts text
  columns with `ReadScope.Collation` (invariant when unset).

Review of #327 ([list-usability-2 section 7](../../specs/list-usability-2.md)): `TextCollation.Version` (1 unless given; raise it with any change of a key) and
`ITextCollationSource` (a provider names the collations it may answer), which the kernel fingerprints so collated indexes
are rebuilt when a collation changes. The slot's documentation says a provider and its collation are pure in-process
code (no WebAssembly provider), read only data that never changes for a company (its country: the reads are not part
of a command's read set or locks), and never put a C0 control character (NUL, `ListKeys.Separator`, the mark) in a key. `ListKeys.PersonalText(text,
collation)` composes the text (NFC) before it cuts the three-character prefix, so a decomposed name has the composed
name's key. In-memory cursors (`ListPaging`) are bound to the scope's collation when it is not the invariant one, so a
cursor of another order is refused instead of skipping or repeating rows. `ListKeys.Matches` and `SearchMatches` fold
the query once and each field once.

## Fixed-format key segments (#752)

Spec [personal-data "Added for #752"](../../specs/slice-4/personal-data.md) (decision 13, PD92-PD100); how the kernel
uses the marks: [Kernel](Kernel.md#fixed-format-key-segments-and-the-personal-data-checks-752).

- **`ListKeys.FixedMark`** (U+0003) closes each run of digits a helper writes that is not personal data, a *closed run*
  `␃digits␃`: `Date` → `␃2026-11-05␃`, `DateDescending` → `␃` seven digits `␃`, `Moment` → `␃` 19 digits `␃`, `Number`
  → the text part with each digit run closed, the separator, the padded digits closed (`SI-150` →
  `SI-␁␃0000000000000000150␃`, `2026/150` → `␃2026␃/␁␃…150␃`). The mark sorts above `Separator` and the character
  `RangeEnd` appends and below every printable character, so a helper's keys keep their order and date ranges
  `[Date(from), RangeEnd(Date(to)))` still hold exactly their keys. The helpers are for keys only: a row, an id or a
  lookup option's text shows a date as plain ISO (`yyyy-MM-dd`).
- **`ListKeys.FormatVersion`** (2; 1 before #752) is the key format, part of what the PostgreSQL kernel records an
  index as built from, so a change rebuilds every index once.
- **C0 cleaning.** `Text`, `Id`, `Filter`, `PersonalText`, `SearchKeys`, `SearchText`, `SearchFold`, `LookupPrefix`,
  `Lookup`, `PersonalLookup` and the text part of `Number` replace every C0 control character of their input with a
  space (before: NUL and the separator); the collated `Text(text, collation)` and `PersonalText(text, collation)` clean
  the text before the collation keys it. **`Join`** keeps each part's separators and closed runs (`␃`, digits and
  hyphens, `␃`) and replaces any other control character and any stray mark with a space; it never throws (a GS1 lot
  `L␝01` is keyed `L 01`). Inventory's lot lookup now joins its display keys with `Join`.
- **Lookup keys.** `SearchKeys` (and so `Lookup` and `PersonalLookup`) closes every digit run of the id key
  (`SI-␃10115␃`); an id in GUID form (`D`, 36 characters) stays unmarked. A word key of the label or detail closes its
  runs only when the id's key holds every run in it (`10115 Tallinn` of SI-10115); a word with any other run (a phone
  shown in a detail, or `SO-5 2026-11-05` of SH-5, which mixes the id's run with a date's) stays as typed, so a search
  across both runs finds it and the personal-data check searches it in full. `PersonalLookup` cuts word keys at three characters other than the mark
  and leaves the run it cuts open (`␃101`, `␃123`).
- **`ListKeys.LookupPrefix(text)`**: trimmed and folded as `SearchText`, every digit run closed but the one that ends
  the text (`SI-101` → `SI-␃101`, a prefix of `SI-␃10115␃`). `ListIndexReads.LookupCoreAsync` reads the word keys under
  it and, when it differs, under the unmarked `SearchText` too (a run in a label or detail that the id does not hold is
  stored unmarked); the personal fallback reads both three-character prefixes. `SearchText`, `Matches` and
  `SearchMatches` are unchanged. `LookupPrefix` is for reads only: it ends in an open run, so a key built from it could
  close that run around digits written after it (only `ListIndexReads.cs` calls it, a PD97 lint).
- **The helpers are for list index keys only.** `FormatVersion` rebuilds list indexes, not read models; the inbound
  e-invoice order model keys its rows with plain `UtcTicks` digits again (#752 implementation review M1).
- **Scan cursors** of `ListIndexReads.PageAsync` start `s2.` (`s1.` before): a cursor made before the key format
  changed is refused as invalid paging (LU27) instead of continuing from a key the rebuilt index no longer holds.

## Refused schedule occurrences stored as codes (#741, #740)

Spec [currencies §8](../../specs/slice-2/currencies.md) (decisions 1–3, 5, 6; X75–X80, X89, X91).

- **`StoredError`** (`StoredErrors.cs`): `(Code, Field, Rule, Args, SuggestedCommand)`, labelled "Error" / "Viga", every
  member `[NotPersonalData]`. `StoredError.Of(TypedError)` keeps the code, field, rule, args (sorted ordinally, none as
  null) and `suggestion.command`, and drops the message and the suggestion's reason. Content equality: every member
  equal, the args compared by content (null and empty alike). It has the members and JSON names of #747's
  `BillingError`, so that type can become this one (#757).
- **`ScheduleRunError`**: the errors of `schedule.record-run`, `schedule.run-recorded` and `ScheduleRunState.LastErrors`.
  The five members of a stored error plus `Message` and `Suggestion`, which only records stored before #741 have; both
  are left out of the JSON while null and are `[UnattributedPersonalData]` and `[UntrustedText]` (an old message may
  name a party or quote a remote answer). An error stored before #741 (a whole `TypedError` as JSON) reads into this
  type unchanged; nothing is rewritten. `ScheduleRunError.Of(TypedError)` fills the first five members; `Stored` (never
  serialized) gives the stored error, with `SuggestedCommand ?? Suggestion?.Command`. Content equality as above, every
  member counting.
- **`ScheduleRunRecorded.ScheduleVersion`**: the version of the schedule record the record-run handler read; left out of
  the JSON while null (records stored before #740). **`ScheduleRunState`** gains `LastScheduleVersion` and
  `RefusedSince` (the first refused occurrence of the open streak); see [Kernel](Kernel.md) for the fold.
- **`ScheduleErrorCodes.ErrorNotStoredAsCode`** (`schedule.error-not-stored-as-code`, rule `errors-stored-as-codes`,
  en/et texts): a run record whose error carries a message or a suggestion.
- **`TypedError.Suggestion`** is `[AgentVisible]` on the member (AR3): a live error's suggestion is the command and reason
  the raising module builds. The reason may quote an identifier read from a parsed file (the bank statement's IBAN,
  quoted only when its check digits are correct), which the same answer also shows; a partner plugin's reason is
  passed through as the plugin gives it. The read roots that reach it are warnings and errors of live reads (activity rows, setup
  views, previews, the statement upload answer); only the schedule's stored copy of an old suggestion is untrusted.

## Global search (#122)

Spec [global-search](../../specs/global-search.md) (increment A: the mechanism, customers and vendors). `Search.cs` and
`SearchIndex.cs`.

- **`SearchDefinition.For<TState>(entity, category, version, card)`** declares a source: `card` is a pure function from a
  stream and its state to a `SearchCard(Title, Detail, Terms)` or null (not searchable). Only the terms are searched. A
  `SearchTerm` is a `Code` (can match exactly) or a `Name`, and says whether it is `Personal`. `NumberTitle` sorts titles
  in number order; `Exact` is an extra exact match the module reads itself (the party number index). `PersonalTerms` says
  that the card may return personal terms (false by default); without it a personal term is a fault, and the kernel refuses
  the state ([Kernel](Kernel.md#search-indexes-122)). `version` is 1 to 999 (`MaxVersion`); raise it when the card changes. `CardOf` drops a card whose title reads `[erased]`, erased personal terms and terms without text.
- **`SearchIndex`** (internal) is the layout both the kernel's writer and the reader use. The index `search.{entity}` has
  three partitions per company: `{company}|codes` (whole folded text of each code that is not personal), `|starts` (every
  term) and `|words` (every term from each later word start). Texts are folded with `ListKeys.SearchFold`. A personal
  term gives only its first three runes in each. Its version is `GlobalSearch.LayoutVersion × 1000 + version`, which is why a
  source's version ends at 999.
- **`GlobalSearch.SearchAsync`** is the same code over both kernels: it checks the text (2 to 100 runes after folding) and
  the named types, then per type reads `Exact` (at most `limit` + 1 streams), each partition by the whole text (at most
  4 × (`limit` + 1) rows) and, for a type that declares `PersonalTerms`, the groups below. Every row is matched in memory against the
  card of the state just read, so a hit is never stale. Hits are ordered by tier (`Exact`, `Prefix`, `Word`), title (the
  company's collation, or number order), then id; groups by their best tier, then entity.
- **The groups of a type with personal terms** (spec errata 1 and 9). First the group of the text's first three runes in
  `|starts` and `|words`, at most `PersonalBudget` (1,000) rows in all; every match is in it. Only when those rows run out:
  the group of each later word of the text in `|words`, at most `WordBudget` (500) rows each, the first `WordGroups` (4)
  different ones, until one is finished. A match has an entry in each of these groups too, so one finished group of any
  kind makes the answer complete. A group is finished when its keys end, or, when the reads by the whole text all ended,
  once a page is past the entries whose key is exactly the three runes: the personal ones, which come first. So the whole
  number of a party, or one that does not exist, gives no false `More` however many numbers start alike. A group of
  one or two runes is finished only by the end of its keys.
- `More` is true when more records matched than `limit`, or when a read stopped at its bound; a read that ended exactly
  at its bound counts as stopped, so `More` may promise a record there is not, never hide one. **A group without hits**
  has `More` true and means that the type's read stopped before it found a match: the record may exist. A longer text alone
  does not find it (one word reads the same three-character group); another word of the name, the record's whole number, a
  legal person's whole registration or VAT number (`Exact`), or the type's list can. A whole e-mail address or a natural
  person's code is not looked up exactly. Such groups follow the ones with hits, by entity. A type read to its end without a match has no group.
- `readable` decides which types exist for the reader. A type left out gives nothing, and naming it is refused exactly as
  an unknown one (`search.unknown-type`). Refusals: `SearchErrorCodes`.
