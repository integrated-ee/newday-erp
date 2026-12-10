# UI hints from attributes on the command records (#199)

**Goal.** Decided on #194 item 5: the UI hints of a command form — field groups, importance, preferred widget,
money vs decimal, the referenced entity, palette keywords and "the client draws this id" — come from attributes on
the C# command records, are generated into the contracts (JSON Schema `x-*` keywords and the UI metadata), and the
web adapter (`web/src/api/adapt.ts`) reads them instead of guessing from names. Design rule 5: one contract, no
hand-written second definition — so the shipped views' `currencyField` hints, which repeat what `[Money]` on the
record already says, go too.

**Status.** Draft by the test author (2 Dec 2026) from the orchestrator's brief; Villem reviews afterwards and
changes become follow-up issues.

Notation: **Given** a command record (attributes) · **When** contracts are generated, or the web adapter reads the
generated metadata · **Then** the metadata, the client model (`web/src/contracts/types.ts`) or a generation problem
(`ContractGenerationException.Problems`). Paths are JSON paths of the command (`lines[].unitPrice`).

## Inventory: what the web adapter guesses today

| # | Guess (adapt.ts, server-shaped metadata) | Source of truth after #199 | Generated as | Scenarios |
| --- | --- | --- | --- | --- |
| G1 | A `number` field is always `decimal`; it becomes `money` only through a designed view's `fieldHints.currencyField` (sales, purchase and quote lines' `unitPrice`, payment `amount` and `applications[].amount`) | `[Money]` / `[Money("currency")]` (exists, `NewDay.Kernel.MoneyAttribute`; already on the opportunity and payment amounts, ignored for commands until now) | schema `x-money: true`, `x-currency-field`; field `money: true`, `currencyField` | UH1–UH3, UH20, UH31–UH33 |
| G2 | In `<entity>.create`, `<area>.create-<entity>` and `<area>.log-<entity>`, a uuid member named `<entity>Id` without a reference is the new record's id: type `id`, hidden. Misses `identity.invite-person` `invitationId`, `payment-file.create` `fileId`, `project-entry.record-time`/`record-expense` `entryId` (shown today as a text box asking for a uuid) | new `[NewId]` on the member | schema `x-new-id: true`; field `newId: true` | UH8, UH9, UH23, UH31, UH34 |
| G3 | A command whose name ends in `.create` gets the palette words "new" / "uus" added | `[Keywords]` (exists) on each such command | `keywords` (exists) | UH10, UH25, UH35 |
| G4 | Groups, importance and preferred widget: the client model and the layout algorithm support them (`FieldMeta.hints`, `CommandMeta.groups`) but the server never sends them for commands, so every generated form is one flat section | new `[FieldGroup("id")]` (member), `[GroupLabel("id", lang, text)]` (record), `[Widget(FieldWidget.X)]`; existing `[Importance]`, `[Hidden]` | schema `x-ui` per member, `x-groups` at the root; field `ui`; command `groups` | UH4–UH7, UH21, UH22 |
| G5 | Referenced entity | `[Reference]` (exists; already generated as `reference` and read by the adapter — no guess left) | `reference` (exists) | UH11 (regression) |

Not guesses about one field, so not changed here (see open questions 4–6): the idempotency key `commandId`
(added by the adapter from the schema; part of the wire protocol, not a UI hint), `humanize(name)` as the label of
last resort (the generator always sends an English label), `module` from the name's first segment when missing,
and FormRenderer's "lines with `quantity` and `unitPrice` show the simulated line amount" (F25).

## Decisions

1. **Wire shape.** Only set keys are written, so fields and commands without hints keep their current shape.
   - Member schema: `x-money: true`; `x-currency-field: "<camelCase member>"` (only with a currency field);
     `x-ui: { group?, importance?, widget?, hidden? }` (only when one is set); `x-new-id: true`.
   - Root schema: `x-groups: [{ "id", "labels": { en, … } }]` when the record declares groups.
   - UI metadata field (`FieldContract`): `money: true`, `currencyField`, `ui` (same object as `x-ui`), `newId: true`.
     `kind` stays `number` for money and `uuid` for a new id; `scale` stays the declared precision.
   - UI metadata command: `groups` (same array as `x-groups`).
   - Values: `importance` `primary` | `secondary` | `tertiary`; `widget` `text` | `number` | `money` | `date` |
     `lookup` | `grid` (the field widgets of the web catalog); `group` the id.
   - Because the hints are in the schema, the contract `Version` changes when a hint changes. MCP tool schemas drop
     every `x-*` keyword as today.
2. **Attributes** (namespace `NewDay.Kernel`, `src/NewDay.Kernel.Abstractions/UiHints.cs`, on a positional parameter
   or a property like the others):
   - `[FieldGroup("payment")]` — the member's group. Ids are lowercase kebab case (`^[a-z][a-z0-9-]*$`), else
     `ArgumentException`.
   - `[GroupLabel("payment", "en", "Payment")]` on the record, one per group and language. English is required.
   - Group order is the order of the first member (declaration order) in each group, not attribute order (reflection
     does not promise attribute order).
   - `[Widget(FieldWidget.Lookup)]` — preferred widget; an undefined enum value is `ArgumentOutOfRangeException`.
   - `[NewId]` — the member is the id of the record the command creates; the client draws a new one per intent, like
     `commandId`, and never shows it.
   - Reused: `[Money(currencyField?)]`, `[Importance(FieldImportance.X)]`, `[Hidden]`, `[Reference]`, `[Keywords]`.
3. **Generation problems** (each names `{Type}.{Member}` and the attribute in brackets, e.g. `[Money]`; all are
   collected into one `ContractGenerationException`):
   - `[Money]` on a member that is not `decimal`/`decimal?`.
   - `[Money("x")]` where `x` is not a text (`string`) member of the same record or of the command's root record
     (on a nested record shared by commands: see open question 8).
   - `[FieldGroup("x")]` where the command declares no `[GroupLabel("x", …)]`; `[FieldGroup]` on a member of a
     nested record (groups lay out top-level fields only); a `[GroupLabel]` group that no member uses; a group
     without an English label.
   - `[Widget]` incompatible with the member: `number` needs an integer or decimal, `money` a decimal, `date` a
     `DateOnly`, `lookup` a member with `[Reference]`, an enum or a bool, `grid` a list, `text` anything but a list.
   - `[NewId]` on a member that is not `Guid`, or together with `[Reference]`.
   - `[Hidden]` on a member the contract requires (a form could never be sent).
4. **The adapter** reads the hints and guesses nothing:
   - `money: true` → type `money` with `currencyField` when given; the client model carries no `scale` for money
     (as `applyFieldHints` did: money shows at least two decimals and never rounds what was typed).
   - `ui` → `FieldMeta.hints` (`group`, `importance`, `widget`, `hidden`); an importance or widget the client does not
     know is left out (the layout then uses its defaults).
   - command `groups` → `CommandMeta.groups` with `label` from `labels` (Estonian falls back to English).
   - `newId: true` → type `id`, `hints.hidden: true`, no reference. Nothing else becomes a hidden id, whatever the
     command or member is called.
   - `keywords` exactly as generated; nothing is added for `.create` commands.
   - Schema-shaped metadata (no `fields` with `path`): `x-new-id: true` → type `id`, hidden (`x-money`,
     `x-currency-field`, `x-ui` are read already).
5. **Shipped commands** get the attributes so the generated forms are unchanged or better (UH30): the table in
   UH31–UH35. No shipped command gets groups, importance or a widget in this change (decision 7).
6. **Shipped views** lose their `currencyField` field hints (sales and purchase invoice, quote, both payment forms):
   the contract says it. `ViewFieldHint.currencyField` stays in the client for tenant-designed views.
7. Grouping the shipped forms (e.g. an invoice's header, terms and lines) is a UX decision per form, made with the
   designed views; it is a follow-up, not part of making the hints possible.

## Scenarios — generation (.NET, `tests/NewDay.Contracts.Tests`)

Test module `uh` (`Toy/UiHintsModules.cs`): `uh.record-payment` with `[NewId] PaymentId`, `[Reference("customer")]
CustomerId`, `[Scale(2), Money("currency"), FieldGroup("payment"), Importance(Primary)] Amount`, `Currency`,
`[FieldGroup("payment"), Widget(Lookup), Reference("bank-account")] BankAccount`, `[Scale(4), Money] Fee`,
`[Scale(6)] Rate`, `Lines` of `([Scale(6)] Quantity, [Scale(6), Money("currency")] UnitPrice)`,
`[FieldGroup("notes"), Importance(Tertiary), Widget(Text)] Note?`, `[Hidden] Channel?`; on the record
`[GroupLabel("notes", "en", "Notes")]` declared before `[GroupLabel("payment", "en", "Payment")]`,
`[GroupLabel("payment", "et", "Makse")]`. `uh.create` has no attributes at all.

| Id | Given | When | Then |
| --- | --- | --- | --- |
| UH1 | `Amount` `[Money("currency")]` | generate | field `amount`: `kind` `number`, `scale` 2, `money: true`, `currencyField` `currency`; schema `x-money: true`, `x-currency-field` `currency`; `lines[].unitPrice` the same with scale 6 (its currency field is the command's) |
| UH2 | `Fee` `[Money]`; `Rate` plain decimal | generate | `fee`: `money: true`, no `currencyField` key; `rate`: no `money`, `currencyField` or `ui` key, schema no `x-money` |
| UH3 | `[Money]` on an `int`; `[Money("curr")]` without such a member; `[Money("rate")]` naming a decimal | generate | one problem each, naming the member and `[Money]` |
| UH3a | A nested line record shared by two commands; its `[Money("currncy")]` (typo) names a field on neither the line nor any command that uses it | generate | a problem naming `UhSharedTypoLine.Price`, `[Money]` and `currncy` (review of #199) |
| UH4 | Importance, group, widget, hidden on members | generate | `amount.ui` = `{group: payment, importance: primary}`, `bankAccount.ui` = `{group: payment, widget: lookup}`, `note.ui` = `{group: notes, importance: tertiary, widget: text}`, `channel.ui` = `{hidden: true}`; each equal to the schema's `x-ui`; `currency` has no `ui` |
| UH5 | The groups | generate | command `groups` = `[{id: payment, labels: {en: Payment, et: Makse}}, {id: notes, labels: {en: Notes}}]` (first use order) and the root schema's `x-groups` is the same; `uh.create` has no `groups` |
| UH6 | Undeclared group; unused group; group without English; `[FieldGroup]` on a line member; `new FieldGroupAttribute("Bad id")` | generate / construct | one problem each naming the group; `ArgumentException` |
| UH7 | `[Widget]` date on a string, money on an int, grid on a string, lookup on a plain string, number on a list; `(FieldWidget)99` | generate / construct | one problem each naming the member and `[Widget]`; `ArgumentOutOfRangeException`. Compatible pairs (number on decimal and int, lookup on an enum, a bool and a referenced string, money on a decimal, date on a `DateOnly`, grid on a list, text on a string) generate |
| UH8 | `[NewId] PaymentId`; `CustomerId` with `[Reference]` | generate | `paymentId`: `kind` `uuid`, `newId: true`, no `reference`; schema `x-new-id: true`; `customerId` has no `newId` |
| UH9 | `[NewId]` on a string; `[NewId, Reference("x")]` on a Guid | generate | one problem each naming the member and `[NewId]` |
| UH10 | `uh.create` (no `[Keywords]`) | generate | no `keywords` key: the generator does not invent "new" either |
| UH11 | `[Reference("bank-account")]` | generate | `reference` `bank-account` as today (regression) |
| UH12 | `[Hidden]` on a required member | generate | a problem naming the member and `[Hidden]` |
| UH13 | `ver.rename` with and without `[Importance(Tertiary)]` on `Name`; with two different English group labels | generate | the versions differ |
| UH14 | The toy module (no hints) | generate | no field has `money`, `currencyField`, `ui` or `newId`, no command has `groups` (shape kept) |

## Scenarios — the web adapter (Vitest)

| Id | Given (server-shaped metadata) | When | Then |
| --- | --- | --- | --- |
| UH20 | `lines[].unitPrice` `kind: number, scale: 6, money: true, currencyField: currency`; `fee` `money: true`; `rate` `kind: number` | `adaptCatalog` | `unitPrice` type `money`, `currencyField` `currency`, no `scale`; `fee` type `money`, no `currencyField`; `rate` type `decimal`, scale kept |
| UH21 | `ui` with group, importance, widget, hidden; one with `widget: "slider"`, `importance: "urgent"` | `adaptCatalog` | `hints` equal to the known values; unknown ones left out (no `widget`, no `importance` key) |
| UH22 | command `groups` with `labels` `{en, et}` and one with only `en` | `adaptCatalog` | `groups` `[{id, label: {en, et}}, {id, label: {en, et: en}}]`; generated layout: a titled section per group in that order, the tertiary field under More fields |
| UH23 | `customer.create` with uuid `customerId` (no `newId`); `x.do` with uuid `draftKey` `newId: true` | `adaptCatalog` | `customerId` stays a visible `text` field; `draftKey` type `id`, hidden |
| UH24 | Schema-shaped command: `x-new-id` on `token` | `adaptCommand` | `token` type `id`, hidden |
| UH25 | `customer.create` without `keywords`; `vendor.create` with `{en: [supplier]}` | `adaptCatalog` | no `keywords`; exactly `{en: [supplier]}` |
| UH26 | The adapter's source (code lines, not comments) | read | no name-based UI guesses: no `.create`/`create\|log` command-name patterns, no "new"/"uus" literals, no `<entity>Id` construction |
| UH27 | A view hints `currencyField` on a field the contract already makes money | `validateView`, `applyFieldHints` | naming the contract's own currency field: no issue (a stored or older view stays usable — any issue drops the whole view) and the field is unchanged; naming another field, or on base-currency money: `view.invalid-shape` at `fieldHints.<path>.currencyField` |

## Scenarios — the shipped contracts (both sides)

| Id | Given | When | Then |
| --- | --- | --- | --- |
| UH28 | `crm.update-opportunity` of a USD opportunity: `amount` optional money in `currency`, `currency` optional and left empty (empty keeps the stored currency); company currency EUR | the form is shown and sent | the currency field is not pre-filled, no "EUR" is shown next to the amount, and `EUR` is not sent (review of #199: an optional money field whose optional currency field is empty shows no currency; settles open question 3) |
| UH30 | `contracts/ui-metadata.json` | every command's generated form (no designed view, 1280 px), compared with `web/src/views/__fixtures__/generated-forms.before.json` (captured from main's adapter before #199) | every field placed before is placed in the same section with the same widget, type, span, reference and currency field, in the same relative order; the only differences are the improvements UH31–UH34; hidden ids before are hidden after; palette words before are palette words after |
| UH31 | Money with the command's `currency` | generate | `bank-statement.import` `openingBalance`, `closingBalance`, `lines[].amount`; `crm.create-opportunity`, `crm.update-opportunity` `amount`; `payment.record-made`, `payment.record-received` `amount`, `applications[].amount`; `purchase.post-invoice`, `sales.post-invoice`, `sales.create-quote`, `sales.update-quote` `lines[].unitPrice` |
| UH32 | Money in the base currency (no currency field; projects bill in the base currency, services spec) | generate | `project-entry.record-expense` `amount`, `billableAmount`; `project.create`, `project.update` `budget[].unitCost`, `budget[].unitPrice`, `billingPlan[].amount`, `resourcePrices[].unitPrice`; `resource.create`, `resource.set-price` `unitCost`, `unitPrice` |
| UH33 | Not money | generate | quantities, hours, `hoursPerDay`, exchange rates, tax percents, `settlement.apply-payment` and `settlement.apply-credit-memo` `applications[].amount` (no field holds their currency) |
| UH34 | New ids | generate | `newId: true` on `company.create` `companyId`, `contact.create` `contactId`, `crm.create-opportunity` `opportunityId`, `crm.log-interaction` `interactionId`, `customer.create` `customerId`, `resource.create` `resourceId`, `sales.create-quote` `quoteId`, `vendor.create` `vendorId` (today's guess) and `identity.invite-person` `invitationId`, `payment-file.create` `fileId`, `project-entry.record-time` and `project-entry.record-expense` `entryId` (better); on no other member |
| UH35 | Palette | generate | every `<entity>.create` command's keywords contain the word "new" (en) and "uus" (et) |
| UH36 | Shipped views | `GET /views` | no `fieldHints` entry has `currencyField`; the designed invoice, quote and payment forms still show money (UH31 makes it so) |

## Existing tests changed by this spec

They encoded the guesses #199 removes:

- `web/src/shell/guards.test.ts` — "gives `<entity>.create` commands new/uus" becomes "adds no words" (UH25).
- `web/src/api/adapt.test.ts` (customer.create / company.create own id) and `web/src/api/realContracts.test.ts`
  ("the `<entity>.create` id rule", vendor.create / order.create) — the fixtures now say `newId: true` where the old
  rule guessed it (UH23). The real-contract checks of `customer.create` and `company.create` stay as they are: UH34
  keeps them true.

## Not in this change

Grouping or ordering the shipped forms (decision 7); option labels for command enums; the `order` and `wide` hints
(the client model has them; no attribute yet); hints on read models (records and queries already generate theirs).

## Open questions (decided by the test author, 2 Dec 2026)

1. **`kind` for money** — stays `number` with a separate `money: true`, so other readers of `fields` (and the
   `kind` list documented on `FieldContract`) are unaffected; the adapter turns it into `money`.
2. **Group order** — first use among the members, because reflection does not promise attribute order; a
   `[GroupLabel]` order parameter can come later if a form needs groups in another order.
3. **`crm.update-opportunity` `amount`** becomes money because the record already says `[Money("currency")]`. Risk to
   check in a follow-up: FormRenderer pre-fills an empty currency field of a money form with the company's currency,
   so the generated *Change opportunity* form would send `EUR` for a foreign-currency opportunity unless the person
   clears it. Recommendation: pre-fill only on create forms or when the currency member is required.
   **Decided (orchestrator, 2 Dec 2026):** the form pre-fills a money field's currency only on create commands, never on
   update, so `crm.update-opportunity` (and `sales.update-quote`) never overwrites a foreign currency. The form tells
   them apart from the contract, not from the name: a command that creates or posts something must be sent with its
   amounts (the money field, or the lines holding it, is required), a change command leaves out what it does not
   change (its amounts are optional). FormRenderer pre-fills only the currency field of a required money field (or of a
   required money field of required lines).
8. **`[Money("currency")]` on a nested record shared by commands** (decided by the implementer, 2 Dec 2026): a line or
   application record is used by several commands, e.g. `PaymentApplication` by `payment.record-*` (which hold
   `currency`) and by `settlement.apply-*` (which do not, open question 7). Its money is resolved per command: where
   the currency field is a text member of the nested record or of the command, the member is money in that currency;
   where it is neither, it stays a plain decimal in that command. A currency field that neither the nested record nor
   any command using it holds is a typo and a generation problem (UH3a); the commands looked at are the generated ones
   and every command record of the nested record's own assembly, so the result does not depend on which modules a
   catalog installs. On a command's own member an unknown or non-text currency field stays a generation problem (UH3).
   UH28 (review): on a form that does not pre-fill the currency (open question 3), an empty currency field shows no
   currency next to the amount, and an empty optional currency field is sent as null (the contract's "base currency"
   on a create, "keep" on a change), never as "".
4. **`commandId`** stays as it is (the adapter adds it from the schema): it is the wire protocol's idempotency key on
   every command, not a UI hint.
5. **`humanize(name)`** stays as the label of last resort; the generator always sends English labels.
6. **FormRenderer F25** ("lines with `quantity` and `unitPrice` show the simulated line amount") is a name-based
   rule outside the adapter; a follow-up could mark it with an attribute.
7. **Settlement application amounts** stay decimals: their currency is the applied document's, which no field of
   the command holds.
