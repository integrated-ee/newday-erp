# Bank in the web — lists and records, statement upload, posting an entry to a G/L account

**Goal.** Villem runs his company's books in New Day and cannot reconcile the bank today: statements import on the
server, but there is no list of bank accounts, statements, entries, proposals or payment files, no way to download a
pain.001 file, and an entry that is not a customer or vendor payment (a bank fee, a card purchase, a salary payout, a
tax payment to 1350, interest) can never be cleared. This change gives the bank its lists and records in the web app,
an upload page that shows what a camt.053 file would import before it is imported, and the command
`bank-entry.post-to-account`, which clears an entry against one or more G/L accounts (with VAT for card purchases) and
has a compensating reversal. Unmatched entries become a period-close warning.

**Status.** Draft by the test author, 2 Dec 2026; open questions carry your choices (the orchestrator decides and logs
them on #194).

**Issues.** #370. Extends `docs/specs/slice-3/bank.md` (amends its "Not in this slice": posting bank fees, interest and
transfers from an entry), `docs/specs/slice-4/period-close.md` ("Unmatched bank entries dated in the period" was a
follow-up) and `docs/specs/slice-3/tax-returns.md` (a new kind of document with tax lines). Builds on the query contract
of `docs/specs/paged-read-models.md`, `docs/specs/slice-4/list-usability.md` and #364's
`docs/specs/list-usability-2.md`, and on #365's navigation sections (`docs/specs/reports-and-navigation-ui.md`:
section `banking`, *Banking and inbox* / *Pank ja sisendkaust*, order 60, with `inbox.items` at `navOrder` 10).

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command or read · **Then** events,
journal lines (debit positive), rows, what the person sees, or a typed error (`code`, field). Amounts in EUR unless
stated. Every command scenario is also simulated: the simulation returns what execute writes, including the number
preview, and writes nothing (design rule 3). Ids start at BW1. "Reads O(page)" is the bound of paged-read-models: a
page of *n* rows takes at most 4 × (*n* + 1) + 20 states. Every new label below is given en / et.

## Givens

The givens of `bank.md` (company "Demo OÜ" with the Estonian pack, bank account **LHV** on 1020, customer C, vendor V
with account A in effect, statement **S1** `LHV-2026-11-001` with L1–L4, people P, Q, R), plus:

- The Estonian pack **version 11** adds the number series **BP** (`BP-`, "bank postings") and nothing else.
  The pack then has 100 steps. `countrypack.apply` counts only the steps that would run (the records the company does
  not have yet), and refuses only when those exceed 99 (`countrypack.too-large`); a new company's missing steps plus the
  apply fit in one plan of 100 (ADR 0027 item 6; the pack tests assert that, not the whole pack's size).
- Accounts of the pack used below: 1350 tax authority prepayment, 2200 payables to employees, 2430 personal income
  tax, 3500 financial income, 4100 other operating expenses, 4500 financial costs; VAT accounts 1310 (deductible),
  2410 (payable), 2411 (self-assessed); control accounts 1200 (receivables) and 2100 (payables).
- Statement **S9** of LHV, id `LHV-2026-11-009`, 1–30 Nov, opening 5000.00, closing 2762.95:

| Line | Booking | Amount | Bank ref | Counterparty | Counterparty IBAN | Remittance text | What it is |
| --- | --- | --- | --- | --- | --- | --- | --- |
| M1 | 15 Nov | −12.40 | `C1` | Bolt Food | — | `Kaardimakse 4417****1234` | card purchase, 24 % VAT included |
| M2 | 25 Nov | −1500.00 | `C2` | Mari Maasikas | `EE471000001020145685` | `Palk november` | salary 1350.00 and an expense refund 150.00 |
| M3 | 28 Nov | −700.00 | `C3` | Maksu- ja Tolliamet | — | `Ettemaks` | tax prepayment |
| M4 | 30 Nov | 0.35 | `C4` | — | — | `Intress` | interest |
| M5 | 20 Nov | −25.00 | `C5` | Antares Cloud Inc | — | `Kaardimakse 4417****1234` | a service bought abroad by card (reverse charge) |

## Model

- **`bank-entry.post-to-account`** (`PostBankEntryToAccount`): `entryId`, `lines` (at least one), optionally one
  party, `customerId` or `vendorId`, and optionally `currency`: the currency the amounts are in, prefilled from the
  entry on the form; when given it must be the entry's currency, else `bank-entry.currency-mismatch` (`currency`); and
  optionally `vendorDocumentNo`: the vendor's receipt or invoice number (trimmed, at most 50 characters, else
  `bank-entry.vendor-document-no-too-long` on `vendorDocumentNo`), kept on the event and its reversal; the VAT return's
  purchase annex lists it as the vendor's document number (BW79c; open question 11, needs Villem). A
  line (`BankEntryPostingLine`) has `account` (a G/L account), `amount`, `description` (at most 200 characters after
  trimming, else `bank-entry.description-too-long` on `lines[i].description`), `taxCategory` and `dimensions`.
  - **Amounts are signed like the entry** (money in positive, money out negative) and the lines' amounts **sum to the
    entry's amount** exactly; a line may go the other way (a refund inside a card statement line). With one line the
    amount may be left out: it is the entry's amount. With several lines every amount is required.
  - **Posting.** One journal entry, numbered from series **BP** (`BP-1`, …; the number is the entry's document number
    and its text), dated the entry's **booking date**: the bank account's G/L account with the entry's amount (text
    `{no}`), then per command line, in order, its account with the line's net amount negated (text: the line's
    `description`, else `{no} {account name}`; the line's dimensions), then per tax category and rate, in order of
    first appearance, the VAT lines (text `{no} {tax category name} {rate}%`, as purchases P23). Zero lines are left
    out. Lines are not grouped (each may carry its own description).
  - **VAT** follows the purchase rules (`docs/specs/slice-2/purchases.md` §4, `docs/specs/vat-from-item.md`): the tax
    engine, direction purchase, the category's rate on the booking date, which is also the tax date; tax per line,
    rounded half away from zero to the currency's decimals, then summed per category and rate.
    - Treatment *normal*: the line's amount **includes** VAT. `tax = round(amount × rate / (100 + rate))` (signed like
      the amount), `net = amount − tax`; the tax goes to the category's deductible account (money out: debit 1310).
    - Treatment *reverse charge*: the amount is the net; `tax = round(|amount| × rate / 100)` is self-assessed: debit
      the deductible account and credit the reverse-charge payable account (as purchases P27); the bank still moves
      only the amount.
    - Any other treatment (exempt, zero-rated, outside scope): no VAT line; the tax line records the base with rate 0.
    - The event's tax lines are in the purchase sense: positive for money out (VAT to deduct), negative for money in
      (a refund reduces it). The VAT return counts them as purchases (section 7).
    - **A money-in line with a tax category is a purchase refund** (a card purchase returned, a supplier's refund): it
      reduces deductible VAT (normal: credit 1310) or the self-assessed VAT (reverse charge: credit 1310, debit 2411),
      and the return counts it as a negative purchase. It is never output VAT on a sale: sales go through invoices.
  - **Party.** The party (`customerId` or `vendorId`) says who the money went to or came from. It is kept on the event
    and shown on the entry, but **not put on any journal line**: a party on a line counts in that party's balance
    (`SummarizePartyBalances` sums every line naming it), and a party's balance is its open items' business. Money for a
    party's invoices goes through `payment.record-received` / `payment.record-made` (`bank.md` B30, B31).
    **When a vendor is named**, the event also carries the vendor's VAT treatment, registration number and VAT number
    as they are at posting (a party snapshot, as purchase invoices keep one, `docs/specs/party-snapshot.md`); later
    changes to the vendor do not change a posted entry. The VAT return reads them from the event: its line has that
    party, so an EU vendor's reverse-charged card purchase lands where an EU reverse-charge purchase invoice does (in
    the Estonian return: KMD box 6; never the INF B annex, which lists only normal-VAT purchases from vendors with an
    8-digit Estonian registration code). A domestic vendor's normal-VAT card purchase is in INF B like a purchase
    invoice when the vendor's total passes the threshold (BW79b). Without a vendor (or with a customer) the return line's
    party is null, as for any receipt-less purchase.
  - **Refused accounts.** A G/L account that a customer posting group names as receivables, a vendor posting group as
    payables, or a tax category as one of its VAT accounts (by the setup as it is when the entry posts, as month-end
    G7/G8) → `bank-entry.control-account`; then finance's account rules (unknown, blocked, no direct posting).
    **The entry's own bank account's G/L account** is refused too (`bank-entry.own-bank-account`, `lines[i].account`,
    arg `account`): the line would cancel the bank line and clear the entry without booking anything. The G/L account
    of **another** company bank account is allowed: that is a transfer between own accounts (its other side is cleared
    on that account's statement).
  - **Foreign currency.** An entry of a bank account in another currency posts at the rate of the booking date (as the
    payment commands): the bank line is `round(amount × rate)` with the entry's amount as source amount, every other
    line is converted on its own with its source amount, and the cent difference that rounding leaves goes to the
    contra line with the largest absolute amount in the entry's currency (the first of them on a tie), so the entry
    balances. The tax lines' accounting base is the sum of the converted net lines it covers after that cent, so the VAT
    return's base equals what the G/L holds on the contra accounts (never a separately rounded `base × rate`).
  - **Who.** Persons and agents (scope `payment.post`, like the other `bank-entry.*` commands); not person-only.
  - Event **`bank.entry-posted-to-account`** (`BankEntryPostedToAccount`) on the entry's stream; the entry's status
    becomes **posted** with the posting number.
- **`bank-entry.reverse-posting`** (`ReverseBankEntryPosting`, the compensating command, design rule 4): `entryId`,
  `postingDate` (not before the posting's date). Posts, under the same number, the posting's journal entry with every
  line negated on `postingDate` (tax date `postingDate`); event **`bank.entry-posting-reversed`** with the reversed tax
  lines; the entry is **open** again with its proposal as before. Posting it again draws a new number.
  **For the VAT return a reversal is a tax document of its own** (VAT re-review B1): kind `bank-posting-reversal`, the
  posting's number, counted negative like a credit memo in the boxes, the annexes (its own row, never merged with the
  posting's), the annex threshold (the partner's net counts it negative) and the settlement's rounding allowance (its
  tax lines are tax lines of their own). Before, sharing the posting's identity made a posting reversed in the same
  month a KMD INF B row with its full total and 0.00 VAT, and post, reverse, re-post count 2500.00 for the threshold.
- **`bank-entry.reject-proposal`** (`RejectBankEntryProposal`): `entryId`, optional `reason`. Event
  **`bank.entry-proposal-rejected`** (entry, the rule, the reason); the entry stays open without a proposal. Accepting a
  proposal is running the command it pre-fills (`bank.md` model): the entry record offers it, prefilled.
  *Amended by [bank-entry-rules](bank-entry-rules.md) (#549):* it rejects the entry's **current** proposal (the latest
  of the import's and `bank-entry.propose`'s), and `proposed` below means the current proposal stands. BW32–BW34
  pre-fill from the current proposal; BW24's "its proposal is back exactly as imported" reads "its current proposal is
  back as before the posting". BW48 and the `bank-proposal.list` columns gain `proposedBy`, and the `rule` filter
  gains `custom` and `external`. BW80's command list gains `bank-entry.propose`, and BW81's events gain
  `bank.entry-proposed`.
- **Entry status as lists show it**: `unmatched` (open, no proposal), `proposed` (open with a proposal), `matched`,
  `posted`, `duplicate`, `void`. `BankEntryState` gains `PostingNo` and `ProposalRejected`; `BankEntryStatus` gains
  `Posted`. A matched or posted entry is **cleared**; an entry is cleared at most once at a time.
- **Upload with a preview.** `POST /bank/statements?simulate=true` reads the file as B99 does and **simulates** each
  statement's `bank-statement.import` **on its own**, against the committed state (each its own simulation, as the real
  upload issues one command per statement, so one statement's refusal never hides or changes another's preview; a
  statement that repeats an earlier statement's bank reference in the same file therefore previews that line as not a
  duplicate, while the real upload, importing them in order, marks it duplicate, BW60a): nothing is written, and the response (`simulated: true`) lists per statement the
  errors it would get and, when it would import, a `preview`: dates, currency, balances and every line with its
  booking date, amount, counterparty, reference, remittance text, the entry it duplicates and its proposal (with the
  party's name). The upload page shows the preview; *Import* sends the same file without `simulate` (B99); *Discard*
  sends nothing.
- **Reads.** Five list queries, four record reads and their grid, form and page views, in the navigation section
  `banking` (section 8). Bank account balances: the statement balance is the closing balance of the account's latest
  statement that is not void (by `toDate`, then import order); the ledger balance is the G/L account's balance on that
  statement's `toDate` (on every date when there is no statement); the difference is statement − ledger, only for an
  account in the base currency. The record entity is `company-bank-account`: `bank-account` is already the payments
  module's lookup of bank and cash G/L accounts (the `bankAccount` of `payment.record-*`, ids are account numbers).
- **Amount ranges (query contract).** `[RangeFilter]` may also mark a `decimal` member: `?{field}From=` and
  `?{field}To=` with invariant decimal text (`-12.40`), both inclusive; carried in `QueryRequest.AmountRanges` as
  `QueryAmountRange(From, To)`; a malformed value is 400 `query.invalid-filter` on the parameter. The UI metadata lists
  it in `ranges` like a date range; the filter bar shows two number boxes *From* / *Alates* and *To* / *Kuni*.
- **Downloads on records (UI metadata).** `RecordReadDefinition.Downloads`: `RecordDownload(id, route, labels,
  unlessField, unlessEquals)`, where `route` has `{id}` for the record's id (URL-encoded); the record view shows a
  button that GETs the route with the token and company and saves the file under the server's file name; hidden while
  the record's `unlessField` equals `unlessEquals`. UI metadata: `records[].downloads: [{ id, route, label: { en, et },
  hideWhen?: { field, equals } }]`.
- **Web app.** The upload page is `/bank/statements/upload` (`BankStatementUploadPage`), reached from the page view
  `bank.statement-upload` (#365's `kind: "page"`); it talks to `BankClient.uploadBankStatement(file, fileName, companyId,
  { simulate })` (multipart, no hand-written `Content-Type`, decimals kept exact; a 4xx rejects with
  `StatementUploadError` carrying the typed errors). The record view's downloads use `DownloadClient.download(path,
  companyId)`, which names the file from `Content-Disposition` (`filename*` preferred). `HttpApiClient` implements both.
- **Personal data (#51).** Counterparty names and IBANs of bank entries stay `[UnattributedPersonalData]` (listed, not
  sealed: personal-data decision 6). No list-index partition or sort key holds them or any four-character piece of
  them: lists filter by bank account, statement, status and dates, sort by dates and amounts, and **search** them only
  by a filtering scan (LU14), which reads states, never keys. The counterparty IBAN gains `[UnattributedPersonalData]`
  on `BankStatementLine` and `BankEntryImported`. Ledger lines never carry them (the posting texts are the number, the
  person's description and the account and tax category names).

## 1. Posting an entry to an account

| # | Given | When | Then |
| --- | --- | --- | --- |
| BW1 | A company on Estonian pack version 10 | `countrypack.apply` (version 11) | The number series BP (`BP-`) exists; `EstonianSetup.Version` is 11; nothing else changes |
| BW2 | S1 imported (L4 −2.50 on 30 Nov, open, no proposal) | P runs `bank-entry.post-to-account` L4, lines [{ account 4500 }] | BP-1 drawn; `bank.entry-posted-to-account` (L4, `BP-1`, 30 Nov, LHV, G/L 1020, −2.50 EUR, rate 1, no party, lines [4500 −2.50, net −2.50, no tax], no tax lines); one journal entry BP-1 dated 30 Nov, text `BP-1`: 1020 −2.50 `BP-1`; 4500 +2.50 `BP-1 Finantskulud`. L4 `posted` with `BP-1` |
| BW3 | S9 imported | `post-to-account` M1, lines [{ 4100, STANDARD, description "Lõuna kliendiga" }] | BP-1: 1020 −12.40 `BP-1`; 4100 +10.00 `Lõuna kliendiga`; 1310 +2.40 `BP-1 Standardmäär 24%` with tax date 15 Nov. The event's tax line: STANDARD, normal, 24, tax date 15 Nov, base 10.00, tax 2.40 (and the same in the accounting currency), deductible 1310 |
| BW4 | S9; a statement with lines −10.00 and −0.01 | M1 split as −3.33, −3.33, −5.74, all to 4100 at STANDARD; −10.00 as one line at STANDARD; −0.01 likewise | VAT per line, rounded, then summed: 0.64 + 0.64 + 1.11 (3.33 × 24 / 124 = 0.6445; 5.74 → 1.1110) = one 1310 line of +2.39, contra lines +2.69, +2.69, +4.63 (not 2.40 as one line would give); balanced. −10.00: VAT 1.94 (1.9355), net 8.06. −0.01: VAT 0.00, no 1310 line; its tax line records base 0.01, tax 0.00 |
| BW5 | S9 | `post-to-account` M5, lines [{ 4100, RC-PURCHASE }] | 1020 −25.00; 4100 +25.00 `BP-1 Mitmesugused tegevuskulud`; 1310 +6.00 and 2411 −6.00, both `BP-1 Pöördmaksustatav ost (teenused välismaalt) 24%`, tax date 20 Nov; tax line RC-PURCHASE, reverse charge, 24, base 25.00, tax 6.00, deductible 1310, self-assessed 2411 |
| BW6 | S9 | M2 split: [{ 2200, −1350.00, "Palk november" }, { 4100, −150.00, "Kulude hüvitis" }] | 1020 −1500.00; 2200 +1350.00 `Palk november`; 4100 +150.00 `Kulude hüvitis` |
| BW7 | S9 | M2 split −1350.00 and −100.00; one line of −1400.00; two lines where the second has no amount; a line of 0.00 or −10.001; no lines | `bank-entry.split-unbalanced` (`lines`, args `expected` −1500.00, `actual` −1450.00); the same for −1400.00; `bank-entry.line-amount-required` (`lines[1].amount`); `bank-entry.line-amount-invalid` (`lines[i].amount`); `bank-entry.no-lines` (`lines`). Nothing written, no number drawn |
| BW8 | A statement line of −80.00 (a card statement: a purchase of 100.00 and a refund of 20.00) | Lines [{ 4100, −100.00 }, { 4100, 20.00 }] | 1020 −80.00; 4100 +100.00; 4100 −20.00 (the lines stay apart) |
| BW9 | S9 | M3 to 1350; M4 to 3500 | M3: 1020 −700.00, 1350 +700.00. M4: 1020 +0.35, 3500 −0.35 |
| BW10 | S9 | A line on 1200; on 2100; on 2410, 1310 or 2411; after a customer posting group EXPORT2 with receivables 1300 is created, on 1300 | `bank-entry.control-account` (`lines[0].account`, args `account`); for 1200 suggesting `payment.record-received`, for 2100 `payment.record-made`; for a VAT account no suggestion (use `taxCategory`). The setup decides, not the direct-posting flag (as G8). **Amended (#401):** the suggestion follows the entry's sign: money in on receivables `payment.record-received`, money out on receivables `payment.record-customer-refund`, money in on payables `payment.record-vendor-refund`, money out on payables `payment.record-made` (`docs/specs/refunds.md` RF48) |
| BW10a | S9; a second company bank account SEB on G/L 1021 | M3 posted to 1020 (LHV's own G/L); M3 posted to 1021 | `bank-entry.own-bank-account` (`lines[0].account`, args `account` 1020); nothing written, no number. To 1021: BP-1, 1020 −700.00 and 1021 +700.00 (a transfer to SEB, allowed) |
| BW11 | S9 | A line on 1999 (unknown); on a blocked account; on an account without direct posting that no setup names | `account.not-found` / `account.blocked` / `account.no-direct-posting` on `lines[0].account` |
| BW12 | S9 | `taxCategory` NOPE; a dimension DEPT=NOPE; DEPT=SALES | `tax.category-not-found` (`lines[0].taxCategory`); `dimension.value-not-found` (`lines[0].dimensions[0]`); with SALES the contra line carries the dimension (global 1 SALES and its set id), the bank and VAT lines none |
| BW13 | S9 | `vendorId` V; `customerId` C; both; an unknown vendor | The event names party `vendor:{V}` / `customer:{C}`; **no journal line names a party**, and V's and C's balances do not change; both → `bank-entry.one-party` (`customerId`); unknown → `vendor.not-found` (`vendorId`) |
| BW14 | L1 matched (B30); L4 posted (BW2); S2's duplicate entry (B15); S1 voided (B20); an unknown id | `post-to-account` each | `bank-entry.not-open` (`entryId`) for matched, posted, duplicate and void; `bank-entry.not-found` (`entryId`) |
| BW15 | L4 posted | `payment.record-made` 2.50 on 30 Nov with `bankEntryId` L4; `bank-entry.match-payment` L4 ↔ a PM of 2.50 on 30 Nov | `bank-entry.not-open` (`bankEntryId`); `bank-entry.not-open` (`entryId`): a posted entry is cleared |
| BW16 | November closed | `post-to-account` L4 | `period.closed`; L4 stays open; no number drawn |
| BW17 | LHV blocked after S1 was imported | `post-to-account` L4 | `bank-account.blocked` (`entryId`) |
| BW18 | BW2 committed with id X | The same command again (id X) | A duplicate: one BP-1, one journal entry, one event |
| BW19 | Bank account USD1 (USD, G/L 1021), USD at 0.92 from 1 Nov; its statement line −100.01 USD on 20 Nov | Lines [{ 4100, −33.33 }, { 4100, −33.34 }, { 4100, −33.34 }] | 1021 −92.01 (source −100.01 USD); 4100 +30.66 (33.33), +30.68 (33.34, the first largest line takes the cent), +30.67 (33.34); source amounts in USD; balanced. One line of −100.01: 1021 −92.01, 4100 +92.01 |

## 2. Reversing a posting

| # | Given | When | Then |
| --- | --- | --- | --- |
| BW20 | L4 posted as BP-1 (BW2) | `bank-entry.reverse-posting` L4 on 30 Nov | `bank.entry-posting-reversed` (L4, `BP-1`, 30 Nov, no tax lines); a second journal entry BP-1 dated 30 Nov: 1020 +2.50, 4500 −2.50; L4 `unmatched` again with no posting number; no number drawn |
| BW21 | M1 posted with VAT (BW3) and November closed | Reverse on 30 Nov; on 1 Dec | `period.closed`; on 1 Dec accepted: 1020 +12.40, 4100 −10.00, 1310 −2.40 with tax date 1 Dec; the event's tax lines are BW3's with tax date 1 Dec |
| BW22 | — | Reverse an entry that is not posted (open, matched); a date before the posting's; twice | `bank-entry.not-posted` (`entryId`); `bank-entry.reversal-before-posting` (`postingDate`); the second → `bank-entry.not-posted` |
| BW23 | BW20 | `post-to-account` L4 again, to 4100 | BP-2: a new number; L4 `posted` with BP-2 |
| BW24 | L1 with its proposal (B11); posted to 3100 and reversed | Read L1 | Its proposal is back exactly as imported (`proposed`): a reversal restores the entry |
| BW25 | S1 with L4 posted | `bank-statement.void` S1 | `bank-statement.has-matched-entries` (`statementId`) suggesting `bank-entry.reverse-posting`: a posted entry blocks the void like a matched one (B21) |

## 3. Proposals: accept and reject

| # | Given | When | Then |
| --- | --- | --- | --- |
| BW30 | B10 (L1 proposed: SI-1 by `reference`) | `bank-entry.reject-proposal` L1, reason "not this invoice" | `bank.entry-proposal-rejected` (L1, rule `reference`, reason); L1 `unmatched`, no proposal on its record; it is no longer in `bank-proposal.list` |
| BW31 | — | Reject on L4 (no proposal); on a matched or posted entry; on an unknown entry | `bank-entry.no-proposal` (`entryId`); `bank-entry.not-open` (`entryId`); `bank-entry.not-found` (`entryId`) |
| BW32 | B10 | Read the record of L1, L3 and L4 | L1 offers *Accept proposal* / *Kinnita ettepanek* = `payment.record-received` prefilled `customerId` C (`{ id, label: "Acme OÜ" }`), `postingDate` 10 Nov, `bankAccount` 1020, `amount` 434.00, `currency` EUR, `reference` `13`, `applications` [SI-1 434.00], `bankEntryId` L1; and *Reject proposal* / *Lükka ettepanek tagasi*. L3 offers *Accept proposal* = `bank-entry.match-payment` { `entryId` L3, `paymentNo` PM-1 }. L4 offers neither, but *Post to account* / *Kirjenda kontole* (`bank-entry.post-to-account` { `entryId` L4 }) |
| BW33 | B28 (a `vendor-iban` proposal) | Read the entry | *Accept proposal* = `payment.record-made` prefilled `vendorId` V, `amount` 1000.00 (positive), `applications` [PI-1 1000.00], `bankEntryId` |
| BW34 | Entries of each status | Read their records' actions (eight in all) | `unmatched`: post to account. `proposed`: accept, reject, post to account. `matched`: `bank-entry.unmatch`. `posted`: `bank-entry.reverse-posting` prefilled { `entryId`, `postingDate` = the booking date }. `duplicate`, `void`: none. **Amended (#401):** `unmatched` and `proposed` entries also offer *Record refund from vendor* (money in) or *Record refund to customer* (money out), by `refundKind`; ten actions in all (`docs/specs/refunds.md` RF52) |

## 4. Lists and records

Every list reads O(page) for its default order, one status and one bank account (they are partitions); a search or an
amount range is a filtering scan (LU14). Newest first means booking date (entries), `toDate` (statements) or execution
date (files) descending, then statement and line (entries) or id, descending.

| Query (entity) | Columns | `search` | `sortable` (default) | `filters` | `ranges` |
| --- | --- | --- | --- | --- | --- |
| `bank-account.list` (`company-bank-account`) | code, name, iban, currency, glAccount, statementDate, statementBalance, ledgerBalance, difference, unclearedEntries, blocked | code, name, iban | code (asc), name | blocked\* | — |
| `bank-statement.list` (`bank-statement`) | bankAccount, statementId, fromDate, toDate, currency, openingBalance, closingBalance, lineCount, unclearedEntries, status | statementId | toDate (desc) | bankAccount, status\* | toDate\* |
| `bank-entry.list` (`bank-entry`) | bookingDate, bankAccount, statement, line, amount, currency, counterpartyName, reference, remittanceText, bankReference, status, clearedBy | counterpartyName, reference, remittanceText, bankReference | bookingDate (desc), amount | bankAccount, statement, status\* | bookingDate\*, amount\* |
| `bank-proposal.list` (`bank-entry`) | bookingDate, bankAccount, amount, currency, counterpartyName, rule, kind, partyName, paymentNo, applications | counterpartyName | bookingDate (desc) | bankAccount, rule\* | bookingDate\* |
| `payment-file.list` (`payment-file`) | messageId, bankAccount, executionDate, currency, transactionCount, controlSum, status, version | messageId | executionDate (desc) | bankAccount, status\* | executionDate\* |

\* shown in the filter bar (#364 open question 1; a yes/no filter is shown too, list-usability-2 LV50, so `blocked` is starred); the others are taken on REST and MCP and by the records' related
lists. Option labels: entry status `unmatched` *Unmatched* / *Sobitamata*, `proposed` *Proposed* / *Ettepanekuga*,
`matched` *Matched* / *Sobitatud*, `posted` *Posted to account* / *Kirjendatud kontole*, `duplicate` *Duplicate* /
*Topelt*, `void` *Void* / *Tühistatud*; statement status `imported` *Imported* / *Imporditud*, `void` *Void* /
*Tühistatud*; file status `created` *Created* / *Loodud*, `sent` *Sent* / *Saadetud*, `cancelled` *Cancelled* /
*Tühistatud*; rule `reference` *Reference* / *Viitenumber*, `remittance-reference` *Reference in the description* /
*Viitenumber selgituses*, `end-to-end-id` *End-to-end id* / *Maksja viide*, `vendor-iban` *Vendor IBAN* / *Tarnija
IBAN*; kind `record-received` *Record payment received* / *Registreeri laekumine*, `record-made` *Record payment made* /
*Registreeri tasumine*, `link-payment` *Link to payment* / *Seo maksega*.

| # | Given | When | Then |
| --- | --- | --- | --- |
| BW40 | B10 + B30 (L1 matched to PR-1) and BW2 (L4 posted as BP-1) | `bank-entry.list` | L4 (30 Nov, −2.50, `posted`, clearedBy `BP-1`), L3 (20 Nov, −1000.00, `proposed`), L2 (12 Nov, 124.00, `proposed`), L1 (10 Nov, 434.00, `matched`, clearedBy `PR-1`); statement `LHV:LHV-2026-11-001`; counterparty names and references as imported |
| BW41 | BW40 | `status=matched`; `status=posted`; `status=proposed`; `status=unmatched`; `status=paid` | L1; L4; L3, L2; none; 400 `query.invalid-filter` (`status`) |
| BW42 | BW40 plus S9 | `bookingDateFrom=2026-11-12&bookingDateTo=2026-11-20`; `amountFrom=-100&amountTo=0`; `amountFrom=abc`; `q=acme`; `q=teenustasu`; `sort=amount`; `bankAccount=LHV&statement=LHV:LHV-2026-11-009` | M5, L3, M1, L2 (equal dates by statement, then line, descending); L4, M5, M1; 400 `query.invalid-filter` (`amountFrom`); L2, L1; L4; M2, L3, M3, M5, M1, L4, M4, L2, L1 (ties by statement and line); M4, M3, M2, M5, M1 |
| BW43 | 20 000 entries of one bank account on 40 dates, 3 of them `posted` | First page of 100; `status=posted`; `bankAccount=LHV` | Each reads O(page) |
| BW44 | BW40 | `bank-proposal.list` | L3 (rule `end-to-end-id`, kind `link-payment`, paymentNo PM-1), L2 (`remittance-reference`, `record-received`, party *Acme OÜ*, applications `SI-2 124.00`); after BW30-style rejection of L2 only L3 |
| BW45 | S1 imported, S2 imported then voided | `bank-statement.list`; `status=void` | S2 (void), S1 (imported, 4 lines, uncleared 4) by `toDate` desc then id; S2 |
| BW46 | LHV with S1 (closing 555.50) and PM-1 (−1000.00 on 1020 on 20 Nov); B30 (+434.00) | `bank-account.list` | LHV: statement date 30 Nov, statement balance 555.50, ledger balance −566.00 (1020 on 30 Nov), difference 1121.50, uncleared 3; a second bank account with no statement: no statement date or balance, its ledger balance, no difference |
| BW47 | Files F1 (created), F2 (sent), F3 (cancelled) | `payment-file.list`; `status=sent` | Newest execution date first; F2 |
| BW48 | B10 | Record `bank-entry` L1 (by its id) | Title `LHV LHV-2026-11-001 / 1`; the entry's fields; status `proposed`; proposal kind, rule, party (*Acme OÜ*), applications; `clearedBy` none; history; after B30 status `matched`, `payment` `PR-1` (a reference to the open item record); after BW2 for L4 status `posted`, `postingNo` BP-1, and the journal of BP-1 (`journal`, number field `postingNo`) |
| BW49 | S1 | Record `bank-statement` `LHV:LHV-2026-11-001` | Its balances, totals, line count, hash, status `imported`; related list *Entries* / *Kanded* = `bank-entry.list` filter `statement`; action `bank-statement.void` prefilled `bankAccount`, `statementId` while `imported`. `LHV:nope` → 404 |
| BW50 | LHV | Record `company-bank-account` `LHV` | Its fields and balances (as BW46); related lists `statements` *Statements* / *Väljavõtted* (`bank-statement.list`, filter `bankAccount`) and `entries` *Entries* / *Kanded* (`bank-entry.list`, filter `bankAccount`). `NOPE` → 404 |
| BW51 | F (B50) | Record `payment-file` F | Message id, bank account, debtor, execution date, currency, transaction count, control sum, status, version and the lines (payment, vendor, IBAN, BIC, amount, reference or remittance); actions mark sent, cancel, regenerate while `created`; download *Download pain.001* / *Laadi alla pain.001* = `GET /bank/payment-files/{id}`, hidden when `status` is `cancelled` |
| BW52 | Another company's entries, statements and files | Any bank list or record | Never shown; the record is 404 |
| BW53 | *Bank entries* with the view's filters status, booking date and amount | Type −100 in *Amount* › *From* and 0 in *To*; in Estonian −12,40 in *Summa* › *Alates*; open `/views/bank-entry.list?amountFrom=-10&amountTo=abc` | `amountFrom=-100`, then `amountFrom=-100&amountTo=0` (number boxes, not dates); `amountFrom=-12.40` (invariant text whatever the language); the first request carries `amountFrom=-10` only (a value that is no number is dropped, LU60) and *From* shows −10 |

## 5. Personal data (#51)

| # | Given | When | Then |
| --- | --- | --- | --- |
| BW55 | S9 (counterparties "Mari Maasikas" with IBAN `EE471000001020145685`, "Bolt Food") imported, M2 posted | Every list index entry the bank lists read (in memory: every partition, sort key and prefix a page of each bank list and search asks for; on PostgreSQL: `list_index_entry` rows of the bank's categories) | No partition, sort key or prefix contains a four-character piece of a counterparty name or IBAN, in any case; the bank lists have entries at all (the check is not vacuous) |
| BW56 | BW55 | `bank-entry.list?q=maasikas` | M2: search works by a filtering scan without a key |
| BW57 | BW55 | The journal | No line text or entry text contains a counterparty name or IBAN |
| BW58 | — | The inventory | `BankStatementLine.CounterpartyIban` and `BankEntryImported.CounterpartyIban` are `[UnattributedPersonalData]` like the names |

## 6. The upload page

| # | Given | When | Then |
| --- | --- | --- | --- |
| BW60 | LHV; the camt.053 of B99 (LHV-UP-1 with one line −2.50 `F1`, and a statement of an unknown IBAN) | `POST /bank/statements?simulate=true` (multipart `file`) | 200 `{ contentHash, format: "camt.053", simulated: true, statements }`; LHV-UP-1: `bankAccount` LHV, `committed` false, no errors, `preview` { fromDate, toDate 2026-11-05, currency EUR, openingBalance 100.00, closingBalance 97.50, lines [ { line 1, bookingDate 2026-11-05, amount -2.50, bankReference F1, proposal null } ] }; the other: `bank-account.not-found` (`iban`), no preview. **Nothing is written**: no event, no audit, no statement |
| BW60a | A file with LHV-SIM-1 (line −2.50, bank reference S1), LHV-SIM-2 (does not balance) and LHV-SIM-3 (line −2.50, bank reference S1 again) | `POST /bank/statements?simulate=true` | SIM-1 previewed; SIM-2 `bank-statement.unbalanced`, no preview; SIM-3 previewed with its line **not** a duplicate (each statement simulated on its own against the committed state); nothing written in any table and no file in the blob store (the host registers one) |
| BW61 | BW60 | The same upload without `simulate` | As B99: LHV-UP-1 imported (`simulated` false or absent, no `preview`) |
| BW62 | S1's file already imported | `?simulate=true` | LHV's statement: `bank-statement.duplicate` (`statementId`), no preview |
| BW63 | — | Upload a file that is not camt.053 with `simulate=true`; upload with `simulate=yes` | 400 `bank-file.unreadable`; 400 `bank-file.invalid-parameter` (field `simulate`): only `true` and `false` (or none) are taken, so a typo never imports |
| BW64 | The upload page (`/bank/statements/upload`, *Upload bank statement* / *Laadi üles pangaväljavõte*) | P picks the file (*Statement file (camt.053)* / *Väljavõtte fail (camt.053)*) | One request `POST /bank/statements?simulate=true` with the file in field `file`, the token and `X-Company-Id`; the page shows per statement a region named `{bankAccount} {statementId}` (`{iban} {statementId}` when no bank account has the IBAN) with period, opening and closing balance, a table of lines (date, amount, counterparty, description, proposal) and its errors in the UI language. Nothing else is sent |
| BW65 | BW64 shows a statement that would import | *Import* / *Impordi* | One `POST /bank/statements` (no `simulate`) with the same file; per statement *Imported* / *Imporditud* with a link to `/records/bank-statement/{bankAccount}%3A{statementId}` (the id URL-encoded; a plain click opens the record in the app), or its errors |
| BW66 | BW64 | *Discard* / *Loobu* | No request; the page is empty again |
| BW67 | No statement of the file would import | Read the page | *Import* is disabled; the errors say why |
| BW68 | The server answers 400 `bank-file.unreadable` | Pick the file | The error's text is shown; no preview; *Import* absent |
| BW69 | — | Amounts on the page | Exact decimals as the server sent them (`-2.50`, `97.50`), never rounded by the browser |

## 7. Period close and the VAT return

| # | Given | When | Then |
| --- | --- | --- | --- |
| BW70 | S1 imported, nothing cleared | Simulate `period.close` November | Closes with the **warning** `bank-entry.not-cleared` (field `start`, subject `LHV`, args `bankAccount` LHV, `count` 4, `firstDate` 2026-11-10; suggestion `bank-entry.post-to-account`): one warning per bank account |
| BW71 | S1 with L1 matched (B30), L3 linked (B34), L4 posted (BW2), L2 open | `period.close` November | One warning, `count` 1, `firstDate` 2026-11-12 |
| BW72 | Every entry cleared; or the only open entries are duplicate or void; or they are dated in December | `period.close` November | No bank warning (warnings null when nothing else warns) |
| BW73 | Open entries of LHV and of a second account SEB | `period.close` November | Two warnings, subjects `LHV` and `SEB`, in that order |
| BW75 | BW3 (M1 with STANDARD) | `TaxReturnLines.From` of the event | One return line: kind `bank-posting`, document BP-1, document date 15 Nov, no party document number, direction purchase, tax date 15 Nov, STANDARD, normal, 24, base 10.00, tax 2.40, document net 10.00, total 12.40, party null. `TaxReturnLines.Booked`: 1310 +2.40 |
| BW76 | BW21 (reversed on 1 Dec) | `TaxReturnLines.From` of the reversal; `DocumentOf`; `Booked` | The same line negative (base −10.00, tax −2.40) with tax date 1 Dec, as document **`bank-posting-reversal` BP-1** (its own kind, the posting's number); booked 1310 −2.40 under that kind |
| BW76a | V's card purchase of 1550.00 (STANDARD, `vendorDocumentNo` K-1) posted 10 Nov and reversed 20 Nov | `vat.file-return` KMD November | Box 5 0.00; INF B has no row (V's net 0.00 is below the threshold) |
| BW76b | The same posted 10 Nov (K-1), reversed 12 Nov, posted again (BP-2, K-2) | File November | Box 5 300.00; INF B rows sum to base 1250.00 and tax 300.00 (V's net: 1250 − 1250 + 1250); BP-2 is its own row (listed K-2, 1250.00 / 300.00); the reversal is a row of its own, negative, as a full credit memo in the same period (tax-returns K53a); never a row with a total and 0.00 VAT |
| BW76c | The same with 775.00 (net 625.00) | File November | Box 5 150.00; INF B no row: V's net is 625.00 (counted as before the fix, 1250.00, V would pass the threshold) |
| BW76d | BW76a's posting in November, November filed; reversed 5 Dec | File December | Box 5 −300.00; INF B rows (date, net, total, base, tax) as for V's purchase invoice of 1 × 1250.00 STANDARD in November credited in full on 5 Dec; their kind `bank-posting-reversal` |
| BW76e | A bank account in XTS (3.00 EUR); BP-1 10.00 XTS at RC-PURCHASE posted 10 Nov and reversed 20 Nov; two RC-PURCHASE postings of 0.02 XTS (0.0048 → 0.00 tax) | File KMD November | Committed, no `vat.settlement-difference`: box 1 0.12, box 4 0.03, box 5 0.00; the remainder 0.03 is within the allowance of 0.04 (the posting and its reversal are two foreign-currency tax lines, 2 × 2 cents); counted as one tax line (0.02) the filing would be refused |
| BW77 | BW5 (RC-PURCHASE) | `From`; `Booked` | Base 25.00, tax 6.00, reverse charge; booked 1310 +6.00 and 2411 −6.00 |
| BW78 | BW2 (no tax category) | `From` | No return lines |
| BW79 | BW5 posted with `vendorId` W (EU vendor, VAT number IE6388047V, registration none), W's VAT number changed afterwards | The event; `From`; the Estonian return of November | The event carries W's treatment (EU), registration number (null) and VAT number IE6388047V as at posting; the return line's party is W with those values, not the changed ones; KMD box 6 holds the 25.00 base; INF B does not list W (it covers only normal-VAT purchases from vendors with an 8-digit Estonian registration code), not even above the threshold (W's 1500.00: box 6 1500.00, INF B empty). BW5 without a vendor: party null |
| BW79b | Domestic vendor V (registration 10000002, VAT number EE100000002); a card purchase of 1550.00 on 15 Nov | `post-to-account` to 4100 at STANDARD with `vendorId` V; the Estonian return of November | 1020 −1550.00, 4100 +1250.00, 1310 +300.00; INF B has the row BP-1 for V with base 1250.00 and tax 300.00 (above the threshold), as a purchase invoice would |
| BW79c | BW79b with `vendorDocumentNo` "  K-1001 "; without one; postings INF B does not list (below the threshold, reverse charge, no vendor) | File KMD November (and simulate it: the preview) | With the number: the row's document is BP-1, its listed number K-1001, no warning. Without: the row lists BP-1 and the preview and the filing both carry the **warning** `vat.bank-posting-without-vendor-document` (args `annex` INF-B, `documentNo` BP-1; en "card purchase BP-1 from V needs the vendor's invoice number for KMD INF"): the return files. Postings the annex does not list never warn (open question 11, needs Villem) |
| BW79a | A money-in line of 12.40 at STANDARD (a card purchase refunded) | Post; `From` | 1020 +12.40, 4100 −10.00, 1310 −2.40; the return line base −10.00, tax −2.40, direction purchase (a refund reduces deductible VAT, never output VAT) |

## 8. Surfaces

| # | Given | When | Then |
| --- | --- | --- | --- |
| BW80 | The shipped distribution | Build | The bank module handles exactly B97's commands plus `bank-entry.post-to-account`, `bank-entry.reverse-posting` and `bank-entry.reject-proposal`, each labelled en and et with every field and nested line field (*Post bank entry to account* / *Kirjenda pangakanne kontole*, *Reverse bank entry posting* / *Tühista pangakande kirjendus*, *Reject match proposal* / *Lükka sobitamise ettepanek tagasi*); in REST, MCP (`bank_entry_post_to_account`, …) and UI metadata; scope `payment.post`; not step-up, not internal. `lines[].account` is a picker of posting accounts, `lines[].taxCategory` of tax categories, `vendorId` of vendors, `customerId` of customers; `lines[].amount` is money in the entry's currency |
| BW81 | — | The new events | `bank.entry-posted-to-account` (*Pangakanne kirjendatud kontole*), `bank.entry-posting-reversed` (*Pangakande kirjendus tühistatud*), `bank.entry-proposal-rejected` (*Sobitamise ettepanek tagasi lükatud*) |
| BW82 | `GET /views` | Read the bank views | Grid views `bank-account.list` (*Bank accounts* / *Pangakontod*, `navOrder` 20), `bank-entry.list` (*Bank entries* / *Pangakanded*, 30), `bank-entry.proposals` over `bank-proposal.list` (*Match proposals* / *Sobitamise ettepanekud*, 40), `bank-statement.list` (*Bank statements* / *Pangaväljavõtted*, 50), page view `bank.statement-upload` (page `bank-statement-upload`, *Upload bank statement* / *Laadi üles pangaväljavõte*, 60), `payment-file.list` (*Payment files* / *Maksefailid*, 70), all in section `banking` (*Banking and inbox* / *Pank ja sisendkaust*, order 60); the form view `bank-entry.post-to-account` (preview journal lines). Each grid's `filters` are its starred filters and ranges above, in the table's order (`bank-account.list`: `blocked`; LV50: a yes/no filter is in the bar) |
| BW83 | The dev accountant (Bookkeeping) | Run the three new commands | Allowed: `bank-entry.*` already covers them (IC11 unchanged) |
| BW84 | The checked-in `contracts/` | Regenerate | Up to date (CI) |

## Invariants (property-tested)

- **An entry is cleared at most once.** Over random sequences of payments recorded with `bankEntryId`, links,
  unmatches, postings to accounts (random splits, VAT categories, dimensions), reversals and rejections, in memory and
  racing on PostgreSQL: at any time an entry is matched to one payment, or posted under one number, or neither; never
  both; walking the log, every clearing of an entry is undone before the next.
- **Post then reverse restores.** For any posting followed by its reversal, the entry's state (status, proposal) is what
  it was, and every account's balance (and the VAT on 1310 and 2411) is what it was.
- **Reconciled bank.** For statements imported in order starting from the G/L balance (opening of the first = the bank
  G/L balance before it), once every entry is cleared (payments, links or postings, with reversals and re-postings on
  the way), the bank account's G/L balance equals the last statement's closing balance.
- Every journal entry balances; simulate equals execute and writes nothing; replay rebuilds identical state; every retry
  of a committed command (same id) is a duplicate; a refused command draws no number.
- No bank list index entry holds a counterparty name or IBAN (BW55).

## Not in this change

- **Posting rules for recurring entries** ("LHV service fee → 4500"). A rule needs to recognise the entry by typed
  fields only (design rule 7; `bank.md` §3: payer names and texts decide nothing). A fee line has no counterparty IBAN
  and no reference, so only its remittance text (untrusted, and writable by any payer) or the bank transaction code
  (`BkTxCd`, which `Camt053Format` does not read yet) could identify it. Follow-up: read `BkTxCd` into a typed field
  of `BankStatementLine`, then posting rules as a versioned record keyed by bank account, direction and transaction
  code or counterparty IBAN, proposing `bank-entry.post-to-account` (a new proposal kind) — never posting by themselves.
- Transfers between own bank accounts as one command (each side posts to the other's G/L account or a transfer
  account today), batch posting of many entries in one command, and a reconciliation report (statement vs ledger by
  date beyond the bank account list's balances).
- The "ever named" control accounts of month-end G19 (the ledger module's index): the bank checks the current setup.
- Editing or importing statements by hand in the web app (the upload and the typed command are the ways in), and a
  pending-import screen for statements that came through the inbox (the `bank-import-proposal` record exists, IN80).
- Filters on a bank account picker in the filter bar (by account through the bank account record's related lists).

## Open questions (with the test author's choices)

1. **Upload preview by simulation, not an import proposal.** The inbox's `bank-import.propose` needs an inbox item and
   runs asynchronously (IN70, IN92); the existing route imports at once (B99). Chosen: `POST /bank/statements?simulate=true`
   runs the same imports as a simulation (design rule 3: the preview is the simulation), and *Import* sends the file
   again. Alternatives: upload through `POST /files` and poll the `bank-import-proposal` record (asynchronous, needs the
   inbox module); or a new synchronous route that stores the file and proposes.
2. **Signed line amounts that sum to the entry.** Chosen over positive amounts in the entry's direction: one rule
   (Σ lines = entry), a refund inside a split is just a line of the other sign, and the single-line form needs no amount.
3. **Document number from a new series BP** (pack version 11), like PR, PM and GJ, rather than the statement reference:
   the G/L detail and explain show a short number, and the reversal reuses it.
4. **Party not on the journal lines** (see Model), kept on the event and the entry. A named vendor's VAT treatment,
   registration number and VAT number are kept on the event as at posting and the VAT return uses them (BW79: EU
   reverse charge to KMD box 6, never INF B; BW79b: a domestic vendor's normal-VAT purchase in INF B above the
   threshold); without a vendor the return's party is null. Alternative:
   a party only on lines of non-control accounts with party balances limited to control accounts (a kernel change of
   `SummarizePartyBalances`).
5. **VAT on card purchases**: amount includes VAT for normal categories, reverse charge self-assessed on top, tax date =
   booking date; per-line rounding as purchases; the VAT return counts bank postings as purchase documents of kind
   `bank-posting`, with the named vendor's snapshot as party (open question 4), else none; money-in lines with a tax
   category are refunds of purchases. The tax returns module learns the bank's events
   (a project reference to `NewDay.Modules.Banking`; no cycle).
6. **Amount range on the signed amount**: `amountFrom=-100&amountTo=0` finds money out up to 100.00. A kernel extension
   of `[RangeFilter]` to `decimal` (coordinate with #364, which lists amount filters as not in its change).
7. **One close warning per bank account** with a count, not one per entry: a month of 200 card lines would otherwise
   bury the other warnings.
8. **Downloads as record metadata** (`RecordDownload`), not a web special case for payment files.
9. **The entry record's accept actions prefill from the proposal**; prefilled `applications` use the record's lines
   prefill (quote → invoice, T40). No `bank-entry.accept-proposal` command: accepting is the payment command itself.
10. **Process.** `BankSurfaceTests.B97_the_bank_module_handles_exactly_the_commands_of_the_spec` and
    `BankCommandScopeTests` (13 → 16 commands) are approved tests that change with this spec; the PR needs
    `villem-approved` (it is under `docs/specs/` anyway). `bank-entry.not-open`'s text becomes "already matched or
    posted, a duplicate or void".
11. **Vendor's document number in KMD INF B (needs Villem; legal).** INF B listed our own BP-1 as the seller's invoice
    number, which never matches the seller's INF A. Proposal built while Villem confirms (orchestrator, VAT re-review
    M1): `bank-entry.post-to-account` takes an optional `vendorDocumentNo` (at most 50 characters) and INF B lists it;
    a posting INF B lists without one is listed under BP-n and the return (and its preview) warns
    (`vat.bank-posting-without-vendor-document`). Questions for Villem: is a warning enough, or must the posting be
    refused without the number when the vendor's month passes the threshold; is the booking date the right
    `invoiceDate` for a card receipt. Labelled `needs-villem`.
