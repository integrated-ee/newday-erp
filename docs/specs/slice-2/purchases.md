# Slice 2 — purchases: vendors, purchase invoices and credit memos

**Goal.** A service company can keep its vendors, post the invoices and credit memos they send
(deductible input VAT, reverse charge, foreign currency), see the journal lines before posting and
explain every payable and VAT amount, from the web app and from Claude over MCP. Payables stay open
items on the vendor; paying them is the payments stream (#67).

**Status.** Draft by the test author, 6 Nov 2026, completed 10 Nov 2026. Agents build from it; Villem reviews afterwards.

**Issues.** #66 (purchase invoices and credit memos), the vendor part of #60 (vendors with payment terms,
posting group, registration and VAT numbers, bank accounts; done-when: a bank account change by a
document-sourced command never auto-runs), the vendor posting groups of #58. Built the way ADR 0007
built customers and sales invoices; each issue builds only what this spec needs.

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command · **Then** events,
journal lines (debit positive) or a typed error (`code`, field). Amounts in EUR unless stated. Every
scenario is also simulated: the simulation returns the same events, lines and number preview and writes
nothing (design rule 3).

Accounts from the Estonian pack: payables 2100, purchases 4000 ("Kaubad, materjal ja teenused"),
other operating expenses 4100 ("Mitmesugused tegevuskulud"), input VAT 1310, self-assessed VAT on reverse
charge 2411, receivables 1200. Tax categories: STANDARD (24% from 1 Jul 2025), RC-PURCHASE (reverse-charged
services, 24%), RC-EU-GOODS (intra-EU acquisition of goods, 24%, tax point the 15th of the month after
dispatch or the invoice date if earlier), EXEMPT.

Test data: vendor **V** "Kontoritarbed OÜ" (DOMESTIC, 14 days, reg. no 10000002, VAT no EE100000002, address
"Pärnu mnt 10, Tallinn"); vendor **W** "Cloudware Ltd" (EU, 30 days, VAT no IE6388047V).

## 1. Setup: vendor posting groups and the Estonian pack

| # | Given | When | Then |
| --- | --- | --- | --- |
| P1 | Company EE | `countrypack.apply` (Estonian pack) | Also creates vendor posting groups DOMESTIC, EU and FOREIGN, each with payables account 2100, and number series PI (`PI-`) and PC (`PC-`); pack version is at least 4 |
| P2 | Company with account 2100 | `posting.create-vendor-group` (code DOMESTIC, description, payables 2100) | `posting.vendor-group-created`; state version 1. Again → `posting.group-duplicate` (`code`); unknown payables account → `account.not-found` (`payablesAccount`); malformed code → `posting.code-invalid`; blank description → `posting.description-required` |
| P3 | Vendor group DOMESTIC | `posting.update-vendor-group` (new payables account) | `posting.vendor-group-updated` with version 2 and the whole group; an update that changes nothing emits nothing; unknown group → `posting.group-not-found` suggesting `posting.create-vendor-group` |
| P4 | A company that applied pack version 3 (no vendor groups, no PI/PC) | `countrypack.apply` with the current pack | Only what is new runs: the three vendor posting groups and the two series |

## 2. Vendors (versioned master data)

| # | Given | When | Then |
| --- | --- | --- | --- |
| P5 | Company set up | `vendor.create` V (name, reg. no, VAT no, address, payment terms 14, posting group DOMESTIC) | Vendor record version 1 (`purchasing.vendor/{company}:{id}`), no bank account, nothing pending; no events |
| P6 | — | `vendor.create` without a name | `vendor.name-required` (`name`); empty id → `vendor.id-required` (`vendorId`); unknown or malformed posting group → `vendor.posting-group-not-found` (`postingGroup`) suggesting `posting.create-vendor-group`; terms outside 0–999 → `vendor.payment-terms-invalid` (`paymentTermsDays`); all errors together |
| P7 | — | `vendor.create` without payment terms | Payment terms 14 days; explicit 0 stays 0 |
| P8 | Vendor V version 1 | `vendor.create` with V's id again | `vendor.exists` (`vendorId`) suggesting `vendor.update` |
| P9 | Vendor V version 1 | `vendor.update` name | Version 2; history shows actor, time, command, before and after. Null keeps a field, an empty text clears an optional one; an update that changes nothing saves nothing; a stale `expectedVersion` → `vendor.version-conflict` (`expectedVersion`); unknown vendor → `vendor.not-found` (`vendorId`) suggesting `vendor.create` |
| P10 | Vendor V version 2 | `vendor.restore-version` 1 | Version 3 equal to version 1 except the version number; versions outside 1…current → `vendor.version-not-found` (`version`); the kernel's `record.restore-version` on a vendor → `vendor.restore-through-vendor-command` (`record`) |

## 3. Vendor bank accounts: a change never takes effect by itself

A bank account change can come from a document (a vendor's e-mail or invoice saying "our IBAN changed"),
so no command makes one take effect directly: every change, whoever asks for it, becomes a pending change
on the vendor, and only a person confirming it makes it the vendor's bank accounts. Bank accounts are
international (IBAN, ISO 13616, with its mod-97 check; BIC optional), so the core checks them without
knowing any country.

| # | Given | When | Then |
| --- | --- | --- | --- |
| P11 | — | `vendor.create` V with bank account `EE38 2200 2210 2014 5685` | Version 1 has **no** bank account in effect and the pending change `[EE382200221020145685]` (stored without spaces, upper case) |
| P12 | V with a pending change, version 1 | A person runs `vendor.confirm-bank-account-change` (expected version 1) | Version 2: bank accounts `[EE382200221020145685]`, nothing pending |
| P13 | V with a pending change | An agent (or a plugin or the system) runs `vendor.confirm-bank-account-change` | `vendor.bank-account-change-needs-person`; nothing saved. This is #60's done-when: a document-sourced change never auto-runs. *[erratum #859]* The person rule is the kernel's now ([ADR 0063](../../adr/0063-person-only-commands.md)) and comes before anything is read, so it is the only error, also for an unknown vendor or a stale version. A person with no known sign-in time gets `kernel.recent-sign-in-required` (step-up answers first), a follow-up `kernel.step-up-in-follow-up`, and a schedule cannot hold the command |
| P14 | V with bank account A in effect | An agent runs `vendor.request-bank-account-change` `[B]` | Version +1 with A still in effect and B pending; payments still see only A |
| P15 | V with a pending change | `vendor.request-bank-account-change` again | `vendor.bank-account-change-pending` (`vendorId`) suggesting `vendor.reject-bank-account-change` |
| P16 | V with a pending change | `vendor.reject-bank-account-change` | Pending change gone, bank accounts unchanged; nothing pending → `vendor.no-pending-bank-account-change` (`vendorId`), also for confirm |
| P17 | V: change A requested (v2), rejected (v3), change B requested (v4) | Confirm with expected version 2 | `vendor.version-conflict` (`expectedVersion`): a person confirms exactly the change they looked at |
| P18 | — | A bank account with a wrong check digit (`EE382200221020145684`), a malformed BIC, or the same IBAN twice | `vendor.iban-invalid` (`bankAccounts[0].iban`), `vendor.bic-invalid` (`bankAccounts[0].bic`), `vendor.bank-account-duplicate` (`bankAccounts[1].iban`); a request without a list (null or left out) is refused at the contract reader (`contract.invalid-payload`, `bankAccounts`, rule `required`), and the handler itself refuses it with `vendor.bank-accounts-required` (`bankAccounts`) |
| P19 | V with account A in effect, then renamed | `vendor.update` / `vendor.restore-version` 1 | Neither touches bank accounts or the pending change; restoring an old version never brings back an old account |
| P20 | V with A in effect, nothing pending | `vendor.request-bank-account-change` `[A]` | Accepted, nothing saved |

## 4. Purchase invoices

An invoice without a due date is due by `finance.due-date`, whose built-in rule is the document date plus the vendor's
payment terms; the posted events carry `dueDateRule` (#549, [reservation-due-date-numbering-rules](../reservation-due-date-numbering-rules.md)). P41 is unchanged.

`purchase.post-invoice` carries the vendor, the vendor's own invoice number and date, the posting date,
and lines of description, quantity, unit price, **G/L account** and tax category. The entry's lines, in
order: payables (index 0, credit the total, the only line with a party, `vendor:{id}`), expense lines grouped
by account and dimensions, then per tax category, rate and tax date the deductible VAT line and, for reverse
charge, the self-assessed VAT line; each group in order of first appearance, zero lines left out. Line
amount = quantity × unit price rounded half away from zero; tax per line by the tax engine (direction
purchase), summed per group. Line texts come from data in the company's language: payables
`{no}` with the vendor as the line's party (ADR 0024 consequence 1: the vendor's name is rendered at read
time, never stored in the ledger), expense `{no} {account name}`, VAT `{no} {tax category name} {rate}%`;
the vendor's invoice number and the line descriptions are never copied into the ledger (ADR 0002 item 9).

| # | Given | When | Then |
| --- | --- | --- | --- |
| P21 | Vendor V | `purchase.post-invoice`: vendor invoice A-1001 dated 3 Nov 2026, posting date 5 Nov; 2 × 150.00 to 4000 and 1 × 40.00 to 4100, both STANDARD | Invoice PI-1, due 17 Nov (3 Nov + 14 days); VAT date 3 Nov (the tax point of the vendor's invoice date); lines: 2100 credit 421.60 (party V), 4000 debit 300.00, 4100 debit 40.00, 1310 debit 81.60 with tax date 3 Nov |
| P22 | — | Simulate P21 | Same lines and the number preview PI-1 (not drawn); nothing written; the next real invoice still gets PI-1 |
| P23 | P21 | — | Texts: `PI-1` (party V), `PI-1 Kaubad, materjal ja teenused`, `PI-1 Mitmesugused tegevuskulud`, `PI-1 Standardmäär 24%`; "A-1001" appears in no line text |
| P24 | 3 lines of 0.15 at 24% | Post | VAT per line 0.04, total 0.12; payables 0.57; balanced |
| P25 | Vendor V has A-1001 posted (PI-1) | `purchase.post-invoice` A-1001 (or ` a-1001 `) for V again | `purchase-invoice.duplicate-vendor-invoice` (`vendorInvoiceNo`) naming PI-1; no number drawn. A-1001 from vendor W is accepted |
| P26 | PI-1 (A-1001) credited in full | Post A-1001 for V again | Accepted as PI-2: the vendor's corrected invoice can be entered |
| P27 | Vendor W (EU) | Invoice IE-77 dated 2 Nov: 1 × 200.00 to 4100 at RC-PURCHASE | Lines: 2100 credit 200.00, 4100 debit 200.00, 1310 debit 48.00, 2411 credit 48.00, both VAT lines tax date 2 Nov; invoice tax 0.00, total 200.00; one tax line with the self-assessed 48.00 pointing at both journal lines |
| P28 | Vendor W | Goods dispatched 20 Oct, invoice dated 20 Nov, posted 21 Nov: 1 × 1000.00 to 4000 at RC-EU-GOODS | VAT date 15 Nov (15th of the month after dispatch, earlier than the invoice date); 2100 credit 1000.00, 4000 debit 1000.00, 1310 debit 240.00, 2411 credit 240.00 |
| P29 | STANDARD line, supply date 30 Oct, invoice dated 3 Nov | Post | Tax date and VAT date 30 Oct |
| P30 | An EXEMPT line next to a STANDARD one | Post | No VAT journal line for the exempt line; its tax line has the base, rate 0, no account and no journal line |
| P31 | USD at 0.92 EUR per USD from 1 Nov | Invoice of 100.00 USD to 4000 at STANDARD, posted 5 Nov | Lines in EUR: 2100 credit 114.08, 4000 debit 92.00, 1310 debit 22.08; source amounts −124.00, 100.00, 24.00 USD; the invoice keeps 100.00 / 24.00 / 124.00 USD and 114.08 EUR |
| P32 | Same rate | 100.00 USD at RC-PURCHASE to 4100 | 2100 credit 92.00, 4100 debit 92.00, 1310 debit 22.08, 2411 credit 22.08 |
| P33 | — | Invoice with no lines | `purchase-invoice.no-lines` (`lines`) |
| P34 | — | Blank vendor invoice number; one longer than 50 characters after trimming | `purchase-invoice.vendor-invoice-no-required` (`vendorInvoiceNo`); `purchase-invoice.vendor-invoice-no-too-long` (`vendorInvoiceNo`). 50 characters (accented letters too) post, also on PostgreSQL |
| P35 | — | Unknown vendor | `vendor.not-found` (`vendorId`) suggesting `vendor.create` |
| P36 | — | A line to an account that does not exist / is blocked / allows no direct posting (2100, 1200) | `account.not-found` / `account.blocked` / `account.no-direct-posting` on `lines[i].account`; unknown tax category → `tax.category-not-found` (`lines[i].taxCategory`) |
| P37 | — | Line errors: blank description, quantity ≤ 0 or > 6 decimals, negative unit price; every line amounts to zero; due date before the document date | `purchase-invoice.description-required`, `.quantity-invalid`, `.unit-price-invalid` on the line's field, all together; `purchase-invoice.nothing-to-post` (`lines`); `purchase-invoice.due-date-before-document-date` (`dueDate`) |
| P38 | Vendor in a group without a payables account | Post | `setup.missing-account` (`vendorId`) suggesting `posting.update-vendor-group`; nothing drawn |
| P39 | November closed | Post on 5 Nov | `period.closed`; nothing drawn |
| P40 | Lines with dimensions | Post | Expense lines grouped by account and dimensions; dimension sets registered on first use |
| P41 | — | A given due date | Wins over the payment terms |

## 5. Purchase credit memos

| # | Given | When | Then |
| --- | --- | --- | --- |
| P42 | PI-1 posted (P21) | `purchase.post-credit-memo` for PI-1 on 20 Nov with the vendor's credit memo number KR-5 | Credit memo PC-1 linked to PI-1 (`purchase.invoice-credited`); lines = PI-1's negated line by line: 2100 debit 421.60, 4000 credit 300.00, 4100 credit 40.00, 1310 credit 81.60; vendor V's payables back to 0; VAT date 20 Nov (a credit note falls in its own period, KMS §29(7) in the pack's terms; the core: the category's tax point rule on the credit memo's dates) |
| P43 | The reverse-charge invoice of P27 | Credit it in full | 2100 debit 200.00, 4100 credit 200.00, 1310 credit 48.00, 2411 debit 48.00 |
| P44 | PI-1 credited | Credit PI-1 again | `purchase-invoice.already-credited` (`invoiceNo`); unknown number → `purchase-invoice.not-found` (`invoiceNo`); posting date or document date before the invoice's → `purchase-credit-memo.before-invoice` |
| P45 | Foreign invoice at 0.92; a later rate 0.95 set back-dated | Credit it | Reverses at the invoice's 0.92: the vendor's payables go back to exactly 0 |
| P46 | Vendor V has a credit memo KR-5 | Another credit memo for V with KR-5; a vendor credit memo number longer than 50 characters after trimming | `purchase-credit-memo.duplicate-vendor-credit-memo` (`vendorCreditMemoNo`); `purchase-credit-memo.vendor-credit-memo-no-too-long` (`vendorCreditMemoNo`); a credit memo without a vendor number is accepted |

## 6. Explain

| # | Given | When | Then |
| --- | --- | --- | --- |
| P47 | PI-1 (by an agent for the user) and PC-1 (by the user) | `explain` the payables balance of vendor V (2100, `vendor:{V}`) | 0.00 from two entries, PI-1 −421.60 and PC-1 +421.60, each with its command (`purchase.post-invoice`, `purchase.post-credit-memo`), actor and on-behalf-of; another vendor's invoices are not in it |
| P48 | PI-1 | `explain` the 1310 line | `tax.category` STANDARD (source: the category's stream), `tax.treatment` normal, `tax.rate` 24 and `tax.valid-from` 2025-07-01 (the dated rate table), `tax.date` 2026-11-03, `tax.base` 340.00 (source: PI-1's stream); no tax facts on the payables and expense lines |
| P49 | The reverse-charge invoice | `explain` the 1310 line and the 2411 line | Both: treatment reverse-charge, rate 24, base 200.00 |
| P50 | P31 | `explain` the 1310 line | `tax.base` 92.00 and `tax.document-base` 100.00 USD |

## 7. Contracts, scopes and MCP

| # | Given | When | Then |
| --- | --- | --- | --- |
| P51 | The command records | Build | `vendor.*`, `purchase.*`, `posting.create-vendor-group` and `posting.update-vendor-group` are in the generated JSON Schemas, REST, MCP tools (`vendor_create`, `purchase_post_invoice`, …) and UI metadata with en and et labels on every command and field; CI fails if `contracts/` drifts |
| P52 | — | Authorize | `vendor.*` needs scope `vendor.write`, `purchase.*` needs `purchase.post`, vendor posting groups need `setup.admin`; the dev Accountant (Bookkeeping) gets `vendor.write` and `purchase.post`; the web app asks for both. **Superseded by `docs/specs/ui-permissions.md` U86–U90 (#346): the web app asks for exactly the scopes discovery advertises** |
| P53 | Claude over MCP with the accountant's scopes | "Simulate vendor V's invoice of 100.00 at 24% to 4100" | `simulate` returns 2100 −124.00, 4100 100.00, 1310 24.00 and a PI number preview; nothing written. The same agent calling `vendor_confirm_bank_account_change` is refused (P13); the accountant signed in to the web app confirms it |

## 8. UI

| # | Given | When | Then |
| --- | --- | --- | --- |
| P54 | Signed in | Navigation | "Vendors" and "Purchase invoices" lists (Estonian "Tarnijad", "Ostuarved") |
| P55 | — | Palette: "new vendor" | Vendor form from metadata (`vendor.create`); posting group is a picker of vendor posting groups |
| P56 | A vendor | Open the record | Fields, balance owed (explainable, positive: open question 13), bank accounts in effect (`bankAccounts`) and the pending change (`pendingBankAccounts`) with Confirm and Reject, related invoices and credit memos, History |
| P57 | — | New purchase invoice | Designed layout: vendor, vendor invoice no., document date, posting date, currency; lines with account and tax category pickers; live simulate preview with net, VAT, total and the journal lines; Post runs execute |
| P58 | A posted purchase invoice | Open it; click an amount; "Credit" | Record with status, lines and journal; explain panel; credit memo flow with simulate preview |

## 9. Demo data

| # | Given | When | Then |
| --- | --- | --- | --- |
| P59 | Demo company | Demo vendors plan | Two vendors: a domestic office supplier and an EU software vendor (EU posting group), fixed ids per company; running it again is a duplicate that writes nothing |
| P60 | A dev database whose demo company has an older Estonian pack | Server start | The seed runs `EstonianDemoCompany.CurrentPackPlan` (one `countrypack.apply`, id from company and pack version): only the new records run, so purchase invoices can be posted on dev. Again on a later start → duplicate; a company already on the current pack → `countrypack.already-applied`, which the seed takes as up to date |

## Invariants (property-tested)

- Every entry sums to zero; replay rebuilds identical state; every committed entry has one audit record.
- The payables line is the invoice's total in the base currency and names the vendor; a vendor's balance on
  2100 is minus the total of its uncredited invoices.
- A credit memo's entry is its invoice's negated line by line; PI and PC numbers have no gaps.
- For every reverse-charged tax line, the deductible and the self-assessed amounts are equal.
- Among a vendor's uncredited invoices, vendor invoice numbers are unique (trimmed, case-insensitive), also
  under concurrency (PostgreSQL).
- A vendor's bank accounts in effect change only through `vendor.confirm-bank-account-change` run by a person.
- Retrying a committed command (same command id, same or new plan), also after a lost reply on PostgreSQL, returns
  its stored result (same number, same entry) and writes nothing; the duplicate checks (vendor invoice number,
  already credited, vendor exists, change pending, nothing pending) never refuse the retry of the command that
  caused them. A new command id with the same content is not a retry.

## Not in this slice

- **The full two-person rule for bank accounts** (a second person and a callback to a number on file, design
  doc "Untrusted input"), approval queue entries for pending changes and step-up sign-in: they wait for the
  policy engine (#32) and approvals. Here one person confirms; the confirmer may be the person who asked.
- Payments and settlement of payables (#67); payment files.
- Late purchase invoice VAT (KMS §31(9): deduct in the period the invoice arrives once the supply period's
  return is filed) — needs a filed state per VAT period; partial or non-deductible input VAT; import VAT on
  customs declarations; a VAT difference to match the VAT printed on the vendor's invoice.
- Lines for items and resources, recurring purchase templates, purchase orders (release 2).
- Partial credit memos. Free-standing credit memos (an invoice not in New Day) came later:
  `docs/specs/standalone-credit-memos.md` (#405).
- E-invoice intake and the purchase-invoice agent; registry or VIES checks of vendors.
- A vendor's own currency, blocking, contacts; payment terms as a master record.
- The KMD INF B listing (the vendor's invoice number and date are stored for it).

## Open questions (decided here)

1. **Module.** `NewDay.Modules.Purchasing` (module `purchasing`) holds vendors and purchase documents (ADR 0007:
   "vendors will live with purchasing"). Contract names `vendor.*` and `purchase.*` (the design doc names
   `purchase.post-invoice`); new scopes `vendor.write` and `purchase.post`, mirroring `customer.write` and
   `sales.post`, given to the Bookkeeping permission set.
2. **Every bank account change is pending.** Provenance must never decide a command (design rule 7, the
   `CommandContext` contract), so a handler cannot tell a document-sourced change from a typed one. Instead no
   command changes bank accounts directly: `vendor.create` and `vendor.request-bank-account-change` only
   propose, and `vendor.confirm-bank-account-change` applies, refused unless the actor is a person
   (`ActorKind.Person`, which comes from the authenticated session). The confirm names the vendor version the
   person looked at, so a change swapped in afterwards cannot ride on the confirmation. One pending change at a
   time, as the whole new list of accounts. `vendor.update` has no bank account fields, and restoring a version
   keeps the current bank accounts and pending change.
3. **Lines name a G/L account**, not a product posting group: purchases of a service company are expense
   accounts, and the issue asks for G/L lines. The account must exist, not be blocked and allow direct posting,
   so a line can never post into the payables or receivables control accounts. The vendor posting group decides
   only the payables account.
4. **Vendor posting groups are finance setup** beside customer posting groups (`posting.create-vendor-group`,
   `posting.update-vendor-group`, events and versions as for customer groups; `setup.admin`). The lookups the
   purchase forms need (`vendor-posting-group`, `account`) are registered by the purchasing module, so the
   finance lookup list Slice 1's tests pin stays as it is.
5. **Duplicate vendor invoice numbers** are compared trimmed and case-insensitively, per vendor. A vendor
   invoice that was credited in full frees its number, so the corrected invoice can be entered under the
   vendor's own number. Vendor credit memo numbers are optional and unique per vendor when given.
6. **The vendor's invoice date is required** (`documentDate`): it is a fact of the vendor's document, it is what
   payment terms count from, and with the supply date it decides the tax date.
7. **Tax per line, rate on the posting date** — exactly as sales (ADR 0007 items 5 and 7), so one posting rule
   shape and the tested tax engine serve both. A per-document VAT difference is "not in this slice".
8. **Credit memo = full reversal at the invoice's rates and exchange rate**; its own dates decide its tax date
   and period, as for sales.
9. **Error codes** are prefixed `purchase-invoice.` and `purchase-credit-memo.`, because Slice 1's sales codes
   (`invoice.*`, `credit-memo.*`) would otherwise mean two documents. Account checks reuse finance's codes plus
   the new `account.no-direct-posting`.
10. **Payment terms default 14 days**, as for customers (ADR 0009 item 6).
11. **Explain facts** use the same `tax.*` codes as sales, so the explain panel needs nothing new; both journal
    lines of a reverse charge explain to the same tax line.
12. **Pack version.** The Estonian pack becomes version 4 (or the next free number if another Slice 2 stream
    bumps it first). The existing test that pins version 3 is made version-agnostic, and the architecture test's
    core assembly list gains the purchasing assembly: both are changes to approved tests, so the PR needs
    `villem-approved`.
13. **Vendor balance** in the vendor record and list is what the company owes, as a positive amount (minus the
    ledger balance on 2100 for the vendor).
14. **Bringing the dev demo company up to date** (P60) is a public plan, `EstonianDemoCompany.CurrentPackPlan`,
    beside `Plan`, `OpenYearPlan` and `DemoDataPlan`, so it is tested like them without starting a server. The
    finance rule that the same pack version is never applied twice stays; the seed treats
    `countrypack.already-applied` as "up to date". The demo vendors plan (P59) runs after it on the same start.
15. **Read model names** mirror the sales ones, so the generic web screens need nothing new: vendor record and
    `vendor.list` rows carry `name`, `registrationNumber`, `vatNumber`, `postingGroup`, `paymentTermsDays`,
    `balance`, `bankAccounts`, `pendingBankAccounts` (each `iban`, `bic`); purchase invoice records carry
    `number`, `status` (`posted` / `credited`), `creditMemoNo`, `vendor` (id and label), `vendorInvoiceNo`,
    `documentDate`, `postingDate`, `dueDate`, `currency`, `net`, `tax`, `total` and `lines` (`description`,
    `account`, `amount`, ...); `purchase.invoice-list` rows add `vendorId` and `vendorName`; credit memo records
    carry `number`, `invoice`, `vendor` and `total`. The `account` lookup offers only accounts a line may post to
    (not blocked, direct posting allowed), with the account name as detail.
