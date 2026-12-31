# Host (`src/NewDay.Host`)

> The ASP.NET Core minimal-API host. It builds the web application around the kernel: it composes the module catalog,
> registers the PostgreSQL kernel when a database is configured, runs the token service (OpenIddict) and decides who
> may run which command, maps the generated REST and MCP surfaces, the health endpoints and the routes of every
> hosted module, and runs the platform's background workers (scheduler, personal-data maintenance). It is
> country-neutral and names no business module: modules reach it only through `IHostedModule`, and the executable that
> picks the modules and country packs is [Server](Server.md). People call it through the web app, agents through MCP,
> integrations with client credentials. It depends on `NewDay.Kernel`, `NewDay.Contracts` and `NewDay.ServiceDefaults`.

**Specs:** [platform-hooks-invites](../../specs/platform-hooks-invites.md) (hosted modules, invite links),
[generated-module-routes](../../specs/generated-module-routes.md) (module routes and their drift check),
[system-modules](../../specs/system-modules.md) (`GET /system/modules`),
[second-person-setting](../../specs/second-person-setting.md) (#1107),
[slice-2/identity](../../specs/slice-2/identity.md), [ui-permissions](../../specs/ui-permissions.md) (`GET /me/commands`),
[home-key-figures](../../specs/home-key-figures.md) (member operations),
[slice-4/personal-data](../../specs/slice-4/personal-data.md), [slice-2/currencies](../../specs/slice-2/currencies.md)
(scheduler X23, X70), [slice-4/internal-commands](../../specs/slice-4/internal-commands.md),
[explain-palette-et](../../specs/explain-palette-et.md) (scope labels),
[tenancy](../../specs/tenancy.md) (one tenant per kernel database, #449).
**ADRs:** [0003 identity slice 1](../../adr/0003-identity-slice-1.md),
[0014 identity commands and Entra sign-in](../../adr/0014-identity-commands-and-entra-sign-in.md),
[0008 slice 1 read surface](../../adr/0008-slice1-read-surface.md),
[0024 personal data crypto-shredding](../../adr/0024-personal-data-crypto-shredding.md),
[0031 member operations](../../adr/0031-member-operations.md).
**Reference:** [identity commands](../reference/identity.md) (generated).

## Concepts

- **Tenant**: one customer organisation in the identity store (`identity.tenants`); a token belongs to exactly one.
- **Person / agent / service client**: the three principal kinds. An agent is an OAuth client (e.g. an MCP host)
  acting for its owner person; a service client uses client credentials and shows as kind `plugin`.
- **Membership**: a person's access to a tenant, `Active` or `Revoked`, with role grants.
- **Role grant**: a role name plus the companies it applies to (null = every company of the tenant).
- **Role / permission set**: a role is a named list of permission sets; a permission set is a list of command patterns.
- **Command pattern**: `*`, a module wildcard such as `sales.*`, or an exact contract name (`CommandPattern`).
- **Scope**: an OAuth scope `<area>.<read|write|post|admin>` that covers a set of command patterns (`ScopeCatalog`).
  Every command maps to exactly one scope (most specific pattern wins); a command with no scope is refused.
  `ScopeCatalog.WithScopes(...)` (#552) extends the catalog with partner-declared scopes without duplicating core scopes.
  `extensions.install` and `extensions.uninstall` are tenant-level, while `extensions.set-ui-extension` and
  `extensions.remove-ui-extension` (#553) are company-scoped under `setup.admin`.
- **Member operation**: a route operation every member with a role in the company may use, whatever their scopes:
  `home.read`, `system.read`, `documents.read` (a document's render status and an attachment's bytes, spec
  [mcp-parity](../../specs/mcp-parity.md) decision 6) (`MemberOperations`). The route operation `documents.preview` is
  in the scope `documents.write`; the seeded Bookkeeping set holds the exact pattern `documents.preview` (Villem, M1 on
  #632), so the accountant and the dev MCP agent preview documents.
- **Grant ceiling**: a principal may only give, remove or revoke what its own active roles cover, for at least the same
  companies; an agent is bounded by its owner. The system actor has no ceiling.
- **Hosted module**: a module that also brings services, workers and HTTP routes (`IHostedModule`). The host CORS policy exposes `WWW-Authenticate`, `Location`, `Retry-After` (a busy server's seconds, #95), `X-Next-After` and `X-Query-Summary` (#538).
- **Subscriber lease**: a PostgreSQL session advisory lock that makes a background subscriber run on one instance.

## Streams and state

The identity module's state is kept as kernel **records** (versioned states, not event streams), installed by
`IdentityModule.Register`:

| Record category | Key | State | Notes |
|---|---|---|---|
| `identity.permission-set` | name | `PermissionSetState(Name, Commands)` | |
| `identity.role` | name | `RoleState(Name, PermissionSets)` | |
| `identity.invitation` | invitation id | `InvitationState` (email, roles, status `Pending`/`Accepted`/`Cancelled`, link key hash, accepting identity) | |
| `identity.membership` | person id | `MembershipState` (email, display name, status, linked identity, roles, invitation) | |
| `identity.email` | `{tenant}:{email}` | `EmailIndexState(Email, PendingInvitation, ActivePerson)` | lookup: one pending invitation and one active person per email |
| `identity.linked-identity` | `{tenant}:{hash}` | `LinkedIdentityIndexState(Issuer, Subject, PersonId)` | hash = base64url SHA-256 of issuer + LF + subject |
| `identity.owner` | `{category}:{key}` | `RecordOwnerState(Tenant)` | which tenant created a permission set, role, invitation or membership |

Name-keyed records are not tenant-partitioned by key, so the handlers check `identity.owner` and refuse a name another
tenant owns (`identity.name-taken`); reads filter out foreign records the same way.

**Projection into the token service's tables.** `IdentityRecordProjection` (an `IRecordCommitSink`, ADR 0014) writes
`identity.permission-set`, `identity.role` and `identity.membership` records into the EF Core tables of
`IdentityDbContext` (schema `identity`: `tenants`, `persons`, `memberships`, `permission_sets`, `roles`,
`role_assignments`, `agent_principals`, `clients`, plus OpenIddict's applications, authorizations, tokens and scopes)
**inside the kernel's commit transaction**. The token service and the authorizer read these tables uncached on every
call, so a committed identity command takes effect on the next request.

Other host-owned tables (never kernel migrations):

- Schema `e_invoicing` (`EInvoicePollLeaseSchema`), read and written by the [e-invoicing module's](Modules.EInvoicing.md)
  stores:
  - `poll_lease`: key `(tenant, company, kind)`, kinds `inbound` and `delivery-status`; columns `holder`, `token`, `started`,
    `expires`. Migration adds the `kind` column to a pre-#307 table.
  - `receiver` (#84): key `(channel, environment, registration_number)`, the copies of the channels' receiver registers.
  - `receiver_sync` (#84): key `(channel, environment)`, where each copy stands. Neither has a tenant: the list is the
    operator's and holds nothing of a tenant's.
  - `send_wait` (#84): key `(tenant, stream, version)`, the sends that wait for their next try, each with the environment of
    its channel and whether the channel has answered already.

  One migration creates all four; the three of #84 are added to a database that has only the leases, and what is there stays.
- Subject keys for personal data live outside the tenant database (`PersonalData:KeysConnectionString`, by default the
  database `{tenant}_keys`), via `PostgresPersonalDataKeyStore`. The host opens it with `createOnFirstUse` =
  `Database:MigrateOnStartup`: with migration off the server only checks that the key database and `personal_data_key`
  exist and never creates them (#666); the `migrate` job creates them.

## Commands

All are identity module commands, handled by pure handlers in `IdentityHandlers`. Scope: `identity.admin`
(`identity.*` is tenant-level, so only a role granted for every company can run them). Member names and labels are in
the [reference](../reference/identity.md).

| Command | What it does | Main refusals | Compensation |
|---|---|---|---|
| `identity.define-permission-set` | Saves a set of command patterns (name ≤ 100 chars, no `/`). Equal definition saves nothing. | `invalid-name`, `invalid-command-pattern`, `name-taken`, `grant-exceeds-own` (every pattern must be the issuer's for every company) | redefine |
| `identity.define-role` | Saves a role as a list of defined permission sets. | `invalid-name`, `unknown-permission-set`, `name-taken`, `grant-exceeds-own` | redefine |
| `identity.invite-person` | Creates a pending invitation (email trimmed, lower-cased) with role grants and expiry; cancels an older pending invitation for the same email (I11). | `invitation-id-required`, `invitation-exists`, `invalid-email`, `unknown-role`, `duplicate-role`, `invalid-companies`, `grant-exceeds-own`, `already-member` (suggests `identity.assign-role`), `invalid-link-key-hash` | `identity.cancel-invitation` |
| `identity.cancel-invitation` | Cancels a pending invitation. | `invitation-not-found`, `invitation-not-pending` | invite again |
| `identity.assign-role` | Gives an active member a role (replaces its companies if held; same companies saves nothing). | `not-a-member`, `unknown-role`, `invalid-companies`, `grant-exceeds-own` | `identity.remove-role` |
| `identity.remove-role` | Takes a role from an active member. | `not-a-member`, `role-not-assigned`, `grant-exceeds-own` | `identity.assign-role` |
| `identity.revoke-membership` | Ends a membership; roles stay on the record for history; clears the email index's active person. | `not-a-member`, `grant-exceeds-own` | a new invitation |
| `identity.accept-invitation` *(internal)* | Issued only by the token service at sign-in. Links issuer + subject to the person, makes them an active member with the invitation's roles, writes the email and linked-identity indexes. Accepted when pending, not expired, and either the verified email matches or the link key hashes to the stored hash. | `person-id-required`, `identity-required`, `invitation-expired`, `invitation-mismatch`, `already-member`, `identity-linked` | `identity.revoke-membership` |
| `identity.issue-invitation-link` *(internal)* | Issued only by `POST /api/identity/invitations/{id}/link`: stores the hash of a fresh key, replacing an older link. The issuer must hold every role of the invitation. | `invitation-not-found`, `invitation-not-pending`, `invitation-expired`, `grant-exceeds-own`, `invalid-link-key-hash` | issue again |

Internal commands (`[InternalCommand]`) are refused on REST and MCP with `auth.internal-command`. The scope
`documents.admin` holds the route operation `documents.upload-logo` and `documents.clear-company-logo` (#503).
`GenericRestoreGuard` refuses the kernel's `record.restore-version` on any `identity.*` record
(`identity.restore-not-allowed`, spec I28): restoring a membership would re-admit a person without an invitation.

Nothing here posts to the ledger.

## Events

Identity has no events of its own; its records are versioned and their history is readable at
`GET /history/identity.*/…`, which needs `identity.admin` ([below](#records-about-access-and-personal-data)).

## Read side

- **`identity.people`** (query and grid view, Setup section, nav order 90, scope `identity.admin`): members
  (`active`/`revoked`) and pending invitations (`invited`), with roles joined by ", ". Reads all states of the
  membership and invitation categories (up to 10 000 rows) and drops records another tenant owns.
- **`GET /api/identity/me`**: the signed-in principal (`IdentityMe`).
- **`GET /me/commands`** (served by the contracts surface, decided here): the commands and route operations the caller
  may use in the company named by `X-Company-Id`, with the same decision as `CommandAccess` but without logging
  refusals.
- **`GET /system/modules`** (`SystemModule`, member operation `system.read`, agent-readable): core version (the
  `NewDay.Kernel` informational version), kernel schema version, contract version, installed modules and
  localizations, and for the caller's company its country, country packs and which extension points are provided or
  missing. Composed by `SystemOverview.Build` from the catalog; the Setup page view `system.modules` (nav order 120)
  opens the web page. Each pack row has its status and the notice of its automatic update (#505, spec
  auto-pack-updates §7). `secondPersonRequired` (#1107) says whether the company needs a second person; true without a company
  or a record. `policy.set-second-person` is in `setup.admin`, beside `policy.update`.
- **Scopes (#505).** `setup.admin` names `countrypack.apply` and `countrypack.acknowledge-update` explicitly rather
  than `countrypack.*`, so the pack update worker's internal commands (`countrypack.apply-additions`,
  `countrypack.record-additions-refusal`) have no scope and no route. For the same reason it names `year-end.close`,
  `year-end.reopen` and `year-end.hard-close` (#71) rather than `year-end.*`: the internal `year-end.reverse-closing`
  has no scope.
- **`GET /`**: `ServiceDescription(service, modules, countryPacks)`.
- **Principal names** (`IPrincipalDirectory` → `IdentityPrincipalDirectory`): a person who has or had a membership in
  the caller's tenant, an agent with its client and owner, a service client as kind `plugin`; other tenants' principals
  are not found (ADR 0009 item 1).
- **`person` lookup** (`KernelSlots.PersonLookup`, #140 A2): the tenant's active members whose roles cover the
  caller's company (only a role whose company list is null covers every company; an empty list covers none), id = the person's actor id (GUID, "D" format),
  label the display name, detail the email; other tenants' records are dropped. The picker for `stock.post-count`'s
  `countedBy`.

### Records about access and personal data

Spec [identity](../../specs/slice-2/identity.md), I61. One right, the scope `identity.admin`, opens the histories of
`identity.*` and `person-data.*` records, and every approval and schedule that carries such a command. Anyone else gets
the answer for a record that does not exist, on REST and through the MCP read tools.

- **Which commands these are is said in one place**, `ScopeCatalog.IsGuarded`, from the patterns of that scope: a command put
  under it is guarded with it, and so are the records of its family. `GuardedCommandTests` (architecture) fails when a new
  tenant-level command is neither guarded nor listed as open, when a new type stores or shows commands the rule does not
  read, and when an approval or a schedule gets a view it does not know.
- **`IdentityReadAccessPolicy` asks it twice.** `CheckHistoryAsync` judges a record by its category before anything is read.
  `CheckContents` judges what is about to be shown: every version of a history, the view of a record, a state or an event a
  command answers with. An approval counts by its steps and follow-ups, and a held `schedule.create` or `schedule.update` by
  the steps of the schedule it saves (`CarriedCommands`, [Kernel](Kernel.md)). What cannot be told, e.g. a stored command that
  no longer reads, is refused. The check reads nothing itself: it judges what the surface has read.
- **An error about these commands is told by its code** (`ScopeCatalog.IsGuardedError`: `identity.*`, `personal-data.*`). Its text,
  where a schedule run stored before #741 still holds one, is for the same readers (`MayReadErrorText`, [Contracts](Contracts.md)).
- **One step is asked about with the same call.** `CheckContents(caller, approval, [step])` says whether this caller may see
  what one step or follow-up (a `ProposedStep`), or one command of a plan, contains. A surface that shows a request step by
  step asks so and keeps no list of its own. What a command answers with is judged so ([Contracts](Contracts.md)).
- **Approving such a plan needs the right to run the command**, scope and role at that moment, also when the plan carries it
  as a follow-up or in a schedule it saves (`ICommandAccessPolicy.IsGuarded`, asked by the approver ceiling in
  [Contracts](Contracts.md)). The same goes for whoever made a plan that approves it. An internal command is nobody's to
  approve, unless it declares an approver operation: then the right is that operation. Rejecting needs none of this.
- **Approvals and schedules of ordinary commands stay open** to every member of the company. A schedule whose steps are
  ordinary now is open as a record, also when an earlier version closes its history.
- **Partner modules and plugins.** A partner cannot add a command to these families (`ScopeCatalog.WithScopes` and the
  extension verifier refuse the prefixes), so a partner's own commands are ordinary ones. A WebAssembly plugin sends no
  command of these families as a follow-up (`ReservedCommands`, [Plugins](Plugins.md)). One that a module in the server's own
  process adds, or that an approval stored earlier holds, counts like any other.

## Extension points

**`IHostedModule`** (spec platform-hooks-invites section 1, #263). A module implementing it adds
`AddServices(services, HostedModuleContext)` (called from `NewDayHost.CreateBuilder` after the host's own services, in
module order) and `MapRoutes(routes)` (called from `MapNewDay` after the host's routes). Each module's routes go into a
group that tags them with `ModuleRouteMetadata(module)` and requires an authenticated caller unless the route says
`AllowAnonymous()`. After mapping, the host refuses two routes with the same method and normalised template when a
module owns either (`InvalidOperationException` at start-up). Implemented today by `BankModule`, `DocumentsModule`,
`InboxModule`, `ReportingModule`, `HomeModule`, `EInvoicingModule`, `TaxReturnsModule` and the host's own
`SystemModule`.

**`MapContract(contract, handler)`** (`EndpointContractRoutes`, spec generated-module-routes Q38): maps a route from a
declared `EndpointContract` (method and path read from it, contract attached as metadata). Secure by default: with
identity installed it requires the `newday-api` policy unless the handler authenticates itself. When the contract names
an `Operation`, an endpoint filter asks `ICommandAccessPolicy.CheckOperation` first: 401 without a caller, 403 (400 for
`auth.company-required`) with the policy's typed error (GR9, GR10). When it names a `Command` instead
([mcp-parity](../../specs/mcp-parity.md) decision 8), the filter is `CommandRouteAuthorization.RefusalAsync`: 401 without
a caller, otherwise exactly the refusal `POST /commands/{name}` gives the same caller (the policy's `Check`, 403). A
declaration names at most one of `Operation` and `Command` (a catalog problem otherwise). The drift check's `Unchecked`
covers a declaration with a `Command` mapped by hand too, and a route counts as serving a declaration only when its
contract has the same operation id, method, path, operation and command (`McpParity.SameEndpoint`). Because the check
runs before the handler, a route moved to `MapContract` with an operation refuses a caller without it (403
`auth.missing-scope`) before its read-access check (e.g. the VAT period routes, which before answered 400
`auth.company-required` to such a caller without a company). An MCP
tool call that already checked the operation or command for its caller (before reading the arguments, GR32) leaves it
in `HttpContext.Items`, so the route checks it once.

**Large MCP requests** (`McpLargeRequestGate`, [mcp-parity](../../specs/mcp-parity.md) decision 5, MP35–MP39, and the
orchestrator's ruling on the #633 gate for bodies of unknown length). The SDK reads a whole JSON-RPC body into memory and
an upload tool's file is in it as base64, so on `/mcp` only:
- The request size limit is 16 MiB (`IRequestSizeLimitMetadata`; Kestrel answers a larger body 413 when the SDK reads
  it). The gate adds no 413 of its own, and a declared `Content-Length` over the limit takes no slot.
- A large request takes one of 2 slots, at most 1 per caller (the principal id it authenticated as), inside the endpoint
  (after authentication and authorization). A `POST` with a `Content-Length` over 1 MiB takes it before the SDK reads the
  body. A body of unknown length (chunked, as the SDK client and the test server send) is passed through with its body
  counted and takes the slot when it grows past 1 MiB while it is read. A small request never takes a slot, so it is
  never `upload.busy`, however many large requests run.
- With no slot free the answer is 503 `upload.busy`, `Retry-After: 10`, the REST error body (rule
  `mcp-large-request-slots`). For a growing body the refusal is thrown from the body read and answered by the gate if
  the response has not started (the request is aborted otherwise). A large request whose caller does not resolve is
  refused 401 `auth.unauthenticated` with no slot (a declared one before its body is read).
- While it holds a slot the request's minimum body data rate is 64 KiB/s after 5 s: Kestrel enforces it over HTTP/1.1.
  Where the server cannot set it per request (Kestrel's HTTP/2 and HTTP/3 throw `NotSupportedException`, other servers
  have no feature) the gate cancels the pending read and aborts the request unless the rest of the body is read within
  5 s plus that rest (16 MiB less what was read, for a body of unknown length) at 64 KiB/s.
- The slot is released exactly once when the request ends. The gate's slots are its own (a DI singleton of plain
  counters under one lock), separate from the upload routes' `MultipartUpload` slots, which a tool call takes only after
  the body is parsed, so the two cannot deadlock. `NewDayHost` registers it (`AddServices`) and maps it through
  `MapNewDayContracts(McpLargeRequestGate.Configure)`.

**MCP parity** (`McpParityTests`, MP60–MP65): every route the shipped host serves (Testing, no database) and the identity
host serves is a command route, `POST /explain`, a declared tool route mapped with `MapContract`, or an entry of
`McpParity.AllowList` (Contracts.md); the identity host's OAuth and sign-in routes are `IdentityHost` entries, the fake
Entra routes `Development` entries.

**Route drift check** (`ModuleRouteContracts.Problems` / `Verify`, GR15–GR19, GR29): compares a built host's routes with
the catalog's declared endpoints and reports `Undeclared`, `Unmapped`, `Mismatch` and `Unchecked` (declared with an
operation but not mapped with `MapContract`). Contract generation fails on any problem.

**Seams the host fills for the kernel and the contracts surface** (registered by `AddNewDayIdentity` when a database is
configured): `ICommandAccess` (`CommandAccess`), `ISchedulePrincipals` (`IdentitySchedulePrincipals`; its
`RefusalOfAsync` answers for whoever asked for a plan that approves another approval, with their role now; unlike a schedule
they may run a tenant-level command, #921), `ICallerContext`
(`IdentityCallerContext`), `ICommandAccessPolicy`, `IReadAccessPolicy`, `ICompanyAccess`, `IPrincipalDirectory`; the
platform services `IBlobStore` (`LocalFolderBlobStore`; `Storage:Provider` other than `Local` stops start-up) and
`ISecretStore` (`ConfigurationSecretStore`: secret `x` is configuration `Secrets:x`).

**`company.member`** (`KernelSlots.CompanyMember`, chained; `IdentityCompanyMembers`, #140 A2): answers from the
membership record `identity.membership/{person}` with a version read, so a revocation racing a command reruns it.
Any GUID spelling is accepted and the answer carries the canonical id (`Guid.ToString("D")`). Revoked → `Revoked`;
active with a role covering the company (a null company list covers all) → `Active`; anything else (not a person id, unknown,
another tenant's record, no role here) falls through to the previous provider. The host's own three-state
`MembershipStatus` (active, suspended, revoked) lives in namespace `NewDay.Host` so it does not clash with the kernel's
two-state `NewDay.Kernel.MembershipStatus` in files that import both. `IdentityModule` is the only `IHostModule`, so no
other module or extension can answer this slot ([inventory](../../specs/inventory.md) erratum #945).

**Scopes** are a fixed table in `ScopeCatalog.Default`, not a provider slot: a new module's commands stay closed until a
scope pattern covers them. A module a hoster adds in code extends the registered catalog itself
([Server](Server.md)). Commands deliberately without a scope (only workers run them): `documents.record-rendering`,
`documents.record-render-failure`, `email.record-*`, `e-invoice.record-*`, `e-invoice.receive`, `inbox.receive`,
`vat.record-filing-result`, `approval.request`. Tenant-level patterns: `company.create`, `identity.*`, `feature.*`,
`release-ring.*`, `person-data.*`, `extensions.*` (`setup.admin` covers `extensions.*`, #35). Inventory (#140): `inventory.setup` covers `item.*`, `location.*` and `inventory.*`;
`stock.post` covers `stock.*`. Orders (#139): `purchase.order` covers the six purchase order commands
(`purchase.create-order` … `purchase.reopen-order`), `purchase.receive` covers `purchase.post-receipt` and
`purchase.reverse-receipt`, and `inventory.setup` also covers `order.set-posting-setup`. The Bookkeeping set's
`purchase.*` already covers the order and receipt commands, so an accountant is granted both new scopes. Orders O2:
`sales.order` covers the six sales order commands (`sales.create-order` … `sales.reopen-order`) and `sales.ship`
covers `sales.post-shipment` and `sales.reverse-shipment`; Orders O3 adds `purchase.post-return-shipment` and
`purchase.reverse-return-shipment` to `purchase.receive`, and `sales.post-return-receipt` and
`sales.reverse-return-receipt` to `sales.ship`; the Bookkeeping set's `sales.*` grants both to an
accountant. Costing (#141, spec costing): `cost.adjust` covers the one command `cost.adjust`, which the costing worker
sends as the system actor `inventory.costing` and a person may send as the close step for pending cost. The Bookkeeping
set holds the exact pattern `cost.adjust` (#481; not `cost.*`), so an accountant clears the `cost.pending` close blocker
and the admin (`setup.admin`) then closes the period. The inventory
module's hosted `CostingService` is registered through `IHostedModule` like the other module workers. Tax returns
(#495, spec vat-returns-history decision 17): `vat.file` covers `vat.file-return`, `vat.amend-return` and
`vat.set-first-period` (the first period decides which periods are due, a compliance decision like filing).
Manufacturing M1 (#150): `manufacturing.setup` covers `work-center.*`, `overhead-rule.*`, `bom.*`, `routing.*` and
`manufacturing.*`; `standard-cost.manage` covers `standard-cost.create-version`, `standard-cost.set` and
`standard-cost.roll-up`; `standard-cost.activate` covers `standard-cost.activate`, which revalues stock.
Planning P1 and P2 (#492): `planning.setup` covers `planning.set-item-parameters`, `planning.set-sourcing` and (P2) `planning.set-cut-pattern`. The plan reads
need no scope; the agent tool `planning_plan` is a declared route whose operation is the member read `home.read`.
Planning P3: `planning.propose` covers `planning.save-proposals` and `planning.discard-proposals`; `planning.approve`
covers `planning.accept-proposals` (the handler also requires a person). The set list and record need no scope.

## Sales assistant scopes (#582)

The scope catalog has `crm.manage` (label "Sales manager" / "Müügijuht"): `sales-account.*`, `follow-up.record` and
the read-side operation `follow-up.manage-all` (see and act on every salesperson's follow-ups). `crm.write` also covers
the feedback commands `follow-up.complete`, `follow-up.snooze`, `follow-up.dismiss` and `follow-up.reopen`, and the
operation `follow-up.preview` of the route `POST /follow-ups/preview`; `setup.admin` covers `follow-up.set-settings`.
The seeded Bookkeeping set holds the same patterns (`sales-account.*`, `follow-up.record`, `follow-up.manage-all`,
the four feedback commands and `follow-up.preview`), since `crm.*` does not cover them ([sales-assistant](../../specs/sales-assistant.md), decision 4).

## Annual report scopes (#89)

`reporting.admin` also covers `annual-report.set-mapping` and `annual-report.set-comparatives` (spec
[annual-report.md](../../specs/annual-report.md), increment A); the annual report reads are on `reporting.read`.
`annual-report.file` (label "Annual reports" / "Majandusaasta aruanded") covers the one command
`annual-report.record-filing` (increment C): `reporting.admin` does not include it, the command refuses anyone but a
person, and the seeded Bookkeeping set does not hold it, so only the admin's *Everything* set grants it out of the box.

## Manufacturing scopes (#151)

The scope catalog has `production.order` (create, change, release and cancel orders; reserve and release material),
`production.post` (consumption, time, progress, output, reversal) and `production.close` (close, reopen);
`cost.adjust` also covers `production.adjust-cost`, `production.settle-variances` and
`production.settle-fixed-overhead`; `inventory.setup` also covers `lot.correct-attributes`.
Manufacturing M3b (#522): `cost.adjust` also covers `cost.settle-cycle`.
The hosted `CostingService` also runs the period-end cycle settlement pass (`Costing:CyclePassInterval`, default
15 minutes, zero turns it off) for the tenants the `TenancyGuard` serves, with today in each company's time zone from the
host's `TimeProvider` (see [Modules.Inventory](Modules.Inventory.md), "Cyclic production contracts").
The same service tries the items and locations whose costs are pending, at the start and then every
`Costing:PendingPassInterval` (#924; default 15 minutes, zero turns it off, also at the start), for the companies of the
tenants the `TenancyGuard` serves (see [Modules.Inventory](Modules.Inventory.md), "Workers and integrations").
The hosted `ProductionCostingService` likewise runs the period-end variance pass (#597;
`ProductionCosting:PeriodEndPassInterval`, default 15 minutes, zero turns it off; see
[Modules.Manufacturing](Modules.Manufacturing.md), "The period-end variance pass").
For the bounds of these three intervals see *How long the background services wait* below.

## Identity and access

**Token service.** OpenIddict server on `/connect/authorize`, `/connect/token`, `/connect/endsession`,
`/connect/revocation`: authorization code with PKCE (S256 only), client credentials and refresh tokens. Lifetimes:
access token 10 min, code 2 min, ID token 10 min, refresh 30 days. Scopes registered: `openid`, `offline_access`,
`profile` and every catalog scope; the token response always states the granted `scope` (`AttachGrantedScopes`, for MCP
hosts). Signing and encryption certificates come from the secrets `identity-signing-certificate` and
`identity-encryption-certificate` (base64 PKCS#12); outside Development and Testing they are required, there ephemeral
keys are generated. Claims added: `nd_tenant`, `nd_tenant_slug`, `nd_kind`, `nd_obo`, `amr`, `auth_time`. Also
`/.well-known/oauth-protected-resource` for MCP clients. An agent's first authorization needs the person's consent per
tenant; the agent principal is created then with a ceiling of every command.

**Sign-in options** (`AddNewDayIdentity` refuses unsafe combinations at start-up):

| Option | Where allowed |
|---|---|
| Dev sign-in (`Identity:DevSignIn`, pick a seeded user, no password) | Development and Testing (default on there) |
| Dev password sign-in (`Identity:DevPasswordSignIn`, password from secret `identity-dev-password-<user>`) | Development, Testing, Staging; never with dev sign-in |
| Entra ID (`Identity:Entra`, multi-tenant app, `AllowedTenants` required, client secret or certificate) | everywhere |
| Fake Entra (`Identity:Entra:Fake`, served in-process at `/_fake-entra`) | Development and Testing |

Entra sign-in (`EntraSignIn`) checks the issuer per directory (`iss` = template with the token's `tid`), refuses
directories outside `AllowedTenants` (`identity.unknown-tenant`), finds the person by issuer and `oid` (never by email),
and accepts an invitation through `identity.accept-invitation`. Step-up (`prompt=login` or a `max_age` older than the
session) signs the person in again (bank spec B98). Sign-out asks for confirmation unless an `id_token_hint` is given
(logout CSRF). The session's sign-in time is the ID token's `auth_time` (the local fake stamps the host clock). An ID token
without it leaves the person with no sign-in time, so step-up and the commands only a person signed in may run (#813,
[ADR 0063](../../adr/0063-person-only-commands.md)) are refused to them; the host then logs warning 4622 naming the
issuer (the directory, never the person), once per process and issuer (`EntraRuntime.IssuersWithoutAuthTime`). The
live registration gets the optional claim from `infra/live/entra.sh`.

**Invite links** (`InvitationLinkEndpoint`, #264): `POST /api/identity/invitations/{invitationId}/link` makes a key from
the CSPRNG at the edge, issues `identity.issue-invitation-link` with only its hash, and returns the link
`{issuer}account/invitation?tenant={slug}&id={id}&key={key}` once. Only a person's token issued to the web client
`newday-web` may call it. Keys are compared in constant time (`InviteLinkKeys.Matches`). `LogRedaction` wraps the logger
factory so any `key=` query value is masked in every log message, structured value and exception text; start-up fails
if the factory was replaced. The value of any `q=` parameter (a search text) is masked the same way
([below](#search-text-in-logs-and-traces-122)).

**Command access** (`CommandAccess.Decide`), in order: a valid token (`auth.unauthenticated`), the command has a scope
(`auth.unknown-command`), the token carries it (`auth.missing-scope`), a company when the command is company-level
(`auth.company-required`), an active membership (for an agent: active agent and active owner;
`auth.no-membership`), and a role in that company whose patterns allow the command (for an agent: its own list
intersected with its owner's roles; `auth.not-permitted`). Every attempted refusal is logged (event 4601). The company
comes from `X-Company-Id` or, when the principal works in exactly one company, that one.

**Dev tenant seed** (`IdentityStartup`, when `Identity:SeedDevTenant` is on; default in Development and Testing or with
dev password sign-in): tenant `dev`, users `admin@dev` (role Admin = permission set Everything `*`, every company) and
`accountant@dev` (role Accountant = Bookkeeping, demo company only), clients `newday-web` (public, PKCE, first party),
`newday-mcp` (agent, allow-list = Bookkeeping without `payment-file.*`) and `newday-dev-service` (client credentials).
Fixed ids are in `DevTenant`. Permission sets gain new seeded patterns on restart (I49), but the agent's allow-list is
written only when the client is first created: on a dev database seeded before #481 the agent does not gain
`cost.adjust`, which is accepted because the costing worker normally runs `cost.adjust`. The seed reads first and issues identity commands only for what is missing, so a restart
issues none and an admin's later changes stay (I33, I49). It runs under an advisory lock and keeps retrying in the
background if the database is down.

**One tenant per kernel database** (#449, spec [tenancy](../../specs/tenancy.md); `OneTenantPerDatabase`,
`TenancyGuard`). The host has one kernel database and the kernel's reads ignore the tenant, so until tenant routing
(#266) a host outside Development and Testing (compared case-insensitively; `Staging`, `Prod`, `Demo` all count as
production) serves at most one tenant of `identity.tenants`; zero is allowed. `OneTenantPerDatabase.Check` is the one
pure rule: otherwise it returns `tenant.one-per-database` (field `tenant`, rule `one-tenant-per-database`, arg
`tenants`), naming every slug in ordinal order and pointing to #266. It is applied:

- at startup, by `IdentityStartup`, before the dev seed (counting the dev tenant when the seed would add it, so a
  production-like database with a customer tenant never gets dev records) and again after it: a production-like host
  with several tenants throws `OneTenantPerDatabaseException` and does not start (event 4630). When the database was
  unreachable at start and the check refuses on the background retry, the host stops itself
  (`IHostApplicationLifetime.StopApplication`). Development and Testing start and log one warning naming the tenants
  (event 4631);
- on every request, by middleware placed after CORS and before authentication, so the API, MCP, the token service and
  the sign-in pages all answer HTTP 503 with the typed error. Only `/health` and `/alive` pass. The result is cached
  for 5 s (`TenancyGuard.CacheFor`). Development and Testing never read the store for the check. Elsewhere, when the
  identity store cannot be read the state is unknown and the host fails closed: 503 with `tenant.check-unavailable`
  (field `tenant`, rule `one-tenant-per-database`; event 4633 in the log), remembered for 1 s
  (`TenancyGuard.FailureCacheFor`) so an outage costs one connect timeout per second, not one per request. The body is
  the bare `TypedError`, as spec TN6 reads it. No database constraint stops a second row, because development seeds
  several tenants;
- by readiness: the `one-tenant-per-database` health check makes `/health` unhealthy while the check refuses or the
  store cannot be read; `/alive` stays up;
- by the loops over tenants: `ScheduleWorker`, the e-invoicing poll, the inbox poll and the costing service's pass over
  pending items take their tenants from `TenancyGuard.TenantsToServeAsync`, which returns none and logs an error (event 4632)
  while the check fails.
  Event subscribers (documents, email, tax filing, inbox hand-on) deliver only what already committed and are not
  gated.

**Demo data (#406, [spec](../../specs/demo-data.md) 1.3, 1.5; ADR 0035).** `DemoData.Allowed(environment,
configuration)` is the one rule for demo data: Development and Testing unless `Identity:SeedDevTenant=false`, Staging
only with `Seed:DemoData=true`, never elsewhere (it moved here from the server's demo company seed). `NewDayHost.CreateBuilder`
registers its answer as the singleton `DemoDataAllowance(bool Allowed)`, which also implements the contracts'
`IDemoDataGate`; the demo company seed, `GET /system/modules` (`demoDataAllowed`) and the gateway read that one service,
so a test replaces it to get a host that refuses. The identity module declares the provenance source kind `demo` (no
existence check; see Contracts) only when built with `IdentityModule(demoData: true)`; `NewDayHost.CreateBuilder`
installs it with the answer of `DemoData.Allowed`, so a server that refuses demo data does not offer the kind. The dev seed registers a third agent client, `newday-demo-data`, in Development and
Testing only (never in Staging, even with `Seed:DemoData`): a public native client like `newday-mcp` (code + PKCE S256,
loopback redirects of any port, consent on first sign-in), its client row named `newday-demo-data`, and its agent
principal `DevTenant.DemoDataAgentId` (`0d000000-…-0000000000b2`) owned by `accountant@dev`, with the ceiling
`IdentityStartup.SeededDemoDataAgentCommands`: exactly the bookkeeping agent's commands of the spec's actor table and
`crm.*`, and since D2 (#583, decision 23, approved by Villem on 7 Dec 2026) the seven order commands of the routine order
flow (`purchase.create-order`, `purchase.issue-order`, `purchase.post-receipt`, `sales.create-order`,
`sales.release-order`, `sales.post-shipment`, `sales.post-invoice`); item, location, stock-document and production
commands stay off it. The seed reads first and adds only what is missing (tables only, no commands), so a restart adds
nothing; a stored ceiling that is an earlier seed (`EarlierDemoDataAgentSeeds`: `[*]` and D1's list without the order
commands) becomes the current one, a list an admin changed is kept, as for the MCP agent. **Scopes:** on a Development or Testing host this one agent's scopes are
judged by its owner's reach (`CanHold` with `AgentCommands = null`, in `GrantedScopes`, also on consent and refresh),
so the command ceiling, checked per command, is what refuses a person-only or setup command (`auth.not-permitted`,
DD73), not a missing scope. Elsewhere, and for every other agent, scopes stay narrowed to what the agent's ceiling and
its owner can hold.

## Workers and integrations

| Worker | Schedule | What it does |
|---|---|---|
| `ScheduleWorker` | every `Scheduler:TickSeconds` (default 60) | For every tenant in `identity.tenants` (none while the one-tenant check fails, #449), `ScheduleRunner.RunDueAsync`: runs due schedule occurrences as their principals (authorized by `IdentitySchedulePrincipals` with the same rules as a token). Stateless; what is due comes from the run streams, so a restart or a second replica repeats nothing (X70). Logs commands whose module declares a scheduled input but none is registered (event 4703). |
| `PersonalDataMaintenanceWorker` | at start, then every `PersonalData:MaintenanceHours` (default 24) | `RunPersonalDataMaintenanceAsync`: shreds the document key of every subject erased during retention whose retention has ended (PD27). Idempotent. |
| `DatabaseStartCheck` | starting phase (`IHostedLifecycleService.StartingAsync`), only with a database and `Database:MigrateOnStartup` off | `NewDayDatabase.EnsureMigratedAsync`: outside Development and Testing a missing piece fails the start (below); in Development and Testing it logs one Warning and the host starts. Creates nothing. |
| `IdentityStartup` | at start | Creates the `identity` schema when missing (`Database:MigrateOnStartup`), seeds the dev tenant, then applies the one-tenant-per-database check (refuses to start, or warns in Development and Testing). |

**Subscriber leases** (`SubscriberLease`): `pg_try_advisory_lock` keyed by the first 8 bytes of
SHA-256(`newday.subscriber:{name}`) on a dedicated connection, polled until free; disposing (or losing the connection)
releases it. Nine workers of the modules run under one, each on one server at a time: inventory and production costing, the
number-series index, documents rendering, email, the bank and e-invoice inboxes, e-invoice sending and tax filing.
`SubscriberLease.TryAcquireAsync` (#84) takes the same kind of lock without waiting, or answers null while another instance
holds it; the e-invoicing module's register sync uses it.

A lease ends with its connection, and nothing tells its holder. `EnsureHeldAsync` (#84) asks over that connection: an answer
means that the lease is still held; no answer counts as lost, throws `OperationCanceledException` and cancels `Lost`. The
database has 5 seconds, but then the driver tries to cancel the question and waits for that too: with a frozen database it
took 35 seconds until the lease counted as lost. Nothing is called meanwhile, for the work waits for the answer. A database
that is only slow, and answers later than that, counts as gone too: the worker stops and starts again under its next lease.
That costs time and does nothing twice.
`RunWhileHeldAsync` runs work that way: it takes the lease, gives the work a token that is cancelled when the
lease is lost or the server stops, and starts the work again under a new lease. While the database cannot be asked it tries
again, at least once a minute. A failure of the work itself is thrown on. A lease whose lock cannot be given back is not left
in the connection pool: the pool is cleared.

Every worker with a lease works this way (#906, spec [e-invoice-channel-seams](../../specs/e-invoice-channel-seams.md), *every
worker's lease*, WL1 to WL16):
- It runs in `RunWhileHeldAsync`. When its lease is gone it stops, takes the lease again by itself, also when there is no
  work, and goes on from its stored position. `LogInterrupted` logs that as warning 4640 with the worker's name
  (`e-invoicing.send` has its own, 4918).
- It asks in every round, also in one without events. `FollowAsync` is the loop that does it: it asks, polls the subscriber,
  and after a failure tells the worker, waits and delivers the event again. The email and e-invoice sending workers also have
  work that waits for its time, so they have a loop of their own with the same question.
- It asks again before every step, a call to somebody outside or a command, once what the step needs was read. The worker
  classes know no lease: they have a `BeforeStep`, which the hosted service sets. An architecture test finds one that does not.
- It never asks between a call and the record of its answer. If the lease is lost during a call, the answer is recorded all
  the same, and nothing more is done.
- What the question throws is no failure of the event. No attempt is counted and nothing is recorded; the event comes again,
  to whoever has the lease then.
- It asks the kernel whose event it has with `PostgresKernel.FindTenantAsync`, which reads the tenant of the command and
  nothing else. A stored command that this version cannot restore therefore stops no worker (#998, *whose event it is*, WL28,
  WL29). An event whose command is not in the database is left out with a warning. An event that itself cannot be read stops
  them all.

A machine or a network that fails closes no connection. For a lease of `RunWhileHeldAsync` PostgreSQL therefore ends the
session, and the lease with it, after about a minute without an answer (`tcp_keepalives_idle`, `_interval` and `_count`,
`tcp_user_timeout`, set for that session only). A lease of `TryAcquireAsync` or `AcquireAsync` keeps the operating system's
times, on Linux more than two hours, because a holder that never asks would go on beside the next one. No worker uses
`AcquireAsync`; an architecture test checks that.

The answer about the lease is true for the moment it is given. In two rare cases two servers can still take the same step:
- a machine stands still between the answer and the step for longer than that minute, for example because it is suspended;
- after a failover the former primary still answers its servers, while the new one has given the lease to another.

A command is committed once even then. Rendering sends nothing, and an e-invoice and a tax return carry a key that the other
side recognises. E-mail is the exposed one: the message can go out twice, with the same Message-ID.

**Failures a worker waits for** (`SubscriberFailures`, #964, the same spec, *an error that comes each time*, WL17 to WL41).
The log is one for all tenants and comes in order, so an event that comes again holds up everything behind it.
`SubscriberFailures.Passes` is true for a failure that passes, also when it is inside another or one of several:
- an error that Npgsql calls transient: a lost connection, a failover, too many connections, a full disk, its own time limit for
  a statement;
- two more answers of PostgreSQL: it is read-only (25006: a standby, or a server whose disk is nearly full), or it ended the
  statement (57014: its time limit, or a person);
- a conflict that outlasts the kernel's attempts (`KernelConflictException`);
- a full lock table (`TransientResultException`);
- a time limit that ran out (`TimeoutException`, #1050), but not that of a text pattern (`RegexMatchTimeoutException`).

Any other failure, such as a value that the database refuses, may come each time. A worker then gives the event a number of
attempts and goes on, but only where the work is found again or a person sees that it was not done. The number series index,
rendering, e-mail and the inbox workers ask this method. `PassesOrIsOfTheDatabase` is also true for any other error of the
database: both costing workers ask it, and so does the upload of a bank statement, which must list the parts that are in the
books. The pack updates and e-invoice sending ask `Passes` too (#1061), but what the operator's call throws always uses up a
try. Costing leaves an event after a few attempts whatever the failure is. Tax filing waits for every failure on purpose, because nobody would notice a return that is left out;
#444 is to give it another way. The spec has the table.

**A wait has no limit, so it is seen** (`LongWait`, #1061, WL40). When a worker has waited an hour for the same event, for a failure that it
waits for without a limit (by default what `Passes`; rendering and e-mail also count a renderer or a mail server that is away), the log gets an error
(4641) with the worker, the event's contract name, log position and command id, and the types of the exceptions with the database's
code; never a message, a stream key or anything of the event. It comes again each hour. `SubscriberLease.FollowAsync` takes one, and
the e-mail and e-invoicing workers, which follow the log their own way, have one too. It lives as long as the worker, also over a
lease that is lost and taken again, but then an event waits only when it is delivered here again (`LeaseTaken`), since another server
may have done it; a restart begins the hour anew. A failure that the worker does not expect is an error in the log each time already.
While the database is away altogether nobody has a lease: then there is only the warning of each try to get one (4640).

**Tax filing hosting** (`TaxFilingHosting`): only settings for the tax returns module's filing worker
(`TaxFilingServer`): `TaxFiling:PollInterval` (default 2 s) and `Backoff` = interval × consecutive failures, at most
one minute. The channels themselves are registered by [Server](Server.md).

**How long the background services wait** (`PassInterval`; #951, MF373 of [manufacturing](../../specs/manufacturing.md)). A
setting for the time between passes or polls is at most one day. A number alone counts days, so `60` is 60 days; no timer
takes that long, and the work would fail or end. Each service reads its waits when the host makes it, so with a wait out of
bounds, a negative one or no time at all the server does not start, and the failure names the setting. The one exception is
`CountryPacks:CheckInterval`: a negative value or no time at all is logged, and the default applies. An architecture test
finds a wait that is read in another way.

| Setting | Default | Shortest |
|---|---|---|
| `Costing:CyclePassInterval`, `Costing:PendingPassInterval`, `ProductionCosting:PeriodEndPassInterval` | 15 min | 100 ms, or zero: no pass at all |
| `CountryPacks:CheckInterval` | 1 h | 100 ms, or zero: no check at all |
| `EInvoicing:PollInterval` | 10 min | 2 min; a shorter one counts as that |
| `Inbox:PollInterval` | 1 min | 5 s; a shorter one counts as that |
| `Documents:PollInterval`, `Email:PollInterval`, `EInvoicing:SubscriberInterval`, `Inbox:HandOnInterval`, `Inbox:HandOnRetryDelay`, `TaxFiling:PollInterval` | 2 s | zero |
| `NumberSeries:IndexPollInterval` | 500 ms | zero |
| `Costing:PollInterval`, `ProductionCosting:PollInterval` | 100 ms | zero |
| `Scheduler:TickSeconds`, a whole number | 60 | 1; zero counts as that |
| `PersonalData:MaintenanceHours`, a whole number | 24 | 1; zero counts as that |

**Personal data**: the host opens the subject key store and, when `PersonalData:ErasureLogDirectory` is set, a
`FilePersonalDataErasureLog` (one append-only, hash-chained JSON-lines file per tenant, outside the database; one writer
per folder). Without a log the kernel refuses erasure.

**Database setup for deployments** (`NewDayDatabase.MigrateAsync`, run as the owner role by `NewDay.Server migrate`):
migrates the kernel schema, the `identity` schema and the `e_invoicing` tables; with a `DatabaseAppRole` it creates or
updates that login role (password sent only as a SCRAM-SHA-256 verifier, ASCII only), grants it CONNECT, USAGE and
SELECT/INSERT/UPDATE/DELETE on `public`, `identity` and `e_invoicing` (also as default privileges), revokes CREATE and
TEMPORARY. The app role owns no table, so it cannot disable the append-only triggers. The server then runs with
`Database:MigrateOnStartup=false`: then nothing in the server creates or upgrades a table in the tenant database; the
module workers' event subscribers (`PostgresKernel.Subscriber`) wait for the schema instead of migrating it
([migration off](../../specs/migration-off.md), #643).

**Transaction counter after a restore** (#430). `NewDayHost.MaxTransactionCatchUpKey` (`Database:MaxTransactionCatchUp`),
read by `NewDayHost.MaxTransactionCatchUp(configuration)`: unset or empty means `KernelSchema.DefaultMaxTransactionCatchUp`
(50 million); anything but a whole number from 0 to `KernelSchema.MaxTransactionCatchUpCeiling` (one billion) throws
`InvalidOperationException` naming the setting. `CreateBuilder` reads it once, next to `Database:MigrateOnStartup`, so a
bad value stops the server while it is built. The server passes it to the kernel as
`PostgresKernelOptions.MaxTransactionCatchUp` (migration on startup), and
`NewDay.Server migrate` to `NewDayDatabase.MigrateAsync(owner, appRole, keysConnectionString, maxTransactionCatchUp)`,
which passes it to `KernelSchema.MigrateAsync` (negative or over the ceiling throws `ArgumentOutOfRangeException`
before connecting; the older overloads use the default). What the kernel does with it is in [Kernel](Kernel.md).

The job also migrates the personal-data key store (#666): `MigrateAsync(owner, appRole, keysConnectionString)` (the
two-argument form uses `{owner database}_keys` on the owner's server). It takes over a key database, its `public`
schema or `personal_data_key` that the app role owns (from servers before #666: `GRANT <app> TO current_user`,
`ALTER … OWNER`, `REVOKE`, one transaction; refused → error naming the object and owner), then creates the database
when missing (needs `CREATEDB`; an existing database owned by another role, as on Azure, is accepted) and the table,
creates or updates the app role on the key server, and grants it only `CONNECT`, `USAGE` on `public` and `SELECT,
INSERT, UPDATE` on `personal_data_key` (no `DELETE`, no `TRUNCATE`). It revokes `CREATE` on `public` and `CONNECT`,
`TEMPORARY` on the key database from `PUBLIC` where it may, and `CREATE`/`TEMPORARY` from the role, then verifies the
role's effective rights and stops on any leftover. The tenant database's role lock (a session advisory lock) is held
across both steps and the same lock is taken in the key database, so concurrent jobs never update the role row at
once.

**Modes about projections** (`ProjectionModes.RunAsync`, #826; run by [Server](Server.md) as `check-new-projections`
and `rebuild-projections`). Each builds a `PostgresKernel` on `ConnectionStrings:newday` without a web host, as the
server's kernel is built: the given modules and the identity module (`InstalledModules`), the server's key store
(`PersonalData:KeysConnectionString`, or `{database}_keys`; never created), its erasure log when
`PersonalData:ErasureLogDirectory` is set, and the record sink of the identity tables; it never migrates. It first waits
up to about three minutes for the database (`NewDayDatabase.WaitUntilReachableAsync`, which `migrate` uses too).

- `check-new-projections` prints what `PostgresKernel.PendingProjectionBuildsAsync` names (see [Kernel](Kernel.md)) and
  returns 0 for nothing, 3 for something, and 1 when it cannot tell (no connection string, no sign-in, a database that
  is not migrated). Its last line gives the same answer in one piece, for a script that reads a log and not the exit
  code: `newday-check-new-projections run=<id> exit=<code> count=<n> names=<a,b> end`, where the id is
  `CheckNewProjections:Run` (default `none`), so that an answer can be told from an earlier one. Then it stays up for
  `CheckNewProjections:HoldSeconds` (default 0): Azure shows a job's log only while the job runs. It only reads and does
  not start the kernel, so it needs no erasure log.
- `rebuild-projections` runs `PostgresKernel.RebuildProjectionsAsync` and prints the number of rows; exit code 0, or 1
  when it failed. It starts the kernel, so a database that has recorded an erasure log refuses it without that log, and
  no server may run meanwhile (the log has one writer). It refuses, and names them, when the database records projections
  or list indexes that its version does not know: an image older than the version that runs would delete them (see "What a
  kernel may forget" in [Kernel](Kernel.md)). `RebuildProjections:Forget` (names, separated by commas) allows just those,
  for the first run of a version that has dropped them. When others are connected to the database as the server's role
  (`pg_stat_activity`; its own connections have an `application_name` of their own), it warns that a server seems to run
  and what then goes wrong, and goes on: a session that a stopped server left behind looks the same.

A failure goes to the standard error output, never with a password or a connection string. A refused sign-in shows its
SQLSTATE only, because PostgreSQL's message names the role.

**Start check with migration off** (`DatabaseStartCheck`, `NewDayDatabase.EnsureMigratedAsync`, #666). Before any
hosted service starts (also with `servicesStartConcurrently`), the host checks the kernel schema version
(`KernelSchema.InstalledVersionAsync`), `identity.tenants`, the `e_invoicing` tables (without `poll_lease` one item for all
of them, else one per missing table, #84), the key database and
`personal_data_key`, that the server's role does not own the key table and may `SELECT, INSERT, UPDATE` it. The
environment is decided by `IHostEnvironment.EnvironmentName` alone (`OneTenantPerDatabase.IsDevelopmentLike`): outside
exactly Development and Testing (Staging, Production, unset and unknown names) a missing piece throws
`DatabaseNotMigratedException` (an `InvalidOperationException`, `Missing` lists the items) from the start, logged at
Critical. Only socket and timeout errors, `57P03` and `53300` are retried, every 2 s for up to
`Database:StartWaitSeconds` (default 180; 0 = one try); a missing database, a failed sign-in or a refused connect fail
at once. No setting turns the check off. Without `ConnectionStrings:newday` it does not run. Error text (logged in
English; Estonian for operators):

- en: The database is not migrated for this server: {missing}. Database:MigrateOnStartup is off, so the server creates
  no tables or databases itself. Run the migration first (NewDay.Server migrate), then start the server again.
- et: Andmebaas pole selle serveri jaoks migreeritud: {missing}. Database:MigrateOnStartup on välja lülitatud, seega
  server ise tabeleid ega andmebaase ei loo. Käivita kõigepealt migratsioon (NewDay.Server migrate) ja seejärel server
  uuesti.

The items and their Estonian texts are listed in the [spec](../../specs/migration-off.md). Deployments in Staging
(dev, live) must run `migrate` before the server first starts.

**Other configuration**: `Kernel:MaxSteps` (the PostgreSQL kernel's plan limit, `PostgresKernelOptions.MaxSteps`;
default `CommandPlan.DefaultMaxSteps`; `GET /contracts` shows the running number as `limits.planMaxSteps`, spec
operations-web OW59), `Kernel:MaxPlanFootprint` (the most distinct names one plan may touch,
`PostgresKernelOptions.MaxPlanFootprint`; default `CommandPlan.DefaultMaxPlanFootprint`, 5,000; the kernel reports it
as `IPlanLimits.MaxPlanFootprint`, not in the UI metadata; spec period-close decision 17, #318; the host also gives the kernel its `ILogger<PostgresKernel>` as `PostgresKernelOptions.Logger`, so the
first-use projection build and `RebuildProjectionsAsync` log their duration, #627), `Cors:AllowedOrigins` (bearer-token CORS for the API and token service), `Storage:BlobRoot`
(default `{contentRoot}/.data/blobs`), the `newday` connection string (without it there is no kernel, no identity and
no workers; the contract surfaces keep development stand-ins that answer only in Development and Testing).
Health: `/health` (includes `postgres`: `SELECT 1` with a 5 s timeout, and `one-tenant-per-database`) and `/alive`
from ServiceDefaults.

## Invariants

- The host references no business module (W1, W2): `ModuleHookArchitectureTests`.
- A module route is declared and checked: `ModuleRouteDriftTests` (GR15–GR19), `EndpointContractRouteTests`,
  `HostedModuleTests`.
- Invite link keys come from the CSPRNG, are compared in constant time and never logged: `InviteKeySourceTests`,
  `Identity/InviteLinks/*` (including `InvitationLinkPropertyTests`, `LogRedactionTests`).
- One token = one tenant; roles and consent never leak across tenants: `TenantIsolationTests`.
- At most one tenant per kernel database outside Development and Testing, at startup, per request, for readiness and
  for the workers, failing closed when the store cannot be read: `OneTenantPerDatabaseTests` (TN1–TN9),
  `OneTenantPerDatabaseFailClosedTests`; every kernel read that ignores the tenant, or uses it without filtering, is on
  an allow-list: `KernelTenantReadAuditTests` (TN10–TN13, Architecture.Tests; `PostgresKernel` only).
- Every shipped command has a scope: `ShippedCommandScopeTests`, `CommandPatternTests`, `CommandAuthorizationTests`,
  `AgentAccessTests`.
- Dev sign-in, dev users and the fake Entra never run outside their environments: `HostGuardTests`, `StagingGuardTests`.
- The app role owns nothing and can only read and write rows: `DatabaseRolesTests`.
- Scheduled inputs are wired: `ScheduleWorkerInputTests`; poll leases: `EInvoicePollLeaseTests`,
  `EInvoicePollLeaseUpgradeTests`; the other e-invoicing tables, new, on a database in use and in the start check:
  `EInvoiceTablesMigrationTests`; subscriber leases:
  `SubscriberLeaseTests`, `SubscriberLeaseFollowTests`, `WorkerLeaseLossTests` (every worker, with one and two servers) and
  `WorkerLeaseArchitectureTests`; failures that a worker waits for: `SubscriberFailuresTests`,
  `NumberSeriesIndexFailureTests`, `EmailRefusedRecordTests`; erasure log chain: `FilePersonalDataErasureLogTests`.

## Decision rules (#549, ADR 0041)

Spec: [rule bindings](../../specs/rule-bindings.md) §5–§6.

- `SystemModule` surfaces `rule-binding.set` (REST, MCP, UI metadata) and its read `GET /system/modules` loads the
  company's binding record of each declared decision rule and passes them to `SystemOverview.Build`, so
  `company.rules` lists each rule, who answers it and the other providers.
- The scope `setup.admin` includes `rule-binding.*`; the handler itself refuses agents.
- Read endpoints give each `ReadScope` a read-side rule session factory (`ReadSideRules.For`) for the caller's tenant
  and the scope's company.

## Invoice line person names (#508)

Spec [invoice-line-person-names](../../specs/invoice-line-person-names.md). Scopes: `project.set-billing-settings` is in `setup.admin` (next to `project.set-posting-setup`);
`resource-role.*` is in `resource.write`; `project.set-invoice-line-person` falls under `project.write`. The dev
accountant gets no new scopes. `/system/modules` lists the decision rule `projects.invoice-line-text`.

## Archived companies (#699)

[company-archive](../../specs/company-archive.md), CA22: over the command gateway (REST and MCP) a plan made only of tenant-level commands runs with no company, whatever company the caller names, as the host's
command routes already ran them ([identity ADR 0003](../../adr/0003-identity-slice-1.md)). So such a command is no
longer in the named company's activity log, and that company's policy rules do not apply to it. Provenance sources are
still checked in the company the caller names. `person-data.*` and a plan that mixes in a company-scoped command keep
the company. `company.create` then moves the context to its new company, also when the header already names that id
(CA22a).
The host decides which commands those are (`ICommandAccessPolicy.RunsWithoutCompany`, implemented from
`CommandAccess.RunsWithoutCompany`: tenant-level in the scope catalog and not `person-data.*`), so `identity.*`,
`feature.*`, `release-ring.*` and `company.create` sent with an archived company's header are not gated.
`schedule.record-run` saves nothing in an archived company (CA37a). `company.archive` and `company.unarchive` fall under `company.*` in `setup.admin` and are company-scoped.
`ScheduleWorker` relies on the kernel's `ScheduleRunner`, which leaves archived companies out; `PersonalDataMaintenanceWorker`
runs in every company (its system command is not gated).

## Known limits and follow-ups

- Only the local folder blob store exists; a cloud store is "a later issue" (`DocumentsHosting.BlobStore`).
- The identity tables have no migration tool: `EnsureSchemaAsync` creates them when the schema is missing (ADR 0003).
- The erasure log is local files; immutable blob storage in Azure is planned behind the same interface.
- Scopes are a hard-coded table in the host; a module cannot declare its own scope.
- One kernel database serves one tenant (#449); tenant-to-database routing is #266.

## Tenant read scope collation (#327)

`IdentitySchedulePrincipals` builds its tenant scope (no company) with `ReadScope.Collation` set to the invariant
collation, explicitly ([list-usability-2 section 7](../../specs/list-usability-2.md)).

## Schedule queue items (#740)

Spec [currencies §8](../../specs/slice-2/currencies.md) decision 8. `NewDayHost` registers one `ScheduleQueueSource`
(`IQueueSource`, with `ErrorTexts.For(catalog)`) next to the `ScheduleWorker`, on hosts with a database only (without
one no schedule runs and nothing is refused), and only when the module catalogue holds the list index
`schedule.open-refusals`, which SchedulerModule declares: a host without that module answers `GET /queue` and
`get_queue` with the other sources' items (spec §8.9). `GET /queue` and MCP `get_queue` then list a `schedule:{code}` item for
each schedule whose latest occurrence was refused while its refusal is open ([Contracts](Contracts.md)).

## Search text in logs and traces (#122)

Spec [global-search](../../specs/global-search.md) decision 12 (GS46). A search text can be a person's name or personal
code. `SearchTextRedaction` (`NewDay.ServiceDefaults`) replaces the value of every `q` query parameter by `***`, also when
the parameter's name or the whole URL is percent-encoded, and when `q` comes first in a query string written without its
question mark (`url.query`). `LogRedaction` applies it to every log message, structured value,
scope and exception text; `AddServiceDefaults` applies it to every text tag of a request's activity (`url.query`), whatever
the instrumentation's own redaction is set to. It covers every route that takes a `q`, lists and lookups included. A search
is not stored: no history, no audit record. Proved by `SearchHostTests` and `SearchTraceTests` (GS46) and by `SearchTextRedactionTests`.

Not covered: the arguments of an MCP `search` call in the MCP library's own trace-level message log, and PostgreSQL's
statement log if an operator turns it on.
