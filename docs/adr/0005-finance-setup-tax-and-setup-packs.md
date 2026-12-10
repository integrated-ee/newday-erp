# ADR 0005: Finance setup, tax engine and setup packs

Status: accepted for Slice 1 (issues #57, #58, #160, #165, #64). Date: 2026-11-05.

Decisions made in code that the design doc and the Slice 1 spec do not spell out.

1. **`company.create` carries the new company's id; periods are the kernel's.** Identity runs
   `company.create` tenant-wide with an empty company in the context, so the new company's id is in
   the payload (it is the command's subject, like a customer id), and the context's company must be
   empty or that id. Accounting periods are a kernel rule (`period.*`, `Periods.Calendar`), and a
   kernel command acts on the context's company. So when `company.create` runs in the new
   company's context it also emits `company.fiscal-year-opened`, and a sync reactor adds twelve
   `period.open` steps (ids derived from company and month) to the same plan. Run tenant-wide, it only
   creates the company; `company.open-fiscal-year` then opens the year in the company. Fiscal years
   start in the month of the company's `FiscalYearStart` and must adjoin the years already open (no
   gaps), so earlier years can be added for migrated history. Handlers have no clock, so the caller
   passes `FiscalYearStart`. Other modules, and identity's company check (identity ADR item 11),
   should read whether a company exists from `FinanceStreams.Company`.
   **Decided (#194 item 15, built in ADR 0007 item 11):** the gateway runs a single `company.create` in the
   new company's context. Background: through identity today, `company.create` always runs tenant-wide, so a
   new company has no periods, and so no posting-date restriction, until `company.open-fiscal-year`
   runs. Either the host and agents always follow `company.create` with `company.open-fiscal-year` in
   the company, or identity runs `company.create` in the new company's context (then the year opens in
   the same plan). The tenant-wide creation event is also stored with an empty company id.
2. **Finance streams are keyed by company.** The kernel's streams are per tenant, so every finance
   stream key starts with the company id (`finance.account/{company}:{no}`). `FinanceStreams` is
   the one place that builds them; other modules (customers, sales) use it to read setup.
3. **Codes are uppercase.** Account numbers, dimension, posting group, tax category and pack codes
   are 1–20 characters of `A–Z 0–9 . - _`. They are part of stream keys, so a code
   is validated before any read that uses it.
4. **Contract names follow the slice spec** (`company.create`, `account.create`,
   `posting.set-general-setup`, `tax.create-category`,
   `countrypack.apply`): the prefix names the record, not the module, and all are registered by
   `FinanceModule`.
5. **Master data versions are the event stream.** `account.update`, `posting.update-customer-group`,
   `posting.set-general-setup` and `tax.update-category` emit the whole new version with its
   version number; an update that changes nothing emits nothing. `account.update` takes an optional
   `ExpectedVersion` against lost updates from stale forms.
6. **Dimension set ids are content hashes.** A set id is the first 63 bits of SHA-256 over the
   values ordered by dimension code, so a pure handler computes it without a counter and replays
   give the same id. A posting registers a set the first time it is used
   (`dimension.set-registered`); a hash collision is refused (`dimension.set-collision`), never merged.
7. **Posting setup model.** A customer's one posting group decides its receivables account and is
   also the business group of the general posting setup (business group × product group → sales
   and purchase account). Tax accounts live on the tax category. `PostingSetup` and `TaxEngine`
   return the account or a typed `setup.*` error that suggests the command that fixes the setup.
   Not built yet: vendor and item posting groups, and a tax setup matrix that picks a line's tax
   category from the customer's and the item's groups (sales lines name the category for now).
8. **Tax engine extension points are chained; each company uses its own country's rules.** The design
   doc listed an "exclusive VAT-rate provider slot". An exclusive slot is global to the server, so two
   country packs could not be installed side by side. Villem decided on 5 November 2026: each company
   uses the tax provider of its own country pack. `finance.tax-rate` and `finance.tax-point` are
   chained: the core answers from the category's data (dated rate table, tax point rule, report
   code) and a localization refines only the answers for its own country's companies. Rates and tax
   point rules are data the pack applies, so the Estonian pack needs no provider today.
9. **A setup pack is one command plus a same-transaction reactor.** `countrypack.apply` records
   `countrypack.applied`; a sync reactor asks the `finance.setup-pack` slot for the pack and adds
   one follow-up command per record the company does not have yet. Simulating the command lists
   every record as its own step; executing commits all or nothing. Step command ids are derived
   from company, pack, version and step key. A record that exists is skipped, so pack data merges
   with tenant changes without overwriting them, and a newer pack version adds only what is new.
   A tax category step brings its whole rate table to a new company; for a company that already
   has the category, the builder adds one rate step per row, so missing rows (including rows a later
   pack version adds) arrive without overwriting the company's own rows. A plan is limited to 100
   steps by the plan runner, so a pack has at most 99 (`countrypack.too-large` otherwise); the
   Estonian pack has 76; a new company runs 61 of them (62 plan steps with the apply command).
   The limit is per plan: a pack applied in the same plan as an in-company `company.create` (13
   steps with the periods) has 86 steps left, and a larger one fails with the kernel's plan-length
   error rather than `countrypack.too-large`.
10. **A credit memo reverses at the invoice's rate.** `TaxLineRequest.RateDate` lets a credit memo
    read the rate for the original invoice's tax date while its own dates decide its tax date (and
    period), so a credit memo across a rate change reverses exactly what was charged.
11. **Number series are the kernel's.** A pack defines its series with the kernel's
    `number-series.define`, per company. A series defined in a plan can be drawn from by later plans,
    not by later steps of the same plan, so the first invoice comes after the pack is applied.
12. **Labels are attributes on the records.** Following the contracts generator (#188), every finance
    command and its fields carry `[Label("en", …)]` and `[Label("et", …)]`, so the generated schemas,
    MCP tools and UI metadata have both languages from the one record. The Estonian *language* is not a
    country term; the design doc's "Estonian translation" in the localization column now lives on the
    records. Enum members have no labels yet (the attribute cannot
    target enum fields), so the UI shows the raw kebab-case value; the curated en/et texts are kept
    on issue #57 until the generator supports them.
13. **Dev demo company.** In Development and Testing, with the kernel configured and
    `Identity:SeedDevTenant` on, the server seeds the Estonian demo company
    (`0d000000-0000-4000-8000-0000000000c1`, the company identity assigns `accountant@dev` to) in
    the dev tenant: `company.create` in the company's context and `countrypack.apply` in one plan
    (`EstonianDemoCompany.Plan`, 75 steps). On later starts the same plan is a duplicate; in a later
    year it opens the fiscal years since, so the demo company can always post on today's date.
