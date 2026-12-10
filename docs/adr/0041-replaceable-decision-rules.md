# ADR 0041: Replaceable decision rules

Status: proposed (issue #549). Date: 2026-12-05. Specs: [rule-bindings](../specs/rule-bindings.md) (kernel and host),
[planning-extensions](../specs/planning-extensions.md) (the first module). Extends ADR 0005 item 8 (chained tax
slots).

**Context.** Villem decided on 5 Dec 2026: every business decision rule ships a sensible default behind an extension
point, and a company can change the rule or replace the whole function with its own app. This applies to new work and,
retroactively, to existing modules.

The audit on #549 (main b4dcdfb) found:
- The mechanism exists. `ProviderSlot.Chained(name, initial)` in `Kernel.Abstractions/Hooks.cs` is a default plus
  overrides. Only `finance.tax-point`, `finance.tax-rate` and `finance.tax-reporting-date` use it for a decision rule.
- There is no per-company choice of provider. A provider must gate itself on company data, and every installed
  provider runs for every company.
- Most decision rules are static methods with no slot, for example sourcing in `Planner.cs` lines 243–302.
- Exclusive slots have no built-in default.
- There is no Wasm runtime yet.

A *decision rule* here means a choice a business could reasonably make differently: which vendor, which lot first,
how much to order, which price. Two kinds of rule are not decision rules:
- arithmetic that defines the books: posting balance, rounding to the currency's precision, and the costing formulas
  the invariants pin;
- **statutory rules**, where the law decides rather than the company: tax rates and tax points, legal caps, filing
  formats.

**Decision.**

1. **A decision rule is a chained slot whose initial value is the built-in rule.** It is declared
   `ProviderSlot.Chained(name, initial, check)`, and the owner module declares it a rule. The built-in rule is the
   `initial` function: pure, total, with no reads.
   - The request implements `IRuleRequest` (it names its company).
   - The request and the result are `sealed record`s with contract names. They serialise to JSON and appear in the
     generated schemas and reference.
   - They hold no delegates, no interfaces and no `double`. Money is `decimal` and dates are `DateOnly`.

   Code asks the slot with `reads.Provide(slot, request)` and never calls the built-in rule directly, so there is one
   path whether or not the rule is replaced. An optional `check` validates any result that did not come from the
   built-in rule. For example, a choice must be one of the candidates, an ordering must be a permutation, and a
   quantity must stay within bounds. A failed check is the typed error `kernel.rule-result-invalid`, never a crash.
2. **Providers are deterministic and read through `IReadContext`.** A rule provider is an `IChainedProvider`: request,
   the previous result and the read context in, result out. It does no I/O and reads no clock and no randomness, like
   every hook (design rule 2). What it reads goes through `reads.Get`/`reads.Use`. Those reads enter the command's
   read set, and on the read side they enter the read's basis. A read of a stream that does not exist is recorded too,
   at version 0. A changed input therefore changes or conflicts the decision, and replay gives the same answer.
3. **A company rule binding chooses the provider.** A provider registers under a name
   (`IModuleBuilder.Rule(slot, definition, provider)`). A new versioned company setting, the kernel record
   `rule-binding/{company}:{slot}` set by `rule-binding.set`, names the provider that answers the slot for that
   company. When no binding exists, the answer is `built-in`. `reads.Provide` reads the binding, and that read enters
   the read set. The answer is built from four parts in order:
   1. the built-in rule;
   2. the ordinary refinements;
   3. the bound provider, which receives that result as `previous` so it can delegate to it;
   4. the statutory refinements.

   A named provider that is not bound never runs. A binding that names a provider no longer installed refuses the
   command with `kernel.rule-provider-missing`; it never falls back silently. Changing a binding is person-only, needs
   `setup.admin`, keeps its version history and can be simulated.
4. **Statutory rules are not company-bindable.** *Villem approved, 5 Dec 2026 (spec review M5):*
   - A slot that encodes law is not declared a decision rule, so no company can bind it. That covers the tax slots and
     similar slots.
   - A localization that enforces law on a decision rule registers a **statutory refinement**, which runs after the
     bound provider. An example is a legal cap on payment terms that applies whatever the company's due-date rule says.
     A company's own rule can therefore never break the law the localization enforces.
5. **A Wasm provider (future) binds to the same slot.** When the Extism runtime lands
   (`docs/spikes/design-doc-updates.md` §6), a plugin is registered as a named chained provider on the slot, through
   an adapter. The adapter's settings:
   - JSON from the generated schemas of the request, `previous` and the result. Money is strings, never floats.
   - Host functions `get` and `use` mapped to `IReadContext.Get` and `Use`.
   - WASI off, a fresh instance per call, and fuel, memory and time limits.
   - A trap, fuel exhaustion or an unreadable result becomes `kernel.rule-provider-failed`.

   The company binds it with the same `rule-binding.set`. The slot, the check and the binding do not change: trusted
   .NET code and partner Wasm use exactly the same hook (design rule 6). Which providers a tenant may bind at all (an
   allow-list kept by the host operator): a binding may name only providers on the tenant's allow-list (*Villem approved, 5 Dec 2026*); the list is specified in a later spec.
6. **An external app replaces a whole function through commands that accept explicit outputs.** When a company wants
   an outside system to do the whole job, the system does not answer a slot. It submits the outcome as an ordinary
   command carrying explicit values. That outcome could be a full MRP run, bank matching or costing. The command runs
   the same deterministic validation, simulation and approval path as the built-in path's outcome, so an outside
   answer is never trusted more than the built-in one. Text the outside system supplies (sources, references, notes)
   is display-only and never decides anything (design rule 7).

   Most modules already work this way: orders, invoices, settlements, and `e-invoice.propose-purchase-invoice`. Where
   the built-in output exists only as a read, the command that stores it must accept outside values too. For
   planning, `planning.save-proposals` already takes explicit proposals and gains `source` and `externalRef`. Bank
   statement proposals and externally computed costing follow (audit "External providers").
7. **Specs and reviews enforce it.** Every spec names its decision rules. For each rule it gives:
   - the slot name;
   - the request and result records;
   - the built-in rule (with the code it equals when it is a retrofit);
   - the check;
   - whether an external command replaces the whole function.

   These are review findings:
   - a decision rule added as a static method without a slot;
   - a **named rule provider** that reads company data to decide whether it applies, since that is the binding's job;
   - a slot without a built-in default.

   Localization refinements, ordinary or statutory, keep checking whether they apply (for example the company's
   country), because they are not chosen by a binding. The `code-reviewer` agent definition and the spec review list
   in `docs/process.md` (step 4) gain this check in a follow-up change. That change touches `.claude/agents/`, so it
   carries `needs-villem`.
8. **Retrofit order (from the audit).**
   1. This ADR and the kernel binding (rule-bindings spec).
   2. Planning slots and external proposals, before MRP P3 (planning-extensions spec). The cut-candidate order follows
      as a short amendment once P2 (#548) is on main.
   3. `sales.price` and `purchase.price`.
   4. `bank.entry-proposal` with `bank-entry.propose` ([bank-entry-rules spec](../specs/bank-entry-rules.md)).
   5. `manufacturing.reserve-material` ([spec](../specs/reservation-due-date-numbering-rules.md)).
   6. `finance.due-date` ([spec](../specs/reservation-due-date-numbering-rules.md)).
   7. `inventory.negative-stock-allowed` and `inventory.pick-lots`.
   8. `manufacturing.bom-version` and `manufacturing.bom-alternative`.
   9. `numbering.series` ([spec](../specs/reservation-due-date-numbering-rules.md)).
   10. The reservation cut and draw-down order, and a credit check.

**Consequences.**
- One mechanism serves defaults, company choices, partner plugins and outside apps. A company can see on the System
  page which provider answers each rule, and change it with a simulated command whose history is kept.
- Every `reads.Provide` of a rule slot adds the binding stream to the command's read set. On the read side, a rule
  session loads each binding once when it opens.
- Shipped behaviour does not change. With no binding and no refinement installed, a slot answers exactly the built-in
  rule, so every existing scenario passes unchanged. The planning extensions spec makes this an invariant
  (byte-identical plans).
- Exclusive slots remain for "exactly one integration must answer" (today only `person-data.retention`). They are not
  decision rules and cannot be bound (`rule-binding.slot-not-bindable`).
- `docs/system/architecture.md` lists 25 of the 45 declared slots (42 when this was written; RBE16). The kernel increment updates that list and marks
  which slots are decision rules.

**Alternatives considered.**
- *Providers keep gating themselves on company data* (status quo). Rejected: every provider would invent its own
  setting, nobody could see which rule applies, and two installed providers could both claim a company.
- *Exclusive slots per rule.* Rejected for the reason in ADR 0005 item 8: an exclusive slot is global to the server,
  so two companies could not use different rules.
- *A binding per tenant instead of per company.* Rejected: rules are company policy, like the country pack, and
  companies of one tenant may differ.
- *One binding record per company listing every slot.* Rejected: each read would then depend on every slot's binding.
  Changing the pricing rule would conflict with every running plan. A record per (company, slot) keeps read sets
  narrow.
- *Making tax slots bindable.* Rejected (item 4, Villem approved, 5 Dec 2026): tax is law, not a company choice.
- *Rule parameters in the binding* (for example "cheapest, but prefer vendor X"). Deferred: a provider reads its own
  settings records, which enter the read set the same way. The binding only names who answers.
