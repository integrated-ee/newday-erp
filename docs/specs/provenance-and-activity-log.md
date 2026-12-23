# Provenance on every agent command, reasons on corrections, and the activity log

**Goal.** Villem, 2 Dec 2026: *"kuidas ma näen, et miks agent otsustas nüüd mingid andmed kuhugi kontole kanda?"* and
*"Ilma põhjuseta ei tohiks saada midagi teha?"* Today the kernel stores a `Provenance` (reason and sources) in every
command's audit record and explain shows it, but only in-process workers (bank import, inbox, e-invoices, schedules)
fill it: a REST or MCP caller cannot pass a reason, so an agent's explanation is lost, and nobody can list what was
done, by whom and why. After this change every agent command carries a reason and may name its sources, corrections
and settings changes carry a reason whoever runs them, and the web app has an **activity log**: who did what, for
whom, and why.

**Status.** Draft by the test author, 2 Dec 2026; open questions carry your choices (the orchestrator decides and
logs them on #194). Builds on the decisions in #368 (orchestrator with Villem, 2 Dec), `docs/specs/paged-read-models.md`
(#271), `docs/specs/slice-4/list-usability.md` (#245), `docs/specs/slice-4/policy-engine.md` (#32) and
`docs/specs/slice-4/personal-data.md` (#51). Amends ui-polish open question 2 (a command's own reason member now
reaches the audit provenance, PV46) and personal-data "Not in this increment" (provenance reasons, PV80).

**Issues.** #368.

Notation as in `docs/specs/slice-1.md`: **Given** state or committed commands · **When** a command, a request or a
read · **Then** events, rows, what a person sees, or a typed error (`code`, field, rule). "Agent" is a principal of
kind agent (`ActorKind.Agent`, an MCP client or an agent token on REST); "service" is a service client
(`ActorKind.Plugin`); "system" is in-process trusted code (`ActorKind.System`: workers, seeds, maintenance). Labels
are given en / et; every new label exists in both. "Reads O(page)" as in paged-read-models. Ids start at PV1.

## Model (public surface)

- **The wire envelope** (section 1). Every command request body (REST `POST /commands/{name}`,
  `/commands/{name}/simulate`), every MCP command tool's arguments, and the plan bodies (`POST /plans`, `POST /simulate`,
  the MCP `simulate` tool) take one optional top-level member **`provenance`**:
  `{ "reason": string, "sources": [ { "kind": string, "id": string } ] }`, both optional, no other members. It is
  generated like `commandId` (design rule 5): OpenAPI `components.schemas.Provenance`, referenced from every command
  schema and from `PlanRequest`; inlined in every MCP tool's `inputSchema`. The gateway moves it into
  `CommandContext.Provenance` (never `Vouched`); the command record never sees it.
- **`[RequiresReason]`** (`NewDay.Kernel.RequiresReasonAttribute`) on a command record; optional
  `Member = nameof(Reason)` names a `string?` member of the command whose text counts as the reason (section 3).
- **`kernel.reason-required`** (`KernelErrorCodes.ReasonRequired`): the kernel's refusal (execute) or warning
  (simulate) when a reason is required and missing. Rule `agent-reason` (the actor is an agent) or `requires-reason`
  (the command is marked); field `provenance.reason`, or the reason member's path (`reason`) when the command has one;
  suggestion: the same command, "Run it again with a reason (provenance.reason)".
- **Gateway refusals** (400, `ErrorResponse`; MCP: an error result with the same typed error; nothing reaches the
  kernel): `provenance.invalid-reason` (field `provenance.reason`; rule `max-length`, arg `max` = `1000`, or rule
  `plain-text`), `provenance.too-many-sources` (field `provenance.sources`, arg `max` = `20`),
  `provenance.unknown-source-kind` (field `provenance.sources[i].kind`), `provenance.unknown-source` (field
  `provenance.sources[i].id`), `provenance.duplicate-source` (field `provenance.sources[i]`). Schema violations (a
  `label`, `contentHash` or `vouched` member, a number for the reason, an id over 200 characters) stay
  `contract.invalid-payload` with the field.
- **The activity log read.** Kernel: `IKernelHistory.FindActivityAsync(tenant, company, ActivityQuery, limit, after)`
  returns an `ActivityPage(Entries, Next)` of `ActivityEntry(Audit, Streams, DocumentNo)`, newest first. Surface:
  the query **`activity.list`** (entity `activity`, registered by the kernel module) on `GET /queries/activity.list`,
  and the grid view `activity.list`, *Activity log* / *Tegevuslogi* (section 5).

## 1. The wire contract (REST and MCP)

**Choice: a body member, not headers** (open question 1). MCP has no headers per tool call, HTTP headers cannot carry
Estonian text without an extra encoding, and a second mechanism for REST would be a second definition of the same
contract (design rule 5). The member is reserved: a command record with a member named `provenance` fails contract
generation, as `commandId` does.

**Reason.** Plain text, trimmed; empty or only whitespace counts as no reason. At most 1000 characters after trimming;
line feeds, carriage returns and tabs are allowed, every other control character (U+0000–U+001F, U+007F–U+009F) is
refused `provenance.invalid-reason` (rule `plain-text`).

**Sources.** At most 20, in the order given, each `{ kind, id }` with `id` 1 to 200 characters. A source kind a
surface may name is either a **record entity** of the installed modules (the `entity` of `GET /records/{entity}/{id}`,
e.g. `customer`, `vendor`, `sales-invoice`, `purchase-invoice`, `inbound-e-invoice`, `inbox-item`, `open-item`) or
a kind a module declares for its inputs: **`bank-entry`** (Banking: a bank statement entry id) and **`file`**
(Documents: `sha256:{hex}` of a stored file the company holds). The kinds the kernel and the in-process workers use
for evidence they vouch for (`event`, `email`, `schedule`, `exchange-rates`) are not accepted from a surface. The kind
list is generated into the schema as an enum. The gateway checks that **each source exists in the caller's company**
(a record the record read returns, a bank entry or file of the company); a source of another company is
indistinguishable from a missing one. Simulate checks the same.

**Plans.** The plan's `provenance` covers every step (a plan has one context). A step's `input.provenance` is refused
`contract.invalid-payload` at `steps[i].input.provenance`, so a reason is never silently dropped.

| # | Given | When | Then |
| --- | --- | --- | --- |
| PV1 | The shipped modules | Generate the contracts | Every public command's MCP `inputSchema` has the optional property `provenance` (not in `required`): an object, `additionalProperties: false`, with `reason` (`string`, `maxLength` 1000) and `sources` (`array`, `maxItems` 20, items `{ kind: enum, id: string 1–200 }`, both required, `additionalProperties: false`); the same in the MCP `simulate` tool at the top level next to `steps`. OpenAPI has `components.schemas.Provenance` and every command request schema and `PlanRequest` reference it. The `provenance` schema is identical in every tool |
| PV2 | The shipped modules | Read the `kind` enum of PV1 | Holds every record entity of `GET /contracts` `records`, `bank-entry` and `file`; holds none of `event`, `email`, `schedule`, `exchange-rates`, `country-pack` (a server-vouched kind added by auto-pack-updates, #505: the pack version an automatic update came from). A server-vouched kind wins over a record entity of the same name: `schedule` is a record entity but never a source a caller may name (review of #368) |
| PV3 | A command record with a member named `Provenance` | Generate the contracts | `ContractGenerationException` naming the command and the member (reserved, like `commandId`) |
| PV4 | A person on REST | `POST /commands/toy.deposit` with `provenance` `{ reason: "  Client paid twice, refund  ", sources: [k1, k2] }` | The kernel gets `Provenance` reason `"Client paid twice, refund"` (trimmed), sources k1, k2 in order, without labels or hashes, `Vouched` false; the command record is the deposit without any provenance; the result is as without provenance |
| PV5 | An agent on MCP | `toy_deposit` with `provenance`; the `simulate` tool with top-level `provenance` and one step | The kernel gets the provenance as in PV4, in execute and in simulate |
| PV6 | A person on REST | `POST /plans` with `provenance` and two steps; then a step whose `input` holds `provenance` | One kernel call whose context carries the plan's provenance for both steps; the second request is 400 `contract.invalid-payload` at `steps[0].input.provenance`, no kernel call |
| PV7 | REST and MCP | `reason` of 1001 characters (after trimming); one with a NUL or an ESC character; `reason` of exactly 1000 characters; `reason` `"   "` | 400 `provenance.invalid-reason` (`provenance.reason`; rules `max-length` with arg `max` 1000, and `plain-text`); the 1000-character reason passes; the blank one counts as none (the context's provenance has no reason) |
| PV8 | REST | 21 sources; a source `{ kind: "event", … }`; `{ kind: "nonsense", … }`; a source with `label`; `provenance.vouched: true` | 400 `provenance.too-many-sources` (`provenance.sources`, arg `max` 20); `provenance.unknown-source-kind` (`provenance.sources[0].kind`) for both kinds; `contract.invalid-payload` at `provenance.sources[0].label` and at `provenance.vouched` (a caller never vouches). No kernel call in any of them |
| PV9 | The demo company with customer C; company B (Aurora) with customer D | The accountant's MCP agent `customer.create` with source `customer:{C}`; then with `customer:{D}`; with `customer:{random}`; with `customer:{C}` twice | The first commits and its audit names the source; the next two are refused `provenance.unknown-source` at `provenance.sources[0].id`, alike for D (another company) and a random id, the message never naming D; the last `provenance.duplicate-source` at `provenance.sources[1]` |
| PV10 | PV9 | The same three requests to `/simulate` | The same answers (simulate checks sources too) |

## 2. Agents must give a reason

The kernel checks it for every surface (decision 1), after defaulters are known and **before any hook runs** for the
plan, so a refused plan reads nothing, draws nothing and creates no approval request. The check reads the context
only: `Actor.Kind == Agent` and `Provenance?.Reason` is null (the `Provenance` constructor already turns blank into
null).

**Simulate vs execute.** This is the one place where the two differ, by decision 1: a simulation without a reason runs
exactly as with one and adds the warning `kernel.reason-required` to its first step; an execution is refused on its
first step with the same code and nothing runs. With a reason simulate and execute agree as always (property PV-P2).

| # | Given | When | Then |
| --- | --- | --- | --- |
| PV20 | Account A1 open | Agent (for Ann) executes `toy.deposit` A1 100.00 without provenance (also with a reason of only spaces and tabs) | Not committed; one step with one error `kernel.reason-required`, field `provenance.reason`, rule `agent-reason`, suggestion `toy.deposit`; no event, entry, number, audit record or state change |
| PV21 | PV20 | The agent simulates the same command | Succeeds with the same events and entries as a simulation with a reason, and step 0 has exactly the warning `kernel.reason-required` (field `provenance.reason`, rule `agent-reason`); with a reason there is no such warning |
| PV22 | PV20 | The agent executes with reason "Customer paid by bank, statement 42" and source `bank-entry:E1` | Commits; the audit record's provenance has that reason and that source, `Vouched` false; actor agent, on behalf of Ann |
| PV23 | A plan of three agent steps (open, deposit, invoice) without a reason | Execute | Refused on step 0 (`agent-reason`); the result holds that one step; nothing committed; no number drawn |
| PV24 | — | A person, a service (plugin) and the system execute `toy.deposit` without provenance | All commit as today; the audit provenance is `Provenance.None` |
| PV25 | PV22 committed | The agent retries the same command id without a reason; then with another reason | Both return the stored result (`Duplicate`), never `kernel.reason-required` or `command-id-reused`; the audit keeps the first reason only |
| PV26 | A policy rule requiring approval for agents' payments | The agent executes `pay-test.pay` without a reason | `kernel.reason-required`; no `approval.requested`, no approval (the reason check comes first). With a reason: approval required as in policy-engine PE19 |
| PV27 | The real host, the accountant's MCP agent (and the toy host's agent) | `customer_create` without `provenance`; then with reason "New customer from the signed contract" | The first is an error result carrying `kernel.reason-required` (field `provenance.reason`, rule `agent-reason`) and nothing is created; the second commits and its audit keeps the reason, unvouched, actor the agent on behalf of the accountant (explain and the log show it: PV61, PV70) |

## 3. Reasons required on corrections and settings: `[RequiresReason]`

A command marked `[RequiresReason]` needs a reason whoever runs it, **except the system** (in-process trusted code:
seeds, workers, maintenance; decision 3, open question 4). A **sync reactor's follow-up** is not checked: module code
decided it, and it is audited with its plan's provenance (open question 5). The check, its place in the pipeline and
simulate vs execute are as in section 2 (rule `requires-reason`), but per step: in a plan, earlier steps run and the
marked step is refused, and nothing commits. When the command has a **reason member**
(`[RequiresReason(Member = nameof(Reason))]`), a non-blank member satisfies it too, the refusal's field is the
member's path, and the audit record's `Provenance.Reason` is the member's trimmed text when the context gave none
(when both are given the context's reason is recorded and the member stays on the document). An agent on a marked
command gets one error (rule `agent-reason`).

**The commands marked** (decision 2; open question 3 for the choices):

| Kind | Commands |
| --- | --- |
| Reversals and credit memos | `journal.reverse`, `payment.reverse`, `project-entry.reverse`, `revaluation.reverse`, `sales.post-credit-memo` (member `reason`), `purchase.post-credit-memo`, `bank-entry.reverse-posting` (#370, added at integration), `purchase.reverse-credit-memo`, `sales.reverse-credit-memo` (#405) |
| Write-offs | `settlement.write-off` (member `reason`; #372, added at integration) |
| Manual journal | `journal.post` |
| Reopening a period | `period.reopen` |
| Vendor bank accounts | `vendor.request-bank-account-change`, `vendor.confirm-bank-account-change` |
| Settings and policy | `policy.update`, `ledger-setup.set`, `payment-setup.set`, `posting.set-general-setup`, `project.set-posting-setup`, `dimension.set-global`, `company.set-country`, `company.set-time-zone`, `e-invoice.set-up`, `documents.set-company-profile`, `feature.enable`, `feature.disable`, `release-ring.set` |
| Personal data | `person-data.erase` |

**UI metadata.** A marked command has `"requiresReason": true` in `GET /contracts` `commands[]`, and `"reasonField":
"reason"` when it has a reason member; other commands have neither. OpenAPI marks the operation
`"x-requires-reason": true`; the MCP tool's description ends with "A reason is required: give provenance.reason.";
every MCP command tool's description says that an agent always gives `provenance.reason`.

**Forms.** A form of a marked command shows a required **Reason** / **Põhjus** field (multi-line text, at most 1000
characters; hint *Why you are doing this; it is kept in the activity log.* / *Miks sa seda teed; see jääb
tegevuslogisse.*), placed last, after the view's sections. Its value travels as `provenance.reason`. A command with a
reason member shows only its own field, required, and the text travels in the member (asked once, sent once). Forms
of unmarked commands have no Reason field (an optional reason for people is not asked for in this change).

| # | Given | When | Then |
| --- | --- | --- | --- |
| PV40 | The shipped modules | Read the command types | Exactly the commands of the table carry `[RequiresReason]`; `sales.post-credit-memo` and `settlement.write-off` name `Reason` |
| PV41 | The shipped modules | `GET /contracts`, the OpenAPI document and the MCP tools | `requiresReason: true` on exactly those commands; `reasonField: "reason"` on `sales.post-credit-memo` and `settlement.write-off` only; `x-requires-reason` on exactly their operations; their tool descriptions say a reason is required |
| PV42 | `[RequiresReason(Member = "Missing")]`; `Member` naming an `int` member | Build the module catalog | Fails naming the command and the member |
| PV43 | A marked toy command `reason-test.correct` | A person executes it without provenance; simulates it | Execute: one error `kernel.reason-required`, field `provenance.reason`, rule `requires-reason`, suggestion `reason-test.correct`, nothing written. Simulate: succeeds with the same events as with a reason, and the warning |
| PV44 | PV43 | A person with reason "Wrong amount, see ticket 12"; a service without a reason; the system without a reason | The person's commits with the reason in the audit; the service is refused as the person was; the system commits (provenance `None`) |
| PV45 | PV43 | An agent without a reason | Exactly one error, rule `agent-reason` |
| PV46 | `reason-test.credit` with member `Reason` | A person with `Reason` "  Damaged goods  " and no provenance; with `Reason` blank and no provenance; with `Reason` "Damaged goods" and provenance reason "Customer complaint 7" | Commits, audit reason "Damaged goods" (trimmed), the command keeps its member; refused with field `reason`; commits, audit reason "Customer complaint 7", the member still "Damaged goods" |
| PV47 | A plan [`reason-test.note`, `reason-test.correct`] by a person without a reason | Execute | Two steps: step 0 succeeded, step 1 refused `requires-reason`; not committed; the note is not written |
| PV48 | `reason-test.trigger`, whose sync reactor follows up with `reason-test.correct` | A person executes the trigger without a reason | Both commit; the follow-up's audit carries the plan's provenance (`None`) |
| PV49 | PV44's committed command | The person retries the same id without a reason | The stored result (`Duplicate`) |
| PV50 | The real host; the admin (person); October closed | `period.reopen` over REST without `provenance`; with reason "Late supplier invoice for October" | 422 with `kernel.reason-required` (field `provenance.reason`, rule `requires-reason`); then commits, and its audit keeps the reason |
| PV51 | The web app on the real metadata, *Reverse general journal* (`journal.reverse`) | Read the form; post with an empty Reason; type "Posted twice" and post | A required multi-line textbox *Reason* (et *Põhjus*) after the other fields; posting with it empty shows *Required.* / *Kohustuslik väli.* at the field and sends nothing; the live preview simulates without the reason; the posted payload has `provenance: { reason: "Posted twice" }` and no `reason` member |
| PV52 | The web app, *Post credit memo* (`sales.post-credit-memo`) | Read the form; post | One Reason field (the command's), required; the payload has `reason` and no `provenance` |
| PV53 | The web app, *Post sales invoice* (unmarked) | Read the form; post | No Reason field; no `provenance` in the payload |
| PV54 | The web app, a marked form | The server refuses `kernel.reason-required` (field `provenance.reason`) | The message shows at the Reason field |

## 4. Provenance in the audit record and explain (pinned)

Nothing new here; this pins what the activity log relies on.

| # | Given | When | Then |
| --- | --- | --- | --- |
| PV60 | Any committed command with a provenance | Read its audit record | The provenance exactly as the context gave it (reason, sources in order with kind, id, hash, label; `Vouched`); simulations and refusals leave no audit record |
| PV61 | PV22 | Explain the entry as a person with free text; without; as an agent asking for free text | The command trace has the reason and the sources with labels; without free text the reason is null and labels null, kinds and ids kept; the agent gets no free text whatever it asks |
| PV62 | PV60 | Rebuild (in-memory `Replay`, PostgreSQL `RebuildProjectionsAsync`) | Audit records unchanged |

## 5. The activity log

**Rows.** One per audit record (per committed step, follow-ups included) of the caller's company, **newest first**:
by commit (the plan's commit order) descending, then by step descending. `activity.list` row members (en / et):

| Member | Label | Notes |
| --- | --- | --- |
| `id` | — | The command id (hidden) |
| `committedAt` | When / Aeg | UTC instant, shown in the company's time zone |
| `committedOn` | Date / Kuupäev | Hidden; the commit date in the company's time zone; `[RangeFilter]` (`committedOnFrom`, `committedOnTo`) |
| `actorKind` | Actor kind / Tegija liik | `[Filter]`, options `person` Person / Isik, `agent` AI agent / AI-agent, `plugin` Integration / Liidestus, `system` System / Süsteem |
| `actorId` | Actor / Tegija | `[Filter]`; the web shows the principal's name |
| `onBehalfOfId` | On behalf of / Kelle nimel | `[Filter]`; null when none |
| `command` | Command / Käsk | `[Filter]`; contract name; the web shows the command's label |
| `record` | Record / Kirje | `[Filter]`; `{entity}/{id}` of the first record (in event order) the command changed, null when it changed none; the filter matches every command that changed that record |
| `documentNo` | Document / Dokument | The document number of the first journal entry it posted, or null; explains the document |
| `reason` | Reason / Põhjus | Free text: only for a person caller, otherwise null |
| `hasReason` | Has reason / Põhjusega | `[Filter]`, `true` / `false` (Yes / Jah, No / Ei) |
| `sources` | Sources / Allikad | `{kind}:{id}` of each source joined by `, `; for a person caller a source with a label adds ` ({label})` |
| `warnings` | Warnings / Hoiatused | The warnings the command was accepted with, in order (`command-warnings.md`, #324); display hint `warnings`; empty for none and for commits before warnings were kept |
| `hasWarnings` | Has warnings / Hoiatustega | `[Filter]`, `true` / `false` (Yes / Jah, No / Ei); a residual filter (filtering scan) like `hasReason` |

**Reads.** Limit 1–500, default 100; keyset cursor (`X-Next-After`), bound to the filters it was made for (another
filter: 400 `query.invalid-paging`, field `after`). The unfiltered log and each filter on `actorId`, `onBehalfOfId`,
`command`, `record` or a `committedOn` range alone read O(page) (an index on the audit records of the company). Any
other filter or combination is a **filtering scan** bounded like list-usability LU14: at most
`ActivityQuery.ScanBudget` (5 000) audit records per page; past it the page ends early with the rows found so far,
possibly none, and a cursor, never an error. The in-memory and the PostgreSQL kernel return identical pages and
cursors. Who may read it: every member of the company, as a record's History (open question 6).

**The screen.** The grid view `activity.list`, *Activity log* / *Tegevuslogi*, in the main navigation; columns When,
Actor, On behalf of, Command, Record, Document, Reason, Sources, Warnings (the localized warning texts, amended by
`command-warnings.md`); filters actor kind, command, has reason, has warnings and the date range. An agent's row **stands out**: it carries the tag *AI agent* / *AI-agent* next to the actor (not by colour
alone) and the row has `data-actor-kind="agent"`. The record cell is a link to `/records/{entity}/{id}` reading
"{entity label} {id}" (e.g. *Sales invoice SI-1* / *Müügiarve SI-1*); the document cell is a button that opens explain
for that document. Rows themselves open nothing (the grid is a table, LU66).

| # | Given | When | Then |
| --- | --- | --- | --- |
| PV70 | 09:00 agent-7 for person-3 issues INV-0001 with reason "From the email" and file `blob-7f3a` labelled `invoice.pdf`; 10:00 the agent deposits 100.00 to A-1 with the same provenance; 11:00 person-3 deposits 25.00 without provenance; a refused deposit and a simulation | `GET /queries/activity.list` as person-3 | Three rows: 11:00 deposit (person, no reason, `hasReason` false, `sources` empty), 10:00 deposit (agent for person-3, reason, `file:blob-7f3a (invoice.pdf)`), 09:00 invoice (`documentNo` INV-0001); the refusal and the simulation are not listed |
| PV71 | PV70 | The same as an agent or a service | The same rows; `reason` null and `sources` `file:blob-7f3a` (no label) on every row; `hasReason` unchanged |
| PV72 | PV70 | `actorKind=agent`; `actorId=person-3`; `onBehalfOfId=person-3`; `command=toy.deposit`; `hasReason=false`; `hasReason=true&actorKind=agent` | The two agent rows; the 11:00 row; the two agent rows; the two deposits; the 11:00 row; the two agent rows |
| PV73 | Commands at 21:30 and 22:30 UTC on 1 Dec in a company in Europe/Tallinn (UTC+2) | `committedOnFrom=2026-12-02&committedOnTo=2026-12-02` | Only the 22:30 command (00:30 on 2 Dec in Tallinn) |
| PV74 | A record changed by three commands among others | `record={entity}/{id}` (kernel: `ActivityQuery.Record`) | Exactly those three, newest first |
| PV75 | 7 committed commands in two companies and two tenants | Page through company A with limit 2 | Every audit record of company A exactly once, newest first, in pages of 2; no row of company B or of the other tenant; the last page has no cursor |
| PV76 | PV75 | The first page's cursor with another filter | 400 `query.invalid-paging` (kernel: `FormatException`) |
| PV77 | 5 200 commands without a reason after one with a reason | `hasReason=true`, limit 10 (in memory) | The first page has no rows and a cursor (5 000 examined, ended early); following the cursors finds the one row; never an error |
| PV78 | Random commands of persons, agents and the system, with and without reasons, on both kernels | Page with random filters and limits | Exactly the audit records that match, newest first, each once; identical pages and cursors on both kernels (property) |
| PV79 | The web app, Estonian, the real `activity.list` metadata | Render the log with an agent row and a person row | Headers *Aeg*, *Tegija*, *Kelle nimel*, *Käsk*, *Kirje*, *Dokument*, *Põhjus*, *Allikad*; the agent row has the tag *AI-agent* and `data-actor-kind="agent"`, the person row neither; the record cell links to `/records/sales-invoice/SI-1`; the document button opens explain for SI-1; the reason text shows |

## 6. Personal data (#51)

Reasons and source labels are free text that may name a person ("Mari Maasikas asked for a refund"). They are sealed
consistently with personal-data decisions 2–4: the kernel seals `provenance.reason` and every `provenance.sources[].label`
of an audit record for each subject the step names (the subjects whose `person-data.subject/{kind}:{id}` the step reads,
PD13) and seals data of, with the **key kind of the data the step itself seals** for that subject: the document key when
it seals document data (a posting, a document), else the master key (orchestrator decision of 2 Dec: no key is created
and no key fetched for a reason alone, PD12, PD63); associated data `{kind}:{id}/provenance.reason`
(`provenance.sources[i].label`). With several subjects it seals the text once with a key they share (subjects ordered
by kind, then id, ordinal; the `pd2:` form of [provenance-shared-key](provenance-shared-key.md), #811, erratum; before
it, under each in turn), so erasing any of them makes the text unreadable; the audit trail of a posted correction thus
follows the posting's own retention. **Journal party exception (re-review M-C):** a step that posts a journal line whose party is
a subject seals its reason and labels with that subject's **document key** even when it seals no data of the subject
(a manual `journal.post` with a party line, a payment, a refund): the line keeps the posting in the subject's retention.
A step that seals nothing of anyone and posts to no subject's party keeps its reason in plaintext: it is
`[UnattributedPersonalData]` (listed, not sealed, as bank counterparties are; Known limits). Kinds, ids and hashes are never personal data (ids are generated, hashes are of
files).

| # | Given | When | Then |
| --- | --- | --- | --- |
| PV80 | P registered; S-1 to P posted with reason "Mari Maasikas asked to be invoiced"; `pd-test.note-segment` (names nobody) with reason "Quarterly segment review"; S-1 paid | Read the audit records; on PostgreSQL scan every text column of `audit_record` | The records read back the reasons as written; no column of `audit_record` contains "Mari Maasikas asked" in plaintext; the note's reason is stored as written (unattributed) |
| PV81 | PV80; P erased after retention (both keys shredded) | Read S-1's audit record; the activity log as a person | S-1's reason reads `[erased]` (`ErasedPersonalData.Placeholder`) in the audit record and in the activity row; the note's reason is unchanged; `hasReason` stays true |
| PV82 | PV80; P erased during retention | Read S-1's audit record | `[erased]` in every ordinary read (restricted document data) |

## 7. Review scenarios (review of #368, 2 Dec)

**Policy sources.** The policy condition variable `sources` holds only the kinds of a **vouched** provenance (the
kernel's or a trusted worker's). The kinds of any other provenance travel in a second variable, `claimedSources`
(`list(string)`): a caller's envelope and also the scheduler's (whether a source is claimed or vouched is decided by the
provenance's vouched flag alone). The trusted in-process workers that vouch are the inbox hand-on (e-invoices and
bank statements), the e-invoice inbound and outbound workers, the inbound mail worker, the e-mail worker and the
document render worker; the scheduler never vouches (a schedule's steps come from whoever saved it). Policy rules never
name the system, so a worker's vouched sources matter for consequence classes and for any plan that carries a vouched
provenance. A consequence class is lowered only by a vouched provenance. **Claims never loosen (re-review M-A):** a
rule whose condition names `claimedSources` is evaluated both with the claims and with none, and the stricter outcome
wins, so `!('bank-entry' in claimedSources)` or `size(claimedSources) == 0` cannot be switched off by claiming. In
addition `claimedSources` can only tighten: `policy.update` refuses a condition that names `claimedSources` on a rule whose level is
`auto-run-with-notice` or `auto-run-silent` (`policy.condition-not-allowed`, field `rules[i].condition`, rule
`claimed-sources-tighten-only`; test author's choice). **Approvals.** The stored provenance of a plan waiting for
approval (in `approval.requested`, the approval's state and the `approval.request` audit record) has its reason and
source labels sealed like an audit record's (section 6): the three carry the plan's provenance with
`provenanceSealedFor`, the subjects the proposal names and seals data of, each with that data's key kind; the approved
commands are audited with that stored provenance, not the approver's. **Schedules.** `schedule.create` and
`schedule.update` take an optional `reason` member; left out, the kernel keeps the request's provenance reason there.
Saving (`schedule.create`, `schedule.update`) a schedule with a step whose command is
marked `[RequiresReason]` needs one from a person or a service (`kernel.reason-required`, field `provenance.reason`,
rule `requires-reason`); each occurrence's audit reason is that reason followed by the occurrence
(`… (schedule {code}, occurrence {yyyy-MM-ddTHH:mmZ})`), with the `schedule` source as today. A schedule saved
without a reason (before #368) runs a marked step with no reason, so that step is refused until the schedule is saved
again with one. **Uploads.** `POST
/bank/statements` and `POST /files` take an optional multipart text field `reason` (the rules of `provenance.reason`;
invalid: 400 `provenance.invalid-reason`, field `reason`). An agent's upload without it is refused before anything is
stored: 400 `kernel.reason-required`, field `reason`, rule `agent-reason`; the canned reasons ("Bank statement upload",
"File upload to the company inbox") remain only for persons and services. With it, the audit's reason is the agent's
text and the file stays the source. **Reason text**: a reason made only of white space and invisible
characters (U+200B–U+200D, U+2060, U+FEFF) counts as no reason, in the kernel and on the wire; control characters other
than line breaks and tabs, and bidirectional embedding, override and isolate controls (U+202A–U+202E, U+2066–U+2069), are
refused on the wire (`provenance.invalid-reason`, rule `plain-text`); a reason must also hold at least one letter or digit
(on the wire; the kernel counts a reason without one as none). A reason that has a sealed form (`pd1:` or `pd2:`) is
refused too (`provenance.invalid-reason`, rule `plain-text`), on REST, MCP, uploads, reason members and schedules; a
label that has one is stored `[erased]` (erratum, [provenance-shared-key](provenance-shared-key.md) decision 3, #811).

| # | Given | When | Then |
| --- | --- | --- | --- |
| PV90 | Rules for agents: `wide` `pay-test.*` approval-required; `bank` `pay-test.pay` auto-run-silent if `'bank-entry' in sources`; `iban` `pay-test.change-bank` (consequence class) auto-run-silent if `'bank-entry' in sources` | Bot pays with a **claimed** `bank-entry` source; with a **vouched** one; Bot changes a bank account with a claimed `bank-entry`; with a vouched one | Claimed: `bank` is no candidate, `wide` applies: approval required (rule `wide`). Vouched: `bank` applies and the payment commits silently. Bank change: claimed waits (approval required, consequence class); vouched commits |
| PV91 | Rules for agents: `pay` `pay-test.pay` auto-run-silent; `claims` `pay-test.pay` approval-required if `'email' in claimedSources` | Bot pays claiming an `email` source; Bot pays with a reason only | Approval required (rule `claims`, most restrictive at equal specificity); the second commits silently |
| PV92 | — | Ann saves a rule auto-run-silent (or with notice) if `'bank-entry' in claimedSources` | `policy.condition-not-allowed` at `rules[0].condition`, rule `claimed-sources-tighten-only`; approval-required with the same condition saves |
| PV93 | P registered; a rule `pd-test.post-sale` for agents approval-required | Bot posts a sale to P with reason "Mari Maasikas asked to be invoiced" and an `email` source labelled "Mari Maasikas <mari@example.test>"; then P is erased | While pending: on PostgreSQL no table holds the reason or the label; the approval's state, `approval.requested` and the `approval.request` audit record read them as written. After the erasure all three read `[erased]` |
| PV94 | PE19 (Bot for Ann, "pay rent", source `event`, waiting) | Cy approves | The payment commits; its audit names Bot for Ann with reason "pay rent" and the `event` source (the stored provenance, not Cy's) |
| PV95 | A marked toy command `reason-test.correct` | A person creates a schedule with it as a step without a reason; with reason "Monthly accrual correction"; updates it without a reason; a schedule of an unmarked step without a reason; tick at the occurrence | `kernel.reason-required` (`provenance.reason`, `requires-reason`) for the first and the update; the second and the unmarked one save; the occurrence's audit reason starts with "Monthly accrual correction" and names the occurrence, with the `schedule` source |
| PV96 | Two companies' commands | Company A reads the activity log with a cursor made in company B (the same filters), and with text that is no cursor | Both refused alike: kernel `FormatException` with the same message; REST 400 `query.invalid-paging`, field `after`, the same message |
| PV97 | The accountant's MCP agent token (`payment.post`) | Uploads a camt.053 file to `POST /bank/statements` without `reason`; then with `reason` "Statement from the bank portal" | 400 `kernel.reason-required` (`reason`, `agent-reason`) and nothing imported; then imported, and the import's audit reason is the agent's text |
| PV98 | — | An agent with a reason of U+200B only (kernel); REST with reason "<U+200B><U+2060> " as a person; REST with "Paid <U+202E> twice" | Refused `kernel.reason-required` (`agent-reason`); the context's reason is null; 400 `provenance.invalid-reason` (`plain-text`) |
| PV99 | 5 200 commands on 3 Dec after 10 on 1 Dec (PostgreSQL and in memory) | The activity log of 1 Dec (`From` 1 Dec, `To` 2 Dec), limit 10 | The 10 rows on the first page and no cursor: a date range is a key range (O(page)), never a filtering scan that ends early at the scan budget |
| PV100 | Rules for agents on `pay-test.pay`: `chk` approval-required if `!('bank-entry' in claimedSources)`; `all` auto-run-silent | Bot pays claiming a bank entry; Bot pays with a reason only | Both approval required (rule `chk`): the claim does not switch `chk` off |
| PV101 | Random rule sets the policy accepts (conditions on claims, negated ones included) and random claim sets | Simulate the same payment with the claims and without | The level with claims is never looser than without (property) |
| PV102 | Each trusted worker: inbox hand-on (e-invoice, bank statement), e-invoice inbound and outbound, inbound mail, e-mail, document render | The worker commits its command | Its audit provenance is vouched (its sources reach `sources`) |
| PV103 | P registered; S-1 to P; PAY-1 (a journal line with party P, no data of P sealed) with reason "Refund to Mari Maasikas" | Read PAY-1's audit; on PostgreSQL scan `audit_record`; erase P after retention | The reason as written; no plaintext at rest; `[erased]` after the erasure, on both kernels alike |
| PV104 | PV103 | Erase Q (whom no step of P names) during retention; then P | P's reasons stay readable after Q's erasure; after P's erasure both read `[erased]` (restricted); no reader ever gets ciphertext (`pd1:…`) |
| PV105 | A schedule with a marked step and no provenance | Save it with `reason` of 1001 characters; with U+202E; with a BEL character; with "!!! ???" or only U+200B U+2060 | `provenance.invalid-reason` on `reason` (rule `max-length`, `plain-text`, `plain-text`; test author's choice of code); the last two count as no reason: `kernel.reason-required` |
| PV106 | A rule for agents on `schedule.create`: approval required | Bot (for Ann) creates a schedule with a marked step and the reason "Monthly correction run"; Ben approves; tick at the occurrence | The schedule's reason is "Monthly correction run"; the occurrence runs the correction (Succeeded) and its audit reason starts with that text |
| PV107 | PV95 | Tick at the occurrence | The step's audit provenance is not vouched (the scheduler's sources are claimed) |
| PV108 | A record of the company; its look-up meets a database error, a database that does not answer in time or a lost key (#1062) | A command names it as a source; the same again when the fault is gone | The fault comes out as from any other read, never `provenance.unknown-source`; then the source is accepted. A look-up that fails for its own reason, a text pattern that takes too long included, still refuses the source |
| PV109 | A record type that is located by its full read when it has no state row (`tax-return-start`); the read meets the same faults, or fails for its own reason | The record is looked for | The fault comes out; else "not located" |
| PV110 | A database that cannot hold U+0000 in an id, on PostgreSQL | An id that stands for one with that character is named as a source of each kind, or as the record of the activity log (but for a record type that a company has one of, which every id names) | `provenance.unknown-source` on the source's `id`; no entries. Never a server error |
| PV111 | What is read about the company before its sources are looked up fails: a database error, a time limit, a bug | A command names a source, execute and simulate; the same again when it can be read | 503 `read.not-available`, as any read of the company, never `provenance.unknown-source`; then the source is accepted |

## Invariants touched (property-tested)

- **PV-P1 Design rule 7: provenance never decides.** For random toy commands, contexts (person, agent, plugin) and
  pairs of non-blank reasons and source lists, executing the same command on two identical kernels gives identical
  steps (events, journal entries, numbers, records, errors, warnings, policy) and identical state; only the audit
  record's provenance differs. Simulations likewise. (It holds today; it guards the change.)
- **PV-P2 Simulate = execute with a reason.** For random plans with a reason the simulation reports exactly what the
  execution commits; without a reason (agent or marked command) the simulation reports what the execution with a
  reason would commit, plus the warning, and the execution is refused with nothing written.
- **PV-P3 Design rule 7 on a deciding path.** With a policy whose rules have conditions on the payload and on
  `sources`, random plans of agents with the same sources and different reasons get identical policy decisions,
  steps and state.
- **Gapless numbers and idempotent retries.** A refused `kernel.reason-required` draws no number (PV20, PV23); a retry
  of a committed command is a duplicate whatever its provenance (PV25, PV49).
- **Replay = state.** Audit records and provenance survive rebuilds unchanged (PV62); the activity log reads the same on
  both kernels (PV78).
- **Every audit record is listed exactly once**, in its company only (PV75, PV78).

## Not in this change

- An optional Reason field on unmarked forms for people (decision 2 makes it optional; the forms do not ask).
- A posting-date filter on the activity log: an audit record has no posting date; the record and document links lead
  to it.
- Search (`q`) in the activity log, export of the log, and saved filters.
- Policy rules on the reason text (design rule 7 forbids it); policy rules on source kinds stay as in policy-engine.
- Linking sources to their records in the log (they show as text; the record column links).
- Stored files (`file` sources) sealed per person: personal-data increment 2.

## Approved tests that change

Existing tests on `main` run agents without a reason or marked commands without one and must give one (each needs
`villem-approved`): among others `tests/NewDay.Contracts.Tests/McpServerTests.cs` (M3 agent deposit),
`tests/NewDay.Host.Tests/Identity/SalesMcpTests.cs` (M3), `PurchaseMcpTests.cs`, `VatTreatmentMcpTests.cs`,
`PeriodReopenSurfaceTests.cs` (admin reopen), `ListUsabilityRestTests.cs` (credit memo as seed: system, unaffected),
the kernel `PolicyScenarios`, `ApprovalScenarios`, `PolicyPropertyTests` and `PolicyRetryParityTests` (agent Bot
without provenance, PE35, PE65), `PersonalDataScenarios` (`person-data.erase` by a person), and module tests that run
`journal.post`, reversals, credit memos, `period.reopen` or settings commands as `TestContexts.Default` (a person).
**Process (open question 7 reversed, orchestrator 2 Dec):** the shared test contexts carry a default reason instead of
changing each test: `TestContexts.Default` (and so `AgentForUser`, `SignedIn` and every context derived from it) gives
`Provenance(TestContexts.Reason)` ("test"); the policy kit's Ann, Ben, Cy, Bot, Bot2 and plugin give it too (the
system gives none, as in production); the shared REST and MCP helpers of the host and contract tests send
`provenance.reason` "test" when a body has none (`ReadSurface.PostCommandAsync`, `EntraHost.ExecuteOverRestAsync`,
the per-file MCP `CallAsync`, `Payloads.Because`). Tests of behaviour without a reason (the PV scenarios, the audit
tests' `Books.Person`) build an explicit context without one (`TestContexts.WithoutReason`). Where an existing test
modelled "an agent as MCP and REST give it" with no provenance (PE35, PE35b, PE65, the policy property's "none"), the
agent now gives its reason only, unvouched and without sources, which is what the surfaces give since #368; the
assertions are unchanged. These are changes to approved tests and need `villem-approved`.
Also: `KernelPropertyTests` (its ledger generator runs `period.reopen` as a person, and simulate = execute is asserted),
`McpServerTests` tests whose MCP caller is the development agent (`dev-agent`), and the regenerated toy snapshots
`tests/NewDay.Contracts.Tests/Snapshots/toy/*.json` (the new error text; regenerated by the test author already).

## Tests (written first, failing until implemented)

- `tests/NewDay.Kernel.Postgres.Tests/Shared/ProvenanceScenarios.cs` (both kernels): PV20-PV26, PV42-PV49, PV60, with
  the toy module `reason-test` (`Modules/ReasonTestModules.cs`).
- `tests/NewDay.Kernel.Postgres.Tests/Shared/ActivityLogScenarios.cs` (both kernels): PV70, PV72-PV76, PV78 (property);
  PV77 in memory.
- `tests/NewDay.Kernel.Postgres.Tests/Shared/ProvenancePropertyTests.cs` (both kernels): PV-P1, PV-P2.
- `tests/NewDay.Kernel.Postgres.Tests/Shared/ProvenancePersonalDataScenarios.cs` (both kernels): PV80-PV82.
- `tests/NewDay.Contracts.Tests/ProvenanceContractTests.cs`: PV1-PV3, PV40, PV41, the query and view metadata.
- `tests/NewDay.Contracts.Tests/ProvenanceWireTests.cs` (toy host): PV4-PV8, PV27.
- `tests/NewDay.Contracts.Tests/ActivityLogQueryTests.cs` (toy host): PV70-PV72, PV75, PV76 over REST.
- `tests/NewDay.Host.Tests/Identity/ProvenanceHostTests.cs` (real host, PostgreSQL): PV9, PV10, PV27, PV50, PV70.
- `web/src/views/FormRenderer.reason.realContracts.test.tsx`: PV41, PV51-PV54.
- `web/src/views/GridViewRenderer.activityLog.test.tsx`: PV79.
- Review scenarios (section 7): `tests/NewDay.Kernel.Postgres.Tests/Shared/ProvenanceReviewScenarios.cs` (PV90-PV94,
  both kernels), `ActivityLogScenarios.cs` (PV96, PV99), `ProvenanceScenarios.cs` (PV98), `ProvenancePropertyTests.cs`
  (PV-P3), `tests/NewDay.Kernel.Tests/Scheduling/ScheduleReasonTests.cs` (PV95),
  `tests/NewDay.Contracts.Tests/ProvenanceWireTests.cs` (PV98), `ActivityLogQueryTests.cs` (PV96),
  `tests/NewDay.Host.Tests/Identity/ProvenanceHostTests.cs` (PV97).
- Re-review (section 7): `ProvenanceReviewScenarios.cs` (PV100, PV101, and `JournalPartySealingScenarios`: PV103, PV104,
  both kernels), `ScheduleReasonTests.cs` (PV105-PV107), and PV102 in `EInvoiceHandOnTests.cs`, `BankHandOnTests.cs`,
  `MailboxTests.cs` (Documents.Inbox), `InboundTests.cs`, `OutboundWorkerTests.cs` (EInvoicing), `EmailWorkerTests.cs`,
  `RenderWorkerTests.cs` (Documents).

## Open questions (with the test author's choices)

1. **Envelope or headers.** Chosen: one reserved body member `provenance`, generated into every command schema, plan
   body and MCP tool (section 1). Headers were rejected: MCP has none per call, Estonian text needs an encoding in
   HTTP headers, and REST and MCP would differ.
2. **Where the agent rule lives.** Chosen: in the kernel (every surface, and in-process callers that build an agent
   context), before any hook, so no approval request is created for a plan without a reason (PV26). Alternative:
   the gateway only, which avoids changing the policy tests that run Bot without provenance.
3. **The marked set.** From decision 2; my choices within it: `revaluation.reverse` is a reversal and is marked;
   `vendor.reject-bank-account-change`, `vendor.record-bank-account-callback`, `settlement.unapply`,
   `bank-entry.unmatch` and `bank-statement.void` are not (not a change of bank details, or they carry their own
   reason member already); "settings" are the twelve company and tenant settings commands of the table, not master
   data (`company.set-details`, `tax.set-rate`, `currency.set-exchange-rate` keep a version history and are routine).
   `person-data.erase` is marked though it is not on the shipped surfaces yet.
4. **The system is not checked** for `[RequiresReason]` (decision 3: workers keep filling provenance as today; seeds
   and maintenance run marked commands such as the demo company's journals). Persons, agents and services are.
5. **Sync reactor follow-ups are not checked** (module code decided them; step-up refuses step-up follow-ups because
   a sign-in cannot be inherited, a reason can). Alternative: inherit and refuse without a plan reason.
6. **Who reads the activity log.** Chosen: every member of the company (as History), with reasons and source labels
   for persons only. Alternative: a new scope `audit.read`.
7. **Test blast radius.** `TestContexts.Default` is a person; making it carry `Provenance("test")` would keep most
   module tests running unchanged but would hide a missing reason in them. The test author recommended giving the
   affected tests a reason one by one. **Reversed by the orchestrator (2 Dec, after the implementation showed about
   1,410 existing test methods in 247 files failing only for a missing reason):** the shared test contexts carry a
   default reason (`TestContexts.Reason`, "test"); tests of behaviour without a reason build their own context
   (`TestContexts.WithoutReason`). See "Approved tests that change".
8. **Simulate without a reason** returns a warning, not an error, for persons too (decision 1 says so for agents): a
   form's live preview runs before the reason is typed.
9. **Error field.** `provenance.reason` (the wire path) rather than `reason`, except for a command with a reason member
   (`reason`), so a form maps the error to the one Reason field it shows.
10. **Personal data in reasons** is sealed with the document keys of the step's subjects (section 6) rather than left
    unsealed as personal-data's "Not in this increment" said; a reason of a step naming nobody stays plaintext.
