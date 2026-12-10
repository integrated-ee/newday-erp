# ADR 0007: Customers, sales invoices and credit memos

Status: accepted for Slice 1 (issues #60, #65; decision #194 item 15). Date: 2026-11-05.

Decisions made in code that the design doc and the Slice 1 spec do not spell out.

1. **A Sales module, separate from Finance.** `NewDay.Modules.Sales` (module `sales`) holds customers and
   the sales documents; it reads finance setup through Finance's public lookups (`PostingSetup`,
   `TaxEngine`, `DimensionSets`, `ExchangeRates`); the only finance event it emits is the dimension set
   registration `DimensionSets.Resolve` hands back for a set used the first time. Customers live
   here because sales is their first user; vendors will live with purchasing. Contract names follow the
   spec: `customer.*` (scope `customer.write`) and `sales.*` (scope `sales.post`). Both scopes already
   existed in `ScopeCatalog.Default`, and the dev role "Accountant" already allows them.
2. **Customers are versioned master-data records** (ADR 0006, master data; kernel part 2, #29). The
   customer is a record of category `sales.customer` (`sales.customer/{company}:{id}`): `customer.create`
   saves version 1, `customer.update` saves the whole new state, and every save is a version in the
   kernel's change log, which is the customer's history (actor, time, command, before and after).
   `customer.restore-version` is the customer-scoped form of the kernel's `record.restore-version`: it reads
   the old version with `GetVersion` and saves its data as a new version (history kept, design rule 4).
   `CustomerState.Version` is the record version, so the data of a restored version equals the old one
   except for that number, and an `ExpectedVersion` check guards forms against lost updates. A save that
   changes nothing saves nothing. The kernel's generic `record.restore-version` is refused for customers
   (`customer.restore-through-customer-command`), because it would save the old version number. Customer changes publish no events (ADR 0006 item 4). Optional texts that
   are blank are stored as null; on update, null keeps a field and an empty text clears it. *(Reversed
   by slice-1-hardening H8–H10, #231, 10 Nov 2026: on `customer.update` a member left out keeps its value
   and an explicit JSON null clears it — registration number, VAT number and address become empty, payment
   terms fall back to the 14-day default of ADR 0009 item 6; an empty text still clears. The command
   carries presence with `Optional<T>` (given or left out), read by its JSON converter at the contract
   boundary, so the handler stays pure and the schema stays "nullable, not required". In C# a left-out or null argument
   keeps; `Optional.Of(value)` sets and `Optional.Clear<T>()` clears. The same holds for `vendor.update` and
   `contact.update`. Audit records stored before this change hold commands whose null meant "keep"; read back
   now, such a null would read as "clear". No production data exists, so none is migrated.)*
3. **Payment terms are days on the customer.** *(Amended by ADR 0009 item 6: optional on `customer.create`,
   14 days when left out.)* `PaymentTermsDays` (0–999); due date = document date +
   days, in calendar days. There is no business-day calendar or payment-terms master record yet
   (`payment-terms.*` is reserved under `setup.admin`); an invoice may give its own due date.
4. **Invoice lines name their product group and tax category** (issue #57's note: until a tax setup
   matrix picks them from the customer and item groups).
5. **Posting rule.** One entry per document. Lines, in order: receivables (index 0, debit the total, the
   only line with a party, `customer:{id}`), then revenue lines grouped by account and dimensions, then
   tax lines grouped by tax account, category, rate and tax date, each group in order of first
   appearance; zero lines are left out. Line amount = quantity × unit price, rounded half away from zero
   to the currency's precision; tax is calculated and rounded per line by the tax engine (V3), then summed
   per group. The document's VAT date is the earliest tax date of its lines; a tax line carries its own tax
   date when it differs from the posting date. Grouping matches the spec's three lines in V1.
6. *(Amended by ADR 0009 item 4: every line now has a text — receivables `{number} {customer}`, revenue
   `{number} {product posting group descriptions}`; amended again by ADR 0024: receivables read `{number}` only, the
   customer named by the line's `PartyRef`.)* **Line texts are not English.** Entries have no description (the document number identifies them),
   receivables and revenue lines have none, and a tax line reads `{number} {tax category name} {rate}%`
   (e.g. `SI-1 Standardmäär 24%`), the category name coming from the country pack in the company's
   statutory language. Nothing from the document or its caller is copied into a description (ADR 0002
   item 9); the category name is setup data that only `setup.admin` changes.
7. **Foreign currency.** Currencies are finance master data: `currency.create` (code, name, precision)
   and `currency.set-exchange-rate` (base currency per one unit, dated, up to 10 decimals; a later date
   starts a new rate, the same date replaces). The invoice uses the rate valid on its **posting date**
   (spec V7). Tax is calculated in the document currency, as the customer sees it; each revenue and tax
   line is converted at the rate and rounded, and the receivables line balances the entry, so the
   entry always balances in the base currency and the receivables line keeps the document total as its
   source amount. `ExchangeRates.Lookup` reads the rate as a value, so a rate set for another date does
   not rerun an invoice.
8. **Number series SI and SC.** The module draws from series codes `SI` and `SC`
   (`SalesNumberSeries`), which a country pack defines per company; a company without them is refused
   by the kernel (`kernel.unknown-number-series`). A sales setup record to choose other series comes later.
   Posted documents are streams keyed by their number (`sales.invoice/{company}:SI-1`, escaped as a URI
   data string so a prefix such as `2026/` works), so a credit memo and explain find an invoice by its number.
   Quantities and unit prices stay below 10^12; a document whose sums or conversions would still overflow a
   decimal (a very large exchange rate, many huge lines) is refused `invoice.amount-too-large`.
9. **Credit memo = full reversal.** `sales.post-credit-memo` credits one invoice in full, once
   (`invoice.already-credited`), never dated or taxed before the invoice (`credit-memo.before-invoice`). Its
   lines are the invoice's lines, and it reverses exactly what the invoice charged: the rates, tax amounts,
   treatments and tax accounts stored on the invoice and the invoice's exchange rate, even if the rate table
   was changed afterwards (a back-dated rate must not leave a balance). So the entry is the invoice's entry
   negated line by line and the customer's balance from the invoice returns to zero. Its own
   dates decide its tax date and period: its event keeps the invoice's lines unchanged (with the invoice's
   tax dates), while its tax lines, its VAT date and the tax dates on its journal lines are the credit
   memo's (the category's tax point rule on the credit memo's dates), and its tax line texts carry its own
   number (`SC-1 …`). The invoice's stream records `sales.invoice-credited`.
   Partial credit memos come with document lines of their own.
10. **Explain of a tax line (E2)** is the sales module's `ILineExplainer`: the posted document's event
    lists its tax lines with the index of the journal line each posted to, and the explainer returns
    `tax.category`, `tax.treatment`, `tax.rate` and `tax.valid-from` (sourced to the tax category's
    stream, its dated rate table), `tax.date`, `tax.base` (base currency) and, for a foreign document,
    `tax.document-base`.
11. **`company.create` through the gateway opens the first fiscal year (#194 item 15).** The decision was
    to run `company.create` and `company.open-fiscal-year` for the new company as one plan. A plan has one
    context, and `company.create` run in the new company's own context already opens the first fiscal
    year in the same plan (ADR 0005 item 1), so that is how it is built: a command implementing
    `ICreatesCompany` (Kernel.Abstractions; Finance's `CreateCompany`) that is the only command of a plan
    runs in the new company's context. Authorization is unchanged (tenant-level). A longer plan keeps the
    caller's context, because its other steps were authorized for the caller's company only. This also
    stores the creation event and audit record with the new company's id instead of an empty one.

Not built: vendors, contacts and employees (#60 continues); a customer's currency, blocking, credit limit
and bank accounts; partial and free-standing credit memos; copy document and recurring templates (#65
continues); read models such as a customer's invoice list (#28).
