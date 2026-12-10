# Who may change a party's VAT treatment (issue #273)

**Goal.** A customer's or vendor's VAT treatment (`domestic`, `eu`, `non-eu`, spec `vat-from-item.md` decision 5)
decides the tax category of every future line that names none: switching it to `eu` or `non-eu` zero-rates or
reverse-charges all of them. Changing the treatment *mapping* already needs `setup.admin`; changing one party's
treatment needed only `customer.write` / `vendor.write`, which agents hold. **Decided (#194 item 60, option b):** the
treatment a party has *in effect* changes only by a signed-in **person**. Agents (MCP tokens), plugins and the system
(which is how document-sourced commands run: e-invoice intake, extraction, reactors) may only **propose** a treatment,
as with vendor bank accounts (`slice-2/purchases.md` P11–P20, #215). A proposal leaves the treatment unchanged until a
person accepts it.

**Status.** Draft by the test author for the orchestrator, 1 Dec 2026. Builds on PR #268 (`vat-from-item.md`, where
the party treatment lives; open question 14 there points here). Does not depend on the bank PR #293: no step-up, no
second person, no callback (see "Not in this change").

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command · **Then** records, events or a
typed error (`code`, field). "Agent", "plugin", "system" and "person" are the actor kinds of the command's context
(`ActorKind`), which come from the authenticated session. Every scenario is also simulated: the simulation returns the
same records and errors and writes nothing (design rule 3).

Test data as in `vat-from-item.md`: company EE with the Estonian pack; customer **C** (DOMESTIC, reg. no `10000001`,
VAT no `EE100000001`, treatment `domestic`), customer **N** (EU, VAT no `SE556677889901`, `eu`), vendor **V**
(DOMESTIC, `EE100000002`, `domestic`), vendor **W** (Cloudware Ltd, EU, `IE6388047V`, `eu`). "C by a person" means
created by `TestContexts.Default` (a person).

## Decisions

1. **The actor decides, nothing else.** Only a command whose actor kind is `Person` may put a treatment in effect.
   An agent acting on a person's behalf is still an agent (`OnBehalfOf` is never read), and provenance is never read
   (design rule 7): a person who types a treatment read from an e-invoice decided it; an agent that read it did not.
2. **Commands that set or change the treatment in effect:** `customer.create`, `customer.update` (its `vatTreatment`),
   `customer.restore-version` (a version whose treatment differs from the one in effect), the new
   `customer.accept-vat-treatment`, and the same four for vendors. Nothing else: the kernel's generic
   `record.restore-version` is already refused for parties (`customer.restore-through-customer-command`).
3. **A change by anyone but a person is refused, naming the proposal.** `customer.update` / `vendor.update` whose
   `vatTreatment` differs from the one in effect, run by an agent, a plugin or the system, is refused
   `customer.vat-treatment-needs-person` / `vendor.vat-treatment-needs-person` (field `vatTreatment`, rule
   `person-required`, suggesting `customer.propose-vat-treatment` / `vendor.propose-vat-treatment`). The whole command
   is refused (its other members are not saved; the agent sends them again without the treatment). A `vatTreatment`
   equal to the one in effect is not a change and is accepted. For a party without a treatment (stored before
   `vat-from-item`), any treatment is a change. A restore by a non-person of a version whose treatment differs is
   refused the same way on field `version`; a restore that keeps the treatment is accepted.
4. **A create by anyone but a person is a proposal** (open question 1). `customer.create` / `vendor.create` run by an
   agent, a plugin or the system is accepted: version 1 has **no treatment in effect** (null) and the stated one as its
   pending proposal. The treatment must still be stated and is validated as on any create (`vat-treatment-required`,
   `vat-number-required` for `eu`, the Estonian pack's `eu-needs-foreign-vat-number`), so a proposal that could never
   be accepted is refused at once. Until a person accepts, a line without a category for that party is refused
   `customer.vat-treatment-required` / `vendor.vat-treatment-required` on its `taxCategory` (`vat-from-item` decision
   11: refuse rather than guess), suggesting `customer.accept-vat-treatment` / `vendor.accept-vat-treatment` (an
   agent cannot use `*.update` to set it); a party with no treatment and nothing pending still gets `*.update`. A line
   that names its category posts.
5. **Propose** — `customer.propose-vat-treatment` / `vendor.propose-vat-treatment` (party id, `vatTreatment` required,
   optional `expectedVersion`). Anyone with `customer.write` / `vendor.write` may propose, a person too. It is checked
   as an update to that treatment would be (`eu` needs a VAT number on the party; the Estonian pack's foreign-number
   rule on field `vatTreatment`) and saves a new version with the proposal pending; the treatment in effect is
   unchanged. A proposal equal to the pending one, or equal to the treatment in effect with nothing pending, is
   accepted and saves nothing. One proposal at a time: a different proposal while one is pending is refused
   `customer.vat-treatment-proposal-pending` / `vendor.vat-treatment-proposal-pending` (field `customerId` /
   `vendorId`, suggesting `customer.reject-vat-treatment` / `vendor.reject-vat-treatment`).
6. **Accept** — `customer.accept-vat-treatment` / `vendor.accept-vat-treatment` (party id, `expectedVersion`
   required: the version the person looked at, with the proposal on it). Only a person: otherwise
   `customer.vat-treatment-needs-person` / `vendor.vat-treatment-needs-person` (no field, rule `person-required`, no
   suggestion: only a person can resolve it). The pending treatment becomes the treatment in effect and nothing is
   pending (a new version). It is checked again as an update to that treatment would be, because the party may have
   changed since the proposal (e.g. a person cleared the VAT number): the same codes, with no field. The proposer may
   accept their own proposal (one person, as for bank accounts before #215).
7. **Reject** — `customer.reject-vat-treatment` / `vendor.reject-vat-treatment` (party id, optional
   `expectedVersion`). Anyone may reject (it is always safe): the proposal is dropped, the treatment in effect stays.
   Accept or reject with nothing pending → `customer.no-pending-vat-treatment` / `vendor.no-pending-vat-treatment`
   (field `customerId` / `vendorId`). A stale `expectedVersion` → `customer.version-conflict` /
   `vendor.version-conflict` (`expectedVersion`), as on update.
8. **What else keeps the proposal.** A person's `customer.update` that sets a treatment leaves a pending proposal as
   it is (open question 2). A restore (by anyone) keeps the current proposal: it never brings an old proposal back, as
   a vendor restore never brings back bank accounts.
9. **State.** `CustomerState` and `VendorState` gain `PendingVatTreatment` (nullable, last member, default null): a
   state stored before this change reads as "nothing pending"; nothing is migrated. Posting and quoting read only
   `VatTreatment` (the treatment in effect), never the proposal.
10. **Surface.** The commands are generated into REST, MCP and the UI metadata like any other (design rule 5), with
   en/et labels; scopes follow the prefix (`customer.*` → `customer.write`, `vendor.*` → `vendor.write`). The customer
   and vendor records show the pending proposal (`pendingVatTreatment`, "Proposed VAT treatment" / "Pakutud
   käibemaksukohtlemine") and offer Accept and Reject while one is pending.
11. **The dev/demo seed acts as a person for parties.** The server's demo seed runs the demo data, demo vendors and
   demo treatment plans as `admin@dev` (a person), as it already does for the EU pack; as the system it would leave
   the demo parties with proposals only (decision 4) and its treatment catch-up would be refused (decision 3).

## 1. Who may set a treatment

| # | Given | When | Then |
| --- | --- | --- | --- |
| T50 | Pack applied | A person runs `customer.create` C (`domestic`) / N (`eu`); `vendor.create` V / W | Version 1 with the treatment in effect and nothing pending (unchanged behaviour, `vat-from-item` T5, T7) |
| T51 | Pack applied | An agent (also on a person's behalf), a plugin or the system runs `customer.create` C with `domestic` / N with `eu`; the same for `vendor.create` V / W | Version 1: `vatTreatment` null, `pendingVatTreatment` the stated one; then a C invoice line without a category is refused `customer.vat-treatment-required` (`lines[0].taxCategory`, one error per defaulted line) suggesting `customer.accept-vat-treatment`, nothing posted; V1 as it is (categories named) posts SI-1 (decision 4) |
| T52 | Pack applied | An agent runs `customer.create` N with `eu` and no VAT number / with treatment null / N with `eu` and VAT no `EE100000009` | `customer.vat-number-required` (`vatNumber`) / `customer.vat-treatment-required` (`vatTreatment`) / `localization.ee.eu-party-estonian-vat-number` (`vatTreatment`); nothing saved |
| T53 | C by a person (version 1) | An agent, a plugin, the system, or an agent on the accountant's behalf runs `customer.update` C to `non-eu`; an agent's `customer.update` C renaming it and setting `non-eu` | `customer.vat-treatment-needs-person` (`vatTreatment`, rule `person-required`, suggesting `customer.propose-vat-treatment`); nothing saved (the rename neither); C still version 1, `domestic`; the simulation gives the same error |
| T54 | C by a person | An agent runs `customer.update` C renaming it with `vatTreatment` `domestic` / leaving it out; a person runs `customer.update` C to `non-eu` | Version 2 renamed, `domestic` / version 3 renamed, `domestic` / version 4 `non-eu` (a person changes it directly) |
| T55 | C by a person (v1 `domestic`), renamed (v2), set to `non-eu` by a person (v3) | An agent runs `customer.restore-version` 1; an agent runs `customer.restore-version` 3 after a rename (v4); a person runs `customer.restore-version` 1 | `customer.vat-treatment-needs-person` (`version`, suggesting `customer.propose-vat-treatment`), nothing saved; accepted (the treatment stays `non-eu`); accepted, `domestic` again |
| T56 | C stored before `vat-from-item` (no treatment) | An agent runs `customer.update` C with `domestic` | `customer.vat-treatment-needs-person` (`vatTreatment`): setting a first treatment is a change too |

## 2. Propose, accept, reject

| # | Given | When | Then |
| --- | --- | --- | --- |
| T57 | C by a person (v1 `domestic`) | An agent runs `customer.propose-vat-treatment` C `non-eu` | Version 2: `vatTreatment` `domestic`, `pendingVatTreatment` `non-eu`; V1 with its categories left out still posts at STANDARD 24% with `taxDefault` (SERVICES, STANDARD, domestic): a proposal is never used |
| T58 | C with `non-eu` pending (v2) | A person runs `customer.accept-vat-treatment` C (expected version 2) | Version 3: `non-eu` in effect, nothing pending; a GOODS line of 1000.00 without a category now posts EXPORT 0% (tax 0.00) with `taxDefault` (GOODS, STANDARD, non-eu) |
| T59 | C with `non-eu` pending (v2) | An agent (also on a person's behalf), a plugin or the system runs `customer.accept-vat-treatment` C (expected version 2); an agent's plan of propose + accept on C with nothing pending | `customer.vat-treatment-needs-person` (no field, rule `person-required`); nothing saved; the plan is refused as a whole (nothing pending afterwards either); the simulation gives the same error |
| T60 | C (v1, nothing pending) | `customer.accept-vat-treatment` C / `customer.reject-vat-treatment` C | `customer.no-pending-vat-treatment` (`customerId`) both |
| T61 | C by a person: `non-eu` proposed (v2), rejected (v3), `non-eu` proposed again (v4) | A person accepts with expected version 2 | `customer.version-conflict` (`expectedVersion`): a person accepts exactly the proposal they looked at; then with 4 → `non-eu` |
| T62 | C by a person with `non-eu` pending (v2) | An agent / a person runs `customer.reject-vat-treatment` C | Version 3: nothing pending, `domestic` in effect (anyone may reject) |
| T63 | N by a person (v1 `eu`) | `customer.propose-vat-treatment` N `eu` (= in effect); then `non-eu` (v2); `non-eu` again; `domestic` | Accepted, nothing saved; v2; accepted, nothing saved; `customer.vat-treatment-proposal-pending` (`customerId`, suggesting `customer.reject-vat-treatment`) |
| T64 | C by a person | `customer.propose-vat-treatment` C with treatment null / `eu` (C's VAT number is `EE100000001`) / for an unknown customer / with a stale `expectedVersion` | `customer.vat-treatment-required` (`vatTreatment`) / `localization.ee.eu-party-estonian-vat-number` (`vatTreatment`) / `customer.not-found` (`customerId`) / `customer.version-conflict` (`expectedVersion`); nothing saved |
| T65 | Customer Q (FOREIGN, no VAT number, `non-eu`) by a person | An agent proposes `eu`; then (after a person adds VAT no `SE556677889901`) proposes `eu`; a person clears the VAT number; a person accepts | `customer.vat-number-required` (`vatNumber`); v3 `eu` pending; v4 without a VAT number; `customer.vat-number-required` (no field) on accept, nothing saved: accept checks again |
| T66 | N by a person (v1 `eu`), an agent's `non-eu` proposal (v2) | A person runs `customer.update` N to `domestic`; then a person restores version 1 | Version 3 `domestic` with `non-eu` still pending; version 4 `eu` with `non-eu` still pending: neither drops nor brings back a proposal (decision 8) |
| T67 | — | T50–T66 for vendors: `vendor.create/update/restore-version`, `vendor.propose-vat-treatment`, `vendor.accept-vat-treatment`, `vendor.reject-vat-treatment` | The same with the `vendor.*` codes; an agent-created vendor's purchase line without a category (product group GOODS) is refused `vendor.vat-treatment-required`; bank accounts are untouched by every treatment command |

## 3. Retries, simulate, PostgreSQL, surface

| # | Given | When | Then |
| --- | --- | --- | --- |
| T68 | Each of: an agent's create (proposal), propose, a person's accept, reject | The same command id again (same plan, and alone in a new plan) | The stored result as a duplicate; no new version, audit row or log entry; an accept retry is not refused as "nothing pending" (it was this command that cleared it) |
| T69 | PostgreSQL (Testcontainers) | T51, T53, T57–T59 on the PostgreSQL kernel; then the same commands on the in-memory kernel | The same results and states (`pendingVatTreatment` stored and read back); a stored state without `pendingVatTreatment` reads as nothing pending |
| T70 | PostgreSQL; C with a proposal pending | A person's accept and an agent's reject of C at the same time | Exactly one commits; the other is refused (`customer.no-pending-vat-treatment` or `customer.version-conflict`, or reruns into one); the final state is the winner's |
| T71 | The modules | Build the catalog; generate contracts | `customer.propose-vat-treatment`, `customer.accept-vat-treatment`, `customer.reject-vat-treatment` and the three `vendor.*` ones are commands with en/et labels, scopes `customer.write` / `vendor.write`; `vatTreatment` is required on propose; the customer and vendor records offer accept and reject |
| T72 | The host with identity; customer C by a person | Claude over MCP (the accountant's agent) calls `customer_update` C with `non-eu`; then `customer_propose_vat_treatment` `non-eu`; the accountant signed in to the web app posts `customer.accept-vat-treatment` | Refused `customer.vat-treatment-needs-person`, nothing saved; committed, pending `non-eu`; committed, `non-eu` in effect: the actor kind comes from the token, never the payload |
| T73 | The dev server with the demo seed | Start | The demo parties are created and caught up by a person (`admin@dev`), so the demo customers and Kontoritarbed OÜ are `domestic` and Cloudware Ltd `eu` in effect (`vat-from-item` T43 holds on the dev server) |

## Invariants (property-tested)

- **Only a person changes the treatment in effect.** For random sequences of `create`, `update` (with and without a
  treatment, with and without a rename), `restore-version`, `propose`, `accept` (current or random expected version)
  and `reject`, each by a random actor (person, agent on a person's behalf, plugin, system): every saved version whose
  treatment in effect differs from the version before (or version 1 with a treatment) was saved by a person's command;
  if that command was an accept, the new treatment is exactly the pending proposal of the version before and nothing
  is pending after it. The same for vendors.
- **Simulate equals commit** for every step of those sequences (same records and errors), and a simulation changes
  nothing.
- **A proposal is never used.** In those sequences, a line without a category for the party is defaulted from the
  treatment in effect only, and refused when there is none.

## Not in this change

- The four-eyes rule (a second person, step-up sign-in, a callback): treatments use one person, as bank accounts did
  before #215; when the policy engine (#32) lands it can require more for `eu` / `non-eu`.
- An agent that proposes the treatment from the party's country and VIES (`vat-from-item` "Not in this change").
- A web form for proposing (persons change the treatment directly with update; proposing is for agents).

## Open questions (decided here for building; Villem may change them)

1. **An agent creating a party with a treatment** (the brief asks: a proposal, or allowed?). (a) **A proposal**
   (chosen): version 1 has no treatment in effect and the stated one pending. Why: if create were allowed, an agent
   could bypass the rule by creating a second record for the same business with `eu` instead of changing the first;
   a new party's treatment affects every future line exactly as a change does; it matches bank accounts, where even a
   new vendor's first IBAN is only pending (P11); and "no treatment" is already a safe state (`vat-from-item` decision
   11 refuses defaulted lines instead of guessing), so nothing is posted with a treatment no person chose. (b) Allowed
   (a new party has no history to change): rejected for the bypass. (c) Refused: an agent could not create parties at
   all (the treatment is required on create), which blocks e-invoice intake. Cost of (a): an agent-created party's
   lines must name their category until a person accepts; the record's Accept action is one click.
2. **A person's update while a proposal is pending** (decision 8): (a) the proposal stays (chosen): nothing is
   decided silently, the record still shows it, and accepting it later needs the then-current version; (b) a
   person's update that sets a treatment drops the proposal (fewer stale proposals, but a rejection without a reject
   command in the history).
3. **Proposal replaced or refused** (decision 5): (a) one at a time, a different one refused suggesting reject
   (chosen, as bank accounts P15); (b) the newest proposal replaces the pending one (simpler for agents, but an agent
   could swap the proposal under a person who is about to accept; the expected version would catch it).
4. **Error field on accept**: the accept command has no treatment or VAT number member, so the person-required and
   re-check errors on accept carry no field (decision 6), with the same codes and rules as on update.
5. **The system actor**: treated like an agent (decision 1). Seeds that stand for a person run as one (decision 11);
   in-process tests use `TestContexts.Default` (a person).
