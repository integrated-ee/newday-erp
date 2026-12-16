# Slice 3 — bank: bank accounts, statements, matching, payment files and four-eyes bank account changes

**Goal.** A company keeps its bank accounts, imports the bank's ISO 20022 camt.053 statement files, gets
deterministic proposals that match statement lines to open invoices and recorded payments, and pays its
vendors with pain.001 payment files that can only ever name a vendor bank account two people confirmed after
calling the vendor back on a number already on file.

**Status.** Draft by the bank test author, 30 Nov 2026 (Slice 3 brief). Agents build from it; Villem reviews
afterwards.

**Issues.** #68 (bank accounts, camt.053 import, reconciliation commands, pain.001 export); #215 (vendor bank
account changes: two people, callback, recent sign-in, plus the #223 review hardening). #194 items 31 and 47:
the full #215 control is a must-have before payment files ship, so both issues ship together.

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command · **Then** events, journal
lines (debit positive) or a typed error (`code`, field). Amounts in EUR unless stated. Every command scenario is
also simulated: the simulation returns what execute writes and writes nothing (design rule 3).

## Model

- **Module.** `NewDay.Modules.Banking` (module `bank`, core, country-neutral). It builds on finance (accounts,
  currencies, the company), payments (open items, payment references, the payment commands) and purchasing
  (vendors and their confirmed bank accounts). Payments, sales and purchasing do not know it. The design doc names
  "Payments" as the owner of bank files; bank is its own module beside payments for the same reason payments is
  beside sales (open question 1).
- **Formats are pluggable; ISO 20022 is EU-wide.** The bank module declares two format interfaces,
  `IBankStatementFormat` (file bytes → typed statements) and `IPaymentFileFormat` (typed payment file → bytes).
  `Localization.EU` ships `Camt053Format` (camt.053.001.02 and .001.08) and `Pain001Format`
  (pain.001.001.09). The core never names a format, bank or country.
- **Untrusted input stays out of decisions (design rule 7).** A statement file is read by a format into typed
  fields only: IBAN, dates, signed amounts, currency, the bank's entry reference, the end-to-end id, the
  counterparty IBAN, the structured creditor reference and the unstructured remittance text. Matching uses the
  typed fields by fixed rules. The remittance text is used for one thing only: tokens in it that pass the check
  digits of the company's reference scheme (or RF) are looked up as references. The counterparty name and the
  remittance text are shown to people, never to agents (as #194 item 3 does for provenance labels).
- **File drop, local first.** A person uploads the file (`POST /bank/statements`, multipart field `file`, company in `X-Company-Id`) or a
  service sends the typed `bank-statement.import`. The host reads the file with the installed formats, finds the
  bank account by the statement's IBAN and issues one `bank-statement.import` per statement in the file, with
  the file as provenance evidence; the import computes the statement's own content hash itself (open question 20). No
  bank connection (later).
- **Company bank account** (versioned record `bank.account/{company}:{code}`): code, name, IBAN (ISO 13616,
  stored without spaces in upper case), BIC (optional), currency (the base currency when not given) and the G/L
  account it posts to (direct posting allowed, not blocked). IBAN and currency never change (open a new bank
  account instead); name, BIC, G/L account and blocked can.
- **Statement and entries.** A statement (stream `bank.statement/{company}:{code}:{statement id}`) holds its
  balances and line count. Each line becomes a **bank entry** (stream `bank.entry/{company}:{entry id}`), whose id
  is derived from the company, bank account code, statement id and line number
  (`BankEntries.Id(tenant, company, code, statementId, line)`), so a line has one id forever. An entry is
  *open*, *matched* (to one payment), *duplicate* (its bank reference was already imported for this account) or
  *void* (its statement was voided). Amounts are signed: + money in (credit), − money out (debit).
- **Proposals.** Import decides one proposal per open entry by the rules in section 3 and stores it on the
  entry. A proposal is never applied by itself: a person (or an agent, under its scopes and later its policies)
  confirms it by running the command it pre-fills.
- **Matching posts through the payments commands.** `payment.record-received` and `payment.record-made` get an
  optional `bankEntryId`. The bank module contributes to both: when the field is given it checks the entry
  (open, same direction, amount, currency, booking date and G/L account) and marks the entry matched to the new
  payment in the same transaction. An already recorded payment is linked with `bank-entry.match-payment`.
- **Payment files** (stream `bank.payment-file/{company}:{file id}`): built from **payments made** that a person
  recorded (`payment.record-made`; recording is the approval), from one bank account, on one execution date, each
  to a vendor bank account **in effect** (confirmed) when the file is generated. The file id is chosen by the
  caller (like a vendor id); the message id is the file id in "N" format, and `-{n}` from the second generation
  on. Each transaction's end-to-end id is the payment number, so the bank's statement line comes back with it.
  The XML is rendered from the file's state on download, with the generation's commit time as creation time, so
  a download is byte-identical every time.
- **Step-up (design doc Platform, "Sensitive commands need a sign-in within the last 15 minutes").** A command
  marked `[RequiresRecentSignIn]` run by a **person** is refused by the kernel unless the context's `SignedInAt`
  (the token's `auth_time`, filled by the gateway, never by the payload) is at most 15 minutes before the
  kernel's clock. Such a command is also refused as a sync reactor's follow-up (#223 review item 1). Marked:
  `vendor.confirm-bank-account-change`, `payment-file.create`, `payment-file.regenerate`, `vendor.set-callback-phone`
  (open question 23). Non-persons are not
  checked by the kernel; those commands refuse them by their own rule (`…needs-person`).
- **Four-eyes for vendor bank accounts (#215).** A pending change can only be confirmed when (1) a person recorded
  a callback to the vendor on its **callback phone** — a number a person put on file with
  `vendor.set-callback-phone` — with outcome *confirmed*, and (2) the confirmer is a person different from the
  one who requested the change and from the one who recorded that callback, and (3) the confirmer signed in within
  15 minutes. The callback phone and the four-eyes data (who requested at which vendor version, the callbacks) are
  a versioned record of their own, the vendor's **bank control record** `purchasing.vendor-bank-control/{company}:{vendor}`,
  beside the vendor: `VendorState` and vendor versions do not change, and the record's history shows who set the
  phone and who called. These are module rules now; with the policy engine (#32) they move to CEL policies (open
  question 9).

Accounts from the Estonian pack: bank 1020, receivables 1200, payables 2100, purchases 4000. Company bank account
**LHV**: "LHV arveldus", IBAN `EE367700771000000001`, BIC `LHVBEE22`, EUR, G/L 1020. Customer C "Acme OÜ" with
SI-1 434.00 (reference `13`) and SI-2 124.00 (reference `26`) posted 5 Nov 2026. Vendor V "Tarnija AS" with
bank account A `EE382200221020145685` in effect (confirmed by two people) and PI-1 1000.00 (vendor invoice
`A-1001`) posted 5 Nov. People: P (`test-user`) and Q (`second-user`), both signed in a minute ago. Statement
S1 of LHV: id `LHV-2026-11-001`, 1–30 Nov, opening 1000.00, lines L1…L4, closing 555.50:

| Line | Booking | Amount | Bank ref | End-to-end | Counterparty IBAN | Structured ref | Remittance text |
| --- | --- | --- | --- | --- | --- | --- | --- |
| L1 | 10 Nov | 434.00 | `A1` | — | `EE097700771000000002` | `13` | — |
| L2 | 12 Nov | 124.00 | `A2` | — | `EE097700771000000002` | — | `Arve SI-2, viitenumber 26` |
| L3 | 20 Nov | −1000.00 | `A3` | `PM-1` | `EE382200221020145685` | — | `A-1001` |
| L4 | 30 Nov | −2.50 | `A4` | — | — | — | `Teenustasu` |

## 1. Company bank accounts

| # | Given | When | Then |
| --- | --- | --- | --- |
| B1 | Company with the Estonian pack | `bank-account.create` LHV (name, IBAN `ee36 7700 7710 0000 0001`, BIC `lhvbee22`, G/L 1020) | Record version 1: IBAN `EE367700771000000001`, BIC `LHVBEE22`, currency EUR (base), not blocked; no events |
| B2 | — | Create with a blank code or one with spaces / lower case; blank name; IBAN with a wrong check digit; BIC of 9 characters; unknown currency | `bank-account.code-invalid` (`code`), `bank-account.name-required` (`name`), `bank-account.iban-invalid` (`iban`), `bank-account.bic-invalid` (`bic`), `currency.not-found` (`currency`); all together |
| B3 | — | G/L account 1999 (unknown) / 1200 (no direct posting) / a blocked account | `account.not-found` / `account.no-direct-posting` / `account.blocked` on `glAccount` |
| B4 | LHV exists | Create LHV again; create SEB with LHV's IBAN | `bank-account.exists` (`code`) suggesting `bank-account.update`; `bank-account.iban-in-use` (`iban`) |
| B5 | LHV version 1 | `bank-account.update` name, BIC cleared, G/L 1021 | Version 2; a member left out keeps its value, an explicit null clears the BIC; an update changing nothing saves nothing; stale `expectedVersion` → `bank-account.version-conflict`; unknown code → `bank-account.not-found` (`code`) suggesting `bank-account.create` |
| B6 | LHV blocked | Import a statement for LHV; create a payment file from LHV | `bank-account.blocked` (`bankAccount`) |

## 2. Importing statements

`bank-statement.import`: bank account code, IBAN and currency as the file states them, statement id, from and to
dates, opening and closing balance, lines (booking date, value date,
signed amount, bank reference, end-to-end id, counterparty name and IBAN, structured reference, remittance text).

> **Amended by the [#787 erratum](#erratum-for-787-16-dec-2026-large-statements-import-in-pages).** A statement of more
> than 500 lines imports in pages of at most 500 lines, each its own plan; a void of more than 500 entries voids them in
> pages too. B10–B21 (statements of at most 500 lines) are unchanged.

| # | Given | When | Then |
| --- | --- | --- | --- |
| B10 | LHV; C with SI-1, SI-2 open; PM-1 1000.00 to V from 1020 on 20 Nov, unapplied | Import S1 | `bank.statement-imported` (LHV, `LHV-2026-11-001`, 1–30 Nov, opening 1000.00, closing 555.50, credits 558.00, debits 1002.50, 4 lines, the content hash the import computed: `sha256:` and 64 lowercase hex digits), then one `bank.entry-imported` per line in order, each with its derived id, line number and fields; all four entries open; no journal entry, no number drawn |
| B11 | B10 | — | Proposals: L1 *record received* from C applying SI-1 434.00 (rule `reference`); L2 *record received* from C applying SI-2 124.00 (rule `remittance-reference`: token `26` is a valid reference of the company's scheme); L3 *link* PM-1 (rule `end-to-end-id`); L4 none |
| B12 | LHV | Import with opening 1000.00, lines +434.00 −2.50, closing 1431.49 | `bank-statement.unbalanced` (`closingBalance`), the message naming the computed 1431.50; nothing written |
| B13 | S1 imported | Import S1 again (new command id, same statement id) | `bank-statement.duplicate` (`statementId`); the retry of the first command (same command id) is a duplicate that writes nothing |
| B14 | S1 imported | Import S1's typed content under another statement id (also with the IBAN spelled differently or amounts at another scale) | `bank-statement.duplicate-file` (`statementId`), naming S1. The import computes the hash from the statement's dates, currency, balances and lines (not its id, IBAN, bank account or command id; amounts by value), so any change of that content is another statement; after S1 is voided its content imports again. The hash is the statement's, not the file's: a file with several daily statements of one account imports them all, and the upload reports the same hash per statement (open question 20) |
| B15 | S1 imported | Import S2 (`LHV-2026-11-002`, 30 Nov) whose line repeats bank reference `A4` | S2 imports; that entry is *duplicate* of S1's L4 (its id named), gets no proposal and can never be matched; the other lines are open |
| B16 | LHV (IBAN …0001, EUR) | Import with IBAN `EE231010220000000001`; with currency USD | `bank-statement.iban-mismatch` (`iban`); `bank-statement.currency-mismatch` (`currency`). The IBAN is compared without spaces, in upper case |
| B17 | — | Unknown bank account; blank statement id; from after to; a line dated outside from–to; a line of 0.00 or 10.001 | `bank-account.not-found` (`bankAccount`); `bank-statement.id-required` (`statementId`); `bank-statement.dates-invalid` (`toDate`); `bank-statement.line-outside-period` (`lines[i].bookingDate`); `bank-statement.amount-invalid` (`lines[i].amount`). The command has no content hash: a caller cannot supply one (open question 20) |
| B18 | LHV | Import a statement with no lines, opening = closing | Accepted: a statement with balances only |
| B19 | November closed | Import S1 | Accepted: importing posts nothing (matching later is period-checked by the payment commands) |
| B20 | S1 imported, nothing matched | `bank-statement.void` LHV / `LHV-2026-11-001`, reason "wrong file" | `bank.statement-voided`; its four entries void; importing S1 again is accepted (and gets new proposals) |
| B21 | S1 with L1 matched | Void S1 | `bank-statement.has-matched-entries` (`statementId`) suggesting `bank-entry.unmatch`; blank reason → `bank-statement.reason-required` (`reason`); void twice → `bank-statement.already-void`; unknown → `bank-statement.not-found` |

## 3. Proposals: deterministic rules

Rules in order; the first that gives a proposal wins. Only open, non-duplicate entries get one. Payer names and
any other text decide nothing.

> **Amended by [bank-entry-rules](../bank-entry-rules.md) (#549).** These rules are the built-in rule of the decision
> rule `bank.entry-proposal`; a company may bind another provider (`rule-binding.set`). B22–B29 are the built-in
> rule's scenarios, unchanged. A proposal comes from the company's rule at import, or later from
> `bank-entry.propose` (scope `payment.post`, so B97's command list gains it); the latest one is the entry's current
> proposal. **Erratum to B25:** "`2026` is tried too" is wrong: `2026` fails 7-3-1 (the check digit of `202` is 4),
> so it is never looked up. B25's proposal is unchanged; BER5 covers a second valid token.

| # | Given | When | Then |
| --- | --- | --- | --- |
| B22 | SI-1 open, reference `13` | Credit 434.00 with structured reference ` 13 ` | Rule `reference`: receive from C applying SI-1 (open amount, up to the entry amount); the reference is compared normalised (no spaces, upper case) |
| B23 | SI-1 open 434.00 | Credit 500.00 with reference `13` | Proposal applies SI-1 434.00; 66.00 would stay open on the payment (over-payment) |
| B24 | SI-1 closed / SI-1 of another company / reference `14` | Credit with reference `13` / `14` | No proposal |
| B25 | Scheme EE-731 | Credit with remittance text `Arve 2026, ref 26.` | Token `26` (7-3-1 valid) → SI-2; `2026` is tried too and finds nothing; a token that fails its check digits is never looked up |
| B26 | Scheme RF company, SI-1 reference `RF82SI1` | Credit with remittance text `rf82si1` | Proposal for SI-1 (RF tokens are tried in any company, normalised) |
| B27 | PM-1 1000.00 to V from 1020 on 20 Nov, unlinked | Debit −1000.00 on 20 Nov with end-to-end id `PM-1` | Rule `end-to-end-id`: link PM-1. A payment that is received (PR-…), reversed, already linked, for another amount, or from another G/L account gives no proposal |
| B28 | V has A in effect and PI-1 open 1000.00; no PM | Debit −1000.00 to IBAN A | Rule `vendor-iban`: record made to V applying PI-1 1000.00. Only when exactly one vendor has that IBAN **in effect** and exactly one of its open invoice items has that open amount; a **pending** IBAN never proposes a vendor |
| B29 | Credit without reference to C's IBAN, or a fee line | Import | No proposal; the entry stays open until a person decides |

## 4. Confirming proposals, unmatching and reversal

| # | Given | When | Then |
| --- | --- | --- | --- |
| B30 | B10 | P runs `payment.record-received` C, 10 Nov, 1020, 434.00, reference `13`, applying SI-1, `bankEntryId` L1 | PR-1 as payments Y11 (entry 1020 +434.00 / 1200 −434.00, settlement closes SI-1) and `bank.entry-matched` (L1, PR-1, recorded); L1 matched |
| B31 | B10 | `payment.record-made` V, 20 Nov, 1020, 2.50 with `bankEntryId` L4 (any party) | PM-2 and L4 matched (an agent proposing nothing does not stop a person recording it) |
| B32 | B10 | `bankEntryId` L1 with amount 400.00; dated 11 Nov; to account 1000; in USD; as `payment.record-made` (L1 is money in) | `bank-entry.amount-mismatch` (`amount`); `bank-entry.date-mismatch` (`postingDate`); `bank-entry.account-mismatch` (`bankAccount`); `bank-entry.currency-mismatch` (`currency`); `bank-entry.direction-mismatch` (`bankEntryId`); nothing posted, no number drawn. **Amended (#372):** a payment with `bankAmount` is compared in the base currency with its `bankAmount`, and a bank account in another currency refuses `bankAmount`: `docs/specs/fx-payments-write-off.md` §2 (FX20–FX25) |
| B33 | L1 matched | Another payment with `bankEntryId` L1; an unknown entry id; a duplicate or void entry | `bank-entry.not-open` (`bankEntryId`); `bank-entry.not-found` (`bankEntryId`); `bank-entry.not-open` |
| B34 | B10 | `bank-entry.match-payment` L3 ↔ PM-1 | `bank.entry-matched` (L3, PM-1, linked); no entry posted |
| B35 | L3 linked to PM-1 | Link another entry to PM-1; link L3 to PM-2 | `bank-entry.payment-already-matched` (`paymentNo`); `bank-entry.not-open` (`entryId`). Payment checks as B32 on `paymentNo`; a reversed payment → `bank-entry.payment-reversed` (`paymentNo`); unknown → `payment.not-found` (`paymentNo`). **Amended (#372):** linking (and the `end-to-end-id` proposal, B27) uses the recorded payment's `bankAmount` when it has one: `docs/specs/fx-payments-write-off.md` §2 (FX23, FX24) |
| B36 | L3 linked to PM-1 | `bank-entry.unmatch` L3 | `bank.entry-unmatched` (L3, PM-1, reason `unmatched`); L3 open again; PM-1 unchanged and linkable again. Unmatching an open entry → `bank-entry.not-matched` (`entryId`) |
| B37 | L1 matched to PR-1 (B30) | Unapply PR-1's settlement, then `payment.reverse` PR-1 | The reversal also emits `bank.entry-unmatched` (L1, PR-1, reason `payment-reversed`); L1 open again |
| B38 | November closed | B30 | `period.closed` from the payment; L1 stays open |
| B39 | B30 committed | The same command again (same id) | A duplicate: one PR-1, one `bank.entry-matched` |

## 5. Payment files (pain.001.001.09)

| # | Given | When | Then |
| --- | --- | --- | --- |
| B50 | PM-1 1000.00 to V on 20 Nov from 1020 applying PI-1; V has A (BIC `HABAEE2X`) in effect | P (signed in a minute ago) runs `payment-file.create` file F, LHV, execution 20 Nov, lines [PM-1] | `bank.payment-file-created`: F, LHV, debtor "Demo OÜ" `EE367700771000000001` `LHVBEE22`, EUR, 20 Nov, message id = F in "N" format, version 1, 1 transaction, control sum 1000.00; line PM-1: end-to-end `PM-1`, vendor V "Tarnija AS", IBAN A, BIC `HABAEE2X`, 1000.00 EUR, no reference, remittance `A-1001` (the vendor's invoice numbers of the invoices the payment settles) |
| B51 | B50 with PM-1 made with reference `RF18539007547034` | Create | The line carries the structured reference and no remittance text |
| B52 | B50 | Render the file (`Pain001Format`) | XML in namespace `urn:iso:std:iso:20022:tech:xsd:pain.001.001.09`: `GrpHdr` (MsgId, CreDtTm = the generation's commit time in UTC, NbOfTxs 1, CtrlSum 1000.00, InitgPty Nm), one `PmtInf` (PmtInfId, PmtMtd TRF, ReqdExctnDt/Dt 2026-11-20, Dbtr, DbtrAcct IBAN, DbtrAgt BICFI, ChrgBr SLEV), one `CdtTrfTxInf` (EndToEndId PM-1, InstdAmt Ccy EUR 1000.00, CdtrAgt BICFI, Cdtr Nm, CdtrAcct IBAN, RmtInf Ustrd `A-1001`, or Strd/CdtrRefInf with Tp/CdOrPrtry/Cd SCOR and Ref); rendering twice gives identical bytes; names with `&`, `<` and `õ` are escaped and read back unchanged |
| B53 | V's account A in effect, B **pending** | Create with line PM-1 and IBAN B | `payment-file.iban-not-confirmed` (`lines[0].iban`); without an IBAN the file uses A (the only account in effect) |
| B54 | V has two accounts in effect | Line without IBAN | `payment-file.iban-required` (`lines[0].iban`); with one of them, accepted |
| B55 | V has no account in effect (only pending) | Create | `payment-file.vendor-has-no-bank-account` (`lines[0].paymentNo`) suggesting `vendor.request-bank-account-change` |
| B56 | — | Lines: a received payment PR-1; a reversed PM; PM from 1000 (cash); a PM in USD; a PM dated 19 Nov; PM-1 twice; no lines; unknown PM-9 | `payment-file.not-a-payment-made`, `payment-file.payment-reversed`, `payment-file.bank-account-mismatch`, `payment-file.currency-mismatch`, `payment-file.date-mismatch` on `lines[i].paymentNo`; `payment-file.duplicate-payment` (`lines[1].paymentNo`); `payment-file.no-lines` (`lines`); `payment.not-found` (`lines[i].paymentNo`). **Amended (#401):** a payment made to a customer (a refund) → `payment-file.not-a-vendor-payment` (`lines[i].paymentNo`); a refund from a vendor is money in → `payment-file.not-a-payment-made`: `docs/specs/refunds.md` RF47 |
| B57 | F holds PM-1, not cancelled | Another file with PM-1 | `payment-file.payment-in-file` (`lines[0].paymentNo`) naming F; after F is cancelled, accepted |
| B58 | F exists | Create with F's id again (new command id) | `payment-file.exists` (`fileId`); the retry of the first command is a duplicate |
| B59 | — | An agent, a plugin or the system creates a file | `payment-file.needs-person`; nothing written |
| B60 | P signed in 16 minutes ago (or no sign-in time) | Create | `kernel.recent-sign-in-required` (rule `recent-sign-in`); the same at 15 minutes exactly is accepted |
| B61 | F version 1 | `payment-file.regenerate` F, reason "bank rejected the upload" | `bank.payment-file-regenerated` (F, version 2, message id `{F:N}-2`, reason); same lines; blank reason → `payment-file.reason-required` (`reason`) |
| B62 | F; since then V's account A was replaced by B (confirmed) | Regenerate | `payment-file.iban-not-confirmed` (`lines[0].iban`): a regeneration never sends money to an account no longer in effect; cancel and create a new file |
| B63 | F | `payment-file.mark-sent` F | `bank.payment-file-sent`; again → `payment-file.already-sent`; regenerate or cancel a sent file → `payment-file.already-sent` |
| B64 | F not sent | `payment-file.cancel` F, reason | `bank.payment-file-cancelled`; PM-1 can go in a new file or be reversed; cancel again / regenerate / mark sent → `payment-file.cancelled` |
| B65 | F holds PM-1, not sent | Unapply PM-1's settlement, `payment.reverse` PM-1 | `payment-file.payment-in-file` (`paymentNo`) suggesting `payment-file.cancel`; after F is sent (the bank returned the money) the reversal is accepted |
| B66 | F sent, statement line L3 (end-to-end `PM-1`) | Import | L3 proposes linking PM-1 (B27) |

## 6. Four-eyes vendor bank account changes (#215)

V has account A in effect and callback phone `+372 5555 0101` (set by P); Q requested B (version n). "Confirm"
below is `vendor.confirm-bank-account-change` with the version that has B pending.

| # | Given | When | Then |
| --- | --- | --- | --- |
| B80 | V | P runs `vendor.set-callback-phone` `+372 5555 0101` | The bank control record holds callback phone `+37255550101` (spaces, dashes and brackets removed); the vendor record gets no version; an agent, a plugin or the system → `vendor.callback-phone-needs-person` (`phone`); `12ab` or fewer than 7 / more than 15 digits → `vendor.phone-invalid` (`phone`); null clears it; the same number again saves nothing; unknown vendor → `vendor.not-found` |
| B81 | B pending (requested by Q) | P runs `vendor.record-bank-account-callback` (expected version, number `+372 5555 0101`, called at 2026-11-20T09:15Z, outcome *confirmed*, spoke to "Mari") | The control record's pending change (requested by Q at that version) lists the callback (P, `+37255550101`, time, outcome, contact); no vendor version |
| B82 | B pending | Callback to `+37255550199` (not the callback phone); V without callback phone | `vendor.callback-number-not-on-file` (`phoneNumber`) suggesting `vendor.set-callback-phone` |
| B83 | B pending | An agent records a callback; nothing pending; stale version | `vendor.callback-needs-person`; `vendor.no-pending-bank-account-change` (`vendorId`); `vendor.version-conflict` (`expectedVersion`) |
| B84 | Q requested B; P recorded callback *confirmed* | A third person R confirms | Version +1: B in effect, nothing pending; the control record has no pending change |
| B85 | Q requested B; P recorded callback *confirmed* | Q confirms | `vendor.four-eyes-same-person` (rule `four-eyes-requester`); nothing saved |
| B86 | Q requested B; P recorded callback *confirmed* | P confirms | `vendor.four-eyes-same-person` (rule `four-eyes-callback`) |
| B87 | R put the callback phone on file; an agent acting for P requested B; Q recorded callback *confirmed* | P confirms | Accepted: two people (Q called, P confirmed); the agent is not P. Had P put the phone on file: `vendor.four-eyes-same-person` (rule `four-eyes-callback-phone`), and R may confirm (open question 23) |
| B88 | Agent for P requested B; P recorded the callback | P confirms | `vendor.four-eyes-same-person` (rule `four-eyes-callback`): the agent and P are one person's side |
| B89 | B pending, no callback | Confirm | `vendor.callback-required` suggesting `vendor.record-bank-account-callback` |
| B90 | Last callback *denied* or *no-answer* (an earlier one *confirmed*) | Confirm | `vendor.callback-not-confirmed` suggesting `vendor.reject-bank-account-change`: the latest callback decides |
| B91 | B pending; callback *confirmed* to `+37255550101` | Any person changes or clears the callback phone | `vendor.callback-phone-locked-while-pending` (`phone`) suggesting `vendor.reject-bank-account-change`; the callback still counts and R confirms; once nothing is pending the phone can change, and the next change is called back on the new number (open question 23) |
| B92 | Callback *confirmed* (by P), requested by Q | R confirms signed in 20 minutes ago | `kernel.recent-sign-in-required`; nothing saved |
| B93 | A sync reactor in R's plan returns `vendor.confirm-bank-account-change` | R's plan runs | `kernel.step-up-in-follow-up`: a step-up command never runs as a follow-up |
| B94 | B pending with a confirmed callback | Reject, then request C | The new change has no callbacks (confirm → `vendor.callback-required`): every change is called back on its own |
| B95 | `vendor.create` with bank accounts by Q | P records callback, R confirms | Accepted; Q is the requester of a change made by `vendor.create` |
| B96 | Payments | — | A payment file (B53) and a `vendor-iban` proposal (B28) only ever use accounts in effect; pending ones never |

The existing purchases scenarios change accordingly: P12 (one person confirms) now needs a callback and a second
person; P13, P14, P16, P17, P19 keep their outcome with the four-eyes steps added (approved tests changed).

## 7. Surfaces

| # | Given | When | Then |
| --- | --- | --- | --- |
| B97 | — | Build | `bank-account.create`, `bank-account.update`, `bank-statement.import`, `bank-statement.void`, `bank-entry.match-payment`, `bank-entry.unmatch`, `payment-file.create`, `payment-file.regenerate`, `payment-file.mark-sent`, `payment-file.cancel`, `vendor.set-callback-phone`, `vendor.record-bank-account-callback` labelled en and et, in REST, MCP and UI metadata; `payment.record-*` carry `bankEntryId`; the step-up commands are exactly `payment-file.create`, `payment-file.regenerate`, `vendor.confirm-bank-account-change` and `vendor.set-callback-phone`; scopes: `bank-account.*` `setup.admin`, `bank-statement.*` / `bank-entry.*` / `payment-file.*` `payment.post`, vendor ones `vendor.write`; the server installs the bank module |
| B98 | A person signed in on the web | Token → command context | `SignedInAt` is the token's `auth_time`; a token without `auth_time` (service clients, agents) gives null |
| B99 | Upload of a camt.053 file with two statements (LHV and an unknown IBAN) | `POST /bank/statements` | 200 with the content hash and per statement `statementId`, `iban`, `bankAccount`, `commandId`, `committed`, `errors`: LHV's imported (provenance: a `file` source with the hash; actor the person), the other refused `bank-account.not-found` (`iban`); the same file again → `bank-statement.duplicate` for LHV's; a file that is not camt.053 → 400 `bank-file.unreadable` |

## Localization conformance (Localization.EU)

| # | Given | When | Then |
| --- | --- | --- | --- |
| B100 | A camt.053.001.02 file of S1 | `Camt053Format.Read` | One statement: IBAN, id, dates, currency, opening (`OPBD`, or `PRCD` when there is no `OPBD`), closing (`CLBD`), lines L1–L4 with signed amounts (`CdtDbtInd`), booking and value dates, `AcctSvcrRef`, `EndToEndId` (`NOTPROVIDED` → none), the counterparty (debtor of a credit, creditor of a debit) name and IBAN, `Strd/CdtrRefInf/Ref`, `Ustrd` (several joined by a space); content hash `sha256:` of the bytes |
| B101 | The same statement as camt.053.001.08 | Read | The same typed statement |
| B102 | An entry with status `PDNG`; a balance `DBIT`; a batch entry with three `TxDtls` with amounts | Read | Pending entries are left out; a debit balance is negative; a batch gives one line per transaction (bank reference `{AcctSvcrRef}/{n}`) |
| B103 | Not XML; XML of another message (pain.001); a camt.053 with an entry without amount | Read | `bank-file.unreadable` with what is wrong; never a partial statement |
| B104 | Real files from LHV, Swedbank and SEB (anonymised) | Read | #68's done-when; fixtures to be supplied (open question 6) |

## Invariants (property-tested)

- Simulate equals execute and writes nothing; a refused command changes nothing; replay rebuilds identical state;
  every retry of a committed command (same id) is a duplicate.
- **A payment file never names an account not in effect.** Over random sequences of vendor bank account
  requests, callbacks, confirmations (by one or two people), rejections, payments made and file creations and
  regenerations, every creditor IBAN in every generated file (and in its rendered XML) is in the vendor's bank
  accounts in effect at that generation, and never in a pending list only.
- **Four-eyes.** Every bank account change that took effect had a requester, a callback recorder (outcome
  confirmed, number on file at confirmation) and a confirmer, the confirmer a person different from the other two,
  signed in within 15 minutes.
- **Statements.** Every imported statement balances (opening + lines = closing); a statement id and a content
  hash are imported at most once per bank account (also when two imports race on PostgreSQL); an entry is matched
  to at most one payment and a payment to at most one entry (also under concurrency); a duplicate or void entry is
  never matched.
- **Matching posts only through payments.** The bank module posts no journal entry of its own; the G/L balance of
  1020 is the sum of the payments that posted to it.
- **Files.** A payment is in at most one file that is not cancelled; a file's control sum is the sum of its lines
  and its transaction count their number; rendering a file version twice gives identical bytes.

## Not in this slice

camt.054 notifications and camt.052 intraday reports (they overlap with statements and need their own de-duplication);
direct bank connections (LHV Connect, Swedbank Gateway, SEB Baltic Gateway); posting bank fees, interest and
transfers between own accounts from an entry (a G/L posting command with its reversal; until then such entries
stay open); a folder-watching file drop (the upload endpoint and the typed command are the drop); statement
continuity (opening = previous closing) as a check; re-proposing open entries after new invoices are posted (agents,
release 8; since bank-entry-rules an outside matcher or agent can do it with `bank-entry.propose`, while re-running
the company's own rule on demand is still not built); payment proposals (choosing what to pay by due date) and approval queues: a person records the
payments made, which is the approval; batch booking in payment files; SEPA instant, urgent and non-SEPA payments;
linking company bank accounts to the invoice PDF's printed accounts (the document profile keeps its own list);
CEL policies for these rules (#32); XSD validation in CI (open question 7).

## Open questions (decided)

1. **A module of its own** (`bank`), beside payments, so payments' approved tests stay untouched and the module can
   be left out. The design doc's integration table names "Payments" as owner; the area is the same.
   The project and namespace are `NewDay.Modules.Banking`: a namespace `NewDay.Modules.Bank` would shadow the
   `Bank` account constants that existing payments tests use inside `NewDay.Modules.*` namespaces.
2. **Matching posts through the existing payment commands**, with an optional `bankEntryId` they ignore and the
   bank module checks in a contributor. No second way to post a payment exists, and the payments module does not
   know bank. Without the bank module installed, the field is ignored.
3. **Recording a payment made is the approval** of a vendor payment in this slice. Payment files are built from
   recorded payments, so the books show the money leaving at the execution date and the statement line later only
   links to it (B27). A payment proposal (what to pay) is an agent's job later.
4. **Payment number as end-to-end id** makes the bank statement come back with our number; matching on it is a
   typed-field rule.
5. **Callback phone is its own person-only field** (`vendor.set-callback-phone`), not part of `vendor.update`: an
   agent reading "call us on …" in an e-mail can never put the number that confirms a bank change on file. The
   callback must be to the number on file when it is recorded and still on file when the change is confirmed. It
   lives in the bank control record beside the vendor, not in `VendorState`, so vendor versions (which the
   confirmation names) do not move when a phone is set or a callback is recorded.
6. **Bank sample files.** The tests use synthetic camt.053.001.02 and .001.08 files written from the ISO 20022
   message definitions. #68's done-when (real LHV, Swedbank, SEB samples) needs anonymised real files; asked of
   Villem in the report, not invented.
7. **XSD.** The pain.001.001.09 and camt.053 XSDs are published by ISO 20022 under its own terms of use; until
   those terms are checked against the licence list, the tests assert the structure with System.Xml (no new
   dependency) and do not ship the XSD.
8. **Step-up window 15 minutes** (design doc Platform), measured by the kernel's clock against `SignedInAt`, the
   token's `auth_time` (the minimal addition to the identity module: carry `auth_time` from the sign-in into the
   access token and the command context). A person's command marked step-up with no sign-in time is refused. The
   kernel, not the handler, checks it, because handlers have no clock (design rule 2). Non-persons are left to the
   commands' own person rules so their existing errors stay stable.
9. **Policy engine later.** Four-eyes, callback and step-up are module and kernel rules now; when #32 lands they
   become default policies with the same outcomes and these scenarios become its tests.
10. **"Two people" without trusting on-behalf-of.** The confirmer must differ from the requester and from the
    callback recorder, so two different people take part whoever (or whatever) requested; no rule decides on
    `OnBehalfOf` (which handlers must not use).
11. **IBAN and currency of a company bank account are fixed**; a new account number is a new bank account, so
    imported statements and files keep pointing at the account they were made for.
12. **Duplicate lines across statements** (bank reference already imported for the account) are imported as
    *duplicate* entries rather than refusing the statement, so a monthly statement can follow daily ones and
    still balance.
13. **Process note.** The new core project is added to the architecture test's `CoreAssemblies` and
    `bank-account.update` to the update-command rule; the purchasing confirm tests gain the four-eyes steps. Those
    are changes to approved tests (the PR needs `villem-approved`).
14. **Index records beside master data** (implementer). Handlers have no query, so uniqueness and lookups by a non-key
    value need an index row: `bank.account-iban/{company}:{IBAN}` is saved with `bank-account.create` (B4's
    `iban-in-use`, and how an upload finds its bank account), and `purchasing.vendor-iban/{company}:{IBAN}` is saved by
    `vendor.confirm-bank-account-change` for the IBANs whose vendors change (B28). Vendors confirmed before this
    release are not in the index until their next confirmed change. B1's test asserts exactly one saved record and so
    fails on the index row; it needs `villem-approved` to assert the account record only.
15. **The requester is recorded when the change is requested** (implementer). `vendor.create` with bank accounts and
    `vendor.request-bank-account-change` also save the bank control record with `pending` (requester, version, no
    callbacks); nothing else knows who requested (handlers cannot read the audit). The approved P18 test asserts a
    single saved record for a request and so fails; it needs `villem-approved` to assert the vendor record only. A
    change made pending before this release has no requester: its callback is refused; reject it and request it again.
16. **`bankEntryId` is checked before the payment is decided** (implementer): a validator of the payment commands
    refuses an unknown, matched, duplicate or void entry or a payment that does not fit it, so B33's `not-open` comes
    first; a contributor adds `bank.entry-matched` after the payment's events.
17. **Proposal details** (implementer): `reference` and `remittance-reference` apply to money in only, to open invoice
    items in the entry's currency of a single party, in opening order up to the entry's amount; at most 20 distinct
    tokens of a remittance text are tried. `end-to-end-id` also needs the entry's booking date to be the payment's
    posting date, as linking does (B35). `vendor-iban` applies to money out only.
18. **A payment's live file is found by its posting date**: the files of an execution date are one synchronous
    projection row, so two files racing for one payment conflict on it (B57 under concurrency).
19. **pain.001 details** (implementer): `BtchBookg` false (so each payment comes back as its own statement line with its
    end-to-end id), service level `SEPA` for EUR, `CreDtTm` in whole seconds UTC, a debtor agent without BIC as
    `Othr/Id NOTPROVIDED`, names cut to 140 characters.
20. **Upload and duplicates (DECIDED by the orchestrator, #194).** Duplicate detection is per statement: the bank
    account and statement id, and the statement's own content hash (`BankStatementHash`, computed by the import:
    dates, currency, balances and lines in their order, amounts by value; not the statement id, IBAN or bank account),
    so a file with several daily statements of one account imports them all, and importing any of them again (alone or
    in another file) is refused. The upload response keeps the file's hash for the provenance and lists each statement's
    hash. Every upload issues new command ids, so uploading the same file again is refused with
    `bank-statement.duplicate`, not answered as a retry. `ElctrncSeqNb` is not used: the statement id identifies.
    **The import computes the hash (DECIDED, #194):** `bank-statement.import` has no content hash field; the handler
    computes it (pure) from the statement's dates, currency, opening and closing balance and lines - not the statement id,
    IBAN, bank account code or command id, and amounts by value - with `BankStatementHash.Of`, which the upload uses for
    the per-statement hash it reports. A direct import over REST or MCP can therefore neither make a statement look new
    nor block another as a duplicate. The id is left out so the same statement under another id is caught (B14); a
    duplicate by content is reported on `statementId`.
21. **Step-up follow-ups** are refused for every actor kind, not only persons (B93).
22. **Step-up is a fresh sign-in (DECIDED).** `prompt=login`, or a `max_age` the session is older than, signs in again
    (the session is replaced only when the new sign-in succeeds); with Entra the person goes to Microsoft with `prompt=login` and `max_age=0`,
    and `SignedInAt` is the validated ID token's `auth_time` (none when Entra sends none, so step-up commands are then
    refused). The local fake Entra and the dev/password sign-ins stamp the host clock. Only a person's tokens carry
    `auth_time`; a refresh keeps it. `/api/identity/me` shows `signedInAt`. A sign-in time ahead of the kernel's clock
    by at most 5 minutes (clock skew) counts as now; further ahead it is refused. Production Entra must emit the optional
    claim `auth_time` (app registration, beside `xms_edov`; identity spec decision 3): there is no `iat` fallback, so
    without it every step-up command is refused (fail closed).
23. **One insider controlling the callback phone (DECIDED).** `vendor.set-callback-phone` is a step-up command and
    person-only; while a change is pending the number on file cannot change or be cleared (the first number may still be
    put on file, or a vendor created with bank accounts could never be called back, but never by the person who
    requested that change (rule `four-eyes-requester-phone`, decided on the re-review: else the requester picks the
    number that gets called); and the confirmer must differ from whoever last set the phone (rule
    `four-eyes-callback-phone`, kept in the record `purchasing.vendor-callback-phone-setter`). Its `expectedVersion` is the
    control record's version (0: none yet). B87, B91 and B97 follow (38328ac).
24. **Payment file download** (`GET /bank/payment-files/{id}`) runs the same command policy as `payment-file.create`
    (role, scope, agent allow-list); a cancelled file is 409, an unknown one 404.
25. **Large statements.** A 5,000-line statement imports as one command on PostgreSQL without lock-table pressure
    (tested); no chunking. **Superseded by decision 28 (#787):** the plan footprint limit (period-close decision 17)
    refuses such a plan, so a statement of more than 500 lines imports in pages.
26. **Batch entries without `AcctSvcrRef`** get the reference `x-` and 20 hex digits of the SHA-256 of their typed fields
    and position, so the same batch in a later statement is recognised as a duplicate. Message ids stay within 35
    characters for any generation.
27. **Vendor invoice index** (`bank.vendor-invoices`) stays one row per vendor: it is a blind fold, so concurrent postings
    for one vendor wait for the row lock but are not rerun; keying it per invoice would remove the lookup it exists for.

## Erratum for #787 (16 Dec 2026): large statements import in pages

**Status.** Draft by the #787 spec author, 16 Dec 2026. Needs `villem-approved`. Blocks #318.

**The problem.** `bank-statement.import` makes every line its own `bank.entry` stream and writes one
`bank.entry-reference` row per bank reference, all in one plan. The 5,000-line statement of `BankLargeStatementTests`
has a plan footprint of 10,009 names: 5,000 entries, 5,000 reference rows and 9 fixed names (period-close §6, "Measured
footprints" in `docs/system/components/Kernel.md` on the #318 branch). #318's decision 17 refuses any plan above the
limit (default 5,000) with `kernel.plan-too-large`. Villem decided on 16 Dec 2026 to keep the limit and split the large
plans. `bank-statement.void` has the same problem: it reads and appends to every entry of the statement in one plan
(5,001 names or more for that statement).

**Goal.** A statement of any length imports, and can be voided, in plans of about 2,000 names at most.

### Decision 28 (continues "Open questions (decided)")

28. **A statement imports in pages of at most 500 lines. A continuation command and a bank worker do the pages after
    the first one.**
    - **The import.** `bank-statement.import` keeps its contract and its checks, and still decides the whole statement
      in its first commit: account, IBAN, currency, dates, every line's fields, the balance, the statement id, the
      content hash. It records the statement and turns the first 500 lines into entries. It keeps the remaining lines in
      an event of their own, and a continuation command turns them into entries, 500 at a time.
    - **Who runs the pages.** The upload route runs the pages itself before it answers. A new bank worker runs them for
      every other way in, and also after a crash.
    - **Void.** It is split the same way. One new per-statement row, the number of cleared entries, lets the void
      refuse a statement with matched or posted entries without reading every entry.
    - **Why.**
      - The statement stays one unit for the person and for every caller. The balance check, the hash, duplicate
        detection, idempotent retry and the refusals all stay on the one command that callers already send: the web
        upload, the MCP tools, the inbox confirm, the demo generator and outside services.
      - No caller has to learn a protocol of parts.
      - A statement that is refused is still refused whole, before anything is written.
      - The pages are deterministic commands with derived ids, so they can be simulated, retried and redelivered.
      - The design changes few contracts:
        - one internal command;
        - three new events;
        - one optional member on each of two existing events;
        - two error codes;
        - one read member and two status values.
    - **Reason:** #318 decision 17 and Villem, 16 Dec 2026.

### Alternatives considered

- **(a) A line cap with a typed refusal, and the caller imports in parts.**
  - **Rejected.** A part cannot be balance-checked on its own, so the statement would need a header command, part
    commands and a "statement incomplete" state. The hash and the duplicate checks would have to be spread over the
    parts.
  - Every caller would need the protocol, and must resume it after a failure: the upload, the inbox confirm, agents over
    MCP, the demo generator and outside importers.
  - A caller that stops halfway leaves a statement that nothing finishes.
  - Simulating "the import" would no longer show the import.
- **(b) Kernel multi-plan or reactors.**
  - **Rejected.** A sync reactor's follow-ups are steps of the same plan and count towards the same footprint (decision
    17).
  - `IAsyncReactor` is declared, but no host delivers it (`AsyncReactorDispatch` is not wired, see
    `docs/system/components/Kernel.md`). Wiring it would be a kernel and host change for one module.
  - Every other module that needs follow-up work after a commit uses its own worker on a subscriber with a lease:
    costing, inbox hand-on, e-invoicing, documents. This one follows that pattern.
- **(c) Re-sending the same command with a cursor, as `cost.settle-cycle` does (manufacturing decision 67).**
  - **Rejected.** The full payload of 5,000 lines would be re-sent for every page.
  - A second `bank-statement.import` of the same statement id must stay `bank-statement.duplicate` (B13).
  - The cursor-rerun fits a command that re-derives its work from state. A statement's lines exist only in its input.
- **(d) Fewer names per line.**
  - **Rejected.** One option is to group entries into page streams. That changes the entry model that every
    `bank-entry.*` command, the payment contributors and the reads use.
  - Bucketing only the reference index still leaves 5,000 entry streams.
- **(e) Keeping the held lines in the statement's own stream.**
  - **Rejected.** Every read of the statement's state would load them: the duplicate checks, the void, the reads, the
    bank account figures.
- **(f) Importing the statements of one bank account strictly in order (a queue per account).**
  - **Not needed.** With interleaved imports, each bank reference still has exactly one live entry per account
    (B116). The only difference is which of the two statements holds the live entry.

### Rules

- **Page size.** P = 500 lines. A module constant; tests may set a smaller P through the bank module's options. No
  plan of the bank module turns more than P lines into entries, or voids more than P entries.
- **Import of a statement of at most P lines.** Unchanged (B10–B21): one commit, no new event. The new member
  `importedLines` of `bank.statement-imported` is null.
- **Import of a statement of n > P lines.** One commit holds:
  - `bank.statement-imported`, with `lineCount` n and `importedLines` P (credits, debits and the hash over all n lines);
  - `bank.statement-lines-held` on the new stream `bank.statement-lines/{company}:{account}:{statement id}`
    (`bankAccount`, `statementId`, `firstLine` P + 1, `lines`: lines P + 1 to n as given);
  - the `bank.entry-imported` events of lines 1 to P, exactly as today: derived ids, duplicates, proposals.

  The statement's status is **importing** until every line is an entry.
- **Continuation.** `bank-statement.continue` (`bankAccount`, `statementId`, `fromLine`, `lineCount`) is
  `[InternalCommand]`. Only the bank worker and the upload route run it, both as the system actor
  `bank.statement-pages`. It does the statement's pending page:
  - **Importing.** It turns lines `fromLine` to `fromLine + lineCount − 1` of the held lines into entries, by the same
    rules as the import (duplicates against the index and earlier lines of the page, the company's proposal rule). It
    appends `bank.statement-lines-imported` (`bankAccount`, `statementId`, `firstLine`, `lastLine`) to the statement
    stream.
  - **Voiding.** It voids the entries of lines `fromLine` to `fromLine + lineCount − 1` (`bank.entry-voided` each). It
    appends `bank.statement-entries-voided` (`bankAccount`, `statementId`, `firstLine`, `lastLine`).
  - It refuses `bank-statement.page-mismatch` when:
    - field `fromLine`: `fromLine` is not the statement's next pending line, or nothing is pending;
    - field `lineCount`: `lineCount` is outside 1…P or runs past the last pending line.
  - It refuses `bank-statement.not-found` (`statementId`) for an unknown statement.
  - It does not check the bank account again (blocked, IBAN, currency). The statement was accepted whole by its
    import, and a page only finishes it.
- **Proposals are decided when their page commits,** against the state then, as `bank-entry.propose` would decide
  them. With no other commit between the pages, the entries are identical to a one-plan import (B111).
- **The page driver** (`BankStatementPages.RunAsync`) is shared by the upload route and the worker.
  - It reads the committed statement and sends its next pending page.
  - The id is derived from: tenant, company, bank account, statement id, the statement stream's version it read,
    `fromLine` and `lineCount`. Two drivers that read the same state send the same command; one commits and the other
    is a duplicate. A stale page is refused `page-mismatch` and changes nothing.
  - It repeats until nothing is pending.
  - On `kernel.plan-too-large` it sends the same `fromLine` again with half the `lineCount` (250, 125, … 1). The next
    page starts at P again.
  - On any other refusal, or a refusal at one line, it stops for that statement and logs a warning. The statement stays
    importing or voiding.
- **The bank worker** (`BankStatementPageWorker`) is hosted by `BankStatementPageService`. It runs on a subscriber with a
  lease, on PostgreSQL only, as the costing and inbox workers do.
  - It reacts to these committed events when they leave work pending:
    - `bank.statement-imported` with `importedLines` set;
    - `bank.statement-lines-imported`;
    - `bank.statement-voided` with `voidedLines` set;
    - `bank.statement-entries-voided`.
  - Its reaction is to run the driver for that statement.
  - At start-up it runs the driver once for every statement whose status is importing or voiding. This covers pages
    that were refused before a restart.
  - Tests drive it directly.
- **Void of a statement with at most P entries.** Unchanged (B20, B21). `voidedLines` of `bank.statement-voided` is
  null.
- **Void of a statement with e > P entries.** e is the lines that are entries: n, or fewer while importing.
  - The void reads the new synchronous row `bank.statement-cleared/{company}:{account}:{statement id}` (the number of
    the statement's entries that are matched or posted), not the entries.
  - A count above 0 is refused `bank-statement.has-matched-entries` (`statementId`), suggesting `bank-entry.unmatch`.
    The message gives the count.
  - Otherwise one commit holds `bank.statement-voided` (`voidedLines` P) and the `bank.entry-voided` events of
    entries 1 to P. The status is **voiding** until every entry is void, then **void**.
  - Lines still held are never imported.
  - The row is folded from the entry events (imported, matched, unmatched, posted, posting reversed, voided). Its key is
    the entry state's statement, so it needs the key-from-state overload of `SyncProjectionByKeys` (#318 decision 20).
    If #318 has not merged when this is built, this increment adds that overload with the same signature and
    semantics, and #318 takes it from main.
  - An event that does not change whether the entry is cleared writes no row, so an import writes none.
- **No clearing during voiding.**
  - These commands refuse an entry whose statement is void with `bank-entry.not-open`, as they do today for a void
    entry:
    - `bank-entry.match-payment`;
    - a payment command with `bankEntryId`;
    - `bank-entry.post-to-account`.
  - Each reads the entry's statement stream: one name more per command.
  - `bank-entry.propose` and `bank-entry.reject-proposal` are not changed.
- **Import while voiding.** Importing a statement id whose earlier import is still voiding is refused
  `bank-statement.void-in-progress` (`statementId`). Its entry ids would be the old ones. Once the statement is void,
  B20 applies.
- **Duplicates across interleaved statements.**
  - A page checks bank references against the index as it stands when the page commits. Lines still held by another
    statement are not in the index yet.
  - So when two statements of one account import at the same time, the later page marks its repeated line as the
    duplicate (B116).
  - Each bank reference keeps exactly one live entry per account.
- **The inbox.**
  - `bank-import.propose` checks every statement as before, but reads the index and proposal facts only for the first P
    lines of the file. The checks on the fields of every line are pure and cover all lines.
  - `bank-import.confirm` records every statement of the file in its commit (the whole file or nothing still holds per
    statement, open question 3 of inbox-hand-on). Entries are made for at most P lines in total, in file order. The
    rest of each statement is held (`importedLines` may be 0) and the worker continues it.
- **The upload** (`POST /bank/statements`, also the MCP tool `upload_bank_statement`).
  - After each statement's import commits, the route runs that statement's pages before it imports the next statement
    of the file. Its answer therefore means "imported", as today.
  - A page it could not commit is left to the worker. The statement's result is still `committed: true` (the import
    committed), and its status shows importing.
  - With `simulate=true`, each statement's simulation is its first commit, so the preview lists lines 1 to P with
    their proposals. The preview gains `lineCount`, the statement's number of lines, so the page can say how many
    lines are not previewed.
- **The typed command over REST and MCP** (`bank_statement_import`) is unchanged.
  - Its result is the first commit, and the worker imports the rest within seconds.
  - The tool's description says so; it is generated from the command's XML documentation.
  - A caller that clears entries right after the import waits until the statement's status is imported. The demo
    generator's daily statements are far below P lines and are not affected.
- **Simulate.**
  - Simulating `bank-statement.import` or `bank-statement.void` gives exactly their first commit, and writes nothing.
  - Simulating `bank-statement.continue` on a committed statement gives that page.
  - A page cannot be simulated before the import is committed: there is nothing to continue.
- **Reads.**
  - The statement list and record get the statuses `importing` (*Importing* / *Importimisel*) and `voiding` (*Voiding*
    / *Tühistamisel*), beside `imported` and `void`.
  - The record's void action is offered for `importing` as for `imported`.
  - The bank account's latest statement and balance (BW46, home key figures) count `imported` statements only, so an
    importing statement counts once it is complete.
- **Measured footprint target.**
  - For `BankLargeStatementTests`' statement (no proposal reads):
    - 1,010 names for the import (500 entries, 500 reference rows, 10 fixed: today's 9 plus the held-lines stream);
    - about 1,007 for each continuation page;
    - about 506 for each void plan.
  - The implementation measures these and records them in `Modules.Banking.md`. The bound the tests assert is 1,020.
  - When every line proposes a different invoice by its structured reference, a line costs 4 names: entry, reference
    row, payment reference row, open item. A page is then at most about 2,010 names; the bound asserted is 2,100.

### Scenarios

Givens: §2's company, bank account LHV and people. Statement **BIG** of LHV:
- id `LHV-BIG-1`, 1–30 Nov, opening 0.00;
- 5,000 lines: line i is booked on 1 Nov + (i mod 30) days, is +1.00 for even i and −0.50 for odd i, and has bank
  reference `R{i}` and no other field;
- credits 2,500.00, debits 1,250.00, closing 1,250.00.

P = 500 unless stated. "The worker" is `BankStatementPageWorker` driven by the test. "Footprint" is the plan's distinct
names as #318 decision 17 counts them.

| # | Given | When | Then |
| --- | --- | --- | --- |
| B110 | LHV | P imports BIG (`bank-statement.import`) | One commit: `bank.statement-imported` (LHV, `LHV-BIG-1`, 1–30 Nov, opening 0.00, closing 1,250.00, credits 2,500.00, debits 1,250.00, `lineCount` 5,000, `importedLines` 500, the hash of all 5,000 lines), `bank.statement-lines-held` (LHV, `LHV-BIG-1`, `firstLine` 501, 4,500 lines as given), then `bank.entry-imported` for lines 1–500 in order, each with its derived id. Status importing. Footprint ≤ 1,020 (measured 1,010) |
| B111 | B110 | The worker handles the committed events | Nine `bank-statement.continue` commits, as `bank.statement-pages`: `fromLine` 501, 1,001, … 4,501, each `lineCount` 500, each with `bank.statement-lines-imported` (`firstLine`, `lastLine`) and its 500 `bank.entry-imported`. Ten plans in all, 5,000 entries, status imported. Each continuation's footprint ≤ 1,020. With no other commit between the pages, the 5,000 entries (ids, fields, duplicate marks, proposals) equal those of the same import in one plan with the limit raised to 20,000. Simulating each continuation before it commits gives exactly its events |
| B112 | PostgreSQL 17 of its own, default server settings, kernel limit 2,000 | B110, then the worker until nothing is pending | Every plan commits and none is refused `kernel.plan-too-large`. The 5,000th entry (`BankEntries.Id(…, "LHV-BIG-1", 5000)`) is open, and the statement is imported. The same in memory |
| B113 | LHV | Import S1 (4 lines); a statement of exactly 500 lines; one of 501 lines | S1 and the 500-line statement: one commit, exactly as B10 (`importedLines` null, no `bank.statement-lines-held`, the worker sends nothing). The 501-line statement: the import gives lines 1–500 and holds line 501; one continuation (`fromLine` 501, `lineCount` 1) completes it |
| B114 | LHV; C with 499 open invoices SI-1001…SI-1499 of 10.00 each (references r1…r499, each valid in the company's scheme); BIG′ = BIG with lines 501–1,000 changed to credits of 10.00 with structured references r1…r500 (balances recomputed) | Import BIG′; then post SI-1500 to C, 10.00, reference r500; then run the worker | Lines 501–1,000 get rule `reference` proposals, decided when their page commits. Line 1,000 proposes SI-1500, which was posted after the import but before its page, as `bank-entry.propose` would decide it. The page's footprint ≤ 2,100 (4 names a line) |
| B115 | LHV | Import BIG with line 4,010's bank reference changed to `R10` | Line 4,010's entry is *duplicate* of line 10's (decided by its page through the reference index), exactly as one plan gives |
| B116 | B110 committed, the worker not yet run | Import S2 (`LHV-2026-11-002`, 30 Nov, one line −0.50 with bank reference `R4501`, balances to match); then run the worker | S2 imports; its entry is open (BIG's line 4,501 is still held). When BIG's page 4,501–5,000 commits, line 4,501's entry is *duplicate* of S2's. Exactly one live entry has `R4501` (property: over random interleavings of two statements' imports and pages, each bank reference has at most one entry that is open, matched or posted per account) |
| B117 | B110 | Run `bank-statement.continue` with: `fromLine` 1,001 (next is 501); `fromLine` 501, `lineCount` 0 / 501; for a statement that is imported; for an unknown statement id; the same command id as a committed page | `bank-statement.page-mismatch` (`fromLine`); `bank-statement.page-mismatch` (`lineCount`); `bank-statement.page-mismatch` (`fromLine`); `bank-statement.not-found` (`statementId`); a duplicate that writes nothing. A person or an agent calling it over REST or MCP: it is not offered (`auth.internal-command`) |
| B118 | PostgreSQL: B110 committed; then the kernel is started again on the same database with limit 300 (a page of 125 lines is about 257 names, one of 250 about 507) | Run the worker | The driver sends `fromLine` 501 with 500, then 250, then 125. The last commits; the next page starts at 626 with 500 again; and so on until imported. Each refused attempt writes nothing. With limit 5 (even one line is about 9 names), the driver stops after `lineCount` 1 and logs a warning; BIG stays importing with lines 501–5,000 held. B124 can still void it (with the limit raised again) |
| B119 | B110 and four pages committed (lines 1–2,500 are entries) | The server stops; it restarts | At start-up the worker finds BIG importing, sends `fromLine` 2,501 and completes it. No line becomes an entry twice: a page that had committed before the stop is a duplicate or refused `page-mismatch` when it is redelivered |
| B120 | B110 committed (importing) | P imports BIG again with the same command id; with a new command id; BIG's lines under id `LHV-BIG-2` | A duplicate that writes nothing; `bank-statement.duplicate` (`statementId`); `bank-statement.duplicate-file` (`statementId`), naming `LHV-BIG-1` (B13, B14 unchanged while importing) |
| B121 | LHV | Simulate the import of BIG; `POST /bank/statements?simulate=true` with BIG's camt.053 | The simulation returns B110's events and writes nothing. The upload's preview lists lines 1–500 with their proposals and `lineCount` 5,000. The upload page shows "Showing the first 500 of 5,000 lines; the others get their proposals when they are imported." / "Näidatakse 5000 reast esimest 500; ülejäänud read saavad ettepaneku importimisel." |
| B122 | LHV | `POST /bank/statements` with BIG's camt.053 | The route commits the import and its nine pages before it answers. The answer: `committed` true, no errors, BIG's hash. The statement is imported, with 5,000 entries. The import's actor is the person; the pages' actor is `bank.statement-pages`, with provenance reason "Continues the import of bank statement LHV LHV-BIG-1" and the statement as source. A file with BIG and S2 (one line `R4501`): S2 is imported after BIG is complete, so S2's line is the duplicate |
| B123 | An inbox item with a camt.053 of two LHV statements, S-A (300 lines) and S-B (400 lines), new bank references | The worker proposes; P confirms; the worker runs | The proposal's footprint is ≤ 1,020. The confirmation is one commit: `bank.import-confirmed`; S-A's `bank.statement-imported` (`importedLines` null) and 300 entries; S-B's `bank.statement-imported` (`importedLines` 200), `bank.statement-lines-held` (`firstLine` 201, 200 lines) and 200 entries. One continuation (`fromLine` 201, `lineCount` 200) completes S-B. The footprint of each plan is ≤ 1,030 |
| B124 | BIG imported (B111), no entry matched or posted | P voids BIG, reason "wrong file" | One commit: `bank.statement-voided` (LHV, `LHV-BIG-1`, reason, `voidedLines` 500) and `bank.entry-voided` for lines 1–500. Status voiding. The worker then sends nine continuations, each with `bank.statement-entries-voided` and 500 `bank.entry-voided`; status void. The void reads `bank.statement-cleared/{company}:LHV:LHV-BIG-1`, not the 5,000 entries, and each of its plans has a footprint ≤ 520. While voiding: importing BIG again is refused `bank-statement.void-in-progress` (`statementId`), and voiding again is refused `bank-statement.already-void`. Once void, importing BIG again is accepted (B110 again, new proposals) |
| B125 | BIG imported; line 3,000's entry matched to PR-1 (B30's way); line 4,000's posted to an account (BP-1) | Void BIG | `bank-statement.has-matched-entries` (`statementId`), suggesting `bank-entry.unmatch`; the message says 2 entries are matched or posted; nothing written. After unmatching line 3,000 and reversing BP-1, the void is accepted (B124) |
| B126 | B124's void committed; line 3,000's page not yet run | `payment.record-received` with `bankEntryId` line 3,000; `bank-entry.match-payment` line 3,000 ↔ PM-1; `bank-entry.post-to-account` line 3,000 | Each refused `bank-entry.not-open` (`bankEntryId` / `entryId`); nothing posted, no number drawn |
| B127 | B110 and two pages committed (lines 1–1,500 are entries, 1,501–5,000 held) | Void BIG | `bank.statement-voided` (`voidedLines` 500) and entries 1–500 voided. Then two void continuations, 501–1,000 and 1,001–1,500; status void. Lines 1,501–5,000 never become entries: an import continuation for 1,501 is refused `page-mismatch`, and the worker sends none |
| B128 | Property, in memory, P random in 1…50 | Random statements of up to 300 lines (repeated bank references, credits with and without references to random open invoices), imported, then pages run to the end; random matches, unmatches, postings, posting reversals and voids between pages | After each sequence: every statement that is not void and has nothing pending has `lineCount` entries; the entries of a statement imported with no commit between its pages equal those of the one-plan import (P = 20,000); each `bank.statement-cleared` row equals the number of its statement's entries that are matched or posted (also after `RebuildProjectionsAsync` and replay); no entry of a void statement is matched or posted after its void; every plan's footprint ≤ 2 P + 20 + the proposal reads of its lines |

### Existing tests that change

Existing tests on `main` are locked. Two of them change, and so this erratum needs `villem-approved`:

- **`tests/NewDay.Modules.Banking.Tests/BankLargeStatementTests.cs`.**
  - It executes BIG as one plan and asserts 5,000 `bank.entry-imported` in that result. No splitting design can keep
    that assertion under the limit.
  - It is rewritten to B112. The import's result has 500 entries; the worker then runs until nothing is pending; the
    test asserts the 5,000th entry open and the statement imported, with the kernel's limit set to 2,000.
  - The class and fact names stay, and so does its intent ("a 5,000-line statement imports on PostgreSQL").
- **`tests/NewDay.Contracts.Tests/InternalCommandContractTests.cs` (IC1).** Its exact list of internal commands gains
  `bank-statement.continue`, as each new internal command does (#505, #549).

Everything else is a new test: B110–B128. B10–B21, B99, BW60–BW67 and the inbox scenarios (inbox-hand-on §2) use statements
of at most 500 lines and keep their givens and assertions. Tests that construct `BankStatementImported` or
`BankStatementVoided` positionally keep compiling and comparing equal, because the new members are optional, last, and
null. The generated contracts and the reference are regenerated (`tools/system-docs.py generate`). The implementation
PR updates `docs/system/components/Modules.Banking.md` (pages, worker, cleared row, measured footprints) and `Web.md`
(the preview note and the statuses).

### Contracts, in one list

- **New command:** `bank-statement.continue` (`ContinueBankStatement`, `[InternalCommand]`).
- **New events:**
  - `bank.statement-lines-held` (stream `bank.statement-lines/…`);
  - `bank.statement-lines-imported` (statement stream);
  - `bank.statement-entries-voided` (statement stream).
- **New optional members:**
  - `importedLines` (`int?`) on `bank.statement-imported`;
  - `voidedLines` (`int?`) on `bank.statement-voided`;
  - `lineCount` on the upload's `StatementUploadPreview`.
- **New error codes:** `bank-statement.page-mismatch` and `bank-statement.void-in-progress`, labelled en and et.
- **New synchronous row:** `bank.statement-cleared`.
- **New statement statuses:** `importing` and `voiding`.
- **Unchanged:** `bank-statement.import` and `bank-statement.void`, the MCP tools and REST routes, `bank-import.*`, and
  every `bank-entry.*` contract.

### Known limits (follow-ups)

- **One line too costly.** A single line whose proposal reads alone exceed the limit cannot be imported.
  - Example: a remittance text with 20 valid reference tokens, each finding many open items.
  - When it is within the import's first P lines, the import is refused `kernel.plan-too-large` and nothing is written,
    as any statement is refused today.
  - When it is later, the statement stays importing (B118) and can be voided.
  - Bounding the proposal reads per page is a follow-up.
- **The period-close warning** (`BankCloseWarnings`, BW70) still reads every entry booked in the period. A month of more
  than about 4,900 bank entries makes `period.close` refused `kernel.plan-too-large`. #318's Known limits already list
  this ("the open sets that banking … reads"); it is not changed here.
- **A refused page waits.** A statement left importing or voiding by a refused page is retried only at the worker's
  next start-up, or when a later event of that statement arrives. A notice to a person is a follow-up.
