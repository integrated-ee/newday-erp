# ADR 0027: Bank postings, amount ranges and a pack larger than one plan's steps

Status: accepted for #370 (spec `docs/specs/bank-web.md`). Date: 2026-12-02.
Decided by the implementer under the delegation of 5 Nov; Villem reviews afterwards.

**Context.** #370 lets a person clear a bank entry by posting it to G/L accounts, reverse that posting, see the bank in
lists and records, and filter lists by an amount. The spec settles the behaviour; a few choices of how are made in code.

**Decision.**

1. **A posting stores the journal it posted.** `bank-entry.post-to-account` saves a record `bank.posting/{company}:{no}`
   (`BankPostingJournal`: the journal lines as posted, with their dimensions and texts, and the tax lines) in the same
   commit. `bank-entry.reverse-posting` negates exactly those lines on its own date (the VAT lines' tax date is the
   reversal's), under the same number, whatever account names, dimension values or tax categories say since. The record
   is never restored (`record.restore` is refused for it, as for bank accounts).
2. **The own bank account and the vendor.** A line on the entry's own bank account's G/L account is refused
   (`bank-entry.own-bank-account`, BW10a): it would cancel the bank line and clear the entry without booking anything;
   another bank account's G/L account is a transfer and stays allowed. A named vendor's snapshot (name, registration and
   VAT numbers, address) and VAT treatment, read at posting, ride on `bank.entry-posted-to-account` (sealed with the
   vendor's document key, as a purchase invoice's) and on its reversal, and the VAT return builds the line's party from
   them (BW79): an EU vendor's reverse charge counts in KMD box 6, a domestic vendor's purchase in INF B. Without a vendor
   the party is null. An optional `vendorDocumentNo` (at most 50 characters) rides along and is what the annex lists;
   without it the annex lists the posting's number and the return (and its preview, the simulation) warns
   `vat.bank-posting-without-vendor-document`. A reversal is its own tax document, kind `bank-posting-reversal` under the
   posting's number, counted negative like a credit memo, so a posting reversed in the month leaves no annex row of its
   own and the threshold counts what stands. *Follow-up:* a reversal copies the vendor snapshot the posting record kept;
   after the vendor's personal data is erased during retention both hold the erased placeholder (the posting event's
   snapshot is sealed with the same key), so the reversal cannot do better than the posting.
3. **Control accounts by the setup as it is.** The bank keeps the codes of the customer and vendor posting groups and
   the tax categories a company created (three synchronous rows folded from finance's creation events) and reads each
   one's current state at posting: a receivables, payables or VAT account it names now is refused. (The ledger's
   journals keep the stricter "ever named" rule of month-end G19.)
4. **VAT on bank postings through the tax engine.** The engine gives the category, treatment, rate on the booking date,
   accounts and errors; the inclusive split (`tax = round(amount × rate / (100 + rate))`) is the bank's, per line, as
   purchases round per line. Exempt and other treatments record the base with rate 0 and book nothing. The direction is
   always purchase: a money-in line with a category is a purchase refund (BW79a). In a foreign currency each line is
   converted on its own, the rounding cent goes to the contra line with the largest absolute amount in the entry's
   currency (the first on a tie), and a tax line's accounting base is the sum of its converted contra lines after that
   cent, so the return's base equals the ledger.
5. **Uncleared counts from list index partitions.** The entry index keeps every open entry also under
   `{company}|open-statement:{id}` and `{company}|open-account:{code}`; the statement and bank account lists and records
   count those partitions. The cost is the number of open entries, not of all entries.
6. **Amount ranges in the kernel.** `[RangeFilter]` may mark a `decimal` member. `QueryDefinition.AmountRanges` names
   them; REST takes `?{field}From=` / `?{field}To=` as invariant decimal text (anything else is 400
   `query.invalid-filter`) into `QueryRequest.AmountRanges`; `ListPaging.Keep` checks them; list cursors are bound to
   their values (`-12.40` and `-12.4` alike).
   The web filter bar shows two number boxes for a range on a money, decimal or integer column.
7. **`countrypack.apply` counts the steps that would run.** The plan runner takes 100 steps; a pack's apply refused a
   pack of more than 99 steps even though only the steps for records the company lacks run. Estonian pack version 11
   (series BP) has 100 steps, of which a new company runs fewer than 99. The apply now refuses only when the steps that
   would run exceed 99 (same code `countrypack.too-large`). The headroom is pinned by `EstonianPackHeadroomTests`: a new
   company runs 84 of the 100 steps, so an in-company `company.create` (13 steps with its periods), the apply and the
   pack take 98 of the plan's 100 steps. Two more steps that a new company runs need a split pack or a larger plan.
8. **Downloads are record metadata.** `RecordReadDefinition.Downloads` (`RecordDownload`) becomes `records[].downloads`
   in the UI metadata; the record view shows a button per download, hidden by `hideWhen`.
9. **The upload preview simulates each statement on its own.** `POST /bank/statements?simulate=true` runs one
   `kernel.Simulate` per statement of the file against the committed state, as the real upload issues one command per
   statement: one statement's refusal never hides or changes another's preview, and statements of one file never see
   each other (an entry that repeats an entry of an earlier statement of the same file previews as new and becomes a
   duplicate at import). Nothing is written and no file is stored.
10. **The lines' currency.** `bank-entry.post-to-account` takes an optional `currency`, which the entry record prefills
   with the entry's currency so the form shows the line amounts in it; another currency is refused
   (`bank-entry.currency-mismatch`, whose text now covers payments and postings). A line description has at most 200
   characters (`bank-entry.description-too-long`).
11. **Settlement allowance per tax line of a document.** A posting and its reversal are documents of two kinds, so the
   VAT settlement counts their tax lines apart by kind, number and line; a reverse-charge line's deductible and
   self-assessed amounts stay one tax line. The reversal carries the posting's exchange rate and lines, so its booked
   amounts count the same document lines.

**Consequences.** Bank postings are documents of kind `bank-posting` for the VAT return (the tax returns module
references the bank module). A posting never names a party on a journal line, so party balances stay the open items'.
