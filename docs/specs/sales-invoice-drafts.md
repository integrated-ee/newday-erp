# Draft sales invoices: save without posting, post later (#350)

## For Villem

**What you get.** On the *New sales invoice* form there is a second button, **Save draft** / **Salvesta mustand**. It
saves what you have typed, finished or not; only the customer must be chosen. Tomorrow you open *Sales → Invoice
drafts*, click the draft, press **Open in the invoice form**, and it is the same form with your content in it. There
you post it, or change it and save it again. If you no longer need it, press **Discard draft** on the draft's page.

- A draft is not an invoice. It has no number and touches neither the ledger, the VAT return nor what the customer owes.
- Quantities, prices and texts post as you saved them, unless you change them in the form before posting. **What is
  posted may therefore differ from the saved draft**; the history keeps both. VAT rates, the exchange rate, the due date
  and all checks are those of the moment you post, as for any invoice.
- If you left the posting date alone, the draft opens with *that day's* date, not the date you saved it. A posting date
  you typed yourself is kept.
- One draft becomes at most one invoice, also when two people press Post at the same moment.
- Claude (or another agent) can prepare drafts for you to check and post.

**What is yours to decide** (each has a default; approving the spec accepts it):

1. **Everyone who may post sales invoices can change, post and discard every draft of the company**, not only their own.
   There are no private drafts. (A role that lists `sales.post-invoice` by name, not all sales commands, does not get
   the two draft commands by itself; add them to that role.)
2. **Discarded drafts leave the list but stay in the history for good**, like every other change in the system. When a
   customer's personal data is erased, the name on their drafts becomes unreadable too; text typed on the lines does not.
3. **Agents may still post invoices directly**, as today. If you want them only to prepare drafts, add a policy rule for
   agents on `sales.post-invoice` (*approval required* or *suggest only*). That is a setting of your company, not part of
   this work, and only you should turn it on.

---

**Goal.** A person or an agent saves an unfinished or unposted sales invoice as a draft, comes back to it, and posts it
with the existing `sales.post-invoice`. Posting closes the draft in the same commit.

**Status.** Draft by the spec author, 21 Dec 2026, for #350. Revised the same day after `code-reviewer`'s spec review
(4 majors, 11 minors). For Villem's approval (`villem-approved`).

**Issue.** #350. Related: #237 (the form asks before unposted input is lost), #51 (personal data).

**Design doc.** *Documents, reporting, migration*: "Drafts and previews carry a 'MUSTAND / DRAFT' watermark and show the
next number only as a hint. A posted document never changes" (no PDF of a draft here, see *Not in this spec*).
*Architecture*: "Agents draft most changes, and people approve, edit, reject". The spec author found nothing in the
design doc that contradicts this spec.

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command or read · **Then** events, journal
lines, rows or a typed error (`code`, field, rule). Amounts in EUR unless stated. Every command scenario is also
simulated: the simulation returns exactly what execute writes and writes nothing (K3).

## Decisions

The spec author made these under Villem's delegation (5 Nov). The first three answer the issue's open questions.

1. **Content posts as saved; everything calculated is decided at posting** (open question 1). A draft stores what was
   typed: no VAT, no exchange rate, no due date the system worked out. Posting runs the unchanged handler, so tax,
   rates, accounts, due-date rule, number series, period and customer checks are those of the posting. Unit prices are
   not asked again: a sales invoice line has a typed price.
2. **One right for all drafts** (open question 2). `sales.save-invoice-draft` and `sales.discard-invoice-draft` fall
   under the existing scope `sales.post` (its pattern is `sales.*`), so whoever holds that scope and a permission set with
   `sales.*` may save, change and discard any draft of the company. A permission set that lists exactly
   `sales.post-invoice` does not include the two commands; an administrator adds them. Reading follows the other sales
   reads. A narrower right would need an owner on the draft and a rule for absent colleagues; nobody has asked for it.
3. **No retention job** (open question 3). A discarded or posted draft keeps its events, as every stream does, and
   follows the personal-data rules of `docs/specs/slice-4/personal-data.md` (decision 12).
4. **The posting command carries the content; the draft reference closes the draft.** `sales.post-invoice` gains two
   optional members, `draftId` and `draftVersion`, and nothing else in it changes. The form, opened from the draft, sends
   what the person sees, so a last correction and the posting are one step, the approval queue shows the whole invoice,
   and there is no second posting path. The handler does not compare the command with the draft: a person may change a
   line and post without saving first, and the history shows both the draft and the invoice.
   *Rejected:* a server-side "post draft X" that reads the content from the draft. It would need its own rule for every
   member (which date wins, what an emptied field means) and would show approvers a bare id.
   The issue's "post exactly its content" therefore holds for a draft that is sent back unchanged (DR104); it is not
   enforced against a deliberate change (Q1).
5. **One command saves.** `sales.save-invoice-draft` without `draftId` creates a draft whose id is the command's own id
   (as `planning.save-proposals` does); with `draftId` it replaces the draft's content. Except for custom field values
   (decision 9), the command is the whole content: a member left out is empty in the draft afterwards.
6. **Whoever changes or closes a draft names the version they saw.** `draftVersion` is required together with `draftId`,
   under the same names on all three commands. The `expectedVersion` of other commands may be left out; here several people
   and agents share a draft and closing one cannot be undone, so a missing version is refused instead of overwriting
   silently. Without a `draftId`, `draftVersion` is ignored.
7. **Only the customer is required.** Lines may be missing, and any member of a line may be missing. The customer is what
   makes a draft findable and what its name is sealed under. A blocked customer is accepted (posting refuses it).
   What *is* given is checked only as far as storing it and adding it up needs: a line's quantity and unit price have the
   posting limits (quantity above 0, price 0 or more, both below 1 000 000 000 000 with at most 6 decimals), and a
   currency must exist, because the net amount is rounded to its decimals. No exchange rate is needed.
   Product groups, tax categories, dimensions, shipments, dates, quote and issued number are **not** checked until posting.
8. **A line of a draft takes no person text** (`personText`), as on a quote: nothing justifies keeping a person's name
   under a document key before there is a document. The draft line type simply lacks the member.
9. **Custom fields** use the `sales-invoice` entity with a *partial* slot: required fields are not demanded and no default
   is filled, so a draft can be incomplete; a key left out keeps the stored value and null clears it, as the partial slot
   already promises in the contracts (`CustomFields.Apply`). Posting has the full slot, so it demands and defaults as
   today. A field removed from the company's setup after the save is left out of the record read, so the content can be
   sent back. Known limit: a required custom field that has a value in a draft cannot be emptied again
   (`schema.value-required`).
10. **States: `draft`, then `posted` or `discarded`.** Both ends are final. A closed draft leaves the list; its record
    stays readable, with its history. To use a discarded draft's content again, save a new draft.
11. **Correction.** A wrong draft is saved again or discarded. A wrong posted invoice is credited with
    `sales.post-credit-memo` as today; the draft stays `posted` and is not reopened.
12. **Personal data.** The draft stores the customer's name for the list, sealed under the customer's **master** key (not
    the document key: a draft is no accounting document). Erasing the customer makes the name unreadable at once, whatever
    retention runs for the customer's invoices, and an open draft does not stop an erasure. After it, the kernel refuses
    (`personal-data.subject-erased`) every step that would store the erased customer again: a changed save for that
    customer, and the posting. Discarding, a save that changes nothing, and a save that moves the draft to another
    customer store nothing about the erased one and are accepted.
    Descriptions, the reference and custom values are plain text, the same known limit as on quotes and invoices.
13. **The saving date is the kernel's UTC date** (`[ServerFilled, ClockDate]`, as in the sales assistant's commands), so
    the list can show the newest first without a clock in the handler.
14. **A save that changes nothing emits nothing.** The content is compared without the saving date and the name. Known
    limit: after a customer is renamed, their draft shows the old name until a save changes something. The invoice always
    takes the customer's present name.
15. **The web form gets "Save draft" from view metadata**, not from code that knows invoices, so purchase invoices and
    credit memos can use the same later (*Web*).
16. **No decision rule is added** (ADR 0041). Saving and discarding choose nothing a company would want to replace. A
    posting from a draft asks the slots an ordinary posting asks (`finance.due-date`, `numbering.series` and the tax
    slots), with the same requests.
17. **An empty currency stays empty.** The draft stores what was given; null means "decide at posting": the quote's
    currency when the draft names a quote (the CRM defaulter), else the company's base currency. The record returns the
    stored value, so reading a draft and sending it back changes nothing.
18. **A posting without a draft keeps its fingerprint.** `DraftId` and `DraftVersion` of `sales.post-invoice` are left out
    of the canonical JSON while null (`JsonIgnore`, `WhenWritingNull`, as `RunContractBilling.Refused`). Otherwise a retry
    sent across the upgrade would be refused `kernel.command-id-reused`, and the sender could post the invoice again
    under a new id.
19. **Discarding is offered on the draft only**, not in the command palette: there it would ask for an id and a version
    nobody can type. A lookup of drafts would solve only the id and cost an index.

## Model

The commands, events, state and reads are in the Sales module. Outside it there are three small generic changes: the
contract generator learns a custom-values member on a record view and a palette flag (*Contracts*), and the web app
learns the view member `draft` (*Web*).

The hooks other modules have on `sales.post-invoice` do not change, and tolerate the closing event. Those of CRM,
contracts, projects, orders, payments, documents and e-invoicing look for `sales.invoice-posted` by type; tax returns
(`AmendmentDueContributor`) take only the documents they know, and a draft event is none; a partner's WebAssembly
contributor gets every event of the decision by name, so it sees one more, `sales.invoice-draft-posted`.

### Commands

```csharp
[ContractName("sales.save-invoice-draft")]
[Label("en", "Save invoice draft"), Label("et", "Salvesta arve mustand")]
public sealed record SaveSalesInvoiceDraft(
    Guid CommandId,
    [Label("en", "Customer"), Label("et", "Klient"), Reference(SalesReadNames.Customer)] Guid CustomerId,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<SalesInvoiceDraftLine>? Lines = null,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly? PostingDate = null,
    [Label("en", "Document date"), Label("et", "Dokumendi kuupäev")] DateOnly? DocumentDate = null,
    [Label("en", "Supply date"), Label("et", "Tarne kuupäev")] DateOnly? SupplyDate = null,
    [Label("en", "Due date"), Label("et", "Maksetähtaeg")] DateOnly? DueDate = null,
    [Label("en", "Currency"), Label("et", "Valuuta")] string? Currency = null,
    [Label("en", "Reference"), Label("et", "Viide")] string? Reference = null,
    [Label("en", "Quote"), Label("et", "Pakkumine"), Reference("sales-quote")] Guid? QuoteId = null,
    // Custom: also [AgentVisible] and [UnattributedPersonalData], with the texts PostSalesInvoice.Custom has.
    [CustomFields("sales-invoice", Partial = true)] CustomValues? Custom = null,
    [Label("en", "Issued no."), Label("et", "Väljastatud nr")] string? IssuedNo = null,
    [Hidden, Label("en", "Draft"), Label("et", "Mustand"), Reference(SalesReadNames.InvoiceDraft)] Guid? DraftId = null,
    [Hidden, Label("en", "Draft version"), Label("et", "Mustandi versioon")] long? DraftVersion = null,
    [ServerFilled, ClockDate] DateOnly? On = null) : Command(CommandId);

// The members, names, labels and hints of SalesLine, all optional, without PersonText.
public sealed record SalesInvoiceDraftLine(
    string? Description = null, decimal? Quantity = null, decimal? UnitPrice = null, string? ProductGroup = null,
    string? TaxCategory = null, IReadOnlyList<DimensionValueRef>? Dimensions = null,
    string? ShipmentNo = null, int? ShipmentLineNo = null, DateOnly? SupplyDate = null);

[ContractName("sales.discard-invoice-draft")]
[Label("en", "Discard invoice draft"), Label("et", "Loobu arve mustandist")]
[RecordActionOnly]                                      // new, see Contracts
public sealed record DiscardSalesInvoiceDraft(
    Guid CommandId,
    [Label("en", "Draft"), Label("et", "Mustand"), Reference(SalesReadNames.InvoiceDraft)] Guid DraftId,
    [Hidden, Label("en", "Draft version"), Label("et", "Mustandi versioon")] long? DraftVersion = null) : Command(CommandId);

// PostSalesInvoice (sales.post-invoice): two trailing members after IssuedNo; everything before them stays as it is.
    [Hidden, Label("en", "Draft"), Label("et", "Mustand"), Reference(SalesReadNames.InvoiceDraft)]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? DraftId = null,
    [Hidden, Label("en", "Draft version"), Label("et", "Mustandi versioon")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? DraftVersion = null
```

On every command `DraftId` and `DraftVersion` also carry an English and Estonian `[Hint]` for API callers and agents:
the draft the command changes or closes, and the `version` its record read returned.

`SalesReadNames.InvoiceDraft = "sales-invoice-draft"`, `SalesReadNames.InvoiceDraftList = "sales.invoice-draft-list"`.

**Save**, in this order: company exists (`company.not-found`); with a `draftId`, the *draft check* below, alone; then
together: customer exists (`customer.not-found`), each line's given values, the currency. Blank texts are stored as null,
others as typed. `Net` is the sum, over the lines with both a quantity and a unit price, of quantity × price, each
rounded half away from zero to the currency's decimals (the invoice's own rule); 0 when no line has both.

**Discard**: company exists, draft check, one event.

**Post**: right after the company check, a command with a `draftId` runs the draft check; a failure
is returned alone. The rest of the handler is unchanged, and the accepted decision emits one more event,
`sales.invoice-draft-posted`, to the draft's stream, after `sales.invoice-posted` and any dimension registrations.
Defaulters, the custom field check and validators run before the handler, as always, so their refusals come first (DR39).

**Draft check** (`draftId`, `draftVersion`), first failure only: the draft exists; it is open; a version is
given; it is the current one. The version is the stream's (`IReadContext.GetWithVersion`), which is what the record read
returns as `version` and the web's `$version` sends back. The read is in the step's read set, so a draft that changes
before the commit makes the command decide again (K7).

### Events and state

Stream `sales.invoice-draft/{company:D}:{draftId:D}` (`SalesStreams.InvoiceDraftCategory`,
`SalesStreams.InvoiceDraft(company, draftId)`), a projection to `SalesInvoiceDraftState`.

```csharp
[ContractName("sales.invoice-draft-saved")]             // the whole content, also on a change
public sealed record SalesInvoiceDraftSaved(
    Guid DraftId, Guid CustomerId, [PersonalData("customer", nameof(CustomerId))] string CustomerName, DateOnly SavedOn,
    IReadOnlyList<SalesInvoiceDraftLine> Lines, DateOnly? PostingDate, DateOnly? DocumentDate, DateOnly? SupplyDate,
    DateOnly? DueDate, string? Currency, string? Reference, Guid? QuoteId, CustomValues? Custom, string? IssuedNo,
    decimal Net, string NetCurrency) : Event;

[ContractName("sales.invoice-draft-discarded")]
public sealed record SalesInvoiceDraftDiscarded(Guid DraftId) : Event;

[ContractName("sales.invoice-draft-posted")]
public sealed record SalesInvoiceDraftPosted(Guid DraftId, string InvoiceNo) : Event;

public enum SalesInvoiceDraftStatus { Draft, Posted, Discarded }   // wire: draft, posted, discarded

public sealed record SalesInvoiceDraftState(SalesInvoiceDraftSaved Content, SalesInvoiceDraftStatus Status, string? InvoiceNo);
```

`Currency` is what was given, null when nothing was (decision 17). `NetCurrency` is the currency `Net` was rounded in:
`Currency`, or the company's base currency. `SalesInvoicePosted` does not change; the link between the two is the
closing event and the shared commit.

### Reads (REST, MCP, UI from one contract)

- **Record** `sales-invoice-draft` (`GuidIds`, title the customer's name, status field, history; no journal, attachments
  or document). `SalesInvoiceDraftView`: `id`, `status` (Draft / Mustand, Posted / Kinnitatud, Discarded / Loobutud),
  `customer` (reference), `savedOn`, `postingDate`, `documentDate`, `supplyDate`, `dueDate`, `currency` (as
  stored, null when the draft has none), `netCurrency` (hidden; the money members' currency field), `reference`,
  `quoteId`, `issuedNo`, `custom` (hidden; without the fields the company has removed since), `lines` (the draft line's
  members plus `amount`, null unless quantity and price are given), `net`, `invoiceNo` (reference to the invoice, once
  posted). No VAT and no total: they do not exist yet.
- **Query** `sales.invoice-draft-list`, **open drafts only** (a closed draft has no index entries). Row
  `SalesInvoiceDraftListRow`: `id`, `customerId` (hidden, filter), `customerName` (searchable, sortable), `savedOn`
  (sortable, default newest first, ties by id), `postingDate`, `reference` (searchable), `currency`
  (the stored event's `NetCurrency`, so never empty), `net`. Sort keys made from the name use `ListKeys.PersonalText`.
- **Record actions**, both only while `status` is `draft`:
  - `sales.post-invoice`, *Open in the invoice form* / *Ava arve vormis*, prefilled `draftId` from `$self`,
    `draftVersion` from `$version` and every content member from the record's field (`customerId` from `customer`);
  - `sales.discard-invoice-draft`, *Discard draft* / *Loobu mustandist*, prefilled `draftId` from `$self`,
    `draftVersion` from `$version`.
- Commands, events, state and views are `[AgentVisible(TrustReasons.CompanyText)]`, as invoices and quotes are, so an
  agent can read back what it or a person drafted.

### Contracts

- **A custom-values member of a record view.** No shipped record view has one, and `ReadMetadata` would take
  `CustomValues` for a list and describe it as `lines` of key and value. It gets a field type of its own instead:
  `{ "name": "custom", "type": "custom", "hints": { "hidden": true } }`, without `fields`. The member must be `[Hidden]`;
  one that is not is a generation problem, because the web app has no display for it yet. In the web app `custom` is a
  `FieldType` that is never shown, and is only a source for prefilling: the form already spreads a prefilled object over
  its `custom.<name>` fields. A value of a link field is prefilled as a reference with its id as the label.
- **`[RecordActionOnly]`** on a command (Kernel.Abstractions) gives `"recordActionOnly": true` in its UI metadata, and the
  palette leaves the command out. REST, MCP, OpenAPI, permissions and record actions do not change.
- **`JsonIgnore` on the two members of `sales.post-invoice`** affects writing only. The input schemas (JSON Schema,
  OpenAPI, MCP) show both as optional and nullable, like `quoteId`, and an explicit null is accepted.

### Web

- **View metadata.** A form view may name a draft command: `"draft": "sales.save-invoice-draft"`. The form then shows a
  second button, *Save draft* / *Salvesta mustand*, when the session permits that command. The view `sales.invoice` has
  it. Both commands must have the members `draftId` and `draftVersion`. `validateView` refuses `draft` on another kind of
  view or as anything but a text (`view.invalid-shape`), an unknown command (`view.unknown-command`), and a command, the
  form's or the draft's, without the two members (`view.unknown-field`), each at path `draft`.
- **The draft command's metadata.** Views are checked against the whole catalog when the session loads. `FormRenderer`
  checks its view again with only the commands it was given, so the page passes it the draft command's metadata as well
  (prop `draftCommand`, set only when the session permits the command), and that check then knows both commands. Without
  the prop the form ignores `draft` before checking, as it does with a query preview when it has no queries.
- **What is sent.** The payload is built from the *draft command's* metadata: each of its fields takes the form's value of
  the same name, and blank lines are left out, as when posting. Its custom field slot is partial, so a custom field
  emptied since the form opened goes out as null and clears, and one that was empty all along is left out. It has its own
  command id, not the posting's.
- **The posting date.** A field the view's `$today` default filled when the form opened is left out unless the person has
  since entered something in it, even the same date. What counts is the entry, not whether the value differs.
- **The currency.** A new form starts with the base currency and saves it, as it posts it. A form opened from a draft
  (`draftId` prefilled) does not fill an empty currency: it shows and sends none, for posting and for saving, and amounts
  show without a currency code.
- Only the draft command's own required fields are marked when empty. Unreadable input ("Enter a number") stops the save
  as it stops a posting. On an opened draft the button is off while nothing has changed.
- **After a save** the page is the draft's record with *Saved* / *Salvestatud*, and the leave question is not asked. A
  commit without events (the change made no difference to what is stored) lands on the draft the form was opened from.
- **Palette.** *Save invoice draft* is listed (it opens the generated form and makes a new draft); *Discard invoice
  draft* is not (`recordActionOnly`).
- **List.** Grid `sales.invoice-draft-list`, title *Invoice drafts* / *Arvete mustandid*, section `sales`, `navOrder` 28
  (after shipments, before invoices), `create` → `sales.invoice`.
- The draft id and version are hidden members: never shown, sent with the payload as prefilled. An error on one of them
  shows as an error of the whole form.
- After posting from a draft the form lands on the invoice, as today (the posting drew a number).

### Errors

New codes in `SalesErrors`:

| Code | Field · rule | Text (en / et) | Next step |
| --- | --- | --- | --- |
| `sales.invoice-draft-not-found` | `draftId` · `draft-exists` | The invoice draft does not exist. / Arve mustandit ei ole olemas. | — |
| `sales.invoice-draft-closed` (args `status`; `invoiceNo` when posted) | `draftId` · `draft-open` | The draft is closed[: it was posted as {invoiceNo}]. / Mustand on suletud[: see on kinnitatud arvena {invoiceNo}]. | Save a new draft if you need one. / Vajadusel salvesta uus mustand. |
| `sales.invoice-draft-version-required` | `draftVersion` · `draft-version-given` | Name the version of the draft you worked on. / Nimeta mustandi versioon, millega töötasid. | — |
| `sales.invoice-draft-version-conflict` (arg `version`) | `draftVersion` · `draft-version-current` | The draft is at version {version}; reload it and try again. / Mustand on versioonis {version}; laadi see uuesti ja proovi uuesti. | — |

Reused: `company.not-found`, `customer.not-found`, `currency.not-found`, `invoice.line-required`,
`invoice.quantity-invalid`, `invoice.unit-price-invalid`, `personal-data.subject-erased`, `company.archived`, and the
`schema.*` value codes.

## Givens

Company with the Estonian pack as in slice 1 (receivables 1200, revenue 3000, VAT payable 2410, standard rate 24 %),
December 2026 and January 2027 open, series `SI`, next number SI-1. The kernel's clock is 21 Dec 2026 unless stated.

- **C**, **C2**: customers *Test Customer One* and *Test Customer Two*, domestic, payment terms 14 days.
- **Content X**: customer C and two lines in a product group at the standard rate: "Consulting" 3 × 100.00 and "Travel"
  1 × 50.00. Net 350.00.
- **D** (also E, D1, D2): a draft saved with content X, no posting date, at version 1; its id is the saving command's id.

## 1. Saving

| # | Given | When | Then |
| --- | --- | --- | --- |
| DR1 | — | save content X without `draftId`, command id K | `sales.invoice-draft-saved` on `sales.invoice-draft/{company}:K`: `draftId` K, name "Test Customer One", `savedOn` 2026-12-21, net 350.00; no journal lines, no number |
| DR2 | — | save with customer C only | accepted; no lines, net 0 |
| DR3 | — | save lines `{description "Consulting"}`, `{quantity 3, unitPrice 0.335}`, `{quantity 3, unitPrice 0.335}`, `{unitPrice 5}`, `{}` | accepted, five lines as given; net 2.02 (1.005 rounded to 1.01 on each line, not 2.01 on the sum) |
| DR4 | — | save with a customer id nobody has / of a customer of another company | `customer.not-found` (`customerId`, `customer-exists`) |
| DR5 | — | first line with quantity 0 / −1 / 1.0000001 / 1000000000000; with unit price −0.01 / 1.0000001; a null first line | `invoice.quantity-invalid` (`lines[0].quantity`) each; `invoice.unit-price-invalid` (`lines[0].unitPrice`) each; `invoice.line-required` (`lines[0]`). Several broken values in one command are reported together |
| DR6 | USD exists with 2 decimals and no exchange rate | save content X in USD; without a currency; in `XXX` | `currency` and `netCurrency` USD; `currency` null and `netCurrency` EUR; `currency.not-found` (`currency`) |
| DR7 | C is blocked | save content X | accepted |
| DR8 | — | save with an unknown product group, tax category, shipment number and quote id, a due date before the document date, and an issued number another invoice has | accepted: these are checked at posting |
| DR9 | D | save D, `draftVersion` 1, first line 4 × 100.00 | `sales.invoice-draft-saved` with the whole content, net 450.00; version 2; still one draft in the list |
| DR10 | D with reference "PO 7" | save D (current version) without `reference` | the draft's reference is null |
| DR11 | D | save D with customer C2 | accepted; the name is "Test Customer Two" |
| DR12 | D; clock 22 Dec 2026 | save D with the same content | accepted, no events; still version 1 and `savedOn` 2026-12-21 |
| DR13 | D at version 2 | save D with `draftVersion` 1 / 3 / without it | `sales.invoice-draft-version-conflict` (`draftVersion`, arg `version` 2) / the same / `sales.invoice-draft-version-required`; nothing written |
| DR14 | — | save with a `draftId` nobody saved / of another company's draft | `sales.invoice-draft-not-found` (`draftId`) |
| DR15 | D posted as SI-1; E discarded | save D; save E | `sales.invoice-draft-closed` (`draftId`): args `status` posted, `invoiceNo` SI-1; args `status` discarded, no `invoiceNo` |
| DR16 | DR1 committed; clock 22 Dec 2026 | the same command again, id K | the original result (duplicate); one draft, version 1 |
| DR17 | custom field `region` on `sales-invoice`, required, no default | save without `custom`; another draft with `region` "north"; save that draft without `custom`; then with `region` null | accepted without a value; stored; kept; `schema.value-required` (`custom.region`) |
| DR18 | — | a payload with `personText` on a line; a payload with `on` | `contract.invalid-payload` for each |
| DR19 | custom fields `region` and `note` on `sales-invoice`, both optional; D with both filled | save D with `note` null and `region` left out | version 2: `region` kept, `note` has no value |
| DR19a | DR19's D at version 2; then `schema.remove-field` `region` | read D; save D with what was read | the record has no `region`; accepted, no events. Sending `region` anyway: `schema.field-removed` (`custom.region`) |
| DR19b | D; C is then renamed "Test Customer Renamed" | save D unchanged; then with another reference | no events, the draft still shows "Test Customer One"; version 2 with the new name |

## 2. Discarding

| # | Given | When | Then |
| --- | --- | --- | --- |
| DR20 | D | discard D, `draftVersion` 1 | `sales.invoice-draft-discarded`; status discarded; gone from the list; the record still shows its content and history |
| DR21 | D at version 2 | discard with version 1 / without a version | `sales.invoice-draft-version-conflict` / `sales.invoice-draft-version-required`; D stays open |
| DR22 | D discarded; E posted as SI-1 | discard D again; discard E | `sales.invoice-draft-closed` for both |

## 3. Posting from a draft

"Post D" is `sales.post-invoice` with content X, posting date 22 Dec 2026, `draftId` D and `draftVersion` 1, unless
stated.

| # | Given | When | Then |
| --- | --- | --- | --- |
| DR30 | D | post D | SI-1: 1200 debit 434.00, 3000 credit 350.00, 2410 credit 84.00, due 5 Jan 2027; and `sales.invoice-draft-posted` (D, SI-1) on D's stream in the same step; D is posted, gone from the list, and its record shows SI-1 |
| DR31 | D | the command of DR30 without the two draft members | the same invoice event, journal lines and number; D stays open |
| DR32 | D | post D with the first line changed to 4 × 100.00 | SI-1 with net 450.00; D posted; D's own content still says 350.00 |
| DR33 | D; then the standard rate is 25 % from 1 Jan 2027 (`tax.set-rate`) | post D, posting date 4 Jan 2027 | net 350.00, VAT 87.50, total 437.50: the prices as saved, the rate of the posting |
| DR34 | a draft of 1 × 100.00 USD saved when the rate was 0.92; then rate 0.90 valid from 22 Dec 2026 | post it on 22 Dec 2026 | 1200 debit 111.60, 3000 credit 90.00, 2410 credit 21.60 |
| DR35 | a draft with a line without quantity | post it as saved, over REST | refused `contract.invalid-payload`; the draft stays open at version 1 |
| DR36 | D; then C is blocked / December is closed | post D | `customer.blocked` / `period.closed`, as without a draft; D open at version 1, no number drawn |
| DR37 | D at version 2 | post D with `draftVersion` 1 / without it | `sales.invoice-draft-version-conflict` (`draftVersion`, arg `version` 2) / `sales.invoice-draft-version-required` (`draftVersion`); each is the only error, also when a line is wrong too; nothing posted |
| DR38 | D posted as SI-1; E discarded | post D under a new command id; post E; post a draft id nobody saved | `sales.invoice-draft-closed` (args posted, SI-1); `sales.invoice-draft-closed` (args discarded); `sales.invoice-draft-not-found`; no second invoice. (A draft made from a quote and posted already is refused `quote.already-invoiced` instead, as in DR39: validators run first) |
| DR39 | accepted quote Q; drafts D1 and D2 with `quoteId` Q and its content | post D1, then D2 | SI-1, Q invoiced by SI-1; D2 refused `quote.already-invoiced` (the CRM validator); D2 stays open and can be discarded |
| DR40 | DR30 committed | the same command id again | the original result; one invoice, one `sales.invoice-draft-posted` |
| DR41 | D (PostgreSQL) | two posts of D under different ids at the same time | one commits; the other is decided again and refused `sales.invoice-draft-closed`; one invoice, no gap in the series |
| DR42 | D (PostgreSQL) | a post and a save of D with changed content at the same time; a post and a discard | exactly one of each pair commits. The loser: a save or discard after the post → `sales.invoice-draft-closed`; a post after the save → `sales.invoice-draft-version-conflict`; a post after the discard → `sales.invoice-draft-closed` |
| DR43 | SI-1 posted from D | `sales.post-credit-memo` of SI-1 | as V4; D stays posted |
| DR44 | D | one plan of two steps, both posting D under different ids | refused at the second step `sales.invoice-draft-closed`; nothing written |
| DR45 | D | simulate posting D three times; simulate saving and discarding it | each posting simulation shows the events, lines and preview SI-1 of DR30; afterwards D is open at version 1 and nothing is written |
| DR46 | USD with a rate; accepted quote Q in USD for C; a draft of C with `quoteId` Q, no currency and no lines | post what the record returns, with a posting date | the invoice is in USD with Q's lines; no `quote.currency-mismatch` |
| DR47 | the JSON of a `sales.post-invoice` without a draft, as the version before this change wrote it canonically | read it into the new record and write its canonical JSON (`KernelIdempotency.CommandFingerprint`) | the same text, without `draftId` and `draftVersion`; so a retry of an invoice posted before the upgrade returns the original result |

## 4. Reads, rights and agents

| # | Given | When | Then |
| --- | --- | --- | --- |
| DR50 | drafts saved on 19, 20 and 21 Dec 2026, the one of the 20th discarded, and a posted invoice | `sales.invoice-draft-list`; `sales.invoice-list` | the drafts of the 21st and the 19th, in that order; only the invoice |
| DR51 | drafts of C and C2, C's with reference "PO 7" | filter `customerId` C; search "PO 7"; search "two" | C's draft; C's draft; C2's draft |
| DR52 | D | `GET /records/sales-invoice-draft/{D}` | version 1, status draft, two lines with amounts 300.00 and 50.00, net 350.00, `currency` null, `netCurrency` EUR, no VAT field |
| DR53 | Ann with `sales.post`; Bob without it | each saves a draft and discards one somebody else saved | Ann: accepted. Bob: `auth.missing-scope` naming `sales.post` |
| DR53a | Cat, whose permission set lists `sales.post-invoice` and no other sales command | posts an invoice; saves a draft; `GET /me/commands` | posted; `auth.not-permitted`; the two draft commands are not in the list |
| DR54 | an agent with `sales.post` | reads D over MCP, saves a new draft with a reason, then changes it | allowed; the events name the agent; the texts it reads are not redacted |
| DR55 | policy rule: agents, `sales.post-invoice`, approval-required | the agent posts D; a person approves | waiting: nothing posted, D open. After the approval: SI-1 posted and D closed together |
| DR56 | DR55 waiting; a person then saves D (version 2) | the person approves | the approval is refused `sales.invoice-draft-version-conflict`; nothing posted, D open. The approval keeps waiting (policy-engine decision 8) until a person rejects it or the agent withdraws it; the agent then posts version 2 with a new command |
| DR56a | DR55 waiting; a person then posts D themselves / discards D | the person approves | refused `sales.invoice-draft-closed`; no second invoice; the approval keeps waiting until rejected or withdrawn |
| DR56b | the agent posts D twice under two command ids, so two approvals wait | approve the first, then the second | SI-1; the second refused `sales.invoice-draft-closed` and still waiting; one invoice |
| DR57 | policy rule: agents, `sales.post-invoice`, suggest-only | the agent saves a draft, then posts it | saved; `policy.suggest-only`, the draft stays open; a person can post it |
| DR58 | D; the company is archived | save, discard and post D | `company.archived` for each; D can still be read |
| DR59 | the shipped contracts | generate them | `sales.post-invoice`, `sales.save-invoice-draft` and `sales.discard-invoice-draft` show `draftId` and `draftVersion` with title and hint in the MCP tool schema and in OpenAPI, although the UI metadata marks the version (and the optional ids) hidden. On `sales.post-invoice` both are optional and nullable, and its `required` list is unchanged. `on` appears nowhere |
| DR59a | the shipped contracts | generate them | the record `sales-invoice-draft` has the field `custom` with type `custom`, hidden, without `fields`; a test view whose `CustomValues` member is not `[Hidden]` is reported as a problem; `sales.discard-invoice-draft` has `recordActionOnly` true and no other command has it; `sales.save-invoice-draft` has a `custom` slot tagged `sales-invoice` |

## 5. Personal data

| # | Given | When | Then |
| --- | --- | --- | --- |
| DR60 | D | read the stored event and the list index | the name is sealed under C's master key; no index entry holds more than the 3-character prefix of the name |
| DR61 | D; C is a natural person with a zero balance | erase C's personal data | accepted with D open; D's record and list row read `[erased]` for the name; lines and net are unchanged |
| DR62 | DR61 | save D for C with a changed quantity; post D | `personal-data.subject-erased` for both; D open at version 1 |
| DR62a | DR61 | save D for C unchanged | accepted, no events |
| DR62b | DR61 | save D with customer C2 | accepted; the draft names "Test Customer Two" |
| DR62c | DR61 | discard D | accepted |
| DR63 | D; C is a natural person with a paid invoice within its retention; C erased | read D | the name reads `[erased]`, while the invoice's retention runs (as PD26) |

## 6. Web

| # | Given | When | Then |
| --- | --- | --- | --- |
| DR70 | the invoice form with customer C and one half-filled line, posting date untouched | *Save draft* | saved without a posting date; the page is the draft's record with *Saved*; no leave question |
| DR71 | the same, posting date typed as 31 Dec 2026 | *Save draft* | saved with that posting date |
| DR72 | the draft of DR70, a day later | *Open in the invoice form* | the form holds the draft's content and the new day's posting date; an incomplete form shows no errors yet |
| DR73 | the draft of DR71 | *Open in the invoice form* | posting date 31 Dec 2026 |
| DR73a | the invoice form, posting date showing today by default | type today's date in it, *Save draft* | saved with that posting date |
| DR74 | D opened in the form | change a line, *Save draft* | `sales.save-invoice-draft` with `draftId` D and `draftVersion` 1, under a command id of its own; the button was off before the change |
| DR74a | D opened in the form and changed | *Save draft*, and the commit has no events (the server sees no difference, e.g. quantity 3 entered as 3.00) | the page is D's record with *Saved*, not a result page |
| DR75 | D opened in the form | Post | `sales.post-invoice` with `draftId` D and `draftVersion` 1; lands on SI-1 |
| DR76 | D opened by two people; one saves | the other posts, or saves | the version-conflict text on the form; the input is kept |
| DR77 | the form without a customer | *Save draft* | *Customer* is marked required, other empty fields are not; nothing sent |
| DR78 | the form from a quote's *Create invoice* | *Save draft*, open the draft, Post | posted with the quote's id; the quote is invoiced |
| DR79 | a session without `sales.save-invoice-draft`; a form view without `draft` | open the form | no *Save draft* button; in the first case the designed form is still used, not the generated one |
| DR80 | a view whose `draft` is an object / on a grid / an unknown command / a command without `draftVersion` | `validateView` | `view.invalid-shape` / `view.invalid-shape` / `view.unknown-command` / `view.unknown-field`, path `draft`. The shipped view `sales.invoice` passes with the whole catalog, and in `FormRenderer` with its two commands |
| DR81 | a draft with a value of custom field `region` and a line with dimensions | open it in the form and post unchanged | the posting carries both |
| DR82 | a draft with a value in the optional custom field `note` | open it in the form, empty `note`, *Save draft* | the payload has `"custom": { "note": null }`; the draft has no value for it |
| DR83 | a draft saved through the API without a currency; the new invoice form | open the draft in the form and post; *Save draft* on the new form | the currency field is empty and null is sent; the new form shows and saves EUR |
| DR84 | the palette of a person with `sales.*` | search "draft" | *Invoice drafts* and *Save invoice draft*; not *Discard invoice draft* |

## Invariants (property-tested)

| # | Invariant |
| --- | --- |
| DR100 | Over any sequence of saves, discards and posts with right and wrong versions: a draft has at most one `sales.invoice-draft-posted`; it is in the same step as exactly one `sales.invoice-posted` with that number; no event follows a `posted` or `discarded` event in the stream |
| DR101 | Saves and discards change no ledger row, number series, open item, VAT figure or quote |
| DR102 | A posting with an open draft at its current version gives the same events, journal lines, number and errors as the same command without the two draft members, plus the closing event when it is accepted |
| DR103 | `Net` equals the sum of the rounded line amounts, and equals the posted invoice's net when complete content is posted unchanged |
| DR104 | Read a complete draft's record and send its content back in `sales.post-invoice`: the invoice has every content member of the draft that has a value: customer, reference, quote, issued number, custom values, currency, the given dates (a draft without a posting date gets the test's), and of each line its description, quantity, price, group, tax category, dimensions, shipment and supply date |
| DR105 | Replaying the events rebuilds the same draft states and list; simulate equals execute for all three commands |
| DR106 | The plan of a save, and of a discard, touches the same number of names for 1 line and for 500 lines; a draft adds exactly one name (its stream) to the plan of a posting |
| DR107 | Read any open draft's record and send all its content back in `sales.save-invoice-draft` with its version: accepted, no events |

## Upgrade

No schema migration and no change to existing rows: a new stream category, whose list index is empty at first. Stored
approvals and scheduled commands of `sales.post-invoice` lack the two members and read as null, which is today's
behaviour, and their canonical JSON does not change (decision 18, DR47), so retries across the upgrade stay retries. The
contracts only gain: two optional members, two commands, three events, a record and a query, and in the UI metadata a
field type, a command flag and a view member. Existing callers of `sales.post-invoice` need no change.

## Not in this spec

- Drafts of **credit memos and purchase invoices**. The view metadata is generic; their commands would be their own.
- **A PDF or preview of a draft** with the design doc's watermark, sending a draft to the customer, and attachments on a
  draft (the invoice form takes no files today).
- Private drafts, assigning a draft, reminders about old drafts, a check for open drafts at period close.
- Posting a draft automatically on a date.
- **A web form for people who may prepare but not post.** A permission set can grant the draft commands without
  `sales.post-invoice`. Such a person can save through the generated form (Ctrl+K), but *Open in the invoice form* is not
  offered to them.
- **Showing custom field values on record pages.** The draft's are there only to prefill the form.
- Copying a discarded draft or a posted invoice into a new draft.

## Open questions (with the author's choice)

| # | Question | Choice |
| --- | --- | --- |
| Q1 | Should posting refuse content that differs from the draft? | No (decision 4). It would force a save before every last correction, and comparing contents gives false refusals where hooks fill defaults |
| Q2 | Keep the posting date in the draft? | Only when the person set it (*Web*, DR70–DR73). Always keeping it would post tomorrow's invoice with yesterday's date; never keeping it would lose a date typed on purpose |
| Q3 | Drop the content of discarded drafts after a time? | No (decision 3). Events are append-only and the name can be erased |
| Q4 | Must agents be stopped from posting? | Not here: a company's policy rule does it today (DR55, DR57), and Villem decides whether to turn one on |

## Tests that will change

Approved tests this spec makes wrong:

- `tests/NewDay.Contracts.Tests/CustomFieldContractTests.cs`: the list `Slots` gains `sales.save-invoice-draft` /
  `sales-invoice`, a partial slot (CF48).
- `tests/NewDay.Modules.Sales.Tests/SalesReadRegistrationTests.cs`: the exact lists of records and queries gain
  `sales-invoice-draft` and `sales.invoice-draft-list`; the lookups do not change.
- `tests/NewDay.Contracts.Tests/NavigationSectionsContractTests.cs`: gains `sales.invoice-draft-list`, section `sales`, 28.
- `tests/NewDay.Architecture.Tests/PersonalDataKeySentinelTests.cs`: the seeded world gains an open draft of a sentinel
  customer (PD96 fails until the new list's category is seeded).
- The generated `contracts/*.json` and `docs/system/reference/`, and any test that pins the number or the names of
  commands, events, records or views. The implementer lists those found in the PR.

## Errata to other documents

- `docs/system/components/Modules.Sales.md`: the draft stream, commands, events, record and list, and the draft check in
  `sales.post-invoice`. `docs/system/components/Web.md`: the form view member `draft`, the field type `custom` and the
  palette's `recordActionOnly`. `docs/system/components/Contracts.md`: the custom-values member of a record view and the
  flag. `docs/system/components/Kernel.Abstractions.md`: `[RecordActionOnly]`.
- `docs/specs/slice-4/custom-fields.md`: five slots become six; CF48 gains `sales.save-invoice-draft`.
- `src/NewDay.Modules.Sales/skill.md`: a section *Drafts*: save a draft when a person should check the invoice first; read
  the record before changing it and send its version; post from a draft only when asked to.
- `docs/specs/form-usability.md` (#237): unposted input can now also be kept by saving a draft; the leave question itself
  does not change.
