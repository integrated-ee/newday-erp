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
- **Four-eyes for vendor bank accounts (#215;** *amended by [second-person-setting](../second-person-setting.md), #1107: a
  company can say that the persons below may be one; the callback stays***).** A pending change can only be confirmed when (1) a person recorded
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

> **Amended by the [#787 erratum](#erratum-for-787-16-dec-2026-a-line-cap-and-files-split-into-parts).**
> `bank-statement.import` refuses a statement of more than 500 lines with `bank-statement.too-many-lines`. The upload
> splits a longer statement of a file into parts of at most 500 lines, and each part is an ordinary statement. B10–B21
> are unchanged.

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
| B59 | — | An agent, a plugin or the system creates a file | `payment-file.needs-person`; nothing written. *[erratum #859]* The person rule is the kernel's now ([ADR 0063](../../adr/0063-person-only-commands.md)), for `payment-file.regenerate` too. It comes before anything is read, so it is the only error, also for a file or bank account that does not exist. A person with no known sign-in time gets `kernel.recent-sign-in-required` (B60: step-up answers first), a follow-up `kernel.step-up-in-follow-up`, and a schedule cannot hold either command |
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
| B80 | V | P runs `vendor.set-callback-phone` `+372 5555 0101` | The bank control record holds callback phone `+37255550101` (spaces, dashes and brackets removed); the vendor record gets no version; an agent, a plugin or the system → `vendor.callback-phone-needs-person` (`phone`); `12ab` or fewer than 7 / more than 15 digits → `vendor.phone-invalid` (`phone`); null clears it; the same number again saves nothing; unknown vendor → `vendor.not-found`. *[erratum #859]* The person rule is the kernel's now ([ADR 0063](../../adr/0063-person-only-commands.md)) and comes before anything is read: an agent gets it as the only error, also for an unknown vendor. A person with no known sign-in time gets `kernel.recent-sign-in-required` (step-up answers first), a follow-up `kernel.step-up-in-follow-up`, and a schedule cannot hold the command |
| B81 | B pending (requested by Q) | P runs `vendor.record-bank-account-callback` (expected version, number `+372 5555 0101`, called at 2026-11-20T09:15Z, outcome *confirmed*, spoke to "Mari") | The control record's pending change (requested by Q at that version) lists the callback (P, `+37255550101`, time, outcome, contact); no vendor version |
| B82 | B pending | Callback to `+37255550199` (not the callback phone); V without callback phone | `vendor.callback-number-not-on-file` (`phoneNumber`) suggesting `vendor.set-callback-phone` |
| B83 | B pending | An agent records a callback; nothing pending; stale version | `vendor.callback-needs-person`; `vendor.no-pending-bank-account-change` (`vendorId`); `vendor.version-conflict` (`expectedVersion`). *[erratum #859]* The person rule is the kernel's now ([ADR 0063](../../adr/0063-person-only-commands.md)) and comes before anything is read: an agent gets it as the only error, also for an unknown vendor, a stale version or with nothing pending. A person with no known sign-in time gets it too (a callback needs no recent sign-in), a follow-up gets `kernel.person-only-in-follow-up`, and a schedule cannot hold the command |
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
- **Four-eyes** (while a second person is required, #1107)**.** Every bank account change that took effect had a requester, a callback recorder (outcome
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
    refuses such a plan. One import now takes at most 500 lines, and the upload splits longer statements into parts.
26. **Batch entries without `AcctSvcrRef`** get the reference `x-` and 20 hex digits of the SHA-256 of their typed fields
    and position, so the same batch in a later statement is recognised as a duplicate. Message ids stay within 35
    characters for any generation.
27. **Vendor invoice index** (`bank.vendor-invoices`) stays one row per vendor: it is a blind fold, so concurrent postings
    for one vendor wait for the row lock but are not rerun; keying it per invoice would remove the lookup it exists for.

## Erratum for #787 (16 Dec 2026): a line cap, and files split into parts

**Status.** Draft by the #787 spec author, 16 Dec 2026, with the design the orchestrator chose. Revised after the
`code-reviewer` spec review of e7b32cd0 and its re-review of 21d32e95. Needs `villem-approved`. Blocks #318.

**Merge order (decided by the orchestrator).** This spec PR goes to main alone. #787's implementation is built on a
branch from `fix/318-period-close-scale` and lands together with #318, in #318's PR, so the limit and the cap arrive at
once.

**The problem.** `bank-statement.import` makes every line its own `bank.entry` stream and writes one
`bank.entry-reference` row per bank reference, all in one plan. The 5,000-line statement of `BankLargeStatementTests` has
a plan footprint of 10,009 names: 5,000 entries, 5,000 reference rows and 9 fixed names (period-close §6, "Measured
footprints" in `docs/system/components/Kernel.md` on the #318 branch). #318's decision 17 refuses any plan above the
limit (default 5,000) with `kernel.plan-too-large`, and wants the default to be at least twice the largest plan. Villem
decided on 16 Dec 2026 to keep the limit and split the large plans.

### Decision 28 (continues "Open questions (decided)")

28. **One statement imports at most 500 lines in one plan. A file with a longer statement is split into parts.**
    - **The cap.** `bank-statement.import` refuses a statement of more than 500 lines with `bank-statement.too-many-lines`.
    - **Splitting.** A pure module helper splits a long statement into ordinary statements of at most 500 lines each.
      The parts balance one after the other, and their ids are `{statement id}~{j}`.
    - **Who splits.** The upload route (the web page and the MCP tool `upload_bank_statement`) uses the helper. It imports
      the parts as consecutive plans, one `bank-statement.import` each.
    - **The inbox.** It refuses a file of more than 500 lines and points to the upload.
    - **Unchanged:** statements of at most 500 lines, every command and event contract, and void.
    - **Why.**
      - Statements of more than 500 lines are rare in practice: a month's statement of a small or mid-sized company.
      - The one other design that splits within the import needs an internal command, a leased worker, three events, two
        statuses and voiding in pages. That is too much machinery for a rare case (see the alternatives).
      - Here the only new contract is one error code, and the only new code is a pure helper, a loop in the upload and a
        tie-break in the statement balance read.
    - **Why 500.** A plan of 500 lines whose lines read nothing for their proposals is 1,010 names: 500 entries, 500
      reference rows and 10 fixed (9 before #773 added the company's open-set row; measured again on 22 Dec 2026). A line that proposes an invoice by its structured reference costs about 4 names
      (entry, reference row, payment reference row, open item), so a plan of 500 such lines is about 2,010.
    - **Within decision 17's rule, for ordinary statements.** Statements like these stay at or under about 2,500 names, so
      the default limit of 5,000 stays at least twice the largest plan.
      - The built-in proposal rule tries up to 20 remittance-text tokens per credit line (`BankProposalFacts.MaxTokens`).
        Each valid token reads a payment reference row and its open items, so a line can cost about 42 names.
      - A plan of many such lines can therefore exceed even the limit (see Known limits). The cap does not bound that
        case.
    - **The cap is a system limit, not a company rule.** Like the plan footprint limit and `stock.too-many-lines`, it
      protects the database. It is not a business decision a company could make differently, so it is a module constant
      and not a replaceable rule slot (ADR 0041).
    - **Reason:** #318 decision 17, Villem 16 Dec 2026, and the orchestrator (#787).

### Rules

- **The cap.** C = 500 lines (a module constant, `BankStatementParts.MaxLines`).
  - **The error.** `bank-statement.import` with more than C lines is refused `bank-statement.too-many-lines`, shaped like
    `stock.too-many-lines`:
    - message "A bank statement imported in one command has at most 500 lines.";
    - field `lines`, rule `document-max-lines`, args `max` 500;
    - suggestion `bank-statement.import`, with the text: "Import it in parts of at most 500 lines: part j has lines
      500(j − 1) + 1 to 500j and the id {statement id}~{j}; part 1 opens at the statement's opening balance and each
      later part at the previous part's closing; part 1 starts on the statement's from date, the last part ends on its
      to date, and every other boundary is the earliest or latest booking date of the part's lines. Or upload the file
      with POST /bank/statements, which splits it so."

    The text states the rule, so an agent that splits gets the parts the upload would make: the same ids and the same
    hashes, so they are caught as duplicates.
  - **When it is reported.** The cap check is the last check of the handler's block that runs only when no earlier
    check failed: the `if (errors.Count == 0)` block of `BankStatementHandlers.Import`, after the balance, duplicate
    statement id and duplicate content checks.
    - It is reported only when every other check passed: none of B16–B17's checks, no blocked bank account, and none of
      that block's own errors (unbalanced, duplicate statement id, duplicate content). It is therefore always the only
      error, and B110's "only `bank-statement.unbalanced`" holds.
    - When it is reported, no per-line read runs. A statement of 1,000 lines with other errors gets those errors and not
      the cap (so IN99 stays as it is).
  - At most C lines, nothing changes (B10–B21).
- **The split helper** (`BankStatementParts.Split`, pure). Its input is one statement as a format read it
  (`BankStatementData`), plus the decimals of its currency.
  - **Whole-statement checks first.** The helper first runs, on the whole statement, every check of
    `bank-statement.import` that reads no state:
    - `bank-statement.id-required`;
    - `bank-statement.dates-invalid`;
    - `bank-statement.line-outside-period`;
    - `bank-statement.amount-invalid`;
    - `bank-statement.unbalanced` (only when the others pass, as in the import).

    Errors are reported under the whole statement's line indices (`lines[4499].bookingDate`). If any check fails, the
    statement is refused as a whole, and no part is formed.
  - **At most C lines.** The result is one part: the statement itself, unchanged, under its own id.
  - **n > C lines.** The result is k = ⌈n / C⌉ parts, in order. Part j is an ordinary statement:
    - id `{statement id}~{j}` (j from 1, no padding);
    - the same IBAN and currency as the file;
    - lines 500(j − 1) + 1 to min(500j, n), in file order, numbered from 1 within the part;
    - opening balance: the file's opening for part 1, otherwise part j − 1's closing;
    - closing balance: its opening plus its lines. The last part's closing therefore equals the file's.
    - period: part 1 starts on the file's from date and part k ends on its to date. Every other boundary is the earliest
      or latest booking date of the part's lines, so every line lies inside its part's period.

    The same statement always splits into the same parts.
  - **Why `~`.** `Uri.EscapeDataString` leaves `~` as it is, so a part's stream key and its record id
    (`{bank account}:{statement id}`, read by `BankReads.StatementStream`) round-trip. A `/` would arrive as `%2F` and
    is not decoded. The import's statement id rule (not blank) accepts `~`.
  - **Decimals.** The route reads them outside a plan, as the import does: from the bank account's currency, with
    `BankRules.Decimals` falling back to 2 when the currency has no precision. So the helper and every part's import
    judge amounts alike.
- **Duplicates.** Each part is imported, and later checked, as an ordinary statement: by its part id (B13) and by its
  own content hash, which the import computes from the part (B14).
  - **Before splitting (only for a statement of more than C lines), the upload checks committed state.** It refuses the
    statement, with no part tried, when:
    - a statement of the bank account under the file's own id exists and is not void: `bank-statement.duplicate`
      (`statementId`);
    - or the whole statement's hash names one that is not void (the `bank.statement-hash` row, `BankStatementHash.Of`
      of the whole statement): `bank-statement.duplicate-file` (`statementId`).

    Each error has the suggestion to void, as in B13 and B14. This catches statements imported whole before the cap,
    which part ids and part hashes cannot match. It is a read outside any plan (see Known limits).
  - A bank reference repeated across parts: the later part's line is a duplicate, because the earlier part is committed
    first. This is exactly as B15 and as one plan.
- **The upload** (`POST /bank/statements`, the web upload page, the MCP tool `upload_bank_statement`).
  - For each statement of the file, in file order, it:
    1. finds the bank account by IBAN, as today;
    2. for more than C lines, runs the pre-check;
    3. runs the helper;
    4. imports the parts one after another, each its own plan.
  - Part j's command id is derived from the tenant, company, the statement's command id (new per request, as today)
    and j. Each import's actor and provenance are the caller's, as today (B99).
  - **The response.**
    - One result per part, each `StatementUploadResult` with `statementId` the part id, `iban`, `bankAccount`,
      `commandId`, `committed`, `errors`, the part's `contentHash`, and `preview` on a simulated upload.
    - A statement within the cap has one result, as today. The file's `contentHash` is unchanged.
    - When the pre-check or the helper refuses, the statement has one result under the file's statement id:
      `bankAccount` the account found, `commandId` null, `committed` false, the errors, the whole statement's
      `contentHash`, no preview. This is the same with `?simulate=true`, because both run before any simulation.
  - **Continuing.** A refused part is listed with `committed` false, and the upload goes on to the next part only when
    that part is already in the books:
    - refused `bank-statement.duplicate-file`: always (the same content is committed under another id);
    - refused `bank-statement.duplicate` (by id): only when the committed statement under that part id has the same
      content hash as the part. The route reads it after the refusal, outside a plan, as the pre-check does: the
      `contentHash` of that statement's `bank.statement-imported`, against `BankStatementHash.Of` of the part.
    - A part refused `bank-statement.duplicate` whose committed statement has another hash is a different statement
      under the same id (a bank that re-issues a statement with more lines, B128). It stops that statement with the
      duplicate error and its void suggestion, so no line is left out silently.

    Any other refusal of a part, or a transient error thrown while running it, also stops that statement:
    - the failed part is listed with `committed` false and its errors. A transient error is a
      `KernelConflictException` that outlasted the kernel's retries, a `TransientResultException` (#318's full lock
      table), a time limit that ran out (`TimeoutException`, not that of a text pattern, #1050) or a database exception
      (`NpgsqlException`), also wrapped or one of several. It is listed as `bank-file.import-failed` (field
      `statementId`, rule `statement-import-runs`), whose text says the part may not have been written and the file
      can be uploaded again;
    - later parts are not tried and not listed;
    - the upload goes on with the file's next statement. If the request was aborted, it stops entirely.

    Any other exception (a bug or a broken kernel invariant) is not caught: the request fails with a server error, as
    the route did before, and the parts already committed stay committed (orchestrator, 16 Dec 2026, after the
    implementation review).
  - **On a retry.** Decision 20 is kept: every upload gets new command ids, so a retry is a new upload, not a duplicate.
    The parts already committed are refused `bank-statement.duplicate` with the same content hash (listed, `committed`
    false), and the upload goes on with the rest. Nothing is imported twice.
  - **Long uploads.** A file of 50,000 lines is 100 plans in one request, and holds its upload slot meanwhile.
    - A client or proxy timeout aborts the request; the route then stops between parts. The part in flight commits or
      not, whole.
    - Uploading the file again finishes it safely.
    - The implementation measures the time per part and records it in `Modules.Banking.md`.
  - **Simulate** (`?simulate=true`). Each part is simulated on its own against committed state, with its preview, and
    nothing is written. As BW60a says for statements of one file, a bank reference repeated across parts is previewed as
    not a duplicate, while the real upload marks it duplicate. Every part is simulated: a part that would be refused
    does not stop the simulation of the next.
- **The bank account's statement balance.** These reads take the account's latest statement that is not void, by end
  date, then the one imported last:
  - `BankReads.BalancesAsync` (BW46);
  - `BankAccountFigures.LatestStatementAsync` (home key figures).

  The tie-break is the account's statement order row (`bank.account-statements`, which moves a statement imported again
  to the end; `BankReads.LastImportedAsync`). With parts, voiding part 3 of BIG and uploading the file again would make
  part 3 (closing 375.00) the "latest" instead of part 10 (1,250.00). **New tie-break:**
  - Of the statements with the latest end date, first take the one imported last, as today.
  - If it is a part, take instead the non-void part of the same base with the highest number among those statements.
  - **A part** is a statement whose id has a last `~` followed, to the end of the id, by a positive integer with no
    leading zero (`[1-9][0-9]*`). Its number is that integer and its **base** is the text before that `~`. So
    `LHV-BIG-1~10` is part 10 of `LHV-BIG-1`, while `A~0`, `A~01`, `A~` and `A~2b` are not parts.

  Statements that are not parts keep today's rule. Both reads look at the newest 20 statements by end date
  (`ListIndexRead` … 20), and parts of one end date sort by id as text (`~10` before `~2`). So the rule is exact for a
  file of up to 20 parts (10,000 lines) ending the same day. Past that, the highest part may fall outside the 20 rows
  read (Known limits).
- **The inbox.**
  - `bank-import.propose` and `bank-import.confirm` first run, for every statement of the file, the checks that read
    nothing per line (bank account by IBAN, B12, B16, B17). If any fails, they refuse with those errors as today, so
    IN99 is unchanged.
  - Only then, if the file has more than C lines in total, they refuse `bank-statement.too-many-lines`:
    - field `statements`, rule `document-max-lines`, args `max` 500;
    - no per-statement import runs.
    - **Propose's suggestion** is `bank-statement.import`, with the text "Upload the file with POST /bank/statements,
      which splits it." It is the handler's own error, so `ImportAll`'s rule of dropping suggestions that name
      `bank-statement.import` (`BankImports.cs` `Suggestion`) does not apply to it.
    - **Confirm's suggestion** is `bank-import.reject`, with the text "Reject the proposal, then upload the file with
      POST /bank/statements." This case arises only for a proposal of more than 500 lines recorded before this
      release.
  - The refusal of propose is recorded on the inbox item as every hand-on refusal is: the first 50 errors and their
    number (decision 3, IN99). The person uploads the file.
  - At most C lines in total: unchanged (IN70–IN80), and the confirm's one plan stays within the bound of a page.
- **The typed command over REST and MCP** (`bank_statement_import`): unchanged, except for the cap. An agent or service
  with a longer statement splits it by the rule in the error's suggestion, or uploads the file.
- **Void** is unchanged and per statement (B20, B21). A part is an ordinary statement. Voiding a split file means voiding
  each of its parts with its own `bank-statement.void`; there is no "void all parts" command or action. A part's void
  reads and appends to at most 500 entries: about 505 names.
- **How footprints are asserted.** A test runs the kernel with `MaxPlanFootprint` set to the bound (the #318 kernel
  API: `PostgresKernelOptions` and the in-memory kernel's option) and asserts that the plan commits. B110 asserts the
  refusal is `bank-statement.too-many-lines` and not `kernel.plan-too-large`.

### Scenarios

Givens: §2's company, bank account LHV and people.

Statement **BIG** of LHV:
- id `LHV-BIG-1`, 1–30 Nov, opening 0.00, credits 2,500.00, debits 1,250.00, closing 1,250.00.
- 5,000 lines. Line i is booked on 1 Nov + (i mod 30) days. It is +1.00 for even i and −0.50 for odd i, with bank
  reference `R{i}` and no other field.

"Footprint" is the plan's distinct names as #318 decision 17 counts them. C = 500.

| # | Given | When | Then |
| --- | --- | --- | --- |
| B110 | LHV; kernel `MaxPlanFootprint` 20 | P runs `bank-statement.import` with BIG; simulates it | Refused `bank-statement.too-many-lines` (`lines`, rule `document-max-lines`, args `max` 500, the suggestion of the rules), not `kernel.plan-too-large`; nothing written. The simulation gives the same. BIG with closing 1,250.01: only `bank-statement.unbalanced`. BIG with every line dated 1 Dec: only the 5,000 `line-outside-period` errors, no cap. With `MaxPlanFootprint` 1,020, a statement of 500 lines commits as B10 (measured target 1,010); one of 501 lines is refused |
| B111 | — | `BankStatementParts.Split` of BIG (decimals 2) | Ten parts, `LHV-BIG-1~1` … `LHV-BIG-1~10`, of 500 lines each: part j has lines 500(j − 1) + 1 to 500j, numbered 1–500. Each part has credits 250.00 and debits 125.00. Openings 0.00, 125.00, … 1,125.00; closings 125.00, 250.00, … 1,250.00. Every part covers 1–30 Nov (each part's lines include both 1 Nov and 30 Nov). Same IBAN and currency. Splitting again gives equal parts. A statement of 500 lines gives one part, equal to itself |
| B112 | — | Split BIG with the closing balance 1,250.01; with line 4,500 booked 1 Dec; with line 3,000 of 0.001 | `bank-statement.unbalanced` (`closingBalance`, naming the computed 1,250.00); `bank-statement.line-outside-period` (`lines[4499].bookingDate`); `bank-statement.amount-invalid` (`lines[2999].amount`). No part. Through the upload, the statement's one result is under `LHV-BIG-1` with `commandId` null, `committed` false and the whole hash, and no plan runs for it |
| B113 | PostgreSQL 17 of its own, default server settings; kernel `MaxPlanFootprint` 1,020 | Split BIG and import the ten parts one after another (`bank-statement.import` each, as `POST /bank/statements` does) | Ten commits (none refused `kernel.plan-too-large`), each `bank.statement-imported` for its part (`lineCount` 500, its balances and hash) and 500 `bank.entry-imported`. 5,000 entries; the last (`BankEntries.Id(…, "LHV-BIG-1~10", 500)`) is open. The same in memory. (The rewritten `BankLargeStatementTests`) |
| B114 | LHV; C with 500 open invoices SI-1001…SI-1500 of 10.00 (references r1…r500, valid in the company's scheme); `MaxPlanFootprint` 2,100 | Import a 500-line statement of credits of 10.00 with structured references r1…r500 | One commit; every entry proposes its invoice (rule `reference`). The measured target is about 2,010 |
| B115 | LHV | Upload a camt.053 of BIG with line 4,010's bank reference changed to `R10` | Line 10 of part 9 (`LHV-BIG-1~9`) is *duplicate* of part 1's line 10, as one plan would give |
| B116 | LHV | `POST /bank/statements` with BIG's camt.053 | 200 with the file's `contentHash` and ten results, `LHV-BIG-1~1` … `~10`, each `bankAccount` LHV, its derived `commandId`, `committed` true, no errors, its part's hash. Ten statements are listed under LHV; their actor is the person, and the file is the provenance source (B99). LHV's statement balance is 1,250.00 on 30 Nov |
| B117 | B116's upload, with a test hook of the route between parts (an internal test seam, not a public option, setting or parameter) that blocks LHV after part 2 commits | The upload goes on | Results: parts 1 and 2 `committed` true; part 3 `committed` false with `bank-account.blocked` (`bankAccount`); parts 4–10 not tried and not listed. After LHV is unblocked, the same file is uploaded again: parts 1 and 2 `bank-statement.duplicate` (`statementId`, `committed` false), and parts 3–10 commit. 5,000 entries in all, none twice. The same when the request is aborted after part 2 commits (the test cancels the request's token from the hook): no answer, parts 1–2 in the books, and the second upload as above |
| B118 | B116 | Upload the same file again; upload BIG's content under statement id `LHV-BIG-2` | Ten results, each `bank-statement.duplicate` (`statementId`); every part is tried. Ten results `LHV-BIG-2~1` … `~10`, each `bank-statement.duplicate-file` (`statementId`), naming `LHV-BIG-1~j` |
| B119 | NOV of LHV: id `LHV-NOV`, 1–30 Nov, opening 0.00, 600 lines (new bank references), uploaded: `LHV-NOV~1` (lines 1–500) and `LHV-NOV~2` (lines 501–600) | The bank exports 1 Nov–15 Dec again under id `LHV-NOVDEC`: the same opening, NOV's 600 lines, then 300 December lines; upload it | The pre-check passes (no `LHV-NOVDEC`; the whole hash is new). `LHV-NOVDEC~1` (lines 1–500: the same lines, opening, from date and end date as `LHV-NOV~1`) is refused `bank-statement.duplicate-file`, naming `LHV-NOV~1`, and the upload goes on. `LHV-NOVDEC~2` (lines 501–900, opening = `LHV-NOV~1`'s closing) commits. Its first 100 entries are *duplicate* of `LHV-NOV~2`'s (B15), and its 300 December entries are open |
| B120 | `LHV-OLD-1`, a 3,000-line statement of LHV imported whole before the cap: seeded with `InMemoryKernel.Seed` as the events that import wrote (`bank.statement-imported` and 3,000 `bank.entry-imported`) | Upload its file; upload its content under id `LHV-OLD-2`; the same with `?simulate=true` | One result under `LHV-OLD-1`: `bank-statement.duplicate` (`statementId`, suggesting `bank-statement.void`), `commandId` null, `committed` false, the whole hash; no part tried. One result under `LHV-OLD-2`: `bank-statement.duplicate-file` (`statementId`), naming `LHV-OLD-1`. Nothing written. With simulate, the same results and no preview |
| B121 | LHV | `POST /bank/statements?simulate=true` with BIG's camt.053 | Ten results, each simulated alone against committed state, each with its preview (500 lines and their proposals), `committed` false; nothing written. With line 4,010's reference `R10` (B115), part 9's line 10 is previewed as not a duplicate (BW60a) |
| B122 | B116 | `bank-statement.void` `LHV-BIG-1~3`, reason "wrong file"; then upload the file again | The void: `bank.statement-voided` and part 3's 500 entries voided (B20); parts 1, 2 and 4–10 unchanged; footprint ≤ 520 (`MaxPlanFootprint` 520). The upload: parts 1, 2 and 4–10 `bank-statement.duplicate`, and part 3 imports again with new proposals. Part 3 is now the statement imported last, yet LHV's statement balance (`bank-account.list`, the record, the home key figures) stays 1,250.00 on 30 Nov: of the parts of `LHV-BIG-1` ending 30 Nov, part 10 is the highest. With part 10 voided instead: 1,125.00 (part 9) |
| B123 | B116 | Read the record `GET /records/bank-statement/LHV%3ALHV-BIG-1~3`; run its void action | The record of part 3 (its stream `bank.statement/{company}:LHV:LHV-BIG-1~3`), with 500 lines, opening 250.00 and closing 375.00; the void action voids part 3 only, as B122. The statement list shows `LHV-BIG-1~1`, `~10`, `~2` … by id as text: cosmetic |
| B124 | An inbox item with a camt.053 of two LHV statements, S-A (300 lines) and S-B (300 lines) | The bank inbox worker proposes | `bank-import.propose` is refused `bank-statement.too-many-lines` (`statements`, rule `document-max-lines`, args `max` 500, suggesting the upload). It is recorded on the item (decision 3, IN99); nothing imported. With S-B of 200 lines (500 in total), the proposal and the confirmation are as IN70 and IN71: one commit, footprint ≤ 1,030 (`MaxPlanFootprint` 1,030). IN99 (1,000 lines all outside the period) keeps its 1,000 line errors and no cap error |
| B125 | A pending proposal of a 600-line file recorded before this release (seeded as its `bank.import-proposed`) | P confirms it | `bank-statement.too-many-lines` (`statements`), suggesting `bank-import.reject` ("Reject the proposal, then upload the file with POST /bank/statements."); nothing written. Rejecting it is accepted, and the upload imports the file in two parts |
| B126 | — | An agent calls the MCP tool `bank_statement_import` with BIG; the MCP tool `upload_bank_statement` with BIG's camt.053 | The first: B110's refusal, with the splitting rule in the suggestion. The second: B116 |
| B127 | PostgreSQL 17 of its own | Two `POST /bank/statements` with BIG's camt.053 at the same time | Each part is committed by exactly one of them; the other's result for it is `bank-statement.duplicate` with the same content hash, and that upload goes on. A part whose run throws `KernelConflictException` after the kernel's retries stops that upload's statement there: that response lists fewer than ten results, the last with the thrown error, and the test accepts it. Uploading the file again then completes it. In the end: 5,000 entries, none twice; LHV's statement balance 1,250.00 |
| B128 | `LHV-X` of LHV: 1–30 Nov, opening 0.00, 700 lines (new bank references), uploaded: `LHV-X~1` (lines 1–500) and `LHV-X~2` (lines 501–700) | The bank re-issues `LHV-X` with 1,400 lines (1 Nov–31 Dec: the same opening, the same 700 lines first, then 700 more); upload it | The pre-check passes (no statement `LHV-X`; the whole hash is new). `LHV-X~1` (lines 1–500: the same lines, opening and period as before) is refused `bank-statement.duplicate` with the same content hash, and the upload goes on. `LHV-X~2` (lines 501–1,000) is refused `bank-statement.duplicate` (`statementId`, suggesting `bank-statement.void`): the committed `LHV-X~2` has another hash. The statement stops there: two results, `LHV-X~3` not tried and not listed; nothing written. After `LHV-X~2` is voided (B20), the same upload lists `LHV-X~1` duplicate and commits `LHV-X~2` and `LHV-X~3`: 1,400 live entries, none left out, none twice |

### Existing tests that change

Existing tests on `main` are locked. These change, and Villem approves them with this spec:

- **`tests/NewDay.Modules.Banking.Tests/BankLargeStatementTests.cs`.** It imports BIG as one command, which B110 now
  refuses.
  - It is rewritten to B113: split by the helper, ten parts imported one after another, with `MaxPlanFootprint` 1,020,
    and the 5,000th entry open.
  - Its class, fact name and intent ("a 5,000-line statement imports on PostgreSQL") stay.
- **`tests/NewDay.Modules.Banking.Tests/BankReadTests.cs`, BW43 (line 189).** It gives a 2,000-line statement `BIG`
  through `Given`, a command.
  - Instead, the statement is seeded with `InMemoryKernel.Seed`: the `bank.statement-imported` and the 2,000
    `bank.entry-imported` that import wrote before the cap, with the same derived ids and fields and no proposals.
  - The three postings still go through `Given`. Every assertion stays.
- **`KeyFiguresVolume.Commands` in `tests/NewDay.Modules.Reporting.Tests/KeyFiguresReadCostTests.cs` (line 59).** It is
  used by HK60 (line 105) and by HK61 and the other PostgreSQL read-cost tests in `KeyFiguresPostgresTests.cs` (lines
  134 and 168).
  - At factor 10, its one October statement `S-10` has 1,500 lines. The helper now yields it as three part imports,
    `S-10~1` … `S-10~3`, so the generator returns three commands where it returned one. At factor 1 (150 lines) nothing
    changes.
  - The unmatched entries stay 1,500, and the statement balance stays the last part's closing (the tie-break above).
  - HK60's bound (states ≤ small + 20) and HK61's bound are expected to hold with two more statement rows. If they do
    not, the test author reports it rather than loosening a bound.

Searched and unchanged:
- IN99 (`HandOnReviewTests.cs` line 403): its 1,000 bad lines are reported before the cap.
- The other bank tests: the property tests make at most 3 lines; HK26 makes 152; the demo generator's daily statements
  are small.
- `InternalCommandContractTests` (no new internal command) and the contract snapshot tests other than the regenerated
  files.

Everything else is new (B110–B128). B10–B21, B99, BW60–BW67 and IN70–IN80 are unchanged.

### Generated text and system documentation that change

- **The error code.** `bank-statement.too-many-lines` is new, labelled en and et (*Statement has too many lines* /
  *Väljavõttel on liiga palju ridu*), with its next-step text.
- **The upload route's description** (`BankRoutes.UploadStatement`) says that a statement of more than 500 lines is
  split into parts `{id}~{j}` imported one after another, and that the response has one result per part. It flows into
  `contracts/openapi.json` and `contracts/mcp-tools.json` (`upload_bank_statement`).
- **The doc comment of `ImportBankStatement`** (into the reference) states the cap. The MCP tool
  `bank_statement_import`'s description is generated without doc comments, so an agent learns of the cap from the
  refusal and its suggestion (B126).
- **The doc comments of `StatementUploadResult`**: `StatementId` is the part's id; `CommandId` is null when no import
  was issued (a pre-check or helper refusal).
- **Documentation.**
  - `tools/system-docs.py generate` regenerates the reference.
  - `src/NewDay.Modules.Banking/skill.md`, if it tells agents how statements come in.
  - `docs/system/components/Modules.Banking.md`: the cap, the helper, the upload loop, the tie-break, and the measured
    footprints and times.
  - `Web.md`: the upload lists one result per part.
  - `Modules.Documents.md` only names `bank-import.propose` and needs no change.

### Alternatives considered

- **Pages within the import.** This was the first draft of this erratum (commit f71b6a0c), not chosen.
  - **How it works.**
    - `bank-statement.import` keeps any length, decides the whole statement in its first commit and turns the first 500
      lines into entries.
    - A new `bank.statement-lines-held` event keeps the rest.
    - An internal `bank-statement.continue` imports the rest, 500 lines at a time. The upload route and a new leased bank
      worker run it.
    - A void of more than 500 entries also goes in pages, guarded by a new per-statement count of cleared entries. That
      needs #318's key-from-state projection overload. While voiding, matching is refused.
    - There are new statuses, `importing` and `voiding`.
  - **What it gives.** One statement stays one statement, and every caller (typed command, MCP, inbox) handles any
    length with no protocol.
  - **Why not.**
    - The cost: an internal command, a worker with a lease and a start-up sweep, three events, two optional event
      members, two statuses, paged voids, and changes to the clearing commands.
    - All of that serves statements over 500 lines, which are rare. Splitting only the file needs none of it.
  - **When to reconsider.** It remains the route if one statement per file ever matters: a bank that requires the
    statement to be kept whole, or callers who cannot split.
- **The inbox confirm runs the parts.** Confirm would only record the confirmation for an over-cap file, and
  `BankInboxWorker` would import the parts as consecutive plans.
  - **Rejected.** The whole file in one commit (decision 3, IN71) would end for those files, and the worker would gain a
    second kind of event to react to.
  - The inbox refusal plus the upload covers the rare case.
- **A host route that wraps confirm.**
  - **Rejected.** It is a new route, and a confirm through the generated command or the MCP tool would still stop at the
    cap.
- **A cap of 1,000 or 2,000 lines.**
  - **Rejected.** When every line proposes, a plan is about 4,010 names at 1,000 lines and about 8,000 at 2,000.
  - The first breaks decision 17's rule that the default limit is at least twice the largest plan; the second is refused
    outright.
- **Stopping a file at its first refused part, duplicates included.**
  - **Rejected.** The content hash leaves the statement id out. So a bank's overlapping re-export under a new id can make
    an early part `duplicate-file` (B119).
  - That would block the later parts for ever.
- **Going on past every `bank-statement.duplicate`, whatever its content.**
  - **Rejected.** A bank that re-issues a statement under the same id with more lines (B128) would have its changed
    parts skipped. Their new lines would be missing from the books, and only a refusal in the results would show it.
  - The hash comparison continues only past parts that are truly in the books.
- **Part ids with `/`.**
  - **Rejected.** `/` is escaped to `%2F` in stream keys and record routes, and the statement record read does not
    decode it.
- **The end of the balance chain as the same-day tie-break** (the statement whose closing is no other's opening).
  - **Rejected.** It would also change the pick for statements that are not parts. The part rule touches only parts.
- **The caller splits every statement into parts, with header and part commands** (an import "in parts" as one
  statement).
  - **Rejected.** It needs new commands, an "incomplete statement" state, and a resume protocol for every caller.
  - The parts here are ordinary statements, so nothing new is needed.
- **Retries as true duplicates** (the file's command id derived from the file's hash).
  - **Rejected.** It reverses decision 20: uploading the same file again is refused, not answered as a retry.
  - The part-id duplicate rule already makes a retry safe.
- **Kernel reactors.**
  - **Rejected.** Sync reactor follow-ups count towards the same plan (decision 17).
  - `IAsyncReactor` has no host delivering it (`AsyncReactorDispatch` is not wired).
- **Re-sending the same command with a cursor**, as `cost.settle-cycle` does (manufacturing decision 67).
  - **Rejected.** It would re-send the whole payload for every page, and it conflicts with B13.
- **Fewer names per line** (grouping entries into page streams, or bucketing the reference index).
  - **Rejected.** It changes the entry model that every `bank-entry.*` command and read uses.
  - Bucketing alone still leaves one stream per entry.

### Known limits (follow-ups)

- **Statements imported whole before the cap.**
  - The upload's whole-statement pre-check reads committed state outside a plan. An upload racing with another import of
    the same pre-cap statement can pass it. Only such statements can be missed: parts are always caught by their own ids
    and hashes, also under concurrency (B127).
  - Voiding such a statement of more than about 4,990 lines is refused `kernel.plan-too-large`. That needs the limit
    raised for the void, or the paged design.
- **Part id collisions.** A bank's own statement id of the form `{id}~{j}` collides with a part id. The later import is
  refused `bank-statement.duplicate`, never imported silently.
  - With the same content hash it is the same statement, already in the books, and the upload goes on.
  - With another hash the upload stops that statement at the colliding part, as in B128: the refusal is listed with its
    void suggestion, later parts are not tried, and the person sees it in the results. Nothing is skipped silently.
  - A bank's own id of that form also counts as a part for the same-day balance tie-break.
- **Expensive parts.** A part of 500 lines whose proposal reads exceed the limit is refused `kernel.plan-too-large` at
  that part, and the upload stops that statement there. This takes more than about 10 distinct names per line, for
  example credit lines whose remittance texts carry many valid reference tokens (up to 20 a line).
  - A remittance text is payer-controlled, so a payer could build such a part.
  - Bounding the proposal reads per plan is a follow-up.
- **Balance read limit.** The same-day tie-break sees the newest 20 statements. For a file of more than 20 parts ending
  the same day (more than 10,000 lines), the account's statement balance may come from a part below the highest.
- **Inbox files over 500 lines** are uploaded by a person; the inbox does not import them.
- **The period-close warning** (`BankCloseWarnings`, BW70) reads one row per company and no entry stream (#773): how many
  entries each bank account has open on each booking date (`bank.open-entry-counts`, #867). Cleared entries cost the
  close nothing (`BankCloseOpenSetPostgresTests` closes a month of 542 entries under a footprint limit of 150), and the
  row grows with the booking dates that have open entries, not with the entries. Every command that opens or clears an
  entry rewrites the row: at 20,000 and 50,000 open entries a single post took 8–15 ms with it and 7–12 ms without it
  (measured 22 Dec 2026; `docs/system/components/Modules.Banking.md`, Known limits). An app server of the previous
  release that still commits during a rolling deploy does not count the entries it imports and does not take off those
  it clears. A count can then be too low, or gone with its warning, or too high, also after such an entry is cleared by
  this release, until the projections are rebuilt (#826).
