# EE pack: EU and non-EU VAT for products (issue #599)

**Status: approved (Villem, 9 Dec 2026: Option A, modifying, RC-EU-GOODS yes, guarded update).** This changes what
the Estonian VAT return (KMD) and the EU sales list (VD) declare for sales of the company's own products. Found by the D3 demo data (#583, `demo-data.md` DME18).

Amends `vat-from-item.md` (its mapping table and "Not mapped on purpose"), `manufacturing.md` (*Localization*: the
v17 inventory step) and `auto-pack-updates.md` (the EE step table). Country-specific: everything below lives in
`NewDay.Localization.EE`; the core does not change.

## The gap

Pack version 17 (manufacturing M1) added the product posting group **PRODUCTS** (Valmistooted, finished goods the
company makes), its tax default STANDARD, and one general posting setup, **DOMESTIC × PRODUCTS → 3000 / 4030**. It did
not add what version 7 gave SERVICES and GOODS:
- **No VAT treatment mapping rows for PRODUCTS.** The `eu` and `non-eu` mappings name SERVICES and GOODS only. A sales
  line of PRODUCTS without a tax category, to an `eu` or `non-eu` customer, is refused `tax.no-treatment-mapping`
  (`lines[n].taxCategory`), by design (`vat-from-item` decision: no "keep the category" fallback). The user must name
  the category on every line.
- **No general posting setup EU × PRODUCTS or FOREIGN × PRODUCTS.** Even with the category named, an invoice line of
  PRODUCTS to a customer in posting group EU or FOREIGN finds no revenue account and is refused
  (`setup.missing-posting-setup`). The shipment itself is not affected: it posts SNI 1510 against finished goods 1530
  through the PRODUCTS order setup (keyed by product group only), and the invoice's COGS 4030 against 1510 comes from
  that setup too. The general setup's purchase account (4030) is unused today; it mirrors DOMESTIC × PRODUCTS.

So today a company that sells its own products abroad either cannot post, or names a category by hand on each line.
A hand-named category is where the KMD can go wrong: OUTSIDE-SCOPE (the services category) lands in KMD row 3 only,
not in 3.1 / 3.1.1 or 3.2, and not in the VD list; EU-GOODS and EXPORT land correctly.

## What changes on the KMD and the VD

For a sale of PRODUCTS without a category on the line (the normal case), after this change:

| Customer | Effective category | KMD rows | VD | Before |
| --- | --- | --- | --- | --- |
| domestic | STANDARD (24%) | 1 (base), 4 (tax) | — | unchanged |
| `eu` (VAT number of another member state) | **EU-GOODS** (0%, intra-Community supply; tax point the 15th of the following month, KMS §11(2)) | 3, 3.1, 3.1.1 (base) | the buyer's VAT number with the amount in the goods column (`GOODS`) | refused `tax.no-treatment-mapping` |
| `non-eu` | **EXPORT** (0%, export of goods) | 3, 3.2 (base) | — | refused `tax.no-treatment-mapping` |

For a purchase line of PRODUCTS without a category (rare: products are made, not bought; it happens when a company
buys finished goods of its own kind from a subcontractor or a group company):

| Vendor | Effective category | KMD rows | Before |
| --- | --- | --- | --- |
| `eu` | **RC-EU-GOODS** (self-assessed at the standard rate, deducted) | 1 (base, at its rate) and 6, 6.1 (base); 4 (the tax, from row 1) and 5 (deductible) | refused |
| `non-eu` | not mapped (import VAT is on the customs declaration, as for GOODS) | — | refused, unchanged |

Credit memos and returns follow their invoice's category, so they reduce the same rows. The INF annex is unchanged
(0% supplies are not on INF A). Nothing changes for SERVICES, GOODS, or any company-made group.

## Options

**Option A (recommended): PRODUCTS behaves exactly like GOODS.** Pack version 22 adds, in the inventory step (where
PRODUCTS exists):
1. mapping rows on `eu`: sales STANDARD, REDUCED-9, PRESS → EU-GOODS (group PRODUCTS); purchase STANDARD → RC-EU-GOODS
   (group PRODUCTS). On `non-eu`: sales STANDARD, REDUCED-9, PRESS → EXPORT (group PRODUCTS). These are the GOODS rows
   with the group changed, so the eu mapping goes from 8 to 12 rows and the non-eu mapping from 7 to 10;
2. general posting setups **EU × PRODUCTS** and **FOREIGN × PRODUCTS → 3000 / 4030**, as DOMESTIC × PRODUCTS.

*Why:* products are goods for VAT (KMS §2(1), the definition of goods). Their place of supply and their KMD rows are
those of goods, and the pack already decided those for GOODS in version 7. One rule for all goods keeps the KMD
right without hand-named categories. Revenue stays on 3000 for every customer group, as SERVICES and GOODS do; a
company that wants export revenue apart changes its own setup.

**Option B: one "any group" row per treatment that maps to the goods categories.** A mapping row without a product
group applies to every group that has no row of its own, so PRODUCTS and every company-made group would map to
EU-GOODS / EXPORT. *Rejected:* a company-made service group (e.g. CONSULTING, `vat-from-item` T12) would silently become
an intra-Community supply of goods, put on KMD 3.1.1 and the VD as goods, instead of being refused. A wrong 0% on the
return is worse than a refusal.

**Option C: leave the pack as it is; each company maps PRODUCTS itself** (`tax.set-treatment-mapping`,
`posting.set-general-setup`). *Rejected:* every manufacturing company selling abroad hits the refusal first, and the
mapping it writes by hand is the one Option A ships. The pack exists to carry exactly this.

**Option E: a goods-or-services attribute on the product posting group** (a core change): the mapping would map
"every goods group" instead of naming groups, so company-made goods groups (e.g. SPARES) would map too, and service
groups stay refused. *Not recommended now:* it changes the country-neutral core and every pack; Option A fixes the
pack's own group, and a company-made goods group is mapped by the company as today.

**Option D: Option A plus separate export revenue accounts** (e.g. 3010 for EU, 3020 for non-EU). *Not recommended
now:* the pack keeps one revenue account for SERVICES and GOODS today; splitting revenue by market is a
chart-of-accounts choice that should be made for all groups at once, not for PRODUCTS alone.

## How companies get it

`tax.set-treatment-mapping` replaces a treatment's whole row set, and a pack step's command is fixed (it cannot read the
company's current rows), so a step cannot "append the missing rows". The design uses the pack's existing guarded-update
pattern (as version 17's `inventory-setup-standard:GOODS` and version 18's PRODUCTS adjustment step):
- **Mapping steps** `tax-treatment-mapping-products:eu` and `tax-treatment-mapping-products:non-eu`, gated on the
  inventory module, placed after the PRODUCTS group step. Each sends the **whole version-22 table**: version 7's rows
  in their order, then the PRODUCTS rows. Each is skipped (complete) when the mapping already has those rows, and
  **skipped when the company has changed its mapping** (its rows are not exactly version 7's): the pack never
  overwrites a company's own mapping. Kind **Modifying**, so on an existing company it waits for a person who accepts
  it on the pack update proposal (open question 2).
- **New companies** with inventory therefore get mapping version 1 (version 7's 8 / 7 rows) in the base step, then
  version 2 (12 / 10 rows) from the gated step in the same apply. A company without inventory keeps version 1:
  a PRODUCTS row would be refused `posting.group-not-found`.
- **General setups** `general-posting-setup:EU:PRODUCTS` and `general-posting-setup:FOREIGN:PRODUCTS`, gated on
  inventory: **Additive** (each creates one record stream; a company that already has one keeps its own), so they
  apply at once, also on existing companies.
- A company whose mapping was skipped sees the pack update as skipped with its reason, and maps PRODUCTS itself
  (`tax.set-treatment-mapping`).
- Documents already posted keep their categories (posted entries are immutable). Returns already filed are not
  touched. Only lines resolved after the update use the new rows.

The alternative is a core change: an "append rows" form of `tax.set-treatment-mapping` in Finance, so the step adds
only the missing (direction, category, group) rows to an edited mapping. It would serve every pack but touches the
core; not recommended for this issue.

## Scenarios

Givens: company E with pack version 22 (Option A), inventory and orders; customer N in posting group EU with treatment
`eu` and VAT number `FI12345678`; customer X in posting group FOREIGN with treatment `non-eu` and registration
number `C-4471901`; customer D domestic; item P in product group PRODUCTS (tax default STANDARD); standard rate 24%. A sales or purchase invoice line has no
item, only a product group: "a PRODUCTS line" below is a line of product group PRODUCTS.
Dates in December 2026.

| # | Given | When | Then |
| --- | --- | --- | --- |
| EG1 | E | `sales.post-invoice` to N: a PRODUCTS line 2 × 500.00, no tax category | The line resolves to EU-GOODS, 0%, tax 0.00, total 1,000.00, `taxDefault` (PRODUCTS, STANDARD, eu); revenue 3000 credit 1,000.00 (EU × PRODUCTS), receivable 1200 debit 1,000.00, no VAT line. Its tax point is the 15th of the following month or the invoice date if earlier (KMS §11(2)) |
| EG2 | EG1 | The KMD preview for December; the VD for December | KMD rows 3, 3.1 and 3.1.1 each include 1,000.00; rows 1, 3.2 and 4 do not. The VD has a row for FI12345678 with goods 1,000.00 and services 0 |
| EG3 | E | `sales.post-invoice` to X: a PRODUCTS line 2 × 500.00, no tax category | EXPORT, 0%, total 1,000.00, `taxDefault` (PRODUCTS, STANDARD, non-eu); 3000 credit 1,000.00 (FOREIGN × PRODUCTS). KMD rows 3 and 3.2 include 1,000.00; not 3.1, not the VD |
| EG4 | E | The same invoice to D | STANDARD 24%: tax 240.00; KMD rows 1 (1,000.00) and 4 (240.00): unchanged by this spec |
| EG5 | E with orders; a sales order of item P to N | `sales.post-shipment` of P, then the invoice from it | The shipment posts SNI 1510 against 1530 as before this change. The invoice posts revenue 3000 through EU × PRODUCTS with EU-GOODS as EG1, and COGS 4030 against 1510 through the PRODUCTS order setup. (Before: the shipment posted and the invoice was refused) |
| EG6 | EG1 | `sales.post-credit-memo` of the invoice | EU-GOODS −1,000.00: KMD 3, 3.1, 3.1.1 and the VD row are reduced by 1,000.00 in the credit memo's period |
| EG7 | E | `purchase.post-invoice` from an `eu` vendor (posting group EU, VAT number `LV40003000000`): a PRODUCTS line 1 × 100.00 on account 4000, no tax category | RC-EU-GOODS: self-assessed 24.00 on 2411 (reverse-charge payable) and deducted on 1310; KMD 1 includes 100.00, 6 and 6.1 include 100.00, 4 includes 24.00 (from row 1) and 5 includes 24.00 |
| EG8 | E | The same purchase from a `non-eu` vendor | Refused `tax.no-treatment-mapping` (`lines[0].taxCategory`), suggesting `tax.set-treatment-mapping`: unchanged (import VAT is on the customs declaration) |
| EG9 | E | A line to N naming STANDARD; a line to X naming ZERO | STANDARD 24% (a named category is never mapped); ZERO 0% in KMD 3 only, `taxDefault` null: unchanged |
| EG10 | E; the company's own group CONSULTING (default STANDARD, setups for every customer group) | A line of CONSULTING to N without a category | Refused `tax.no-treatment-mapping`, as today: no group-less row was added (Option B is not taken) |
| EG11 | A company on pack version 21 with inventory, whose `eu` mapping is version 7's and which changed its `non-eu` mapping itself (PRODUCTS → ZERO) | The version 22 update; a person accepts the proposal | The general setups EU × PRODUCTS and FOREIGN × PRODUCTS are created at once (additive), unless the company has them. After acceptance the `eu` mapping is the 12-row table (version +1). The `non-eu` step is skipped (the mapping is the company's own) and its PRODUCTS → ZERO row stays; the update shows that step as skipped |
| EG12 | A company on pack version 21 without the inventory module | The version 22 update | No PRODUCTS rows and no setups (PRODUCTS does not exist); the update completes |
| EG13 | EG11 before the person accepts | A PRODUCTS line to N without a category | Still refused `tax.no-treatment-mapping`: a modifying step changes nothing until accepted |
| EG14 | EG1 | Simulate `sales.post-invoice` to N with a PRODUCTS line | The same lines, category and tax as EG1, nothing written (simulate and commit share the path) |
| EG15 | Any company with inventory whose mappings the version-22 steps wrote (a property) | Resolve every (treatment, direction, STANDARD/REDUCED-9/PRESS) for GOODS and for PRODUCTS | Both groups give the same effective category in every case |

## Not in this spec

- Distance sales of goods to consumers in other member states (OSS) and EU customers without a VAT number: their
  treatment is not `eu`, so they are not mapped here (as for GOODS today).
- Triangular trade and call-off stock. The 0% rate needs evidence: for EU-GOODS the buyer's valid VAT number and
  proof that the goods went to another member state, for EXPORT the customs exit (KMS §15). Goods sold to an EU or
  non-EU buyer that never leave Estonia are taxed at 24%, so the mapped default would be wrong; the person or agent
  names STANDARD on the line. This is the same for GOODS today.
- The amendments to `vat-from-item.md` (mapping table, "Not mapped on purpose"), `manufacturing.md` *Localization*,
  `auto-pack-updates.md` (step table), `docs/system/components/Localization.EE.md` and the pack history fixture
  (version 22) are made with the implementation (#599).
- Separate revenue accounts by market (Option D).
- The demo data: D3 keeps selling products domestically (DME18); a follow-up can lift DME18 and sell products to the
  EU and non-EU customers too.
- A recorded reason for a skipped mapping step (EG11, "How companies get it"): the pack update has no per-step skip
  reason today (a core change); a skipped step is simply not proposed, and the company learns it from the
  `tax.no-treatment-mapping` refusal, which suggests `tax.set-treatment-mapping`. Follow-up.

## Decided questions (Villem, 9 Dec 2026: each as recommended)

1. **Option A, B, C or D?** Recommendation: **A**. *Decided: A.*
2. **Existing companies: modifying step (a person accepts) or applied automatically?** Recommendation: **modifying**,
   because it changes what the KMD and VD declare for a company that may already sell abroad with hand-named
   categories. (An additive step that completes with the base mapping step would apply it automatically only when
   the mapping is created in the same run, and wait otherwise; it behaves the same for existing companies.) *Decided: modifying.*
4. **Guarded update (skip an edited mapping) or a core "append rows" command?** Recommendation: **guarded update**. *Decided: guarded update.*
3. **Purchases of PRODUCTS from the EU mapped to RC-EU-GOODS?** Recommendation: **yes**, as GOODS; leaving them
   unmapped keeps a refusal for a case where the answer is clear. *Decided: yes.*
