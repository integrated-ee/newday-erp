# Generated module routes — the reporting routes in the contracts, MCP read tools, generated web types

**Goal.** One contract for every route a module serves (design rule 5). A hosted module declares each of its HTTP
routes as data — method, path, path and query parameters, request and answer records, the operation that authorizes
it, and whether agents may read through it — and maps the route from that declaration. The generator puts the routes
into `contracts/openapi.json` from the C# records, agent-readable routes become MCP read tools, the web app's report
client uses types generated from the same OpenAPI, and a drift check fails when a module maps a route it did not
declare (or declares one it does not map). The reporting module's six routes are the first to move.

**Status.** Draft by the test author, 3 Dec 2026, from #376 and the orchestrator's brief. Agents build from it; the
open questions carry the test author's choices (the orchestrator decides and logs them on #194).

**Issues.** #376 (follow-up to #365, review minor 7). Builds on `docs/specs/platform-hooks-invites.md` section 3
(#285: `EndpointContract`, `IModuleBuilder.Endpoint`, `MapContract`, Q27–Q38) and section 1 (#263: `IHostedModule`).
Closes `docs/specs/reports-and-navigation-ui.md` open question 9 (#194 item 98: report types written by hand until
hosted routes are generated). Uses `docs/specs/file-upload.md` decision 12 (#371: route operations authorized like
commands, `ICommandAccessPolicy.CheckOperation`, listed by `GET /me/commands`). The report routes and answers are
those of `docs/specs/slice-4/reporting.md` (R81–R86) and `reports-and-navigation-ui.md` (RN1–RN4).

Notation as in `docs/specs/slice-1.md`: **Given** modules, declarations or data · **When** generate, build, request or
tool call · **Then** OpenAPI, tools, problems, an HTTP outcome or a typed error (`code`, field, rule). Ids start at
GR1. "Toy" modules exist only in tests. "Generate" is `ContractSet.Generate(ModuleCatalog.Build(modules))` (with
`WithCommandScopes(ScopeCatalog.Default.ScopeFor, ...)` for the shipped modules, as the drift test does). "The
reader" is the accountant with the Bookkeeping permission set signed in with `reporting.read`; "the non-reader" the
same person without that scope. The demo company is `EstonianDemoCompany` with Acme and SI-1 (434.00, 5 Nov 2026) as in
the reporting host tests.

## Model (public surface)

### The declaration: `EndpointContract` gains three members

`NewDay.Kernel.EndpointContract` (in `src/NewDay.Kernel.Abstractions/EndpointContracts.cs`) keeps its ten positional
members and gains three init-only members, so every existing declaration still compiles and means the same:

| Member | Type | Default | Meaning |
| --- | --- | --- | --- |
| `Query` | `Type?` | null | The C# record whose members are the route's **query parameters**, in member order: the wire name is the member name in camelCase, a nullable member is optional and any other is required, a list member (`IReadOnlyList<T>`) is repeatable (`name=a&name=b`), the schema comes from the member type as for wire records (`DateOnly` `date`, `DateTimeOffset` `date-time`, `int` `integer`, an enum its kebab-case names). |
| `Operation` | `string?` | null | The **route operation** the caller must be permitted, decided by `ICommandAccessPolicy.CheckOperation(caller, Operation)` (#371), e.g. `reporting.read`. Null: the handler authorizes the caller itself (the invite link endpoint). |
| `AgentReadable` | `bool` | false | The route only reads and agents may use it: it becomes an MCP **read tool** named by `OperationId`. |

[mcp-parity](mcp-parity.md) decision 8 (#578) adds four more init-only members, all optional: `Upload`
(`EndpointUpload?`, the route takes a multipart file), `Binary` (`EndpointBinary?`, the 200 answer is a file),
`AgentWritable` (`bool`, the route changes state only through commands and becomes an MCP tool that is not read-only)
and `Command` (`string?`, the command whose permission the route checks with `ICommandAccessPolicy.Check`, for a route
authorized by a command rather than a route operation; `MapContract` checks it once, like `Operation`).

Catalog problems (`ModuleCatalogException` from `ModuleCatalog.Build`, naming the module and the culprit), in addition
to Q30:
- a query member whose wire name equals a path parameter's name;
- `Operation` given but empty or white space;
- `AgentReadable` on `PUT`, `PATCH` or `DELETE` (those methods change state; state changes are commands, rule 1);
- `AgentReadable` or `AgentWritable` without exactly one of `Operation` and `Command` (an agent tool must be listed
  and refused per caller, like a command tool);
- `AgentReadable` with an operation id that is not a provider-safe tool name (`^[a-z0-9_]{1,64}$`);
- `AgentReadable` on an endpoint whose body record and query record share a wire member name, or whose body or query
  member shares a path parameter's name (the tool's arguments are one flat object);
- since [mcp-parity](mcp-parity.md) decision 8: `AgentReadable` and `AgentWritable` both set; `AgentWritable` on a method
  other than `POST`; `Command` naming no registered command; `Upload` on a method other than `POST`, with `MaxBytes` ≤ 0,
  or with `Request` also set; `Upload` whose form or query has a member named `fileName` or `content`; `Binary` with
  `Response` also set, or with no media type.

### What the generator emits

For every declared endpoint, in addition to Q27–Q29:
- **Query parameters** under the operation's `parameters`, after the path parameters, each `{ name, in: "query",
  required, schema }` from the `Query` record; a list member has `schema.type` `array` with the element schema under
  `items`, `style: form`, `explode: true`. The query record itself is not put under `components/schemas`. A member's
  `[Hint("en", …)]` is the parameter's `description` and the tool property's `description` (GR35); every query
  parameter of a shipped route has one, so an agent knows the format (`dimension` is `CODE:VALUE`, `buckets` is
  comma-separated).
- **A path parameter of an enum type** has `schema` `{ type: string, enum: [kebab-case names] }`.
- **What an answer schema requires.** Every member is in `properties`; `required` lists the members the server always
  writes, so not an `Optional<T>?` member and not one marked `[JsonIgnore(Condition = WhenWritingNull)]` or
  `WhenWritingDefault` (a plain nullable member is written as `null`, so it stays required) (GR33). A record used as
  the request of one declared endpoint and the answer of another (or the same) is a `ContractGenerationException`
  naming the record and the operation ids: a request's `required` and an answer's `required` mean different things
  (GR34). Nested records are inlined and not checked by this rule.
- **A list answer** (`Response` = `IReadOnlyList<T>`) is `{ type: array, items: { $ref: '#/components/schemas/T' } }`;
  `T`'s schema goes under `components/schemas` by its type name.
- **`x-operation`** on the operation: the declared `Operation`; **`x-scope`**: the scope the scope catalog gives that
  operation (`WithCommandScopes(scopeFor, …)` asks `scopeFor(Operation)` for declared endpoints too). Neither key is
  written when `Operation` is null; `x-scope` is not written when `scopeFor` answers null.
- **MCP read tools** (`mcp-tools.json`) for each `AgentReadable` endpoint, after `simulate` and `explain`, in catalog
  registration order: `name` = operation id; `title` = summary; `description` = the description; `inputSchema` = an
  object of the path parameters, then the query record's members (GET) or the body record's members (POST), with
  `required` = the path parameters and the non-nullable members, `additionalProperties: false`, provider-safe keywords
  only; `annotations` `readOnlyHint: true`, `destructiveHint: false`, `idempotentHint: true`, `openWorldHint: false`.
  Endpoints remain absent from the UI metadata (Q31).

### Serving: one authorization, the same handler for REST and MCP

- **`MapContract` authorizes the declared operation.** When the contract names an `Operation`, the route resolves the
  caller (`ICallerContext`, REST surface) and asks `ICommandAccessPolicy.CheckOperation` **before** the handler runs:
  no caller → 401 `ErrorResponse` `auth.unauthenticated`; a refusal → 403 `ErrorResponse` with exactly the policy's
  `TypedError`. The handler is not called in either case.
- **`GET /me/commands` lists declared operations.** Every distinct `Operation` of the catalog's endpoints is listed
  when `PermitsOperation(caller, operation)` allows it, exactly like a registered `RouteOperation` (which stays for
  routes not yet declared); each name once.
- **MCP read tools.** `tools/list` shows an endpoint tool when `PermitsOperation(caller, Operation)` allows the MCP
  caller. `tools/call` runs the **same endpoint handler** as the route (one code path; how the call reaches it is the
  implementer's choice), with the caller resolved for the MCP surface, the operation checked by `CheckOperation`, the
  path and query parameters (GET) or the body (POST) taken from the arguments in the route's wire format (dates
  `yyyy-MM-dd`, instants ISO 8601, a list as repeated parameters). The tool result's structured content is the
  route's 200 body; an array body is wrapped as `{ "items": [...] }` (MCP structured content is an object). A 4xx/5xx
  answer becomes an error result whose structured content is the route's `ErrorResponse`. A refused call runs nothing.
  The operation is checked **exactly once** per REST request and per tool call (GR9, GR12), and **before** the
  arguments are read: a refused agent that sends bad or unknown arguments gets the policy's refusal, not
  `contract.invalid-payload`, as a refused REST caller with a bad query does (GR32).
- **Only routes `MapContract` mapped are served as tools.** `MapContract` marks every route it maps with endpoint
  metadata (a public type in `NewDay.Contracts`, so the MCP surface can see it; the name is the implementer's choice,
  e.g. `ContractRouteMarker`). A route that carries a declared contract with an `Operation` but not the marker (mapped
  by hand, e.g. `MapGet(path, h).WithMetadata(contract)`) skipped the operation check on REST; a tool call to it is
  refused with an error result `contract.unchecked-route` (rule `map-contract`) and the handler does not run (GR30),
  and the drift check reports it (`Unchecked`, GR29).
  Read tools take no `provenance` (like `explain`): they change nothing, so there is nothing to give a reason for.
  This clarifies `provenance-and-activity-log.md` PV1: its "every public command's MCP `inputSchema`" means the tools
  that run a command (`ContractSet.FindCommand(name)` finds one); every other tool but `simulate` is read-only and takes
  no `provenance` (pinned by `PV1_every_tool_is_a_command_tool_with_provenance_or_a_read_only_tool_without_it`).

### The drift check: `ModuleRouteContracts`

In `NewDay.Host`:

```csharp
public enum ModuleRouteProblemKind { Undeclared, Unmapped, Mismatch }

public sealed record ModuleRouteProblem(ModuleRouteProblemKind Kind, string Module, string Method, string Path);

public static class ModuleRouteContracts
{
    // The routes of a built host (after MapNewDay) compared with the catalog's declarations.
    public static IReadOnlyList<ModuleRouteProblem> Problems(IEndpointRouteBuilder routes, ModuleCatalog catalog);

    // Throws ContractGenerationException whose Problems name each problem's kind, module, method and path.
    public static void Verify(IEndpointRouteBuilder routes, ModuleCatalog catalog);
}
```

- **Undeclared**: a route a hosted module mapped (it carries `ModuleRouteMetadata`) that carries no `EndpointContract`,
  or carries one its own module did not declare. One problem per method of the route.
- **Unmapped**: a declared endpoint that no route carries (any route, also the host's own: the identity module's link
  endpoint is mapped by the host).
- **Mismatch**: a route carrying an `EndpointContract` whose method or template is not the contract's (paths compared
  ignoring case, as Q37 does).
- **Unchecked** (new enum value `ModuleRouteProblemKind.Unchecked`): a route carrying its module's declared contract,
  at the contract's method and path, whose contract names an `Operation`, but which `MapContract` did not map (no
  marker), so nothing checks the operation. A contract without `Operation` mapped by hand is not a problem (its handler
  authorizes itself, as the invite link's does).

The check is a generation step (a drift test runs it on the shipped host), not a start-up refusal: `MapNewDay()` keeps
starting a host whose module maps an undeclared route (the approved W1–W10 toy modules do), see open question 1.

### The reporting module

`ReportingModule.Register` declares its six routes in this order and `ReportingServer.MapRoutes` maps each with
`MapContract` from its declaration (operation ids unchanged from today's route names):

| Operation id | Method and path | Path params | Query (record) | Body | 200 answer | Agent tool |
| --- | --- | --- | --- | --- | --- | --- |
| `list_reports` | `GET /reports` | | | | `IReadOnlyList<ReportCatalogEntry>` | yes |
| `run_report` | `GET /reports/run/{code}` | `code` string | `RunReportQuery`: `from` date?, `to` date, `knownAt` date-time?, `dimension` list of `CODE:VALUE`? | | `ReportResult` | yes |
| `get_gl_detail` | `GET /reports/gl-detail` | | `GlDetailQuery`: `from` date, `to` date, `accounts` string?, `knownAt` date-time?, `dimension` list?, `limit` int?, `after` string? | | `GlDetailPage` | yes |
| `get_aged_report` | `GET /reports/aged/{kind}` | `kind` `AgedKind` (`receivables`, `payables`) | `AgedReportQuery`: `asOf` date, `buckets` string? (comma-separated days) | | `AgedReport` | yes |
| `preview_report` | `POST /reports/preview` | | | `PreviewReportRequest(DefineReport Definition, ReportParameters Parameters)` | `ReportResult` | yes (since [mcp-parity](mcp-parity.md) decision 7) |
| `explain_report_cell` | `POST /reports/explain` | | | `ExplainReportCellRequest(CellQuery Query, int? MaxLines)` | `CellExplanation` | yes |

Every one: tag `reporting`, `Operation` = `reporting.read` (so `x-scope` `reporting.read`), refusals 400
(`contract.invalid-payload`, the `reporting.*` errors), 401 (`auth.unauthenticated`), 403 (`auth.missing-scope`,
`auth.no-membership`, `auth.not-permitted`), 500 (`contract.read-too-many-rows`), 503 (`contract.read-unavailable`);
`run_report` also 404 (`reporting.not-found`). The request records replace the internal `PreviewBody` and
`ExplainBody`; the query records are new public records of the module. The wire does not change: the approved
R81–R86 and RN3 tests keep passing (in particular a token without `reporting.read` still gets 403
`auth.missing-scope` with rule `reporting.read`, now from the policy's `CheckOperation`).

### The web app

- `web/src/api/generated/openapi.ts` is **generated** from `contracts/openapi.json` (open question 6) by
  `web/scripts/generate-contracts.mjs` (`npm run contracts:generate`); `node scripts/generate-contracts.mjs --check`
  exits 0 when the checked-in file is what the generator makes and non-zero otherwise. The file starts with a comment
  saying it is generated and must not be edited. It holds **only the declared endpoints that name an operation** (the
  paths whose operation has `x-operation`) and the schemas they reference (transitively through `$ref`): no command
  paths, no generic surface, no command schema. So a command change does not touch it (GR28).
- `web/src/api/reports.ts` imports its report types from that module; it declares none of the wire records by hand
  (no `interface`, no object type literal, no string-literal union for them). Names the pages use
  (`ReportResult`, `GlDetailPage`, ...) stay exported, as aliases of the generated types. The adapters stay: they
  refuse a body that is not the record (RN tests), and read numbers as `parseJsonExact` gives them (open question 7).

## Scenarios

### 1. Declaring and generating (no Docker)

| # | Given | When | Then |
| --- | --- | --- | --- |
| GR1 | Toy module `toy.ledger` declaring `GET /toy/ledger/{account}` (`get_toy_ledger`, path `account` string) with `Query = ToyLedgerQuery(DateOnly From, DateOnly? To, DateTimeOffset? KnownAt, IReadOnlyList<string>? Dimension, int? Limit, ToyLedgerKind? Kind)` | Generate | `parameters` are, in order: `account` (path, required), `from` (query, required, `string`/`date`), `to` (query, optional, `date`), `knownAt` (query, optional, `date-time`), `dimension` (query, optional, `array` of `string`, `explode` true), `limit` (query, optional, `integer`), `kind` (query, optional, enum `opening`, `closing-balance`). No `requestBody`. `ToyLedgerQuery` is not under `components/schemas` |
| GR2 | Toy `GET /toy/ledger-accounts` with `Response = IReadOnlyList<ToyLedgerLine>` | Generate | 200 schema is `type: array` with `items.$ref` `#/components/schemas/ToyLedgerLine`; `ToyLedgerLine` is under `components/schemas` from its record (members camelCase in order, all required, no additional properties) |
| GR3 | GR1's endpoint with `Operation = "toy.read"`; the same without an operation | Generate with `WithCommandScopes(n => n == "toy.read" ? "toy.reader" : null)` | With: `x-operation` `toy.read`, `x-scope` `toy.reader`. Without: neither key |
| GR4 | Toy `GET /toy/ledger/{kind}/summary` with path parameter `kind` of enum `ToyLedgerKind` | Generate | The parameter's schema is `type: string`, `enum: [opening, closing-balance]` |
| GR5 | Toy declarations: a query member `account` on GR1's path; `Operation = " "`; `AgentReadable` on `DELETE`; `AgentReadable` without `Operation` or `Command`; `AgentReadable` with operation id `Get-Toy`; `AgentReadable` POST whose body and query both have `maxLines` | `ModuleCatalog.Build` | `ModuleCatalogException` for each, a problem naming the module and the culprit (`account`; the operation id; `DELETE`; the operation id; `Get-Toy`; `maxLines`). The four toy declarations without a conflict are accepted |

### 2. MCP read tools are generated (no Docker)

| # | Given | When | Then |
| --- | --- | --- | --- |
| GR6 | Toy module with the toy command module; `get_toy_ledger` agent-readable; `preview_toy_ledger` (POST) not | Generate; `ToMcpTools()` | Tools: the command tools, `simulate`, `explain`, `execute_plan` ([mcp-parity](mcp-parity.md) decision 10), then `get_toy_ledger`; never `preview_toy_ledger`. `get_toy_ledger`: title = summary, description contains the endpoint's description, `inputSchema` properties exactly `account, from, to, knownAt, dimension, limit, kind`, `required` exactly `account, from`, `additionalProperties` false, provider-safe; annotations read-only, not destructive, idempotent, closed-world |
| GR7 | Toy agent-readable `POST /toy/ledger/explain` (`explain_toy_line`) with body `ToyExplainRequest(ToyLedgerLine Line, int? MaxLines)` | Generate | The tool's `inputSchema` properties exactly `line, maxLines`; `required` exactly `line`; `line` is an object with `account, amount, postingDate` |
| GR8 | Two toy modules, A then B, each with one agent-readable endpoint | Generate | B's tool follows A's, both after `execute_plan` |

### 3. Serving: authorization, `/me/commands`, MCP calls (no Docker; toy hosted module, fake caller and policy)

| # | Given | When | Then |
| --- | --- | --- | --- |
| GR9 | Toy hosted module maps its declarations with `MapContract`; `toy.read` is the operation; a policy permitting `toy.read` | `GET /toy/ledger/A-1?from=2026-11-01&to=2026-11-30&dimension=DEPT:ADMIN&dimension=AREA:N&limit=5&kind=opening` | 200, the handler's JSON; the policy's `CheckOperation` was asked exactly once, for `toy.read` with the REST caller |
| GR10 | The same, the policy refusing `toy.read` with `auth.not-permitted`; then no caller | The same request | 403 `ErrorResponse` with exactly the policy's error (code, rule); then 401 `auth.unauthenticated`. The handler ran neither time |
| GR11 | The module registers no `RouteOperation` service; the policy permits `toy.read` for the caller; then refuses it | `GET /me/commands` | `toy.read` listed exactly once (three endpoints share it); then not listed |
| GR12 | GR9's host; the MCP agent permitted `toy.read` | `tools/list`; `tools/call get_toy_ledger` with `{account: "A-1", from, to, dimension: [...], limit: 5, kind: "opening"}` | `get_toy_ledger`, `list_toy_accounts` and `explain_toy_line` listed, read-only; `preview_toy_ledger` not. The call's structured content equals the REST body of GR9's request (deep equal); `CheckOperation` was asked exactly once with the person (the REST request) and exactly once with the agent (the call) |
| GR13 | GR12 | `tools/call list_toy_accounts`; `tools/call explain_toy_line` with `{line, maxLines: 3}` | The first: `{ items: [...] }` where `items` equals the REST array; the second equals the REST answer to the same body |
| GR14 | The policy refuses the agent `toy.read` | `tools/list`; `tools/call get_toy_ledger` | No toy tool listed; the call is an error result carrying the policy's error code; the handler did not run |

### 4. Drift between routes and declarations (no Docker; toy hosted modules on a built host)

| # | Given | When | Then |
| --- | --- | --- | --- |
| GR15 | Toy hosted module `toy.undeclared` mapping `GET /toy/undeclared` with `MapGet` and declaring nothing | `ModuleRouteContracts.Problems`; `Verify` | Exactly one problem `(Undeclared, toy.undeclared, GET, /toy/undeclared)`; `Verify` throws `ContractGenerationException` whose problems name the module, `GET` and the path. The host itself started (`MapNewDay` does not refuse) |
| GR16 | Toy module declaring `GET /toy/declared-only` and mapping nothing | The same | Exactly `(Unmapped, toy.declared-only, GET, /toy/declared-only)`; `Verify` throws naming it |
| GR17 | Toy module mapping `GET /toy/borrowed` with `MapContract` of a contract it did not declare (declared by no module) | `Problems` | `(Undeclared, toy.borrowed, GET, /toy/borrowed)` |
| GR18 | Toy module declaring `GET /toy/moved` and mapping `GET /toy/elsewhere` with `.WithMetadata(contract)` | `Problems` | Contains `(Mismatch, …, GET, /toy/elsewhere)` and `(Unmapped, …, GET, /toy/moved)` |
| GR19 | Toy module declaring two endpoints and mapping both with `MapContract` | `Problems`; `Verify` | No problems; `Verify` returns |

### 5. The reporting routes in the contracts (no Docker)

| # | Given | When | Then |
| --- | --- | --- | --- |
| GR20 | The shipped modules | Generate | The six paths of the table above, each with only its method, operation id, tag `reporting`, `x-operation` and `x-scope` `reporting.read`; parameters exactly as the table (names, `in`, `required`, `date`/`date-time`/`integer`/array schemas, `kind` enum); `requestBody` only on the two POSTs (`$ref` the request records); the 200 answers as the table (`list_reports` an array of `ReportCatalogEntry`); 400, 401, 403, 503 on every route and 404 on `run_report`, each an `ErrorResponse`. The checked-in `contracts/openapi.json` has the same paths |
| GR21 | The shipped modules | Generate | `ReportCatalogEntry`, `ReportResult`, `GlDetailPage`, `AgedReport`, `CellExplanation`, `PreviewReportRequest`, `ExplainReportCellRequest` under `components/schemas`, each from its record (camelCase members in order, all required, no additional properties); `ReportCatalogEntry.kind` enum `statement, gl-detail, aged-receivables, aged-payables`; `parameters` enum `period, as-of` |
| GR22 | The shipped modules | `ToMcpTools()` | Among the declared endpoint tools, in module order (after `execute_plan`): `list_reports`, `run_report`, `get_gl_detail`, `get_aged_report`, `preview_report`, `explain_report_cell`, read-only; `preview_report` is a read tool ([mcp-parity](mcp-parity.md) decision 7). Required arguments: none; `code, to`; `from, to`; `kind, asOf` (`kind` enum `receivables, payables`); `definition, parameters`; `query`. Provider-safe. The checked-in `contracts/mcp-tools.json` has the same six. No report route or record in the UI metadata |

### 6. The shipped host (Docker)

| # | Given | When | Then |
| --- | --- | --- | --- |
| GR23 | The shipped distribution on a fresh database | `ModuleRouteContracts.Problems` | No problem names a `/reports` path; every report route carries the `EndpointContract` the catalog lists for `reporting`. Every remaining problem is an `Undeclared` route of the follow-up list (not in this increment) |
| GR24 | The demo company; the reader; the non-reader | `GET /me/commands`; each GET report route | The reader's list contains `reporting.read`, the non-reader's does not; the reader gets 200 and the non-reader 403 `auth.missing-scope` rule `reporting.read` on `/reports`, `/reports/run/TB`, `/reports/gl-detail`, `/reports/aged/receivables` |
| GR25 | The demo company; the accountant's MCP agent signed in with `reporting.read` | `tools/list`; `run_report` (TB, November, `knownAt` = an instant after the seed, read at least 5 s later as `report.known-at-too-recent` requires); `get_aged_report` (receivables, 30 Nov); `get_gl_detail` (November); `explain_report_cell` with the TB receivables closing cell's `query`; `list_reports` | The six report tools listed (`preview_report` among them since [mcp-parity](mcp-parity.md) decision 7). Each structured content equals the reader's REST answer to the same request (deep equal; the catalogue as `{ items }`); the TB receivables closing amount is 434.00 |
| GR26 | The accountant's MCP agent signed in without `reporting.read` | `tools/list`; `run_report` | No report tool listed; the call is an error result with `auth.missing-scope` |

### 7. The web app uses the generated types (vitest)

| # | Given | When | Then |
| --- | --- | --- | --- |
| GR27 | `web/src/api/reports.ts` | Read its source | It imports from `./generated/openapi`; it declares none of `ReportCatalogEntry`, `ReportCatalogKind`, `ReportText`, `DimensionFilter`, `PartyRef`, `ReportCellRef`, `ReportCellQuery`, `ReportCell`, `ReportResultColumn`, `ReportResultRow`, `ReportChecks`, `ReportResult`, `CellAccountTotal`, `CellLine`, `CellExplanation`, `GlDetailLine`, `GlDetailAccount`, `GlDetailPage`, `AgedBucket`, `AgedItem`, `AgedParty`, `ControlAccountCheck`, `AgedReport` as an interface, an object type literal or a string-literal union; no other file under `web/src` (outside `generated/`) declares them as an interface |
| GR28 | `web/src/api/generated/openapi.ts` and `contracts/openapi.json` | Read the file; run `node scripts/generate-contracts.mjs --check` | The file starts with a generated/do-not-edit comment and names every report schema of GR21 and the six report paths; it names no path without `x-operation` (no `/commands/…`, `/records/{entity}/{id}`, the invite link) and no schema outside those the declared paths reach (no `CommandResult`, `PlanRequest`, no command schema such as `account.create`); the check exits 0 |

### 8. Review of #376 (code-reviewer, 3 Dec 2026)

| # | Given | When | Then |
| --- | --- | --- | --- |
| GR29 | Toy hosted module `toy.unchecked` declaring `GET /toy/unchecked` with `Operation = "toy.read"` and mapping it with `MapGet(...).WithMetadata(contract)`; the same with a contract without `Operation` | `ModuleRouteContracts.Problems` | Exactly `(Unchecked, toy.unchecked, GET, /toy/unchecked)`; without an operation, no problem |
| GR30 | GR29's module (agent-readable), the toy command module, a policy permitting everything | MCP `tools/call get_toy_unchecked` | An error result with `contract.unchecked-route`; the handler did not run |
| GR31 | (Folded into GR9 and GR12: the operation is checked exactly once per request and per call) | | |
| GR32 | The toy ledger module; the policy refuses agents (and, for REST, everyone) | MCP `get_toy_ledger` without `from` and with an unknown argument `extra`; REST `GET /toy/ledger/A-1` without `from` | The tool call's error carries the policy's code and not `contract.invalid-payload`; REST answers 403 with the policy's error. The handler ran neither time |
| GR33 | Toy answer `ToyAnswerWithOmissions(string Name, string? Plain, Optional<string?>? Note, [JsonIgnore(WhenWritingNull)] string? Remark, [JsonIgnore(WhenWritingDefault)] int Count)` | Generate | `properties` are all five; `required` is exactly `name, plain` |
| GR34 | Toy record `ToyEcho` as the body of `POST /toy/echo` and the answer of `GET /toy/echo/last` | Generate | `ContractGenerationException` naming `ToyEcho` and both operation ids |
| GR35 | GR1 with `[Hint("en", "Dimension filters as CODE:VALUE, repeatable.")]` on `Dimension`; the shipped modules | Generate | The toy `dimension` parameter and the tool property carry that text as `description`. Every path and query parameter of the four report GET routes has a non-empty `description` in `openapi.json` and in the tool's `inputSchema`; `dimension` names `CODE:VALUE`, `buckets` says comma-separated |

## Not in this increment

- **The other hosted module routes** (follow-up issue): `POST /bank/statements` (multipart) and
  `GET /bank/payment-files/{fileId}` (a file) of #370; `POST /attachments/content` (multipart) of #371,
  `GET /attachments/{id}/content`, `GET /documents/{documentType}/{number}`, `POST /documents/{documentType}/{number}/preview`;
  `POST /files` and `GET /inbox/{itemId}/content`. (`GET /vat/periods` and `GET /vat/periods/{returnCode}/{periodStart}`
  of #373 are declared since [mcp-parity](mcp-parity.md) increment 1.) They use the same mechanism; the uploads and downloads first need non-JSON bodies and answers in
  `EndpointContract` (open question 8). Until then they are the only allowed `Undeclared` problems (GR23), and the
  upload operations stay registered as `RouteOperation` services.
- Making `MapNewDay()` refuse undeclared routes at start-up (open question 1).
- Generated types for the web's bank, documents and VAT return clients (after the follow-up).
- An MCP tool for previewing an unsaved report definition (open question 4).
- Report screens or wire changes: every answer stays byte-for-byte what R81–R86 and RN1–RN4 pin.

## Open questions (with the test author's choices)

1. **Where "mapped but undeclared" fails.** Chosen: a generation step, `ModuleRouteContracts.Verify(routes, catalog)`
   on a built host, run by a drift test on the shipped distribution (GR23) and shown with toy modules (GR15–GR19).
   Why: the contract generator (`NewDay.Contracts`) sees only the module catalog, never the routes, and the approved
   W1–W10 tests start hosts whose toy modules map undeclared routes, so a start-up refusal would break approved tests
   and stop the shipped host until the follow-up declares every route. *Reverse:* once every shipped route is declared,
   call `Verify` from `MapNewDay()` in every environment and let the W tests' toy modules declare their routes (needs
   `villem-approved` for the changed tests).
2. **Query parameters as a record** (`Query = typeof(GlDetailQuery)`), not a list of parameters with `in: query`. The
   record is the C# definition of the inputs (rule 5): the OpenAPI parameters and the MCP tool's input schema come
   from it, and a handler can bind to it. Path parameters stay `EndpointParameter`s so Q30's checks keep their
   meaning.
3. **Authorization is declared.** `Operation` on the declaration, enforced by `MapContract` through
   `CheckOperation`, listed by `GET /me/commands` from the declarations: one decision for the route, the MCP tool and
   the web's offer (#371 decision 12). The reporting routes' own scope check goes; the identity policy's
   `CheckOperation` already refuses a missing scope with `auth.missing-scope` naming it (R82 stays green), and it also
   checks membership and role like a command does, which today's scope-only check did not.
4. **Agents read reports.** Chosen: `list_reports`, `run_report`, `get_gl_detail`, `get_aged_report` and
   `explain_report_cell` are MCP read tools. Reading statements and explaining their numbers is what an agent needs to
   answer "why is receivables 434?" and to check its own postings; `explain_report_cell` takes the cell's `query`
   exactly as `run_report` returned it, bounded by `maxLines` (1–1000). **`preview_report` is not a tool:** it runs an
   unsaved definition (the definition editor's need; no agent workflow uses it), its input is a whole `DefineReport`
   (the largest schema we would add to every agent's tool list), and an agent that drafts a definition validates it
   with `simulate` of `reporting.define-report` and runs it after saving. *Reverse:* set `AgentReadable` on its
   declaration; nothing else changes. **Reversed by [mcp-parity](mcp-parity.md) decision 7 (#578):** `preview_report`
   is a read tool, so everything a person does in the UI an agent can do over MCP.
5. **Array answers over MCP** are wrapped as `{ "items": [...] }`, because MCP structured content is an object; the REST
   answer of `GET /reports` stays a bare array (RN3 is approved).
6. **How the web gets generated types.** Chosen: `openapi-typescript` (MIT; a dev dependency that never ships) turns
   `contracts/openapi.json` into `web/src/api/generated/openapi.ts`, run by `web/scripts/generate-contracts.mjs`, checked
   in, with a `--check` mode the web tests run (GR28). **Amended after review (orchestrator, logged on #194):** only the
   declared endpoints with an operation (`x-operation`) and the schemas they reach are generated, not the whole
   document; generating everything gave a 40k-line file that every command PR would have to regenerate. Rejected: a TypeScript emitter in the C# generator (code we would have to write and trust; rule "prefer
   existing libraries"). New dependency to list in the PR with its licence.
7. **Numbers in the web's report types.** The web reads answers with `parseJsonExact`, which keeps every JSON number as
   its exact text. Chosen: the report types are `Exact<…>` of the generated types (a generic helper that maps
   `number` to `string`), so amounts and sequences stay exact and the type says what the value is at run time; the
   adapters validate instead of converting small integers, and the pages convert where they compute. *Alternative:*
   generate decimals and longs as strings by OpenAPI `format` (needs `int64`/`decimal` formats in the schema generator)
   and keep small integers as numbers.
8. **Non-JSON routes** (uploads, downloads) need `EndpointContract` members for the request and answer media types
   (`multipart/form-data` with a `file` part; `application/octet-stream` or the stored media type). Proposed for the
   follow-up, not here: the reporting routes need none, and the content kinds deserve their own scenarios.
9. **Record names.** `PreviewReportRequest` and `ExplainReportCellRequest` (named after their operation ids, replacing
   the internal `PreviewBody`/`ExplainBody`); `RunReportQuery`, `GlDetailQuery`, `AgedReportQuery`. They go under
   `components/schemas` by type name, so Q27's collision check covers them.
10. **`buckets` stays one comma-separated text** (`buckets=30,60,90`) as the route reads it today; a typed list would
    need `explode: false` in the declaration for no gain to a reader.
11. **Extension names** `x-operation` and `x-scope`, next to the existing `x-module`/`x-contract`; OpenAPI has no
    standard field for a per-operation permission name without a security scheme, which the contracts do not declare
    yet.
