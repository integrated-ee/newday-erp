# VAT category from the item (issue #216)

**Goal.** A document line's VAT category comes from what is sold or bought, not from the person typing the line:
one customer or vendor buys different kinds of products with different VAT (Villem, 10 Nov 2026). The product
posting group (and, once items exist in release 2, the item) carries a **default tax category**; the party only
switches the *treatment* (domestic, EU, outside the EU), never the rate class. A line may still name its own
category. This is Business Central's *Def. VAT Prod. Posting Group* on a Gen. Prod. Posting Group, with the VAT
business posting group reduced to a party VAT treatment and a mapping the country pack ships.

**Status.** Draft by the test author for the orchestrator, 10 Nov 2026. The decisions below are the
orchestrator's (logged on #194); Villem reviews afterwards. Amends ADR 0005 item 7 ("sales lines name the category
for now") and ADR 0007 item 4. **Amended 30 Nov 2026** with the review fixes of PR #268 (#194 item 59, "refuse rather
than guess"): decisions 11-15 and scenarios T34-T43 added; decision 5, T5-T7, T12, T17, T29, T30 and open question 7
changed. **Amended 1 Dec 2026** (#194 item 84, second opinion on item 68): decision 13 lets a purchase row map an
exempt category to an exempt one; scenarios T44 and T45 and open questions 15 and 16 added.

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command · **Then** events, journal lines
(debit positive) or a typed error (`code`, field). Every posting scenario is also simulated: the simulation returns
the same events and lines, including the defaulted categories, and writes nothing (design rule 3).

Test data, beside customer C (DOMESTIC, `EE100000001`) and vendors V and W of `slice-1.md` and
`slice-2/purchases.md` (C and V with treatment `domestic`): customer **N** "Nordic Design AB" (posting group EU, VAT
no `SE556677889901`, treatment `eu`); customer **X** "Example Inc" (posting group FOREIGN, registration number
`C-4471901`, no VAT number, treatment `non-eu`); customer **P** "Jane Doe" (posting group FOREIGN, a private person:
no registration or VAT number, treatment `non-eu`); vendor **W** as in the purchases spec but with treatment `eu`;
vendor **Z** "Globex LLC" (posting group FOREIGN, treatment `non-eu`).
Accounts and categories from the Estonian pack.

## Decisions

1. **The product side decides the category.** A product posting group has an optional `defaultTaxCategory`
   (versioned with the group: `posting.create-product-group` and `posting.update-product-group`; on update a member
   left out keeps, an explicit null clears, as in slice-1-hardening H8). The category must exist.
2. **`taxCategory` is optional on every line that has one**: sales invoice lines, quote lines (create and update) and
   purchase invoice lines. Credit memos have no lines of their own (full reversal) and copy the invoice's.
3. **Line category = the line's own category ?? map(party treatment, direction, the product group's default).**
   A category given on the line is final: it is never mapped (the person or agent chose it, e.g. Estonian VAT on a
   service to an EU business that is tied to Estonian property).
4. **Purchase lines get an optional `productGroup`.** A purchase line names its G/L account, which stays the expense
   account; the product group is only the source of the default category. This is BC's purchase line of type G/L
   Account, which carries a Gen. Prod. Posting Group. BC also defaults that group from the G/L account card; that
   is open question 4, not built here. A purchase line with neither a category nor a product group is refused
   `tax.category-required`, so today's purchase lines (category given) post as before.
5. **The party side switches the treatment.** Customers and vendors get `vatTreatment`: `domestic`, `eu` or `non-eu`
   (core codes of `PartyVatTreatment`, country-neutral: "eu" names the customs and VAT union the company belongs
   to, not a country). *(Amended 30 Nov, #194 item 59.1.)* On create it must be stated: left out or null is refused
   `customer.vat-treatment-required` / `vendor.vat-treatment-required` (field `vatTreatment`, rule
   `vat-treatment-required`, suggesting the create command with a treatment), and the generated contract marks it
   required on `customer.create` and `vendor.create` (the C# member stays nullable, so a typed caller that passes
   null gets the same typed error). On update a member left out (or null) keeps it. A record stored before this
   change has **no** treatment (it reads as null, never as `domestic`; nothing is migrated) until a person sets one
   with `customer.update` / `vendor.update` (T35, T36). The web's create forms preselect `domestic` (T30). `eu` needs
   a VAT number on the party
   (`customer.vat-number-required` / `vendor.vat-number-required`, field `vatNumber`) on create, on update and when an
   update clears the VAT number; checking the number in VIES is a later agent step, not here. The treatment is
   independent of the posting group (open question 6).
6. **The mapping is company setup data the pack ships.** `tax.set-treatment-mapping` (scope `setup.admin`) sets the
   whole mapping of one non-domestic treatment: rows of (direction, category, optional product group → effective
   category). For a line, a row naming its product group wins over a row for any group; the direction must match.
   The domestic treatment has no mapping (the default applies as it is; `tax.treatment-invalid`, field `treatment`).
   A defaulted line of a non-domestic party with no matching row is refused `tax.no-treatment-mapping` on the
   line's `taxCategory`, suggesting `tax.set-treatment-mapping` (or naming the category on the line): a wrong
   default would charge the wrong VAT silently, so there is no "keep the category" fallback.
7. **Pure resolution, recorded reads.** The posting (and quote) handler resolves the category with
   `TaxCategoryDefaults.Resolve` from reads of the party, the product group and the mapping; no defaulter rewrites
   the command, so the audit keeps what the caller gave (`taxCategory` null) and a change of the group or mapping
   between phase 1 and phase 2 reruns the posting (K7).
8. **Posted lines record the effective category and its source.** `PostedSalesLine`, `PostedPurchaseLine` and
   `QuotedLine` gain an optional `taxDefault` = (product group, its default category, the party's treatment) when the
   category was defaulted; null means "set on the line", which is also what every line posted before this change
   did. `PostedPurchaseLine` also records the line's `productGroup`. Old events read unchanged; nothing is migrated.
9. **Explain** of a tax line adds `tax.category-source` (`product-group`, `line`, or `mixed` when the tax line groups
   lines of both kinds) and, when every line of it was defaulted from one group: `tax.product-group` (source: the
   group's stream), `tax.default-category` and `tax.party-treatment` (source: the party's record).
10. **The Estonian pack, version 7**, adds the tax category **OUTSIDE-SCOPE** (treatment outside the scope, 0%, no
    Estonian VAT, reported separately; its return code comes with #64), sets SERVICES and GOODS to default STANDARD
    and ships the mapping below (open questions 1 and 3 included). The category is the usual `tax-category:{code}`
    step; the defaults and mappings are their own steps (`product-group-tax-default:{group}`,
    `tax-treatment-mapping:{treatment}`), skipped when the company already has a default on the group or a mapping
    for the treatment, so a company's own setup is never overwritten and a company on version 6 gets exactly these
    five steps.
11. **No treatment, no default** *(30 Nov, #194 item 59.1)*. A line without a category for a party that has no
    treatment (stored before this change) is refused `customer.vat-treatment-required` /
    `vendor.vat-treatment-required` on the line's `taxCategory` (rule `vat-treatment-required`), suggesting
    `customer.update` / `vendor.update`; nothing is guessed. A line that names its category posts as before (it is
    never mapped, so it needs no treatment), and a credit memo copies its invoice's lines whatever the party has now.
12. **Outside the scope only for a business** *(30 Nov, #194 item 59.3; VAT law for Villem to confirm)*. A defaulted
    line whose mapped category has the treatment *outside the scope* (core `TaxTreatment.OutsideScope`, e.g. the
    Estonian OUTSIDE-SCOPE) resolves only for a party with a registration number or a VAT number. For a party with
    neither (a private person) it is refused `tax.business-party-required` on the line's `taxCategory` (rule
    `outside-scope-needs-business`), suggesting `customer.update` (to add the number if it is a business); otherwise
    the line names its category: for a private person outside the EU Estonian VAT may apply, so a person decides.
    The rule is core and country-neutral (it reads the category's treatment, not its code), so the pack's rows and
    its version 7 content do not change. Other mapped categories (e.g. EXPORT, zero-rated) need no number.
13. **Mapping rows are validated** *(30 Nov, #194 item 59.4)*. On `tax.set-treatment-mapping` (and so on the pack's
    mapping steps): a **sales** row's effective category must not be one the company self-assesses: a reverse-charge
    category with a reverse-charge payable account (e.g. RC-PURCHASE, RC-EU-GOODS) is refused
    `tax.mapping-category-invalid` (field `rows[i].effectiveCategory`, rule `sales-no-self-assessed-reverse-charge`);
    a reverse-charge category without one (EU-SERVICES: the seller charges none, the buyer self-assesses) stays
    valid. A **purchase** row is checked by treatment first, then by accounts *(1 Dec, #194 item 84 and the review of
    #268)*. If the row's category has the treatment normal or reverse charge, its effective category must be normal or
    reverse charge too; if the row's category is *exempt* (core `TaxTreatment.Exempt`), the effective category may be
    exempt or normal or reverse charge; any other combination (a zero-rated or outside-the-scope category on either
    side, or a normal category mapped to an exempt one) is refused `tax.mapping-category-invalid` (rule
    `purchase-needs-deductible-account`), **whatever accounts the categories have**: STANDARD → EXEMPT or STANDARD →
    ZERO stays refused even after someone gives EXEMPT or ZERO a deductible account (`tax.update-category` accepts
    it), because a taxable service bought abroad must be self-assessed and would otherwise escape it. ZERO → ZERO
    stays refused (zero rating is the seller's treatment of its own supply; bought from abroad, the same goods are an
    acquisition the buyer self-assesses, or import VAT). A normal or reverse-charge effective category then needs a
    deductible account (rule `purchase-needs-deductible-account`; EU-GOODS, EXPORT, OUTSIDE-SCOPE and ZERO are
    refused already by treatment). **Exempt to exempt** needs no tax account: an exempt service bought from abroad
    (KMS §16: insurance, financial services; everyday cases are Stripe, bank and insurance fees) stays exempt, there
    is no input VAT to deduct and nothing is self-assessed (EMTA's KMD box 6 covers only services taxed at 24% or 9%).
    It needs exactly what a domestic exempt purchase needs today: no deductible and no reverse-charge payable account
    (the pack's EXEMPT has none); the line posts only its expense account and the payable. The rule reads treatments,
    not codes, so it stays country-neutral (open question 16). Sales rows are unchanged.
    *(30 Nov, review of #268)* A purchase row's reverse-charge effective category also needs its reverse-charge payable
    account (rule `purchase-needs-reverse-charge-payable-account`), so a missing account is caught when the mapping is
    written rather than on every posting. The checks run only when a mapping is written (`tax.set-treatment-mapping`,
    so also the pack's mapping steps): changing a category's accounts later does not recheck the mappings that use it.
14. **Group defaults are plain categories** *(30 Nov, #194 item 59.4)*. A product group's `defaultTaxCategory` must be
    a category with treatment normal, zero-rated or exempt; reverse charge or outside the scope (they depend on the
    party, which the mapping decides) is refused `posting.default-category-invalid` (field `defaultTaxCategory`, rule
    `normal-zero-or-exempt`) on create and update.
15. **An EU party has a foreign VAT number** *(30 Nov, #194 item 59.5)*. The Estonian pack (not the core, design rule
    8) validates `customer.create/update` and `vendor.create/update`: a party whose resulting treatment is `eu` and
    whose resulting VAT number starts with `EE` (ignoring case and leading spaces) is refused
    `localization.ee.eu-party-estonian-vat-number` (rule `eu-needs-foreign-vat-number`, with a suggested command) on
    `vatTreatment` when the command sets the treatment to `eu`, and on `vatNumber` when it gives an `eu` party an
    `EE` number. An Estonian VAT number makes the party domestic for Estonian VAT.

| Treatment | Direction | Category | Product group | Effective category |
| --- | --- | --- | --- | --- |
| eu | sales | STANDARD, REDUCED-9, PRESS | SERVICES | EU-SERVICES (seller charges none; buyer reverse-charges) |
| eu | sales | STANDARD, REDUCED-9, PRESS | GOODS | EU-GOODS (0%, intra-EU supply) |
| eu | purchase | STANDARD | SERVICES | RC-PURCHASE (self-assessed 24%) |
| eu | purchase | STANDARD | GOODS | RC-EU-GOODS (self-assessed 24%, 15th of the following month) |
| non-eu | sales | STANDARD, REDUCED-9, PRESS | SERVICES | OUTSIDE-SCOPE (0%, place of supply abroad) |
| non-eu | sales | STANDARD, REDUCED-9, PRESS | GOODS | EXPORT (0%) |
| non-eu | purchase | STANDARD | SERVICES | RC-PURCHASE |
| eu | sales | STANDARD, REDUCED-9, PRESS | PRODUCTS | EU-GOODS (pack version 22, with inventory) |
| eu | purchase | STANDARD | PRODUCTS | RC-EU-GOODS (pack version 22, with inventory) |
| non-eu | sales | STANDARD, REDUCED-9, PRESS | PRODUCTS | EXPORT (pack version 22, with inventory) |

A cell listing several categories is one row per category (the eu mapping has 8 rows, the non-eu mapping 7). The
PRODUCTS rows (amended by [ee-products-vat-mapping](ee-products-vat-mapping.md), #599) are the GOODS rows with the
group changed, added after version 7's rows only where the inventory module (and so PRODUCTS) exists: the eu mapping
then has 12 rows, the non-eu mapping 10. An existing company gets them through a guarded Modifying step a person
accepts, only while its mapping is exactly version 7's.

Not mapped on purpose (the line must name the category, or the defaulted line is refused `tax.no-treatment-mapping`):
goods bought from outside the EU (open question 2: import VAT is on the customs declaration); ACCOMMODATION
(accommodation in Estonia is taxed where the property is, so Estonian 13% applies whoever the guest is; a row would
zero it silently); purchases at a reduced rate (RC-PURCHASE and RC-EU-GOODS self-assess at the standard rate, which
would be wrong for 9% goods; open question 9); PRODUCTS bought from outside the EU (as GOODS); and any product group
the pack does not ship (a company-made group, goods or services, is mapped by the company).

## 1. Setup

| # | Given | When | Then |
| --- | --- | --- | --- |
| T1 | Pack applied | `posting.create-product-group` CONSULTING "Konsultatsioon", `defaultTaxCategory` STANDARD | `posting.product-group-created` with the default; state version 1 with it. Unknown category → `tax.category-not-found` (`defaultTaxCategory`); left out → no default |
| T2 | CONSULTING with default STANDARD (version 1) | `posting.update-product-group` with `defaultTaxCategory` REDUCED-9 / left out (description changed) / explicit null / STANDARD again | Version 2 with the whole group and REDUCED-9 / the default kept / the default cleared / nothing emitted |
| T3 | Pack applied | `tax.set-treatment-mapping` eu with rows | `tax.treatment-mapping-set` (version 1, the rows); same rows again → nothing; other rows → version 2. Unknown category → `tax.category-not-found` (`rows[i].category` or `rows[i].effectiveCategory`); unknown product group → `posting.group-not-found` (`rows[i].productGroup`); two rows with the same direction, category and group → `tax.mapping-duplicate` (`rows[j]`); treatment domestic → `tax.treatment-invalid` (`treatment`) |
| T4 | Any | `TaxCategoryDefaults.Resolve` | The line's category when given (never mapped, no `taxDefault`); otherwise the group's default for `domestic`, the mapped category for `eu`/`non-eu`; errors `tax.category-required` (no category, no group), `posting.group-not-found` (group has no record; on the line's `productGroup`, suggesting `posting.create-product-group`), `tax.no-default-category` (suggesting `posting.update-product-group`), `tax.no-treatment-mapping` (suggesting `tax.set-treatment-mapping`) |

## 2. Parties

| # | Given | When | Then |
| --- | --- | --- | --- |
| T5 | — | `customer.create` C with `domestic` / N with `eu` and a VAT number / X with `non-eu` and no VAT number / `eu` without a VAT number | `domestic` / `eu` / `non-eu` / `customer.vat-number-required` (`vatNumber`) with a suggested command; nothing saved. *(30 Nov)* Without `vatTreatment`: T34 |
| T6 | C (domestic, VAT no `EE100000001`), N (eu) | `customer.update` C to `eu` together with VAT no `SE556677889901` / N leaving `vatTreatment` out / N clearing its VAT number / C stored before this change | Version 2 `eu` / kept / `customer.vat-number-required` (`vatNumber`) / reads with no treatment (T35). *(30 Nov)* C to `eu` keeping its `EE` number: T37 |
| T7 | — | The same for `vendor.create` and `vendor.update` | The same with `vendor.vat-number-required` |
| T34 | — | `customer.create` C without `vatTreatment` (left out, or null) / `vendor.create` V the same | `customer.vat-treatment-required` / `vendor.vat-treatment-required` (`vatTreatment`, rule `vat-treatment-required`, a suggested command); nothing saved; simulated the same (decision 5) |
| T35 | C and V stored before this change (state without `vatTreatment`) | Read; `customer.update` C renaming it (treatment left out); then `customer.update` C with `domestic` | No treatment (null), not `domestic`; the rename keeps no treatment; then `domestic` (decision 5) |
| T37 | Estonian pack; C (domestic, `EE100000001`); N (eu, `SE556677889901`) | `customer.create` with `eu` and VAT no `ee 100000009` / `customer.update` C to `eu` / `customer.update` N with VAT no `EE100000009` / the same for vendors / `customer.create` with `eu` and `SE556677889901` | `localization.ee.eu-party-estonian-vat-number` on `vatTreatment` / on `vatTreatment` / on `vatNumber` (rule `eu-needs-foreign-vat-number`, a suggested command, nothing saved) / the same / created `eu` (decision 15) |

## 3. Sales invoices

| # | Given | When | Then |
| --- | --- | --- | --- |
| T8 | C | V1 with both lines' `taxCategory` left out (SERVICES) | Exactly V1's journal (1200 434.00, 3000 −350.00, 2410 −84.00); each posted line STANDARD 24% with `taxDefault` (SERVICES, STANDARD, domestic); the simulated event the same; the step's command keeps `taxCategory` null |
| T9 | C | A SERVICES line naming REDUCED-9 | 9%, `taxDefault` null (set on the line) |
| T10 | N | 3 × 100.00 SERVICES and 2 × 500.00 GOODS, no categories | Lines EU-SERVICES and EU-GOODS, rate 0, tax 0; 1200 debit 1300.00, 3000 credit 1300.00, no VAT line; `taxDefault` (SERVICES, STANDARD, eu) and (GOODS, STANDARD, eu) |
| T11 | N | A SERVICES line naming STANDARD | STANDARD 24%: a category on the line is never mapped |
| T12 | X (registration number `C-4471901`); the company's own group CONSULTING with default STANDARD (setup FOREIGN × CONSULTING → 3000) | GOODS 1 × 1000.00 without category; SERVICES 3 × 100.00 without category; CONSULTING without category; CONSULTING naming ZERO | EXPORT 0%, total 1000.00; OUTSIDE-SCOPE 0%, 1200 debit 300.00, 3000 credit 300.00, no VAT line, `taxDefault` (SERVICES, STANDARD, non-eu); `tax.no-treatment-mapping` (`lines[0].taxCategory`) suggesting `tax.set-treatment-mapping`; ZERO posts with `taxDefault` null |
| T13 | CONSULTING without a default (setup DOMESTIC × CONSULTING → 3000) | A CONSULTING line without category; a line of a group with no record and no category | `tax.no-default-category` (`lines[0].taxCategory`) suggesting `posting.update-product-group`; `posting.group-not-found` (`lines[0].productGroup`). Naming the category on the CONSULTING line posts |
| T14 | SI-1 posted with SERVICES defaulting to STANDARD | SERVICES default changed to REDUCED-9; then the same invoice again | SI-1's stream and state unchanged; SI-2's line REDUCED-9 9% (`taxDefault` default REDUCED-9) |
| T15 | C | One plan: change SERVICES' default to REDUCED-9, then the invoice | The invoice uses REDUCED-9 (the in-plan version) |
| T16 | SI-1 to N with defaulted lines (EU-SERVICES); then N set to domestic and SERVICES' default changed | `sales.post-credit-memo` SI-1 | SC-1's lines are SI-1's: EU-SERVICES with the same `taxDefault`; its entry is SI-1's negated |
| T17 | `sales.invoice-posted`, `purchase.invoice-posted`, `posting.product-group-*` events and customer and vendor states stored before this change | Read; replay | Lines read with `taxDefault` (and purchase `productGroup`) null; groups without a default; parties *(30 Nov)* without a treatment (T35); replay rebuilds identical state |
| T32 | N; X; the group's default changed to a reduced rate | 2 × 500.00 without category: N with SERVICES at PRESS or REDUCED-9; N with GOODS at REDUCED-9 or PRESS; X with GOODS at REDUCED-9; X with SERVICES at PRESS | EU-SERVICES; EU-GOODS; EXPORT; OUTSIDE-SCOPE: each 0%, tax 0.00, total 1000.00, no VAT line, `taxDefault` (the group, the reduced category, the treatment) |
| T33 | N; SERVICES' default changed to ACCOMMODATION | A line without category; a line naming ACCOMMODATION | `tax.no-treatment-mapping` (`lines[0].taxCategory`), nothing posted; ACCOMMODATION 13% (13.00 on 100.00), `taxDefault` null |
| T36 | C stored before this change (no treatment) | V1 with the categories left out; V1 as it is (categories named); a quote with R27's lines without categories; after `customer.update` C with `domestic`, V1 without categories | `customer.vat-treatment-required` (`lines[0].taxCategory`, rule `vat-treatment-required`) suggesting `customer.update`, nothing posted (simulated the same); V1 exactly (`taxDefault` null); the quote refused the same way; posts as T8 (decision 11) |
| T38 | P (non-eu, no registration or VAT number); X (registration number); X2 (non-eu, VAT number only) | SERVICES 3 × 100.00 without category to P; GOODS 1 × 1000.00 without category to P; SERVICES naming STANDARD to P; SERVICES without category to X2; a quote to P with a SERVICES line without category | `tax.business-party-required` (`lines[0].taxCategory`, rule `outside-scope-needs-business`) suggesting `customer.update`, nothing posted; EXPORT 0% (zero-rated needs no number); STANDARD 24% 72.00, `taxDefault` null; OUTSIDE-SCOPE 0%; the quote refused the same way (decision 12) |
| T18 | C: SI-1 with both lines defaulted, SI-2 naming STANDARD on both, SI-3 with one of each | `explain` the 2410 line of each | SI-1: `tax.category-source` `product-group`, `tax.product-group` SERVICES (source: SERVICES' stream), `tax.default-category` STANDARD, `tax.party-treatment` domestic (source: C's record); SI-2: `line` and no product-group facts; SI-3: `mixed` and no product-group facts |

## 4. Purchase invoices

| # | Given | When | Then |
| --- | --- | --- | --- |
| T19 | V (domestic) | P21 with `productGroup` GOODS and no category on both lines | P21's journal exactly (2100 −421.60, 4000 300.00, 4100 40.00, 1310 81.60); lines STANDARD with `taxDefault` (GOODS, STANDARD, domestic) and `productGroup` GOODS; expense accounts as named on the lines |
| T20 | V | A line with neither category nor product group; a line naming an unknown product group | `tax.category-required` (`lines[0].taxCategory`); `posting.group-not-found` (`lines[0].productGroup`) |
| T21 | W (eu) | P27 with SERVICES and no category; P28 with GOODS and no category | RC-PURCHASE: P27's lines (2100 −200.00, 4100 200.00, 1310 48.00, 2411 −48.00); RC-EU-GOODS: P28's lines and VAT date 15 Nov |
| T22 | Z (non-eu) | SERVICES without category; GOODS without category | RC-PURCHASE (1310 / 2411 48.00 on 200.00); `tax.no-treatment-mapping` (`lines[0].taxCategory`) |
| T23 | PI-1 of T21 | Credit it after W became domestic | PC-1 copies PI-1's categories and `taxDefault`; entry negated |
| T44 | W (eu), Z (non-eu); the company's own product group FINANCE "Finantsteenused" with default EXEMPT; the `eu` and `non-eu` mappings set to the pack's rows plus a purchase row EXEMPT → EXEMPT (any group) | W: a FINANCE line 1 × 25.00 to 4500 (card processing fees) without category and a SERVICES line 1 × 200.00 to 4100 without category; Z: a FINANCE line 1 × 120.00 to 4500 (insurance) without category; V (domestic): the same Z line naming EXEMPT | W: the FINANCE line EXEMPT, rate 0, charged and self-assessed tax 0.00, `taxDefault` (FINANCE, EXEMPT, eu); the SERVICES line still RC-PURCHASE; 2100 −225.00, 4500 25.00, 4100 200.00, 1310 48.00, 2411 −48.00 (the reverse charge only on the hosting). Z: EXEMPT with `taxDefault` (FINANCE, EXEMPT, non-eu), tax 0.00, total 120.00, 2100 −120.00 and 4500 120.00 only (no 1310, no 2411), no tax line with an amount or an account; V's invoice posts the same lines (an exempt purchase from abroad books as a domestic one). Simulated the same (decision 13, #194 item 84). The KMD boxes are #295's: an exempt purchase lands in neither box 6 nor 7 there |
| T39 | V stored before this change (no treatment) | P21 with `productGroup` GOODS and no categories; P21 as it is (categories named); after `vendor.update` V with `domestic`, P21 without categories | `vendor.vat-treatment-required` (`lines[0].taxCategory`, rule `vat-treatment-required`) suggesting `vendor.update`, nothing posted; P21 exactly; P21 as in T19 (decision 11) |

## 5. Quotes

| # | Given | When | Then |
| --- | --- | --- | --- |
| T24 | C; N | `sales.create-quote` with R27's lines without categories | C: lines STANDARD with `taxDefault`, totals 350.00 / 84.00 / 434.00; N: EU-SERVICES, tax 0.00, total 350.00 |
| T25 | Accepted quote with a defaulted line and a line naming REDUCED-9 | Invoice from the quote (R37) | The decided command's lines carry `taxCategory` null and REDUCED-9 (as the quote was given); the invoice's lines STANDARD with `taxDefault` and REDUCED-9 without |
| T40 | The quote of T25 | Read the quote record; its "Create invoice" action prefills the invoice form | Each record line has `taxCategory` = the category named on the quote line (null for the defaulted line; hidden) and `effectiveTaxCategory` = the category it got (STANDARD, REDUCED-9; shown, labelled "Tax category" / "Maksukategooria"); so the prefilled invoice lines carry REDUCED-9 on the named line and no `taxCategory` on the defaulted one, which the invoice then defaults itself (T25, T31) (#194 item 59.6, open question 7 (b)) |

## 6. Estonian pack

| # | Given | When | Then |
| --- | --- | --- | --- |
| T26 | New company EE | `countrypack.apply` | Pack version 7; OUTSIDE-SCOPE exists (treatment outside the scope, every rate 0%); SERVICES and GOODS at version 2 with default STANDARD; mappings `eu` and `non-eu` exactly as the table above (no ACCOMMODATION row); no `domestic` mapping |
| T27 | A company on version 6 | Apply the current pack | Exactly the five new steps run (OUTSIDE-SCOPE, two defaults, two mappings); a company that had set SERVICES' default to REDUCED-9 itself keeps it, and an existing `eu` mapping is kept. A company on version 2 (before the product groups) gets the groups, their defaults and both mappings |
| T28 | — | Build | The fingerprint of version 7 is pinned; the demo company plan (company, periods and pack in one plan) still fits in 100 steps |
| T41 | Pack applied | `tax.set-treatment-mapping` eu with a sales row STANDARD → RC-PURCHASE / a sales row STANDARD → EU-SERVICES / a purchase row STANDARD → EU-GOODS / a purchase row STANDARD → RC-EU-GOODS; the pack's own mappings | `tax.mapping-category-invalid` (`rows[0].effectiveCategory`, rule `sales-no-self-assessed-reverse-charge`), nothing saved / set / refused (rule `purchase-needs-deductible-account`) / set; the pack applies unchanged (decision 13) |
| T45 | Pack applied | `tax.set-treatment-mapping` `eu` and `non-eu`, each with a purchase row STANDARD → RC-PURCHASE (SERVICES) and one of: a purchase row EXEMPT → EXEMPT (any group) / EXEMPT → EXEMPT for FINANCE only / ZERO → ZERO / STANDARD → EXEMPT / a sales row EXEMPT → EXEMPT | Set (version 2, the rows as given) / set / `tax.mapping-category-invalid` (`rows[1].effectiveCategory`, rule `purchase-needs-deductible-account`), the pack's mapping kept / refused the same / set (sales rows have no account rule). Country-neutral data in the Finance tests the same: EXM → EXM valid, ZER → ZER and STD → EXM refused, also when EXM or ZER has a deductible account (by treatment, not accounts); an `eu` purchase line of a group defaulting to EXM resolves to EXM with its `taxDefault`; with EXM → RCP for FIN beside EXM → EXM for any group, a FIN line gets RCP and another exempt group's line EXM (the group row wins) (decision 13, #194 item 84) |
| T42 | Pack applied | `posting.create-product-group` CONSULTING or `posting.update-product-group` SERVICES with `defaultTaxCategory` RC-PURCHASE / EU-SERVICES / OUTSIDE-SCOPE / STANDARD / ZERO / EXEMPT | `posting.default-category-invalid` (`defaultTaxCategory`, rule `normal-zero-or-exempt`), nothing saved, three times; then created or updated (decision 14) |
| T43 | A new demo company | The demo company, demo data and demo vendors plans | The three demo customers and Kontoritarbed OÜ are `domestic`; Cloudware Ltd (EU posting group, `IE6388047V`) is `eu`, so its SERVICES lines default to RC-PURCHASE (#194 item 59.2) |

## 7. Contracts and UI

| # | Given | When | Then |
| --- | --- | --- | --- |
| T29 | The command records | Generate contracts | `taxCategory` is not required on the lines of `sales.post-invoice`, `sales.create-quote`, `sales.update-quote` and `purchase.post-invoice`; purchase lines have an optional `productGroup` (reference `product-posting-group`); `customer.create/update` and `vendor.create/update` have a `vatTreatment` with options `domestic`, `eu`, `non-eu`, labelled en and et, *(30 Nov)* required on create and optional on update; the product group commands an optional `defaultTaxCategory` (reference `tax-category`); `tax.set-treatment-mapping` is a command; the posted-document events' lines have an optional, nullable `taxDefault` |
| T30 | Customer and vendor forms and records | Open | The VAT treatment is a select of the three options (en/et labels); *(30 Nov)* the `customer.create` and `vendor.create` form views default it to `domestic` (view `defaults`), the update forms have no default (left empty keeps); the records show it |
| T31 | The sales invoice, quote and purchase invoice forms | A line with no tax category; the live simulation chose one | The tax category field stays empty (nothing is sent) and shows the simulated category as its placeholder (`Default: EU-SERVICES` / `Vaikimisi: EU-SERVICES`); the view asks for it with the field hint `defaultFrom: { event, field }`; a typed category hides the placeholder |

## Invariants (property-tested)

- For random sequences of product group default changes, party treatment changes and postings (with and without a
  category on each line): every posted line's category = its own category ?? map(the party's treatment at posting,
  direction, the group's default at posting), and `taxDefault` is set exactly when the line named none.
- The mapping rule alone: for random rows, the most specific row (same group) wins over the any-group row; the
  direction must match; no row → none.
- Simulate equals commit, every entry balances, replay rebuilds identical state (also from events stored before this
  change); a credit memo carries its invoice's categories and sources whatever changed since.
- *(30 Nov)* Refuse rather than guess: for random parties (`domestic`, `eu`, `non-eu`; with or without a registration
  or VAT number), group defaults and lines, every line of a posted invoice has exactly one category: its own, or the
  mapped default; a defaulted line that has no default, no row, or an outside-the-scope category for a party without
  a number is refused with exactly that error on its `taxCategory`, the plan commits nothing, and its simulation
  gives the same errors. The same holds for a party without a treatment on PostgreSQL (T36).

## Not in this change

- Items (release 2): an item's own default category, between the line and the product group.
- A G/L account's default product group for purchase lines (open question 4).
- Proposing the treatment from the party's country and VIES (an agent step; the decision stays a person's for
  `eu`, because it zero-rates).
- Partial credit memos, and changing the category of a posted line (correct by reversal).

## Open questions (decided here for building; Villem may change them)

1. **Services sold outside the EU** (place of supply abroad): (a) no mapping, the line names the category (chosen);
   (b) map to ZERO; (c) a new pack category "outside the scope of Estonian VAT" with its KMD row. Recommend (c) with
   the KMD work (#64). **Orchestrator (10 Nov): (c)**, a pack category OUTSIDE-SCOPE (0%, no Estonian VAT, reported separately;
   its KMD code comes with #64) mapped for non-eu × sales × SERVICES (STANDARD and, by question 3, the reduced
   rates). **In this change** (pack version 7, before it ships): decision 10, T12, T26, T32.
2. **Goods bought from outside the EU** (import): (a) no mapping (chosen); (b) a new pack category for vendor
   invoices whose VAT is on the customs declaration (treatment outside-scope). Recommend (b) with import VAT.
   **Orchestrator (10 Nov): (a)**, the line names its category; import VAT comes with the customs document.
3. **Reduced rates with EU and non-EU parties** (books to an EU business are a 0% intra-EU supply): (a) no rows,
   the line names it (chosen); (b) rows for REDUCED-9 and PRESS × GOODS like STANDARD × GOODS.
   **Orchestrator (10 Nov): (b)**, EU and non-EU rows for the reduced rates like STANDARD's (EU B2B services at a reduced rate
   reverse-charge too). **In this change** (pack version 7): sales rows for REDUCED-9 and PRESS × SERVICES and GOODS
   (decision 10, T32). Refined by the test author for review: ACCOMMODATION gets no rows (taxed where the property
   is, T33), and reduced-rate purchases get no rows (open question 9).
4. **Purchase lines' product group**: (a) optional on the line only (chosen); (b) also a default product group on
   the G/L account, as BC's G/L account card does, so "4100" alone defaults SERVICES.
   **Orchestrator (10 Nov): (a)**; the G/L account default is a follow-up.
5. **Mapping granularity**: one record per treatment, so a later pack version's new rows never reach a company that
   has the mapping (whole-record skip, decision 10). (a) accept (chosen); (b) one record per row (more pack steps;
   the demo plan has about ten steps left). **Orchestrator (10 Nov): (a)**, accepted for now.
6. **Treatment vs. posting group**: (a) separate fields (chosen); (b) derive the treatment from the posting group
   (EU group ⇒ eu), fewer fields but the EE pack's groups would then decide VAT. **Orchestrator (10 Nov): (a)**.
7. **Quote to invoice**: the API path re-defaults lines that were defaulted on the quote (decision T25), but the web's
   "Create invoice" prefill (ADR 0012 item 3) copies the quote's effective categories, which then count as "set on
   the line". (a) accept (chosen); (b) the prefill leaves defaulted categories empty.
   **Orchestrator (10 Nov): (a)**. **Changed 30 Nov (#194 item 59.6): (b)**, the prefill copies only categories
   named on the quote line (T40), so the invoice re-defaults the others and records their source.
8. **Source encoding**: (a) `taxDefault` null means "set on the line" (chosen: old events stay correct as they are);
   (b) an explicit source object on every line. **Orchestrator (10 Nov): (a)**.
9. **Reduced-rate purchases from EU and non-EU vendors**: the pack's reverse-charge categories self-assess at the
   standard rate, so mapping a 9% purchase to them would overstate the self-assessed VAT. (a) no rows, the line names
   its category (chosen); (b) reduced-rate reverse-charge categories in the pack with their own rows.
10. **ACCOMMODATION with EU and non-EU guests**: (a) no rows, a defaulted line is refused and names its category
   (chosen, T33); (b) identity rows (ACCOMMODATION → ACCOMMODATION), so defaulted hotel lines post at 13% for any
   guest without naming the category.
11. **How the outside-the-scope rule is expressed** (30 Nov, decision 12): (a) a core rule on the mapped category's
   treatment *outside the scope* (chosen: no new row member, the pack's version 7 content and fingerprint stay); (b) a
   `businessOnly` flag on mapping rows that the pack sets on its non-eu × sales × SERVICES rows (more general, but
   changes the pack's content). **Orchestrator (30 Nov): (a)**, accepted: no `businessOnly` flag; the pack's version 7
   content and fingerprint are unchanged.
12. **"No reverse-charge category on sales rows"** (#194 item 59.4) is read as "no self-assessed reverse charge"
   (decision 13): EU-SERVICES has the treatment reverse charge too and the pack's own `eu` rows map to it, so the
   literal reading would refuse the pack. The marker is the reverse-charge payable account. **Orchestrator (30 Nov):
   accepted**: no *self-assessed* reverse charge on sales rows; `eu` sales rows to EU-SERVICES stay valid.
13. **Parties in existing dev databases**: the demo customers and vendors seeded before this change have no
   treatment, so a defaulted line to them is refused until someone sets it (decision 11). The demo seed creates new
   demo companies with treatments (T43); it does not update existing ones. Recommend leaving it so (it is what a real
   upgraded company sees). **Orchestrator (30 Nov): changed**: the dev/demo seed brings existing demo companies up to
   date. Its catch-up (`EstonianDemoCompany.DemoTreatmentsPlan`, run by the server's demo seed after the demo data and
   vendors) sets the demo customers `domestic` and the demo vendors `domestic` and Cloudware Ltd `eu` through
   `customer.update` / `vendor.update`, once (ids derived from the company; a party that already has the treatment
   saves nothing). Real tenants' parties are not migrated: refusal until a person sets the treatment is intended.
14. **Who may set a party's treatment** (#273): today whoever has `customer.write` / `vendor.write`. **Orchestrator
   (30 Nov): option (b) in #194 item 60**, implemented in a separate PR after this one, not in this change.
15. **Does the pack ship the EXEMPT → EXEMPT purchase rows?** (1 Dec, #194 item 84.) (a) no: the rule allows them and
   a company that buys exempt services abroad sets them (chosen); (b) the pack's `eu` and `non-eu` mappings get a
   purchase row EXEMPT → EXEMPT (any group). **Test author (1 Dec): (a)**, because item 84 rules what a row *may* map
   to, not what the pack ships; the pack has no product group defaulting to EXEMPT, so the row would do nothing until
   a company makes one; and (b) changes version 7's content, its pinned fingerprint and T26. **Note for the
   orchestrator:** if (b) is wanted, do it before version 7 ships: by open question 5 a company that already has a
   mapping never receives a later pack version's rows. **Orchestrator (1 Dec): (a)**; version 7's content and
   fingerprint stay unchanged.
16. **Which purchase rows count as "exempt to exempt"** (decision 13): (a) both the row's category and its effective
   category have the treatment exempt, codes may differ (chosen: country-neutral, and a pack with several exempt
   categories, e.g. insurance and financial services, may map between them); (b) only the identical code; (c) any
   row whose effective category is exempt. (c) is refused on purpose: STANDARD → EXEMPT would drop the reverse charge
   on a taxable service bought abroad. **Test author (1 Dec): (a).** **Orchestrator (1 Dec, review of #268):** the
   check is by treatment, not by accounts (decision 13), so giving EXEMPT or ZERO a deductible account does not let
   STANDARD → EXEMPT or STANDARD → ZERO through; an exempt category may also map to a normal or reverse-charge one.
