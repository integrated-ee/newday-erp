# UI polish — credit memo list, setup you can read, party-scoped pickers, landing on the record

**Goal.** Fix what Villem found in his own testing on 10 Nov (#246, #249, #250) and the follow-up of the paged read
models (#267). A Business Central user expects a list of posted credit memos, a credit memo picker that offers only
invoices that can still be credited, setup pages that can be opened and read (General Posting Setup, VAT Posting
Setup, Accounting Periods, No. Series), pickers that offer only the party's own documents, and after posting to land
on the posted document, with tabs and a way back that make sense, also on a phone.

**Status.** Draft by the test author, 30 Nov 2026; the open questions below carry the test author's choices (the
orchestrator decides and logs them on #194). U39a–U39d (the *Apply credit memo* form, #267) added by the test author on 13 Dec
2026; U39e (the *Propose match* form) after review the same day. Customers A and B are `CustomerC` and `CustomerD` in
the test data. Builds on `docs/specs/paged-read-models.md` (#271): list indexes, the
open items read model, prefix matching. Amends paged-read-models open question 8 (the open-item picker becomes
party-scoped) and the result page of slice-1 U4/U6 (a commit that makes or changes one record lands on it).

**Issues.** #246 (credit memos), #249 (setup cannot be seen), #250 (navigation polish), #267 (party-scoped settlement
picker).

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command, read or action · **Then** events,
rows, what the person sees, or a typed error (`code`, `field`). Company EE with the Estonian pack unless stated; SI-1
is spec V1's invoice (350.00 + 84.00 VAT = 434.00 EUR, customer "Põhja Puit OÜ", posted 5 Nov 2026). Ids start at U10
so they never clash with slice-1's U1–U7. Labels are given en / et; every new label, field and error exists in both.
"Reads O(limit)" is the bound of paged-read-models: at most 4 × (*n* + 1) + 20 states for *n* options or rows.

## 1. Credit memos (#246)

| # | Given | When | Then |
| --- | --- | --- | --- |
| U10 | The sales module | Read `GET /views` | A grid view `sales.credit-memo-list` on query `sales.credit-memo-list`, titled *Sales credit memos* / *Müügi kreeditarved*, columns number, invoiceNo, customerName, postingDate, total. It is in the sidebar under the sales lists and in the palette: Ctrl+K "credit" offers it (as well as the form) |
| U11 | SI-1 credited by SC-1; SI-2 (124.00) and SI-3 posted, not credited | `lookup/sales-invoice` with `q` empty, and with `q=si-1` (the credit memo form's *Invoice no.* picker) | SI-2 and SI-3, never SI-1 (`q=si-1` gives none: SI-1 is credited). Each option: id = label = number, detail `{customer} · {posting date yyyy-MM-dd} · {total} {currency}`, e.g. `Põhja Puit OÜ · 2026-11-05 · 124.00 EUR` |
| U12 | 300 credited invoices and 2 that are not | `lookup/sales-invoice` with `q` empty, limit 20 | The 2 open ones; reads O(limit) (the credited ones are not read) |
| U13 | SI-1 posted | `sales.post-credit-memo` SI-1 with `reason` "  Wrong unit price  " | `sales.credit-memo-posted` carries `reason` "Wrong unit price" (trimmed); the credit memo record shows *Reason* / *Põhjus* "Wrong unit price". Without a reason, or with only spaces, `reason` is null. Simulate gives the same events. An event stored before this change (no `reason`) reads back with null |
| U14 | SI-1 posted | `sales.post-credit-memo` with a 251-character reason | Refused `credit-memo.reason-too-long`, field `reason`; simulate refuses the same; nothing is posted. 250 characters post |
| U15 | SI-1 credited by SC-1 | Open SI-1 | *Credit memo: SC-1* is a link that opens SC-1 (`creditMemoNo` is a reference to `sales-credit-memo` in the record metadata) |
| U16 | SC-1 posted | Open SC-1 | The header shows the status tag *Posted* / *Kinnitatud* (`statusField` = `status`, value `posted`) |
| U17 | The sales module | Read the designed form `sales.credit-memo` | It has the `reason` field (wide) after the dates, and its preview totals Net / VAT / Total come from `sales.credit-memo-posted` |

`sales.post-credit-memo` gains the optional member `reason` and `sales.credit-memo-posted` the optional member
`reason`: an additive change of an approved contract (slice-1 V4). Old callers and stored events are unaffected.

## 2. Pickers offer only the party's own open items (#267)

A lookup may declare **filters** (`LookupDefinition.Filters`): `GET /lookup/{entity}?q=&limit=&{filter}={value}`. Any
other parameter is refused like on queries. A designed form view says where a filter value comes from with the field
hint `lookupFilter`: filter name → `$field` (the current value of a top-level field of the form; a picked option sends
its id) or a literal.

| # | Given | When | Then |
| --- | --- | --- | --- |
| U30 | The payments module | Read the `open-item` lookup | It declares the filters `partyId` and `partyOf` (in that order) |
| U31 | Customer A with SI-1, SI-2 and payment PR-1 open (SI-4 credited); customer B with SI-3 open; vendor V with PI-1 | `lookup/open-item?partyId=A` with `q` empty; with `q=si` | A's open items only, in number order as L36: PR-1, SI-1, SI-2; with `q=si`: SI-1, SI-2. Never SI-3 or PI-1. `partyId=V`: PI-1. `partyId` of a party without open items, or not a party at all: none |
| U32 | As U31 | `lookup/open-item?partyOf=PR-1` (the settlement form's *Applies to* when the payment is PR-1) | The open items of PR-1's party except PR-1 itself: SI-1, SI-2. `partyOf=SI-3`: none (B has nothing else open). `partyOf=NO-SUCH`: none, not an error |
| U33 | Customer B with 300 open invoices, A with 2 | `lookup/open-item?partyId=A` limit 20 | A's 2 items; reads O(limit) (the per-party partition of paged-read-models, not a scan of B's) |
| U34 | Random customers, invoices, payments and applications | `partyId=X` for every customer X, any `q` | Exactly X's open items whose number starts with `q`, at most `limit`, each once (property) |
| U35 | REST on PostgreSQL | `GET /lookup/open-item?partyId=A`; `GET /lookup/open-item?customerId=A`; `GET /lookup/customer?partyId=A` | A's items; 400 `query.unknown-filter` with field `customerId`; 400 `query.unknown-filter` with field `partyId` (the customer lookup has no filters). `q`, `limit` stay reserved |
| U36 | The payments module | Read the views `payment.receive`, `payment.pay`, `settlement.apply-payment` | `fieldHints["applications[].documentNo"].lookupFilter` is `{ "partyId": "$customerId" }`, `{ "partyId": "$vendorId" }` and `{ "partyOf": "$paymentNo" }` |
| U37 | *Record payment* for customer A | Type `SI` in *Document no., line 1* | The lookup is asked with `partyId` = A's id; A's invoices are offered, B's never. Change the customer to B: the next search asks with B's id |
| U38 | *Record payment* with no customer yet | Open the *Document no.* picker | No lookup call; the list says *Fill in Customer first.* / *Täida kõigepealt väli Klient.* |
| U39 | A view whose `lookupFilter` names a field the command lacks, or sits on a field without a lookup | `validateView` | `view.unknown-field` at `fieldHints.<path>.lookupFilter.<filter>`; `view.invalid-shape` at `fieldHints.<path>.lookupFilter` |
| U39a | The payments module | Read the view `settlement.apply-credit-memo` (`GET /views` and the catalog) | A form view for the command `settlement.apply-credit-memo`, titled *Apply credit memo* / *Seo kreeditarve*, preview `journal-lines`: a header section with `creditMemoNo` and `postingDate`, and a section *Applies to* / *Seotud dokumendid* with `applications`. `fieldHints["applications[].documentNo"].lookupFilter` is `{ "partyOf": "$creditMemoNo" }`, its only filter. Before, the command had no designed view and its *Applies to* picker was company-wide |
| U39b | As U31, plus customer A's standalone credit memo SC-2 (124.00) open (SC-1 is SI-4's credit memo, closed) | `lookup/open-item?partyOf=SC-2` (the *Apply credit memo* form's *Applies to* when the credit memo is SC-2) with `q` empty and with `q=si`; over REST and over the MCP tool `lookup` with `params` `{ partyOf: [SC-2] }` | PR-1, SI-1, SI-2 (A's open items except SC-2, in number order; SC-1 is closed); with `q=si`: SI-1, SI-2. Never SC-1, SC-2, SI-3 or PI-1. The MCP answer deep equals the REST answer (mcp-parity MP14) |
| U39c | As U39b | Simulate `settlement.apply-credit-memo` SC-2 → SI-1; → SI-2; → SI-3; → PI-1 | SI-1 and SI-2 settle; SI-3 and PI-1 are refused `settlement.party-mismatch` (`applications[0].documentNo`): what the picker leaves out for the party is what the command refuses for the party (Y37, SCM33) |
| U39d | *Apply credit memo* with SC-2 picked as *Credit memo no.* | Type `SI` in *Document no., line 1*; then with no credit memo | The lookup is asked with `partyOf` = `SC-2` (the picked option's id). With no credit memo: no lookup call; the list says *Fill in Credit memo no. first.* / *Täida kõigepealt väli Kreeditarve nr.* (U38) |
| U39e | The banking module | Read the view `bank-entry.propose` (`GET /views` and the catalog); and every shipped command whose `applications[].documentNo` refers to `open-item` | A form view for the command `bank-entry.propose`, titled *Propose match* / *Tee sobitamise ettepanek*, no preview (it posts nothing): a header section with `entryId`, `kind`, `partyId`, `paymentNo`, `source`, `externalRef`, and a section *Applies to* / *Seotud dokumendid* with `applications`. `fieldHints["applications[].documentNo"].lookupFilter` is `{ "partyId": "$partyId" }`, its only filter. Every such command (read from the contract, so a new one is covered too) has a designed form with a `lookupFilter` on that picker. Before, *Propose match* had no designed view and its *Applies to* picker was company-wide |

## 3. Setup can be seen (#249)

Each setup table gets a list query, a record (with History, from its stream) and a grid view in the **Setup** section
of the navigation (*Setup* / *Seadistus*), shown only to users with `setup.admin`. A record's *Edit* opens the change
command prefilled from the record. Lists of small setup tables may read their category whole (paged-read-models, "Not
in this change"); rows are company-scoped.

| # | Given | When | Then |
| --- | --- | --- | --- |
| U40 | Customer posting groups DOMESTIC (receivables 1200 "Receivables") and EU (no account); another company's group OTHER | `customer-posting-group.list`; `GET /records/customer-posting-group/DOMESTIC` | Rows by code (ordinal): DOMESTIC, EU, never OTHER; DOMESTIC has receivables 1200 named "Receivables", EU null. The record has the same values, its History is the group's stream, and *Edit* runs `posting.update-customer-group` prefilled with code (locked), description and receivables account |
| U41 | Vendor posting groups, product posting groups | `vendor-posting-group.list`, `product-posting-group.list` and their records | Likewise: by code, payables account and its name; *Edit* runs `posting.update-vendor-group` / `posting.update-product-group` prefilled |
| U42 | DOMESTIC × SERVICES → sales 3000 "Revenue", purchase 4000; EU × SERVICES with no purchase account | `general-posting-setup.list`; `GET /records/general-posting-setup/DOMESTIC:SERVICES` | Rows by business group then product group, id `{business}:{product}`, with account numbers and names; the record's *Edit* runs `posting.set-general-setup` prefilled with both groups and both accounts |
| U43 | Tax category STD with rates 20% from 2024-01-01, 22% from 2025-01-01 and 24% from 2025-07-01; ZERO with no rows; today 2026-11-30 | `tax-category.list`; `GET /records/tax-category/STD` | STD shows 24 valid from 2025-07-01, ZERO none; treatment `normal` / `zero-rated`. The record lists every rate oldest first; *Edit* runs `tax.update-category` (code locked), *Set tax rate* runs `tax.set-rate` with the category prefilled. Today is the read's today (`ReadScope.Today`) |
| U44 | Company created with its 2026 periods; June closed; July soft-closed for `sales.post-invoice` | `accounting-period.list`; `GET /records/accounting-period/2026-06-01` | Twelve rows, latest first (2026-12-01 … 2026-01-01), status `open`, June `closed`, July `soft-closed` with commands allowed `sales.post-invoice`. The June record offers *Reopen period* (`period.reopen`, start prefilled) and not *Close period*; an open month offers *Close period* (`period.close`, now offered on the surface with labels *Close period* / *Sulge periood*) and not *Reopen*. The record's History is the company's period calendar |
| U45 | Two companies with their own setup | Every setup list and record | Only the caller's company's rows; another company's code is "This record does not exist." (404) |
| U46 | Series SI (prefix `SI-`, width 0) after SI-1 and SI-2 committed and one simulated invoice; a series defined with prefix `X-`, width 5, last sequence 41 | `number-series.list`; `GET /records/number-series/SI` | SI: last number `SI-2`, next `SI-3` (the simulation drew nothing); X: last `X-00041`, next `X-00042`; a series never drawn from with last sequence 0: last null, next `{prefix}1` padded. Rows by code. On PostgreSQL the same (the last sequence is the kernel's, `IStateStore.LastNumberAsync`) |
| U47 | — | Read the generated metadata of the setup commands | Pickers instead of free text: `posting.set-general-setup` businessGroup → `business-posting-group`, productGroup → `product-posting-group`, salesAccount and purchaseAccount → `posting-account`; receivables and payables accounts of the posting group commands → `posting-account`; the code of `posting.update-customer-group`, `posting.update-vendor-group`, `posting.update-product-group`, `tax.update-category` and the category of `tax.set-rate` → their own entity (so *Edit* prefills them with `$self`). The `business-posting-group` lookup offers the customer and the vendor posting groups by code, each code once |
| U48 | The shipped setup views | Read `GET /views`; sign in as `admin@dev` and as `accountant@dev` | Grid views `customer-posting-group.list`, `vendor-posting-group.list`, `product-posting-group.list`, `general-posting-setup.list`, `tax-category.list`, `accounting-period.list`, `number-series.list` and `currency.list`, each with `section` `{ id: "setup", title: Setup / Seadistus }` and `scope` `setup.admin`. The admin sees the *Setup* section with them; the accountant does not. Hiding is navigation only: the server answers the lists to any user of the company, as every list |

## 4. Navigation (#250)

| # | Given | When | Then |
| --- | --- | --- | --- |
| U50 | The invoice form filled | *Post sales invoice* commits SI-2 | The browser goes to `/records/sales-invoice/SI-2`; a short notice (`role=status`) *Posted SI-2* / *Kinnitatud SI-2*; the heading SI-2 has the focus. No event names are shown. Likewise a credit memo lands on its credit memo, a payment on its open item |
| U50a | U50, the commit carried warnings (amended by `command-warnings.md` CW45, #324) | — | Under the notice, *Warnings* / *Hoiatused* and each warning's localized text and next step; the heading keeps the focus; taken once like the notice |
| U51 | *Create customer* or *Change customer*; *New quote* | It commits | The customer record, notice *Saved* / *Salvestatud* (no number was drawn); the quote, notice *Saved SQ-1* / *Salvestatud SQ-1* (a number but no journal lines) |
| U52 | A command whose events name no record type (e.g. `period.close`) | It commits | The result stays on the form page as before (*Done*, the journal lines) |
| U53 | Any page | Read the tab title | `{record number or title} · {record type} · New Day` on a record (`SI-2 · Sales invoice · New Day`, `Põhja Puit OÜ · Customer · New Day`), `{view title} · New Day` on a list or form, `{command} · New Day` on a command form, `Queue · New Day` at home; in the UI language |
| U54 | A record of an entity that a grid view lists (sales-invoice → `sales.invoice-list`) | Open the record | A breadcrumb (`nav` *Breadcrumb* / *Navigeerimisrada*): *Sales invoices › SI-2*, the first a link to the list; the sidebar marks *Sales invoices* as current (`aria-current="page"`). When several grid views list the entity, the breadcrumb and the current entry are the first in navigation order (section order, then `navOrder`) that the person sees, else the first in navigation order (operations-web.md) |
| U55 | A record id that does not exist | Open it | "This record does not exist." with a link back to its list (*Back to Sales invoices*), or *Back to home* when no list shows the entity |
| U56 | An invoice with 20 lines | Scroll to the bottom of its record | The sidebar stays in view (sticky): its links are within the viewport |
| U57 | 390 × 844 px (phone) | Open home, a list and a record | No horizontal scroll (`scrollWidth` ≤ the viewport width); a *Menu* / *Menüü* button opens the navigation (with every sidebar link) and Escape or picking a link closes it; at desktop width there is no *Menu* button. The palette button keeps its accessible name (*Search or run a command* / *Otsi või käivita käsk*) and shows its icon; the company and user menus fit (their buttons lie inside the viewport) |

## Invariants touched (property-tested)

- Simulate equals commit: a credit memo with a reason simulates to the same events (U13, U14); a simulated draw
  never moves the number series' last number (U46).
- A party-scoped picker offers exactly the party's open items matching the text (U34); reads stay O(limit) (U12, U33).
- Company scoping of every new read (U45).

## Not in this increment

- Partial credit memos and corrected lines (spec V4 stays a full credit); purchase credit memo reasons.
- The credit memo reason in History's *Reason* column: History shows the command's provenance reason (an agent's
  explanation); the business reason is a field of the document (open question 2).
- Editing setup in place in the grid (BC "edit in list"); fiscal years as their own list; dimensions setup lists; a VAT
  posting setup matrix (#216); the chart of accounts (#220, already shipped).
- Party scoping of other pickers (the credit memo picker by customer, `payment.reverse`), and of the open-item list
  without `partyId`.
- Restoring a form after Back; a breadcrumb deeper than list › record.

## Open questions (with the test author's choices)

1. **Credit memo picker: a filter or a narrower lookup?** Chosen: the `sales-invoice` lookup itself offers only
   invoices that can be credited (its one user is `sales.post-credit-memo`; the open-item lookup is the precedent,
   Y82). A future picker that needs credited invoices adds a filter.
2. **Reason in History.** Chosen: a document field shown on the record (and stored on the event), not copied into the
   audit provenance; the issue's "shown in History's Reason column" is not done. Alternative: the gateway copies a
   `reason` member into the provenance.
3. **Reason length.** Chosen: optional, trimmed, at most 250 characters (`credit-memo.reason-too-long`).
4. **Where a picker filter is declared.** Chosen: in the designed form view (`fieldHints[path].lookupFilter`), because
   `PaymentApplication` is shared by three commands with different parties; a member attribute could not say which.
5. **Empty party field.** Chosen: no lookup call and a hint (U38), rather than the company-wide list.
6. **`partyOf`.** Chosen: the party of any item with that number (open or not), excluding that item; unknown numbers
   give no options, not an error (a picker never errors while typing).
7. **Unknown lookup parameters.** Chosen: 400 `query.unknown-filter` (as queries, ADR 0008 item 5), so an agent
   never takes an unfiltered list for a filtered one. `q` and `limit` remain the only reserved names.
8. **Landing after commit.** Chosen: the first event whose stream is a record type decides (as today's "Open …"
   link); notice *Posted {number}* when the commit posted journal lines and drew a number, *Saved {number}* when it
   drew a number but posted nothing, else *Saved*. Commands without a record stay on the result page (U52).
9. **Navigation sections and scope.** Chosen: views carry `section` (id and en/et title) and `scope`; the sidebar
   shows views without a section first, then each section in the order its first view appears; a view whose `scope`
   the user lacks is not shown. Data, not code.
10. **Phone width.** Chosen: a *Menu* button below 768 px opening the sidebar as a dialog; the palette button keeps
    its icon with an accessible name; the company and user menus collapse to their icons.
11. **The accounting period record and landing (implementer).** Chosen: the record is registered under its own
    category `finance.accounting-period`, not under the calendar stream's `period`: one stream holds every period, so
    a `period.*` commit names no single period and stays on the result page (U52). The record's History is still the
    calendar stream. A soft-closed period offers neither *Close* nor *Reopen* on its record (a record action has one
    `whenEquals`; U44 asks for one *Reopen*, on closed periods); `period.reopen` stays available from the palette.
12. **The credit memo picker's total (implementer).** Chosen: padded to 2 decimals and never rounded, as the web app
    shows money (`124.00 EUR`); the lookup index is version 2, so stored indexes are rebuilt with the new detail and
    without credited invoices.
13. **Landing and the leave guard (implementer).** Chosen: the page navigates once the posted form has rendered clean,
    so *Leave without posting?* never asks about a posted form. Links that replace the page (the breadcrumb, *Back to
    …*) navigate synchronously, so the address and the content change together.
14. **Apply credit memo: party only, or also the opposite sign?** Chosen: the *Apply credit memo* picker uses
    `partyOf` as the payment form does (U32, U39b), so it offers the party's other credits too (PR-1), which the command
    refuses with `settlement.not-opposite`. Alternative: a further filter (e.g. `oppositeOf`) offering only items of the
    opposite sign, for both settlement forms.
