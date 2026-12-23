# Policy conditions over order totals: derived policy facts (#566)

**Goal.** A company can write the rule "a purchase order (or a sales order) over 10,000 EUR needs approval", and it
holds for submitted orders and for the orders that a planning acceptance creates as follow-ups (#562). Today it cannot
be written:
- `purchase.create-order` and `sales.create-order` have no top-level total; the total exists only once the handler has
  priced and rounded the lines, after the price defaulter (price-rules.md, #549) may have filled a price in;
- conditions over list elements (`payload.lines`) are `dyn` and not type-checked, and comprehensions are refused
  (policy-engine decision 3), so a condition cannot add the lines up.

This spec adds a generic kernel hook, **derived policy facts**: a module declares, per command, a typed record of facts
computed by a pure function from the **decided command** (after defaulters) and its reads. Conditions read them as
`derived.<name>`, type-checked when the policy is saved. Orders declares order totals on six commands. A limit is held by a rule on the create command plus one on the
change command (decision 10).

**Status.** Draft by the orchestrator's spec agent, 5 Dec 2026, for Villem's approval. The decisions are the
orchestrator's under Villem's delegation (5 Nov), logged on #194 with this spec's PR. Revised the same day after the
spec review: blocker B1, majors M1–M4 and minors 1–13 are resolved in the text (*Review rulings*). Ids `POT`.

**Issue.** #566, found while writing the spec for #562. It builds on `slice-4/policy-engine.md`,
`reactor-follow-up-policy.md` (#562), `orders.md` (decision 10 already promised "derived policy facts, `order.netTotal`
on `purchase.issue-order`"), `price-rules.md` and `rule-bindings.md` (#549). Amendments are listed in *Changes to other
specs*.

**Design doc.** *Policies, audit and explainability*, *Policy model*: "conditions in CEL, type-checked against the
command's generated JSON Schema when the policy is saved". Its example `payload.maxPriceVariancePct > 2.0` on
`purchase.post-invoice` already assumes a fact the command does not carry. This spec puts such facts under
`derived.`, not `payload.` (decision 2). That rewrites the design doc's example; Villem approved it on 5 Dec 2026
(review minor 10), and the design doc now reads `derived.maxPriceVariancePct > 2.0`, with one sentence added to
*Policy model*: "A module may declare derived facts of a
command (such as an order's net total), computed from the command as it will run; conditions read them as
`derived.<name>`."

Country-neutral: nothing here names a country, a tax or an authority. Currencies are ISO codes read from Finance.

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command · **Then** events, records or a
typed error (`code`, field, rule, args). Every scenario is also simulated: the simulation returns the same decision and
steps and writes nothing (design rule 3).

## Terms

- **Decided command**: a step's command after its defaulters and `[ClockDate]` (reactor-follow-up-policy *Terms*). It
  is what the step ran and what its audit record stores.
- **Facts**: one instance of a module's facts record for one decided command, e.g. `{ netTotal: 10008.00, currency:
  "EUR", netTotalBase: 10008.00, baseCurrency: "EUR" }`.
- **Facts rule**: a policy rule whose condition reads the variable `derived` (at any position in the expression).
- **Wanted command**: a judged command whose contract name a facts rule names exactly, where the rule's actor kind is
  the plan actor's kind and its `actorId` is empty or the actor's id.

## Decisions

1. **[orchestrator] Facts come from a generic, typed kernel hook, not from a field hard-coded in the policy engine.**
   - `IModuleBuilder.PolicyFacts<TCommand, TFacts>(IPolicyFacts<TCommand, TFacts> facts)`, where
     `IPolicyFacts.Derive(TCommand decided, IReadContext reads) → TFacts`. Any module may declare facts on any command,
     as with validators and contributors (a localization could add a gross total, a budget module a budget-rate total).
   - `TFacts` is a `sealed record` with a `[ContractName]` and an en and et `[Label]` on every member. Its members are
     scalars only: `decimal` (marked `[Money]` when it is an amount), `int`, `bool`, `DateOnly`, `string`, and their
     nullable forms. No list, no nested object, no `double`. A `string` fact must be a code: it carries `[Reference]` to
     a code read (as `currency` does) or `[Option]` values, never free text (review minor 9). A `[Money]` member names its
     currency member (`[Money("currency")]`). The catalog refuses anything else (`ModuleCatalogException`), so every
     fact is type-checked.
   - Member names are unique per command across every facts declaration on it; the catalog refuses a clash. A fact may
     share a name with a command member (`currency` does): `derived.` and `payload.` are separate namespaces (decision
     2), so a command that later gains a member of the same name changes no saved rule (review B1).
   - **Pure.** `Derive` has no I/O, no clock and no randomness (design rule 2). It reads only through `reads`
     (`Get`, `Use`, `Provide`), and every read enters the step's read set, absent streams at version 0.
   - **One contract.** The facts records are generated into the contracts (`contracts/`, a JSON Schema per record) and
     into `docs/system/reference` (a *Policy facts* page: per command, each fact with its type and labels), so the rule
     editor, MCP and the docs read one definition (design rule 5).
   - **No personal data.** Facts are stored in the clear in `approval.requested` (decision 8). A facts record holds no
     sealed member and no free text (strings are codes, above), and an architecture test checks every registered facts
     type for both and that none appears in the personal-data inventory. Order totals hold amounts and currency codes
     only.
   - **Same hook for partner code.** A Wasm plugin will declare facts through the same hook when the Extism runtime
     lands (design rule 6). Not in this spec.

2. **[orchestrator] Conditions read facts as `derived.<name>`.** `PolicyConditions` declares, for the command a rule
   names, one CEL variable `derived.<member>` per fact, typed exactly as payload members are (policy-engine decision
   3): `decimal` as `double`, `int` as `int`, `DateOnly` and `string` as `string`, `bool` as `bool`, nullable members as
   CEL wrapper types.
   - **Type-checked at save.** An unknown fact, a type mismatch, or `derived` on a command with no facts is refused
     `policy.condition-invalid` on `rules[i].condition`, as an unknown payload member is today. A condition still needs
     an exact command (`policy.condition-needs-command`).
   - **Why not `payload.`.** `payload` stays the command as submitted (as reactor output for a follow-up,
     reactor-follow-up-policy decision 3). Facts are about the decided command. A separate name keeps the two apart, and
     a command that later gains a member called `netTotal` cannot change what a saved rule means.
   - The cost limits of policy-engine decision 3 apply unchanged (each `derived.x` is one node).
   - Implementation note: the compiled-condition cache key includes the command's declared facts types, since
     declarations depend on the catalog and tests build several catalogs in one process (review minor 5).

3. **[orchestrator] When facts are computed: after the step's handler accepted it, only for wanted commands.**
   - `PlanPolicy.Apply` looks the policy record up on the plan's state view before deciding, and hands
     `PlanRunner.Decide` the wanted command names. This is the same record on the same view that Apply already reads
     after deciding (reactor-follow-up-policy FPE10). Nothing new is recorded: the record's version read is recorded
     as today, only when a record exists.
   - In `Decide`, after a wanted command's step **succeeded** and passed every per-step check (defaulters, validators,
     handler, contributors, the add-only, personal-data and list-index checks), its facts are derived from the step's
     decided command, on the overlay as its handler saw it, **before the step's own events are folded**: earlier steps
     of the plan count, the step itself does not, so `previousNetTotal` and the order read by issue and release are the
     order before the step. The reads join that step's read set. The facts go on the step's `Lineage` entry
     (internal, init-only `Facts`; not on `ExecutionResult` or the wire).
   - **Not wanted, not computed.** Without a policy record, or with no facts rule for the actor that names the command,
     no facts are derived and nothing more is read. The outcome is byte for byte today's (POT15, POT-P2).
   - **A command without facts.** A step that was refused, and a submitted command the plan did not reach (FPE8), have
     no facts. For such a command a facts rule is **not a candidate** (as a rule whose condition is false), so a less
     specific rule may apply. The plan is refused by its own step anyway, so nothing commits; only the `Policy` shown
     with that refusal can differ (POT9).
   - **A derivation that throws** refuses the step `kernel.policy-facts-failed` (rule `policy-facts-derivable`, args
     `command`, `facts` = the facts record's contract name). Nothing of the plan is written. A rule slot asked inside
     `Derive` refuses as it does inside a handler: `RuleRefusedException` and `MissingProviderException` become that
     step's refusal (`kernel.rule-*`, `kernel.no-provider`), as `PlanRunner` does for reactors.
     `StreamNotLoadedException` and `OperationCanceledException` escape, as rule-bindings decision 11 says.
     So do the other faults of the platform (#1049): a database that fails or does not answer in time, and a lost key.
     The figures are not at fault, so the fault is retried and reported as when a handler meets it.
   - **A null fact is not a failure of the hook.** `Derive` returns null for a fact it cannot know (decision 5). A
     condition that orders it (`>`, `<`, …) or calls a function on it then fails at evaluation and **denies** (`policy.condition-failed`, policy-engine
     decision 3), unless the rule tests for null itself (`derived.netTotalBase == null || derived.netTotalBase >
     10000.0` sends an unknown total to approval).

4. **[orchestrator] Not a decision rule (#549, ADR 0041).** The facts are arithmetic over the order (the sum of the line
   amounts the order itself stores, and its conversion at the order's own valuation rate), not a choice a business
   makes differently. The business decision, "over how much, for whom, at which level", is the company's policy record,
   which the company already writes and replaces. A company that wants another measure has two routes without a slot:
   a per-currency condition on `derived.netTotal` and `derived.currency`, or a module that declares further facts on
   the command (decision 1). Outside apps need no new command: they submit orders through the existing commands, which
   are judged the same way. So no slot and no binding is added.

5. **[orchestrator] Currency: both the order-currency total and a base-currency total, at the order date's rate.**
   Orders' facts carry `netTotal` and `currency` (the order's, the base currency when the order leaves it out) and
   `netTotalBase` and `baseCurrency` (the company's base currency).
   - **Why both.** A limit stated in one currency must not be escaped by ordering in another: "over 10,000 EUR" written
     on `netTotal` alone would let a USD order of 50,000 run. `netTotalBase` closes that by default. A company that
     wants per-currency limits writes `derived.currency == 'USD' && derived.netTotal > 11000.0`.
   - **Rate and date.** `netTotalBase = OrderRules.Round(netTotal × rate, base decimals)` (`MidpointRounding.AwayFromZero`), where the rate is Finance's
     `ExchangeRates.Lookup(company, currency, orderDate)`: the last rate valid on or before the **order date** of the
     decided order (the change's `orderDate` when it gives one, otherwise the stored one). It is the same rate and date
     the purchase price default converts with (orders.md *Purchase orders*), so the order is valued once, consistently,
     and the same command on the same state always gives the same figure. The total is converted, not each line.
     The base currency gives rate 1 and reads nothing more than the company record.
   - **No usable rate** (no rate on or before the order date, or Finance's `currency.rate-outdated`): `netTotalBase` is
     null, the order itself is not refused (a purchase order with explicit prices needs no rate today), and a rule
     comparing `netTotalBase` denies (decision 3). Fail closed: an unknown amount is never treated as small.
   - The read is a value read of the one rate row the date picks (as `ExchangeRates.Lookup` does), so a rate added
     for another date does not conflict the plan.

6. **[orchestrator] Net, not gross.** All order facts are net of VAT. The order holds no VAT (orders.md *Amounts*:
   "The invoice computes it"); a purchase order's tax treatment is decided by the vendor's invoice, and a sales order's
   tax point and rate by its shipment and invoice dates (orders decision 1). A gross figure would be a guess, and tax
   belongs to localizations (design rule 8). A localization may declare a gross estimate as its own fact later
   (decision 1).

7. **[orchestrator] Change commands: the new total, with the change beside it.** `purchase.change-order` and
   `sales.change-order` carry the order as it will stand after the change, plus the change:
   - `netTotal`, `currency`, `netTotalBase`, `baseCurrency` of the new version;
   - `previousNetTotal` and `previousCurrency`: the stored order's net total before the change and its currency;
   - `netTotalChange`: `netTotal − previousNetTotal` when the currency is unchanged; when the change switches the
     currency (allowed only before any receipt or shipment), the whole new `netTotal` (the change is then a new
     commitment in a new currency, and the conservative reading counts all of it). Never null.

   **Why the new total is primary.** An approval limit is about the size of the commitment. A rule on the change alone
   lets an order grow past the limit in small steps. A company that also wants "only when it grows" writes
   `derived.netTotalBase > 10000.0 && derived.netTotalChange > 0.0`.

8. **[orchestrator] Approvals store the facts and refuse when they changed.** The approver sees the total and approves
   that total.
   - `approval.requested` gains **`facts`**: one entry per judged command whose facts were derived while the proposal
     was decided (submitted commands and follow-ups), in step order: `PolicyFactsEntry(Guid CommandId, string Command,
     string Facts, JsonElement Values)` (`Facts` is the facts record's contract name). It is **always present** on an
     approval stored after this change, `[]` when there are none. `ApprovalState` gains `Facts` (null only for an
     approval stored before), and the approval's read shows them.
   - **On `approval.approve`**, each approval-run step whose command id has a stored entry has its facts derived again
     after it succeeds, on today's state, and compared with the stored values (canonical JSON, `KernelJson.Canonical`).
     On any difference the `approval.approve` step is refused **`approval.facts-changed`** (field `approvalId`, rule
     `approved-facts-unchanged`, args `command`, `fact` = the first differing member in declaration order). Nothing is
     committed, and the approval stays pending, as with `approval.follow-ups-changed`. The approver rejects it and the
     requester makes a new plan.
   - **Order of checks.** A follow-up is first compared as decided (reactor-follow-up-policy decision 8, before its
     hooks); its facts are compared after it ran. So a changed price is `approval.follow-ups-changed`, and for an
     explicitly priced order a changed rate alone (the decided command is the same) is `approval.facts-changed`. When
     the price was defaulted in a foreign currency, a new rate changes the default (the built-in purchase rule converts
     at the order date's rate), so it shows as `approval.follow-ups-changed` first.
   - **This closes the total part of price-rules' known limit.** A submitted order held for approval runs its
     defaulters again when approved; a line without a price can be repriced. When a facts rule held it, a repriced total
     is now refused instead of committed unseen (POT31). Other repriced details of a submitted command remain as
     price-rules *Known limits* describes.
   - **A stored entry that cannot be derived now fails closed (review M4).** When the stored entry's facts record is no
     longer declared on the command (the declaration or its module was removed), or the re-derived record has another
     contract name or another member set (an upgrade changed the schema), the approve step is refused
     `approval.facts-changed` with `fact` = the first missing or extra member (or the record's contract name when none
     is declared). An upgrade that changes a facts schema therefore makes pending approvals that store it refuse; they
     are rejected and requested again (POT58).
   - An approval stored before this change (no `facts` member) is not compared. An approval caused by a rule without
     `derived` stores `[]` unless a facts rule also made some command wanted, and then compares only those.
   - Approval-run steps are still not judged against the policy again (policy-engine decision 8).

9. **[orchestrator] Follow-ups: facts come from the decided follow-up.** For a sync-reactor follow-up, `payload` is the
   reactor output (reactor-follow-up-policy decision 3, unchanged, FP8b stays), and `derived` is computed from the
   decided follow-up, after its defaulters. A planning acceptance's purchase order whose line price the bound
   `purchase.price` rule fills is therefore judged on the defaulted price (POT43). Its stored follow-up and its stored
   facts both guard the approval (decisions 8 here and 8 there).

10. **[orchestrator] Orders declares two facts records on six commands.**
    - `OrderTotalFacts` (`order.total-facts`): `netTotal` (decimal, `[Money("currency")]`), `currency` (string),
      `netTotalBase` (decimal?, `[Money("baseCurrency")]`), `baseCurrency` (string); both strings `[Reference]` to the
      currency read. On `purchase.create-order`, `sales.create-order`,
      `purchase.issue-order` and `sales.release-order`. On the last two the order is read from its stream (already in
      the handler's read set), as orders decision 10 planned.
    - `OrderChangeFacts` (`order.change-facts`): those four plus `previousNetTotal` (decimal,
      `[Money("previousCurrency")]`), `previousCurrency` (string) and `netTotalChange` (decimal, `[Money("currency")]`). On `purchase.change-order` and `sales.change-order`.
    - **`netTotal` equals the `netTotal` of the event the step emits** (`purchase.order-created`,
      `purchase.order-changed`, `sales.order-created`, `sales.order-changed`; for issue and release, the order's stored
      net total). It uses the same line rule as the handler: `OrderRules.Round(quantity × unitPrice, currency decimals)` per line,
      summed, item and subcontract lines alike. A property test pins the equality (POT-P1).
    - These six are the commands where an order's commitment is made or grows. Cancel, close and reopen carry no facts.
    - **A limit needs rules on create and on change (review M1).** A change keeps an issued purchase order `issued`
      (with `changedSinceIssue`) and receivable, and a released sales order released and shippable (orders.md OR14,
      OR15, OR33). So a rule on `purchase.issue-order` or `sales.release-order` alone is not an approval point: an
      agent can issue 9,000 and change it to 1,000,000. And a rule on create alone lets an agent create 1.00 and change
      it upwards, even within one plan. The rule set that holds "over 10,000 needs approval" is a create rule plus a
      change rule on `derived.netTotalBase` (POT27–POT29). Whether receipts and shipments should refuse an order
      changed since issue or release is an orders design question, logged on #194 for a follow-up issue; this spec does
      not decide it.

11. **[orchestrator] List-element conditions stay out of scope.** Type-checking `payload.lines[i].x` would need typed
    list and object declarations in CEL, and a useful condition over a list (a sum, "any line") needs comprehensions,
    which stay refused for the cost bound. The order-total use case is met by facts. A per-line need ("any line above
    5,000") is met the same way: a module declares a fact such as `maxLineAmount`. Policy-engine's *Not in this
    increment* item stays.

12. **[orchestrator] No new scope, no new command.** The change is in `IModuleBuilder` and the catalog (the hook and its
    checks), `PolicyConditions` (the `derived` variables), `PlanPolicy.Apply` (wanted names, binding facts),
    `PlanRunner.Decide` (deriving, the approval comparison), `StepLineage`, `ApprovalRequested` and `ApprovalState`,
    the contracts generator and the system docs generator, and the Orders module (two facts records, one facts class).
    No migration: `facts` is a new member, absent on events already stored.

## Givens

- **G-PAY** as in reactor-follow-up-policy (Ann, Ben persons signed in now; Bot agent `agent-1` for Ann; the system),
  extended with a test-only facts declaration on `pay-test.pay`: `PayTestFacts` (`pay-test.facts`) with `total`
  (decimal) = `amount` + the fee in record `pay-test.fee/{account}` (0 when there is none; the read of an absent record
  is recorded at version 0), and `tier` (string?) = the reference's first three characters, null without a reference.
  Deriving for account `BOOM`, or with a negative fee, throws. `pay-test.set-fee(account, fee)` saves the fee record.
- **G-ORD.** Company A, base currency EUR (2 decimals). Currency USD (2 decimals) with rate 0.90 valid from 1 Nov 2026
  (1 USD = 0.90 EUR; base value = source × rate, as orders.md receipts). Vendors V1, V2; customer C1; location MAIN;
  item W with stock W/MAIN 10 × 12.50 (average unit cost 12.50); order posting setup for W's group. Orders dated
  12 Nov 2026 unless stated.
- **Rules** are written `code (kind, command, level, condition?)`. `po-big` is
  `(agent, purchase.create-order, approval-required, derived.netTotalBase > 10000.0)`.

## Scenarios

Each scenario starts from its own givens; order numbers (PO-1, …) restart in each.

### 1. Saving rules

| Id | Given | When | Then |
| --- | --- | --- | --- |
| POT1 | — | Ann (signed in now) `policy.update` with `po-big`; with `(person, purchase.change-order, approval-required, derived.netTotalBase > 10000.0 && derived.netTotalChange > 0.0)`; with `(agent, purchase.create-order, approval-required, derived.netTotalBase == null \|\| derived.netTotalBase > 10000.0)`; with `(agent, sales.release-order, approval-required, derived.currency == 'USD' && derived.netTotal > 5000.0)` | Each saved |
| POT2 | — | Conditions on `purchase.create-order`: `derived.netTotl > 1.0`; `derived.currency > 1.0`; `derived.netTotal`; `derived.previousNetTotal > 1.0` (a change fact on a create); and `derived.total > 1.0` on `memo-test.write` (no facts) | Each `policy.condition-invalid` on `rules[0].condition`; nothing saved |
| POT3 | — | `derived.netTotal > 1.0` on `purchase.*` | `policy.condition-needs-command` on `rules[0].condition` (unchanged) |
| POT4 | The shipped catalog | Generate contracts and system docs | `order.total-facts` and `order.change-facts` schemas; the *Policy facts* reference page lists the six order commands with their facts, types and en/et labels |
| POT5 | A test module declaring facts with a `List<decimal>` member; a `string` fact without `[Reference]` or `[Option]`; two modules declaring a fact `netTotal` on the same command | Build the catalog | `ModuleCatalogException` each time |

### 2. Purchase orders

| Id | Given | When | Then |
| --- | --- | --- | --- |
| POT9 | `po-big`; Bot plan [`purchase.create-order` with unknown item X, W 1,000 × 12.50] | — | Refused `item.not-found` on the order's step. No facts derived for it, so `po-big` is not a candidate: `Policy` null (decision 3) |
| POT10 | G-ORD, `po-big` | Bot `purchase.create-order` V1: W 800 × 12.50 | Commits PO-1, net 10,000.00. `Policy` null (10,000.00 is not over) |
| POT11 | the same | Bot: W 800 × 12.51 | Not committed. `Policy` approval-required, rule `po-big`. `approval.requested` has `steps` [the order as submitted] and `facts` [(its command id, `purchase.create-order`, `order.total-facts`, {netTotal 10008.00, currency EUR, netTotalBase 10008.00, baseCurrency EUR})]. No PO number drawn |
| POT12 | the same | Bot: W 900 with no `unitPrice` | The defaulter fills 12.500000 (stock cost). Approval required, rule `po-big`; stored facts netTotal 11,250.00. The stored step is the order as submitted (no price), as today |
| POT13 | the same | Bot: currency USD, W 12,000 × 1.00; then a new plan W 11,000 × 1.00 | First: approval required, facts {netTotal 12000.00, currency USD, netTotalBase 10800.00, baseCurrency EUR}. Second: commits, `Policy` null (9,900.00 EUR) |
| POT14 | G-ORD without any USD rate on or before 12 Nov; `po-big` | Bot: USD, W 100 × 1.00 | Refused `policy.condition-failed` (rule `po-big`); nothing written, no number drawn. The same order with no policy record commits (a purchase order with explicit prices needs no rate) |
| POT14b | as POT14, rule `(agent, purchase.create-order, approval-required, derived.netTotalBase == null \|\| derived.netTotalBase > 10000.0)` | the same | Approval required; stored facts have `netTotalBase` null |
| POT14c | G-ORD, USD rate 0.90 valid from 1 Nov and 0.95 valid from 20 Nov; `po-big` | Bot: USD, order date 12 Nov, W 11,500 × 1.00 | Approval required: `netTotalBase` = 11,500.00 × 0.90 = 10,350.00, at the order date's rate, not the later 0.95 |
| POT15 | G-ORD, no policy record; then a record whose only rule is `(agent, purchase.create-order, approval-required, payload.vendorId == '<V2>')` | Bot `purchase.create-order` V1 in USD | Both commit. No facts are derived: the read set equals the read set without this change (no extra rate or company read) |
| POT16 | `(person, purchase.create-order, approval-required, derived.netTotalBase > 10000.0)` | Bot: W 900 × 12.50 | Commits, `Policy` null: no facts rule is for agents, so no facts are derived |
| POT17 | `(agent, purchase.create-order, approval-required, derived.currency == 'USD' && derived.netTotal > 5000.0)` | Bot: USD 6,000.00; EUR 6,000.00 | USD: approval required. EUR: commits |
| POT18 | `po-big`; Ann `policy.update` adds `(agent, purchase.create-order, suggest-only, derived.netTotalBase > 50000.0)` | Bot: 60,000.00; 20,000.00; 9,000.00 | Refused `policy.suggest-only`; approval required (`po-big`); commits |
| POT19 | `po-big` | Bot: W 3 × 0.333333 and W 1 × 10,000.00 | Line amounts 1.00 and 10,000.00, facts netTotal 10,001.00 = the event's `netTotal`; approval required |

### 3. Change, issue, sales

| Id | Given | When | Then |
| --- | --- | --- | --- |
| POT20 | PO-1 (V1, EUR, net 9,000.00, draft); `pc (agent, purchase.change-order, approval-required, derived.netTotalBase > 10000.0 && derived.netTotalChange > 0.0)` | Bot changes PO-1 adding a line W 120 × 12.50 | Approval required, rule `pc`; facts {netTotal 10500.00, currency EUR, netTotalBase 10500.00, baseCurrency EUR, previousNetTotal 9000.00, previousCurrency EUR, netTotalChange 1500.00} |
| POT21 | PO-2 (EUR, net 12,000.00) and `pc` | Bot changes PO-2 to 11,000.00 | Commits (`netTotalChange` −1,000.00) |
| POT22 | PO-3 (EUR, net 4,000.00, no receipts) and `(agent, purchase.change-order, approval-required, derived.netTotalChange > 3000.0)` | Bot changes PO-3's currency to USD, lines unchanged (4,000.00 USD) | Approval required: `netTotalChange` = 4,000.00 (a currency switch counts the whole new total), `previousNetTotal` 4,000.00, `previousCurrency` EUR, `netTotalBase` 3,600.00 |
| POT23 | PO-1 issued-ready at 12,000.00 EUR, `(agent, purchase.issue-order, approval-required, derived.netTotalBase > 10000.0)` | Bot `purchase.issue-order` PO-1; then PO-4 at 9,000.00 | PO-1: approval required, facts netTotal 12,000.00 (read from the order). PO-4: issued |
| POT24 | `(agent, sales.create-order, approval-required, derived.netTotalBase > 10000.0)` | Bot `sales.create-order` C1: W 8 × 1,300.00 (10,400.00); then W 8 × 1,250.00 | First: approval required. Second: commits |
| POT25 | the same rule | Bot `sales.create-order` C1, W 9,000.00 net with a tax category whose rate would make it 11,160.00 gross | Commits: facts are net (decision 6) |
| POT26 | `(agent, sales.release-order, approval-required, derived.netTotalBase > 10000.0)`; SO-1 10,400.00 | Bot `sales.release-order` SO-1 | Approval required, facts from the stored order |
| POT26b | G-ORD with no USD rate on or before 12 Nov; `(agent, sales.create-order, approval-required, derived.netTotalBase > 10000.0)` | Bot `sales.create-order` C1 in USD, W 1 × 100.00 | Refused `policy.condition-failed`; nothing written (fail closed, as POT14) |
| POT27 | only `po-big` | Bot plan [`purchase.create-order` W 1 × 1.00 (PO-1), `purchase.change-order` PO-1 to W 1,600 × 12.50] | Commits: 20,000.00 with no approval. Pins the limit of a create-only rule (decision 10) |
| POT28 | `po-big` and `pc-big (agent, purchase.change-order, approval-required, derived.netTotalBase > 10000.0)` | the same plan | Approval required, rule `pc-big`; `facts` holds the create (1.00) and the change (20,000.00) |
| POT29 | only `(agent, purchase.issue-order, approval-required, derived.netTotalBase > 10000.0)`; PO-1 draft 9,000.00 | Bot issues PO-1; changes it to 20,000.00; posts a receipt of it | All three commit. Documents why issue alone is not an approval point (decision 10) |

### 4. Approving

| Id | Given | When | Then |
| --- | --- | --- | --- |
| POT30 | POT11 | Ben `approval.approve` | `approval.approved`, then the order with its original id: PO-1 drawn, net 10,008.00. Audit decision (`po-big`, `RequireApproval`, approver Ben) |
| POT31 | POT12 (price left out, defaulted 12.50, facts 11,250.00); then a stock receipt W 10 × 14.50 into MAIN (average 13.50) | Ben approves | Refused `approval.facts-changed` (field `approvalId`, rule `approved-facts-unchanged`, args `command` purchase.create-order, `fact` netTotal). Still pending; no number drawn. Without this change it would have committed at 12,150.00 unseen |
| POT32 | POT13's first approval; then Ann `currency.set-exchange-rate` USD 0.92 valid from 12 Nov | Ben approves | Refused `approval.facts-changed` (`fact` netTotalBase) |
| POT33 | POT13's first approval; then Ann sets USD 0.95 valid from 20 Nov | Ben approves | Commits: the rate on the order date is unchanged, so the facts are equal |
| POT34 | An `approval.requested` stored before this change (no `facts` member) for Bot's order | Ben approves | Commits without comparing facts |
| POT35 | `(agent, purchase.create-order, approval-required)` (no `derived`) | Bot: W 900 with no price; approval stored; then the stock cost changes; Ben approves | The approval stores `facts` `[]`. Commits at the new default price, unchanged from today (price-rules *Known limits*) |
| POT36 | POT11; and separately POT12 followed by POT31's receipt | Simulate Ben's approval of each | POT11: the order and preview PO-1. POT12 after the receipt: `approval.facts-changed`. Nothing written |
| POT37 | POT11; and POT13's first approval followed by a new USD rate valid on 12 Nov | Bot retries the same plan | The same approval id, still pending, one `approval.requested`; nothing about facts is stored again (the retry returns the stored decision, policy-engine decision 10) |

### 5. Follow-ups from a planning acceptance

These land with or after #560 (planning P3) and price-rules (#572). They use price-rules' **G-PRICE** and
**G-TOY-PRICE** (W/MAIN average 12.70, so `toy.markup` answers 13.970000) and planning's sourcing records for V1 and
V2, in place of G-ORD's stock.

| Id | Given | When | Then |
| --- | --- | --- | --- |
| POT41 | `pb (person, purchase.create-order, approval-required, derived.netTotalBase > 10000.0)`; a saved proposal set with purchase proposals for V1 (12,000.00 EUR at sourcing prices) and V2 (3,000.00 EUR) | Ann `planning.accept-proposals` | Approval required, rule `pb`, `followUp` = (`purchase.create-order`, V1's order's derived id, `planning.accept-proposals`). `followUps` [both orders, as decided]; `facts` [V1's order {netTotal 12000.00, …}, V2's order {netTotal 3000.00, …}] in step order. Nothing created |
| POT42 | `pb`; a set with only V2's proposal | Ann accepts | Commits; `Policy` null |
| POT43 | `pb`; `purchase.price` bound to `toy.markup` (price-rules G-TOY-PRICE); a set whose V1 proposal is saved without a price (`priceDefaulted`), W 1,000 | Ann accepts | The follow-up's reactor output has no price; its decided command has 13.970000 from `toy.markup`, so facts netTotal 13,970.00: approval required, rule `pb`. A condition on `payload.lines` would still see the reactor output (FP8b) |
| POT44 | POT43; then (i) a stock receipt that changes `toy.markup`'s answer; (ii) instead, a set whose V1 proposal is in USD with an explicit sourcing price (not `priceDefaulted`), accepted under `pb`, and then Ann sets a new USD rate valid on the order date | Ben approves | (i) `approval.follow-ups-changed` (`changed`, `command` purchase.create-order), as price-rules PR35. (ii) the decided follow-up is unchanged, so its comparison passes, and the approval is refused `approval.facts-changed` (`fact` netTotalBase) |
| POT45 | POT41 | Ben approves | The set is accepted and both orders are created with the stored ids; facts equal; audit approver Ben |

### 6. The kernel hook (test module)

| Id | Given | When | Then |
| --- | --- | --- | --- |
| POT50 | G-PAY; `fee-big (agent, pay-test.pay, approval-required, derived.total > 100.0)`; fee on A 5.00 | Bot `pay-test.pay` A 96.00; then A 95.00 | First: approval required (`total` 101.00); stored facts `pay-test.facts` {total 101.00, tier null}. Second: commits. Both read sets contain `pay-test.fee/A` |
| POT51 | `fee-big`; no fee record on B | Bot pays B 50.00 | Commits; the read set has `pay-test.fee/B` at version 0 |
| POT52 | `fee-big` | Bot plan [`pay-test.set-fee` A 60.00, `pay-test.pay` A 50.00] | Approval required: the facts see the fee the first step set (110.00) |
| POT53 | `fee-big` | Bot pays `BOOM` 1.00 | Refused `kernel.policy-facts-failed` (rule `policy-facts-derivable`, args `command` pay-test.pay, `facts` pay-test.facts); nothing written |
| POT54 | `(agent, pay-test.pay, approval-required, derived.tier.startsWith('INV'))` | Bot pays A without a reference; then with `INV-1` | First: refused `policy.condition-failed` (null compared). Second: approval required |
| POT55 | `fee-big`, PostgreSQL | Ann sets A's fee from 5.00 to 1.00 between phase 1 and phase 2 of Bot's 96.00 payment | Decided again (the fee read is in the step's read set): commits at `total` 97.00, `Policy` null |
| POT56 | `fee-big`; Bot (for Ann) `pay-test.batch` [A 96.00] (follow-up payment, G-PAY) | — | Approval required, `followUp` names A's payment; `facts` holds the follow-up's entry with its derived id |
| POT58 | `fee-big`; Bot's 96.00 payment waits for approval with stored facts; then the test kernel is rebuilt without the `pay-test.pay` facts declaration | Ben approves | Refused `approval.facts-changed` (`fact` pay-test.facts); still pending, nothing paid |
| POT59 | `fee-big`; Bot's payment to A waits; then Ann sets A's fee to −1.00 | Ben approves | Refused `kernel.policy-facts-failed` on the payment's step; the approval stays pending |
| POT60 | `fee-big`, Bot's plan with an unvouched provenance claiming source `email` | Bot pays A 96.00 | Approval required: facts are bound in both passes (with and without claims, PlanPolicy), and the stricter holds |
| POT61 | `(plugin, pay-test.pay, approval-required, derived.total > 100.0)` | Plug pays A 96.00 (fee 5.00) | Approval required; facts are derived for the plugin actor |
| POT62 | Two pending approvals P1 and P2 of Bot's payments to A (96.00) and B (101.00), each with stored facts; then Ann changes B's fee | Ben submits [`approval.approve` P1, `approval.approve` P2] | Refused `approval.facts-changed` on the second approve step (compared per approval); both stay pending; nothing paid |
| POT57 | each of POT11, POT13, POT14, POT20, POT41, POT50, POT53 | simulate | The same `Policy`, steps, stored facts or refusal; nothing written |

## Error codes

| Code | Field | Rule | Args | Suggests | New? |
| --- | --- | --- | --- | --- | --- |
| `approval.facts-changed` | `approvalId` | `approved-facts-unchanged` | `command`, `fact` | `approval.reject` | New |
| `kernel.policy-facts-failed` | — | `policy-facts-derivable` | `command`, `facts` | — | New |
| `policy.condition-invalid` | `rules[i].condition` | — | — | — | Unchanged; now also for unknown or mistyped `derived.` facts |
| `policy.condition-failed` | — | the rule's code | (`followUpOf`) | — | Unchanged; now also when a compared fact is null |

## Labels

| Member | en | et |
| --- | --- | --- |
| `order.total-facts` | Order totals | Tellimuse summad |
| `order.change-facts` | Order change totals | Tellimuse muudatuse summad |
| `netTotal` | Net total | Netosumma |
| `currency` | Currency | Valuuta |
| `netTotalBase` | Net total in base currency | Netosumma põhivaluutas |
| `baseCurrency` | Base currency | Põhivaluuta |
| `previousNetTotal` | Net total before the change | Netosumma enne muudatust |
| `previousCurrency` | Currency before the change | Valuuta enne muudatust |
| `netTotalChange` | Change in net total | Netosumma muutus |
| `approval.facts-changed` | The figures this approval was asked for have changed: {fact} of {command} is no longer what you saw. Reject this approval and ask for a new one. | Selle kinnitamise aluseks olnud näitajad on muutunud: käsu {command} {fact} ei ole enam see, mida nägid. Lükka kinnitamine tagasi ja küsi uus. |
| `kernel.policy-facts-failed` | The policy figures of {command} could not be computed ({facts}). Nothing was saved. | Käsu {command} poliitika näitajaid ei õnnestunud arvutada ({facts}). Midagi ei salvestatud. |

## What simulate shows

- The same `Policy` as execute, computed on the same facts.
- For an approval-required plan, the same `Policy` outcome; the approval it would store is not exposed by simulate (POTE1).
- For `approval.approve`, the run as it would be now, or `approval.facts-changed` / `approval.follow-ups-changed`.
- The same refusals: `kernel.policy-facts-failed`, `policy.condition-failed`.

## Invariants (property tests)

| Id | Property |
| --- | --- |
| POT-P1 | **Facts equal the order.** For random purchase and sales orders, changes, issues and releases (random quantities to 6 decimals, prices, explicit or defaulted, currencies with and without rates), `netTotal` equals the emitted event's (or the stored order's) net total, `netTotalBase` equals `OrderRules.Round(netTotal × rate on the order date, base decimals)` or null without a usable rate, and `netTotalChange` follows decision 7 |
| POT-P2 | **No facts rule, no change.** When no rule of the policy is a facts rule for the actor naming a command of the plan, the outcome (steps, events, read sets, `Policy`) equals the outcome without this change |
| POT-P3 | **Simulate equals commit**, facts and stored `facts` included, on both kernels |
| POT-P4 | **An approval commits only the facts it showed.** For random approvals with stored facts and random state changes (stock, rates, price bindings), an approval commits only when every re-derived fact equals the stored one; otherwise it is refused and nothing commits |
| POT-P5 | **Deterministic.** The same plan on the same state gives the same facts, `Policy` and approval id; replaying the log rebuilds identical approval state, `facts` included |
| POT-P6 | **No order escapes a base-currency limit by its currency.** Under `po-big` plus `pc-big` (POT28), for random currencies, rates and sequences of create and change, no agent's create or change whose `netTotalBase` is over 10,000.00 or unknown commits without an approval |

POT-P3 and POT-P4 run on both kernels, PostgreSQL with fewer iterations.

## Changes to other specs

- **slice-4/policy-engine.md.**
  - Decision 3 gains the variables `derived.<fact>` for a command with declared facts (this spec, decisions 1–3), typed
    and checked like payload members.
  - Decision 8 gains the facts comparison (`approval.facts-changed`, decision 8 here).
  - *Not in this increment*, "Conditions inside list elements": unchanged, with a pointer to facts (decision 11).
- **reactor-follow-up-policy.md.**
  - Decision 3: `payload` stays the reactor output; `derived` comes from the decided follow-up (decision 9 here).
  - Decision 4 / FPE10: Apply also looks the policy record up before deciding, on the same state view, to know the
    wanted commands. "Byte for byte today's, the same read set" now holds when no facts rule applies (POT-P2); with
    one, the wanted steps' read sets gain their facts reads (the company record and the rate row).
  - Decision 7: `approval.requested` gains `facts`. Decision 8 gains the facts comparison after each run step.
  - *Not covered*, "A condition over an order's total": done by this spec.
- **orders.md** decision 10: `order.netTotal` on `purchase.issue-order` is delivered as `derived.netTotal` (and on the
  five other commands of decision 10 here). `invoice.maxPriceVariancePct` on `purchase.post-invoice`, and so OR64's
  conditional policy, still wait; they can now be built as facts on that command.
- **price-rules.md** *Known limits*, "A submitted order held for approval is repriced at approval": when a facts rule
  held it, a changed total is refused `approval.facts-changed` (POT31).
- **Design doc**, *Policy model*: the example condition reads `derived.maxPriceVariancePct`, and one sentence on
  derived facts (see *Design doc* above).
- **docs/system/components/Kernel.md** (*Policies and approvals*) and **Orders.md** (policy facts);
  **docs/system/reference** regenerated with the *Policy facts* page and the new errors.

## Review rulings (orchestrator, 5 Dec 2026)

- **B1** fixed: facts may share a name with a command member; only clashes between facts declarations are refused.
- **M1** fixed: decision 10 says a limit needs a create rule and a change rule; POT27–POT29 pin it; POT-P6 restricted.
  Whether receipts and shipments should refuse an order changed since issue or release goes to #194 as an orders
  question, not decided here.
- **M2** fixed: POT44(ii) uses an explicitly priced USD proposal; decision 8 qualifies the order of checks.
- **M3** fixed: section 5 names price-rules G-PRICE and G-TOY-PRICE.
- **M4** fixed: a stored entry that cannot be derived now refuses `approval.facts-changed` (POT58).
- **Minors** 1–7, 9, 11–13 fixed in the text. Minor 8 is recorded under *Not covered* with the workaround. Minor 10:
  `derived.` kept; Villem approved the design doc example change (5 Dec 2026), and the design doc is updated.

## Errata (orchestrator, 5 Dec 2026, from the test author's questions)

- **POTE1 (What simulate shows).** `ExecutionResult` carries the plan's steps and `Policy` only; the kernel's
  `approval.request` step is never part of a result. Simulate therefore does not show the approval it would store or its
  `facts`; POT57 compares `Policy`, the steps and that nothing is written, and the stored facts are checked after execute.
  A public preview of the stored approval is left for later.
- **POTE2 (POT41).** Facts follow the stored follow-ups' order (MRP73c orders vendor groups by name), not V1 first.
- **POTE3 (G-PAY).** `tier` carries `[Option("INV", "ORD")]`; `total` has no `[Money]` (G-PAY has no currency member).
- **POTE4 (POT56).** A's fee is POT50's 5.00.
- **POTE5 (POT58).** With a member added to the record, `fact` names the extra member (review M4: first missing or extra).
- **POTE6 (stored nulls).** A null fact may be stored as `null` or left out, except `netTotalBase` in POT14b, stored as
  `null`.
- **POTE7 (reference page).** The facts reference page is `docs/system/reference/policy-facts.md`, linked from the
  reference README.
- **POTE8 (G-ORD).** G-ORD takes the Orders books without their rates and sets its own USD rate, 0.90 from 1 Nov.
- **POTE9 (numbers).** Order numbers in scenarios are per scenario (POT23's "PO-4" is PO-2 in its own given).
- **POTE10 (decision 3, review of #574).** A rule naming `derived` on a command whose type declares no facts (its
  declaration was removed, its module uninstalled) is still evaluated: the condition does not compile and the step is
  refused `policy.condition-failed` (fail closed, as at approve, POT58). Only a step of a command that declares facts but
  has none (refused or not reached) is not a candidate. Scenario POT63: POT58's restart without the declaration, then a
  Bot payment of 96.00 is refused `policy.condition-failed`.
- **POTE11 (decision 3, POT9).** A step refused by its sync reactor has no facts, like any other refused step.
- **POTE12 (decision 3, #1049).** Scenarios for a fault of the platform met while the figures are computed:
  - **POT64.** Given `fee-big` and a payment whose derivation meets a database error, a database that does not answer in
    time or a lost key, itself or in a decision rule that it asks, when the command is simulated or executed, or when Ben approves the waiting payment, then the same
    exception leaves the kernel, never a refusal; nothing is written, a waiting approval stays pending, and the same plan
    sent again when the fault is gone is judged or run as usual.
  - **POT65.** A derivation that throws `RegexMatchTimeoutException` is refused `kernel.policy-facts-failed`: a text and
    its pattern are no fault of the platform.
  - **POT66 (PostgreSQL).** A serialization failure met by the derivation runs the plan again.

## Not covered

- **Gross totals.** Net only (decision 6). A localization may add a gross estimate as its own fact.
- **A base-currency change on change commands** (`netTotalBaseChange`): the previous total is in the stored currency
  and its conversion date is a choice this spec does not make. Use `netTotalChange` or the new `netTotalBase`.
- **Cumulative limits**, e.g. "over 50,000 per vendor per month". They need a read of aggregates by a facts hook; the
  hook allows it, but no module declares one here.
- **Facts on invoices** (`maxPriceVariancePct`, OR64) and on other commands.
- **Facts in the audit record and in explain.** The approval stores them; the audit's policy decision does not.
- **The rule editor UI** offering `derived.` facts from the generated schemas.
- **Wasm facts providers** (decision 1).
- **Totals under an unconditional rule.** `(agent, purchase.create-order, approval-required)` names no `derived`, so no
  facts are stored and a repriced total commits unseen (POT35, price-rules *Known limits*). A company that wants the
  total shown and guarded writes the rule with `derived.netTotal >= 0.0`. Making every approval of a command with
  facts store them was considered and left out: it would add rate reads to plans of every company with such a rule
  (review minor 8).
- **Typed list-element conditions** (decision 11).
