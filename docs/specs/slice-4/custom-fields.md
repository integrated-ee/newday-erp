# Slice 4 — custom fields without code (first increment)

**Goal.** A setup administrator adds fields to customers, vendors and sales invoices as data: no release, no restart,
no table change. The fields appear at once in the company's forms, REST, OpenAPI and MCP tool schemas; every command
of the entity validates their values with typed errors on `custom.<name>`; removing a field hides it and keeps every
value already stored.

**Status.** Draft by the test author, 2 Dec 2026 (night brief). Agents build from it; Villem reviews afterwards.

**Issue.** #36 (custom fields without code). Builds on spike #21 (`docs/spikes/results/custom-field-overlay.md`,
PR #175) and the overlay hook `ITenantContractOverlay` already in `NewDay.Contracts`. Design doc main tab,
"Custom fields without code" and the platform features table.

Notation as in `docs/specs/slice-1.md`: **Given** state or commands · **When** command · **Then** records, events or a
typed error (`code`, field). Every command scenario is also simulated: the simulation returns what execute writes
and writes nothing (design rule 3).

## Model

- **Kernel, not a module.** Custom fields are part of the kernel's contract ("static schema plus tenant overlay").
  The commands `schema.add-field`, `schema.update-field` and `schema.remove-field` are kernel built-ins (like
  `schedule.*`), so they exist in every catalog; `CustomFieldsModule` (module `schema`) offers them on REST, MCP and
  the UI. Public types: `src/NewDay.Kernel.Abstractions/CustomFields.cs`.
- **Per company, versioned.** The fields of one entity in one company are one versioned record, the **field set**
  `schema.fields/{company}:{entity}` (`CustomFieldSet`: entity, fields in the order added, version). Every schema
  command that changes something saves a new version; the record history keeps every earlier definition. Only the
  kernel's `schema.*` commands write the category (`kernel.reserved-stream` otherwise). Schema commands read field sets
  only, never entity rows (spike finding "schema commands never read entity rows").
- **Slots.** A command carries values in a member marked `[CustomFields(entity)]`, JSON name `custom`, type
  `CustomValues` (an immutable JSON object of field name to value). This increment has five slots (six since
  sales-invoice-drafts, #350: its erratum adds the draft's partial slot, last row):

  | Command | Entity | Slot |
  | --- | --- | --- |
  | `customer.create` | `customer` | full |
  | `customer.update` | `customer` | partial (`Partial = true`) |
  | `vendor.create` | `vendor` | full |
  | `vendor.update` | `vendor` | partial |
  | `sales.post-invoice` (header) | `sales-invoice` | full |
  | `sales.save-invoice-draft` (header; [sales-invoice-drafts](../sales-invoice-drafts.md) decision 9) | `sales-invoice` | partial |

  The values live inside existing JSON state: `CustomerState.Custom`, `VendorState.Custom`,
  `SalesInvoicePosted.Custom` (so the invoice stream and its replay carry them). No kernel migration.
- **Values are validated by the kernel on every command with a slot**, before the handler, as a pure step that reads
  the entity's field set through the read context (so the field set's version is in the command's read set and a
  concurrent schema change reruns the command, CF39). Validation errors refuse the command with all errors at once.
- **The contract is static plus the company's overlay.** The static contracts (`contracts/*.json`) show each slot as
  a closed, empty object tagged `x-custom-fields: <entity>`. A company's contracts (`ContractSet.WithCustomFields`)
  merge the entity's active fields into it. `GET /contracts`, MCP `tools/list` and the new
  `GET /contracts/openapi.json` serve the caller's company's contracts, read on each request (or cached with a
  version check), so a schema change shows without a restart. The public `GET /openapi/v1.json` stays static.

## Decisions

1. **Who.** Schema commands need scope `setup.admin` (`schema.*` in the scope catalog) and a **person** actor: an
   agent, a plugin or the system is refused `schema.needs-person` (no field, rule `person-required`), as with VAT
   treatments (#273). Values on entity commands are entered by whoever may run that command.
2. **Field definition.** `entity`, `name`, `labels`, `type`, `required`, rules (`min`, `max`, `maxLength`,
   `decimals`, `options`, `linkTo`), `default`, `placement` (`group` `main` or `more`, `order` 0-9999).
   - `entity` must have a slot in an installed module (`customer`, `vendor`, `sales-invoice`); otherwise
     `schema.unknown-entity` (`entity`).
   - `name`: `^[a-z][a-z0-9_]{0,39}\z` (no trailing newline, no hyphen, no upper case); otherwise
     `schema.invalid-field-name` (`name`). Unique per company and entity, removed names included:
     `schema.field-exists` (`name`, rule `name-unique`, or `name-reserved` for a removed field).
   - `labels`: language code to text. `en` is required (`schema.label-required`, field `labels.en`); other ISO 639
     codes are optional (open question 2). A blank label, a label over 100 characters or a malformed language code →
     `schema.invalid-label` (`labels.<language>`).
   - At most 100 fields per entity and company, removed ones included: `schema.too-many-fields` (`name`).
   - **Size limits** (review of #36): at most 200 options per field (`schema.too-many-options`, `options`, rule
     `max-options`); labels in at most 20 languages, for the field and for each option (`schema.too-many-labels`,
     `labels` / `options[i].labels`, rule `max-languages`); every label at most 100 characters, an option's too
     (`schema.invalid-label`, `labels.<language>` / `options[i].labels.<language>`); and the entity's field set as the
     kernel stores it (UTF-8 JSON) at most 64 KiB after the change (`schema.field-set-too-large`, `name`, rule
     `field-set-size`), checked on add and on update. Each limit is accepted at its value and refused one over.
3. **Types and their rules.** A rule a type does not have is refused `schema.rule-not-for-type` with the rule's
   member as field (`maxLength`, `min`, `max`, `decimals`, `options`, `linkTo`).

   | Type | JSON value | Rules | Stored |
   | --- | --- | --- | --- |
   | `text` | string | `maxLength` 1-2000 (default cap 2000, counted in code points) | the string |
   | `number` | number | `min`, `max`, `decimals` 0-6 (default 6) | the number |
   | `money` | number | `min`, `max`, `decimals` 0-6 (default 2) | the number (no currency; open question 3) |
   | `date` | `yyyy-MM-dd` string, a real calendar date | none in this increment | the string |
   | `yes-no` | `true` / `false` | none | the boolean |
   | `option` | string, one of the option keys | `options` (at least one; keys `^[a-z0-9][a-z0-9_-]{0,39}\z`, unique; `labels.en` required) | the key |
   | `link` | string: the linked record's id, 1-100 characters, no `/` | `linkTo`: an entity with a record read (`customer`, `vendor`, ...) | the id |

   Range errors: `min` > `max`, `maxLength` outside 1-2000, `decimals` outside 0-6, `order` outside 0-9999 →
   `schema.invalid-range` (field: the member, `placement.order` for the order). Option list without options →
   `schema.options-required` (`options`); a bad or duplicate key, or an option without `labels.en` →
   `schema.invalid-option` (`options[i].key` / `options[i].labels.en`). A link field without a known `linkTo` →
   `schema.link-target-unknown` (`linkTo`). The stored definition holds the effective `decimals` (6 or 2 filled in
   when left out; null for other types).
4. **Default.** Any valid value of the field; checked like a value, refused `schema.invalid-default` (`default`,
   rule: the value rule it breaks, e.g. `options`, `max`, `date`). Defaults fill a **full** slot only: a create or a
   posting that leaves the key out (or gives null, or `""` for text) gets the default. A partial slot never gets
   defaults.
5. **Change** (`schema.update-field`): labels (all of them, `en` required), `required`, `min`, `max`, `maxLength`
   (`Optional`: null clears, left out keeps), `decimals`, `options`, `default` (or `clearDefault: true`), `placement`.
   Never the type, name, entity or `linkTo` (the command has no such members). Options may be added and relabelled;
   leaving out an existing key is refused `schema.option-removed` (`options`, rule `options-kept`). Rules are checked
   against the type as on add. Unknown or removed field → `schema.field-not-found` (`name`). A change that changes
   nothing is accepted and saves nothing. `default` and `clearDefault: true` together → `schema.invalid-default`
   (`clearDefault`). The default the field ends with (given or kept) must be valid against the rules it ends with: a
   change that lowers `max` below the kept default is refused `schema.invalid-default` (`default`, rule `max`) unless
   it gives a new default too.
6. **Tightened rules apply to new commands only.** A change that makes a field required, narrows a range, shortens
   `maxLength` or lowers `decimals` does not check or touch stored values; it applies to the values commands give
   from then on (spike finding 11). In particular a partial slot never demands a required field it does not name.
7. **Value checks on a slot** (field `custom.<name>` on every error):
   - unknown key → `schema.unknown-field` (rule `field-defined`, suggestion `schema.add-field`);
   - key of a removed field → `schema.field-removed` (rule `field-active`);
   - wrong JSON type or form (a number as a string, `"2026-02-30"`, `"05.11.2026"`, `"true"` for yes-no, a
     non-string link, a link with `/`) → `schema.value-wrong-type` (rule: the field type, e.g. `number`, `date`,
     `yes-no`);
   - below `min` / above `max` → `schema.value-out-of-range` (rule `min` / `max`);
   - text over the limit → `schema.value-too-long` (rule `max-length`);
   - more decimals than allowed, counted on the JSON token (decision 13) → `schema.value-too-many-decimals`
     (rule `decimals`);
   - option key not in the options → `schema.value-unknown-option` (rule `options`);
   - a full slot that ends without a value for a required field → `schema.value-required` (rule `required`); a
     partial slot that gives null (or `""`) for a required field → the same.
   Every broken value is reported (one error per field), so a caller fixes them in one go. Per field only the first broken
   check is reported (numbers: decision 13).
8. **Partial slots** (`*.update`): a key given sets the value, a key given as null (or `""` for text) clears it, a
   key left out keeps the stored value. An update that changes only custom values saves a new version; one that
   gives the stored values again changes nothing and saves nothing.
9. **Removing a field** (`schema.remove-field`) marks it removed in a new field set version: the field leaves the
   company's contracts and takes no new values (decision 7), its name stays reserved, and **no stored value is
   touched**: the current state of every record keeps it, later updates of other keys keep it, the record history and
   every posted invoice keep it. Removing an unknown or already removed field → `schema.field-not-found` (`name`).
   Bringing a removed field back (`schema.restore-field`) is not in this increment.
10. **Documents are immutable.** An invoice carries the values validated at posting, defaults filled, in
    `sales.invoice-posted`; later schema changes never change them. A refused invoice draws no number (gapless series).
11. **Restore.** `customer.restore-version` / `vendor.restore-version` restore the whole earlier state, custom values
    included, without checking them against today's fields (they are history; decision 6).
12. **Determinism.** Validation reads only the command, the field set (through the read context) and the catalog.
    No clock, no I/O. Simulate and commit run the same path.
13. **Numbers are checked on the raw JSON token** (review of #36), never after reading them into a `decimal` that could
    round. For a number or money field the checks run: JSON kind (a number); decimals; exactness; range. Decimals are
    the token's fraction digits without trailing zeros, minus its exponent: `1e-30` has 30, `2.5E-1` has 2, `7.50` has
    1, `1E2` has 0; more than the field allows → `schema.value-too-many-decimals` (so
    `1000000.0000000000000000000000000001` on a 2-decimal field is refused there, never rounded to 1000000). A token
    with more than 28 significant digits, or larger than the `decimal` range, cannot be held exactly →
    `schema.value-wrong-type` (rule `number` / `money`), e.g. a 31-digit integer. `min` and `max` compare the exact
    value (`1.5e1` is 15). The stored value is the normalized decimal without an exponent: `1E2` is stored as `100`.
14. **Company isolation of the overlay** (review of #36). `GET /contracts`, `GET /contracts/openapi.json` and MCP
    `tools/list` merge the custom fields of the caller's context company only when the caller may read that company
    (`IReadAccessPolicy.CheckRead` passes and `ICompanyAccess.Readable` contains it). Otherwise they answer the static
    contracts (200, no company's fields): naming another company's id never shows its field names or labels.

## Contract (per company)

- **Static slot**: `"custom": {"type": ["object", "null"], "properties": {}, "additionalProperties": false,
  "x-custom-fields": "<entity>"}`; never in `required`.
- **Merged slot** (`ContractSet.WithCustomFields`): `properties` has one member per active field, in placement order
  (group `main` before `more`, then `order`, then name); `additionalProperties: false`. Per type: `text` →
  `string` + `maxLength`; `number`/`money` → `number` + `minimum`/`maximum` + `x-scale` (decimals; the full contract
  also `multipleOf`); `date` → `string`, `format: date`; `yes-no` → `boolean`; `option` → `string` + `enum` of the
  keys; `link` → `string` + `maxLength: 100` + `x-reference: <linkTo>`. Every field has `title` (English label),
  `x-labels` (all labels) and `x-custom-field: {"type", "group", "order"}` (option labels under
  `x-custom-field.options: {key: {language: text}}`). On a full slot a required field without default is listed in
  `custom.required`, and then `custom` itself is required in the command. A partial slot lists nothing as required.
- **MCP tool schemas** are the merged schema made provider-safe (no `x-*`, no `multipleOf`).
- **UI metadata** (`GET /contracts`): each field is a `fields` entry with `path: "custom.<name>"`, `kind` (text,
  number, date, boolean, enum, text for link), `labels`, `required`, `scale`, `options`, `reference` (link) and
  `custom: {"type", "group", "order"}`; option fields also carry `optionLabels: {key: {language: text}}`; text fields
  `maxLength` when set; partial slots mark them `nullClears: true`.
- **Isolation.** Decision 14: only a company the caller may read contributes fields.
- **Version.** `version` of the company's contracts is the static version plus a suffix that changes with every field
  set version, so a client can tell a changed contract.
- **OpenAPI.** `GET /contracts/openapi.json` (authenticated): the company's document; the public `/openapi/v1.json`
  never names a company's fields.

## Scenarios

Test data: company EE (fiscal year 2026, Estonian pack, as in `slice-1.md`), customer **C** (Acme OÜ, DOMESTIC),
vendor **V** (DOMESTIC). "Person" is `TestContexts.Default`. Fields used below, all on `customer` unless said:

| Field | Type | Rules | Default | Placement |
| --- | --- | --- | --- | --- |
| `region` | option | `north` (North / Põhi), `south` (South / Lõuna) | — | main, 10 |
| `credit_limit` | money | min 0, max 1 000 000 (decimals 2) | — | main, 20 |
| `contract_end` | date | — | — | more, 10 |
| `vip` | yes-no | — | `false` | main, 30 |
| `account_manager` | text | maxLength 20 | — | main, 5 |
| `score` | number | min 0, max 10, decimals 1 | — | more, 20 |
| `parent` | link | linkTo `customer` | — | more, 30 |
| `project_code` (`sales-invoice`) | text | required | — | main, 0 |

### Defining fields

| # | Given | When | Then |
| --- | --- | --- | --- |
| CF1 | company EE, no fields | person: `schema.add-field` customer `region` (option, two options, labels en/et, main 10) | field set `schema.fields/{EE}:customer` v1 with `region` (not removed); history has v1 |
| CF2 | — | add each type with its rules (theory: `text` maxLength 20; `number` min 0 max 10 decimals 1; `money` min 0; `date`; `yes-no` default false; `link` to customer) | accepted; the stored definition holds the rules; `money` without decimals stores 2, `number` without decimals stores 6, others null |
| CF3 | — | add to entity `item` (no slot) / `""` | `schema.unknown-entity` (`entity`) |
| CF4 | — | name `Region`, `1region`, `re-gion`, 41 characters, `"region\n"`, `""` | `schema.invalid-field-name` (`name`) |
| CF5 | `region` active / `region` removed | add `region` again | `schema.field-exists` (`name`, rule `name-unique` / `name-reserved`) |
| CF6 | — | labels without `en`; `en` blank; label of 101 characters; language `EN` | `schema.label-required` (`labels.en`); `schema.invalid-label` (`labels.en`, `labels.en`, `labels.EN`) |
| CF7 | — | `maxLength` on number; `min` on text; `options` on text; `decimals` on date; `linkTo` on yes-no; `min`/`max` on date | `schema.rule-not-for-type` (field `maxLength`, `min`, `options`, `decimals`, `linkTo`, `min`) |
| CF8 | — | min 10 max 5; maxLength 0 and 2001; decimals 7 and -1; order 10000 | `schema.invalid-range` (`min`, `maxLength`, `decimals`, `placement.order`) |
| CF9 | — | option without options; option key `North`, duplicate key `north`; option without `labels.en`; link without `linkTo`; link to `nothing` | `schema.options-required` (`options`); `schema.invalid-option` (`options[0].key`, `options[1].key`, `options[0].labels.en`); `schema.link-target-unknown` (`linkTo`) |
| CF10 | — | default `"west"` on region; default 11 on score (max 10); default 1.25 on score (decimals 1); default `"2026-02-30"` on a date; default `"yes"` on yes-no | `schema.invalid-default` (`default`, rule `options` / `max` / `decimals` / `date` / `yes-no`) |
| CF11 | — | an agent, a plugin, the system runs `schema.add-field` (also update, remove) | `schema.needs-person` (no field, rule `person-required`); nothing saved |
| CF12 | 100 fields on customer (some removed) | add the 101st | `schema.too-many-fields` (`name`) |
| CF13 | company EE has `region` | person in company B: add `region` | accepted: field sets are per company; B's customers do not see EE's field |

### Changing and removing fields

| # | Given | When | Then |
| --- | --- | --- | --- |
| CF14 | `region` v1 | update labels, placement (more, 50) and `required` | field set v2 with the new values, type and name unchanged; v1 in the history unchanged |
| CF15 | — | update a field that does not exist / was removed | `schema.field-not-found` (`name`) |
| CF16 | `region` north/south | options north/south/east, south relabelled | accepted; options keep their order and east is added |
| CF17 | `region` north/south | options north only | `schema.option-removed` (`options`, rule `options-kept`) |
| CF18 | `score` without default | default 5; then `clearDefault`; then default 11; then default and `clearDefault` together; (default 8) max 5 alone, then max 5 with default 4 | default set; removed; `schema.invalid-default` (`default`); `schema.invalid-default` (`clearDefault`); `schema.invalid-default` (`default`, rule `max`), then accepted |
| CF19 | `region` | update with the same labels and placement | accepted, no new version |
| CF20 | `score` (number) | update `options` / `maxLength` | `schema.rule-not-for-type` |
| CF21 | `region` | `schema.remove-field` | field set v2, `region` removed (still in `fields`); not in `Active` |
| CF22 | `region` removed | remove again / remove `nothing` | `schema.field-not-found` (`name`) |

### Values on customers, vendors and invoices

| # | Given | When | Then |
| --- | --- | --- | --- |
| CF23 | all customer fields | `customer.create` C with `region` north, `credit_limit` 1500.50, `contract_end` 2027-06-30, `account_manager` "Mari", `score` 7.5, `parent` D's id | accepted; `CustomerState.Custom` holds exactly those values plus `vip` false (default) |
| CF24 | no fields | create C with `custom.region` | `schema.unknown-field` (`custom.region`, rule `field-defined`); nothing saved |
| CF25 | all fields | wrong types (theory): region 1; credit_limit "1500"; contract_end "2027-02-30", "30.06.2027", 20270630; vip "true"; account_manager 5; score true; parent 42 and "a/b" | `schema.value-wrong-type` (`custom.<name>`, rule the type) |
| CF26 | all fields | credit_limit -1 / 1000000.01; score 10.5; account_manager of 21 characters (emoji count as one); credit_limit 10.005; score 7.25; region "west" | `schema.value-out-of-range` (min / max); `schema.value-too-long` (`max-length`); `schema.value-too-many-decimals` (`decimals`); `schema.value-unknown-option` (`options`) |
| CF27 | all fields | credit_limit 10.50 (trailing zero); account_manager of 20 characters with an emoji | accepted |
| CF28 | `region` required (no default) | create C without custom / with region null | `schema.value-required` (`custom.region`, rule `required`) |
| CF29 | `vip` required with default false | create C without custom | accepted, `vip` false |
| CF30 | `vip` default false | create with `vip` true | true kept (a given value wins over the default) |
| CF31 | all fields and a required option `segment` | create with credit_limit -5, vip "no", colour "red" and no segment | four errors, one per field (`value-out-of-range`, `value-wrong-type`, `unknown-field`, `value-required`) |
| CF32 | `region` removed | create C with region north | `schema.field-removed` (`custom.region`, rule `field-active`) |
| CF33 | C with region north, credit_limit 1500 | `customer.update` custom {credit_limit: 2000} | v2: credit_limit 2000, region north kept |
| CF34 | C with region north | update custom {region: null} | v2 without region |
| CF35 | C with region north | update custom {region: north} | accepted, no new version |
| CF36 | C created; then `region` made required | update C's name only; update custom {credit_limit: 5} | both accepted (not retroactive) |
| CF37 | C created; then `region` required | update custom {region: null} | `schema.value-required` |
| CF38 | C with account_manager "Mari Maasikas"; then maxLength 5 | update C's name | accepted; the stored "Mari Maasikas" stays (tightened rules apply to new values only) |
| CF39 | any | `customer.create` / `customer.update` / `vendor.create` / `sales.post-invoice` | the step's read set has `schema.fields/{company}:<entity>` (a concurrent schema change reruns the command) |
| CF40 | C with region north; `region` removed | update C's name; read C; read C's history | region north still in the state and in every version; not in the company's contracts |
| CF41 | C v1 region north; v2 region south | `customer.restore-version` 1 | v3 region north |
| CF42 | one plan | `schema.add-field` region required, then `customer.create` without region | refused `schema.value-required` (the second step sees the first); with region given, both commit |
| CF43 | vendor fields `iban_checked` (yes-no) and `segment` (option a/b) | `vendor.create` V / `vendor.update` with valid and invalid values | as for customers: stored on `VendorState.Custom`; `schema.unknown-field`, `schema.value-unknown-option` on `custom.<name>` |
| CF44 | `project_code` required on sales-invoice, `cost_center` option | `sales.post-invoice` with project_code "P-7", cost_center "ops" | `sales.invoice-posted` carries `custom` {project_code, cost_center}; the invoice state too |
| CF45 | CF44 | post without project_code | `schema.value-required` (`custom.project_code`); no number drawn, no entry; the next accepted invoice is SI-1 |
| CF46 | SI-1 posted with project_code; then `project_code` removed | replay the event log | SI-1's state still has project_code "P-7" |
| CF47 | C created with custom | the same `customer.create` again (same command id) | the stored result; one version. Same id, other custom values → `kernel.command-id-reused` |

### Contracts

| # | Given | When | Then |
| --- | --- | --- | --- |
| CF48 | shipped distribution | generate contracts | the five slots (six with `sales.save-invoice-draft`, erratum of sales-invoice-drafts, #350) are closed empty objects with `x-custom-fields`, not required; `sales.invoice-posted` has `custom`; no other command has a slot; `schema.*` are MCP tools with labels en/et and scope `setup.admin` |
| CF49 | company field sets | `WithCustomFields` | merged `custom` per decision "Contract": types, enum, min/max, maxLength, format, x-reference, x-scale, labels, placement order, required on full slots only (and `custom` required then), nothing required on partial slots, removed fields left out, other commands unchanged, provider-safe tool schemas |
| CF50 | CF49 | UI metadata | `fields` entries for `custom.<name>` as in "Contract" |
| CF51 | two sets that differ / equal | `WithCustomFields` | versions differ / are equal; no active field → the static contracts unchanged |
| CF52 | host with the in-memory kernel | person adds `region` over REST; GET `/contracts`; MCP `tools/list`; GET `/contracts/openapi.json`; update the label; remove it | each surface shows the field right after the add (no restart), the new label after the update, nothing after the removal; the version changes each time; public `/openapi/v1.json` never shows it |
| CF53 | companies A and B | A adds `region` | B's contracts do not show it |
| CF54 | host | REST `customer.create` with an unknown key / MCP agent | refusal with code `schema.unknown-field`, field `custom.<name>`; an agent's `schema.add-field` over MCP → `schema.needs-person` |

### Web

| # | Given | When | Then |
| --- | --- | --- | --- |
| CF55 | metadata of `customer.create` with the fields above | the generated form renders | each custom field with its label in the UI language (Piirkond / Region), widget by type (option as a choice with option labels, money and number with their scale, date, yes/no, text, link as a lookup of `customer`), required marked; `main` fields in placement order after the command's own fields; `more` fields behind "More fields" |
| CF56 | CF55 | the person fills region and credit limit and saves | the body has `"custom": {"region": "north", "credit_limit": 1500.50}` (exact decimal) and no `custom.region` member; custom fields left empty are not sent |
| CF57 | CF55 | the server refuses with field `custom.credit_limit` | the error shows on the credit limit field |
| CF65 | a designed `customer.create` view that has its own section `more`, and fields in group `more` | lay out the form | exactly one section `more`; each custom field appears once |

### Review of #36 (2 Dec)

| # | Given | When | Then |
| --- | --- | --- | --- |
| CF58 | `whole` (number, decimals 0), `big` (number, no rules), `credit_limit`, `score` | create with whole `1e-30`; credit_limit `1000000.0000000000000000000000000001`; big `1234567890123456789012345678901`; score `2.5E-1`; score `1.5e1` | `schema.value-too-many-decimals` (`decimals`); `schema.value-too-many-decimals` (`decimals`); `schema.value-wrong-type` (`number`); `schema.value-too-many-decimals`; `schema.value-out-of-range` (`max`) |
| CF59 | CF58 | create with credit_limit `1E2`, score `7.50` | accepted; credit_limit stored as `100` (no exponent), score 7.5 |
| CF60 | — | option field with 200 options / 201; update adding the 201st | accepted / `schema.too-many-options` (`options`) both ways |
| CF61 | — | labels in 20 / 21 languages; an option's labels in 21 languages | accepted / `schema.too-many-labels` (`labels`, `options[0].labels`) |
| CF62 | — | an option label of 100 / 101 characters | accepted / `schema.invalid-label` (`options[0].labels.en`) |
| CF63 | fields of 200 options with 100-character English labels (about 25 KiB each) | add the first, the second, the third; update the second with Estonian labels on every option | first two accepted; the third and the update refused `schema.field-set-too-large` (`name`, rule `field-set-size`) |
| CF64 | PostgreSQL; a `customer.create` held between its phases | another server adds `vip` (required, default false), or `region` (required, no default) | the create reruns and commits with `vip` false; with `region` it is refused `schema.value-required` (`custom.region`) and saves nothing |
| CF66 | company A has `region`, company B has `segment`; a person who may read only A | `GET /contracts`, `GET /contracts/openapi.json` and MCP `tools/list` naming company B; the same naming A | B: 200, static contracts, no `segment`; A: `region` shown |

## Invariants (property tests)

- **P1 Values are always valid against the definitions in force.** Random sequences of schema commands and customer
  commands: every value a committed command gave (and every default it got) is valid against the field set in force
  when it committed; no stored key was ever unknown; a create always ends with every active required field.
- **P2 Removing a field never loses history.** Every value ever stored stays in every later version of the record
  until a command names that key; removing fields never changes a record.
- **P3 Simulate equals commit; replay equals state.** Every step's simulation agrees with its execution and changes
  nothing; replaying the event log rebuilds identical invoice states with their custom values.
- **P4 Gapless invoice numbers** while invoices are refused for their custom values.

## Not in this increment

Patterns (regex) on text fields (the spike's safe subset); `schema.restore-field`; custom fields on lines
(`sales-invoice-line`), purchase invoices, items, projects and other entities; filters, sorting and indexes on custom
fields (#271 list indexes are not extended); showing custom values on record pages, lists and grids (the record read
does not return them yet); policies and reports reading custom fields; link existence checks (shape only, spike
finding 8); money precision from the document currency (open question 3); validator or defaulter plugins on custom
fields; the `LISTEN/NOTIFY` push invalidation and MCP `tools/list_changed` (contracts are read per request);
bulk-filling a new required field on existing records.

## Notes for the decisions log (#194)

- Labels reach agents as MCP tool titles. They are written by a person with `setup.admin`, not taken from documents,
  so this is acceptable under design rule 7.
- Money fields have no currency (open question 3): a decision to review when amounts with currency arrive.
- Link values are ids only; when record pages show them, they must be resolved within the caller's company (later).

## Open questions (with the choice made)

1. **Kernel built-in or module?** Built-in commands surfaced by a `schema` module, like `schedule.*`: the design doc
   makes the overlay part of the kernel, and a host must not be able to install entities without their validation.
2. **Label languages.** `en` required, other languages optional (the UI falls back to English). Requiring `et` in the
   core would make a language of one country mandatory for every tenant; the Estonian UI shows English until an
   administrator adds `et`. The brief asked for en/et labels: both are accepted and shown.
3. **Money precision.** A money field has its own `decimals` (default 2, 0 for a zero-decimal currency) and no
   currency; taking the precision from the document currency (JPY 0) is left for the increment that adds line fields
   and amounts with currency (spike finding 7).
4. **Field sets per entity, not per field.** One record per company and entity, so one read gives a command every
   definition and one version guards it; the history still shows each field's changes.
5. **Defaults on create only.** A default fills a full slot (create, post); updates never fill, so a default added
   later never silently changes existing records.
6. **Update clears a default with `clearDefault`.** `Optional<JsonElement?>` cannot be generated into a contract
   (the generator supports `Optional` of JSON scalars only), so an explicit flag clears (spike finding 12).
7. **Error code namespace.** Definition and value errors are owned by `schema.*` (the kernel's custom field
   surface), with `value-*` codes for values, so an agent can tell a bad value from a bad definition.
8. **Link values are ids as text** (1-100 characters, no `/`), not GUIDs only: entities with code keys (accounts,
   projects) can be linked later without a contract change.
9. **Restore takes the old values as they were** (decision 11): a restored version is history, not new input.
10. **Value errors stop the command before its own checks** (implementer, 2 Dec). The kernel checks the `custom`
    slot after defaulters and before validators and the handler; a refusal lists every custom value error, but not
    the command's other errors (a missing name is reported once the values are fixed). Keeps the step pure and the
    order the same in simulate and execute; combining both lists is a later refinement if callers ask for it.
11. **A field set is never restored with `record.restore-version`** (implementer). The generic restore would bring
    back a removed field or an older version number past the `schema.*` checks; it is refused
    `kernel.reserved-stream` (field `record`). Change the field with `schema.update-field` instead.
12. **Label languages are 2-3 lowercase letters** (ISO 639-1/-2 codes, no region subtags such as `en-GB`), stored
    ordered by length then ordinally, so PostgreSQL `jsonb` and memory read back the same order.
13. **Text fields carry their effective limit in the contract** (`maxLength` = the field's own or 2000), so a form
    stops at the length the kernel accepts. The REST reader leaves a custom field's decimals to the kernel, so a
    caller gets `schema.value-too-many-decimals` on REST, MCP and in plans alike (not `contract.invalid-payload`).
14. **Designed form views** (`views/*`) that do not place a custom field show it behind "More fields" (a required one
    with the view's missing required fields), so a company's field is never hidden by a designed layout.
