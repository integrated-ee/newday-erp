# ADR 0011: Payments, settlements and payment references

Status: accepted for Slice 2 (#67, #163, #86). Date: 2026-11-10. The behaviour is in
`docs/specs/slice-2/payments.md` (Y1–Y83 and its open questions); this records what the spec leaves to the
code.

## Kernel

1. **A synchronous projection key may depend on the event's stream.** `IModuleBuilder.SyncProjection` gets an
   overload whose key function receives the stream the event is appended to, and
   `ModuleCatalog.SyncProjectionsOf` takes that stream. The payment reference index (`payments.reference`)
   is keyed `{company}:{reference}`, and `payments.item-opened` does not carry the company: only the item's
   stream key (`{company}:{document no}`) does. Without the stream, the index of two companies in one tenant
   would mix. The old overload is unchanged; every store passes the stream it already has.
2. **A module can extend another module's record** with related lists and actions
   (`IModuleBuilder.ExtendRecord`). Payments adds *Open items* (`open-item.list`, filter `partyId`) and
   *Record payment* (`payment.record-received`, prefilled `$self` and `$today`) to the sales customer record,
   so sales keeps not knowing payments (spec open question 1). The catalog applies extensions after every
   module registered. Extending a record no installed module registers is skipped with a catalog notice the host
   logs at startup (payments extends purchasing's vendor record, and a distribution may ship payments without
   purchasing; a misspelt name cannot be told apart, so it is a notice too). Reusing a related list id or adding
   an action the record already offers is a catalog problem.

## Payments module

3. **The settlement rule lives in one place** (`Settlements.Settle`): record-received/made with applications,
   apply-payment, apply-credit-memo and the credit memo's own application to its invoice all call it, so the
   base-currency part rule, the refusals and the exchange entry are the same everywhere. The applied item is
   passed in as it stands, which lets a payment be opened and settled in one decision.
4. **Refusal order of an application:** document missing, then party, currency, control account, closed, same
   side; then the amount (invalid, more than open, more than available). A settlement date before any item's
   posting date is reported alongside. Errors of all applications are returned together.
5. **A settlement date is period-checked by payments itself** (same codes and verdict as the kernel's entry
   check), because an EUR settlement posts no lines and the kernel only checks entries (spec open question 7).
6. **Reversals use `JournalEntry.Reverse`.** The payment's entry and a settlement's exchange entry are rebuilt
   from their events (`payments.payment-recorded`, `payments.settlement-applied`) and reversed, so the
   compensating entry is line-for-line the negation of what was posted.
7. **The pack's payment setup is a follow-up step.** It relies on finance registering before payments (finance's
   step reactor runs first); a test pins that order in the distribution. A sync reactor on `countrypack.applied` adds
   `payment-setup.set` (id from `SetupPacks.StepCommandId`, key `payment-setup`) when the company has no setup
   and `payments.pack-setup` answers for the pack; it runs after finance's pack steps, so 3510 and 4510 exist.
8. **The exchange-difference explainer** recognises the settlement's entry by its shape (the applied document's
   number, the control line naming the party with amount = the realised difference, the gain or loss line with
   its negation), so the payment's own entry, which has the same document number, gets no settlement facts.
8a. **The exchange accounts allow direct posting.** `payment-setup.set` refuses an account that does not exist, is
   blocked or allows no direct posting (a control account), like a bank account; a settlement re-checks that the
   account it posts to is not blocked. A missing account refuses any settlement with a difference, including a
   credit memo's own application to its invoice when a rounding difference arises (a USD invoice part-paid at
   another rate): the credit memo is then refused `setup.missing-account`, consistent with Y55 (a difference is
   never dropped or posted elsewhere).
9. **Scopes.** `payment.post` covers `payment.*` and `settlement.*` (the accountant's Bookkeeping permission set
   gets both); `payment-setup.*` is `setup.admin` (spec open question 13).

## Purchases (phase 2, after #66)

10. **Purchasing is wired from the payments side**, in a module of its own, `payments.purchasing`
    (`PurchasePaymentsModule`, in the payments assembly), which a distribution installs after purchasing and payments
    and leaves out without purchasing (its vendor answer reads purchasing's vendors). Contributors open items for
    `purchase.post-invoice` (kind `purchase-invoice`, minus the total on the vendor's payables account, no reference)
    and `purchase.post-credit-memo` (kind `purchase-credit-memo`), and payments answers `payments.party` for vendors
    from the vendor's posting group. The vendor record gets *Open items* and *Record payment* like the customer.
11. **A purchase credit memo applies itself to its invoice** as far as the invoice is open, exactly like a sales
    credit memo (spec Y2, Y3): crediting a paid or part-paid purchase invoice is not refused; what is left stays open
    as a credit with the vendor (#67 review note b).
12. **Customer and vendor lists read the ledger balance** of the rows on the page, as the records do, instead of the
    read models `sales.customer-balances` and `purchasing.vendor-balances`, which folded only invoices and credit memos
    and so disagreed with the records once payments posted (#67 review note a). Those read models are removed. The
    balances of a page come in one read: `ReadScope.BalancesAsync` → `IExplainService.PartyBalancesAsync` →
    `IKernelHistory.SummarizePartyBalancesAsync`, one grouped SQL query over the page's party ids on PostgreSQL (the
    in-memory kernel sums its journal the same way). Supersedes ADR 0008 item 4 and the list part of ADR 0010 item 4.
13. **The Estonian pack goes to version 6** with series PR and PM (version 5 is reserved for CRM, so the two
    branches never collide); its payment setup comes from the `payments.pack-setup` slot, so a company on version 4
    that applies version 6 with payments installed gets exactly PR, PM and `payment-setup.set`.
