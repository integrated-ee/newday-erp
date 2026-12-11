# Party snapshot on posted documents (issue #247)

**Goal.** A posted sales invoice or credit memo, and a posted purchase invoice or credit memo, keeps its own
copy of the party as it was at posting: name, registration number, VAT number, address and the party
record's version. Reprinting a two-year-old invoice (PDF #83, e-invoice) gives the same document, whatever
happened to the customer or vendor since. Posted documents are immutable, so documents posted before this
change keep having no snapshot; they are never rewritten.

**Status.** Draft by the test author for the orchestrator, 10 Nov 2026. Decisions below are the orchestrator's
(logged on #194); Villem reviews afterwards.

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command · **Then** events, state or
a typed error. Customer C and vendors V and W are the test data of `slice-1.md` and `slice-2/purchases.md`:
C "Acme OÜ", reg. no 10000001, VAT no EE100000001, address "Tartu mnt 1, Tallinn"; V "Kontoritarbed OÜ",
10000002, EE100000002, "Pärnu mnt 10, Tallinn"; W "Cloudware Ltd", no reg. no, IE6388047V, "1 Dock Road, Dublin".
"C moves" means `customer.update` to name "Acme Group OÜ", VAT no EE199999999, address "Narva mnt 5, Tartu"
(version 2).

## Decisions

1. **The snapshot** is `PartySnapshot(Name, RegistrationNumber?, VatNumber?, Address?, Version)` (Finance, shared
   by both modules). Address is the party's address as it is held today: one text. Optional fields the party
   does not have are null, never empty text. Bank accounts are not part of it (payments read the vendor's
   confirmed accounts when they pay).
2. **Where.** `sales.invoice-posted` and `sales.credit-memo-posted` gain `customer`; `purchase.invoice-posted`
   and `purchase.credit-memo-posted` gain `vendor`. `CustomerName` / `VendorName` stay and equal the snapshot's
   name on new events.
3. **Who fills it.** The posting handler, from the party record version it reads inside the same plan (a
   recorded version read, so a change of the party between phase 1 and phase 2 reruns the posting, K7). Never
   from caller input: the posting commands have no party fields. Simulate shows it.
4. **Credit memos copy the invoice's snapshot**, not the party's current data, also when the invoice has none.
5. **Old events.** The kernel has no upcaster. Events and states are read with `KernelJson.Options`
   (`RespectRequiredConstructorParameters`, no unmapped members), under which a trailing constructor parameter
   with a default is optional. So the snapshot is an optional, nullable member of the same contract (same
   contract name, no `-v2` type): an event or state stored before this change reads with `customer`/`vendor`
   null and every other field unchanged. Nothing is migrated or rewritten.
6. **Read side.** The record views of sales invoice, sales credit memo, purchase invoice and purchase credit memo
   show `{customer|vendor}RegistrationNumber`, `…VatNumber`, `…Address`, `…Version` in the header, and the party
   reference's label is the snapshot's name (the name posted, for old documents). Missing values are null in the
   view and the record screen shows "—"; the view never fills them from the party's current record.
7. **Explain** of the receivables or payables line of a document cites the snapshot as facts `party.name`,
   `party.registration-number`, `party.vat-number`, `party.address`, `party.version` (source: the document's
   stream); a fact without a value is left out; other lines get none.

## Sales

| # | Given | When | Then |
| --- | --- | --- | --- |
| S1 | Customer C version 1 | `sales.post-invoice` (V1) | `sales.invoice-posted` with `customer` = (Acme OÜ, 10000001, EE100000001, Tartu mnt 1, Tallinn, version 1); the invoice's state the same |
| S2 | — | Simulate S1 | The simulated event carries the same snapshot; nothing written |
| S3 | SI-1 posted on C version 1 | C moves (version 2) | SI-1's stream has still one event, its state and record unchanged (version 1 values); the next invoice carries version 2 |
| S4 | Customer D created with name only | Post an invoice to D | `customer` = (Beta AS, null, null, null, 1) |
| S5 | C version 1 | One plan: C moves, then post an invoice | The invoice names version 2 |
| S6 | SI-1 on version 1, C moves, SI-2 | — | Each posting's audit lists a version read of C's record at exactly its snapshot's version (1, 2) |
| S7 | C moved (v2), then `customer.restore-version` 1 (v3) | Post an invoice | Snapshot has version 1's data and version 3 |
| S8 | SI-1 posted on version 1, then C moves | Retry SI-1's command (same id) | Duplicate: the stored result, still version 1; nothing written |
| S9 | SI-1 on version 1, then C moves | `sales.post-credit-memo` SI-1 | SC-1's `customer` is SI-1's snapshot (version 1), in event, state and record |
| S10 | `sales.invoice-posted` and the invoice state stored before this change (no `customer` member) | Read them; open the record | They read with `customer` null and every other field unchanged; the record shows the posted name and "—" (null) for the rest, even though C has moved |
| S11 | Old SI-1 (no snapshot), C moved | Credit SI-1 | SC-1 has no snapshot (copies the invoice's), not C's version 2 |
| S12 | Old SI-1, then new SI-2, C moves, both credited | Replay the log, also through each event's stored JSON | Identical invoice and credit memo states (SI-1/SC-1 without, SI-2/SC-2 with version 1) |
| S13 | SI-1 posted, then C moves | `explain` document SI-1 | The receivables line has the five `party.*` facts of version 1, source SI-1; revenue and VAT lines have none; a field D does not have is left out |

## Purchases

| # | Given | When | Then |
| --- | --- | --- | --- |
| S14 | Vendor V version 1 | `purchase.post-invoice` (P21), also simulated | `purchase.invoice-posted` with `vendor` = (Kontoritarbed OÜ, 10000002, EE100000002, Pärnu mnt 10, Tallinn, 1) |
| S15 | Vendor W | Post P27 | `vendor` = (Cloudware Ltd, null, IE6388047V, 1 Dock Road, Dublin, 1) |
| S16 | V created with a pending bank account (v1), confirmed by a person (v2) | Post P21 | Snapshot version 2 with the same data; no IBAN anywhere in the event |
| S17 | PI-1 on version 1, then V moves (v2) | Credit PI-1; post another invoice | PI-1's state unchanged; PC-1 carries PI-1's snapshot; both records show version 1; the new invoice carries version 2, read at version 2 |
| S18 | `purchase.invoice-posted` stored before this change; old PI-1 next to a new PI-2 | Read; open the record; credit both; replay | As S10–S12 |
| S19 | PI-1 posted, then V moves | `explain` document PI-1 | The payables line has the five `party.*` facts of version 1, source PI-1 |
| S22 | SI-1 posted (S13) and PI-1 posted (S19) | `explain` each document's party line in the kernel, over REST `POST /explain` and over the MCP `explain` tool | Every `party.*` fact carries the label of the messages catalogue (`messages.facts` in the UI metadata), the same on every surface: `party.name` *Party name* / *Osapoole nimi*, `party.registration-number` *Party registration number* / *Osapoole registrikood*, `party.vat-number` *Party VAT number* / *Osapoole KMKR number*, `party.address` *Party address* / *Osapoole aadress*, `party.version` *Party record version* / *Osapoole kirje versioon* (#636) |
| S23 | PR-1 recorded from C (explain-palette-et E9) | Explain PR-1's control line | Its `party.name` fact has the same label, *Party name*, as on an invoice's receivables line |

S22–S23 (#636, 9 Dec 2026; numbered after S20–S21 in "Contracts and records" below): the label was written twice, the catalogue saying *Name* and the explainer *Party name*,
so an agent and the screen named the same fact differently (design rule 5). The catalogue text is now the one text,
and the explainer reads it. *Party name* wins over *Name*: on a journal line next to account and amount, a bare
*Name* does not say whose name it is.

## Contracts and records

| # | Given | When | Then |
| --- | --- | --- | --- |
| S20 | The four record views | Generate UI metadata | Each lists `{party}RegistrationNumber`, `…VatNumber`, `…Address`, `…Version`, optional, labelled en and et |
| S21 | The four posted-document events and four posting commands | Generate contracts | Each event has `customer`/`vendor` of type object or null, not required, with `name`, `registrationNumber`, `vatNumber`, `address`, `version` (integer) all required inside; no posting command has a party field |

## Invariants (property-tested)

- Every posted invoice's snapshot is the data of the party record version it recorded as read, and that version
  is the party's current version at posting (random updates, restores, invoices, credit memos; plans of up to
  three commands). When an earlier step of the same plan changed the party, the snapshot is the in-plan version
  (S5) and so is the audit read, marked with that step (#252, `docs/specs/kernel-ids-audit.md` K13).
- A posted snapshot never changes afterwards; every credit memo carries its invoice's snapshot.
- Simulate equals commit; replay (also of events stored without a snapshot) rebuilds identical state.

## Not in this change

- A structured address (street, city, postal code, country) and the party's country: the snapshot copies the
  address as the record holds it; a structured address extends the snapshot when the records get one.
- Backfilling old documents from the party's history (would rewrite or add to posted documents; see open
  questions).
- PDF and e-invoice rendering (#83, #84).

## Open questions

1. Old documents: should a reader be allowed to resolve the snapshot of an old invoice from the customer's
   history (the version current at the invoice's commit time), shown as "derived", rather than "—"? Not done
   here: the decision was "—".
2. A credit memo of an old invoice copies "no snapshot". A credit memo is a new legal document; should it
   instead take the customer's current data in that one case?
3. Should the core's party snapshot carry a country code now, for e-invoicing (EN 16931 requires the buyer's
   country)? Left for the structured address.
