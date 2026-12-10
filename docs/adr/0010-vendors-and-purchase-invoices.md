# ADR 0010: Vendors, purchase invoices and credit memos

Status: accepted for Slice 2 (issues #66, #60 vendor part, #58 vendor posting groups). Date: 2026-11-10.

The purchase-side twin of ADR 0007. The spec `docs/specs/slice-2/purchases.md` (open questions 1–15) records the
product decisions; this ADR records only what was decided in code beyond them.

1. **Vendor invoice numbers are unique through a synchronous projection.** `PurchaseInvoicePosted` is folded into the
   row `purchasing.vendor-invoice-no/{vendorId}:{SHA-256 hex of the trimmed upper-case number}` (kernel `SyncProjection`), whose
   state lists our invoice numbers. `purchase.post-invoice` reads the row and each invoice it lists, and refuses when
   one of them belongs to this company and vendor and is not credited. Two concurrent postings of the same number
   change the same row, so the kernel's phase-2 read check reruns the later one, which then sees the first
   (P25 under concurrency). A concurrent credit memo changes the invoice stream the check read, so it reruns too.
   Events carry no company, so the row key has none; a row may list documents of several companies and the reader
   checks each in its own company. The same pattern keys vendor credit memo numbers
   (`purchasing.vendor-credit-memo-no`, P46). Neither row adds an event to the posting, so a posting still emits only
   its document events. The key is a hash so its length never depends on user text (a long escaped number once broke
   the PostgreSQL key index), and vendor numbers are capped at 50 characters after trimming
   (`purchase-invoice.vendor-invoice-no-too-long`, `purchase-credit-memo.vendor-credit-memo-no-too-long`).
2. **The posting rule** is ADR 0007 item 5 with purchase signs: payables line first (credit, the vendor as party), then
   expense lines grouped by account and dimensions (text `{no} {account name}`), then per tax category, rate and tax
   date the deductible line and, for reverse charge, the self-assessed line (text `{no} {category} {rate}%`). The
   payables line balances the entry, so it is net plus charged tax converted line by line; self-assessed tax is never
   owed to the vendor. A posted tax line keeps the index of both journal lines, and explain returns the same facts for
   either.
3. **Bank account status on the vendor record.** The vendor record has a field `bankAccountChange` (`none` /
   `pending`), so the generic record view can offer Confirm and Reject only while a change is pending and the request
   only while none is (record actions compare one field with one value). The confirm and reject actions prefill the
   record version, which the confirmation requires (P17).
4. **The vendor balance** on the record is minus the ledger balance of the vendor's party (what is owed, positive,
   open question 13); the list reads the read model `purchasing.vendor-balances` (invoices plus, credit memos minus)
   *(superseded by ADR 0011 item 12: the list reads the ledger)*.
5. **Dev permission sets gain new patterns.** The dev seed now adds the patterns a permission set lacks to an existing
   set (never removes one), so a dev database seeded before Slice 2 gives the accountant `vendor.*` and `purchase.*`.
   The dev web build and the default web scope ask for `vendor.write` and `purchase.post`. A consequence: a seeded
   pattern removed from a dev permission set by hand comes back on the next restart (dev tenant only).
6. **The dev seed upgrades the pack, then adds the demo vendors**: `EstonianDemoCompany.CurrentPackPlan` after the
   company plan (`countrypack.already-applied` is logged as up to date), and `DemoVendorsPlan` after the demo data.

Not built: the full two-person rule for bank accounts and a callback to a number on file (#215, waits for the policy
engine #32); payments and settlement (#67); everything under "Not in this slice" in the spec.
