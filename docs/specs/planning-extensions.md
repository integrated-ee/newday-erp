# Planning extensions: replaceable planning rules and external proposals (#549)

**Goal.** ADR 0041 applied to planning (MRP, `docs/specs/planning.md`), before MRP P3 ships. A company can:
- keep the built-in planning rules;
- bind any one of them to another provider (its own .NET module today, a Wasm plugin later);
- let an outside planning system (an APS, an optimiser, an agent with a solver) do the whole plan and hand in the
  proposals.

The outside plan goes through the same validation, simulation and person-only acceptance as the built-in plan.

**Status.** Draft by the orchestrator's spec agent, 5 Dec 2026, for Villem's approval with ADR 0041 and
[rule-bindings](rule-bindings.md), which this spec builds on. Revised the same day after the spec review of PR #550.
That revision moved the cut-candidate order and the cut-material use of the sourcing rule into a later amendment
(M9), and replaced the separate external command with fields on `planning.save-proposals` (minor 9).

**Issues.** #549 (this work), #492 (planning), #548 (P2). Amends `planning.md`; the amendments are made in this PR
(*Changes to other specs*).

**Design doc.** *Purpose*: "Matching, MRP, bank reconciliation and policies are deterministic and still produce
proposals". Every rule here stays deterministic, and a replaced rule is as deterministic as the built-in one (ADR 0041
item 2). An outside plan is a proposal, accepted by a person, as the design doc's *UI, Purchaser* describes for MRP's
planned orders.

Notation and givens as in `planning.md` (**G-PLAN**, **G-SOURCING**, `asOf` 7 Dec, location PLANT). Every command
scenario is also simulated: the simulation returns exactly what execute writes and writes nothing.

## Increments

| Increment | Content | Needs | Scenarios |
| --- | --- | --- | --- |
| **X1: planning rules** | Four slots, declared by Planning as decision rules. The planner asks them through a read-side rule session with prefetch. Basis and refusals | rule-bindings (kernel); planning P1 | PX1–PX29 |
| **X2: external proposals** | `source` and `externalRef` on `planning.save-proposals`; origin, actor and the validity re-check on the set record; the stale check's rule warnings | **P3** (`planning.save-proposals`, the set record, `planning.accept-proposals` and its reactor) | PX30–PX44 |
| **X3: cut step extension points** | `planning.cut-candidate-order`; the cut step asks `planning.sourcing-choice` and `planning.lot-size` and passes each candidate's `planning.supply-order` rank (*X3: cut step extension points*) | P2 (#548) and P3 on main | PX45–PX69, PX106–PX108 |

X1 lands before P3 and needs nothing from P2 or P3. X2 ships in P3's PR or the PR right after it.

## Decisions

These are the orchestrator's decisions under Villem's delegation (5 Nov). Each is logged on #194 with this spec's PR.

1. **[orchestrator] Four planning decision rules now, a fifth with P2.** Planning declares, with
   `IModuleBuilder.DecisionRule`:
   - `planning.sourcing-choice`
   - `planning.demand-order`
   - `planning.supply-order`
   - `planning.lot-size`

   Each built-in rule is exactly today's code (cited below), moved into the slot's initial function. `PlannerVersion`
   does not change, because the plan does not change. `planning.cut-candidate-order` follows in X3 (M9; *X3: cut step
   extension points*, decision PX3-1).
2. **[orchestrator] A rule answers with an index, a permutation or a bounded quantity, never new data.**
   - A choice is the index of one of the candidates the planner offers (or none).
   - An order is a permutation of the entries offered.
   - A lot size is a quantity checked against what the proposal serves, with an upper bound.

   A provider therefore cannot invent supply, skip a demand or take a lot twice. Every planning invariant of
   `planning.md` holds under every provider that passes the checks. A result that fails its check refuses the read
   with `kernel.rule-result-invalid` (rule-bindings decision 7).
3. **[orchestrator] Requests list entries in a neutral, canonical order; the built-in rule does the sorting.** The
   canonical order of each request is given below. It is a fixed key order that is not the rule itself. Every
   ranking a business might change is in the built-in function, which is what a provider replaces. The request and
   result records implement `IRuleRequest` and carry contract names `{slot}-request` / `{slot}-result`
   (rule-bindings decision 17).
4. **[orchestrator] The phase structure stays fixed. The rules order and size within it.** The two phases stay, firm
   demand before planned demand, and so does the step order of phase 2 (excess, leftover supply, proposal).
   `planning.demand-order` orders the demands within one phase of one item. `planning.supply-order` orders one item's
   stock and receipts. Changing the phase structure is replacing the whole plan (decision 9).
5. **[orchestrator] Display order does not follow the rules.** `planning.requirements` still returns its rows in
   level, item and built-in demand order, so the grid reads the same whichever rule covered the demands.
6. **[orchestrator] Each rule is asked at a fixed point, a fixed number of times.**
   - Demand order: once per item and phase.
   - Supply order: once per item. The same order is used for reservations made for no lot and for netting. X3 passes
     it to the cut step as each candidate's `SupplyRank` and asks nothing more.
   - Sourcing: once per purchase need.
   - Lot size: once per sizing of a production or purchase proposal (new or joined).
   - X3 adds the cut step's asks: `planning.cut-candidate-order`, and `planning.sourcing-choice` and `planning.lot-size`
     for the material the cut step creates (*X3: cut step extension points*, PX3-8).

   The requests depend only on the plan's input and the steps before, so the same state and bindings give the same
   requests, and so the same plan.
7. **[orchestrator] Rules on the read side, through the rule session.**
   - `PlanLoader` opens an `IRuleSession` for the four slots with `scaleItems` = the number of scope items, so the
     provider stream cap is 64 + 2 × items (M4).
   - The planner runs as rule-bindings §3 says: a discovery pass when a provider has a prefetch, one load, then real
     passes until no stream is missing. The loader's input is reused.
   - The basis is computed after the last pass, from the loader's reads and the session's `Reads` together, sorted
     ordinal. With no binding record and no refinement, the session adds nothing, so the basis is today's byte for byte.
   - Paging with a cursor whose basis has changed, a binding change included, is refused `planning.plan-changed` as
     today.
8. **[orchestrator] Where a rule fails.**
   - A `kernel.rule-*` refusal refuses `planning.requirements`, `planning.proposals` and `PlanningProposalsInput` with
     that error. A partial plan is never returned. The scheduled input's refusal is recorded on the occurrence as any
     other input error.
   - **[orchestrator] Overflow is planning's refusal, bound or not.** Any `OverflowException` in the planner refuses
     the read with **`planning.amount-out-of-range`** (field `itemNo`, arg `item`: the item being planned), whether or
     not a rule is bound. `kernel.rule-result-invalid` is used only when a bound provider's result differs from the
     built-in result and fails the slot's check, for example the lot-size bound. A result that passes the check cannot
     cause an overflow by itself, so an overflow means the input data is out of range.
   - **The set record never fails because of a rule (M6).** Its stale check recomputes the basis. When that raises a
     `kernel.rule-*` refusal, the record shows the warning `planning.stale-check-failed` (args `code`: the refusal's
     code, `slot`, `provider`). It still renders, and *Accept* and *Discard* stay reachable.
9. **[orchestrator] An outside system replaces the whole plan through `planning.save-proposals` (minor 9).**
   - The command already takes explicit proposals and an optional basis. It gains optional **`source`** (which system)
     and **`externalRef`** (its run). `scope` becomes optional when no `basis` is given.
   - There is no second command. An outside plan is checked by the same validator, skipped by the same rules, stored
     with the same event, superseded by the same rule (planning decision 17) and accepted by the unchanged person-only
     `planning.accept-proposals`.
   - The set's **origin** is derived, not stored. A set with a basis is *Based on plan read*. A set without one is
     *External*, followed by its source when given.
   - **The origin is what the saver declared, not proof.** Any caller with `planning.propose` can pass a basis or a
     `source`, so a set marked *Based on plan read* is not proof that its proposals came from the planner. The trusted
     signals are the **actor** who saved the set and the **stale check** (or, without a basis, the validity re-check),
     both computed by the system.
10. **[orchestrator] Outside text is display-only (design rule 7).** `source`, `externalRef` and `note` are untrusted.
    They are stored and shown as plain text, never parsed, never used in a key, a filter that decides anything, or a
    follow-up command, and never passed to the step that chooses commands. The set record shows the actor who saved
    the set next to the source, because the actor is what is trusted.
11. **[orchestrator] An external set's staleness is its validity now.** A set without a basis has no plan to compare
    with. Its record re-runs the shared save validator against current state and shows each refusal it would give now
    as a warning with that refusal's own code, field and args. The proposals themselves are not changed. A set with a
    basis keeps the `planning.proposals-stale` check. Supersession applies to both.
12. **[orchestrator] A sourcing rule may decline every candidate.** The result `null` with candidates offered gives
    the no-vendor proposal of today's "no sourcing" path, with the new warning `planning.sourcing-declined` (args
    `item`, `provider`), not `planning.no-sourcing`. The built-in rule never declines, so the warning never appears
    unbound.

## Model

### The slots

Planning registers each slot as a decision rule with the en/et titles under *Labels*. All records are `sealed
record`s in `NewDay.Modules.Planning`. They are public, because a provider module codes against them. Enums are the
existing planning enums (`RequirementKind`, `CoverageSource`, `ProposalKind`).

#### `planning.sourcing-choice`

```csharp
[ContractName("planning.sourcing-choice-request")]
public sealed record SourcingChoiceRequest(CompanyId Company, string LocationCode, string ItemNo, DateOnly AsOf,
    DateOnly NeededOn, IReadOnlyList<SourcingCandidate> Candidates) : IRuleRequest;
public sealed record SourcingCandidate(Guid VendorId, string VendorName, DateOnly ValidFrom, string Currency,
    decimal UnitPrice, int LeadTimeDays, decimal MinimumQuantity, decimal OrderMultiple,
    DateOnly OrderDate, DateOnly Arrival, bool OnTime, decimal Cost);
[ContractName("planning.sourcing-choice-result")]
public sealed record SourcingChoice(int? Candidate);
```

- **Asked:** for every purchase need of a purchased item (`NeededOn` = d). X3 also asks it from the cut step, once per
  purchased alternative of a new-supply attempt, with the member `Cut` and the cut's cost per unit of each candidate
  (*X3: cut step extension points*, PX3-3).
- **Candidates:** the usable versions of *Purchase proposals*. These are left out, with today's warnings
  (`planning.rate-missing`):
  - blocked vendors and versions;
  - versions superseded on their order date;
  - versions whose rate lookup failed.

  `Cost` is round6(unitPrice × rate). `OrderDate`, `Arrival` and `OnTime` are the formulas of *Purchase proposals*.
- **Canonical order:** vendor id (`D`, ordinal), then `ValidFrom`. This is the loader's order (`PlanLoader.cs` 513,
  538).
- **Built-in** (today's `Planner.Choose`, `Planner.cs` 243–302):
  - no candidates → `null`;
  - otherwise, among the candidates on time, the lowest `Cost`;
  - when none is on time, the earliest `Arrival`, then `Cost`;
  - then `LeadTimeDays`, `VendorName.ToUpperInvariant()` (ordinal), vendor id (`D`, ordinal), `ValidFrom`;
  - the first candidate's index.
- **Check:** `null`, or 0 ≤ `Candidate` < `Candidates.Count` ("The choice must be one of the n candidates.").
- **Effect:** the proposal uses the chosen candidate's vendor, price, currency, dates, minimum and multiple, as today
  (since #600 the minimum is the larger of the candidate's and the item's; planning.md decision 23).
  Joining (`Planner.cs` 182–191) compares the chosen vendor, as today.

#### `planning.demand-order`

```csharp
public enum PlanningPhase { Firm, Net }
[ContractName("planning.demand-order-request")]
public sealed record DemandOrderRequest(CompanyId Company, string LocationCode, string ItemNo, DateOnly AsOf,
    PlanningPhase Phase, IReadOnlyList<DemandEntry> Demands) : IRuleRequest;
public sealed record DemandEntry(RequirementKind Kind, string? Document, int LineNo, DateOnly Date, bool PastDue,
    decimal Quantity);
[ContractName("planning.demand-order-result")]
public sealed record DemandOrder(IReadOnlyList<int> Order);
```

- **Asked:**
  - `Firm`, once per item before phase 1, with its firm demands (`Planner.cs` 440);
  - `Net`, once per item in phase 2, with its remaining net requirements and its `planned-component` demands, where
    `Quantity` is what remains (`Planner.cs` 52–55).

  An item with no demand in a phase is not asked.
- **Fields (M8):**
  - `Date` is the **planning date**: the demand's own date, moved up to `asOf` when it is past due (`PastDue` true).
    It is the date the row is covered on.
  - `Document` is the **order number** without the line, for example `SO-3` or `MO-2`, or the proposal id `P-2`. It is
    null for safety stock.
  - `LineNo` is the line, or 0.
- **Canonical order:** kind rank, document (ordinal; null first), line, date.
- **Built-in** (`RowBuilder.DemandOrder`, `Planner.cs` 523–538): date, kind rank, document number in number order
  (`DocumentNumbers.Comparer`), line.
- **Check:** `Order` is a permutation of 0 … n − 1 ("The order must list each of the n demands exactly once.").
- **Effect:** the phase covers the demands in `Order`. Phase 1 still runs before phase 2, so firm still goes before
  planned.

#### `planning.supply-order`

```csharp
[ContractName("planning.supply-order-request")]
public sealed record SupplyOrderRequest(CompanyId Company, string LocationCode, string ItemNo, DateOnly AsOf,
    IReadOnlyList<SupplyEntry> Supplies) : IRuleRequest;
public sealed record SupplyEntry(CoverageSource Source, string? Lot, string? Serial, DateOnly? Expiry,
    string? OrderNo, int LineNo, DateOnly? Date, decimal Quantity);
[ContractName("planning.supply-order-result")]
public sealed record SupplyOrder(IReadOnlyList<int> Order);
```

- **Asked:** once per item, before reservations are applied. The request holds every lot or serial with stock at the
  location (`Source` `Stock`, quantity on hand) and every open receipt (`Incoming`, outstanding quantity).
- **Canonical order:** stock before incoming; stock by lot (ordinal; null first), then serial (ordinal); incoming by
  order number (ordinal), then line.
- **Built-in** (today's two sorts):
  - the lots in lot order: those with an expiry first, by expiry, then key (lot, or the serial when there is no lot),
    then serial, all ordinal (`PlanLoader.cs` 395–402). The final serial tie-break (minor 5) makes the order total.
    Today's sort leaves such ties in load order, and no scenario has one;
  - then the receipts by date, order number in number order, line (`Planner.cs` 417–421).
- **Check:** a permutation ("… each of the n supplies exactly once.").
- **Effect:**
  - Reservations for no lot take the lots in the stock entries' order within `Order`.
  - Netting (phase 1 steps 2–4, phase 2 step 2) takes the supplies in `Order`.
  - A receipt dated after the demand is still marked `late`.
  - With the built-in order, all stock comes first and on-time receipts come before late ones, as today. A provider
    may put a receipt before stock.

#### `planning.lot-size`

```csharp
[ContractName("planning.lot-size-request")]
public sealed record LotSizeRequest(CompanyId Company, string LocationCode, string ItemNo, ProposalKind Kind,
    string ProposalId, Guid? VendorId, string? Alternative, DateOnly StartOrOrderDate, DateOnly DueDate,
    decimal Served, decimal MinimumQuantity, decimal OrderMultiple, bool Serial, decimal? OutputPerBatch)
    : IRuleRequest;
[ContractName("planning.lot-size-result")]
public sealed record LotSize(decimal Quantity, decimal? Batches);
```

- **Asked:** each time a production or purchase proposal is sized (new or joined), and, from X3, each time the cut
  step creates or resizes a material supply (member `Cut`; *X3: cut step extension points*, PX3-7). `MinimumQuantity` and
  `OrderMultiple` are the effective values (*#600* below): for a purchase with a chosen sourcing, the larger of the
  sourcing's and the item's minimum, and the sourcing's multiple when set, else the item's; otherwise the item's
  parameters.
- **`OutputPerBatch` (M8):** set only for a **production** proposal whose BOM version is a co-product version. The
  value is Planner.cs 685's fallback: the planned item's output per batch, else the first output's, else 1. It is null
  otherwise, including for a production proposal with no BOM version.
- **Built-in** (`ProposalBuilder.Resize`, `Planner.cs` 681–707; with `Cut` set, the cut-supply sizing of X3):
  - `OutputPerBatch` set: batches = ⌈`Served` ÷ `OutputPerBatch`⌉, quantity = batches × `OutputPerBatch`;
  - otherwise: `Served`, raised to the minimum, then up to a whole multiple, then whole units for serials, with
    `Batches` null.
- **Check**, the first problem found:
  - `Quantity` < `Served` ("The quantity must cover the s the proposal serves.");
  - `Quantity` > 1000 × max(`Served`, `MinimumQuantity`, `OrderMultiple`, `OutputPerBatch` ?? 0,
    `Initial(request).Quantity`) ("The quantity may be at most m."). Because the built-in result is in the max, the
    built-in rule and any provider that passes it through are always within the bound;
  - more than 6 decimals;
  - `Serial` and not whole;
  - `OutputPerBatch` set and `Batches` not a whole number ≥ 1, or `Quantity` ≠ `Batches` × `OutputPerBatch`;
  - `OutputPerBatch` null and `Batches` not null.

  The minimum and multiple are not checked, because replacing them is the point of the rule. The upper bound keeps
  amounts computed from the quantity far from `decimal`'s range. Decision 8's `planning.amount-out-of-range` is the
  safety net for any overflow that still happens.
- **Effect:** quantity, batches and excess (quantity − served) as today.

#### `planning.lot-size` and the two minimums (#600)

planning.md decision 23: a purchase with a chosen sourcing is raised to the larger of the sourcing's and the item's
minimum. Which minimum and which multiple apply is a business rule, so it belongs to the slot (#549): the planner
computes the effective `MinimumQuantity` and `OrderMultiple` as above, and the request also carries the sources, as
four optional members after `Cut`:

```csharp
public sealed record LotSizeRequest(..., CutSupplySize? Cut = null,
    decimal ItemMinimumQuantity = 0m, decimal ItemOrderMultiple = 0m,
    decimal? SourcingMinimumQuantity = null, decimal? SourcingOrderMultiple = null) : IRuleRequest;
```

- `ItemMinimumQuantity`, `ItemOrderMultiple`: the item's parameters at the location (0 when it has no record or sets
  none), on every request.
- `SourcingMinimumQuantity`, `SourcingOrderMultiple`: the chosen sourcing version's values (0 when it sets none) on a
  purchase with a vendor, P1's or the cut step's; **null** for a production proposal, a purchase without a vendor and a
  produced material supply of the cut step.
- The built-in rule is unchanged: it sizes from `MinimumQuantity` and `OrderMultiple`. A provider may ignore them and
  combine the four sources its own way (PX24c). The check is unchanged: the upper bound still uses the effective
  `MinimumQuantity` and `OrderMultiple`.
- The `planning.lot-size-request` schema gains the four members. The existing member list of
  `PlanningRulesContractTests` (the `planning.lot-size-request` list, X3's PX46) gains `itemMinimumQuantity`,
  `itemOrderMultiple`, `sourcingMinimumQuantity` and `sourcingOrderMultiple`. Two existing tests compare a whole
  request of a purchase with a vendor and gain the sourcing members, `with { SourcingMinimumQuantity = 30m,
  SourcingOrderMultiple = 30m }`: PX24's edge test in `Rules/PlanningRuleScenarioTests.cs` (MRP23, V1) and the PX49
  request in `CutRules/CutRuleScenarioTests.cs` (V2). Those are the only edits to existing tests. PX2 and PX46 hold for every given in which no item sets a minimum next to a sourcing that sets one: none of
  MRP1–MRP89's givens does.

### The read (X1)

- `PlanLoader.LoadAsync` opens `scope.Rules.OpenAsync([the four slots], scopeItems)`. When `scope.Rules` is null,
  every rule is built-in (rule-bindings decision 13).
- `Planner.Plan` takes an `IPlanningRules` built on the session, and each rule call is `session.Provide(slot,
  request)`.
- The read drives the passes of rule-bindings §3 around `Planner.Plan`. On `RuleRefusedException` it refuses with the
  error.
- The read's O(scope) bound gains the provider streams, at most 64 + 2 × scope items.
- The basis is decision 7.

### External proposals (X2, needs P3)

`planning.save-proposals` gains:
- **`source`** (optional; 1–50 characters of `[A-Za-z0-9._-]`, for example `acme-aps`);
- **`externalRef`** (optional; at most 100 characters of printable text, for example the outside run's id).

`scope` is required only when `basis` is given. `basis` without `scope` → `planning.scope-required` (`scope`).
`planning.proposals-saved` records `source` and `externalRef`, null when absent. Everything else about the command is
unchanged: validator, skipping, `PLN` numbering, `acceptanceVersion`, the follow-up cap, simulation as validation.

Refusals beyond P3's:

| Code | Field | When |
| --- | --- | --- |
| `planning.source-invalid` | `source` | empty when given, longer than 50, or a character outside `[A-Za-z0-9._-]` (args `max` 50) |
| `planning.external-ref-invalid` | `externalRef` | longer than 100, or a control character (args `max` 100) |
| `planning.scope-required` | `scope` | `basis` given without `scope` |

**Acceptance** is `planning.accept-proposals`, unchanged: person-only, the same supersession, the same
`AcceptanceReactor` follow-ups, the same `sourceRef` `PLN-n` / `PLN-n/P-k`. The handler and reactor never read
`source` or `externalRef`.

**The set record** shows:
- *Origin* / *Päritolu*: *Based on plan read* / *Plaani lugemise põhjal* when the set has a basis, otherwise
  *External* / *Väline*, followed by `: {source}` when given. This is what the saver declared (decision 9);
- *Saved by* / *Salvestaja*, the actor, next to the source;
- `externalRef` and `note` as plain text, labelled as given by the submitter;
- for a set with a basis, the stale check, with decision 8's warning when a rule refuses;
- for a set without one, the validator's current refusals as warnings (decision 11).

**Cost of the record.** The stale check recomputes the basis, which is O(scope) (planning.md). The validity re-check
of a set without a basis runs the save validator on the read side, which is O(proposals): it reads the master data,
lots, receipts and sourcing its proposals name, and nothing else.

The set list gains an *Origin* column and a filter `origin` (`plan` | `external`), derived from whether a basis is
present.

## Givens

- **G-RULES.** A test module `toy.planning-rules` registers these rule providers (no Docker for X1):

  | Provider | Slot | Answer |
  | --- | --- | --- |
  | `toy.prefer-v2` | sourcing | the first candidate with vendor V2, else `previous` |
  | `toy.decline` | sourcing | `null` |
  | `toy.index-out` | sourcing | `Candidates.Count` |
  | `toy.preferred-vendor` | sourcing | reads record `toy-preferred-vendor/{company}:{item}` (a vendor id) and picks that vendor's first candidate, else `previous`. Its prefetch is that one stream |
  | `toy.preferred-vendor-3` | sourcing | as `toy.preferred-vendor`, but also reads `toy-vendor-note/{company}:{item}:1`, `:2` (three streams per item; prefetch all three) |
  | `toy.sales-first` | demand | `sales-line` demands first, then the rest, each part in `previous` order |
  | `toy.demand-dup` | demand | `previous` with its first index repeated in place of its last |
  | `toy.reverse-lots` | supply | the stock entries of `previous` reversed, then the incoming entries of `previous` |
  | `toy.supply-drop` | supply | `previous` without its last entry |
  | `toy.exact` | lot size | `Quantity` = `Served` when `OutputPerBatch` is null; `previous` otherwise |
  | `toy.short` | lot size | `Served` − 1 |
  | `toy.half-batch` | lot size | when `OutputPerBatch` is set, `Batches` = `previous.Batches` − 0.5; otherwise `previous` |
  | `toy.huge` | lot size | `Quantity` = 10²⁰ |
  | `toy.sourcing-minimum` | lot size | (#600) when `SourcingMinimumQuantity` is set: `Served` raised to the sourcing's minimum when it is > 0, else to `ItemMinimumQuantity`, then up to a whole `OrderMultiple`, `Batches` null; otherwise `previous` |

- **G-WIDE.** A generated company with 100 purchased items `W-001` … `W-100`. Each has a sales order line of 10 on
  20 Dec, no stock, and a V1 sourcing (EUR, 7 days). A virtual top item `W-KIT` has a BOM with the 100 items as
  components, one each. Scope: `itemNo=W-KIT`, 101 items. `toy-preferred-vendor/{company}:W-nnn` = V1 for every item.
- **G-APP.** An integration principal `acme-aps` (actor kind agent) with a role that has `planning.propose` only.
  Person P with `planning.approve`. Agent G acting for P.

## Scenarios

### 1. Declarations and the default (X1)

| # | Given | When | Then |
| --- | --- | --- | --- |
| PX1 | The shipped catalog | `GET /system/modules` for Demo OÜ | `Rules` has the four planning slots, module `planning`, each `Provider` `built-in`, no providers |
| PX2 | Every given of MRP1–MRP47, no binding record | The same reads as those scenarios | Rows, proposals, warnings and `basis` byte-identical to the expected results of MRP1–MRP47. `PlannerVersion` unchanged. The planning test suite passes without edits |
| PX3 | G-PLAN, G-RULES installed, no binding | MRP23's read | Identical to MRP23. Installed but unbound providers never run (spies 0) |
| PX4 | The shipped catalog | Run the contracts generator | Schemas for the four rules' requests and results; the reference's *Decision rules* page lists them |

### 2. Sourcing (X1)

| # | Given | When | Then |
| --- | --- | --- | --- |
| PX5 | MRP23 with `planning.sourcing-choice` bound to `toy.prefer-v2` | `planning.proposals?itemNo=COIL-1000…` | P-1 COIL-1000 is from **V2**: 16.20 USD, order date 7 Dec, due 28 Dec, `late: true`, quantity 60 (minimum 30, multiple 30). SO-3/1's proposed part is late. The basis differs from MRP23's and includes `rule-binding/{company}:planning.sourcing-choice@1` |
| PX6 | PX5, then `rule-binding.set` `planning.sourcing-choice` `built-in` | The same read | Rows and proposals equal MRP23's. The basis is not MRP23's: it includes the binding record at version 2 (rule-bindings decision 10) |
| PX7 | MRP23 bound to `toy.decline` | The same read | P-1 has no vendor, order date 13 Dec, due 20 Dec (the item's 7-day lead time, as in the no-sourcing path), quantity 59 (the item has no minimum or multiple). Warning `planning.sourcing-declined` (args `item` COIL-1000, `provider` toy.decline); no `planning.no-sourcing` |
| PX8 | MRP23 bound to `toy.index-out` | The same read | Refused `kernel.rule-result-invalid` (args `slot` planning.sourcing-choice, `provider` toy.index-out, `problem` "The choice must be one of the 2 candidates.") |
| PX9 | MRP23 bound to `toy.preferred-vendor`; `toy-preferred-vendor/{company}:COIL-1000` = V2 | The same read | As PX5. The basis also includes `toy-preferred-vendor/{company}:COIL-1000@1`. One discovery pass, one load, one real pass |
| PX10 | MRP23 bound to `toy.preferred-vendor`, no record for COIL-1000 | The same read | As MRP23's rows. The basis includes `toy-preferred-vendor/{company}:COIL-1000@0`. Creating the record (even naming V1) then changes the basis (RB104) |
| PX11 | PX9, page 1 read with a page size that leaves a cursor | Set the record to V1, then read page 2 with the cursor | Refused `planning.plan-changed` (the basis moved) |
| PX12 | PX5 for Demo OÜ; a second company with the same givens and no binding | MRP23's read in the second company | Identical to MRP23 |
| PX13 | A planner unit test on `Planner.Plan` (no commands): item OVF, purchased, two sales demands of 5 × 10²⁸ each that join one proposal, no binding | Plan | Refused `planning.amount-out-of-range` (field `itemNo`, arg `item` OVF), not an unhandled exception |
| PX13b | PX13 with `planning.lot-size` bound to `toy.exact` and `planning.sourcing-choice` to `toy.prefer-v2` | Plan | The same `planning.amount-out-of-range`; not `kernel.rule-result-invalid`, because neither provider's result failed its check |

### 3. Demand and supply order (X1)

| # | Given | When | Then |
| --- | --- | --- | --- |
| PX14 | MRP23 with `planning.demand-order` bound to `toy.sales-first` | `planning.requirements?itemNo=COIL-1000…` | Phase 1 covers SO-3/1 first: stock 31 (K-22 24, K-23 7) and incoming PO-2 30. Its remaining 19 goes to phase 2. Then the safety stock 40 finds no stock or receipt and goes to phase 2 entirely. MO-2/1 is covered by its reservation. In phase 2 (sales first again) SO-3/1 19 creates P-1 (V1, order 13 Dec, due 20 Dec). The safety stock 40 joins P-1 (same vendor, due 20 Dec ≥ 7 Dec), so it is late. P-1 serves 59 and is sized 60. Rows are listed in the built-in order (decision 5) |
| PX15 | MRP23 | The `Firm` request for COIL-1000 | Three entries in canonical order: (`production-component`, `MO-2`, 1, 8 Dec), (`sales-line`, `SO-3`, 1, 20 Dec), (`safety-stock`, null, 0, 7 Dec). `Document` holds no line suffix. The built-in answer is [2, 0, 1] |
| PX16 | MRP23 bound to `toy.demand-dup` | The same read | Refused `kernel.rule-result-invalid` (`problem` "The order must list each of the 3 demands exactly once.") |
| PX17 | MRP20 with `planning.supply-order` bound to `toy.reverse-lots` | MRP20's read | MO-2's reservation for no lot is taken from **K-23** 6 (K-23 has 7 m on hand). SO-3/1 30: K-23 1, K-22 29; `covered`. No lot is taken beyond its on-hand quantity |
| PX18 | MRP20 bound to `toy.supply-drop` | The same read | Refused `kernel.rule-result-invalid` (`provider` toy.supply-drop) |

### 4. Lot size (X1)

| # | Given | When | Then |
| --- | --- | --- | --- |
| PX19 | MRP23 with `planning.lot-size` bound to `toy.exact` | `planning.proposals…` | P-1 V1 quantity **59**, excess 0 |
| PX20 | MRP23 bound to `toy.short` | The same read | Refused `kernel.rule-result-invalid` (`problem` "The quantity must cover the 59 the proposal serves.") |
| PX21 | MRP23 bound to `toy.huge` | The same read | Refused `kernel.rule-result-invalid` (`problem` "The quantity may be at most 60000.": 1000 × max(served 59, minimum 30, multiple 30, built-in 60)) |
| PX22 | MRP10 (BLANK's default alternative A is a co-product BOM) bound to `toy.half-batch` | MRP10's read | Refused `kernel.rule-result-invalid` (`problem` about whole batches) when BLANK's proposal P-2 is sized. DOOR's P-1 (standard BOM) got `previous` and passed |
| PX23 | MRP10 bound to `toy.exact` | MRP10's read | Identical to MRP10, because `toy.exact` keeps co-product sizing and DOOR's minimum and multiple are not set |
| PX24 | MRP10 | The lot-size requests | P-1 DOOR: `OutputPerBatch` null, `Serial` true. P-2 BLANK: `OutputPerBatch` = alternative A's BLANK output per batch (2) |
| PX24b | MRP37 (planning.md) | The lot-size request of P-1 | `MinimumQuantity` 100, `OrderMultiple` 30, `ItemMinimumQuantity` 100, `ItemOrderMultiple` 0, `SourcingMinimumQuantity` 30, `SourcingOrderMultiple` 30. In PX24's givens: P-1 DOOR has `ItemMinimumQuantity` 0, `ItemOrderMultiple` 0 and both sourcing members null; so does P-2 BLANK. In MRP35's givens (no vendor) both sourcing members are null and `MinimumQuantity` is the item's. In MRP55b's givens the cut step's request for P-1 COIL-2000 has `MinimumQuantity` 90, `OrderMultiple` 60, `ItemMinimumQuantity` 90, `SourcingMinimumQuantity` 60, `SourcingOrderMultiple` 60 |
| PX24c | MRP37 with `planning.lot-size` bound to `toy.sourcing-minimum` | `planning.proposals?itemNo=COIL-1000…` | P-1 V1 quantity **60**, excess 1: the provider lets the sourcing's minimum win, as before #600. The basis includes the binding record |

### 5. Bindings, failures and scale on the read side (X1)

| # | Given | When | Then |
| --- | --- | --- | --- |
| PX25 | PX5, then the catalog rebuilt without `toy.planning-rules` | MRP23's read | Refused `kernel.rule-provider-missing` (args `slot` planning.sourcing-choice, `provider` toy.prefer-v2; suggests `rule-binding.set`). No rows |
| PX26 | A sourcing provider that throws | MRP23's read | Refused `kernel.rule-provider-failed` |
| PX27 | G-WIDE bound to `toy.preferred-vendor` | `planning.proposals?itemNo=W-KIT…` | 100 purchase proposals, all V1. The provider read 100 streams, within the cap 64 + 2 × 101 = 266. One discovery pass, one load, one real pass. The basis has the 100 `toy-preferred-vendor/…@1` entries |
| PX28 | G-WIDE bound to `toy.preferred-vendor-3` | The same read | Refused `kernel.rule-reads-exceeded` (args `max` 266): 300 streams |
| PX29 | Two reads of PX9 with the same state | Both | Byte-identical rows and basis |

### 6. External proposals (X2, needs P3)

| # | Given | When | Then |
| --- | --- | --- | --- |
| PX30 | MRP51's state with G-APP | `acme-aps` runs `planning.save-proposals` with `source` acme-aps, `externalRef` RUN-77, PLANT, `asOf` 7 Dec, no `scope`, no `basis`, and MRP71's proposals. Simulated, then executed | PLN-1, status `saved`, `source` acme-aps, `externalRef` RUN-77, `acceptanceVersion` 0. The same computed figures as MRP71. The simulation returns the same and writes nothing |
| PX31 | PX30 | Read the set record | *Origin: External: acme-aps*, *Saved by* acme-aps, RUN-77 as plain text. No warnings |
| PX32 | MRP51 | `basis` given without `scope` | `planning.scope-required` (`scope`) |
| PX33 | MRP51 | `source` empty; `source` `acme aps`; 51 characters; `externalRef` of 101 characters; `externalRef` with a line feed | `planning.source-invalid` (`source`) three times (args `max` 50); `planning.external-ref-invalid` (`externalRef`; args `max` 100) twice |
| PX34 | MRP51 | `source` `<script>` or `acme-aps; DROP` | `planning.source-invalid`. An `externalRef` or `note` containing markup is stored as given and shown as text, never rendered |
| PX35 | PX30 | P runs `planning.accept-proposals` on the set (all) | The same follow-ups, ids and orders as accepting MRP71's set saved by an agent with the same `setId` (X1) in a fresh store (PX44, the baseline): one `production.create-order` per production proposal, `sourceRef` `PLN-1/P-k`, drafts |
| PX36 | PX30 | G (agent for P) runs `planning.accept-proposals` | `planning.accept-needs-person` |
| PX37 | PX30 | `acme-aps` runs `planning.accept-proposals` with its own token (no `planning.approve`) | 403 `auth.not-permitted` from the gateway |
| PX38 | PX30, `acme-aps`'s role also given `planning.approve` | `acme-aps` runs `planning.accept-proposals` | `planning.accept-needs-person`: the scope passes, the person rule does not |
| PX39 | MRP51: S1 saved with a basis, E1 saved without, both `acceptanceVersion` 0 | P accepts S1, then E1 | S1 accepted. E1 refused `planning.proposals-superseded` (args `savedAt` 0, `current` 1). The reverse order supersedes S1 the same way |
| PX40 | PX30, then `stock.post-issue` of 30 m of K-21 | Read the set record | Warning `planning.cut-over-length` (field `proposals[1].cuts[0].batches`, args `lot` K-21, `available` 3, `needed` 9), from the re-run validator. No `planning.proposals-stale`. The warning does not block acceptance; the follow-ups' own checks apply |
| PX41 | MRP70's set (with a basis) and the sourcing rule bound to a provider that is then uninstalled | Read the set record | Warning `planning.stale-check-failed` (args `code` kernel.rule-provider-missing, `slot`, `provider`). The record renders; *Accept* and *Discard* are shown |
| PX42 | PX30 | The set list filtered by `origin` external; by `origin` plan | It is listed once, under external |
| PX43 | PX30, PX35 | For each committed command, re-simulate it at its recorded read versions | The same decision as committed |
| PX44 | MRP51, in a fresh store: MRP71's set saved by an agent through `planning.save-proposals` with `setId` X1, no `source` (the baseline for PX35) | P accepts the set (all) | Follow-ups: one `production.create-order` per production proposal (P-1 DOOR, P-2 BLANK A), ids `DerivedIds.For(tenant, "planning-accept", company, "X1", "production", proposalId)`, `sourceRef` `PLN-1/P-1` and `PLN-1/P-2`, drafts. The set record shows *External* (no basis) and *Saved by* the agent |

## Errors

New codes (planning's table gains them):

| Code | Field | Rule | Suggestion |
| --- | --- | --- | --- |
| `planning.source-invalid` | `source` | 1–50 characters of `[A-Za-z0-9._-]` (`max`) | `planning.save-proposals` with a valid `source` |
| `planning.external-ref-invalid` | `externalRef` | ≤ 100 printable characters (`max`) | a shorter `externalRef` |
| `planning.scope-required` | `scope` | `scope` with every `basis` | `planning.save-proposals` with the read's `scope`, or without `basis` |
| `planning.amount-out-of-range` | `itemNo` | the plan's amounts fit `decimal` (`item`) | correct the item's demand, sourcing or parameters, or plan fewer items |

New warnings:
- on the plan's result: `planning.sourcing-declined` (field `itemNo`; `item`, `provider`; suggests
  `rule-binding.set`);
- on the set record: `planning.stale-check-failed` (`code`, `slot`, `provider`; suggests `rule-binding.set`), and for
  sets without a basis the save validator's own codes.

The reads also return the kernel's `kernel.rule-provider-missing`, `kernel.rule-provider-failed`,
`kernel.rule-result-invalid` and `kernel.rule-reads-exceeded` (rule-bindings §5).

## Labels (en / et)

| Key | en | et |
| --- | --- | --- |
| `planning.sourcing-choice` | Purchase vendor choice | Hankija valik ostul |
| `planning.demand-order` | Demand priority | Vajaduste järjekord |
| `planning.supply-order` | Stock and receipt order | Varude ja laekumiste järjekord |
| `planning.lot-size` | Order quantity (lot size) | Tellimiskogus (partii suurus) |
| origin | Based on plan read / External / External: {source} | Plaani lugemise põhjal / Väline / Väline: {source} |
| `source`, `externalRef`, saved by | Source system, External reference, Saved by | Lähtesüsteem, Väline viide, Salvestaja |

The descriptions of the four rules (System page) say in one sentence what the built-in rule does, for example
*Cheapest on-time vendor; if none is on time, the earliest arrival* / *Odavaim õigeaegne hankija; kui ükski pole
õigeaegne, siis varaseim saabumine*.

## Invariants (property-tested)

Over random G-PLAN-like states (items, lots, receipts, sourcings, orders) and random bindings to random valid and
invalid providers:

| # | Property |
| --- | --- |
| PX100 | **No binding, no change.** With no binding record, `planning.requirements` and `planning.proposals` return byte-identical rows, proposals, warnings and basis to a planner that calls each slot's initial function directly |
| PX101 | **Checked results or a typed refusal.** For every provider and every input, the read either returns a plan or is refused with one of the four `kernel.rule-*` codes or `planning.amount-out-of-range`. It never throws an unhandled exception and never returns a partial plan. `kernel.rule-result-invalid` appears only when a bound provider's result differs from the built-in result |
| PX102 | **Planning invariants hold under every valid provider.** For every plan returned: covered + uncovered = quantity for each row; no lot or receipt is taken beyond its quantity, reservations included; every chosen vendor is one of the candidates; every proposal's quantity ≥ what it serves and ≤ 1000 × max(served, minimum, multiple, output per batch, the built-in quantity) |
| PX103 | **Deterministic.** The same state and the same bindings give the same rows and basis, with or without prefetches |
| PX104 | **Bindings and provider reads are in the basis.** Creating or changing a binding record of any planning slot, or any stream a bound provider read, changes the basis of every plan that asked it in that company, and of no other company's plan |
| PX105 | **One acceptance path.** For random proposal lists, saving with a basis and saving without one (with `source`) give the same validation result, the same stored proposals and, on acceptance, the same follow-up commands (ids included) for the same `setId` |

## Changes to other specs

**planning.md**, made in this PR:
- Decision 4 and *Proposal sets*: `planning.save-proposals` gains `source` and `externalRef`, and `scope` is
  required only with a basis. The event records both fields. The origin is derived from the basis. The set record and
  list show origin, actor and the re-check.
- Decision 6 and *Netting*: the coverage order within each phase is the built-in rule of `planning.demand-order` and
  `planning.supply-order`. The phase structure stays fixed. The cut step's class order (P2) is unchanged here; X3
  makes it the built-in rule of `planning.cut-candidate-order`.
- Decision 11 and *Purchase proposals*: the choice is the built-in rule of `planning.sourcing-choice`. *Proposals,
  lot sizing and dates*: sizing is the built-in rule of `planning.lot-size`.
- Decision 7 (the cut heuristic) is amended with X3, not here.

**Errors** and warnings gain the codes above.

## C1: `planning.draft-order-join` (#610)

planning.md *C1: change proposals for draft orders* lets a requirement join an existing draft order. Which one, if
any, is a business decision, so it is a slot with a built-in default (#549), declared with `IModuleBuilder.DecisionRule`
next to the other five (title en *Joining draft orders*, et *Mustandtellimustega liitmine*).

```csharp
[ContractName("planning.draft-order-join-request")]
public sealed record DraftOrderJoinRequest(CompanyId Company, string LocationCode, string ItemNo, ProposalKind Kind,
    DateOnly AsOf, DateOnly NeededOn, decimal Quantity, int BatchWindowDays, bool JoinDraftOrders,
    Guid? VendorId, string? Currency, IReadOnlyList<DraftOrderCandidate> Candidates) : IRuleRequest;
public sealed record DraftOrderCandidate(string OrderNo, int? LineNo, long OrderVersion,
    DateOnly StartOrOrderDate, DateOnly DueDate, decimal Quantity);
[ContractName("planning.draft-order-join-result")]
public sealed record DraftOrderJoin(int? Candidate);
```

- **Asked:** in phase 2 step 2b (planning.md C1), for a requirement of a `production` or `purchase` item that no
  proposal of the read takes, when at least one draft order qualifies (C1-4) and is not already changed by a change
  proposal of the read. Never for a cut item's cut step, never with no candidate. `Quantity` is what the requirement
  still needs; `VendorId` and `Currency` are the chosen sourcing's for a purchase (null for production, and for a
  purchase with no vendor, which has no candidates).
- **Canonical order:** `DueDate`, then `OrderNo` in number order (series text, then number), then `LineNo`.
- **Built-in:** `null` when `JoinDraftOrders` is false; otherwise the index of the **last** candidate with
  `NeededOn` − `BatchWindowDays` ≤ `DueDate` ≤ `NeededOn`, else `null`.
- **Check:** `null`, or 0 ≤ `Candidate` < `Candidates.Count` ("The choice must be one of the n candidates.").
- **Effect:** a change proposal of the chosen order (or line), sized by `planning.lot-size` (below); with `null`, a
  new proposal as before. A provider may join a candidate due after `NeededOn` or ignore `JoinDraftOrders`; the
  candidates are always drafts that qualify, so a provider can never change an issued or released order.
- **Read side:** like the other slots, opened once per read in `PlanLoader.LoadAsync`; the binding record is in the
  basis.

**`planning.lot-size` for a change proposal.** `LotSizeRequest` gains two optional members after #600's:
`string? ChangesOrder = null, decimal? QuantityBefore = null`. Trailing and optional, as every member added after X1. For a change proposal they name the order and its
quantity before, and `Served` = `QuantityBefore` + what the proposal serves; on every other request both are null.
The check is unchanged.

**Givens (C1).** G-RULES gains:

| Provider | Slot | Answer |
| --- | --- | --- |
| `toy.join-any` | draft-order join | the last candidate, whatever `JoinDraftOrders` and the window |
| `toy.join-never` | draft-order join | `null` |
| `toy.join-out` | draft-order join | `Candidates.Count` |

**Scenarios (C1).**

| # | Given | When | Then |
| --- | --- | --- | --- |
| PX109 | The shipped catalog | `GET /system/modules` | `Rules` has `planning.draft-order-join`, module `planning`, `Provider` `built-in`, with its en/et title; the contracts generator writes its request and result schemas |
| PX110 | MRP90 | The draft-order request for SO-1/1 | `ItemNo` DOOR, `Kind` production, `AsOf` 7 Dec, `NeededOn` 14 Dec, `Quantity` 4, `BatchWindowDays` 5, `JoinDraftOrders` true, `VendorId` and `Currency` null, one candidate (MO-1, null, MO-1's version, 9 Dec, 10 Dec, 4). The built-in answers 0. The lot-size request of P-1 has `ChangesOrder` MO-1, `QuantityBefore` 4, `Served` 8 |
| PX111 | MRP90b (`joinDraftOrders` false) bound to `toy.join-any` | MRP90's read | P-1 changes MO-1 to 8, as MRP90: the provider joins although the item does not opt in. The basis includes the binding record |
| PX112 | MRP90 bound to `toy.join-never` | The same read | As MRP90b: a new DOOR proposal 4, start 12 Dec, due 14 Dec |
| PX113 | MRP90 bound to `toy.join-out` | The same read | Refused `kernel.rule-result-invalid` (args `slot` planning.draft-order-join, `provider` toy.join-out, `problem` "The choice must be one of the 1 candidates.") |
| PX114 | MRP95 (PO-2 issued) bound to `toy.join-any` | MRP95's read | The rule is not asked (no candidate): P-1 a new purchase, as MRP95 |

**Edits to existing tests (C1), and no others.** The slot lists in `PlanningRuleBuiltInTests`,
`PlanningRulesContractTests` (`SlotNames`), `SystemModulesHostTests` (`DecisionRulePoints`) and
`CutRuleScenarioTests.PX46_the_five_slots_are_listed_in_declaration_order_with_the_cut_slot_fifth` gain
`planning.draft-order-join`, appended last (the PX46 test's name may say six slots; `SlotNames` compares sorted
names, so there it takes its sorted place). The same holds for the planning slot lists and counts in
`PlanningCutRuleContractTests` (the two PX45 tests: five → six) and, if it lists planning slots,
`BankEntryRulesContractTests.MainRules`. The rule count in `PriceRulesContractTests.PR1_the_system_page_lists_both_price_rules_built_in_and_nine_rules_in_all`
goes from nine to ten (PX109's slot; the test keeps its name). The PX106 goldens are not
edited: the new `ProposalRow` members are not written when null. The member list of `planning.lot-size-request` in `PlanningRulesContractTests` gains
`changesOrder` and `quantityBefore`. Member lists of `SetItemPlanningParameters`, `ProposalRow`, `ProposalInput`,
`SavedProposal` and `AcceptanceFollowUp` in contract or snapshot tests gain the C1 members. Contract snapshots are
regenerated, not edited by hand.

## Known limits

- The phase structure (firm before planned, the steps of phase 2) cannot be bound. A company that wants another
  structure saves an outside plan (X2).
- `planning.supply-order` is asked once per item, not per demand, so it cannot make the order depend on the demand's
  date (for example FEFO relative to each demand). An outside plan can.
- **`kernel.rule-reads-exceeded` is a hard refusal.** A plan whose bound providers read more than 64 + 2 × scope
  items streams is refused, not returned (PX28). Providers that read per item should declare a prefetch and read at
  most two streams per item.
- An external set is checked for validity, not optimality. The person accepting it sees the proposals and figures,
  not a comparison with the built-in plan.
- **Joining a need into the latest proposal** (`batchWindowDays`) is part of the phase structure and cannot be
  bound. `planning.lot-size` resizes a proposal but cannot split or join proposals (review of #558, minor 5).
- **Cut materials ignore the bindings until X3.** Until X3 ships, `CutStep` keeps its own vendor choice, candidate
  order, sizing and lot order, so a bound `planning.supply-order` or `planning.sourcing-choice` does not change how
  coils and remnants are used (review of #558, minor 4). X3 (*X3: cut step extension points*) closes this; its own
  limits are listed there.
- The tenant provider allow-list (rule-bindings decision 15, Villem approved, 5 Dec 2026) is specified later; until then every installed provider can be bound.

## Not in this spec

- `planning.cut-candidate-order` and the cut step's use of the other slots are in the X3 amendment (*X3: cut step
  extension points*).
- Other modules' rules (`sales.price`, `purchase.price` and the rest of ADR 0041's order).
- Working-day lead times, capacity and rescheduling (planning's own exclusions).
- Pushing proposals to an outside system or reading its plans on a schedule. An outside system calls the command
  itself.
- Comparing an external set with the built-in plan.

## X3: cut step extension points

**Status.** Amendment drafted by the orchestrator's spec agent, 5 Dec 2026, now that P2 (#548) and P3 (#492) are on main.
For Villem's approval with the rest of this spec. It closes review finding 4 of #558 (*Known limits*: "Cut materials
ignore the bindings until X3").

**What changes.** Today `CutStep.cs` hard-codes four choices:
- the candidate order (`CompareCandidates`);
- the vendor of new material (the `Supply` ranking over every (alternative, sourcing version) pair);
- the size of that new material (`SizeTo`, `ResizeCutSupply`);
- the lot order (`Sources` walks the loader's lot order and the coil key breaks ties).

X3 puts each one behind a slot. It adds one new slot, `planning.cut-candidate-order`. The cut step also asks the
existing `planning.sourcing-choice` and `planning.lot-size`, and passes each candidate's place in
`planning.supply-order`. With no binding, every plan is byte-identical to today's, and `PlannerVersion` does not
change.

Notation and givens as in `planning.md` (G-PLAN, G-SOURCING, G-PATTERNS, `asOf` 7 Dec, PLANT) and X1 (G-RULES).

### X3 decisions

These are the orchestrator's decisions under Villem's delegation (5 Nov), logged on #194 with this amendment's PR.

1. **PX3-1 [orchestrator] One new slot, asked at two points of the cut step.** Planning declares
   `planning.cut-candidate-order` with `IModuleBuilder.DecisionRule`. It is the fifth entry of `PlanningRules.Slots`.
   The slot is asked:
   - at stage **`coils`**, once for each requirement of a cut item that reaches the cut step with at least one fitting
     candidate. The candidates are the lots, the receipt coils and the planned supply coils of classes 1–5, plus the
     cut item's own late receipts;
   - at stage **`new-supply`**, once for each new-supply attempt with at least one offer. The offers are the purchases
     and productions of the materials that the cut step could create.

   New supply is class 5 of the same candidate list (planning.md, *Lot classes*), so one rule orders both. A company
   that replaces the cut order replaces it in one place.
2. **PX3-2 [orchestrator] The answer is a permutation. Fitting stays with the planner.** The planner decides which
   candidates fit before the ask: width, length, a valid BOM version and pattern match, the nominal width of virtual
   coils, and a supply's fit (PE32 M1). The provider only orders what fits, as X1 decision 2 says.
   - It cannot leave out a candidate. A plan that buys new coils while a fitting coil stays unused would be a plan the
     cut step cannot explain. A company that wants that saves an outside plan (X2).
   - At stage `new-supply`, only the first offer in the order is made, as today. The others are not tried when the first
     gives no batch; that supply is dropped and the rest stays uncovered (PE32 M1, unchanged).
3. **PX3-3 [orchestrator] The cut step's purchases ask `planning.sourcing-choice`, once per alternative.** At each
   new-supply attempt, the cut step asks the sourcing rule for each alternative, in code order, whose input item is
   purchased, has a nominal width and has at least one fitting usable sourcing version:
   - the candidates are those fitting versions, built as in X1 (`NeededOn` = the cut start s);
   - the request names the cut item and the alternative, and carries each candidate's cut cost per unit (new member
     `Cut`, `SourcingCutNeed(CutItemNo, Alternative, CostPerUnit)`, `CostPerUnit` aligned with `Candidates`).

   The asks are made inside the cut step's existing loop over the alternatives, at the point where that loop builds
   each alternative's options today. So the warnings it gives (`planning.rate-missing`, `planning.no-bom-version`,
   `planning.pattern-mismatch`) keep their order.

   The chosen version becomes that alternative's purchase offer. Production offers are made as today. The
   `new-supply` stage then orders the offers of every alternative.

   **The default is unchanged, by construction.** With `Cut` set, the built-in sourcing rule ranks by the candidate's
   cut cost per unit (unknown last) wherever it otherwise ranks by `Cost`, with the same on-time and arrival split:
   - with any candidate on time, the on-time ones by cut cost per unit;
   - otherwise by `Arrival`, then cut cost per unit;
   - then `LeadTimeDays`, `VendorName.ToUpperInvariant()`, vendor id, `ValidFrom`.

   These are the keys of today's `Supply` ranking restricted to one alternative's purchase pairs (the production and
   alternative keys cannot differ within it). Each candidate's cut cost per unit is computed on its own join and start
   (`FitOption` with its own arrival), exactly as today. Cost is not used as a proxy: two versions can be costed on
   different joins, and round6 can make different costs equal. So:
   - the version the built-in picks for an alternative is that alternative's best pair under today's comparator;
   - today's global winner, when it is a purchase, is its alternative's best pair;
   - the built-in `new-supply` order applies today's comparator to a subset of today's pairs that contains the winner.

   It therefore picks the same offer. PX106 tests this against a frozen copy of today's ranking (M2 of the X3 spec
   review).
4. **PX3-4 [orchestrator] A declined cut purchase works like X1 decision 12.** When the sourcing rule answers `null`
   with candidates offered, that alternative has no purchase offer, and the read warns
   `planning.cut-sourcing-declined` (item = the material; `provider` as PXE23; PXE37).
   - Other offers still compete.
   - When no offer is left (every purchased alternative was declined or had no usable fitting version, and there is
     no production offer), the cut step makes the vendorless purchase of PE31(e) and PE32(1), as today: for the first
     alternative (code order) whose purchased input's coils fit.
   - Warnings are per material: `planning.cut-sourcing-declined` for each declined material, and `planning.no-sourcing`
     for the vendorless purchase's material when that material was not itself declined (PX53, PX53b).
   - The cut step's warning has its own code `planning.cut-sourcing-declined` (args `item`, `provider`, `cutItem`;
     PXE37) and its own text: "The company's vendor
     choice ({provider}) chose none of the vendors for {item}, so {item} is not bought for cutting {cutItem}." It is
     given once per material and provider, like X1's (PXE14, PXE23).
   - The built-in rule never declines, so neither warning changes unbound.
5. **PX3-5 [orchestrator] `planning.supply-order` reaches the cut step through each candidate's supply rank. The
   built-in cut order keeps today's keys.** X1 already asks every item's supply order once, including the materials.
   X3 asks nothing new. It passes each lot and receipt candidate's place in its item's supply-order answer as
   `SupplyRank`: the position p such that `Order[p]` is the index of the candidate's own entry. That item is the
   material, or the cut item for its own late receipt. The entry is the exact stock entry (lot and serial) or receipt
   line. Coil materials are lot-tracked length items, so their entries have no serial; if one had, each (lot, serial)
   entry is its own candidate with its own rank.
   - The built-in `planning.cut-candidate-order` does not use `SupplyRank`. Class and cost come first, and they decide
     almost every case. Using the supply order as the last tie-break instead of the coil key would change today's plan
     for coil lots with different expiry dates, because the built-in supply order puts the earlier expiry first and the
     coil key compares the lot number.
   - **Ruled (orchestrator, 5 Dec 2026):** the built-in keeps today's coil key as its last tie-break, and `SupplyRank`
     is not in the default order.
   - A company whose supply rule should also govern cutting binds `planning.cut-candidate-order` to a provider that
     sorts by `SupplyRank` (PX51).
   - The cut item's own stock and on-time receipts in phase 2 step 2 already follow the supply order (X1).
   - The coil sources of a material are listed in its supply-order answer, replacing the loader's lot order. That order
     only numbers the sources and never ranks them (the classes keep them apart), so nothing changes.
6. **PX3-6 [orchestrator] Lot order is not a slot of its own.**
   - In the cut step, lot order is only the tie-break of the candidate order, which `planning.cut-candidate-order` now
     owns, and its request carries `SupplyRank`.
   - Everywhere else in planning, lot order is `planning.supply-order` (X1).
   - Which lot is picked at issue is `inventory.pick-lots` (ADR 0041 item 8).

   A third slot for the same choice would let two bindings disagree about one coil.
7. **PX3-7 [orchestrator] The cut step's supply is sized by `planning.lot-size`, not by a new slot.** "How much to
   order" is one rule (ADR 0041). A company that binds it expects every purchase and production proposal to follow, and
   it should not have to bind a second slot for coils. `LotSizeRequest` gains the optional member `Cut`
   (`CutSupplySize`).
   - The built-in rule with `Cut` set is today's `SizeTo` (at creation) and `ResizeCutSupply` (after a join, PE32(o)).
   - A resized cut supply never shrinks below the quantity it has, because cuts already draw on its coils: an answer
     below it is clamped to it, not refused (PXE38).
   - **The cut proposal's own size is not a rule.** Its batches are the batches cut and its quantity is batches × n, so
     it is what the cuts make. A larger cut is a different plan (X2).
8. **PX3-8 [orchestrator] Fixed points, fixed counts.**
   - Stage `coils`: the candidate list is built once per requirement, and the planner takes its entries in `Order`, as
     today.
   - Joining is decided when a candidate is taken (`Target`, as today), so `CutStart` in the request is the start as of
     the ask.
   - Every request depends only on the plan's input and the earlier steps. The same state and bindings give the same
     requests, so they give the same plan.
9. **PX3-9 [orchestrator] The read, its refusals and the set record work as in X1 and X2.**
   - The rule session opens five slots, and the provider stream cap stays 64 + 2 × scope items.
   - A `kernel.rule-*` refusal refuses the read (decision 8).
   - The set record's stale check covers the new slot (decision 8, M6).
   - The scheduled input records the refusal.
10. **PX3-10 [orchestrator, ruled 5 Dec 2026] Planning ships no named cut provider.** The only provider of
    `planning.cut-candidate-order` that Planning registers is the built-in rule. A provider that orders by
    `SupplyRank`, or any other cut order, comes from a company or partner module. `toy.cut-by-supply-rank` exists only
    in the tests. This keeps Planning's shipped behaviour to one rule per slot, and lets a company see on the System
    page that a non-default cut order is its own choice.
11. **PX3-11 Country-neutral.** The requests carry items, lots, orders, vendors and amounts only. Nothing in X3 names a
    country, authority or format.

### `planning.cut-candidate-order`

```csharp
public enum CutStage { Coils, NewSupply }                                   // wire coils, new-supply
public enum CutSourceKind { Lot, Receipt, PlannedSupply, OwnReceipt, NewPurchase, NewProduction }
                                                                            // wire lot, receipt, planned-supply,
                                                                            // own-receipt, new-purchase, new-production
[ContractName("planning.cut-candidate-order-request")]
public sealed record CutCandidateOrderRequest(CompanyId Company, string LocationCode, string ItemNo, DateOnly AsOf,
    CutStage Stage, RequirementKind Kind, string? Document, int LineNo, DateOnly NeededOn, decimal Remaining,
    IReadOnlyList<CutCandidateEntry> Candidates) : IRuleRequest;
public sealed record CutCandidateEntry(CutSourceKind Source, LotClass Class, string? Alternative, string? InputItemNo,
    string? Lot, string? OrderNo, int LineNo, string? ProposalId, int Coil, int Coils, decimal? Width,
    decimal? AvailableLength, DateOnly? AvailableOn, DateOnly? CutStart, decimal? PieceLength, decimal? OutputPerBatch,
    decimal? MaterialCost, decimal? CostPerUnit, int? SupplyRank, CutSupplyOffer? Offer);
public sealed record CutSupplyOffer(Guid? VendorId, string? VendorName, DateOnly? ValidFrom, string? Currency,
    decimal? UnitPrice, int LeadTimeDays, DateOnly OrderOrStartDate, DateOnly Arrival, bool OnTime);
[ContractName("planning.cut-candidate-order-result")]
public sealed record CutCandidateOrder(IReadOnlyList<int> Order);
```

Public names follow PXE1: the slot is `PlanningRules.CutCandidates` and its name is
`PlanningRules.CutCandidateOrderSlot`.

**The request.**
- **Requirement fields.** `ItemNo` is the cut item. `Kind`, `Document` and `LineNo` name the requirement as
  `DemandEntry` does (M8). `NeededOn` is its planning date d. `Remaining` is what is still uncovered when the stage is
  asked.
- **The entry fields by source:**

  | Field | `lot` | `receipt` | `planned-supply` | `own-receipt` | `new-purchase` / `new-production` |
  | --- | --- | --- | --- | --- | --- |
  | `Class` | remnant, opened or new (decision 8, PE25) | incoming | purchase | incoming | purchase |
  | `Alternative`, `InputItemNo` | the pattern's | the pattern's | the pattern's | null | the pattern's |
  | Key | `Lot` | `OrderNo`, `LineNo` | `ProposalId` | `OrderNo`, `LineNo` | none |
  | `Coil`, `Coils` | 0, 1 | the coil group's index in its source (by group order, a left-over coil before the whole coils, PE32(7)) and its count of equal coils | as receipt | 0, 1 | 0, 0 |
  | `Width` | the lot's width (a lot with unknown width never fits, so it is never offered) | `nominalWidth` | `nominalWidth` | null | `nominalWidth` |
  | `AvailableLength` | the lot's available length | one coil's length | one coil's length | the outstanding quantity | null |
  | `AvailableOn` | null | the receipt date | the supply's due date | the receipt date | the arrival (or production due date) |
  | `SupplyRank` | index in the material's supply order | index in the material's supply order | null | index in the cut item's supply order | null |
  | `Offer` | null | null | null | null | set |

- **The cut fields of a pattern entry.**
  - `CutStart` is the start the cut would use (`Target`, joining included).
  - `PieceLength` (ℓ with scrap, PE32 M2) and `OutputPerBatch` (n) come from the pattern on the BOM version valid then.
    They are null when no version is valid or the pattern does not match. Such a candidate is listed, as today, and
    gives no batch when it is taken.
  - `MaterialCost` is m (planning.md *Cutting*), null when unknown.
  - `CostPerUnit` is round6((m × ℓ − b + o) ÷ n), null when m or the option is unknown.
  - All of these are null for `own-receipt`.
- **`Offer`** holds the chosen sourcing version (vendor, valid-from, currency, unit price, lead time, order date,
  arrival, on time against s). For production it holds the material's lead time, start and due date, with the vendor
  fields null.

**Canonical order.**
- `coils`: alternative (ordinal), then input item (ordinal), then lots before receipts before planned supply. Lots go
  by lot (ordinal), receipts by order number (ordinal) and line, planned supply by proposal id (ordinal), then
  `Coil`. Own receipts come last, by order number (ordinal), then line.
- `new-supply`: alternative (ordinal). Each alternative has at most one offer, because its input is either purchased or
  produced.

**Built-in** (today's code, moved):
- **`coils`** is `CompareCandidates` (`CutStep.cs` 118–171):
  1. class rank;
  2. within `incoming`, `AvailableOn`, then an own receipt before a material coil;
  3. `CostPerUnit`, unknown last;
  4. `AvailableLength` ascending;
  5. alternative, then input item (ordinal; null as empty);
  6. for two own receipts, the order number in number order (`DocumentNumbers.Comparer`), then the line;
  7. for two pattern entries, the source key (lot ordinal; order number in number order, then line; proposal id in
     number order), then `Coil`;
  8. the canonical index.

  The last key never decides today, because sources of different kinds are always in different classes. It makes the
  order total.
- **`new-supply`** is the ranking in `Supply` (`CutStep.cs` 391–404):
  - first the offers on time (when there are any), by `CostPerUnit` (unknown last);
  - then the rest, by `Arrival`, then `CostPerUnit` (unknown last);
  - ties in both parts by `LeadTimeDays`, purchase before production, `VendorName.ToUpperInvariant()` (ordinal), vendor
    id (`D`, ordinal), `ValidFrom`, alternative.

  The first entry is today's choice.

**Check.** `Order` is a permutation of 0 … n − 1 ("The order must list each of the n candidates exactly once."). A
failed check is `kernel.rule-result-invalid`.

**Effect.**
- `coils`: the cut step takes the candidates in `Order`. Each takes min(the batches still needed, ⌊available ÷ ℓ⌋)
  batches, coil after coil within a group. An own receipt gives an `incoming` part. Everything else is as in planning.md
  *The cut step*.
- `new-supply`: the offer at `Order[0]` is created, sized (below) and cut from. The rest of the order is not used.

### The cut step and the existing slots

**`planning.sourcing-choice`** (PX3-3, PX3-4). `SourcingChoiceRequest` gains the optional last member `Cut`
(`SourcingCutNeed(string CutItemNo, string Alternative, IReadOnlyList<decimal?> CostPerUnit)`). It is null for a plain
purchase need, so X1's requests and schemas only gain a nullable member.
- The candidates are the versions of `Candidates(material, s)` whose pair fits (`FitOption` not null), in X1's
  canonical order. There is no ask without a fitting version.
- `CostPerUnit[i]` is candidate i's cut cost per unit, round6((`Cost` × ℓ − b + o) ÷ n), on the option `FitOption`
  gives for that candidate's arrival (its own join and start). It has the same length as `Candidates`.
- **Built-in:** without `Cut`, X1's. With `Cut`, X1's keys with `Cost` replaced by `CostPerUnit[i]` (unknown last), as
  PX3-3 lists.
- **Check:** X1's.
- When no offer is left, the vendorless purchase follows PX3-4.

**`planning.supply-order`** (PX3-5). Nothing is asked again. `SupplyRank` is read off the order that X1's ask already
returned for the item.

**`planning.lot-size`** (PX3-7). `LotSizeRequest` gains the optional last member
`Cut` (`CutSupplySize(decimal? CoilLength, decimal? PieceLength, decimal? CutBatches, decimal? Floor)`). It is null
for every proposal except a supply the cut step creates.

The lot-size rule is asked twice for such a supply:
- **When the supply is created**, before its virtual coils are split:
  - `Served` = `CutBatches` × `PieceLength`, where `CutBatches` is ⌈`Remaining` ÷ n⌉ of the chosen option;
  - `CoilLength` is the material's `nominalLength`;
  - `Floor` is null;
  - `MinimumQuantity` and `OrderMultiple` are those `Supply` sets today;
  - `OutputPerBatch`, for a production supply on a co-product version, is the material's own output per batch on that
    version. It is null when the material is not an output of that version (today's `SizeTo`; this is not X1's fallback
    to the first output);
  - `ItemNo` is the material, and `PieceLength` is ℓ with scrap (PE32 M2) of the chosen option;
  - `VendorId`, `Alternative` and the dates are as in X1.
- **When the material's own later demand joins the supply** (PE32(o)):
  - `Served` = everything the supply serves;
  - `Floor` = its current quantity;
  - `PieceLength` and `CutBatches` are null;
  - `OutputPerBatch` follows the creation rule above (the material's own output per batch, no fallback), because
    `ResizeCutSupply` sizes with `SizeTo`.

**Built-in** with `Cut` set:
- At creation, q is computed as follows. When `CoilLength` is set and ⌊`CoilLength` ÷ `PieceLength`⌋ > 0, q =
  ⌈`CutBatches` ÷ ⌊`CoilLength` ÷ `PieceLength`⌋⌉ × `CoilLength`. Otherwise q = `Served`.
- On a resize, q = ⌈`Served` ÷ `CoilLength`⌉ × `CoilLength` when `CoilLength` is set, otherwise `Served`.
- Then, in both cases: raise q to the minimum, then up to a whole multiple. With `OutputPerBatch` set, `Batches` =
  ⌈q ÷ `OutputPerBatch`⌉ and q = `Batches` × `OutputPerBatch`.
- On a resize, when q is below `Floor`, q is sized again from `Floor`: raised to the minimum, up to a whole multiple,
  and with `OutputPerBatch` set to whole batches, as above (PXE39). So the result is never below `Floor`.

This is `CoilLength`, `SizeTo` and `ResizeCutSupply` of `CutStep.cs` 541–550 and 940–978.

**Check.** X1's lot-size check, unchanged. X1's bound includes the built-in quantity, so whole coils are always within
it. There is no floor rule in the check (PXE38): on a resize, the planner keeps max(answer, `Floor`), with the batches
of the larger, so an answer below `Floor` is clamped, not refused.

**Effect.** At creation, the supply's quantity and batches are the answer, and its virtual coils are split from that
quantity (`nominalLength` coils, the last one shorter). The answer covers at least one batch: it is ≥ `Served` ≥ ℓ, and
a fitting material's `nominalLength` is empty or ≥ ℓ. So a valid answer never leaves a supply without a cut.

An answer below whole coils, such as `toy.exact`, can fit fewer batches than needed when coils carry waste. The
cut step's loop then makes another supply for the rest, as it already does when one supply is not enough.

### The read (X3): read set, prefetch and cost

- **Slots.** `PlanningRules.Slots` lists the five slots, and `PlanningReads` opens the session with all of
  them. `IPlanningRules` gains `OrderCutCandidates`, on `BuiltInAsks` and `SessionAsks` as in X1.
- **Basis.** The binding record `rule-binding/{company}:planning.cut-candidate-order` enters the session's `Reads` when
  it exists. With no binding record and no refinement, the session adds nothing, so the basis of every plan, cut or
  not, is today's byte for byte. Once it exists, it is in the basis of every plan of that company, including plans
  with no cut item, as for the four X1 slots (PX104).
- **Provider reads** go through the session and enter the basis (absent streams at 0).
  - The cap stays 64 + 2 × scope items. It counts streams, and a scope's coils are lots, not items. A cut provider
    that reads one stream per lot or coil can reach `kernel.rule-reads-exceeded` on a coil-heavy plan. Providers
    should read per item (the cut item or the material) and declare a prefetch (*Known limits*).
  - **Prefetch.** A provider's `IRulePrefetch<CutCandidateOrderRequest>` sees each request of the discovery pass. Cut
    requests depend on earlier answers: a different order leaves different coils, which changes the next requirement's
    candidates. A prefetch keyed on `ItemNo` or `InputItemNo` is therefore usually complete; a miss costs one more
    pass. A prefetch keyed on lots may miss a lot that only the real pass sees. The real passes then load the missing stream and run again, within the bound of
    X1 decision 7 (`passes` = 64 + 2 × items + 2).
- **Asks and request size.**
  - Stage `coils`: one ask per cut requirement that reaches the cut step.
  - Stage `new-supply`: one ask per new-supply attempt. Each successful attempt cuts at least one batch, so attempts
    are bounded by the requirement's batches.
  - Sourcing: one ask per (attempt, purchased alternative).
  - Lot size: one ask per cut supply created or resized.
  - A `coils` request lists O(lots + receipt coil groups + planned supply coil groups) of the cut item's pattern
    inputs. Equal virtual coils are one entry (PE32(7)), so the request stays within the read's O(scope) bound
    (planning.md decision 14).
- **Simulate.** The plan is a read. `planning.save-proposals` never asks a rule: its validator checks the cuts it is
  given (planning.md decision 5). A set saved from a plan read under a bound cut rule is therefore validated, simulated,
  stored and accepted exactly like any other (PX64). Its basis covers the binding, so changing the binding makes the
  set stale (PX65).

### Givens (X3)

G-RULES gains these providers (registered by `toy.planning-rules`; none ships):

| Provider | Slot | Answer |
| --- | --- | --- |
| `toy.cut-cheapest` | cut | both stages: by `CostPerUnit` (unknown last), ties in `previous` order |
| `toy.cut-by-supply-rank` | cut | `coils`: by class rank, then `SupplyRank` (null last), ties in `previous` order; `new-supply`: `previous` |
| `toy.cut-drop` | cut | `previous` without its last entry |
| `toy.cut-throws` | cut | throws |
| `toy.cut-preferred-coil` | cut | reads `toy-preferred-coil/{company}:{ItemNo}` (a lot) and puts the entries of that lot first, then `previous`. Its prefetch is that one stream |
| `toy.cut-coil-notes` | cut | reads `toy-coil-note/{company}:{Lot}` for every `lot` entry (no prefetch) and answers `previous` |
| `toy.record-cuts` | cut | `previous`, recording each request and answer |
| `toy.prefer-v1` | sourcing | the first candidate with vendor V1, else `previous` |

### Scenarios (X3)

**Derived values.** The expected rows of PX48–PX57 were derived by hand from the code and from MRP10, MRP51, MRP54,
MRP55, MRP57 and MRP71. They are **derived, to be checked against MRP10/51/54/55/57/71** by the test author. A
mismatch is reported as an erratum (PXE…), not fixed silently in the tests.

#### 7. Declarations and the default (X3)

| # | Given | When | Then |
| --- | --- | --- | --- |
| PX45 | The shipped catalog | `GET /system/modules`; run the contracts generator | `Rules` has the **five** planning slots, `planning.cut-candidate-order` among them, each `built-in`. Schemas exist for `planning.cut-candidate-order-request` and `-result`, and the reference's *Decision rules* page lists it. The sourcing and lot-size request schemas have the nullable `cut` member. PX1 and PX4 read "five" once X3 ships. The tests allowed to change are listed under PX46 |
| PX46 | Every given of MRP50–MRP89, no binding record | The same reads and commands as those scenarios | Rows, proposals, cuts, warnings and `basis` are byte-identical to their expected results. `PlannerVersion` is unchanged. The existing tests pass with exactly these edits and no others: the slot lists in `PlanningRuleBuiltInTests` (line 31) and `PlanningRulesContractTests` (line 32, `SlotNames`) and `SystemModulesHostTests` (line 38, `DecisionRulePoints`) gain `planning.cut-candidate-order`; the member lists of `planning.lot-size-request` (`PlanningRulesContractTests` line 137) and `planning.sourcing-choice-request` (line 129) gain `cut` |
| PX47 | MRP51, G-RULES installed with the X3 providers, no binding | MRP51's read | Identical to MRP51. No installed provider runs (spies 0) |
| PX48 | MRP51, `planning.cut-candidate-order` bound to `toy.record-cuts` | MRP51's read | Identical to MRP51. The first request is stage `coils`, BLANK, `production-component` `MO-1` line 1, `NeededOn` 9 Dec, `Remaining` 1. Five entries in canonical order: 0 `lot` K-21 (A, COIL-2000, opened, 33, cost per unit 49.500000, `SupplyRank` 0); 1 `lot` K-22 (B, COIL-1000, new, 24, 51.000000, rank 0); 2 `lot` K-23 (B, remnant, 7, 51.000000, rank 1); 3 `receipt` PO-2/1 (B, incoming, coil 0 of 1, 30, available 16 Dec, `CutStart` 16 Dec, 52.500000, rank 2); 4 `lot` K-24 (C, COIL-1250, new, 24, 57.000000, rank 0). Every other `CutStart` is 8 Dec. K-25 is not offered (1000 < 2000). The built-in answer is **[2, 0, 1, 4, 3]**. The second request (P-1/1, 12 Dec, `Remaining` 4) has K-23 at 4 m |
| PX49 | MRP54, the sourcing, cut and lot-size slots bound to recorders (`toy.record-sourcing`, `toy.record-cuts`, `toy.record-lots`) | MRP54's read | Identical to MRP54. Nothing is asked at stage `coils`, because MRP54 has no stock or receipts. Three sourcing asks, all with `NeededOn` 10 Jan 2027: A, `Cut` (BLANK, A): COIL-2000 V1; B: COIL-1000 V1 and V2, `Cut.CostPerUnit` aligned (V1 52.500000, V2 48.000000), where the built-in answer is V2's index; A's `CostPerUnit` is [51.000000] and C's [54.000000]; C: COIL-1250 V2. Then one `new-supply` request: 0 A COIL-2000 V1 (on time, 51.000000), 1 B COIL-1000 V2 (on time, 48.000000), 2 C COIL-1250 V2 (on time, 54.000000), built-in **[1, 0, 2]**. Lot-size ask for P-1: `Served` 30, `Cut` (`CoilLength` 30, `PieceLength` 3, `CutBatches` 10, `Floor` null), minimum 30, multiple 30, built-in 30 |

#### 8. Bound providers (X3)

| # | Given | When | Then |
| --- | --- | --- | --- |
| PX50 | MRP51 with `planning.cut-candidate-order` bound to `toy.cut-cheapest` | `planning.requirements` and `planning.proposals?itemNo=DOOR…` | MO-1/1's first ask answers K-21 first (49.50 < 51.00, class ignored). **P-2** BLANK **A**, start 8 Dec, due 9 Dec: K-21 1 batch, quantity 2, excess 1. P-1/1 (12 Dec) takes that excess and joins P-2 (9 Dec ≥ 12 − 3) with 2 more batches from K-21. P-2 has K-21 3 batches (9 m, 24 m left), quantity 6, excess 1. Area 18.000, yield 100.00, material 288.00, operations 9.00, total 297.00, 49.500000 (as MRP71's P-2). The BLANK rows are MRP10's. COIL-2000 P-2/1, 8 Dec, 9: stock K-21 9 (`opened`). K-23, K-22, K-24 and PO-2 are not cut, and there is no P-3. The basis differs from MRP51's |
| PX51 | MRP57 with `planning.cut-candidate-order` bound to `toy.cut-by-supply-rank` | MRP57's read | The built-in supply order of COIL-1000 is K-22, K-23, K-26 (no expiries: by lot). Both remnants are class 1, and K-23 (rank 1) goes before K-26 (rank 2). **P-1** BLANK B cuts K-23 2 batches (6 m, 1 m left, `endPiece` true). K-26 is not cut. Per unit 51.000000. **Then** also bind `planning.supply-order` to `toy.reverse-lots`: COIL-1000's order becomes K-26, K-23, K-22, and the result is MRP57's (K-26 1 batch, 2 m left; K-23 1 batch, 4 m left). The bound supply order reached the cut step through `SupplyRank` |
| PX52 | MRP54 with `planning.sourcing-choice` bound to `toy.prefer-v1` | MRP54's read | The sourcing asks choose A: COIL-2000 V1, B: COIL-1000 **V1** (52.500000 per BLANK) and C: COIL-1250 V2 (`previous`). All are on time, and the built-in `new-supply` order puts A first (51.000000). **P-1** purchase COIL-2000 V1, 15 m → **60 m** (one coil of 60; minimum 60, multiple 60) × 33.00 EUR, order date 27 Dec, due 10 Jan 2027. **P-2** BLANK A, 5 batches from P-1, start 10 Jan, due 11 Jan 2027, quantity 10, excess 0. Material 495.00, operations 15.00, total 510.00, 51.000000. 45 m of P-1 is left |
| PX53 | MRP54 with `planning.sourcing-choice` bound to `toy.decline` | MRP54's read | All three asks decline, and there is no production offer. The vendorless purchase is for the first alternative whose purchased input fits (A). **P-1** purchase COIL-2000, no vendor, order date 27 Dec (10 Jan − 14), due 10 Jan 2027, 60 m (one coil, with no item minimum or multiple). **P-2** BLANK A, 5 batches from P-1, quantity 10. `materialCost`, `totalCost` and `costPerUnit` are empty. Warnings `planning.cut-sourcing-declined` for COIL-2000, COIL-1000 and COIL-1250 (`provider` toy.decline, `cutItem` BLANK). No `planning.no-sourcing`, because the vendorless material COIL-2000 was itself declined |
| PX53b | MRP54 with COIL-2000's sourcing V1 blocked, and `planning.sourcing-choice` bound to `toy.decline` | MRP54's read | A has no usable version, so it is not asked. B (COIL-1000) and C (COIL-1250) are asked and decline. No offer is left, and the vendorless purchase is for A, the first alternative whose purchased input fits: **P-1** purchase COIL-2000, no vendor, order date 27 Dec, due 10 Jan 2027, 60 m, and **P-2** as PX53. Warnings: `planning.cut-sourcing-declined` for COIL-1000 and COIL-1250 (`cutItem` BLANK), and `planning.no-sourcing` for COIL-2000 (not declined) |
| PX54 | MRP55 with `planning.lot-size` bound to `toy.exact` | MRP55's read | The lot-size ask for P-1 has `Served` 15 (5 batches × 3) and `Cut.CoilLength` 60. `toy.exact` answers 15. **P-1** COIL-2000 V1 **15 m**, order date 13 Dec, due 27 Dec, below V1's minimum: replacing the minimum is the point of the rule. It is one virtual coil of 15 m. **P-2** BLANK A, 5 batches from P-1, quantity 10, and P-1's cut has `lengthLeft` 0 |
| PX55 | MRP55 with `planning.lot-size` bound to `toy.short` | MRP55's read | Refused `kernel.rule-result-invalid` (`slot` planning.lot-size, `provider` toy.short, `problem` "The quantity must cover the 15 the proposal serves.") |
| PX56 | A unit test of `PlanningRules.LotSizing`: a purchase, `Served` 70, no minimum or multiple, `Cut` (`CoilLength` 60, `Floor` 120), answer 100 | Check; built-in | The check passes 100 (it covers the 70 served; there is no floor rule, PXE38). The planner keeps the supply at 120, its current quantity and batches. The built-in answers 120 (⌈70 ÷ 60⌉ × 60 = 120) |
| PX57 | MRP51 with `planning.cut-candidate-order` bound to `toy.cut-preferred-coil`, and `toy-preferred-coil/{company}:BLANK` = K-22 | MRP51's read | MO-1/1: **P-2** BLANK B, start 8 Dec, due 9 Dec, K-22 1 batch. P-1/1 (4, no excess to take) joins P-2 with 4 batches from K-22. P-2 has K-22 5 batches (15 m, 9 m left, `endPiece` false), quantity 5. Material 240.00, operations 15.00, total 255.00, 51.000000. No P-3. COIL-1000: MO-2/1 6 reserved K-22, and P-2/1 8 Dec 15: stock K-22 15 (`new`). One discovery pass, one load, one real pass. The basis also changes when the record changes (PXE8) |

#### 9. Refusals and uninstalling (X3)

| # | Given | When | Then |
| --- | --- | --- | --- |
| PX58 | MRP51 with `planning.cut-candidate-order` bound to `toy.cut-drop` | MRP51's read | Refused `kernel.rule-result-invalid` (`slot` planning.cut-candidate-order, `provider` toy.cut-drop, `problem` "The order must list each of the 5 candidates exactly once."). No rows: never a partial plan |
| PX59 | MRP54 bound to `toy.cut-drop` | MRP54's read | Stage `coils` is not asked (no fitting candidate). The `new-supply` ask is refused `kernel.rule-result-invalid` ("… each of the 3 candidates exactly once.") |
| PX60 | MRP51 bound to `toy.cut-throws` | MRP51's read | Refused `kernel.rule-provider-failed` (`slot` planning.cut-candidate-order) |
| PX61 | PX50, then the catalog rebuilt without `toy.planning-rules` | MRP51's read; MRP23's read (COIL-1000, no cut item) | MRP51: refused `kernel.rule-provider-missing` (args `slot` planning.cut-candidate-order, `provider` toy.cut-cheapest; suggests `rule-binding.set`). MRP23: not refused, because the slot is never asked (PXE33). Its rows and proposals equal MRP23's, and its basis includes the binding record |
| PX62 | PX50, then `rule-binding.set` `planning.cut-candidate-order` `built-in` | MRP51's read | Rows, proposals and cuts equal MRP51's. The basis is not MRP51's: it includes the binding record at version 2 |
| PX63 | Master data, G-PATTERNS, no G-PLAN stock or orders (no K lots), COIL-1000 lots L-01 … L-80 of 30 m each, width 1000 (all fit B), a released sale SO-5 BLANK 10 requested 14 Dec; `planning.cut-candidate-order` bound to `toy.cut-coil-notes` | `planning.requirements?itemNo=BLANK…` (scope BLANK, COIL-2000, COIL-1000, COIL-1250: 4 items) | Refused `kernel.rule-reads-exceeded` (args `max` 72): 80 streams > 64 + 2 × 4 |

#### 10. Determinism and simulate (X3)

| # | Given | When | Then |
| --- | --- | --- | --- |
| PX64 | PX50 | An agent reads `planning.proposals` (every page) and runs `planning.save-proposals` with `setId` S1, the read's scope, proposals and basis; simulate, then execute; then a person accepts S1 | The simulation returns the same event as execute and writes nothing. PLN-1 holds P-1 DOOR 4 and P-2 BLANK A (K-21 3 batches) with PX50's figures. The acceptance's follow-ups: `production.create-order` for P-1 and for P-2 (alternative A, batches 3, `plannedLots` [line 1, K-21, 9]), `sourceRef` PLN-1/P-k, drafts |
| PX65 | PX64 before the acceptance, then `rule-binding.set` `planning.cut-candidate-order` `built-in` | Read the set record | Warning `planning.proposals-stale` (the binding is in the basis). It is a warning only: *Accept* still commits |
| PX66 | PX64 before the acceptance, then the catalog rebuilt without `toy.planning-rules` | Read the set record | Warning `planning.stale-check-failed` (args `code` kernel.rule-provider-missing, `slot` planning.cut-candidate-order, `provider` toy.cut-cheapest). The record renders, and *Accept* and *Discard* are declared (PXE28) |
| PX67 | MRP79's schedule, with the cut slot bound to a provider that is then uninstalled | The run on 7 Dec | The occurrence is refused with `kernel.rule-provider-missing` as an input error (decision 8). No set is saved |
| PX68 | Two reads of PX50, and two of PX57, each with the same state | Both | Byte-identical rows, proposals, warnings and basis |
| PX69 | PX64 | For each committed command, re-simulate it at its recorded read versions (PXE29) | The same decision as committed |

### Errors (X3)

There are no new error codes. There is one new warning code, `planning.cut-sourcing-declined` (PXE37).
- The reads return the kernel's `kernel.rule-provider-missing`, `kernel.rule-provider-failed`,
  `kernel.rule-result-invalid` and `kernel.rule-reads-exceeded` with `slot` planning.cut-candidate-order (rule-bindings
  §5).
- New check texts:
  - "The order must list each of the n candidates exactly once." (`planning.cut-candidate-order`).
  - `planning.lot-size` gains no check text: an answer below a resize's `Floor` is clamped (PXE38).
- The cut step warns `planning.cut-sourcing-declined`, with field `itemNo`, args `item` = the material, `provider` and
  `cutItem`, and its own text (PX3-4, PX53, PXE37). PXE23 applies to `provider`. X1's `planning.sourcing-declined` is
  unchanged and is not given by the cut step. `planning.no-sourcing` is given for the
  vendorless material only when it was not itself declined (PX53b).
- `planning.no-sourcing`, `planning.replenishment-none`, `planning.cut-chain-unsupported`,
  `planning.nominal-width-missing`, `planning.no-bom-version` and `planning.pattern-mismatch` are unchanged.

### Labels (X3)

| Key | en | et |
| --- | --- | --- |
| `planning.cut-candidate-order` | Coil choice for cutting | Rulli valik lõikamisel |
| `stage`: `coils` / `new-supply` | Coils / New supply | Rullid / Uus varu |
| `source`: `lot` / `receipt` / `planned-supply` / `own-receipt` / `new-purchase` / `new-production` | Lot / Receipt / Planned supply / Own receipt / New purchase / New production | Partii / Laekumine / Planeeritud varu / Oma laekumine / Uus ost / Uus tootmine |
| `supplyRank` | Place in stock and receipt order | Koht varude ja laekumiste järjekorras |

The description (System page) is *Remnants first, then opened and new coils, then incoming material; within each the
lowest cost per unit, then the shortest coil. New supply: the cheapest on time.* / *Esmalt jäägid, siis avatud ja uued
rullid, siis saabuv materjal; igas grupis madalaim ühiku kulu, siis lühim rull. Uus varu: odavaim õigeaegne.* The
descriptions of `planning.sourcing-choice` and `planning.lot-size` are unchanged.

### Invariants (X3, property-tested)

Over random G-PATTERNS-like states (coils with random widths, lengths, remnant lengths and expiries, patterns of 1–3
pieces, receipts, sourcings, production-replenished materials, demands) and random bindings of the five slots:

| # | Property |
| --- | --- |
| PX106 | **No binding, no change, cut plans included.** With no binding record, the reads return byte-identical rows, proposals, cuts, warnings and basis to a planner that calls each slot's initial function directly, and to the planner before X3. The oracle for the latter is a frozen, test-only reference copy of the pre-X3 `Supply` ranking and `CompareCandidates` (and the P2 and P3 expected results). The generator must produce cut joins inside the batching window, several sourcing versions per alternative, and ℓ ÷ n < 0.5 with six-decimal costs, so that joins differ between versions and round6 makes costs tie. This covers PX3-3's equivalence |
| PX107 | **Cut invariants hold under every valid provider.** MRP61's fit properties hold for every plan returned: width ≥ used width; Σ batches × ℓ per coil ≤ available; whole batches; no batch spans two coils. Every supply the cut step created has a cut drawing on it. Every chosen vendor is one of the candidates. Every cut supply's quantity is ≥ the length it was sized for, and on a resize ≥ its quantity before. MRP61's "no fitting candidate of a lower class left" holds only for the built-in order |
| PX108 | **Deterministic, and the binding is in the basis.** The same state and bindings give the same plan, with or without prefetches. Creating or changing the `planning.cut-candidate-order` binding, or any stream its provider read, changes the basis of every plan in that company that opened the session, and of no other company's plan |

PX101 (checked results or a typed refusal) and PX102 extend to the fifth slot as written.

### Changes to other specs (X3)

**planning.md**, made in this PR (orchestrator, 5 Dec 2026):
- Decision 6: the cut step's candidate order is the built-in rule of `planning.cut-candidate-order`.
- Decision 7: first-fit decreasing is over the order that rule answers. The planning order of cut items stays fixed.
- *Cutting*, *The cut step*:
  - the class and key order is the built-in rule of the slot (stage `coils`);
  - the new-purchase choice asks `planning.sourcing-choice` per alternative, then ranks the offers by the slot's
    built-in rule (stage `new-supply`);
  - the supply's size is the built-in rule of `planning.lot-size` with `Cut` (PE32(2), PE32(o)).
- *Errors*: the cut step warns `planning.cut-sourcing-declined` (PXE37).
- Stale statements corrected: decision 6 (own stock follows `planning.supply-order`, not "the P1 lot order"), decision
  7 (an agent or a bound rule can change the cut, not "only through decision 5"), the full built-in key list in *The
  cut step*, and MRP61's lower-class property (with the cut slot unbound).

**rule-bindings.md**, made in this PR: §6's "The shipped catalog lists five rules" (line 333) becomes **six rules**:
the five planning rules and `projects.invoice-line-text`.

**docs/system** (implementer, in the X3 implementation PR): `components/Modules.Planning.md` (line 188, *Rule session
(X1)*) says the session opens "the four planning slots"; it must say five and describe the cut step's asks.

**Release note (X3).** A company that has already bound `planning.lot-size` will see its coil purchases and the cut
step's production supply sized by that provider too, not only its plain proposals. A company that has bound
`planning.sourcing-choice` will see it choose the coil vendors too; an X1 provider that ignores `Cut.CostPerUnit` can
choose another vendor than the built-in rule, which ranks coil offers by the cut's cost per unit. A provider that
declines leads to vendorless coil purchases (PX53).

**This spec.** Decision 1, the *Increments* table, *Known limits* and *Not in this spec* now point here (edited with
this amendment).

### Not covered by X3

- **Not bindable:**
  - the planning order of cut items (longest ℓ first);
  - joining a cut into an earlier cut proposal (`Target`, the batching window);
  - the lot classes' thresholds (`remnantLength` and `nominalWidth` are parameters, not rules);
  - the fit test;
  - "a batch never spans two coils";
  - slitting chains (PE32(n)).

  These are the cut step's structure, as the phase structure is P1's (*Known limits*). A company that wants another
  structure saves an outside plan (X2).
- A provider cannot leave out a fitting candidate, make two new supplies in one attempt, or fall back to its second
  offer when the first gives no batch (PX3-2).
- The built-in cut order does not follow a bound supply order by itself (PX3-5). Planning ships no named provider that
  does (PX3-10). A company module provides one, as `toy.cut-by-supply-rank` shows.
- `planning.save-proposals` checks an outside set's cuts for validity, not for following any cut rule (as X2).
- Pattern choice by area or yield, and ranking with credit for other pieces (planning.md decision 10), are not inputs
  of the built-in rule. The request carries the pattern's alternative and input, so a provider can rank by them.
- Cut providers that read per lot can hit the read cap (PX63). The cap is not changed.
- The vendorless fallback (PX3-4) stays the first fitting alternative in code order and is not a rule: it is the last
  resort when no rule gives an offer.

## X1 errata (PXE1…)

Found by the test author, 5 Dec 2026, while writing the X1 tests. **For the orchestrator:** each item is a question with
a proposed reading, and the tests follow that reading. Rule on each one, or say which tests to change. The public
surface is listed in `tests/NewDay.Modules.Planning.Tests/Rules/SIGNATURES-X1.md`.

- **PXE1 (public names).** The slots are `PlanningRules.Sourcing`, `.Demands`, `.Supplies` and `.LotSizing`. Their
  names are `PlanningRules.SourcingChoiceSlot` and so on, and `PlanningRules.Slots` lists all four in declaration order.
  The C# names avoid clashing with the result records `SourcingChoice`, `DemandOrder` and `LotSize`. The tests use the
  code strings of the two new planning codes, so `PlanningErrors` gains the constants with the implementation.
- **PXE2 (how a read is refused).** A `kernel.rule-*` refusal reaches the caller as `QueryRefusedException` with the
  session's `TypedError` unchanged: code, field null, args `slot`, `provider`, `problem` or `max`, and the suggestion
  `rule-binding.set`. The same holds for `PlanningReads.PlanAsync` and for `planning.requirements`,
  `planning.proposals` and `planning.plan`.
- **PXE3 (the lot-size bound cannot overflow).** In PX13b, `toy.exact` answers 5 × 10²⁸. The bound
  1000 × 5 × 10²⁸ is outside `decimal`'s range, and RBE16 makes a throwing check `kernel.rule-result-invalid`, which
  contradicts PX13b. Proposed reading: when the bound does not fit in `decimal`, it is treated as unbounded, so the
  check does not throw. Test: `Lot_size_check_bound_does_not_overflow_for_amounts_near_decimals_range`.
- **PXE4 (numbers in check texts).** Numbers are written invariant, without trailing zeros: "59" and "60000", even
  when the value carries a scale such as 59.000000.
- **PXE5 (check texts the spec does not word).** Proposed texts:
  - "The quantity may have at most 6 decimals."
  - "The quantity of a serial item must be whole."
  - "The batches must be a whole number of at least 1."
  - "The quantity must be the batches times the output per batch."
  - "Batches are only for a co-product BOM."

  The tests assert only that these problems are reported, and that PX22's text contains "batch".
- **PXE6 (PX12).** A second copy of G-PLAN in another company is replaced by MRP47's "Teine OÜ", which has its own
  DOOR and sales order. Both directions are tested:
  - Demo OÜ bound to `toy.prefer-v2` leaves Teine's plan and basis unchanged.
  - Teine bound leaves Demo's MRP23 plan and basis unchanged.
- **PXE7 (PX13 is a planner unit test).** The test builds the planner's input (`PlanInput`, `ItemInput`, `FirmDemand`;
  internal) by hand and calls `Planner.Plan(input, rate, IPlanningRules)`. The rules are either
  `PlanningRuleAsks.BuiltIn` or `PlanningRuleAsks.On(session)`. An overflow throws `QueryRefusedException`
  `planning.amount-out-of-range` (field `itemNo`, arg `item`). If the implementation reshapes the planner's input, it
  adapts the test's input builder only, not its assertions.
- **PXE8 ("the basis includes X@v").** The basis is a SHA-256, so the tests show inclusion by change. They check that:
  - creating or changing the version of the stream changes the basis, and the rows do not change;
  - a binding in another company changes nothing.

  They cannot tell an `@0` entry from the entry's absence before the record exists.
- **PXE9 (supply order for an item with no supplies).** "Once per item" does not say whether an item with no stock and
  no receipts is asked with an empty list. Proposed reading: it is not asked, as demand-order skips an empty phase. No
  test depends on it.
- **PXE10 (test-only providers).** G-RULES also has the following. None of them is in the spec's table:
  - `toy.sourcing-throws`, for PX26;
  - the recorders `toy.record-sourcing`, `toy.record-demands`, `toy.record-supplies` and `toy.record-lots`, which
    answer `previous`. They show the requests and the built-in answers for PX15 and PX24.
- **PXE11 (sourcing with no candidates).** Sourcing is asked for every purchase need, also with no candidates; then
  the built-in answer is null. A null answer with no candidates is today's no-sourcing path (`planning.no-sourcing`),
  not `planning.sourcing-declined`, which needs candidates (decision 12). `toy.index-out` with no candidates answers 0
  and is refused "The choice must be one of the 0 candidates.".
- **PXE12 (PX14's details).** The safety stock is dated 7 Dec, and P-1's excess is available only from its due date
  (20 Dec; planning.md step 1). So the safety stock does not take the excess; it joins P-1, whose dates stay. The
  results are:
  - the row `proposed P-1 40 late`, status `late`;
  - P-1's pegging `[SO-3/1 19, safety-stock 40]`;
  - P-1 not late (on time for the need that created it).

  The Net request has two entries, and sales-first answers [1, 2, 0] for Firm.
- **PXE13 (PX5's row).** SO-3/1's late proposed part makes its status `late` (PE3). P-1 is `late: true`, ordered 7 Dec
  and due 28 Dec, its arrival.
- **PXE14 (`planning.sourcing-declined`).** It has field `itemNo`. Proposed: one warning per item and provider, like
  `planning.no-sourcing` per item. PX7 has one need only.
- **PXE15 ("one discovery pass, one load, one real pass").** This is observed as follows:
  - the bound provider is called exactly once per ask, so no real pass failed on a missing stream;
  - its prefetch was asked;
  - each provider stream was read from the store exactly once.
- **PXE16 (PX1).** PX1 is tested on `SystemOverview.Build` over the shipped catalog, with no Docker, and on
  `ModuleCatalog.DescribeSlot` and `DecisionRules`. The `GET /system/modules` route itself is covered by RB80.
- **PXE17 (descriptions).** Only the sourcing description is worded in the spec, so the tests pin only that one (a
  final full stop is allowed). The other three must be non-empty in en and et.
- **PXE18 (scale items).** `scaleItems` is the scope's item count, so PX27's cap is 64 + 2 × 101 = 266, with W-KIT
  counted.
- **PXE19 (lot-size check with a co-product BOM).** When `OutputPerBatch` is set, `Batches` null is "not a whole
  number ≥ 1".
- **PXE20 (toy answers on the other field).** `toy.short` and `toy.huge` keep `previous.Batches`. `toy.half-batch`
  keeps `previous.Quantity`.
- **PXE21 (PX24's alternative).** DOOR's production proposal carries alternative `1`, its default, as the proposal
  row does. A purchase request has `Alternative` null and the chosen `VendorId`.
- **PXE22 (Estonian "hankija", orchestrator, 5 Dec 2026).** Planning uses *hankija* for vendor (planning.md
  decision 11, m1). The sourcing rule's et title is **Hankija valik ostul**, and its et description is **Odavaim
  õigeaegne hankija; kui ükski pole õigeaegne, siis varaseim saabumine** (a final full stop is allowed). The *Labels*
  table and the description example above are corrected in place; PX1's tests expect these strings.
- **PXE23 (review of #558, orchestrator, 5 Dec 2026).** `planning.sourcing-declined` takes the `provider` arg only when a
  provider is bound. When an ordinary refinement declines and nothing is bound, the arg is left out and the text names
  no provider ("The company's vendor choice chose none of the vendors for {item}…"). The provider's name comes from
  the rule session's snapshot (`IRuleSession.BoundProvider`), never from a second read. A
  `StreamNotLoadedException` from outside the session ends the read after the pass that repeats it; it is not turned
  into a typed refusal (it cannot happen with today's loaders).

## X2 errata (PXE24…) (test author, 5 Dec 2026)

- **PXE24 (PX30's set id).** PX35 compares PX30's acceptance with PX44's baseline, which uses `setId` X1, and the
  follow-up ids include the set id. Reading: PX30 saves with `setId` X1 too, so the ids can be equal.
- **PXE25 (PX37 on the host).** G-APP's `acme-aps` is not in the dev seed. The test stands it in with an MCP agent
  token granted `planning.propose` only. Such a token cannot hold `planning.approve`, so the gateway's scope check
  answers 403 `auth.missing-scope` (as DD73 shows), not `auth.not-permitted`. Reading: either code, with 403, satisfies
  PX37.
- **PXE26 (PX40's acceptance).** "The follow-ups' own checks apply": K-21 still has 3 m in stock.
  `production.planned-lot-invalid` refuses only a lot that has no stock (or planned lots over the line's expected
  quantity), so `plannedLots` [1, K-21, 9] is valid and the acceptance commits. At release, 3 m of K-21 are reserved
  and the rest without a lot.
- **PXE27 (PX38 in process).** The in-process kernel checks no scopes, so PX38 is the acceptance run with an agent
  actor. The tests also refuse a plugin and a system actor: "a person only".
- **PXE28 (PX41, "Accept and Discard are shown").** They are record actions with `WhenField` `status` = `saved`. The
  test checks that the record renders with status `saved` and that both actions are declared.
- **PXE29 (PX43, "at its recorded read versions").** Reading: simulate the command again on a replay of the log up to
  the command, and expect the same steps, events, numbers, errors and warnings.
- **PXE30 (the field of `planning.stale-check-failed`).** It is not given. Proposed: `basis`. The tests do not pin it.
- **PXE31 (origin values).** The wire values of `origin` (record, list column and filter) are `plan` and `external`.
- **PXE32 ("printable" in `externalRef`).** Reading: any character outside Unicode category Cc. Line feeds and other
  control characters are refused; other Unicode is allowed.
- **PXE33 (PX41's givens).** MRP70's set has no purchase proposal: MRP51's plan has no purchase need, so it never asks
  `planning.sourcing-choice`, and a bound provider runs only when its slot is asked (rule-bindings §2). With the
  givens as written, the recomputation cannot be refused `kernel.rule-provider-missing`. Reading: the test adds a
  released sale of COIL-1000 100 requested 28 Dec before the save, so the set's plan has a purchase need. The rest of
  PX41 is unchanged.

## X3 errata (PXE34…) (test author, 5 Dec 2026)

- **PXE34 (PX106's oracle is golden data, not a frozen code copy).** PX106 asks for "a frozen, test-only reference
  copy of the pre-X3 `Supply` ranking and `CompareCandidates`". Copying them means the test author reads the
  implementation under test, which the process forbids. Ruled (orchestrator, 5 Dec 2026): the oracle is the pre-X3
  planner's output on fixed seeds instead. A generator (`X3World`) builds 300 worlds (seeds 1–300) with cut joins inside
  the batching window, several sourcing versions per alternative, ℓ ÷ n < 0.5 and six-decimal costs with round6 ties.
  Today's planner, run as a black box with every slot unbound, produced the canonical JSON of each plan (rows,
  proposals, cuts, warnings, basis), committed as `tests/NewDay.Modules.Planning.Tests/CutRules/Golden/px106-pre-x3.txt.gz`.
  PX106 asserts the post-X3 default reproduces it byte for byte, both without a rule session and with one. The file can
  be regenerated only behind the environment variable `NEWDAY_UPDATE_PX106_GOLDEN=1`, which CI never sets, and the
  regeneration refuses once Planning declares a fifth slot. The P2 and P3 expected results stay covered by their own
  scenario tests (PX46).
- **PXE35 (PX53b's given).** "COIL-2000's sourcing V1 blocked" cannot be a new version on G-SOURCING's 1 Dec
  (`planning.sourcing-version-past`). Reading: a blocked V1 version from 2 Dec; every date of MRP54's plan is later.
- **PXE36 (PX46's allowed edits and the test kits).** PX46 lists the only existing tests that may change. Two shared
  test kits change too, without changing any existing assertion: `PlanningRuleToys.Register` also registers the X3 cut
  toys (G-RULES is one module, so PX61's rebuilt catalog drops them with the others), and `CuttingWorld.AssertCuts`
  gains an optional `priority` argument (default `true`, today's behaviour) so PX107 can skip MRP61's priority property
  under a non-built-in cut order, as PX107 says. `CuttingKit.CostText` reads an empty cost as `-` instead of
  failing, so a failure message can describe a vendorless cut supply (PX53); its text for known costs is unchanged.
- **PXE37 (the cut step's declined warning has its own code; orchestrator ruling, 5 Dec 2026).** PX3-4 gave the cut
  step's decline the code `planning.sourcing-declined` with an extra arg and its own text. A warning code has one text,
  so the cut step's warning is `planning.cut-sourcing-declined` (field `itemNo`; args `item` = the material, `provider`,
  `cutItem`) with the text "The company's vendor choice ({provider}) chose none of the vendors for {item}, so {item} is
  not bought for cutting {cutItem}." It is given once per material and provider. X1's `planning.sourcing-declined` is
  unchanged and is never given by the cut step. PX3-4, PX53, PX53b, *Errors (X3)*, *Changes to other specs (X3)* and
  planning.md are corrected to the new code.
- **PXE38 (ruling M1, review of #569, 5 Dec 2026).** A lot-size answer below a resized cut supply's `Floor` is not
  refused: the planner keeps max(answer, `Floor`), with the batches of the larger (the supply keeps its current quantity
  and batches). An X1-style provider, which knows nothing of `Cut`, can answer `Served` on a resize; refusing that read
  would make binding `planning.lot-size` break cutting plans. The check loses its floor rule and its text "The quantity
  must be at least the f the supply already has."; PX56 is restated. PX107 checks the clamped result.
- **PXE39 (ruling M2, the unbound resize).** Before X3, a resize whose new size fell below the supply's quantity sized
  again from that quantity (minimum, multiple, co-product batches), so the result can be above the bare floor: with
  minimum 60, multiple 24 and floor 167 it is 168. The built-in keeps that, so unbound plans stay identical. PX106b
  checks it on a second golden set (`CutRules/Golden/px106b-resize-pre-x3.txt.gz`, `X3ResizeWorld`, seeds 1–300):
  worlds where the material has its own sale inside its batching window, so it joins a supply the cut step created
  (PE32(o)), and where a co-product material's order multiple does not line up with its output per batch. The golden
  data was produced by origin/main (8fa0e99d, no X3) in a separate worktree, with every slot unbound.
- **PXE40 (`Coil` at stage `coils`).** `CutCandidateEntry.Coil` numbers the coils of a candidate within one request.
  It is not a stable identifier across asks: the same virtual coil can have another index in the next request.
  Providers key coils by `Lot`, `OrderNo`/`LineNo` or `ProposalId` with `Coil` only within one answer.
