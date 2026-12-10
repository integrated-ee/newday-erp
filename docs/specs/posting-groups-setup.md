# Posting groups and posting setup completion (issue #58)

**Goal.** Complete the remaining pieces of posting groups and posting setup (#58): resource posting groups (Finance setup + Projects wiring), existence validation on the general posting setup matrix (`businessGroup` and `productGroup`), and a read/UI surface for VAT treatment mappings (`tax-treatment-mapping`).

**Status.** Approved by Villem (10 Dec 2026). Amends ADR 0009 item 5 ("The general posting setup does not require the group to exist").

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command · **Then** events, journal lines or a typed error (`code`, field). Every command scenario is also simulated: simulate returns the same events/errors and writes nothing (design rule 3).

## Decisions

1. **Resource posting groups live in Finance (`posting.*`).** Beside customer, vendor and product posting groups, Finance provides `posting.create-resource-group` and `posting.update-resource-group` (scope `setup.admin` via `posting.*`), stream `finance.resource-posting-group/{company}:{code}`, state `ResourcePostingGroupState(Code, Description, ProductGroup, CostAccount, Version)`, events `posting.resource-group-created` and `posting.resource-group-updated`.
   - `Code`: 1–20 uppercase code (`posting.code-invalid`); unique per company (`posting.group-duplicate`, suggests `posting.update-resource-group`).
   - `Description`: required (`posting.description-required`).
   - `ProductGroup`: optional product posting group code (`[Reference(FinanceReadNames.ProductGroup)]`). When given, must exist (`posting.group-not-found` on `productGroup`, suggests `posting.create-product-group`). On update, `Optional<string?>?`: left out keeps, explicit null clears.
   - `CostAccount`: optional G/L account (`[Reference(FinanceReadNames.PostingAccount)]`). When given, must exist (`account.not-found`, suggests `account.create`) and must not be held by another module (`account.in-use` via `AccountUses`). On update, null keeps (consistent with customer and vendor posting groups).
   - `AccountUses`: tracks `ResourcePostingGroupCreated` and `ResourcePostingGroupUpdated` with use `resource-cost`.
   - `PostingSetup` helpers:
     - `PostingSetup.ResourceCostAccount(company, resourceGroup, field, reads)` → `AccountLookup` (`setup.missing-posting-group` suggesting `posting.create-resource-group`, `setup.missing-account` suggesting `posting.update-resource-group`, `account.not-found`, `account.blocked`).
     - `PostingSetup.ResourceProductGroup(company, resourceGroup, field, reads)` → `ProductGroupLookup(ProductGroup, Error)` (`setup.missing-posting-group` suggesting `posting.create-resource-group` when the resource group does not exist; otherwise its `ProductGroup`, which may be null).
   - `SetupPackBuilder.ResourcePostingGroup(code, description, productGroup, costAccount)`: additive step key `resource-posting-group:{code}`.
   - Read surface: record + lookup `resource-posting-group` (`ResourcePostingGroupRow`, with `costAccountName`, `History = true`, Edit action prefilling `code`, `description`, `productGroup`, `costAccount`), list query + Setup grid `resource-posting-group.list` (`navOrder: 35`, scope `setup.admin`).

2. **Resources in Projects reference a resource posting group.**
   - `CreateResource` gains optional `PostingGroup` (`[Reference(FinanceReadNames.ResourcePostingGroup)]`).
   - `UpdateResource` gains optional `Optional<string?>? PostingGroup` (omitted keeps, explicit null clears).
   - `ResourceState` gains `string? PostingGroup = null` (existing stored records read as null).
   - Validation: when `PostingGroup` is non-null, it must exist in `finance.resource-posting-group/{company}:{code}`; otherwise refused `posting.group-not-found` on `postingGroup`, suggesting `posting.create-resource-group`.
   - Time-and-materials billing (`project.invoice-time-and-expenses`): for each **time** entry whose resource has a `PostingGroup`, the billing handler looks up `PostingSetup.ResourceProductGroup`:
     - If the resource posting group has a `ProductGroup`, the generated `SalesLine` uses that `ProductGroup` instead of `project.ProductGroup` (so revenue routes through `GeneralPostingSetup` for `customerGroup × resourceProductGroup`).
     - If the resource has no `PostingGroup`, or its group has no `ProductGroup`, the line uses `project.ProductGroup` as before.
     - If the resource names a `PostingGroup` that does not exist, billing refuses with `setup.missing-posting-group` suggesting `posting.create-resource-group`.
     - Expense entries and billing-plan lines keep `project.ProductGroup`.
   - `ResourceView` shows `PostingGroup` (`[Reference(FinanceReadNames.ResourcePostingGroup)]`) and `resource.update` RecordAction prefills `postingGroup`.

3. **General posting setup validates group existence (amends ADR 0009 item 5).**
   - `posting.set-general-setup` requires `BusinessGroup` to exist as either a customer posting group or a vendor posting group; otherwise refused `posting.group-not-found` on `businessGroup` (rule `posting-group-exists`, suggesting `posting.create-customer-group`).
   - `posting.set-general-setup` requires `ProductGroup` to exist as a product posting group; otherwise refused `posting.group-not-found` on `productGroup` (rule `posting-group-exists`, suggesting `posting.create-product-group`).
   - Both errors are collected together with any account errors in one refusal.
   - Already-committed general posting setup rows from before this change still read and post unchanged.

4. **VAT treatment mappings are readable in Setup (`tax-treatment-mapping`).**
   - Record read `tax-treatment-mapping` (ids `eu` and `non-eu`, category `finance.tax-treatment-mapping`, `TitleField = "treatment"`, `History = true`, Edit action `tax.set-treatment-mapping` prefilling `treatment = $self` and `rows = rows`).
   - List query + Setup grid `tax-treatment-mapping.list` (`navOrder: 55`, scope `setup.admin`, columns `treatment`, `rowCount`, `version`, filter `treatment`).
   - Company-scoped: another company's mappings are never listed or opened.

## Scenarios

### 1. Resource posting groups (Finance)

| # | Given | When | Then |
| --- | --- | --- | --- |
| PG1 | Accounts 5000, 5010 and product group SERVICES | `posting.create-resource-group` CONSULTING "Consultants" `productGroup: SERVICES`, `costAccount: 5000` | `posting.resource-group-created` version 1; state holds code, description, productGroup, costAccount; simulated identically |
| PG2 | Accounts 5000 | `posting.create-resource-group` with neither product group nor cost account | Created at version 1 with nulls |
| PG3 | — | `posting.create-resource-group` with malformed code / blank description / unknown product group / unknown cost account / duplicate code | `posting.code-invalid` (`code`) / `posting.description-required` (`description`) / `posting.group-not-found` (`productGroup`, suggests `posting.create-product-group`) / `account.not-found` (`costAccount`, suggests `account.create`) / `posting.group-duplicate` (`code`, suggests `posting.update-resource-group`) |
| PG4 | CONSULTING (SERVICES, 5000) | `posting.update-resource-group`: change description only / clear `productGroup` with explicit null / change `costAccount` to 5010 / no-op update / unknown group | Version 2 keeping productGroup and costAccount / version 3 with null productGroup / version 4 with 5010 / no events / `posting.group-not-found` (`code`, suggests `posting.create-resource-group`) |
| PG5 | Another module holds account 1500 in `account.uses` | `posting.create-resource-group` or `posting.update-resource-group` naming `costAccount: 1500` | Refused `account.in-use` (`costAccount`); a valid `costAccount` is listed in `account.uses` under use `resource-cost` |
| PG6 | CONSULTING with costAccount 5000, EMPTY without costAccount, BLOCKED with blocked 5000 | `PostingSetup.ResourceCostAccount` on CONSULTING / missing group / EMPTY / BLOCKED | Returns `5000` / `setup.missing-posting-group` (suggests `posting.create-resource-group`) / `setup.missing-account` (suggests `posting.update-resource-group`) / `account.blocked` (suggests `account.update`) |
| PG7 | CONSULTING (SERVICES), GENERIC (null) | `PostingSetup.ResourceProductGroup` on CONSULTING / GENERIC / missing group | Returns `SERVICES` / `null` / `setup.missing-posting-group` (suggests `posting.create-resource-group`) |
| PG8 | Pack with `ResourcePostingGroup("CONSULTING", "Consultants", "SERVICES", "5000")` | `countrypack.apply` on fresh company, then again with existing CONSULTING | Step key `resource-posting-group:CONSULTING` creates it; existing group is skipped and kept |
| PG9 | CONSULTING and SUBCONTRACTOR in company A, OTHER in company B | Query `resource-posting-group.list`, record `resource-posting-group`, lookup `resource-posting-group`, shipped views | Listed by code with `costAccountName`, company-scoped; record has History and Edit prefill; Setup grid at `navOrder: 35` with `setup.admin` |

### 2. Resource posting groups in Projects

| # | Given | When | Then |
| --- | --- | --- | --- |
| PG10 | Calendar STANDARD, resource posting group CONSULTING | `resource.create` with `postingGroup: CONSULTING` / with unknown group / without group | Created with `PostingGroup = CONSULTING` / refused `posting.group-not-found` (`postingGroup`, suggests `posting.create-resource-group`) / created with `PostingGroup = null` |
| PG11 | Resource R1 with `postingGroup: CONSULTING` | `resource.update` omitting `postingGroup` / changing to `DEV` / clearing with explicit null / unknown group | Kept / updated to `DEV` / cleared to `null` / refused `posting.group-not-found` (`postingGroup`) |
| PG12 | T&M project WEB-1 (`productGroup: SERVICES`, revenue 3000); resource R1 has posting group `DEV` (`productGroup: DEVELOPMENT`, general setup DOMESTIC × DEVELOPMENT → revenue 3010); resource R2 has no posting group | Record approved billable time for R1 and R2, and an expense; `project.invoice-time-and-expenses` | R1's time line uses `DEVELOPMENT` and credits 3010; R2's time line and the expense line use `SERVICES` and credit 3000; simulated identically |
| PG13 | T&M project WEB-1; resource R1 has posting group `DEV` (`productGroup: DEVELOPMENT`), but no general setup row for `DOMESTIC × DEVELOPMENT` | `project.invoice-time-and-expenses` | Refused `setup.missing-posting-setup` suggesting `posting.set-general-setup`; nothing invoiced |
| PG14 | Resource R1 with `postingGroup: CONSULTING` | Open `resource` record | `ResourceView.PostingGroup` is `CONSULTING`; `resource.update` action prefills `postingGroup` |

### 3. General posting setup group validation

| # | Given | When | Then |
| --- | --- | --- | --- |
| PG15 | Customer group DOMESTIC, product group SERVICES, accounts 3000/4000 | `posting.set-general-setup` DOMESTIC × SERVICES | Accepted (version 1) |
| PG16 | Vendor group ONLY_VENDOR (no customer group of that code), product group GOODS | `posting.set-general-setup` ONLY_VENDOR × GOODS | Accepted (vendor posting group is a valid business posting group) |
| PG17 | Product group SERVICES (no customer or vendor group MISSING) | `posting.set-general-setup` MISSING × SERVICES | Refused `posting.group-not-found` (`businessGroup`, rule `posting-group-exists`, suggests `posting.create-customer-group`) |
| PG18 | Customer group DOMESTIC (no product group MISSING) | `posting.set-general-setup` DOMESTIC × MISSING | Refused `posting.group-not-found` (`productGroup`, rule `posting-group-exists`, suggests `posting.create-product-group`) |
| PG19 | Neither group exists and account 9999 does not exist | `posting.set-general-setup` NO_BIZ × NO_PROD salesAccount 9999 | All three errors returned together (`businessGroup`, `productGroup`, `salesAccount`) |

### 4. VAT treatment mapping read surface

| # | Given | When | Then |
| --- | --- | --- | --- |
| PG20 | Company A with `eu` (2 rows) and `non-eu` (1 row) mappings; company B with `eu` mapping | Query `tax-treatment-mapping.list` | Returns `eu` (rowCount 2) and `non-eu` (rowCount 1) sorted by treatment; company B's mapping is never listed |
| PG21 | Company A with `eu` mapping | Open `tax-treatment-mapping` record `eu` / `domestic` / unknown / company B | Record returns `Treatment = "eu"`, `Rows` with direction/category/productGroup/effectiveCategory, `History = true`, Edit action `tax.set-treatment-mapping` prefilling `treatment` and `rows`; `domestic` and unknown return null |
| PG22 | Shipped views | Inspect `tax-treatment-mapping.list` | Grid view in `setup` section (`scope: setup.admin`, `navOrder: 55`, filter `treatment`) |

## Invariants (property-tested)

- Any sequence of resource posting group commands + customer/vendor/product group commands + general posting setup commands: simulate equals execute, refusals write nothing, replay rebuilds identical state, every general posting setup row's `businessGroup` exists as a customer or vendor group, every row's `productGroup` exists as a product group, and every resource posting group's `productGroup` and `costAccount` exist when set.
