# Feature flags and release rings (issue #39)

**Goal.** A tenant switches preview features on and off as data, and a command or module that belongs to a preview
feature is refused and invisible for a tenant that has not switched it on: its REST endpoint, MCP tool and UI
metadata entry are gone from the contract view that tenant receives, while the global (checked-in) contracts keep
it, marked with the feature. Each tenant also has a release ring (`canary`, `early`, `general`) stored as data and
readable on the read side, so a later rollout can pick tenants by ring.

**Status.** Draft by the test author for the orchestrator, 2 Dec 2026. Design doc, main tab, "Platform features":
*Feature flags — per-tenant feature switches and preview features; new versions roll out in rings* (release 1,
Proposed). Depends on #31 (contracts), already on main.

Notation as in `docs/specs/slice-1.md`: **Given** state or commands · **When** command · **Then** records, events or a
typed error (`code`, field). Every kernel scenario is also simulated: the simulation returns the same records, events
and errors and writes nothing (design rule 3). "Person", "agent", "system" are actor kinds of the command context,
which come from the authenticated session.

Test data: the toy modules of the tests (no shipped command is flagged yet).

- Module **preview** (not flagged): `preview.note` (text) marked `[Feature("toy-preview")]`, emits `preview.noted`;
  `preview.plain-note` (text), not flagged, emits `preview.noted` with `rich` = whether `toy-rich-notes` is enabled
  (a handler reading a flag itself).
- Module **beta**, the module class marked `[Feature("toy-beta")]`: `beta.ping` (text), emits `beta.pinged`.

## Model

- **A feature name** is lowercase dot-separated segments of letters, digits and hyphens, each starting with a
  letter, at most 64 characters (`projects.gantt`, `toy-preview`). `FeatureFlags.IsValidName`.
- **`[Feature("name")]`** (`FeatureAttribute`, kernel abstractions) goes on a command record or on an `IModule`
  class. On a module it gates every command the module *handles* (`Handle<T>`); kernel commands it only surfaces
  are not gated. A command has at most one feature: a command of a flagged module that declares a *different*
  feature is a catalog problem (`ModuleCatalogException` at build). `ModuleCatalog.FeatureOf(commandType)` answers
  the feature or null.
- **The tenant's feature set** is a kernel-owned versioned record (`IModuleBuilder.Record`, change log, no event
  stream): category `feature-set`, one record per tenant, `FeatureFlags.RecordOf(tenant)` = `feature-set/{tenant:D}`, state
  `FeatureSetState(Enabled)`: the enabled names, distinct, sorted ordinally. No record = nothing enabled.
- **The tenant's ring** is a second kernel-owned record: category `release-ring`, `FeatureFlags.RingRecordOf(tenant)`
  = `release-ring/{tenant:D}`, state `ReleaseRingState(Ring)`. No record = `general`.
- **Keyed by tenant (review, 2 Dec).** Today the shipped server runs one `PostgresKernel` on one database for every
  tenant (`NewDayHost`); a database per tenant (ADR 0003) is the target of #37 and #266, not the current state. So
  both records are keyed by the tenant of the command context (never by the payload, never by a key every tenant
  shares), and the gateway reads the caller's tenant's records. The key keeps working unchanged when each tenant
  gets its own database.
- **Reading.** Handlers read both through the read context only: `FeatureFlags.IsEnabled(reads, name)`,
  `FeatureFlags.Enabled(reads)` and `FeatureFlags.Ring(reads)` record a value read (`IReadContext.Use`) of the
  record, so a decision that used a flag is rerun if the flag changes before commit (phase 2), and the audit record
  lists the read. No clock, no cache, no I/O.
- **No kernel migration**: both records live in the existing record tables.

## 1. Switching features (commands)

All three commands are kernel commands, surfaced by the `FeatureFlagsModule` (module name `features`), which the
server installs (`Distribution.Modules()`). Scope `setup.admin`, tenant-level (they need a tenant-wide role).
Labels and texts in English and Estonian.

| # | Given | When | Then |
| --- | --- | --- | --- |
| FF1 | Nothing enabled | `feature.enable` `toy-preview`, by a person | Record `feature-set/{tenant:D}` version 1: `Enabled = [toy-preview]`; no events |
| FF2 | `toy-preview` enabled (v1) | `feature.enable` `toy-beta` | Version 2: `[toy-beta, toy-preview]` (sorted, whatever the order of enabling) |
| FF3 | `toy-preview` enabled (v1) | `feature.enable` `toy-preview` again (new command id) | Accepted; nothing saved (still version 1) |
| FF4 | `[toy-beta, toy-preview]` | `feature.disable` `toy-preview` | New version: `[toy-beta]` |
| FF5 | Nothing enabled / `toy-beta` enabled | `feature.disable` `toy-preview` | Accepted; nothing saved |
| FF6 | — | `feature.enable` with `Toy-Preview`, `toy preview`, `""`, `.x`, 65 characters | `feature.invalid-name` (`feature`); nothing saved. `feature.disable` validates the same way |
| FF7 | — | `feature.enable` / `feature.disable` by an agent (also one acting for a person), a plugin or the system | `feature.needs-person` (no field, rule `person-required`, no suggestion); nothing saved |
| FF8 | `toy-preview` enabled | `record.restore-version` of `feature-set/{tenant:D}` (or of `release-ring/{tenant:D}`), of its own tenant or another, by anyone | `feature.restore-not-supported` (`record`) suggesting `feature.enable`; switching back is `feature.enable` / `feature.disable`, which are each other's reversal |
| FF9 | — | `feature.enable` a well-formed name no installed module declares (`some.future-thing`) | Accepted and saved: a tenant may switch on a preview before the version that carries it reaches its ring (open question 3) |
| FF10 | Company A and company B of one tenant | Enabled from a context of company A | Enabled for every company of the tenant (the record has no company in its key) |
| FF11 | Two tenants in one shared database (PostgreSQL, as the server runs today) | Tenant A enables `toy-preview` | Tenant B still has nothing enabled; tenant B's `preview.note` is refused (FF13) |

## 2. Release ring

| # | Given | When | Then |
| --- | --- | --- | --- |
| FF12 | Nothing set | `release-ring.set` `early`, by a person | Record `release-ring/{tenant:D}` version 1: `Ring = early`. `FeatureFlags.Ring` answers `general` before it and `early` after |
| FF12a | Ring `early` | `release-ring.set` `early` again | Accepted; nothing saved |
| FF12b | — | `release-ring.set` by an agent, a plugin or the system | `release-ring.needs-person` (no field, rule `person-required`); nothing saved |
| FF12c | — | `release-ring.set` with a value that is not a `ReleaseRing` (a typed caller can cast any number) | `release-ring.invalid` (`ring`, rule `ring-defined`); nothing saved. Over REST and MCP the schema already refuses it |
| FF39 | Tenants A and B on one server and one database; B enabled `toy-beta` and set ring `early` | A's admin runs `feature.disable toy-beta`, `release-ring.set canary`, and `record.restore-version` of B's records | A's disable saves nothing (A has nothing to disable); A's ring is A's own record; the restore is refused `feature.restore-not-supported`. B keeps `toy-beta` and `early`. Enabling x for A never shows x to B: not at the gate (`feature.not-enabled` for B), not in B's `GET /contracts`, not in B's MCP `tools/list` |

The wire names are `canary`, `early`, `general` (kebab-case-lower, like every enum). Who may *choose* `canary` is not
restricted in this increment (open question 4).

## 3. Gating commands (kernel)

The kernel checks the feature of every command before its handler runs, for every actor and every way in
(REST, MCP, plans, schedules, reactor follow-ups), in simulate and execute alike.

| # | Given | When | Then |
| --- | --- | --- | --- |
| FF13 | Nothing enabled | `preview.note` "hello" | `feature.not-enabled`: field null, rule `feature-enabled`, args `feature` = `toy-preview` and `command` = `preview.note`, suggestion `feature.enable`. No events, no audit record |
| FF14 | `toy-preview` enabled | `preview.note` "hello" | `preview.noted("hello")`; its audit record lists a value read of `feature-set/{tenant:D}` |
| FF15 | `toy-preview` enabled, then disabled | `preview.note` | `feature.not-enabled` as FF13 |
| FF16 | Nothing enabled | `beta.ping` (module flagged `toy-beta`) | `feature.not-enabled`, args `feature` = `toy-beta`, `command` = `beta.ping` |
| FF17 | `toy-preview` enabled only | `beta.ping` | `feature.not-enabled` (`toy-beta`): one feature never opens another |
| FF18 | Nothing enabled | `preview.plain-note` (not flagged) | Accepted: `preview.noted(text, rich: false)`; unflagged commands of a module that has flagged ones are unaffected |
| FF19 | `toy-rich-notes` enabled | `preview.plain-note` | `preview.noted(text, rich: true)`; the audit lists the value read; simulate gives the same event |
| FF20 | Nothing enabled | One plan: `feature.enable toy-preview`, then `preview.note` (by a person) | Both commit: a later step sees the earlier step's change of the feature set |
| FF21 | Nothing enabled | One plan: `preview.plain-note`, then `preview.note` | The whole plan is refused (`feature.not-enabled` on step 2); nothing commits |
| FF22 | `toy-preview` enabled | `preview.note` decided, then another server disables `toy-preview` before it commits (PostgreSQL, between the phases) | The plan reruns and is refused `feature.not-enabled`; nothing commits (the flag read is in the read set). A refusal is returned as decided, as for every refusal |
| FF23 | Catalog build | A command of `[Feature("a")]` module declares `[Feature("b")]` | `ModuleCatalogException` naming the command and both features. The same feature on both is fine |
| FF24 | Catalog build | A flagged module registers a validator, defaulter or contributor for a command it does not handle, or a reactor for an event it does not register | `ModuleCatalogException` naming the module and the feature: a flagged module may hook only its own commands and events, so a tenant without the flag never runs its code (open question 2) |
| FF24a-h | Catalog build | A flagged module registers (a) a provider of an exclusive slot or (b) of a chained slot; (c) a sync projection, (d) a multi-event sync projection or (e) a by-keys sync projection over an event it does not register; (f) a read model (it folds every event of the tenant, so it is always over other modules' events); (g) a list index over a category it does not register; (h) account names | `ModuleCatalogException` naming the module and the feature. The same registrations by an unflagged module are fine; a flagged module's projections and list indexes over its own events and categories are fine |
| FF40 | Nothing enabled; an unflagged module's sync reactor answers `preview.noted` with `beta.ping` | `preview.plain-note` | The follow-up step is refused `feature.not-enabled` (`toy-beta`) and the whole plan with it; nothing commits. With `toy-beta` enabled both commit in one plan |
| FF41 | Nothing enabled; a schedule runs `beta.ping` on weekdays at 17:00 | The occurrence comes due (`ScheduleRunner`) | The run is recorded `Refused` with `feature.not-enabled`; no `beta.pinged`. With `toy-beta` enabled it is recorded `Succeeded`. Saving the schedule is not refused (a feature may be switched on before it runs) |
| FF42 | Catalog build | `[Feature]` on a command the kernel handles (`feature.*`, `period.*`, `schedule.*`, `record.restore-version`, ...) | `ModuleCatalogException`: kernel commands are never switched off. No shipped kernel command carries one (guarded by a test, since a test cannot add a kernel command) |

## 4. Contracts per tenant

The global contracts (`contracts/*.json`, `GET /openapi/v1.json`, `ContractSet.Generate`) keep every command. A
flagged command's schema root carries `"x-feature": "<name>"`, and its UI metadata entry `"feature": "<name>"`.
`ContractSet.ForTenant(enabled, ring)` is a tenant's view: the same contracts without the commands whose feature is
not in `enabled`, plus the tenant's `features` (sorted) and `releaseRing` in the UI metadata. The gateway applies it
after the tenant overlay (`ITenantContractOverlay`, custom fields), reading the caller's tenant's records through
the state store on each request (no cache in this increment).

| # | Given | When | Then |
| --- | --- | --- | --- |
| FF25 | Global contracts of toy + preview + beta | Generate | `preview.note` and `beta.ping` are in the command list, OpenAPI paths and MCP tools; their schema roots carry `x-feature` `toy-preview` / `toy-beta`; their UI metadata entries carry `feature`; unflagged commands carry neither. The global UI metadata has no `features` or `releaseRing` member |
| FF26 | — | `ForTenant([], general)` | No `preview.note`, `beta.ping` in commands, UI metadata or MCP tools; `preview.plain-note` and every toy command stay; events are all kept (history of a switched-off feature still reads); `FindCommand("preview.note")` and `FindCommand("preview_note")` are null. UI metadata: `features: []`, `releaseRing: "general"` |
| FF27 | — | `ForTenant([toy-preview], early)` | `preview.note` present, `beta.ping` absent; `features: ["toy-preview"]`, `releaseRing: "early"` |
| FF28 | — | `ForTenant` with every feature | Same commands and `version` as the global set |
| FF29 | — | Versions | A view that hides a command has a `version` different from the global one; two views hiding the same commands have the same version whatever their ring (deterministic); views with different hidden sets differ. A view keeps the scopes (`WithCommandScopes`) of the commands it keeps |
| FF30 | Host (REST, person), nothing enabled | `GET /contracts` | Exactly `ForTenant([], general).ToUiMetadata()`: no `preview.note`, no `beta.ping`; `features: []`, `releaseRing: "general"` |
| FF31 | Host, nothing enabled | `POST /commands/preview.note` and `/commands/preview.note/simulate` | HTTP 403 `feature.not-enabled` (args `feature`, suggestion `feature.enable`), before the payload is read; the kernel is not called |
| FF32 | Host, nothing enabled | `POST /plans` with a step `preview.note` | HTTP 403 `feature.not-enabled` on field `steps[0].command`; nothing commits |
| FF33 | Host | `POST /commands/feature.enable` `toy-preview` as a person, then `GET /contracts`, then `POST /commands/preview.note` | The command is listed (with `feature`), `features: ["toy-preview"]`, and it commits (HTTP 200) |
| FF34 | Host (MCP, agent), nothing enabled | `tools/list`; call `preview_note` | No `preview_note` or `beta_ping` tool; the call is an error result `feature.not-enabled` |
| FF35 | Host (MCP), `toy-preview` enabled | `tools/list` | `preview_note` listed, `beta_ping` not |
| FF36 | One host, one PostgreSQL database, tenants A and B; A enabled `toy-preview` | `GET /contracts` as A, as B, as A again | A sees `preview.note`, B does not, A still does (the view follows the caller's tenant, not the server or the last request); A's and B's versions differ |
| FF37 | Host | `GET /openapi/v1.json` (public, global) | Keeps `/commands/preview.note` and `/commands/beta.ping`, each with `x-feature` in its request schema |
| FF38 | Shipped server | `Distribution.Modules()` | Installs `FeatureFlagsModule`: `feature.enable`, `feature.disable` and `release-ring.set` are on the surfaces; scope `setup.admin`; tenant-level |

**Version (FF29), for clients.** A view's `version` changes only with the set of commands it hides. It ignores the
ring and the `features` list itself: enabling a feature no installed command carries, or changing the ring, leaves
`version` unchanged although `features` / `releaseRing` in the metadata change. A client that caches by `version`
must therefore also refetch after the events of FF43, not rely on `version` alone.

**A failed flag read fails closed.** A server whose kernel has no state store (`IStateStore`) treats every tenant as
having nothing enabled: flagged commands are hidden and refused `feature.not-enabled` (FF31), as for a tenant that
never switched anything on. When the store exists but the read throws, the gateway answers HTTP 500 for
`GET /contracts`, MCP `tools/list` and every command and plan, and the kernel does not decide a flagged command (an
exception, no commit). Neither case falls back to "every feature on" or to the global contracts.

## 5. Web

| # | Given | When | Then |
| --- | --- | --- | --- |
| FF43 | The web app holds the tenant's contracts | A `feature.enable`, `feature.disable` or `release-ring.set` commits, or any command is refused `feature.not-enabled` | The API client refetches `GET /contracts`, uses the new catalog itself and hands it to the session (`HttpApiClientOptions.onContractsChanged`, which `SessionProvider` wires to replace its catalog), so the palette and forms change without a reload. A simulation, an ordinary command, or another refusal of a feature command does not refetch |

## Invariants (property-tested)

- **A flagged command never commits for a tenant without its feature.** Over random sequences of plans (one to three
  steps) of `feature.enable` / `feature.disable` (`toy-preview`, `toy-beta`), `preview.note`, `beta.ping` and
  `preview.plain-note`, each plan commits exactly when every flagged step's feature is enabled at that step (a model
  of the feature set, earlier steps of the plan included), and a refused plan is refused `feature.not-enabled`.
- Simulate equals execute and writes nothing; a refused plan changes nothing; replay rebuilds identical state; every
  committed step has one audit record (the kernel's standard properties, `KernelProperties.Check`).
- **Determinism.** The same feature set and command give the same decision; nothing reads a clock.

## Not in this increment

- **Rolling versions out by ring** (which build a tenant runs, traffic splitting, migration waves): infrastructure
  (Container Apps revisions, the `migrate` job). This increment only stores and exposes the ring.
- **Hiding reads** (queries, records, lookups, views) of a flagged module from the tenant's UI metadata, and record
  actions that point at a hidden command: they stay listed (running such an action is refused FF31). Hiding events:
  never (history must read).
- **Flags read by hooks of other modules** and flagged hooks on other modules' commands (FF24 refuses them).
- **A settings screen** for features and ring: the commands work from the generic command form, REST and MCP.
- **Operator-only control** of rings (ring 0 = our internal tenants per the design doc's environments table) and a
  per-tenant feature catalogue with labels; feature expiry; percentage rollouts; per-company or per-user flags.
- **Caching** of the tenant's flags in the gateway (each request reads the record; the read is one row).
- Hiding a flagged command from `schedule.create` steps (a scheduled flagged step is refused when it runs, FF41).
- A database per tenant (#37, #266): the tenant-keyed records need no change then.

## Open questions (decided)

1. **Commands named `feature.enable` / `feature.disable` / `release-ring.set`, kernel-owned, surfaced by a small
   module**, as schedules are (`SchedulerModule`): a host cannot forget the records, and the core stays one
   contract. Scope `setup.admin` (tenant setup), tenant-level. *Why not `identity.admin`:* flags change what the
   tenant's books can do, not who can sign in.
2. **A flagged module may hook only its own commands and events** (FF24). Otherwise its validators, contributors or
   reactors would run for tenants without the flag (or the kernel would need to skip hooks per tenant, which this
   increment does not build). A refusal at catalog build is cheap and safe.
3. **Enabling an unknown name is accepted** (FF9), not refused: the version carrying a preview may not have reached
   the tenant's ring yet, and refusing would make the opt-in order-dependent. A typo only enables nothing. Names
   must still be well formed (FF6).
4. **The tenant chooses its ring, by a person with `setup.admin`.** The design doc says ring 0 is our internal
   tenants; until an operator surface exists, the ring is data any tenant admin sets, and nothing rolls out by it
   yet, so a wrong choice has no effect.
5. **The gateway refuses a hidden command with `feature.not-enabled` (HTTP 403), not 404 unknown command.** The
   global OpenAPI already shows the command, so hiding its existence buys nothing, and the typed error tells the
   person what to do (suggestion `feature.enable`).
6. **Person-only** (FF7, FF12b): an agent reading "turn on the beta" in an e-mail must not change what the tenant
   runs. `OnBehalfOf` is never read.
7. **Restore refused** (FF8): `record.restore-version` would let anyone with that command's scope bypass the
   person-only rule. The two commands are each other's compensating command; the version history stays readable.
8. **Version of a tenant view** (FF29): the global version plus a suffix derived from the hidden command names, so
   a client caching by version refetches when its tenant's set changes, and tenants with the same set share it.
9. **Implementation choices (implementer, 2 Dec).** The view's version is the global version, `~`, and the first 16
   hex digits of the SHA-256 of the hidden command names (sorted, space-separated). A server whose kernel cannot read
   state (`IStateStore`) treats every tenant as having nothing enabled, so flagged commands stay hidden (fails
   closed). Refusal rules: `feature-name-valid` (`feature.invalid-name`), `features-change-by-command`
   (`feature.restore-not-supported`). `feature.*` and `release-ring.*` join `setup.admin` and the tenant-level
   patterns of the default scope catalog. Setting `general` on a tenant that never chose a ring saves version 1, so
   the choice is explicit in the history.
