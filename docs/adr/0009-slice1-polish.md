# ADR 0009: Slice 1 polish — names, line texts, defaults, quieter forms

Status: accepted for Slice 1 (polish before Villem's click-through). Date: 2026-11-05. Amends ADR 0007
items 3 and 6 and ADR 0008 item 6.

A click-through of Slice 1 on the real server showed people as ids, journal lines without text, a
technical error for an empty field, lookups declared twice and a few smaller rough edges. These are the
decisions made to fix them.

## People and agents by name

1. **`GET /principals/{id}` resolves a principal for display** (`PrincipalResponse`: `id`, `kind`,
   `name`, `email`, `onBehalfOf`). `kind` is the actor kind explain and history already write
   (`person`, `agent`, `plugin`), so the web app can look up any `ActorRef` it shows. It sits in the
   authenticated contract group behind the same read check as `/records` (a company the caller has a
   role in), and answers 404 `principal.not-found` for an unknown id or a principal of another tenant.
   The seam is `IPrincipalDirectory` (NewDay.Contracts); identity implements it from its store:
   - a **person** who has, or had, a membership in the caller's tenant (history must still name people
     who left): display name and email;
   - an **agent** principal of the tenant: its client's display name ("MCP client") and its owner as
     `onBehalfOf`, so the UI reads "Agent · MCP client for Dev Accountant";
   - a **service** client's principal of the tenant: kind `plugin`, the client's display name.
   Without identity, the development stand-in names the development caller's person and agent
   (Development and Testing only; anywhere else it finds nobody).
2. **The web app resolves and caches.** One request per principal id per session (concurrent asks
   share it; 404 is cached, a failed request is not). Persons show their display name with the email
   as the element's title; until a name arrives (or without one) the id is shown, as before. The top
   bar shows the signed-in person's name from the token and never the token's subject id; its menu adds
   the email from the principal read.
3. Persons are named by **display name**, not email, because a real directory (Entra) has real names;
   the dev users are "Dev Accountant" (`accountant@dev`) and "Dev Admin" (`admin@dev`).

## Journal line texts

4. **Every line of a sales invoice and credit memo entry has a text** (amends ADR 0007 item 6):
   - receivables: `{number} {customer name}` — the name stored on the posted invoice, so a credit memo
     shows the name the invoice had (`SC-1 Kuusk ja Kask OÜ`); *(amended by ADR 0024: the line reads `{number}`
     only, the party named by its `PartyRef` and its name rendered at read time, so no ledger text holds a
     person's name)*;
   - revenue: `{number} {product posting group descriptions}` — the descriptions of the product posting
     groups of the lines in that revenue line (grouping is unchanged: account and dimensions), distinct,
     in order of first appearance, joined by ", " (`SI-1 Teenused`, `SI-1 Teenused, Kaubad`); a product
     group without a record shows its code;
   - tax: unchanged (`SI-1 Standardmäär 24%`).
   The customer name is master data and the group descriptions are setup data (only `setup.admin`
   changes them), both in the company's language. **The invoice line's own description is never copied
   into the ledger**: it is document text a caller (or an agent reading an email) typed, and ADR 0002
   item 9 keeps such text out of entry and line descriptions, which explain shows to agents.
5. **Product posting groups become master data.** They were only codes in the general posting setup,
   so there was nothing to name a revenue line by. `posting.create-product-group` and
   `posting.update-product-group` (scope `setup.admin` through `posting.*`) keep a code and a
   description, like customer posting groups (events, versions). The general posting setup does not
   require the group to exist (companies set up before this keep working). The Estonian pack, version 3,
   adds SERVICES "Teenused" and GOODS "Kaubad"; a company that applied version 2 gets them when version 3
   is applied. The `product-posting-group` lookup now shows the description as detail. A local database
   seeded before this change keeps its version 2 setup (the demo seed does not re-apply packs), so its
   revenue lines read `SI-1 SERVICES` until the groups are created.

## Payment terms default

6. **Payment terms are optional on `customer.create`** (amends ADR 0007 item 3): `PaymentTermsDays` is
   `int?`; left out or null, the customer gets **14 days** (`SalesDefaults.PaymentTermsDays`, the spec's
   C1 value and the usual Estonian term). An explicit 0 still means due on the document date. Chosen over
   a domain error because an empty field has an obvious, safe meaning and a first-time user should not be
   stopped by it. There is no company-level setting yet; the sales setup record (with the number series
   choice, ADR 0007 item 8) will hold it, and the constant becomes its default.

## Readable refusals and quieter forms

7. **A missing value is refused readably.** `CommandReader` turns a JSON null or a missing member that
   the command record needs into `contract.invalid-payload` with field = the member path, rule
   `required` and the message `{path} is required.`, instead of the serializer's message with .NET type
   names. The web app shows it on the field as "Required." in the UI language.
8. **The live simulation waits for the required fields.** The web form simulates only when every
   required field (and every field of every line of a required lines field) has a value; until then the
   preview says "Fill in the required fields to see the journal lines." Posting is not blocked by this:
   the server still answers with typed errors.

## UI metadata

9. **Lookups come from the generated `reference`** (amends ADR 0008 item 6). The web adapter reads each
   field's `reference` from `/contracts`; the sales views no longer carry `lookup` field hints (the
   invoice keeps its `currencyField` hint for money), and a uuid member is a picker only when the
   contract says so. `applyFieldHints` still applies `lookup` hints of other views.

## Smaller fixes

10. History lists only changes of fields the record shows (no internal `version`, ids or a posted
    document's raw state); a posted document's creation row shows "—" next to its command. A record
    header shows "—" for an empty value, like the details. A list whose entity has a `<entity>.create`
    command (customers) offers it next to its title.

    **Amended (#221):** a grid view may name the form that creates its rows, `"create": { "view": "<form
    view id>" }` (Sales invoices → *New sales invoice*, the designed `sales.invoice` form, labelled with
    its title). `validateView` refuses a name that is not a form view served with it (`view.unknown-view`,
    `view.not-a-form`); the `<entity>.create` convention stays the fallback. The button shows only when the
    user's scopes cover the command's `scopes`, which the generated UI metadata now carries from the
    server's scope catalog (no scopes listed: shown, the server still decides).
