# Contracts (`src/NewDay.Contracts`)

> Generates every public contract from the C# command, event and read records the modules register (design rule 5:
> one definition, never a second hand-written one), and serves the generic wire surface: REST commands, plans and
> simulate, MCP tools, UI metadata, OpenAPI, explain, history and the read endpoints. All command traffic, from the web
> app (REST), from agents (MCP) and from integrations, goes through one gateway into `IKernel`. It is not an
> authorizer: identity, tokens and scopes are the host's ([Host](Host.md)), which replaces the development stand-ins
> registered here. Depends on [Kernel](Kernel.md), ASP.NET Core and the official MCP C# SDK
> (`ModelContextProtocol.AspNetCore`).

**Specs:** [generated-module-routes](../../specs/generated-module-routes.md), [platform-hooks-invites](../../specs/platform-hooks-invites.md),
[provenance-and-activity-log](../../specs/provenance-and-activity-log.md) §1, [explain-palette-et](../../specs/explain-palette-et.md),
[ui-permissions](../../specs/ui-permissions.md), [slice-4/ui-hints](../../specs/slice-4/ui-hints.md),
[slice-4/custom-fields](../../specs/slice-4/custom-fields.md) (CF48–CF53), [slice-4/feature-flags](../../specs/slice-4/feature-flags.md) (FF26–FF31),
[paged-read-models](../../specs/paged-read-models.md), [filter-pickers](../../specs/filter-pickers.md),
[sales-invoice-drafts](../../specs/sales-invoice-drafts.md) (*Contracts*: a custom-values member of a record view),
[approval-review-card](../../specs/approval-review-card.md) (A1: one request, and what the queue says of its items),
[agent-journals](../../specs/agent-journals.md) and [second-person-setting](../../specs/second-person-setting.md) (`ownMayApprove`).
**ADRs:** [0002 contract surfaces](../../adr/0002-contract-surfaces.md), [0002 audit and explain](../../adr/0002-audit-and-explain.md),
[0008 read surface](../../adr/0008-slice1-read-surface.md), [0016 UI texts](../../adr/0016-ui-texts-as-code-attributes.md),
[0026 list usability](../../adr/0026-list-usability-on-every-list.md), [0028 provenance envelope](../../adr/0028-provenance-envelope-and-activity-log.md).
**Reference:** [all commands, events and lists](../reference/README.md) (generated from this component's output).

## Concepts

- **`ContractSet`**: every contract of a catalog, generated once at startup (`ContractSet.Generate`); immutable.
  `Version` is `sha256:` plus 16 hex digits over every schema; it changes whenever any contract does.
- **`CommandContract`** / **`EventContract`** (`Generation/Contracts.cs`): name, module, CLR type, labels and hints by
  language, JSON Schema, MCP tool name, form fields, feature, `Internal`.
- **Tool name**: the contract name with `.` and `-` replaced by `_` (`McpToolSchema.ToolName`), at most the MCP length
  limit, `[a-z0-9_]` only (two contracts mapping to one tool name stop generation).
- **Views of the contracts**: `ForTenant(features, ring)` hides commands of features the tenant has not enabled,
  `WithCustomFields(fieldSets)` merges a company's custom fields into the `custom` slots, `WithCommandScopes` adds the
  scope each command needs (the schema version is unchanged by scopes). Each view that changes a schema gets its own
  version suffix.
- **Caller** (`Callers.cs`): the resolved `CommandContext`, granted scopes and on-behalf-of, from `ICallerContext`.

## Streams and state

None. The component reads state through `IStateStore` (tenant feature records, company custom field sets, records for
the read surface) and never writes.

## Commands

The component declares no commands; it carries every module's. Generation (`ContractSet.Generate`):

1. Commands (the catalog's commands plus kernel commands offered with `Surface<T>`) and events, in ordinal name order.
2. `SchemaGenerator` exports JSON Schema 2020-12 with .NET's `JsonSchemaExporter` and `ContractJson.Options`, then adds
   `title`, `description`, `x-labels`, `x-hints`, `x-scale` and `multipleOf` from `[Label]`, `[Hint]`, `[Scale]`.
3. `ServerFilledSchema.Strip` removes `[ServerFilled]` members (the kernel's `ServerFilledMembers` names them, #854); `CommandUiHints.Apply` adds `x-money`,
   `x-currency-field`, `x-ui` (group, importance, widget, hidden), `x-new-id`, `x-required-unless` and root `x-groups`;
   misuse is a generation problem naming `{Type}.{Member}`. **Conditional requirement and per-command hiding (#468).**
   `[RequiredUnless(nameof(A), nameof(B), ...)]` on an optional member writes `x-required-unless: ["a", "b", ...]` (the
   JSON names of other members of the same record): a form must fill the member while none of them has a value. The
   member stays optional in the contract (REST and MCP callers send it absent as before); the UI metadata field carries
   `requiredUnless` and the MCP tool schemas drop it with every other `x-` keyword. It is a generation problem on a member
   the contract requires, or when it names an unknown member or the member itself. `[HiddenItemMembers(nameof(A), ...)]`
   on a list of records hides those members of its items in that command only (`x-ui.hidden` on the item schema, which
   each command generates as its own copy), so a line record shared by commands keeps them in the others; naming a member
   the items lack, hiding a member the contract requires, or the attribute on a member that is not a list of records is a
   generation problem. Used by `PurchaseLine.Account` and `purchase.post-standalone-credit-memo` (Purchasing).
   Proven by `RequiredUnlessAndHiddenItemsTests` and `PurchaseLineAccountMetadataTests`.
4. A member named `provenance` is refused (reserved for the envelope).
5. `ReadMetadata` builds the `queries`, `records` and `lookups` metadata from the view and row records. A query's
   `openField` (the member a row opens) must be a member of its row, else a generation problem; a record action's
   `each` (`query`, `filters`, `rowPrefill`, `asked`) is emitted as is (spec operations-web, OW17, OW55). An `each`
   naming a query no module registers, a filter that query does not declare, or a `$row.<member>` its rows lack is a
   generation problem naming the record, the action and the bad name (review of #512, m5).
   A query lists the `[Filter(Multiple = true)]` members in `filterMultiple` and the `[Filter(Required = true)]` ones
   in `filterRequired`, in the query's filter order; each is absent when the query has none (#492; filter-pickers
   FP70, list-usability-2 LV80).
   A member marked `[Warnings]` (#324) must be a list of `TypedError`, else a generation problem; it is emitted as type
   `lines` with hint `warnings: true` and no `fields`, so the web shows it with the shared warning renderer (the
   activity log's `warnings` column; the production web reuses it, spec command-warnings M10).
   **Records inside a view (#748).** A member whose type is a record (not text, a reference, a list or a map) is type
   `object` with its members as `fields`, like a line's (before #748 it was `text`, which the web could only show as an
   empty value); nesting deeper than lines may is a generation problem. Today: a contract's `billingProblem`, a planning
   proposal set's `savedBy` and `scope`, a version row's `actor`, a filing's `file` and a few hidden members. A list
   marked `[StoredErrors]` must have items with the members of `StoredError` (code, field, rule, args, suggested command),
   else a generation problem; it keeps its `fields` and gains hint `storedErrors: true`, so the web words each error from
   the message catalogue (`ContractBillingProblemMetadataTests`).
6. `MessageCatalog` collects the texts of every error and fact code from `[Text]`, `[NextStep]`, `[FactKind]`,
   `[FactValue]` on the code constants of the module assemblies. `[ArgText]` gives the words of an error argument's fixed
   values (`errors[code].args[argument][value]`, #89); a generation problem when the message does not name the argument
   as `{argument}` or a value lacks one of the message's languages. The server's own English message
   (`ErrorTexts`, `TypedError.Message`) keeps the value itself.
7. `EndpointOperations` turns module-declared endpoints (`IModuleBuilder.Endpoint`) into OpenAPI operations checked
   against the generic paths and tool names (`x-operation`, or `x-command` for a route authorized by a command, each
   with its `x-scope`); agent-readable ones become MCP read tools and agent-writable POSTs MCP tools that are not
   read-only (their body members are the arguments), when authorized by a route operation or a command
   ([mcp-parity](../../specs/mcp-parity.md) decision 8). A `Binary` answer is written as a `{type: string, format:
   binary}` schema per media type and its tool answers the file (decision 6). A route with an `Upload` is a tool too
   (decision 5): its OpenAPI `requestBody` is `multipart/form-data` (the file part `format: binary`, then the upload
   form's members), and its tool takes the form's members plus `fileName` (1–255 characters) and `content` (the file as
   standard base64, at most 10 MiB decoded, `McpUploads`); the description says so and asks for a reason when the form
   has one.
8. `ReadTools` (`Generation/ReadTools.cs`, mcp-parity decision 3) makes one MCP read tool per generic read route of
   `ReadRoutes.All` (`list_companies`, `get_queue`, `query`, `get_record`, `lookup`, `get_principal`, `get_history`, `search`,
   `get_approval`) and the fixed tool `describe_read`, listed after the declared endpoint tools. A route's input record (`QueueReadInput`,
   `QueryReadInput`, ...) is its tool's input schema (provider-safe, `additionalProperties: false`, `[Range]` as
   `minimum`/`maximum`, required = not nullable); `query`, `get_record` and `lookup` carry a `name`/`entity` enum of the
   caller's queries, records or lookups, left out when empty. The OpenAPI read paths are generated from the same
   declarations (`OpenApiDocument.ReadPath`): path and query parameters from the input record, the response from
   `ReadRoute.Response`, the refusals from `ReadRoute.Refusals`; the filters map is described in REST terms
   (`?status=open`, a repeated filter for several values). A command whose tool name, or a declared endpoint whose
   operation id, is a fixed tool's (`ReadTools.FixedToolNames`: `simulate`, `explain`, `execute_plan`, the generic read
   tools, `describe_read`) is a generation problem. `SchemaGenerator` describes an `Optional<T>` member without a default (an answer's member written
   when given, null included: `DocumentStatusResponse.reason`) as `T` made nullable, without the "null clears" note of a
   command member.

Any problem throws `ContractGenerationException` with every problem listed, so a module whose records cannot become
contracts stops the server at startup.

- **Partner modules (`PartnerContractSchema.cs`, #552):** commands, events, records and generated queries declared in a
  Wasm partner module manifest (`PartnerCommandDefinition`, `PartnerEventDefinition`, `PartnerRecordDefinition`) flow
  through `ContractSet.Generate` into the same OpenAPI, MCP tools and UI metadata surfaces as compiled C# modules, and
  `CommandReader.Read` validates incoming JSON for `PartnerCommand` against the generated `FieldContract`s (required,
  nullable, types, enums, dates, UUIDs, decimal scale, no extra properties). The checks of a value and the count of a number's
  decimals are the kernel's `CommandInputChecks`, which the plugin host asks too (#854).
- **UI extensions (`ReadMetadata.cs`, `ContractSet.WithUiExtensions`, #553):** `ReadMetadata.Record` emits `sections`,
  `fieldOrder` and `hiddenFields` when present (omitted when empty) and validates field references; `ContractSet.WithUiExtensions`
  overlays company-level `RecordExtension`s deterministically onto `ToUiMetadata()` with a `~ui:<hash>` version suffix.

Outputs, each a fresh `JsonObject`: `ToOpenApi()` (OpenAPI 3.1; internal commands left out), `ToMcpTools()` (one tool
per non-internal command, then `simulate`, `explain` and `execute_plan`, then the declared endpoint tools in module
order, mcp-parity decision 10), `ToUiMetadata()` (commands, events,
queries, records, lookups, messages, scope labels; for a tenant view also `features` and `releaseRing`).
`messages.commands` and `messages.events` (#1022, [explain-palette-et](../../specs/explain-palette-et.md) decision 7a) hold
the labels, and only the labels, of the commands and events no surface describes but a history, an approval or a notice
names: internal commands, the kernel's commands no module surfaces, and the kernel's events. A guard
(`ContractLabelTests`, E37, E38) fails when a registered command or event has no Estonian label or is not in the metadata.
`messages.records` (#1027, decision 7c) does the same for the record categories, internal ones too, that no kind of record
in `records` describes: the labels stand on the state type given to `Record<TState>` or `InternalRecord<TState>`, and an
approval names the records it saves by them. The same guard (E41) wants both languages on each, and on the view of every kind of record (E43, #1048).
`ContractFiles.Render` writes them as `contracts/openapi.json`, `contracts/mcp-tools.json` and
`contracts/ui-metadata.json`: indented, LF line endings, one trailing newline, deterministic.

**Demo sources (#406, [demo data spec](../../specs/demo-data.md) 1.3).** `DemoSources.Kind` = `demo` is a source
kind (declared by the host's identity module only where the server takes demo data; and `AddNewDayContracts` serves
`ContractSet.WithoutSourceKind("demo")`, version suffix `~without-demo`, wherever the registered `IDemoDataGate` does
not allow demo data, so OpenAPI, `/contracts` and the MCP tools never offer it there) whose id is
`{scenario}@{version}/{activity}` with an optional `?manifest&…` query, at most 200 characters like every source id.
`ProvenanceEnvelope.ReadAsync` skips the existence check for it, and a provenance of demo sources only is kept on a plan
that acts on no one company (a tenant-level `company.create`). **The gate, in two layers:** (1)
`CommandGateway.RunCommandAsync` and `RunPlanAsync` first look for a `demo` source in the raw body, in every
`provenance` member, every `sources` member of each and every `kind` member of each source (duplicates included), and,
unless the registered `IDemoDataGate` allows demo data, refuse with HTTP 403 `demo.not-allowed` (field
`provenance.sources`, rule `demo-data-allowed`) before the command name, access policy, payload or provenance checks;
(2) `ProvenanceEnvelope.Read` (and so `ReadAsync`) refuses any source of kind `demo` with the same error where demo
data is not allowed, whatever the source kinds say, and the gateway answers it with 403 too. This covers
`POST /commands/{name}`, `/commands/{name}/simulate`, `/plans`, `/simulate` and MCP command tools (an error result
with the code). Without a registered gate demo sources are refused (fails closed). Command and plan bodies are parsed
with `AllowDuplicateProperties = false` (`ContractEndpoints.BodyOptions`): a member named twice anywhere in the body
is invalid JSON (400), so no check and no reader after it can see a different member of the same name.

## Events

None consumed. Event contracts are part of the UI metadata and OpenAPI; command results return events as
`EventOutcome` (stream, type, data).

## Read side

Routes mapped by `ContractEndpoints.MapNewDayContracts` (in a group the host protects with authentication), plus the
public `GET /openapi/v1.json`:

| Route | What it does |
|---|---|
| `POST /commands/{name}` | execute one command (name or tool name) |
| `POST /commands/{name}/simulate` | simulate one command |
| `POST /plans`, `POST /simulate` | execute or simulate a `PlanRequest` (`planId`, `steps[{command, input}]`) |
| `GET /contracts` | the caller's UI metadata (tenant features, company custom fields, scopes applied); `limits.planMaxSteps` is the running kernel's plan limit (`IPlanLimits`; the generated metadata carries the default) |
| `GET /contracts/openapi.json` | the caller's company's OpenAPI (with custom fields) |
| `POST /explain`, `GET /history/{category}/{key}` | explain a number; a record's history (`ExplainEndpoints`; the history route is mapped by `ReadEndpoints` from its `ReadRoute`; 404 `explain.not-found` for a record the caller may not read). Each line carries its `stock` reference; a balance target may name a `stock`, a `costObject` or a `commandId`; a balance of one whole account (no other filter) with stock-referenced lines also returns `stockBalances` (by item and location, plus the unreferenced part; inventory INV94) |
| `GET /companies`, `GET /queue`, `GET /views` | companies the caller may use; open approvals, notices and module queue items (`IQueueSource`), each with its `kind` ([below](#one-request-and-what-the-queue-says-of-its-items-116)); designed views |
| `GET /approvals/{approvalId}` | one request that waits, or waited, for a person, also a `ReadRoute` ([below](#one-request-and-what-the-queue-says-of-its-items-116)) |
| `GET /records/{entity}/{id}`, `GET /queries/{name}`, `GET /lookup/{entity}` | the read surface; queries page with `limit`/`after` and the `X-Next-After` header, and may return an ASCII-escaped JSON summary in `X-Query-Summary` (#538). A lookup of standard codes (`LookupDefinition.CodesOf`, metadata `codesOf`; #1014) is answered whole without a limit. A lookup whose definition says `HoldsNoCompanyData` (no by default; today `country`) is also answered to a member who names no company. These, `/companies`, `/queue`, `/principals/{id}` and `/history/...` are declared once in `ReadRoutes.All` (`ReadRoute`: method, path, tool name, title, description, input record, response, refusals) and mapped from the declaration with `MapRead` (route name = tool name, the `ReadRoute` as endpoint metadata) |
| `GET /search?q=&types=&limit=` | the global search over the record types the caller may search, also a `ReadRoute` ([below](#global-search-122)) |
| `GET /principals/{id}`, `GET /me/commands` | who a principal is; the commands and route operations the caller may run in a company |
| `/mcp` | MCP over Streamable HTTP, stateless |

**Gateway order** (`Surface/CommandGateway.cs`), the same for REST and MCP: find the contract in the caller's view
(a command of a disabled feature → 403 `feature.not-enabled`, unknown → 404 `contract.unknown-command`);
`ICommandAccessPolicy.Check` (403); body must be JSON (415 for another media type, 400 for invalid JSON); split the
`provenance` envelope (reason and up to a limit of sources, each a declared source kind that must exist in the company:
`provenance.*` errors; a source id holding U+0000 is 400 `contract.invalid-payload` at `provenance.sources[i].id`, rule
`ProvenanceEnvelope.NulRule` (`no-nul`), decided from the id's form before any source is built or looked up, so the same
for every kind, `demo` included (#201); a U+0000 in the reason is `provenance.invalid-reason`, rule `plain-text`, and a
source never takes a label or content hash from a caller (PV8), so those are `contract.invalid-payload` at the member; a record source is checked with the record type's existence probe,
`RecordReadDefinition.LocateAsync`, which reads its state row only and never the full record read (#745; the one
exception is `tax-return-start` without a recorded first period, see TaxReturns), so citing a record costs no committed
read or provider call, and a record whose read would throw is accepted when its state row exists; a probe that meets a fault of the platform
(`PlatformFaults`: a database that is away, a lost key) lets it out, so nobody is told that the source is missing (#1062), and any
other failure of a probe refuses the source; when the company itself cannot be read (`ScopeOfAsync` answers null), a command with
sources is refused with the typed 503 `read.not-available`, as a read is; another company's record, by id or in its stream key form, is refused like a missing one); `CommandReader.Read` with strict JSON (numbers as numbers, exact member names, no duplicates,
enum names; server-filled members refused) → 400 `contract.invalid-payload` naming the field; refuse UUID version 8 ids
(`kernel.reserved-id`); approver ceiling (`ApproverCeilingAsync`: who
approves must be allowed, scope and role, every stored command of the approval, whatever its status; a stored
`approval.approve` is followed into the approval it names, to any depth and each approval once. Everyone whose waiting plan
approves that one must be allowed its commands too: the scopes stored with their plan, and their role now through
`ISchedulePrincipals.RefusalOfAsync`. A command the policy calls guarded (`ICommandAccessPolicy.IsGuarded`) is checked in the
same way wherever the approval carries it, also as a follow-up or in a schedule it saves (`CarriedCommands`, identity I61);
any other follow-up asks for no right of its own, and an approval whose commands cannot be told is approved only by who may
see it (`CheckContents`). One refusal per command in run order, 403: the policy's own for the caller,
`approval.asker-not-permitted` for an asker, `auth.askers-not-checkable` without that service; a missing approval is 422
`approval.not-found` here, before the kernel; #921. An internal command is refused, unless it declares an
`ApproverOperation`: then the approver and every asker need that route operation, #503. The plan of a scheduled run that waits
ends with the scheduler's own record of it, which asks nobody for a right (`ScheduleRunner.LastStepNeedsNoRightAsync`),
[policy-engine](../../specs/slice-4/policy-engine.md) decision 19, #940);
copy the token's scopes into the context and refuse plan steps outside them;
call `IKernel`. A plan of one `ICreatesCompany` command runs in the new company's context. Results: 200 with
`CommandResult` (plan id, mode, committed, duplicate, steps with events, journal entries with account names, numbers,
records, warnings, errors, policy; the wire `policy` (`PolicyResult`) carries `followUp` naming the sync-reactor
follow-up that set the level, #562), 422 when refused, 503 `contract.kernel-unavailable` without a kernel.

**MCP** (`Surface/McpHandlers.cs`): `tools/list` returns the tools of the caller's view filtered by the caller's scopes;
`tools/call` goes through the same gateway. `execute_plan` (mcp-parity decision 7) takes `simulate`'s `PlanRequest`
schema (the same `command` enum of the caller's commands and the provenance envelope; listed whenever `simulate` is)
and calls `CommandGateway.RunPlanAsync(..., Execute)` as `POST /plans` does: all steps or none, once per plan id; it is
not read-only. Route tools run through `Surface/RouteToolCalls.cs` (mcp-parity decision 4). A declared endpoint's
tool is listed when its route operation is permitted (`PermitsOperation`) or its command is permitted (`Permits`, in
the caller's contracts); a call checks that operation or command once, before reading the arguments (GR32), then runs
the route's own handler with the arguments as path, query and JSON body. For an upload tool it first refuses an unknown
argument (`unknown-argument`), before the file is decoded, then checks the file: `fileName` 1–255 characters without
control characters (`file-name`), `content` present (`required`), strict RFC 4648 base64 without whitespace (`base64`)
and at most 10 MiB decoded (`mcp-file-size`, arg `max`), all as `contract.invalid-payload` naming the field. It then
sends the route a `multipart/form-data` body (the file as `application/octet-stream`, the form members as text parts),
so the route's own size, format and slot checks (`MultipartUpload`) apply as on REST.
`MapNewDayContracts(endpoints, mcp)` passes the `/mcp` endpoint's conventions to `mcp` (required, so no host maps
`/mcp` without deciding); the host puts its large-request gate there (Host.md). A writable endpoint tool's description
says "changes data through commands" when a command authorizes it, "changes data" when a route operation does (the
attachment upload writes no event). The generic read tools are listed when
`IReadAccessPolicy.CheckRead` passes (`list_companies` always) and run the read route found by its `ReadRoute`
metadata; a `params` key that is one of the tool's own members or path parameters, in any case (the route reads query
keys regardless of case), is refused before the route runs
(400 `contract.invalid-payload`, field `params.{key}`, rule `reserved-parameter`), an unknown argument likewise (rule
`unknown-argument`). Result mapping, the same for every route tool: a JSON object is the structured content as it is;
an array is `{items, next, summary, redacted}` (`next` from `X-Next-After`, `summary` from `X-Query-Summary`, `redacted` from `X-Redacted-Fields`, each left out
when absent); a 2xx `Binary` answer is one embedded `resource` block (`uri` `newday:/{tool}/{path values}`,
`mimeType` from `Content-Type`, base64 `blob`) with structured content `{fileName, mediaType, length, sha256}` (the
file name from `Content-Disposition`); a non-2xx answer is an error result whose structured content is the route's
`ErrorResponse` (code, field, rule; no HTTP status). `describe_read` (`{kind: query|record|lookup, name}`; a missing or empty `kind` or `name` is 400
`contract.invalid-payload`, rule `required`) answers the
entry of the caller's own `/contracts` (`ContractSet.ToReadMetadata`, with `ForRedactedReader` for a caller who does
not see untrusted text), or 404 `query.not-found` / `record.not-found` / `lookup.not-found` (field `name`, rule `read-exists`); a caller whom
`CheckRead` refuses gets that refusal, as `explain` does. The server instructions tell agents to simulate first, reuse a command id
to retry, and always give `provenance.reason`, and end with the warnings sentence (#324): a result may carry warnings,
the command was accepted (or would be), and the agent tells the person each warning's text with the outcome. Free text that may come from outside (reasons, source labels) is
returned by explain and history only to a person, never to an agent (design rule 7). Warnings are returned to every reader:
`CommandTraceOutcome.Warnings` and `RecordChangeOutcome.Warnings` (`ExplainWire.cs`, schema `TypedError`) carry the
stored warnings of the command ([command-warnings](../../specs/command-warnings.md)); the generator reports a problem
when either `warnings` member is no longer where it references `TypedError`.

**Field metadata for lists and objects (#517, production-web.md mechanisms 1-3).** `FieldContract` carries `items`
(`{ kind, options }`) on every scalar array (`text`, `date`, `enum` with its option labels, `uuid`), never on a lines
array; options with `[Option]` labels are written as `{ value, label: { en, et } }`; `keepWhenEmpty: true` comes from
`[KeepWhenEmpty]` on a lines member. The JSON Schemas carry `x-options` and `x-keep-when-empty`; the MCP tool schemas
drop every `x-` keyword, so the tools' property lists are unchanged.

**Custom field values on a record view (#350, [sales-invoice-drafts](../../specs/sales-invoice-drafts.md) *Contracts*).**
`ReadMetadata.Field` describes a `CustomValues` member of a record view or query row as a field of type `custom`
without `fields` (not as `lines` of key and value, which its `IEnumerable` would otherwise make it), e.g. the invoice
draft's `{ "name": "custom", "type": "custom", "hints": { "hidden": true } }`. The member must be `[Hidden]`: the web
app shows none and only prefills a form from them, so one that is not is a generation problem naming the member.

Closing entries (#71, [year-end close](../../specs/year-end-close.md)): the explain wire
(`ExplainedEntryOutcome.Closing`, `ExplainedLineOutcome.Closing`) and the simulate/execute outcome
(`JournalEntryOutcome.Closing`) carry an entry's closing mark, so REST and MCP show what the kernel's explain shows.

The kind of an entry (#277, [payments §6](../../specs/slice-2/payments.md), ADR 0044): `JournalEntryOutcome.Kind`
(simulate and execute results over REST and MCP) and `ExplainedEntryOutcome.Kind` (`POST /explain` and the MCP
`explain` tool) carry `JournalEntry.Kind`, an optional, nullable string (for example `payments.payment`). No event
schema changes, and lines (`JournalLineOutcome`, `ExplainedLineOutcome`) do not carry it. The web app does not show it.

## Extension points

Seams the host fills (each has a development stand-in registered with `TryAdd`, answering only in Development and
Testing):

| Interface | Stand-in | Production (host) |
|---|---|---|
| `ICallerContext` | `DevelopmentCallerContext` (REST: person `dev-user`, signed in at the request time since #813; MCP: agent `dev-agent` for `dev-user`, no sign-in time) | token-based caller |
| `ICommandAccessPolicy` | `AllowAllCommandAccess` | identity's command access |
| `IReadAccessPolicy` | `AllowAllReadAccess` | identity's read access ([Host](Host.md#records-about-access-and-personal-data)) |
| `ICompanyAccess` | `AllCompaniesInDevelopment` | memberships |
| `IPrincipalDirectory` | `DevelopmentPrincipalDirectory` | identity directory |
| `ITenantContractOverlay` | `CustomFieldContractOverlay` (the default; LRU cache keyed by field set versions) | same |
| `IQueueSource` | none | modules' queue sources |
| `ISearchTypeAccess` | `AllSearchTypesReadable` (the shipped default in every environment) | same, until reads get a gate per record type |

`IReadAccessPolicy` is asked in three steps: `CheckRead` whether the caller may read in the company at all (403),
`CheckHistoryAsync` about one record before its history is read, and `CheckContents` about what a surface is about to show of
one record: every state of a history, the view of `GET /records/...`, a state or an event a command answers with, or one step
of an approval or a plan (spec [identity](../../specs/slice-2/identity.md), I61). The history and record routes answer a
refusal of the last two exactly as a record that does not exist. A request names the command and withholds its input
([below](#one-request-and-what-the-queue-says-of-its-items-116)). The last two let everything through unless a policy says
otherwise.
`MayReadErrorText` is about one thing: a schedule run stored before #741 holds the text of its errors. `OldRunErrors` shows an
error whose text the caller may not read by its codes, and leaves out whole a text that joins such an error with others, in the
history of the runs, the run list and the schedule's view ([currencies](../../specs/slice-2/currencies.md) 8.10). The view
gives the codes beside the text, so there they decide.

**What a command answers with** (`CommandResult.From`, `readable`) is about more than the contents, so a refusal of
`CheckContents` hides only those, the same on REST and MCP, for a run, a retry and a simulation. The gateway asks about each
step's command as a step of the approval the plan has, or would have (`Approvals.Id`), and about each record and event of the
steps that are open:

- A record or an event that is not open keeps its type or version. It is named by its category alone (its key belongs to its
  contents), and every member of its `data` is null and listed in `redacted`.
- A step that is not open has all its records and events shown so. Its errors and warnings keep their code, field and rule;
  the message is `ContractEndpoints.ContentsHiddenMessage`, and there are no arguments and no suggestion. The plan's own
  `errors` and `warnings` are those of its steps, as they are shown.
- What a step posts and the numbers it draws are always shown: every member reads the books.

`ContractRouteMarker` marks routes mapped through the host's `MapContract`, which check their declared route operation
or command; an unmarked declared route is not served as an MCP tool and the drift check reports it
(`contract.unchecked-route`). `CommandRouteAuthorization.RefusalAsync` is the command check `MapContract` runs for a
route with `EndpointContract.Command`: 401 without a caller, otherwise exactly what `POST /commands/{name}` refuses
before reading a body (`CommandGateway.CommandRefusalAsync`: 403 for the policy's refusal or a feature that is off, 404
for an unknown command).

**MCP parity** (`McpParity.cs`, [mcp-parity](../../specs/mcp-parity.md) decisions 1 and 9, MP60–MP65). `McpParity.Check`
takes a built host's route endpoints and its `ContractSet` and reports every route that is none of: a command route
(`/commands/{name}`, `/commands/{name}/simulate`, `/simulate`, `/plans`), the fixed tool route `POST /explain`, a
declared endpoint tool mapped with `MapContract` (mapped by hand: `Unchecked`), or an entry of `McpParity.AllowList`
(`NoCounterpart`); and every entry without a reason (`ReasonMissing`) or that matches no route in a host where it is
mapped (`Stale`; `Always`, `IdentityHost`, `Development`). A route without HTTP-method metadata (`/health`, `/alive`) is
matched by path and reported with method `*`. The allow-list holds the permanent entries of decision 9 (as far as they
are route endpoints; `/account/sign-in/microsoft` and `/account/invitation` are not served by the identity test host,
so they have no entry); no interim entries remain: the generic reads, the file and document routes and the three
uploads are all tools. A route that carries a `ReadRoute` of `ReadRoutes.All` with its method and path is a generic
read tool and needs no entry.
`tests/NewDay.Host.Tests/McpParityTests.cs` runs it on the shipped host and the identity host.

## Workers and integrations

None. The web app consumes the output: `web/scripts/generate-contracts.mjs` turns `contracts/openapi.json` into
`web/src/api/generated/openapi.ts` (the module routes) and `reads.ts` (the generic reads it names), and
`tools/system-docs.py` turns `contracts/ui-metadata.json` into [reference](../reference/README.md).

## Invariants

| Invariant | Proved by |
|---|---|
| Checked-in contracts equal the generated ones for the shipped distribution | `tests/NewDay.Contracts.Tests/ContractDriftTests.The_checked_in_distribution_contracts_match_the_generated_ones` (regenerate with `NEWDAY_UPDATE_CONTRACTS=1`) |
| Generation is deterministic | `ContractDriftTests.Rendering_is_deterministic_across_independent_generations` |
| What the schema says and what the reader accepts cannot drift | one `ContractJson.Options` for export and reading; they are the kernel's `KernelJson.InputOptions`, which a schedule reads its steps with too (`ScheduleStepReadingTests`) |
| REST and MCP apply the same checks | one `CommandGateway` |
| Simulate and execute differ only in the kernel call | `CommandGateway.RunAsync` |

## Decision rules in the contracts (#549)

Spec: [rule bindings](../../specs/rule-bindings.md) decision 17 / RBE7. `RuleContracts.Build` emits, for every declared decision
rule, its slot, module, labels, descriptions, request and result contract names and its named providers; the UI
metadata carries them as `rules`, and OpenAPI adds the request and result schemas to `components.schemas` under their
contract names (decimals as `number`). `rule-binding.set`'s `reason` carries `maxLength` 200 (`[MaxTextLength]`). The contract fingerprint includes the rules only when there are any, so a
distribution without rules keeps its fingerprint. `ReadEndpoints` sets `ReadScope.Rules` for each read.

## Derived policy facts in the contracts (#566)

`PolicyFactsContracts` turns the catalog's facts declarations into the UI metadata's `policyFacts` list (name, module,
labels, the commands that declare it, schema, with `x-money` and `x-currency-field` on `[Money]` members as commands
get them) and adds each facts record's schema to OpenAPI `components.schemas`
under its contract name. The fingerprint includes them only when there are any. `tools/system-docs.py` renders the
reference's [policy facts](../reference/policy-facts.md) page from the list. Spec
[policy-order-totals](../../specs/policy-order-totals.md).

## Invoice line person names (#508)

Spec [invoice-line-person-names](../../specs/invoice-line-person-names.md). New commands `project.set-billing-settings`, `project.set-invoice-line-person`, `resource-role.create`,
`resource-role.update`; `resource.create`/`resource.update` gain `roleCode`; `SalesLine` gains `personText`;
`project.billing-requested` gains `lineRefs`; `EInvoiceLine` gains `personItemName`. The decision rule
`projects.invoice-line-text` is in the reference's decision-rules page with its request and result schemas.

## Untrusted text for persons only (#576)

Spec [agent-redaction](../../specs/agent-redaction.md), [ADR 0042](../../adr/0042-untrusted-text-for-persons-only.md). `Caller.Surface` (`Rest` stamped by `ContractEndpoints.CallerAsync`, `Mcp` by
`McpHandlers.CallerAsync`) and `Caller.SeesUntrustedText` (a person, not on MCP) decide who reads text that came from
outside. Everyone else is a redacted reader:

- `ReadRedaction` is the one generic redaction: `Paths(type)` walks a type's JSON properties (records, lists as `name[]`,
  not dictionaries) for `[UntrustedText]` members, cached per type; `Apply` nulls them, and redacts a stored command
  (`[PersonalDataCommand]`: an approval's `input`; `[StoredArguments]`: the `arguments` of a schedule's step, also inside
  an approval's input) by its own command type from the catalog. A stored command has the names its caller typed, and a
  schedule's step saved before #1042 may have them in any casing, so its members are found in any casing; the paths keep the
  contract's names. It is nulled whole when
  the type is unknown or it does not read as its type. `ApplyStored` is that rule for one command by itself (null: show
  nothing of it). A text member with the marker holds that JSON as text (the `arguments` of a step in a schedule's record,
  #960): it is read, redacted by the same rule and written back as text, or left to the letter when there is nothing to
  hide. Applying twice changes nothing more.
- `ContractEndpoints.ReadJson` writes a module's JSON answer (today the bank statement upload): a person gets today's
  bytes; a redacted reader gets the nulled answer and the hidden paths in a `redacted` member (object answers) or the
  `X-Redacted-Fields` header (lists). `GET /records/...` sends both. The other module routes (documents status and
  uploads, inbox upload, tax periods, Reporting, Planning and Home routes) carry no untrusted members today and do not
  go through it yet (spec AR7 is open).
  `RecordResponse.Redacted`, `EventOutcome.Redacted`, `RecordOutcome.Redacted` and `RecordChangeOutcome.Redacted` are
  new optional members, absent when empty; `RecordResponse.Streams` lists all streams of a multi-stream record (e.g. BOM
  alternatives, #528) and is absent for single-stream records. Command results (`CommandResult.From(..., redact)`) and record history (`ExplainWire.From(...,
  redact)`) are redacted by event and state type, stored commands (an approval's `steps[].input`, a schedule's
  `steps[].arguments`) by their own command
  type; a history field change at, under or above an untrusted path (a list such as `statements`, written whole) keeps
  its name with null values. A field above stored commands (`steps`) is withheld only when a command in the state before
  or after has something to hide (#960). An error marked as quoting an outside file is also hidden in command results.
- `Caller.Surface` is `Unknown` until a surface stamps it, and only a person on `Rest` sees untrusted text (fail closed). Explain free text is only for a reader that sees untrusted text.
- Queries: `ReadEndpoints` passes `QueryRequest.SeesUntrustedText`, so search skips untrusted members; a query whose
  searchable members are all untrusted refuses `q`; a sort by an untrusted column is refused with `query.invalid-sort`
  (rule `sort-column-visible`). `GET /contracts` for a redacted reader drops untrusted columns from `search` and
  `sortable` and leaves out `personOnly` record actions.
- UI metadata: a field carries `"untrusted": true`, an action `"personOnly": true`; generation reports an action that is
  not person-only whose prefill reaches an untrusted path.
- `UntrustedContentRefusal` refuses the content of a file from outside with 403 `read.untrusted-content` (rule
  `content-shown-to-persons`). An error marked `QuotesOutsideText()` reaches a redacted reader as "The file could not
  be read." (`OutsideTextRefusal`, `HideOutsideText`).
- Trace sources show an e-mail source id as `SourceIds.Shown` (the `sha256:` of the Message-ID).

## Archived companies (#699)

[company-archive](../../specs/company-archive.md): `GET /companies` and the MCP tool `list_companies` take `includeArchived` (`CompaniesReadInput`; true or false,
anything else 400 `contract.invalid-payload`) and leave archived companies out unless it is true; every
`CompanyResponse` row says `archived`, read fresh from the tenant's archive records (`CompanyArchive.ArchivedAsync`).
A kernel refusal `company.archived` is answered 422 like every refusal of the kernel. An access refusal made only of
`auth.company-required` is now answered 400 by the command gateway, as a command route answers it (CA7); other access
refusals stay 403. Tenant-level commands (`ICommandAccessPolicy.RunsWithoutCompany`, default false; CA22): a plan made only of tenant-level commands runs with no company, whatever company the caller names, as the host's
command routes already ran them ([identity ADR 0003](../../adr/0003-identity-slice-1.md)). So such a command is no
longer in the named company's activity log, and that company's policy rules do not apply to it. Provenance sources are
still checked in the company the caller names. `person-data.*` and a plan that mixes in a company-scoped command keep
the company. `company.create` then moves the context to its new company, also when the header already names that id
(CA22a).

## Person-only commands in the contracts (#813, ADR 0063)

A command declared `[RequiresSignedInPerson]` ([Kernel](Kernel.md#commands-only-a-person-signed-in-now-may-run-813-adr-0063))
is marked in every generated contract, from the attribute alone (`CommandContract.PersonOnly`; never for a partner
command, whose manifest cannot declare it yet): the UI metadata command gets `"personOnly": true`
(`ContractSet.WithPersonOnly`, after `requiresReason`), its REST operations `POST /commands/{name}` and
`POST /commands/{name}/simulate` get `"x-person-only": true`, and the execute operation's description and the MCP
tool's description end with one generated sentence (`McpTools.PersonOnlyNote`): only a person who is signed in can run
the command; an agent, a plugin, a schedule and a follow-up are refused, in a simulation too. Other commands are
unchanged. The web client does not read the flag yet.

The development caller (`DevelopmentCallerContext`, Development and Testing only) gives its REST person
`SignedInAt` = the request time from the host's `TimeProvider` (set in the host, never in the kernel), so a local
`aspire run` without identity can still file a return; its MCP agent has none. Since that sign-in is always now, the
dev person also passes step-up (`[RequiresRecentSignIn]`, a sign-in within the last 15 minutes) in Development and
Testing. Outside Development and Testing it still authenticates nobody.

## Known limits and follow-ups

- MCP tool input schemas are reduced to keywords every LLM provider accepts (`McpToolSchema`); the full schema is in
  OpenAPI and the UI metadata.
- The public `GET /openapi/v1.json` never shows a company's custom fields; the company's document needs authentication.

## Company collation on reads (#327)

`ReadEndpoints.ScopeOfAsync` sets `ReadScope.Collation` per read from the slot `company.collation` ([list-usability-2 section 7](../../specs/list-usability-2.md)), so lists
sorted in memory order names as the company's list indexes do, on REST and MCP alike. A provider that fails never fails
the read: a warning is logged and the read sorts in the invariant order (as the company time zone falls back).

Review of #327: `ScopeOfAsync` asks `ReadSideProviders.CompanyCollationAsync` (remembered per company after the first
read). A provider that fails is a bug (providers are pure): the error is logged and the read is refused with the typed
503 `read.not-available` (`ScopeOfAsync` answers null; so is a command that names sources, #1062), never answered in another order than the company's indexes.

## Schedule queue items and catalogue texts (#740, #741)

Spec [currencies §8](../../specs/slice-2/currencies.md) (decisions 5–9, 11; X79, X81–X87, X90, X92).

- **`ErrorTexts`** (`ErrorTexts.cs`, public): `ErrorTexts.For(ModuleCatalog)` builds the English texts of every error
  code from the same code assemblies the contract generator passes to `MessageCatalog.Build` for the UI metadata's
  `messages` (`ContractSet.CodeAssemblies`), so the queue and the screens read one catalogue. `Fill(code, args)`:
  `{name}` and `{name:kind}` take the arg's raw invariant value whatever the kind; an optional part `[…]` is shown only
  when it has all its args; a missing arg fills as empty text; a code without a text gives the code itself.
- **`ScheduleQueueSource : IQueueSource`** (`Surface/ScheduleQueueSource.cs`): pages the kernel's list index
  `schedule.open-refusals` for the scope's company (at most 5000 entries), reads the listed schedules' records (one by
  one for up to 8 listed schedules, else the company's schedules once, at most 5000, joined in memory) and keeps
  the open ones: enabled, and the record's version equal to the run state's `LastScheduleVersion`, or no stamp (a
  record stored before #740). Each is the item `schedule:{code}`, title `Schedule {name} did not run: {text}` with the
  English catalogue text of the first stored error filled from its args (never a stored message), or
  `Schedule {name} did not run.` for a refusal with no errors, command the first
  error's suggested command else `schedule.update`, actor (`system`, "Scheduler"), created at the run state's
  `RefusedSince` else its `LastOccurrence`, status `waiting`. It only reads. `GET /queue` and MCP `get_queue` list it
  with the other sources' items, newest first; the answers are equal for every reader. When a new refusal follows one
  stored before #740 (no stamp), the item's created-at moves forward once, to the new refusal's occurrence. Where a
  read's services hold a module catalogue without the index, the source gives no items (the host does not register it
  there anyway).
- **Redaction.** `ScheduleRunError.Message` and `.Suggestion`, `ScheduleView.LastErrors` and `ScheduleRunRow.Errors` are
  `[UntrustedText]`, so the generic redaction nulls them for redacted readers on the record, the run list and the run
  stream's history (`get_history`); the stored errors stay. The host registers the source ([Host](Host.md)).

## One request, and what the queue says of its items (#116)

Spec [approval-review-card](../../specs/approval-review-card.md), increment A1 and its errata RVA1–RVA10.
`Surface/ReadEndpoints.Approvals.cs`, `Surface/RequestTitles.cs`, the records in `Wire.cs`.

- **`GET /approvals/{approvalId}`** and its MCP tool `get_approval` are the ninth entry of `ReadRoutes.All`. The answer
  (`ApprovalResponse`) is one approval of the caller's company, pending or answered: who asked and for whom, the stored
  commands (`steps[]`) and what the asker was shown to run along (`followUps[]`, null when it was not recorded), the
  policy decision that held it, the reason and sources, and who answered it and how. It never holds the asker's token
  scopes or the stored policy facts. What approving it does now is not in it: that is a simulation of
  `approval.approve`. The read takes the approval's state and its row in the queue from `IStateStore` and writes nothing.
- **Who may read it:** whoever may read the company's books (`IReadAccessPolicy.CheckRead`), as for the queue. An unknown
  id, one that is not a UUID and another company's request get the same 404 `approval.not-found` (field `approvalId`).
- **`own`** is true when the caller is the actor that asked or the person it acted for: the two the kernel refuses as
  approvers (`approval.self-approval`), but for the next member.
- **`ownMayApprove`** (#1105) is true when the request waits, the caller is the person the asking agent acts for, and the
  request says that this person may approve it (`Approvals.OwnPersonMayApprove`): an agent's general journals that nothing
  else holds. In a company that needs no second person (#1107) it is true for every waiting request of the caller or their
  agent, when the caller is a person. The agent itself gets false.
- **`openedAt`** is the time in the request's queue row, which stays after the answer, so the queue and the request show
  the same time. A request without such a row has null.
- **Inputs** are shown as stored, with these exceptions. A command about access or personal data, and one that carries such
  a command (a schedule's steps), is withheld (`input` null, `withheld` true) from a reader without the right to it. Which
  commands those are is the read policy's to say: `IReadAccessPolicy.CheckContents` is asked about each command by itself,
  so the rule is the one that decides who reads the request's history (identity I61), and the other commands stay
  readable. A redacted reader gets each input redacted by its command's type (`ReadRedaction`), with the
  paths within that input in the step's own `redacted`; what is hidden outside the inputs (`reason`, `sources[].label`)
  is in the answer's `redacted`, as in every read. A command without a .NET type (a partner module's, or one whose module
  is no longer installed), and one that does not read as its type, is withheld from a redacted reader whole.
  `withheldReason` says which it is: `not-permitted` (it wins when both apply) or `outside-text-unknown`; the tool's
  description explains both. A `not-permitted` command has no `commandId` either. Its request still tells every person the
  reason, the sources and a rejection's note, as the activity log does.
- **A partner module's command** has the module's name in `partnerModule` (null for the product's own commands and for a
  module that is no longer installed). A person sees its payload, the form its contract describes, not the envelope the
  kernel stores it in (`PartnerCommand`, told by its `contractName`, so also for a module that is gone); whatever else is
  stored is shown as it is. Its label and the names of its fields are the module's own: the UI metadata marks every command
  and event that a partner module declares with `"partner": true` (`ContractSet.WithPartner`, RVA28), so a client can say
  whose words they are. Nothing else has the member.
- **What a client can name but not send.** `messages.commands` of the UI metadata has a label in every language for each
  internal command with an `ApproverOperation`, its own, and for that operation, which one of its routes declares in
  `EndpointContract.OperationLabels` (`ContractSet.ApproverLabels`, RVA37). `commands` lists neither. No other internal
  command is named. `ApproverLabelTests` goes over all shipped ones.
- **Sources** have the ids of `SourceIds.Shown`, for persons too.
- **The queue.** Every item of `GET /queue` has a `kind`: `approval`, `notice`, or `problem`, which an item of an
  `IQueueSource` is unless its source says otherwise. `status` does not tell them apart: a problem is `waiting` too. An
  approval and a notice have `labels`, their title in English and Estonian, and `title` is the English one; a problem has
  null.
- **Titles** come from `RequestTitles`, for the queue and the request alike: the label of the first command, then
  "+ n more" / "+ veel n". A partner command's labels come from its manifest. A command without a label in a language has
  its contract name there.

## Global search (#122)

Spec [global-search](../../specs/global-search.md), the route and decisions 7, 9 and 12. `SearchWire.cs`,
`ReadEndpoints.SearchAsync`; the search itself is [Kernel.Abstractions](Kernel.Abstractions.md#global-search-122)'s
`GlobalSearch`.

- **One declaration.** `GET /search` is the eighth entry of `ReadRoutes.All`, so the MCP tool `search`, the OpenAPI
  operation and the route come from it. The input is `SearchReadInput(q, types, limit)`: `types` is record types separated
  by commas (absent or blank: all), `limit` is hits per type, 1 to 20, default 5. The description of `types` lists the
  catalog's searchable types (`ReadTools.SearchTypesNote`).
- **The answer** is `SearchResponse`: `groups[]` with `entity`, `hits[]` (`id` as `GET /records/{entity}/{id}` takes it,
  `title`, `detail`, `match`: `exact`, `prefix` or `word`) and `more`. There is no paging and no total. A group with no `hits` and `more` true says that
  the search of the type stopped before it found a match, not that there is none. The descriptions of the route and of the
  tool say what helps: another word of the name, the record's whole number, a legal person's whole registration or VAT
  number, or the type's list with the same `q`, read to its last page (it does not search e-mail addresses). A longer text alone does not, because personal terms are looked up by their first three characters (spec erratum 2).
- **Order of checks:** caller (401), read access (403, or 400 without a company), then the request, all 400: an unknown
  parameter `query.unknown-filter`, one given twice `query.repeated-filter`, a bad limit `query.invalid-paging`, then the
  `search.*` codes of the text and the types.
- **`ISearchTypeAccess.MaySearch(caller, entity)`** says which types a caller may search. The shipped one allows all, as
  `GET /records` does today; a host replaces it by registering its own. A type it refuses reads as an unknown one.
- **`records[].searchable`** in the UI metadata (and in `describe_read`) says whether a type has a search source.
- The answer goes through the redactor like every read answer and nothing in it is hidden: cards are built from members
  agents may see (GS3, `[AgentVisible]` on the hit's title and detail), so an agent gets what a person gets.
