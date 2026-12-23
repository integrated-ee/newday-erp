# Tenancy — one tenant per kernel database until tenant routing

**Goal.** A host never serves two tenants' books from one kernel database. The kernel is written for one database
per tenant and its reads ignore the tenant; the host has one kernel database. Until tenant-to-database routing
(#266) lands, the host refuses more than one tenant outside Development and Testing, and an audit lists every
kernel read that ignores the tenant, so a new one cannot slip in unseen.

**Status.** Draft by the test author, 3 Dec 2026, from Villem's decision on #449 ("one database per tenant").
Agents build from it; Villem reviews it afterwards and changes become follow-up issues.

**Issues.** #449 (kernel reads ignore the tenant while one database holds every tenant), #266 (tenant-to-database
routing: a connection, migrations and subscribers per tenant database, and a two-tenant isolation test).

Notation as in `docs/specs/slice-1.md`: **Given** state · **When** a host starts, a request or a check · **Then** the
outcome or a typed error (`code`, field, rule). "Tenants" are the rows of the identity store's tenant table, named by
slug. "Development-like" means the environments identity already treats as development: `Development` and `Testing`
(the host tests run as `Testing`), compared case-insensitively. Every other environment name (`Production`,
`Staging`, `Prod`, `Demo`, ...) is production-like.

## Decisions

1. **The rule.** A production-like host serves at most one tenant. Zero tenants is allowed (a fresh installation).
2. **One check.** `OneTenantPerDatabase.Check(environmentName, tenants)` in `NewDay.Host.Identity` is pure: null when
   the host may serve, otherwise the refusal. Startup and requests both use it.
3. **The refusal.** `TypedError` with code `tenant.one-per-database` (`TenancyErrors.OnePerDatabase`), field `tenant`,
   rule `one-tenant-per-database`. The message names every tenant by slug, sorted (so the same tenants give the same
   error), and points to #266. The code has a text and a next step in every catalogue language (en, et).
4. **At startup** a production-like host with more than one tenant fails to start (an exception from building,
   mapping or starting the host) whose message carries the refusal's text: the tenants and #266.
5. **At run time** a tenant added to the identity store while a production-like host runs makes the host refuse
   served requests: HTTP 503 with the refusal as the body. A short cache is allowed; the refusal must show within
   15 seconds. (There is no command that creates a tenant today; the row can only come from outside the product.)
6. **Development-like** hosts start and serve with any number of tenants and log one warning that names the tenants
   and #266.
7. **The audit** (architecture test) covers every awaitable public instance method of `PostgresKernel` and every
   interface member it implements explicitly, except `DisposeAsync`. A method uses the tenant when it has a `TenantId`
   or `CommandContext` parameter and its IL loads it (for an async method, its state machine loads the hoisted
   field). Every other method is on one explicit allow-list in the test, each entry with a reason that cites #266.
   A stale entry (no such method, or one that now uses the tenant) also fails.

## Scenarios

| # | Given | When | Then |
| --- | --- | --- | --- |
| TN1 | Production; the identity store holds one tenant | The host starts; `/health`; an unauthenticated `/api/identity/me` | It starts; health 200; `/me` is 401 (not refused for tenancy). `Check` returns null for one tenant in every environment |
| TN2 | Production; two tenants `northwind-…`, `contoso-…` | The host starts | It fails to start; the message names both slugs and `#266`. `Check("Production", 2 or 3 tenants)` returns the refusal of decision 3 naming every tenant |
| TN3 | Staging (and `Prod`, `Demo`, `Sandbox`); two tenants | The host starts / `Check` | Staging fails to start as in TN2; `Check` refuses every production-like name |
| TN4 | Development; three tenants (two added, plus the seeded dev tenant) | The host starts; admin@dev signs in and reads `/me` | It starts, health 200, `/me` 200 in the dev tenant; a Warning log names the tenants and `#266`. `Check("Development"` or `"development", 2–5 tenants)` is null |
| TN5 | Testing; two tenants | The host starts; admin@dev signs in and reads `/me` | Served as today; `Check("Testing", 2–3)` is null |
| TN6 | Staging with dev password sign-in; one tenant (dev); admin@dev signed in, `/me` 200 | A second tenant row is added to the identity store | Within 15 s `/me` answers 503 with `tenant.one-per-database`, field `tenant`, rule `one-tenant-per-database`, a message naming `dev`, the new slug and `#266` |
| TN7 | Production; no tenant yet | The host starts | It starts; health 200. `Check(any, [])` is null |
| TN8 | Three tenants | `Check("Production", …)` with the tenants in two different orders | The same error |
| TN9 | — | The message catalogue | `tenant.one-per-database` has a text and a next step in en and et |
| TN10 | `PostgresKernel` today | The audit | Every method that ignores the tenant is on the allow-list. It includes the reads #449 names (`GetStateAsync`, `ListIndexAsync`, `SummarizeEntriesAsync`, `SummarizePartyBalancesAsync`, `SummarizeAccountBalancesAsync`, `SummarizeJournalAsync`, `FindJournalLinesAsync`, `JournalPositionAsync`, `ReadJournalBatchAsync`) and the others the audit found (the lookups by command id `FindAuditAsync`, `FindEventsAsync`; `FindEntries*`, `FindRecordStreamsAsync`, `LastNumberAsync`, `ListStatesAsync`, `ReadPeriodBalancesAsync`, `ReadRecordVersionsAsync`, `ReadStream(s)Async`; and the tenant-less replay, rebuild and maintenance methods). Since #998 also `FindTenantAsync`, which takes a command id and answers with its tenant, for the host's workers only ([WL29](e-invoice-channel-seams.md)) |
| TN11 | The allow-list | The audit | Every entry is a kernel method that still ignores the tenant, with a reason citing #266 |
| TN12 | Sample methods with known tenant use; the kernel's explicit interface members | The audit's IL check | It sees a use in plain, expression-bodied, async and lambda-captured code and none where the tenant is only passed in; every kernel method that takes a `TenantId` is audited |
| TN13 | One plan or command in two tenants | `KernelIdempotency.PlanFingerprint` / `CommandFingerprint` | The fingerprints differ by tenant (a retried command id from another tenant is not the same command) and are equal for equal contexts |

## Not covered here

- The run-time refusal fails closed beyond TN6 (decided on #194): MCP, token issuance and the sign-in pages answer 503,
  readiness is unhealthy (`/alive` stays up), and the scheduler, e-invoicing poll and inbox poll serve no tenant. These
  are pinned by the implementation's `OneTenantPerDatabaseFailClosedTests`, not by a TN row; the e-invoicing and inbox
  polls share the scheduler's guard method and have no test of their own.
- Event-subscriber workers (documents, email, tax filing, inbox hand-on) are not gated: they deliver only what was
  committed, and nothing commits while requests are refused. *(22 Dec 2026, #84: the sending of e-invoices is not gated
  either, and it goes on for a day or two when the operator cannot be reached: a posting can wait up to 24 hours and the
  request that follows from it up to 24 hours again; `e-invoice-channel-seams.md`, decisions 11 and 12.)*
- The audit covers `PostgresKernel` only, not `CatchUpReadModelStore`, `EventStore` or `EventSubscriber`. The in-memory
  kernel (one instance per tenant in tests) is not audited either.
- The audit proves only that a method uses its tenant parameter, not that its SQL filters by it. Methods known to use the
  tenant without filtering (`ExportPersonalDataAsync`, `FindSubjectsAsync`: the keyring only) are listed by hand in
  `UsesTenantWithoutFiltering`.
- When the identity store cannot be read, a production-like host refuses with `tenant.check-unavailable` (503, readiness
  unhealthy) and retries after about a second; Development and Testing never read it for the check.
- Isolation with several tenants (filtered reads or routing) is #266.
