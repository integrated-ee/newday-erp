# Reservation, due date and numbering rules: `manufacturing.reserve-material`, `finance.due-date`, `numbering.series` (#549)

**Goal.** ADR 0041 applied to three more decision rules, items 5, 6 and 9 of its retrofit order. For each, a company
can:
- keep the built-in rule, which changes nothing it sees today;
- bind the rule to another provider: its own .NET module today, a Wasm plugin later, or a shipped provider;
- let an outside system do the whole job through ordinary commands with explicit values, where such a path exists.

The three rules:
- **`manufacturing.reserve-material`**: what a production order's component line reserves when the order is
  released, reopened or raised by a change;
- **`finance.due-date`**: the due date of a sales or purchase invoice posted without one;
- **`numbering.series`**: which number series a new document draws its number from. The gapless counter is not a
  rule and stays in the kernel (decision 15).

**Status.** Draft by the orchestrator's spec agent, 8 Dec 2026, for Villem's approval. Builds on
[rule-bindings](rule-bindings.md) and follows the shape of [price-rules](price-rules.md) and
[bank-entry-rules](bank-entry-rules.md). Revised the same day after the spec review (B1, B1b, M1–M3, m1–m10) and
the coordinator's rulings on the five open questions, which are now decisions 21–25. One of them touches law; it is
under *For Villem*, decided and for Villem to confirm. Everything else is the orchestrator's under the delegation of
5 Nov.

**Amendment, 9 Dec 2026 (who may define number series).** The implementation (#630) kept `number-series.define` off
REST, MCP and the UI while Villem decided who may define series. He decided on 9 Dec 2026 (#549, #194): decision 26,
section 9 of the scenarios (RDN96–RDN105, RDN103b, RDN103c), invariant RDN215, the error `number-series.needs-person` and the *Define*
form of the number series list (*Model* §4).

**Amendment, 9 Dec 2026 (#626, the web markers and the series families).** The record reads carry the rule names the markers
need (RDN16b, RDN58b), and the number series list shows each member's family after its base (RDN106, RDN107). The orchestrator's,
under the delegation of 5 Nov.

**Issue.** #549 (plan items 5, 6 and 9). Touches:
- Manufacturing (the reservation code, one slot, one shipped provider, one event member);
- Finance (one slot), Sales and Purchasing (the two invoice handlers, two event members, the explainers);
- the kernel (one slot, `number-series.define`, a new kernel record) and the 37 handler sites that draw a number;
- the web record views and the System page.

Amends `manufacturing.md`, `planning.md`, `slice-1.md`, `slice-2/purchases.md`, `issued-numbers-and-annex-warnings.md`,
`rule-bindings.md`, `price-rules.md` and `bank-entry-rules.md`; see *Changes to other specs*.

**Design doc.** The design-rule references below are CLAUDE.md's. Every rule stays deterministic (design rule 2) and
runs on the same path in simulate and commit (design rule 3). The core names no country, authority or legal limit
(design rule 8): a legal cap on payment terms is only described as a statutory refinement a localization may register
(ADR 0041 item 4); none is added. Invoice numbers stay gapless and unique per series (CLAUDE.md invariant). This spec
was checked against ADR 0003, ADR 0041 and the module specs; the design doc's own text on reservations, payment terms
and numbering is to be confirmed at spec review (process.md step 4). The items that touched approved decisions were
ruled by the coordinator on 8 Dec 2026 (decisions 21–25).

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command or read · **Then** events, rows
or a typed error (`code`, field). Every command scenario is also simulated: the simulation returns exactly what execute
writes and writes nothing. Scenario ids: **RDN1–RDN39** reservations, **RDN40–RDN69** due dates, **RDN70–RDN109**
numbering, **RDN200–RDN215** invariants.

## Decisions

These are the orchestrator's decisions under Villem's delegation (5 Nov). Each is logged on #194 with this spec's PR.
Decisions 21–25 are the coordinator's rulings of 8 Dec 2026 on the spec's open questions. Decision 26 is Villem's of
9 Dec 2026.

### Common

1. **[orchestrator] Three decision rules, each declared by the module that owns the decision.**
   - Manufacturing declares `manufacturing.reserve-material` on `ManufacturingSlots.ReserveMaterial`.
   - Finance declares `finance.due-date` on `FinanceSlots.DueDate`. Sales and Purchasing both reference Finance, and the
     rule is the same question for both sides.
   - The kernel (`KernelModule`) declares `numbering.series` on `KernelSlots.SeriesChoice`, because every module draws
     numbers and the kernel owns number series (ADR 0003 item 6). The field is not called `NumberSeries`, so it does
     not clash with the `NumberSeries` class (review m8).

   Each is `IModuleBuilder.DecisionRule(slot, title, description)` with the en and et texts under *Labels*. The shipped
   catalog then lists twelve rules (main's nine plus these three).
2. **[orchestrator] Code asks the slot and never calls the built-in function.** Each asking site uses
   `reads.Provide(slot, request)` (ADR 0041 item 1). The built-in rule is the slot's `initial` function. It is pure and
   total, and equals today's code for every input (the file and line are cited per rule).
3. **[orchestrator] Facts are gathered into the request; the built-in rule has no reads.** As price-rules decision 5
   and bank-entry-rules decision 2: the asking code puts into the request what today's code reads. Each rule's
   request lists only facts the command already reads, so the read set grows only by the binding stream
   `rule-binding/{company}:{slot}`.
4. **[orchestrator] Refusals follow the convention.** A bound provider that is missing, throws, or gives an answer
   that fails the slot's check refuses the whole command with `kernel.rule-provider-missing`,
   `kernel.rule-provider-failed` or `kernel.rule-result-invalid` (rule-bindings §5). Nothing is written and no number
   is drawn. There is no fallback to the built-in answer (rule-bindings decision 7). An unbound company can never hit
   these errors.
5. **[orchestrator] Command side only.** All three rules are asked only while a command is decided. No read computes
   a reservation, a due date or a series, so no `IRuleSession` is opened and prefetch does not apply. Every provider
   read enters the command's read set; a change to it before commit reruns the command.
6. **[orchestrator] Binding stays person-only** (rule-bindings decision 9). The module skills tell an agent that
   changing a binding is a person's job, and that it may suggest one.

### `manufacturing.reserve-material`

7. **[orchestrator] The rule decides one component line's reservation; it never touches another order.** Today
   reservations are first come, first served between orders: the order released first takes the stock, and a later
   release gets what is left plus a shortage (manufacturing.md *Concurrency*, MF240). The rule keeps that. It decides,
   for one line of the order being released, reopened or changed, which lots and how much of the free stock to
   reserve. It may reserve less than it could, for example to leave stock for an order the company ranks higher.
   It can never take stock another order holds. On a change it can never lower what the line already holds (check 5,
   review M1). Moving reservations between orders comes later (decision 21).
8. **[orchestrator] Where it is asked.** Wherever today's code decides a reservation by itself:
   - `production.release-order` and `production.reopen-order`, per component line, through `Reservations.ReserveAll`
     (`ProductionReservations.cs` 25–65, called from `ProductionOrders.cs` 444 and 553). Trigger `release` or `reopen`.
   - `production.change-order` of a released order, per component line whose reservation is below its new open
     quantity, through `Reservations.Resize` (`ProductionReservations.cs` 88–120, the `held < open` branch at 102–106,
     called from `ProductionOrders.cs` 353). Trigger `change`.

   It is **not** asked:
   - when a line's reservation is lowered: the `held > open` branch of `Resize`, consumption draw-down
     (`StockReservations.DrawDown`) and count cuts (`StockReservations.Cuts`). Those are ADR 0041 item 10, "the
     reservation cut and draw-down order", a later spec;
   - by `production.reserve` and `production.release-reservation`, which carry explicit values (decision 12);
   - by `production.close-order` and `production.cancel-order`, which release everything;
   - for unplanned lines, and on release or reopen for a line with nothing open, as today.

   The rule is asked per line, in component line order, as today's loop runs. Each request sees the free figures after
   the earlier lines of the same command, because the same `StockReservations` instance holds them.

   manufacturing.md says a consumption reversal "reserves the quantity again". `ProductionPostings.Reverse` (from line
   695) changes no reservation at main 97c4ff59, so there is no code to retrofit there (*Known limits*).
9. **[orchestrator] The request carries the order, the line and the free stock by lot.** The gatherer
   (`ReservationFacts.Gather`, Manufacturing) reads nothing new: the order is loaded, and the stock stream
   `inventory.stock/{company}:{item}:{location}` is already read by `StockReservations`. Free figures are
   `StockReservations.Available` exactly as today: what the line could hold, with its own reservation counted back.
   A provider that ranks orders reads other orders or the lot records itself, and those reads enter the read set.
10. **[orchestrator] The result is the line's new reservation by lot.** `ReserveMaterialResult(Lots)` replaces the
    line's reservation through `StockReservations.Set`, which normalises it as today. The shortage is the open
    quantity minus the reserved total. The handler emits `production.material-reserved` exactly as today, with the
    new member `rule` (decision 11). The check (*Model*) makes sure an answer never reserves more than is free, per lot
    and in total, so `0 ≤ reserved ≤ on hand` keeps holding (manufacturing.md I-M8).
11. **[orchestrator] The event records which rule reserved.** `ProductionMaterialReserved` gains
    `string? Rule = null` (an init property; additive JSON). It is the bound provider's name when the rule was asked
    and the company's binding names a provider other than `built-in`, whatever it answered. Otherwise it is null. The
    handler reads `RuleBindings.RecordOf(company, slot)`, the stream `reads.Provide` reads anyway (price-rules
    decision 9). `production.reserve` sets it null.
12. **[orchestrator] An outside allocator uses `production.reserve`; Manufacturing ships `manufacturing.reserve-none`.**
    - The external path (ADR 0041 item 6) exists today: `production.reserve` sets one line's reservation to an
      explicit quantity, of one lot or of any, with the same checks against open and free quantity (manufacturing.md,
      `reservation.over-expected`, `reservation.unavailable`). `production.release-reservation` sets it to 0.
    - Without help, a release would first reserve by the built-in rule, and the outside allocator would race other
      releases to correct it. So Manufacturing registers the named provider **`manufacturing.reserve-none`**. On
      release and reopen it answers an empty reservation, so every line shows its full shortage. On a change it
      answers `Held`: what the outside allocator set stays, and nothing is added. A company that lets an outside
      system allocate binds it.
    - `production.reserve` takes one lot per command. A line that should hold two lots cannot be set from outside in
      one command (*Known limits*, *Not in this spec*).

### `finance.due-date`

13. **[orchestrator] The rule gives the due date of an invoice posted without one.** Today both handlers compute
    `c.DueDate ?? documentDate.AddDays(party.PaymentTermsDays)`:
    - `sales.post-invoice`: `InvoiceHandlers.cs` 164 (document date = `documentDate ?? postingDate`, line 65);
    - `purchase.post-invoice`: `PurchaseInvoiceHandlers.cs` 154 (the vendor's invoice date).

    These are the only due-date computations in `src/` at 97c4ff59. Every other path reaches one of them:
    project billing passes its `dueDate` to `sales.post-invoice` (`Projects/BillingHandlers.cs` 238); contract billing
    sends `dueDate` null (`Contracts/BillingHandlers.cs` 208); an e-invoice proposal carries the document's due date
    (`EInvoiceRules.cs` 62 requires one on a payable invoice). Credit memos have no due date.

    The rule is asked at those two lines, only when `dueDate` is null, after the validations that come before them
    and before `Decision.WithNumber`. The continuation (`Posted(...)`) can still refuse the command after that. Either
    way no number is drawn: a refused plan draws none (review m5).
14. **[orchestrator] An explicit due date always wins and is the external path.** Both commands already accept
    `dueDate` (`SalesDocuments.cs` 91, `PurchaseDocuments.cs` 70), refused only when before the document date
    (`invoice.due-date-before-document-date`, `purchase-invoice.due-date-before-document-date`). An outside billing or
    terms engine sends it. With an explicit date the rule is not asked, no binding is read, and no statutory refinement
    runs. A legal limit on explicit dates is a localization's command validator (decision 22).
    - **Request.** The side (receivable or payable), the party as a `PartyRef`, the document and posting dates, the
      currency, the party's `PaymentTermsDays` (already read with the party record), and the command's contract name.
      No name, no amount (*Known limits*).
    - **Result.** One `DateOnly`.
    - **Check.** Not before the document date, and at most 999 days after it: the longest payment terms a customer or
      vendor may have (`CustomerHandlers.cs` 13, `VendorHandlers.cs` 16). The built-in answer is always within both.
    - **Marker.** `SalesInvoicePosted` and `PurchaseInvoicePosted` keep `PaymentTermsDays` as today: set when the due
      date was not given, null when it was. They gain `string? DueDateRule = null` (additive JSON): the bound
      provider's name, derived as in decision 11. The explainers show it next to the payment terms fact.
    - **Statutory refinement.** A localization that enforces a legal limit on payment terms registers
      `Provide(FinanceSlots.DueDate, provider, Refinement.Statutory)` (rule-bindings decision 14). It runs after the
      bound provider and checks for itself whether it applies (the company's country, the party's kind). None is added
      by this spec, and the core names no limit.

### `numbering.series`

15. **[orchestrator] Which series is a rule; the counter is not.** A document today draws from one fixed series per
    document kind, named in code (`Decision.WithNumber(SalesNumberSeries.Invoice, …)`). A business could reasonably
    choose differently: separate series per shop, per year, for export invoices, or for one type of journal. ADR 0003
    item 7 already expects per-year series as separate codes. So the **choice of series** is a decision rule.
    These parts are **not** decision rules and are not bindable:
    - **the counter**: the next sequence, gaplessness, compare-and-set, the advisory lock (ADR 0003). That is the
      arithmetic the gapless invariant pins, and in many countries the law;
    - **the format**: prefix and zero-padding, which are the series' master data (`NumberSeries.Format`);
    - **uniqueness of a document's number** within its kind (decision 17).

    A provider never sees a counter. It answers a series code; the kernel draws from that series as it does today
    (`PlanRunner.cs` 952–971).
16. **[orchestrator] One slot for every site, with the document kind in the request.** One rule, not one per kind, so
    the System page has one row and one binding decides a company's numbering. A provider answers `previous` for the
    kinds it does not handle. Every one of the **37** `Decision.WithNumber` sites in product code at 97c4ff59 asks it
    (the audit counted 36 at b4dcdfb). The sites are in *Model*. The rule is asked right before `WithNumber`, only when
    a number will be drawn: `FixedOverhead`, `ProductionVariances`, `ProductionCosting` and `CycleSettlement` draw
    conditionally, and ask only then.
17. **[orchestrator] An answer may only be the default series or a checked member of its family.** A **family
    member** of a series code `X` is a series whose code is `X.{suffix}`, with a suffix of 1–20 characters of
    `[A-Za-z0-9_-]` (`SI.2026`, `SO.SHOP`). The slot's check (*Model*) refuses any other code, so a provider can never
    send a sales invoice to the payments series.

    That alone does not keep numbers unique. **A document number must be unique across the whole company, not only
    within its family:** `OpenItems.Open` (`Payments/PaymentSlots.cs` 57–86) keys open items by document number
    alone, across all modules, and PR and PM share one payment stream category. For example, a member `SI.X` with
    prefix `PI-` would draw `PI-1` while purchase invoice PI-1 exists. That post would be refused
    `open-item.exists`, the counter would never move, and the series would be stuck for good (review B1). So:
    - `number-series.define` refuses a member whose prefix can produce a number **any series of the company** can
      produce (`number-series.prefix-collides`). The kernel record `number-series.prefixes/{company}` lists every
      series' code and prefix; every define reads and writes it (*Model* §3).
    - A code containing "." may already exist, because `NumberSeries.IsValidCode` refuses only "/" and ":" (review
      B1b). Such a code was never checked. The record marks it `legacy`. A rule may answer only a member the record
      lists as a **checked** member; `SeriesFor` refuses any other answer with `kernel.rule-result-invalid`. A legacy
      code stays drawable only where a handler names it as its literal default (none does at 97c4ff59).
    - Base codes (no ".") keep today's behaviour among themselves: a base is refused only when it collides with a
      checked member.
18. **[orchestrator] The choice enters the read set; a number-only rerun picks the same series.**
    - The binding stream and every provider read enter the read set (decision 5). The kernel records the number read
      of the chosen series (`reads.RecordNumber`) as today.
    - A provider cannot read a counter: counters are not streams. When phase 2 finds that only number reads changed
      and reruns the plan under the series lock (ADR 0003, `PlanOutcome`), every other read is unchanged, so the
      provider answers the same series.
    - When the answer is not the default series, `SeriesFor` reads `number-series.prefixes/{company}` (it enters the
      read set) and refuses an answer the record does not list as a checked member: `kernel.rule-result-invalid`
      (`problem` "The series is not a checked member of the family."). An unbound company never reads the record
      for a draw. A member listed there is defined, so `kernel.unknown-number-series` is not reached through a rule.
19. **[orchestrator] No external path replaces the counter; existing explicit numbers stay as they are.** A number
    cannot be supplied from outside, because the gapless counter must stay in one place. What exists already stays:
    `issuedNo` on sales invoices and credit memos (issued-numbers decision 1) and `vendorInvoiceNo` on purchase
    documents carry another system's number next to ours. Commands do not gain an explicit `series` member: an
    outside system that wants a series binds a provider, or the company defines it (*Not in this spec*).
20. **[orchestrator] No marker on documents.** The drawn number shows its series by its prefix. The audit record holds
    the drawn number with its series code (`DrawnNumber`) and the binding version in the read set. Adding a marker to
    some 30 event types would add little.

### Coordinator rulings (8 Dec 2026, on the spec's open questions)

21. **[coordinator] Reservation priority between orders stays first come, first served.** The first release to commit
    takes the stock (manufacturing.md *Concurrency*, MF240, approved). A rule decides only what one order takes from
    free stock. Moving reservations between orders comes later, together with ADR 0041 item 10 (the cut and draw-down
    order), as its own command with its own rule. Until then a provider such as `toy.priority` can hold stock back for
    an order the company ranks higher.
22. **[coordinator; for Villem to confirm] An explicit `dueDate` wins in the core.** ADR 0041 item 4 says a company's
    rule never breaks the law a localization enforces, and an explicit due date asks no rule (RDN55). The pattern for
    a statutory limit on payment terms is a localization's `ICommandValidator` on `sales.post-invoice` (and on
    `purchase.post-invoice` where the law concerns what vendors may ask). It refuses an explicit date beyond the limit.
    A statutory refinement of `finance.due-date` covers dates the rule gives. No validator, Estonian or other, is built
    now. This touches law, so it is listed under *For Villem*.
23. **[coordinator] Number series families in the kernel are approved, with the review fixes.**
    - The prefix-collision check covers every series of the company (decision 17, B1).
    - A rule may answer only a checked member the record lists (decision 18, B1b).
    - `number-series.define` stays create-only: a prefix never changes and a series is never removed. A later command
      that updates or removes a series must keep `number-series.prefixes/{company}` consistent and run the same
      collision check (review m9).
    - The request carries `DocumentDate` and `PostingDate` as separate members (review M3).
24. **[coordinator] Per-year series are deferred; the yearly-restart counter stays planned** (ADR 0003 item 7,
    unchanged). A provider could choose `SI.2026` by date, but this spec ships none. Reasons:
    - next year's member must be defined before the first January document, or that document is refused;
    - payment references (m1): the Estonian pack builds a payment reference from the number's digits, so SI-20261 and
      SI-2026-1 get the same reference, and bank matching becomes ambiguous (*Known limits*);
    - which date decides the year (document or posting date) is a choice of its own (M3).

    A follow-up spec decides per-year numbering.
25. **[coordinator] The issued-numbers rule covers family members.** issued-numbers decision 4 refuses an `issuedNo`
    that the SI or SC series could draw. It now covers every member of the SI and SC families listed in
    `number-series.prefixes/{company}`. The comparison stays case-insensitive (`IssuedNumbers.IsSeriesNumber`,
    `IssuedNumbers.cs` 176), so `si-2026-7` is refused like `SI-2026-7` (RDN93).

### Villem's decision (9 Dec 2026)

26. **[Villem, 9 Dec 2026] Who may define number series.** Villem: "need mis minu otsust ootavad, tee nagu soovitad"
    (do as recommended; recorded on #549 and #194).
    - `number-series.define` is offered under `setup.admin` on REST, MCP and the UI, generated from the contract like
      every command (design rule 5). `number-series.index-prefixes` stays internal (RDN78).
    - **Only a person commits a define whose code contains "." (a family member, or an invalid code the handler would
      refuse anyway) or whose `lastSequence` is above 0.** Such a define by an agent (also one acting for a person) or
      a plugin is refused `number-series.needs-person` (rule `person-required`, as `rule-binding.needs-person` and the bank account's
      person-only rule). Field `code` for a member, else `lastSequence`.
    - **An agent may simulate it.** The check follows the kernel's reason rule (provenance-and-activity-log PV20, PV21):
      - **The mechanism is generic.** A command declares the rule by implementing the kernel interface
        `IPersonCommitRule` (`NewDay.Kernel.Abstractions`): `TypedError? PersonRequired()`, pure, from the command's
        own members alone (no reads, no context). `DefineNumberSeries` implements it: `code` containing "." gives the
        error with field `code`, else `lastSequence` > 0 gives it with field `lastSequence`, else null. The kernel checks
        it on the command as submitted and again on the command as decided, should a defaulter or rule change it. A null or empty
        `code` is not a member (null): the handler then refuses it `number-series.invalid-code`; the check never throws.
      - **Which actor.** PlanRunner evaluates it for each step whose **run context's** actor is `Agent` or `Plugin`:
        the plan's context, or, for a command an approval runs, the requesting actor (`approval.RequestedBy`), never the
        approver. Unlike the reason rule it is not skipped for approval runs or for sync-reactor follow-ups.
      - **Execute** refuses the step before any hook runs, so before the handler: nothing read, drawn or written, the
        whole plan refused. An agent's define the handler would also refuse is refused `number-series.needs-person`.
      - **Simulate** runs the step exactly as for a person and appends the error to the step's warnings, also when the
        handler refuses the step (a refused step then carries warnings, which it otherwise never does). So an agent's simulation and execution differ by design, as with the reason rule: G
        simulating `SI.SHOP` (prefix `SI-`) gets `number-series.prefix-collides` with the warning, while executing it
        gets `number-series.needs-person`.
      - **Order.** The agent-reason refusal (plan level) comes first. A policy's `suggest-only` for the agent gives
        `policy.suggest-only` as for any refused or successful plan (PlanPolicy); an `approval-required` rule stores an
        approval only for a plan that succeeded, so a refused member define never waits.

      The handler stays pure and decides the same for every actor (design rules 2 and 3). The check reads no state, so
      re-simulating a committed command is stable (RDN212).
    - **No path around it.** The check runs on every step the kernel decides: a submitted command, each step of a plan
      (`execute_plan`), every sync-reactor follow-up (a pack's steps included), a command an approval runs (as the
      agent that asked, policy-engine decision 8) and a schedule's occurrence (it runs as the schedule's `RunAs`, not as
      the scheduler). A policy cannot lower it. A follow-up a future plugin hook adds is to be checked as `Plugin`
      (noted for the plugin runtime; none exists yet).
    - **Where the boundary sits.** A person's own token used by an AI client is `ActorKind.Person` (`Callers`), as for
      every person-only rule; an agent identity is `Agent`. After a refusal the agent suggests the define to a person
      in its answer; the person runs it from the *Define* form (an approval would run as the agent and be refused).
    - **A plain define is the agent's.** An agent with `setup.admin` commits a define of a base code (no ".") with
      `lastSequence` 0 like a person. Such a series starts at 1, so it cannot skip numbers. A member, which a number
      rule can make documents draw from, and a series that continues an earlier one stay a person's choice.
    - System actors are not checked, nor the follow-ups of a System plan. No caller obtains a System actor (a service
      client maps to `Plugin`), and the only System code that runs `number-series.define` is the seeds, the pack steps
      run by the pack update worker (bases, `lastSequence` 0) and test fixtures.

## Model

### 1. `manufacturing.reserve-material` (Manufacturing, `ManufacturingSlots`)

All records are public `sealed record`s in `NewDay.Modules.Manufacturing`. `LotReservation(string? Lot, decimal
Quantity)` is Inventory's existing record (`InventoryM2Contracts.cs` 125).

```csharp
public enum ReserveMaterialTrigger { Release, Reopen, Change }

[ContractName("manufacturing.reserve-material-request")]
public sealed record ReserveMaterialRequest(
    CompanyId Company,
    ReserveMaterialTrigger Trigger,
    string OrderNo,
    string OrderItemNo,                 // the order's output item
    DateOnly StartDate,
    DateOnly? DueDate,
    DateOnly PostingDate,               // the command's
    int ComponentLineNo,
    string ItemNo,
    string LocationCode,
    decimal ExpectedQuantity,
    decimal ConsumedQuantity,
    decimal Open,                       // Reservations.Open: max(0, expected − consumed)
    IReadOnlyList<LotReservation> Held, // the line's reservation now (empty on release and reopen)
    IReadOnlyList<ReserveMaterialPlannedLot> PlannedLots, // the order's planned lots of this line, in order
    decimal Free,                       // StockReservations.Available(item, location, order, line, null)
    IReadOnlyList<ReserveMaterialLot> Lots) : IRuleRequest;  // lots on hand at the location, ordinal by lot

public sealed record ReserveMaterialPlannedLot(string Lot, decimal Quantity);
public sealed record ReserveMaterialLot(string Lot, decimal OnHand, decimal Free);  // Free = Available(…, lot)

[ContractName("manufacturing.reserve-material-result")]
public sealed record ReserveMaterialResult(IReadOnlyList<LotReservation> Lots);   // null lot = any lot

public static readonly ProviderSlot<ReserveMaterialRequest, ReserveMaterialResult> ReserveMaterial =
    ProviderSlot.Chained<ReserveMaterialRequest, ReserveMaterialResult>(
        "manufacturing.reserve-material", ReservationRules.BuiltIn, ReservationRules.Check);
```

**`Lots`.** One entry per distinct non-null lot of the stock stream's buckets (`StockState.Buckets`, any bin) whose
summed quantity is above 0, ordinal by lot. `OnHand` is that sum. `Free` is `Available` of that lot at the time the
line is asked. A lot not in `Lots` has nothing free.

**The built-in rule** (`ReservationRules.BuiltIn`):
- **Release and reopen** = today's `ReserveAll` body for one line (`ProductionReservations.cs` 38–57):
  - total = min(`Open`, `Free`);
  - for each planned lot in order: take = max(0, min(its quantity, the lot's `Free` − what earlier planned entries of
    the same lot took, total − taken)); add (lot, take) when take > 0;
  - when total > taken, add (null, total − taken).
- **Change** = today's raise branch of `Resize` (lines 102–106): more = min(`Open` − Σ`Held`, max(0, `Free` −
  Σ`Held`)); the answer is `Held` plus (null, more) when more > 0.

**Checks** (`ReservationRules.Check`, on every result not from the built-in rule; the first failure is the problem):
1. A lot (null counts as one lot) appears more than once, or a quantity is ≤ 0 or has more than 6 decimals (trailing
   zeros do not count): "Each lot appears once, with a quantity above 0 and at most 6 decimals."
2. A named lot is not in `Lots`: "A lot must be on hand at the line's location."
3. A named lot's quantity is above its `Free`: "A lot's reservation must be within what is free of that lot."
4. The sum is above min(`Open`, `Free`): "The reservation must be within the line's open quantity and what is free
   at the location."
5. Trigger `change` only: for a lot (null included) in `Held`, the answer's quantity of that lot is below `Held`'s:
   "A change may not lower what the line already holds." Lowering is draw-down, ADR 0041 item 10 (review M1).

**Null and malformed answers** (review m2). A null result never reaches the check: the kernel refuses it as
`kernel.rule-provider-failed` ("gave no answer", rule-bindings RBE16, as for every rule). A null `Lots` list or a null
entry fails check 1. The check never throws, so each is `kernel.rule-result-invalid`, never a crash.

An empty list passes on release and reopen: the line reserves nothing and its shortage is `Open`. On a change it
passes only when `Held` is empty.

**Effect.** The handler sets the line's reservation to the answer (`StockReservations.Set`) and emits
`production.material-reserved` as today: quantity = the sum, lot = the single lot when there is one, shortage =
`Open` − sum, and `rule` (decision 11). On a change, the "no event when unchanged" test (line 110) is unchanged.

**`manufacturing.reserve-none`** (Manufacturing, `IModuleBuilder.Rule`): answers `ReserveMaterialResult([])` on
release and reopen, and `ReserveMaterialResult(Held)` on a change. It reads nothing.

### 2. `finance.due-date` (Finance, `FinanceSlots`)

```csharp
public enum DueDateSide { Receivable, Payable }

[ContractName("finance.due-date-request")]
public sealed record DueDateRequest(
    CompanyId Company,
    DueDateSide Side,
    PartyRef Party,              // SalesStreams.Party(customerId) or PurchaseStreams.Party(vendorId)
    DateOnly DocumentDate,       // sales: documentDate ?? postingDate; purchase: the vendor's invoice date
    DateOnly PostingDate,
    string Currency,             // the invoice currency as the handler resolved it
    int PaymentTermsDays,        // the party's, from the record the handler already read
    string Command) : IRuleRequest;   // "sales.post-invoice" or "purchase.post-invoice"

[ContractName("finance.due-date-result")]
public sealed record DueDateResult(DateOnly DueDate);

public static readonly ProviderSlot<DueDateRequest, DueDateResult> DueDate =
    ProviderSlot.Chained<DueDateRequest, DueDateResult>(
        "finance.due-date", r => new(r.DocumentDate.AddDays(r.PaymentTermsDays)), DueDates.Check);
```

**Built-in rule:** `DocumentDate + PaymentTermsDays`. This equals `InvoiceHandlers.cs` 164 and
`PurchaseInvoiceHandlers.cs` 154 for every command without a due date.

**Checks** (on every result not from the built-in rule):
1. `DueDate` < `DocumentDate`: "The due date must not be before the document date."
2. `DueDate` > `DocumentDate` + 999 days: "The due date must be at most 999 days after the document date."

A null result is `kernel.rule-provider-failed` (RBE16). `default(DateOnly)` (1 Jan 0001) is before every document date, so it fails check 1 too.
Each is `kernel.rule-result-invalid`, never a crash (review m2).

**Effect.** `dueDate` = the answer. `PaymentTermsDays` is recorded as today. `DueDateRule` is set as in decision 11.
The explainers (`PostingLineExplainer` in Sales, `PurchasePostingLineExplainer.cs` 54) add the fact
`document.due-date-rule` (`PostingLineFacts.DueDateRule`) with the provider's title when `DueDateRule` is set. The
payment terms fact stays.

**A statutory refinement** (described, not built) is a module in a localization that calls
`builder.Provide(FinanceSlots.DueDate, new SomeCap(), Refinement.Statutory)`. Its `Provide(request, previous, reads)`
reads what tells it whether the law applies (the company's country pack, the party record) and returns `previous` or
an earlier date. The slot's check runs on its answer too.

### 3. `numbering.series` (kernel, `KernelSlots`)

```csharp
[ContractName("numbering.series-request")]
public sealed record NumberSeriesRequest(
    CompanyId Company,
    string DocumentKind,        // the table below
    string DefaultSeries,       // today's constant at the site
    string Command,             // the deciding command's contract name
    DateOnly? DocumentDate,     // the document's own date as the handler resolves it (documentDate, orderDate, asOf); else null
    DateOnly? PostingDate,      // the command's postingDate when it has one; else null
    PartyRef? Party,            // the document's customer or vendor when it has one; else null
    string? LocationCode,       // the header location when the command has one; else null
    string? Currency) : IRuleRequest;   // the document currency when the command has one; else null

[ContractName("numbering.series-result")]
public sealed record NumberSeriesResult(string Series);

public static readonly ProviderSlot<NumberSeriesRequest, NumberSeriesResult> SeriesChoice =   // KernelSlots
    ProviderSlot.Chained<NumberSeriesRequest, NumberSeriesResult>(
        "numbering.series", r => new(r.DefaultSeries), Numbering.Check);

// Kernel.Abstractions: the one way a handler names its series (review m3).
public readonly record struct ChosenSeries { public string Code { get; } }   // only SeriesFor creates one
public static ChosenSeries SeriesFor(this IReadContext reads, NumberSeriesRequest request);
// Decision.WithNumber(ChosenSeries, …) and WithNumbers(IReadOnlyList<ChosenSeries>, …) are the public overloads.
// The string overloads become internal, visible to the kernel and NewDay.Kernel.Testing only.
```

`SeriesFor` asks the slot. When the answer is not `DefaultSeries`, it reads `number-series.prefixes/{company}` and
refuses an answer that is not a checked member there (decision 18).

For `sales.issue-quote`, `DocumentDate` and `Party` come from the quote being issued. For a sales invoice,
`DocumentDate` is `documentDate ?? postingDate`, as the handler resolves it. For payments, `DefaultSeries` is today's
choice by direction (`PaymentHandlers.cs` 315).

**Built-in rule:** `DefaultSeries`, which is the constant each site passes today.

**Check** (on every result not from the built-in rule): `Series` equals `DefaultSeries`, or is `DefaultSeries` + "." +
1–20 characters of `[A-Za-z0-9_-]`. Otherwise: "The series must be the document's default series or a member of its family
({default}.{suffix})." A null or empty `Series` fails this check: `kernel.rule-result-invalid`, never a crash (review
m2). A null result is `kernel.rule-provider-failed` (RBE16).

**The sites** (97c4ff59):

| Document kind | Default | Command (site) |
| --- | --- | --- |
| `sales.invoice` | SI | `sales.post-invoice` (`Sales/InvoiceHandlers.cs` 165) |
| `sales.credit-memo` | SC | `sales.post-credit-memo` (`InvoiceHandlers.cs` 340), `sales.post-standalone-credit-memo` (`StandaloneCreditMemoHandlers.cs` 168) |
| `customer` | C | `customer.create` (`CustomerHandlers.cs` 125) |
| `purchase.invoice` | PI | `purchase.post-invoice` (`PurchaseInvoiceHandlers.cs` 156) |
| `purchase.credit-memo` | PC | `purchase.post-credit-memo` (`PurchaseInvoiceHandlers.cs` 314), `purchase.post-standalone-credit-memo` (`PurchaseStandaloneCreditMemoHandlers.cs` 142) |
| `vendor` | V | `vendor.create` (`VendorHandlers.cs` 171) |
| `sales.quote` | SQ | `sales.issue-quote` (`Crm/QuoteHandlers.cs` 216) |
| `sales.order` | SO | `sales.create-order` (`SalesOrderHandlers.cs` 40) |
| `purchase.order` | PO | `purchase.create-order` (`PurchaseOrderHandlers.cs` 58) |
| `sales.shipment` | SH | `sales.post-shipment` (`ShipmentHandlers.cs` 142) |
| `purchase.receipt` | GR | `purchase.post-receipt` (`ReceiptHandlers.cs` 214) |
| `sales.return-receipt` | SRT | `sales.post-return-receipt` (`SalesReturnHandlers.cs` 168) |
| `purchase.return-shipment` | PRT | `purchase.post-return-shipment` (`PurchaseReturnHandlers.cs` 181) |
| `payment.received`, `payment.made` | PR, PM | `payment.record-received`, `payment.record-made` (`PaymentHandlers.cs` 324) |
| `bank.posting` | BP | `bank-entry.post-to-account` (`BankPostingHandlers.cs` 299) |
| `journal` | GJ | `journal.post`, `journal.post-recurring` (`LedgerHandlers.cs` 338, through `Post` at 329) |
| `revaluation` | RV | `revaluation.post` (`Revaluations.cs` 79) |
| `stock.movement` | ST | `stock.post-receipt` (`StockPosting.cs` 155), `stock.post-issue` (290), `stock.post-transfer` (`StockPostingA2.cs` 101), `stock.move-bins` (287), `stock.post-count` (609), `item.change-costing-method` (`CostingMethodChange.cs` 92), `item.reverse-costing-method-change` (159) |
| `cost.adjustment` | CA | `cost.adjust` (`CostAdjustment.cs` 292), `production.adjust-cost` (`ProductionCosting.cs` 257), `production.settle-variances` (`ProductionVariances.cs` 154), `production.settle-fixed-overhead` (`FixedOverhead.cs` 236), `cost.settle-cycle` (`CycleSettlement.cs` 189) |
| `standard-cost.revaluation` | SV | `standard-cost.activate` (`StockPostingStandard.cs` 121) |
| `production.order` | MO | `production.create-order` (`ProductionOrders.cs` 134) |
| `production.posting` | MP | `production.post-consumption` (`ProductionPostings.cs` 185), `production.post-time` (376), `production.post-output` (611) |
| `planning.proposal-set` | PLN | `planning.save-proposals` (`ProposalHandlers.cs` 185) |

That is 37 sites. The type keeps it complete: product code can only draw a number with a `ChosenSeries`, and only
`SeriesFor` makes one, so a site that skips the rule does not compile (review m3).

**Families in the kernel.** `number-series.define` (`KernelModule.cs` 255) gains, after today's checks:
- **Code shape.** A new code with a "." is a family member. Its base (before the first ".") is non-empty and has no
  ".", and its suffix is 1–20 characters of `[A-Za-z0-9_-]`. Otherwise `number-series.invalid-code` (`code`), as today.
- **The prefixes record** (review B1). The kernel record `number-series.prefixes/{company}` holds
  `NumberSeriesPrefixesState(bool Indexed, IReadOnlyList<NumberSeriesPrefix> Series)`, with
  `NumberSeriesPrefix(string Code, string Prefix, NumberSeriesKind Kind)` in definition order, and
  `NumberSeriesKind { Base, Member, Legacy }`. Only the kernel writes it (`KernelModule.OwnsCategory` gains the
  category). Every `number-series.define` reads it and saves a new version with the new series added: a code without
  "." as `Base`, a new code with "." as `Member`.
- **Building it once.** A pure handler cannot list a company's series, so the host does it. For every company whose
  record is absent or has `Indexed` false, the host runs the kernel's system command `number-series.index-prefixes`
  (system actor only; idempotent): at start-up, and right after `company.create` commits. The host passes the codes
  of the company's definition streams (category `number-series.definition`). The handler reads the record and each
  definition, which enter its read set, and saves the record with every series and `Indexed` true. A code that
  already contains "." is recorded as `Legacy`: it was never checked (review B1b). A base definition that commits
  meanwhile writes the record, so the index conflicts and reruns with a fresh list.
  - A **base** definition adds itself whether or not the record is indexed (creating it with `Indexed` false when
    absent).
  - A **member** definition needs `Indexed` true; otherwise it is refused `number-series.prefixes-not-indexed`
    (`code`).
- **Collision.** Two prefixes P and Q *collide* when P = Q, or one equals the other followed by one or more ASCII
  digits. Only then can `Format(P, …)` and `Format(Q, …)` give the same text, whatever the widths.
  - Defining a **member**: a prefix that collides with **any** series in the record (bases, members and legacy codes
    of every family) is refused `number-series.prefix-collides` (`prefix`, args `series` = the first colliding code in
    record order). So a member's numbers are unique in the whole company, which `OpenItems.Open` needs.
  - Defining a **base**: refused only when its prefix collides with a `Member`. Bases among themselves keep today's
    behaviour, so no existing pack or company is affected.
- **Create-only** (review m9). `number-series.define` refuses an existing code (`number-series.exists`), so a prefix
  never changes and a series is never removed. A later command that changes or removes a series must update the
  record and run the same collision check.
- Concurrent definitions in one company all read and write the one record; one commits and the others rerun against
  it.

**Erratum (implementation, 8 Dec 2026).** What the implementation fixed where the text above left it open
(coordinator rulings on #549 part 2):
- **The record.** Stream `number-series.prefixes/{company}` with the key `CompanyId.ToString()` (the company id in "D"
  form). State `NumberSeriesPrefixesState(bool Indexed, IReadOnlyList<NumberSeriesPrefix> Series)`, JSON
  `{"indexed": …, "series": [{"code", "prefix", "kind"}]}` with `kind` one of `base`, `member`, `legacy`. The series
  are an **unordered set**: a definition appends its entry, the index adds what it finds in no defined order, and no
  reader depends on the order. "The first colliding code in record order" is the first in the stored list.
- **What `number-series.index-prefixes` writes.** For each code it is given that is a valid code, is not listed yet
  and has a definition: an entry with the definition's prefix, `Legacy` when the code has a ".", else `Base`. Entries
  already listed keep their kind; a code without a definition is skipped. It saves the record with `Indexed` true. A
  record that is already indexed and gains nothing is left as it is (nothing written). Run by a person, it is refused
  with the existing internal-command refusal (`auth.internal-command`, rule `internal-command`; RDN78); the gateway
  never offers it (it is an `[InternalCommand]`).
- **The host.** The Finance module's server edge runs it (`NumberSeriesIndexService`): at start-up for every company
  of every tenant served whose record is absent or not indexed, and after each `company.created` (and each
  `number-series.defined` of a company not indexed yet) through the event subscriber `number-series.index`, as the
  system actor `number-series.index`. The command id derives from tenant, company and the record's version, so a
  repeat is a duplicate. A company whose index cannot be made holds up no other: the pass and the log go on without it
  ([e-invoice-channel-seams](e-invoice-channel-seams.md), *an error that comes each time*, WL18 to WL20, #964).
- **The check text** is literal: `{default}` is filled in with the request's default series and `{suffix}` stays as
  written, e.g. "The series must be the document's default series or a member of its family (SI.{suffix})."
- **The request's dates** follow decision 23: `DocumentDate` is the document's own date as the handler resolves it
  and `PostingDate` the command's posting date; a site without one passes null.

### 4. Web, agents and contracts

- **System page.** The *Decision rules* table gains the three rules. `manufacturing.reserve-material` lists the
  provider *Reserve nothing automatically*.
- **Record views.**
  - `production.order`: a reservation line whose last `production.material-reserved` has `rule` shows *Reserved by
    rule: {title}* (the raw name when the provider is no longer installed).
  - `sales.invoice` and `purchase.invoice` show *Due date rule: {title}* under the due date when `dueDateRule` is set.
  - **The data (#626).** The record reads give the marker, so the web needs no second call:
    - `ProductionReservationLine` in the production order's state gains `string? Rule = null`, set by the order's fold
      from each `production.material-reserved` (null when the event's `rule` is null). So the marker follows the
      line's last reservation event: release and reopen with a bound rule set it; `production.reserve` and a lowering
      `production.change-order` (draw-down emits `rule` null) clear it; a change that leaves the line as it is keeps it;
      `production.release-reservation`, close and cancel remove the line, so it is null. Orders reserved between #630
      and this change show null until projections are rebuilt (`PostgresKernel.RebuildProjectionsAsync`); accepted.
    - Each component line of the `production-order` record (`ProductionOrderComponentView`) gains `reservedByRule`
      (`[Hidden]`, optional, last member), the line's `Rule`. The *Change lines* prefill ignores it, as it ignores
      `reserved` and `shortage`.
    - `sales-invoice` (`SalesInvoiceView`) and `purchase-invoice` (`PurchaseInvoiceView`) gain `dueDateRule`
      (`[Hidden]`, optional, last member, default null), the posted event's `dueDateRule`.
    - Only the provider's name is read, as `priceRule` on order lines (price-rules PR55, PR56). The web shows the
      provider's title in the UI language from the UI metadata's `rules[].providers`, matched by slot
      (`manufacturing.reserve-material`, `finance.due-date`) and name, or the raw name when the metadata does not list
      it (the provider is no longer installed).
  - The web shows the reservation marker under the line's reserved quantity (a cell marker, as the price-rule marker)
    and the due-date marker under the record's due date (a new header-field marker). It shows nothing when the member
    is null.
- **Number series setup.** The number series list shows family members under their base (#626): `number-series.list`
  and the `number-series` record (`NumberSeriesRow`) gain `family` (string, optional): for a series listed as `Member`
  in `number-series.prefixes/{company}`, the code before its first "." (its base); null for a base, a `Legacy` code,
  and when the prefixes record is absent or not indexed (the read never fails). The list's default order is by code
  (ordinal), which puts each member right after its base (`SI`, `SI.2026`, `SI.2027`, `SO`, `SO.SHOP`) unless another
  code sorts between them (e.g. `SI-OLD`). The grid gains the column *Family* / *Pere* after *Code*. No new view
  vocabulary: no indentation, the web never reorders rows. The *Define* form
  explains the `{default}.{suffix}` form in its code hint (*Labels*). The list offers *Define number series* /
  *Määra numbriseeria*: the generated form of `number-series.define`, shown only when `permitted('number-series.define')`
  (decision 26). Like every command form it simulates before it commits. The `lastSequence` field carries the hint of
  *Labels*.
- **Generated contracts.** The six request and result schemas appear in the schemas and on the reference's *Decision
  rules* page. `production.material-reserved`, `sales.invoice-posted` and `purchase.invoice-posted` gain their member.
- **Skills.** The Manufacturing skill gains: "Release reserves by the company's reservation rule. Use
  `production.reserve` to set a line's reservation yourself; never release and re-reserve to get around the rule." The
  Sales and Purchasing skills gain: "Leave `dueDate` out to use the company's due-date rule; give it only when the
  person or the document states it." Changing any binding is a person's job; an agent may suggest it.

### 5. Errors

| Code | Field | Rule | Args | Suggestion |
| --- | --- | --- | --- | --- |
| `number-series.prefix-collides` (new) | `prefix` | `series-prefix-unique-in-company` | `series` | none |
| `number-series.prefixes-not-indexed` (new) | `code` | `series-prefixes-indexed` | — | none (the host indexes at start-up) |
| `number-series.needs-person` (new, decision 26) | `code` for a member, else `lastSequence` | `person-required` | — | none |
| `number-series.invalid-code` (existing; family shape added) | `code` | `series-code-valid` | — | — |
| `kernel.unknown-number-series` (existing) | — | `number-series-exists` | — | — |
| `reservation.over-expected`, `reservation.unavailable` (existing, `production.reserve`) | `quantity` | as today | as today | as today |
| `invoice.due-date-before-document-date`, `purchase-invoice.due-date-before-document-date` (existing) | `dueDate` | `due-on-or-after-document-date` | — | — |
| `kernel.rule-result-invalid` (existing) | — | `rule-result-valid` | `slot`, `provider`, `problem` | `rule-binding.set` with `built-in` |
| `kernel.rule-provider-failed` (existing) | — | `provider-total` | `slot`, `provider` | `rule-binding.set` with `built-in` |
| `kernel.rule-provider-missing` (existing) | — | `bound-provider-installed` | `slot`, `provider` | `rule-binding.set` |

## Givens

- **G-RES.** manufacturing.md G-COIL (GR-80 on 1 Dec at PLANT: COIL-1000 lot K-2 30 m and lot K-4 2 m, so
  COIL-1000/PLANT on hand 32). Three draft orders of BLANK, alternative B, 10 batches, each with component line 1
  COIL-1000 30 m at PLANT (as MO-85 of MF239):
  - **MO-91**, start 8 Dec, due 9 Dec;
  - **MO-92**, start 5 Dec, due 6 Dec;
  - **MO-93**, as MO-91 with `plannedLots` [line 1, K-4, 2].

  Releases are dated 2 Dec. No binding record.
- **G-TOY-RES.** A test module `toy.reservations` registers rule providers on `manufacturing.reserve-material`, each
  with a spy:

  | Provider | Answer |
  | --- | --- |
  | `toy.priority` | Reads `toy-priority/{company}:{orderNo}` (`ToyPriority(bool Hold)`). `Hold` → `[]`; none or not `Hold` → `previous` |
  | `toy.lots-desc` | Lots of `Lots` in descending ordinal order, each min(its `Free`, what is left of min(`Open`, `Free`)); a lot with nothing to take is left out |
  | `toy.over-open` | [(null, `Open` + 1)] |
  | `toy.unknown-lot` | [(K-9, 1)] |
  | `toy.over-lot` | [(K-4, 3)] |
  | `toy.dup-lot` | [(K-2, 1), (K-2, 1)] |
  | `toy.seven-decimals` | [(null, 1.0000001)] |
  | `toy.throws` | throws `InvalidOperationException` |
  | `toy.null` | a null result; with `Lots` null; with a null entry (three registrations: `toy.null`, `toy.null-lots`, `toy.null-entry`) |

- **G-DUE.** slice-1's company with the Estonian pack and customer C (payment terms 14), slice-2/purchases' vendor V
  (payment terms 14). No binding record.
- **G-TOY-DUE.** A test module `toy.due-dates` registers rule providers on `finance.due-date`:

  | Provider | Answer |
  | --- | --- |
  | `toy.month-end` | The last day of the month of `previous` |
  | `toy.fixed-day` | Reads `toy-due-day/{company}:{party.kind}:{party.id}` (`ToyDueDay(int Day)`). None → `previous`. Else the first date ≥ `previous` whose day is `Day` (the month's last day when the month is shorter) |
  | `toy.before` | `DocumentDate` − 1 day |
  | `toy.too-far` | `DocumentDate` + 1000 days |
  | `toy.pass` | `previous` |
  | `toy.throws` | throws |
  | `toy.null` | a null result |
  | `toy.default-date` | `default(DateOnly)` |

  A second test module `toy.law` registers the statutory refinement `toy.cap-60` (`Refinement.Statutory`): for
  `Receivable`, min(`previous`, `DocumentDate` + 60 days); for `Payable`, `previous`.
- **G-NUM.** The orders givens (orders.md: Demo OÜ, the Estonian pack, locations MAIN and SHOP, customer C1), with
  the pack's series (SI `SI-`, SC `SC-`, PI `PI-`, SO `SO-`, …), width 0, and `number-series.prefixes/{A}` indexed
  (`Indexed` true, the pack's series as `Base` in pack order). No binding record.
- **G-TOY-NUM.** A test module `toy.numbering` registers rule providers on `numbering.series`:

  | Provider | Answer |
  | --- | --- |
  | `toy.yearly` | `{DefaultSeries}.{yyyy}` of `DocumentDate`, else of `PostingDate`; neither set → `previous`. A test provider only: per-year numbering is not shipped (decision 24) |
  | `toy.by-location` | Reads `toy-series/{company}:{LocationCode}` (`ToySeries(string Series)`) when `LocationCode` is set. None → `previous`; else `Series` |
  | `toy.other-kind` | `PM` for every kind |
  | `toy.bad-suffix` | `{DefaultSeries}.a b` |
  | `toy.legacy` | `SI.OLD` for `sales.invoice`; else `previous` |
  | `toy.null` | a null result |
  | `toy.empty` | `Series` "" |
  | `toy.pass` | `previous` |
  | `toy.throws` | throws |

- **G-CO.** As rule-bindings: person P with `setup.admin` binds; companies A and B with the same givens; agent G acts
  for P.

## Scenarios

### 1. Reservations: declarations and the default

| # | Given | When | Then |
| --- | --- | --- | --- |
| RDN1 | The shipped catalog | `GET /system/modules` for A | `Rules` has `manufacturing.reserve-material` (module `manufacturing`, `Provider` `built-in`, providers [`manufacturing.reserve-none`]), `finance.due-date` (module `finance`, no providers) and `numbering.series` (module `kernel`, no providers). Twelve rules in all: main's nine plus these three |
| RDN2 | The shipped catalog | Run the contracts generator | Schemas `manufacturing.reserve-material-request` (`company`, `trigger`, `orderNo`, `orderItemNo`, `startDate`, `dueDate`, `postingDate`, `componentLineNo`, `itemNo`, `locationCode`, `expectedQuantity`, `consumedQuantity`, `open`, `held`, `plannedLots`, `free`, `lots`) and `-result` (`lots`); `finance.due-date-request` (`company`, `side`, `party`, `documentDate`, `postingDate`, `currency`, `paymentTermsDays`, `command`) and `-result` (`dueDate`); `numbering.series-request` (`company`, `documentKind`, `defaultSeries`, `command`, `date`, `party`, `locationCode`, `currency`) and `-result` (`series`). The *Decision rules* page lists the three |
| RDN3 | Every given of MF234–MF241, MF250–MF252 and planning MRP76, no binding record | The same commands | The same outcomes, events (equal as records after removing `rule` when null), reservations, shortages and refusals as their expected results. Every `production.material-reserved` has `rule` null. A release, reopen or raising change gains `rule-binding/{A}:manufacturing.reserve-material@0` in its read set when it asks the rule for at least one line; one whose lines all have nothing open asks nothing and gains nothing (review m4) |
| RDN4 | G-RES | Release MO-91, then MO-92 | MO-91 line 1: reserved 30, no single lot, shortage 0. MO-92: reserved 2, shortage 28 (as MF240). Each read set has `rule-binding/{A}:manufacturing.reserve-material@0` once |
| RDN5 | G-RES | Release MO-93 | Line 1 reserves [K-4 2, any 28]: `production.material-reserved` quantity 30, lot null, shortage 0 |
| RDN6 | G-RES; MO-91 released alone (holds 30; MO-92 still a draft) | `production.change-order` MO-91 to 11 batches (33 m) | The rule is asked with trigger `change`, `Held` [any 30], `Free` 32: the line reserves 32, shortage 1 |
| RDN7 | RDN4 | `production.change-order` MO-91 to 9 batches (27 m) | The rule is not asked (lowering is draw-down): reserved 27, as MF237. The read set has no `rule-binding/{A}:manufacturing.reserve-material` stream |
| RDN8 | RDN4 | `production.close-order` MO-91; `production.reserve` MO-92 line 1 2 of K-4; `production.release-reservation` MO-92 line 1 | As today; none asks the rule |

### 2. Reservations: a bound provider

| # | Given | When | Then |
| --- | --- | --- | --- |
| RDN10 | G-RES, G-TOY-RES; P binds `manufacturing.reserve-material` to `toy.priority`; `toy-priority/{A}:MO-91` = Hold (version 1) | Release MO-91, then MO-92 | MO-91: reserved 0, shortage 30, `rule` toy.priority; the read set has the binding at version 1 and `toy-priority/{A}:MO-91@1`. MO-92: reserved 30, shortage 0, `rule` toy.priority (no record, so `previous`); the read set has `toy-priority/{A}:MO-92@0` |
| RDN11 | G-RES, G-TOY-RES; bound to `toy.lots-desc` | Release MO-91, then MO-92 | MO-91 holds [K-2 28, K-4 2] (K-4 taken first), `rule` toy.lots-desc. MO-92 holds [K-2 2], shortage 28 |
| RDN12 | G-RES; P binds `manufacturing.reserve-none` | Release MO-91; then `production.reserve` MO-91 line 1 30 | Release: reserved 0, shortage 30, `rule` manufacturing.reserve-none. The reserve: 30, `rule` null. This is the outside allocator's path (decision 12) |
| RDN13 | RDN10's binding, MO-91 released holding 0 | `production.change-order` MO-91 to 11 batches | Asked with trigger `change`: `toy.priority` answers `[]`. The line still holds 0, but its shortage moves from 30 to 33, so `production.material-reserved` is emitted (quantity 0, shortage 33, `rule` toy.priority) |
| RDN14 | G-CO: A bound as RDN10; B unbound with the same records | Release MO-91 in B | Reserved 30; the provider did not run in B |
| RDN15 | RDN10 committed | P binds `built-in`; read MO-91 | The stored reservation and its `rule` are unchanged: a binding change never re-reserves |
| RDN16 | Web (mock), RDN10 committed | Open the `production-order` records MO-91 and MO-92, in en and et | Line 1 of each shows *Reserved by rule: Toy priority* / *Reserveeris reegel: Toy priority* (the title of `toy.priority` on slot `manufacturing.reserve-material` in the metadata). A line with `reservedByRule` null shows nothing. With the metadata not listing `toy.priority`, the marker shows *Reserved by rule: toy.priority*. A provider of the same name on another slot is not used |
| RDN16b | RDN10 committed (company A, bound to `toy.priority`); a G-RES company B without a binding (RDN4) | Read the `production-order` record after each step: (1) RDN10; (2) `production.reserve` MO-92 line 1 2 of K-4; (3) MO-91 `production.change-order` to 9 batches; (4) `production.release-reservation` MO-92 line 1; (5) close MO-91, then reopen it; in B: RDN4 | (1) MO-91 and MO-92 line 1: `reservedByRule` toy.priority. (2) MO-92 line 1: null. (3) MO-91 line 1: toy.priority (MO-91 holds 0, so 27 open still raises and asks the rule, as RDN13). A lowering change of an order that holds more than its new open quantity draws down with `rule` null and clears the marker. (4) MO-92 line 1: null (no reservation line). (5) after close: null; after reopen: toy.priority. B: MO-91 and MO-92 line 1 null |
| RDN17 | G-RES; P binds `manufacturing.reserve-none`; MO-91 released (holds 0); `production.reserve` MO-91 line 1 20 | `production.change-order` MO-91 to 11 batches (33 m) | Asked with trigger `change`, `Held` [any 20]: `manufacturing.reserve-none` answers `Held`. The line still holds 20; shortage 13 (`production.material-reserved` quantity 20, shortage 13, `rule` manufacturing.reserve-none). What the outside allocator set stays (review M1) |

### 3. Reservations: refusals, missing provider, concurrency

| # | Given | When | Then |
| --- | --- | --- | --- |
| RDN20 | G-RES, bound to `toy.over-open` | Release MO-91 | `kernel.rule-result-invalid` (args `slot` manufacturing.reserve-material, `provider` toy.over-open, `problem` check 4's text). MO-91 stays a draft; nothing written |
| RDN21 | Bound to `toy.unknown-lot`; `toy.over-lot`; `toy.dup-lot`; `toy.seven-decimals`; `toy.null`; `toy.null-lots`; `toy.null-entry` | Release MO-91, once each | `kernel.rule-result-invalid` with checks 2, 3, 1, 1 and 1's texts; `toy.null` (a null result) is `kernel.rule-provider-failed` (RBE16); `toy.null-lots` and `toy.null-entry` are `kernel.rule-result-invalid` with check 1's text; never an exception |
| RDN22 | Bound to `toy.throws` | Release MO-91 | `kernel.rule-provider-failed` (args `slot`, `provider`); the exception's text is not in the refusal |
| RDN23 | RDN10; the catalog rebuilt without `toy.reservations` | Release MO-92; close MO-91 (released before); `production.reserve` MO-91 line 1 2 | Release: `kernel.rule-provider-missing` (args `slot`, `provider` toy.priority; suggests `rule-binding.set`). The close and the reserve commit: neither asks the rule |
| RDN24 | RDN10 on PostgreSQL | MO-91's release reads `toy-priority/{A}:MO-91@1`; before it commits, the record moves to not Hold (version 2) | The release conflicts and reruns; MO-91 reserves 30 |
| RDN25 | G-RES unbound, on PostgreSQL | Release MO-91 and MO-92 concurrently | As MF240: both commit, serialised on the stock stream; the first takes 30 |
| RDN26 | RDN10, RDN11, RDN12 committed | Re-simulate each committed command at its recorded read versions; replay the log | The same decisions, `rule` included; the same order and stock states |
| RDN27 | Agent G (for P) | `rule-binding.set` `manufacturing.reserve-material` `manufacturing.reserve-none` | `rule-binding.needs-person` (RB30) |
| RDN28 | G-RES; bound to `toy.priority`, `toy-priority/{A}:MO-91` = Hold; MO-91 released (holds 0); `production.reserve` MO-91 line 1 20 | `production.change-order` MO-91 to 11 batches | `toy.priority` answers `[]` while the line holds 20: `kernel.rule-result-invalid` (`problem` "A change may not lower what the line already holds."). The change is refused; nothing written (review M1) |

### 4. Due dates: the default

| # | Given | When | Then |
| --- | --- | --- | --- |
| RDN40 | Every given of slice-1 V1–V7, slice-2/purchases P21–P41, the project and contract billing scenarios that post invoices, and the e-invoice purchase proposal scenarios, no binding record | The same commands | The same outcomes, events (equal as records after removing `dueDateRule` when null), numbers and refusals. Commands without a due date gain `rule-binding/{company}:finance.due-date@0` in their read set; commands with one do not |
| RDN41 | G-DUE | V1: `sales.post-invoice` for C, posting date 5 Nov, no due date | SI-1 due 19 Nov, `paymentTermsDays` 14, `dueDateRule` null. The read set has `rule-binding/{A}:finance.due-date@0` (and, as every numbered command, `rule-binding/{A}:numbering.series@0`, RDN80) |
| RDN42 | G-DUE | P21: `purchase.post-invoice` for V, invoice date 3 Nov, posting 5 Nov, no due date | PI-1 due 17 Nov, `paymentTermsDays` 14, `dueDateRule` null |
| RDN43 | G-DUE | V1 with `dueDate` 30 Nov | Due 30 Nov, `paymentTermsDays` null. The read set has no `rule-binding/{A}:finance.due-date` stream (P41); it still has `rule-binding/{A}:numbering.series@0` (RDN80) |
| RDN44 | G-DUE | V5 (no lines); P33 (no lines) | Refused as today; the rule is not asked and no number is drawn |

### 5. Due dates: a bound provider and refinements

| # | Given | When | Then |
| --- | --- | --- | --- |
| RDN50 | G-DUE, G-TOY-DUE; P binds `finance.due-date` to `toy.month-end` | V1; P21 | SI-1 due 30 Nov, `paymentTermsDays` 14, `dueDateRule` toy.month-end. PI-1 due 30 Nov, `dueDateRule` toy.month-end. Explain of SI-1's receivables line shows the payment terms fact (14) and *Due date rule: Toy month end* |
| RDN51 | G-DUE, G-TOY-DUE; bound to `toy.fixed-day`; `toy-due-day/{A}:customer:{C}` = 25 (version 1) | V1; then P21 | SI-1 due 25 Nov; the read set has `toy-due-day/{A}:customer:{C}@1`. PI-1 due 17 Nov (no record for V, `previous`), `dueDateRule` toy.fixed-day |
| RDN52 | RDN50's binding | V1 with `dueDate` 20 Nov | Due 20 Nov, `dueDateRule` null; the provider did not run |
| RDN53 | G-DUE, `toy.law` installed, unbound; C's payment terms 90 (`customer.update`) | V1 | Built-in 3 Feb 2027, capped by `toy.cap-60` to 4 Jan 2027. `paymentTermsDays` 90, `dueDateRule` null |
| RDN54 | RDN53, bound to `toy.month-end` | V1 | `toy.month-end` gives 28 Feb 2027; the statutory refinement runs after it: 4 Jan 2027, `dueDateRule` toy.month-end |
| RDN55 | RDN53 | V1 with `dueDate` 3 Feb 2027 | Due 3 Feb 2027: an explicit due date asks no rule, so no refinement runs. A localization enforces a legal limit on explicit dates with a command validator (decision 22) |
| RDN56 | G-CO: A bound as RDN50, B unbound | V1 in B | Due 19 Nov; the provider did not run in B |
| RDN57 | Contract billing in A (bound as RDN50) of a contract of C, billing date 5 Nov | `contract.bill-period`, whose `sales.post-invoice` step has no due date | Due 30 Nov, `dueDateRule` toy.month-end. `project.invoice-time-and-expenses` with `dueDate` 1 Dec posts due 1 Dec, no marker. The same without `dueDate` (null is forwarded, review m6): asked, due 30 Nov, `dueDateRule` toy.month-end |
| RDN58 | Web (mock), RDN50 committed | Open the `sales-invoice` SI-1 and the `purchase-invoice` PI-1, in en and et | *Due date rule: Toy month end* / *Maksetähtaja reegel: Toy month end* under the due date (the title of `toy.month-end` on slot `finance.due-date`). RDN41's invoice (`dueDateRule` null) shows none. With the metadata not listing `toy.month-end`, *Due date rule: toy.month-end* |
| RDN58b | G-CO: A bound as RDN50, B unbound | Read the records of: V1 and P21 in A; V1 with `dueDate` 20 Nov and P21 with `dueDate` 30 Nov in A; V1 and P21 in B | The first two: `dueDateRule` toy.month-end. The others: null |
| RDN59 | RDN57's contract and project, `finance.due-date` bound to `toy.throws`; then the catalog rebuilt without `toy.due-dates` | `contract.bill-period`; `project.invoice-time-and-expenses` without `dueDate` | The `sales.post-invoice` step is refused `kernel.rule-provider-failed`, then `kernel.rule-provider-missing`. The whole plan is refused: no invoice, the period stays unbilled, the project entries stay open, no number drawn. The same holds when `contract.run-billing` bills the period. After P binds `built-in`, running the same billing again (a new command id) posts the invoice due 19 Nov (review m7) |

### 6. Due dates: refusals, missing provider, simulation

| # | Given | When | Then |
| --- | --- | --- | --- |
| RDN60 | Bound to `toy.before` | V1 | `kernel.rule-result-invalid` (args `slot` finance.due-date, `provider` toy.before, `problem` "The due date must not be before the document date."). No number drawn: the next invoice still gets SI-1 |
| RDN61 | Bound to `toy.too-far` | P21 | `kernel.rule-result-invalid` (`problem` "The due date must be at most 999 days after the document date.") |
| RDN62 | Bound to `toy.throws`; to `toy.null`; to `toy.default-date` | V1 | `kernel.rule-provider-failed` twice (a throw; a null result, RBE16); then `kernel.rule-result-invalid` (check 1's text), never an exception |
| RDN63 | RDN50; the catalog rebuilt without `toy.due-dates` | V1; V1 with `dueDate` 20 Nov | First: `kernel.rule-provider-missing`; nothing drawn. Second: commits |
| RDN64 | RDN50 | Simulate V1, then execute | The simulation shows SI-1 (preview) due 30 Nov with `dueDateRule`, the same read set, and writes nothing; execute commits exactly that |
| RDN65 | RDN51 on PostgreSQL | V1 reads `toy-due-day/{A}:customer:{C}@1`; before it commits the record moves to 28 | V1 reruns and is due 28 Nov |
| RDN66 | RDN41, RDN50, RDN51 committed | Re-simulate each at its read versions | The same due date and `dueDateRule`: the decided command still has no due date, so the rule is asked again with the same reads |
| RDN67 | Agent G (for P) | `rule-binding.set` `finance.due-date` `toy.month-end` | `rule-binding.needs-person` |

### 7. Numbering: the kernel's families

| # | Given | When | Then |
| --- | --- | --- | --- |
| RDN70 | G-NUM | `number-series.define` `SI.2026`, prefix `SI-2026-`, width 0 | Defined. `number-series.prefixes/{A}` gains [`SI.2026`, `SI-2026-`, `Member`]. The read set has `number-series.definition/{A}:SI.2026@0` and the prefixes record |
| RDN71 | RDN70 | Define `SI.SHOP` with prefix `SI-`; `SI-0`; `PI-`; `PI-7`; `SI-2026-`; `SI-2026-1`; then `SI-S` | `number-series.prefix-collides` (`prefix`, args `series` SI, SI, PI, PI, SI.2026, SI.2026): `PI-` collides across families, because purchase invoice PI-1 and a member's PI-1 would share an open item (review B1). `SI-S` is defined |
| RDN72 | G-NUM | Define codes `SI.`, `.X`, `SI.a b`, `SI.a.b`, `SI.` + 21 characters | `number-series.invalid-code` (`code`) each time |
| RDN73 | A company indexed with no series (`Indexed` true, empty) | Define `XX.1` prefix `Y1`; then the base `XX` with prefix `Y`; then the base `ZZ` with prefix `Y1` | The member is defined (no base yet). `XX` is refused `number-series.prefix-collides` (args `series` XX.1). `ZZ` is refused too (it collides with the member). With prefix `Z`, `XX` is defined |
| RDN74 | The Estonian pack applied to a new company (S2) | `company.create`, then the pack's `number-series.define` commands | The host indexes the new company (`Indexed` true, empty). Each define emits today's event and adds its series to the prefixes record as `Base`. The simulation lists the prefixes record among the records it writes |
| RDN75 | G-NUM on PostgreSQL | Define `SI.A` (prefix `A-`) and `SO.B` (prefix `A-`) concurrently | One commits. The other reruns against the new prefixes record and is refused `number-series.prefix-collides`: two families, one company |

### 8. Numbering: the default and a bound provider

| # | Given | When | Then |
| --- | --- | --- | --- |
| RDN76 | A company created before this change with series SI (`SI-`) and `SI.OLD` (prefix `OLD-`, defined when "." had no meaning); no prefixes record | The host starts | It runs `number-series.index-prefixes`: the record lists SI as `Base` and SI.OLD as `Legacy`, `Indexed` true. Before that, defining `SI.NEW` was refused `number-series.prefixes-not-indexed` (`code`) |
| RDN77 | RDN76, P binds `numbering.series` to `toy.legacy` (G-TOY-NUM) | `sales.post-invoice` | `kernel.rule-result-invalid` (`problem` "The series is not a checked member of the family."): a legacy code is never a rule's answer (review B1b). Nothing drawn |
| RDN78 | A company whose prefixes record is not indexed | `number-series.index-prefixes` run by a person | Refused, as every system-only command is for a person (internal-commands IC10–IC12) |
| RDN80 | Every given of slice-1 K6, V1–V7, slice-2/purchases P21–P41, orders OR10–OR22 and OR100–OR107, payments, manufacturing MF50–MF116 and planning MRP70–MRP89, no binding record | The same commands | The same numbers, events and refusals. Each command that draws a number gains `rule-binding/{company}:numbering.series@0` in its read set; a command refused before it draws gains nothing |
| RDN81 | G-NUM, G-TOY-NUM, RDN70 (`SI.2026` defined); P binds `numbering.series` to `toy.yearly` | V1 (posting 5 Nov 2026) | SI-2026-1. The audit record's numbers: series `SI.2026`, sequence 1. The read set has `rule-binding/{A}:numbering.series@1` and `number-series.prefixes/{A}` (the answer is not the default), and `rule-binding/{A}:finance.due-date@0`. SI's counter does not move |
| RDN82 | RDN81 | V4: `sales.post-credit-memo` for SI-2026-1 (SC.2026 not defined) | Refused `kernel.rule-result-invalid` (`problem` "The series is not a checked member of the family."): SeriesFor finds no SC.2026 in the prefixes record. Nothing written, nothing drawn. After `number-series.define` `SC.2026` (prefix `SC-2026-`) it commits as SC-2026-1 |
| RDN83 | RDN81 | `customer.create` (no date) | Numbered from C (`previous`), as unbound |
| RDN84 | G-NUM, G-TOY-NUM; `SO.SHOP` defined with prefix `SO-SHOP-`; `toy-series/{A}:SHOP` = `SO.SHOP` (version 1); bound to `toy.by-location` | `sales.create-order` at SHOP; then at MAIN | SO-SHOP-1, with `toy-series/{A}:SHOP@1` and `number-series.prefixes/{A}` in the read set; then SO-1, with `toy-series/{A}:MAIN@0` and no prefixes read (the answer is the default) |
| RDN85 | RDN84, 50 orders at SHOP and 50 at MAIN created concurrently on PostgreSQL, with retries | — | SO-SHOP-1…SO-SHOP-50 and SO-1…SO-50: no gaps, no duplicates (K6 per series) |
| RDN86 | Bound to `toy.other-kind`; `toy.bad-suffix`; `toy.null`; `toy.empty` | V1 | `kernel.rule-result-invalid` (`problem` the check's text) for each, except `toy.null` (a null result): `kernel.rule-provider-failed` (RBE16). Never an exception. Nothing drawn |
| RDN87 | Bound to `toy.throws` | V1 | `kernel.rule-provider-failed`; nothing drawn |
| RDN88 | RDN81; the catalog rebuilt without `toy.numbering` | V1; then P binds `built-in`; V1 again | First: `kernel.rule-provider-missing`. Then SI-1 |
| RDN89 | RDN84 on PostgreSQL | An order at SHOP reads `toy-series/{A}:SHOP@1`; before it commits the record moves to `SO` (version 2) | The order reruns and is numbered SO-1 |
| RDN90 | RDN84 on PostgreSQL | Two orders at SHOP commit concurrently, so phase 2 finds only the SO.SHOP number read changed | The second reruns under the series lock and is numbered SO-SHOP-2: the same series, the next sequence |
| RDN91 | RDN81 | Simulate V1, then execute | The preview is SI-2026-1 and nothing is written; execute draws SI-2026-1 |
| RDN92 | G-CO: A bound as RDN81, B unbound | V1 in B | SI-1; the provider did not run in B |
| RDN93 | RDN81, `issuedNo` on a sales invoice | `sales.post-invoice` with `issuedNo` `SI-2026-7`; then `si-2026-7` | Refused `sales.issued-no-series-number` (args `series` SI.2026) both times: decision 25 covers every member of the SI and SC families, and the comparison is case-insensitive (`IssuedNumbers.IsSeriesNumber`) |
| RDN94 | Agent G (for P) | `rule-binding.set` `numbering.series` `toy.yearly` | `rule-binding.needs-person` |
| RDN95 | The product code | Build | `Decision.WithNumber` and `WithNumbers` take only `ChosenSeries` outside the kernel and `NewDay.Kernel.Testing`; only `SeriesFor` creates one. A handler that passes a string does not compile (review m3) |

### 9. Numbering: who may define series (decision 26, Villem 9 Dec 2026)

Agent G acts for P (G-CO) with `setup.admin` and gives a reason (provenance-and-activity-log PV22) unless a scenario
says otherwise. "Refused `number-series.needs-person`" means: field as decision 26, rule `person-required`, no
suggestion, an empty read set, nothing written, no number drawn, and `number-series.prefixes/{A}` unchanged. Here an
agent's simulation and execution differ by design (decision 26, as provenance-and-activity-log PV20 and PV21): the
simulation is the person's plus a warning. Steps are counted from 0.

| # | Given | When | Then |
| --- | --- | --- | --- |
| RDN106 | RDN70 committed (`SI.2026`), then `SI.2027` (prefix `SI-2027-`) and `SO.SHOP` (prefix `SO-SHOP-`) defined; RDN76's company (legacy `SI.OLD`); a company whose prefixes record is not indexed | Read `number-series.list` (default order) and the `number-series` record `SI.2026` | Rows in code order: … `SI`, `SI.2026`, `SI.2027`, … `SO`, `SO.SHOP` …; `family` SI for SI.2026 and SI.2027, SO for SO.SHOP, null for every base. In RDN76's company `SI.OLD` has `family` null. In the unindexed company every `family` is null and the read succeeds. The record of `SI.2026` has `family` SI. The grid view lists the column `family` after `code` |
| RDN107 | Web (mock), RDN106's list | Open *Setup → Number series*, in en and et | The column *Family* / *Pere* shows SI for SI.2026 and SI.2027 and SO for SO.SHOP, empty for bases; rows appear in the order the read gives |
| RDN96 | The shipped catalog | Run the contracts generator; `GET /me/commands` for P and for G | `number-series.define` is in the REST, MCP and UI metadata contracts with scope `setup.admin`. Its form carries the code hint and the `lastSequence` hint (*Labels*). Both P's and G's commands include it. `number-series.index-prefixes` is still offered on none of them. The error `number-series.needs-person` is in the error catalog with its en and et texts |
| RDN97 | G-NUM | G executes `number-series.define` `RC`, prefix `RC-`, width 0, `lastSequence` 0 (REST `POST /commands/number-series.define`; MCP `execute`) | Defined, with the same event and prefixes record as P's define. The audit record's actor is G on behalf of P. The first draw from RC is RC-1 |
| RDN98 | G-NUM | G executes `SI.2026`, prefix `SI-2026-`, width 0 | Refused `number-series.needs-person` (field `code`) |
| RDN99 | G-NUM | G executes `RC` (prefix `RC-`) with `lastSequence` 41; then `SI.2026` (prefix `SI-2026-`) with `lastSequence` 5 | Both refused `number-series.needs-person`: the first with field `lastSequence`, the second with field `code` (the member is named first) |
| RDN100 | G-NUM | G simulates RDN98's and RDN99's commands | Each simulation succeeds with exactly the events, read set and records of P's simulation of the same command (for `SI.2026`, RDN70's) and writes nothing. Step 0's warnings end with `number-series.needs-person` (the same field and rule as RDN98 and RDN99). A command P's simulation refuses is refused with the same error in G's simulation, and the refused step still carries the warning: `SI.SHOP` with prefix `SI-` gives `number-series.prefix-collides` (RDN71), `SI.` gives `number-series.invalid-code`. G's execution of either is refused `number-series.needs-person`. P's simulations carry no such warning |
| RDN101 | G-NUM | P executes RDN98's and RDN99's commands; a plugin actor executes `SI.2027` (prefix `SI-2027-`); a system actor executes `TS.1` (prefix `TS1-`) with `lastSequence` 9 | Each in its own G-NUM world, P's commit: `SI.2026` as RDN70; RC's first draw is RC-42; `SI.2026` with `lastSequence` 5 draws SI-2026-6. The plugin's is refused `number-series.needs-person` (field `code`). The system actor's is defined |
| RDN102 | G-NUM | G runs a plan (MCP `execute_plan`; REST plan) [`RC` prefix `RC-` `lastSequence` 0, then `SI.2026` prefix `SI-2026-`] | The plan is refused at step 1 with `number-series.needs-person`; RC is not defined either (one plan, one transaction). Simulated, the plan succeeds with the warning on step 1 only |
| RDN103 | G-NUM; A's policy: actor kind agent, command `number-series.*`, approval required | (a) G executes `RC` (`lastSequence` 0); Q, a second person with `setup.admin`, approves it (P may not approve what G asked for P, policy-engine PE59). (b) G executes `SI.2026`. (c) G simulates `SI.2026`. (d) An approval stored as a fixture, requested by G, holding `SI.2026` (prefix `SI-2026-`); Q runs `approval.approve` | (a) RC waits for approval and is defined when Q approves (it runs as G, allowed). (b) Refused `number-series.needs-person` at submission; no approval and no pending command stored. (c) The simulation shows the approval it would request, and step 0 carries the warning. (d) The approval's run is refused `number-series.needs-person` (checked as G, the requester, not Q); nothing of the run is written and `SI.2026` is not defined |
| RDN103b | G-NUM; A's policy: agent, `number-series.*`, suggest only | G executes `SI.2026` | `policy.suggest-only`, as for every plan under that rule; nothing written |
| RDN103c | G-NUM | G saves an enabled schedule (run as G) whose step is `number-series.define` `SI.2026`; its occurrence runs | The occurrence is refused `number-series.needs-person` and recorded as refused; `SI.2026` is not defined |
| RDN104 | A test module `toy.series-steps` whose sync reactor follows its command `toy.series-step` with `number-series.define` of the code, prefix and `lastSequence` in the command | G executes `toy.series-step` (`TP`, `TP-`, 0); then (`TP.1`, `TP1-`, 0); then (`TQ`, `TQ-`, 3). P executes the last two | G: the first commits; the second and third are refused `number-series.needs-person` (fields `code` and `lastSequence`), the follow-up checked like a submitted command; nothing of either plan is written. P: both commit. The Estonian pack applied by G to a new company (RDN74's steps, bases with `lastSequence` 0) commits as before |
| RDN105 | Web (mock), P with `setup.admin`; then a session without `number-series.define` | Open *Setup → Number series* | P sees *Define number series* / *Määra numbriseeria*; it opens the generated form of `number-series.define`, whose code field shows the code hint and whose last sequence field shows its hint; *Simulate*, then *Execute*, as every command form. The other session sees no such action |

## Invariants (property-tested)

Over random worlds of each kind: production orders with planned lots, several lots per item and location, releases,
reopens, raising and lowering changes, consumptions and counts; invoices with and without due dates, parties with
random terms; documents of every kind with random dates, parties, locations and currencies; random family
definitions; and random bindings to the toy providers, valid and invalid, in memory and on PostgreSQL:

| # | Property |
| --- | --- |
| RDN200 | **No binding, no change: reservations (golden).** With no binding record and no refinement, every release, reopen and change gives the same events (`production.material-reserved` and `stock.reservation-changed`), compared as canonical JSON after removing `rule` when null, as the code before this change. The oracle is golden data, not a code copy (as BER100): before the implementation changes anything, the test author runs today's commands as a black box on 300 generated worlds (seeds 1–300), with several component lines of one item, planned lots that repeat a lot, lots fully reserved by other orders and zero-free locations, and commits `tests/NewDay.Modules.Manufacturing.Tests/ReservationRules/Golden/rdn200-pre-549.txt.gz`. Regeneration only behind `NEWDAY_UPDATE_RDN200_GOLDEN=1`, which CI never sets, and refused once Manufacturing declares the slot. Read sets: the golden set plus `rule-binding/{company}:manufacturing.reserve-material` only |
| RDN201 | **The built-in reservation passes its check and never over-reserves.** For every gathered request, `BuiltIn(request)` passes `Check`. Under every provider and sequence, per stock stream 0 ≤ reserved ≤ on hand, in total and per lot (I-M8) |
| RDN202 | **No order loses a reservation to another order's rule, and a change never lowers a line.** A release, reopen or change of order O changes no reservation of another order. A change asked of the rule never leaves a lot below what the line held before it |
| RDN203 | **No binding, no change: due dates.** With no binding and no refinement, every invoice without a due date is due `DocumentDate + PaymentTermsDays`, and every posted event equals today's after removing `dueDateRule` when null |
| RDN204 | **Due dates are checked.** Every posted due date is ≥ the document date. One the rule gave is at most 999 days after it. An explicit one is exactly what was given |
| RDN205 | **No binding, no change: numbering.** With no binding, every command draws from its site's default series, with the same numbers as today |
| RDN206 | **Gapless and unique per series under every binding.** For every series, the drawn sequences are 1…n with no gap and no duplicate, under concurrency and retries, whatever bindings and family members are used (extends K6) |
| RDN207 | **Unique in the company.** No number drawn from a member equals any number any other series of the company has drawn or can draw; in particular no two open items share a document number because of a rule (review B1) |
| RDN208 | **Members never collide.** For every company, no `Member` prefix in `number-series.prefixes/{company}` collides, as defined in *Model*, with any other prefix in it; and the record lists every defined series once it is indexed |
| RDN209 | **The answer stays in the family.** Every drawn number's series is the site's default or a `Member` of its family listed in the prefixes record; never a `Legacy` code (review B1b) |
| RDN210 | **The binding and provider reads are in what decided.** Every committed command that asked one of the three rules has the slot's binding stream and every stream its provider read in its read set; changing any before commit reruns it |
| RDN211 | **Markers are derived.** `rule` and `dueDateRule` are R exactly when the rule was asked and the binding at the command's read versions named R (not `built-in`) |
| RDN212 | **Simulate is execute; replay is stable.** Simulating gives the events, read set and number preview that execute commits, for an actor the kernel lets execute (decision 26 and the reason rule excepted). Re-simulating a committed command at its read versions gives the same decision, markers included |
| RDN213 | **Companies are independent.** A binding or provider record in company A never changes a reservation, due date or series in company B |
| RDN214 | **Checked or refused.** Every command commits or is refused with a code of *Errors* or one it gives today; it never throws. This includes the `toy.null` providers of each slot (null results, null lists and entries, empty series, `default(DateOnly)`; review m2) |
| RDN215 | **Only a person defines members and continued series** (decision 26). Over random defines (base or member codes, valid or invalid, `lastSequence` 0 to 1000; a null code never reaches the kernel, because the contract refuses it, and `PersonRequired` treats it as not a member) by random actors (person, agent with a reason, plugin, system), submitted alone, in plans, as sync-reactor follow-ups and as schedule occurrences: an execution by an agent or plugin of a code containing "." or a `lastSequence` above 0 is refused `number-series.needs-person` and writes nothing; every other execution gives P's outcome (the same events, records and numbers; the audit actor is the caller's). A simulation by any actor gives exactly P's simulation, plus the warning on that step in the first case (also when the step is refused). Nothing throws |

## Labels (en / et)

| Key | en | et |
| --- | --- | --- |
| `manufacturing.reserve-material` | Material reservation | Materjali reserveerimine |
| … description | What a production order's component line reserves when the order is released, reopened or its quantity raised. Built-in: its planned lots first, then any lot, up to what is open and free. | Mida tootmistellimuse komponendirida reserveerib, kui tellimus väljastatakse, taasavatakse või selle kogust suurendatakse. Sisseehitatud reegel: esmalt plaanitud partiid, siis mis tahes partii, kuni avatud ja vaba koguseni. |
| `manufacturing.reserve-none` | Reserve nothing automatically | Ära reserveeri automaatselt |
| … description | Release reserves nothing; a person or an outside planner sets reservations with *Reserve material*. | Väljastamisel ei reserveerita midagi; reserveeringud teeb inimene või väline planeerija käsuga *Reserveeri materjal*. |
| `finance.due-date` | Due date | Maksetähtaeg |
| … description | The due date of an invoice posted without one. Built-in: the document date plus the party's payment terms. | Ilma maksetähtajata sisestatud arve maksetähtaeg. Sisseehitatud reegel: dokumendi kuupäev pluss osapoole maksetingimuse päevad. |
| `numbering.series` | Number series choice | Numbriseeria valik |
| … description | Which number series a new document draws from. Built-in: the document's default series. | Millisest numbriseeriast uus dokument numbri saab. Sisseehitatud reegel: dokumendi vaikeseeria. |
| reservation marker | Reserved by rule: {title} | Reserveeris reegel: {title} |
| due date marker, explain fact | Due date rule: {title} | Maksetähtaja reegel: {title} |
| `number-series.prefix-collides` | The prefix can give the same numbers as series {series}. | Eesliide võib anda samu numbreid kui seeria {series}. |
| `number-series.prefixes-not-indexed` | The company's number series are being indexed; try again in a moment. | Ettevõtte numbriseeriaid indekseeritakse; proovi hetke pärast uuesti. |
| series code hint | A code like SI.2026 is a member of series SI's family; a number rule may choose it. | Kood kujul SI.2026 kuulub seeria SI perre; numbrireegel võib selle valida. |
| last sequence hint | The last number already used; the first new number follows it. Above 0, only a person can define the series. | Viimane juba kasutatud number; esimene uus number tuleb selle järel. Kui see on nullist suurem, saab seeria määrata ainult inimene. |
| `number-series.needs-person` | Only a person can define a family member or a series that continues after a number above 0. | Pereliiget või seeriat, mis jätkub nullist suurema numbri järel, saab määrata ainult inimene. |

## For Villem

The coordinator ruled on the spec's five open questions on 8 Dec 2026 (decisions 21–25). One touches law:

1. **Decided, Villem to confirm: an explicit `dueDate` wins in the core (decision 22).** A statutory limit on payment
   terms (for example a maximum number of days) is enforced by a localization's `ICommandValidator` on
   `sales.post-invoice` and, where the law concerns it, `purchase.post-invoice`. A statutory refinement of
   `finance.due-date` covers due dates the rule gives. No validator, Estonian or other, is built now.

## Changes to other specs

- **manufacturing.md**, *Material reservations*: "`production.release-order` reserves, per component line, min(expected
  − consumed, available)" becomes "reserves by `manufacturing.reserve-material`, whose built-in rule does that". The
  same for reopen and for raising on `production.change-order`. `production.material-reserved` gains `rule`. MF234,
  MF237 and MF240 are the built-in rule's scenarios, unchanged. The *Reversals* sentence about re-reserving is noted as
  not built (*Known limits*).
- **planning.md** P3: "`production.release-order` (and `reopen-order`) reserves each planned lot …" is the built-in
  rule of `manufacturing.reserve-material`. MRP76 is unchanged.
- **slice-1.md** §5 and **slice-2/purchases.md** §4: an invoice without a due date is due by `finance.due-date`, whose
  built-in rule is the document date plus the party's terms. P41 is unchanged. The posted events gain `dueDateRule`.
- **slice-1.md** §1 (K6) and §3 (S2): every number is drawn from the series `numbering.series` answers; the built-in
  answer is today's series. `number-series.define` gains families (*Model* §3).
- **issued-numbers-and-annex-warnings.md** decision 4: it covers every member of the SI and SC families, compared
  case-insensitive as today (decision 25).
- **ADR 0003** item 6: `number-series.define` gains families and the company prefixes record;
  `number-series.index-prefixes` is a new system-only kernel command. Item 7 is unchanged: per-year series and the
  yearly-restart counter stay a later change (decision 24).
- **slice-1.md** S2: the pack's simulation also lists `number-series.prefixes/{company}` (RDN74). This changes an
  approved test, so the implementation PR needs `villem-approved`.
- **ADR 0041** item 8: items 5, 6 and 9 link this spec.
- **rule-bindings.md §6**, **price-rules.md** PR1 and **bank-entry-rules.md** BER1: the shipped catalog lists twelve
  rules. `SystemModulesHostTests` (line 38, the exact rule names) and `PriceRulesContractTests.PR1` (the count) change
  with the implementation PR, which therefore needs `villem-approved` (process.md, *Approved tests*). So does any
  approved test that asserts an exact read set of a command that now reads a binding; the implementation PR lists them.
- **docs/system**: `architecture.md` (the slot table, the count of declared slots, the decision rules list);
  `components/Kernel.md` (the slot, `SeriesFor`, families); `components/Modules.Manufacturing.md`,
  `Modules.Finance.md`, `Modules.Sales.md`, `Modules.Purchasing.md`; `components/Web.md` (the markers, the series
  list); the generated reference.

## Known limits

- **First come, first served between orders** stays (decision 21). A rule can hold stock back, not take it.
- **Lowering a reservation is not a rule yet.** Draw-down on consumption, cuts on counts and the lowering branch of a
  change keep their fixed order (ADR 0041 item 10).
- **Consumption reversals do not re-reserve** at main 97c4ff59, although manufacturing.md says they do. This spec does
  not add it.
- **`production.reserve` sets one lot per command.** An outside allocator cannot give a line two lots.
- **The due-date request has no amount**: terms that depend on the invoice total need the provider to read the
  document's lines itself, which it cannot before posting. A later change can add the total.
- **An explicit due date skips refinements** (decision 22); a localization's command validator covers it.
- **The due-date marker names the bound provider only.** A statutory refinement that moved the date is not named
  (RDN53); the explainer still shows the terms and the date.
- **No marker on numbered documents** (decision 20).
- **Payment references follow the number's digits.** The Estonian pack builds a payment reference from the digits of
  the document number, so a member such as `SI.2026` (`SI-2026-1`) and a series whose numbers have the same digits
  (`SI-20261`) get the same reference, and bank matching by reference becomes ambiguous (review m1; one reason for
  decision 24). A company that defines members should choose prefixes whose digits cannot meet; the prefix check does
  not look at digits inside prefixes.
- **Defining a member waits for the index.** Until the host has indexed a company's series, a member definition is
  refused `number-series.prefixes-not-indexed` (RDN76).
- **One provider answers every document kind.** A company that wants per-year invoice series and per-shop order
  series needs one provider that does both.
- **No tenant allow-list yet** (rule-bindings decision 15): any installed provider can be bound.

## Not in this spec

- Moving reservations between orders, and the reservation cut and draw-down order (ADR 0041 item 10).
- A `lots` list on `production.reserve`.
- Payment terms as master data (instalments, early-payment discounts, end-of-month terms as a setting), dunning, and
  due dates on credit memos.
- A shipped statutory refinement of `finance.due-date`.
- Per-year numbering: a shipped provider, or the yearly-restart counter ADR 0003 item 7 plans (decision 24).
- An explicit `series` member on commands, and renumbering.
- The Wasm adapter (ADR 0041 item 5).
