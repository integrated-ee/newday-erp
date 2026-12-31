# Web (`web/`)

> The browser app for people: sign-in, company switch, the command palette, Estonian and English, and the screens that
> render commands, lists and records **from the server's UI metadata** rather than from hand-written screens. It holds
> no business rules: amounts, totals and journal lines come from the server (simulate, records, explain), and the server
> decides every permission. It talks to the [Host](Host.md)'s REST surface and token service; agents do not use it.
> A local mock API (`web/mock`) imitates the same routes for UI work and smoke tests.

**Specs:** [ui-permissions](../../specs/ui-permissions.md), [explain-palette-et](../../specs/explain-palette-et.md),
[form-usability](../../specs/form-usability.md), [ui-polish](../../specs/ui-polish.md),
[list-usability-2](../../specs/list-usability-2.md), [slice-4/list-usability](../../specs/slice-4/list-usability.md),
[filter-pickers](../../specs/filter-pickers.md), [reports-and-navigation-ui](../../specs/reports-and-navigation-ui.md),
[file-upload](../../specs/file-upload.md), [bank-web](../../specs/bank-web.md),
[vat-returns-web](../../specs/vat-returns-web.md), [home-key-figures](../../specs/home-key-figures.md),
[system-modules](../../specs/system-modules.md), [general-journal-ui](../../specs/general-journal-ui.md),
[recurring-journal-ui](../../specs/recurring-journal-ui.md), [slice-4/ui-hints](../../specs/slice-4/ui-hints.md),
[slice-4/company-time-zone](../../specs/slice-4/company-time-zone.md),
[generated-module-routes](../../specs/generated-module-routes.md) (GR27–GR28, the generated route types),
[command-warnings](../../specs/command-warnings.md) (section 9, warnings in the web),
[company-archive](../../specs/company-archive.md) (section 6, archived companies in the web),
[sales-invoice-drafts](../../specs/sales-invoice-drafts.md) (section 6, *Save draft* and the field type `custom`),
[standard-reports](../../specs/standard-reports.md) (section 5 and errata SRG1–SRG11, the VAT reconciliation page),
[approval-review-card](../../specs/approval-review-card.md) (increment A2 and its errata RVA20–RVA48, the approval card),
[agent-journals](../../specs/agent-journals.md) (a journal the reader's own agent prepared),
[slice-1](../../specs/slice-1.md) (acceptance test).
**ADRs:** [0004 web UI shell](../../adr/0004-web-ui-shell.md),
[0005 record and explain UI](../../adr/0005-record-and-explain-ui.md),
[0008 slice 1 read surface](../../adr/0008-slice1-read-surface.md), [0009 slice 1 polish](../../adr/0009-slice1-polish.md),
[0016 UI texts as code attributes](../../adr/0016-ui-texts-as-code-attributes.md),
[0025 general journal UI](../../adr/0025-general-journal-ui.md),
[0026 list usability on every list](../../adr/0026-list-usability-on-every-list.md).
**Design:** [visual language](../../design/visual-language.md).
**Reference:** the commands, queries and views it renders are in [reference](../reference/README.md).

## Concepts

- **Contract catalog**: `GET /contracts` — commands, events, queries and records with their fields, labels (en/et),
  UI hints, scopes, record UI extensions (`sections`, `fieldOrder`, `hiddenFields`, #553 — rendered by `RecordView`)
  and the server's message catalogue. Client model in `src/contracts/types.ts`.
- **View definition**: data, not code (`src/views/viewDefinition.ts`), shipped by modules at `GET /views`. Kinds:
  `form` (lays out one command), `grid` (shows one query), `page` (puts an app page such as `reports` in the navigation).
  Optional: sections, columns, filters, preview (`journal-lines` or `totals`), totals read from simulate events,
  field hints, a create action, palette keywords, defaults such as `$today`, navigation `section`/`navOrder`, `scope`.
- **Widget catalog**: the fixed set of widgets a view may use (`src/views/catalog.ts`): `text`, `number`, `money`,
  `date`, `lookup`, `grid`, `journal-lines`, `form-section`, `error-display`, `record-header`, `tag`.
- **Session**: the signed-in user, the loaded catalog and views, the companies and the active company, and the
  `permitted` / `operationPermitted` predicates (`src/shell/session.tsx`). The companies are every company the person
  may see, archived ones too, each with `archived` (a row without it, from an older server, is active), in one order by
  name that the app makes itself (`byName` in `src/shell/companies.ts`: `Intl.Collator` in the UI language,
  case-insensitive, numbers by value, equal names by id), whatever order the list arrives in. The active company is the
  remembered one when it is in the list, archived or not; else the first active company by name; with no active
  company, the first archived one by name (spec company-archive CA56–CA58). After a committed `company.set-time-zone`,
  `company.set-country`, `company.archive` or `company.unarchive`, sent by the person or carried out by their approval
  (#116), the session reads
  `/companies` again (`refreshingCompanies`; `foundCommitted` when the card finds the request approved and no answer said
  so: it was lost, or another person approved). After `company.archive` of the company the app is in, it moves to the
  first active company by name, remembers it and keeps the names of both for the notice (`archiveMove`, CA53), and the
  app frame then opens Home; with no other active company, and when another person approved the archive, it stays there,
  on the same page, remembered, and the banner shows (CA54).

## Stack and build

| Part | What |
|---|---|
| Language and UI | TypeScript 7, React 19, React Router 8 (data router: `createBrowserRouter`) |
| Components | Radix UI dialog and dropdown menu, Tabler icons (all MIT) |
| Sign-in | `oidc-client-ts` |
| Build | Vite 8 (Rolldown); third-party code in its own `vendor` chunk; `npm run build` = `tsc`, `vite build`, then `scripts/third-party-licenses.mjs` (licence texts into `dist/`) |
| Tests | Vitest 5 with jsdom and Testing Library; Playwright for e2e |
| Contract types | `openapi-typescript` (dev only) |
| Styling | plain CSS: `src/styles/tokens.css` (the only place colours, type, spacing, radius and borders are defined) and `src/styles/app.css` |

Node 22.15 or later. Modes (`vite.config.ts`):

- `npm run dev`: real API. `/api` is proxied to `NEWDAY_API_URL`, else Aspire's `services__server__http__0`, else
  `http://localhost:5180`, with the `/api` prefix stripped. Port `PORT` or 5173, strict.
- `npm run dev:mock` (or `NEWDAY_MOCK=1`): the Vite plugin `mock/vitePlugin.ts` serves `/api/*` from `MockServer`
  (`mock/handlers.ts`, `mock/data.ts`) and the app uses dev sign-in. **Building with the mock is refused**, so dev
  sign-in never ships. The mock's `/companies` says `archived` on every row and leaves archived companies out unless
  asked with `includeArchived=true`; its `company.archive` / `company.unarchive` archive and unarchive the header's
  company. In an archived company it answers no request but one for exactly `company.unarchive`, as the server does; other
  commands it does not refuse there (company-archive).

Runtime configuration (`src/config.ts`, Vite env): `VITE_API_BASE_URL` (default `/api`), `VITE_OIDC_AUTHORITY`
(default `http://localhost:5180`), `VITE_OIDC_CLIENT_ID` (default `newday-web`), `VITE_OIDC_SCOPE` (unset: ask for the
scopes the token service advertises, U86–U89). Redirect `{origin}/signin-callback`, post-logout `{origin}/`.

**Docker** (`web/Dockerfile`, build context the repository root because the build type-checks against `contracts/`):
Node 22 build with the `VITE_*` values as build arguments, then `nginx-unprivileged` on port 8080. `nginx/default.conf.template`
serves `/healthz`, caches `/assets/` for a year, serves `index.html` for every other path with `no-cache`, and sets a
Content-Security-Policy with `${API_ORIGIN}` filled in at container start (`connect-src`, `frame-src`, `form-action`),
`blob:` allowed for images only (the company logo page, #503, and a waiting logo in the queue and on the approval card, #920),
plus `nosniff`, `Referrer-Policy`, HSTS and `frame-ancestors 'none'`. Used by the dev environment in Azure. The image
serves `/LICENSE.txt` and `/third-party-licenses.txt` as UTF-8 (#658): the last step of `npm run build`,
`scripts/third-party-licenses.mjs`, writes the licence and notice files of every production package from
`node_modules` into `dist/`, and stops the build when a package ships no licence file and names a licence other than
MIT.

## Streams and state

None on the server. In the browser: the OIDC user in `sessionStorage`; the chosen language (`newday.locale`), the
active company (`newday.company`, an archived one too, spec company-archive CA56) and the open/closed navigation
sections in `localStorage`. List state (search, sort, filters) lives in
the address bar (LU59, LU60).

## Commands

The web app issues no command of its own. It runs any catalog command through `POST /commands/{name}` and dry-runs it
with `POST /commands/{name}/simulate`. A record action with `each` (below) sends one plan instead: `simulatePlan` posts
`{ planId, steps: [{ command, input }] }` to `POST /simulate` and `executePlan` posts the very same body to
`POST /plans` (each step's `input` holds its own `commandId`, as the server's `PlanRequest` reads it). A refusal is a result with typed errors, shown by `ErrorDisplay` in the UI
language; a suggested next command opens as a link.

**Warnings** ([command-warnings](../../specs/command-warnings.md) section 9, #324). What a command was accepted (or would
be) despite: `CommandResult.warnings` (the body's top-level `warnings`, else every step's in step order; a duplicate
answers with the stored ones), `PlanStepOutcome.command` and `.warnings`, `PlanOutcome.warnings`, `RecordChange.warnings`
and the explain `CommandTrace.warnings` (absent reads as none). They never block and are never a dialog; a refusal's
warnings are not shown (decision 12). One shared renderer, `widgets/WarningList.tsx` (next to `ErrorDisplay`): a heading
(*Warnings* / *Hoiatused* unless given), per warning the tag *Warning* / *Hoiatus*, an optional label and ": " (a field's
label, a row's key, a follow-up's command), the text from the message catalogue by code (`localizeWarning` in
`i18n/serverText.ts`; else the `message` as sent, in both languages), and on its own line the catalogue's `[NextStep]`
text when the code has one, then an optional link to the record it is about (`link`). Class `notice notice-warning`
inside a `role="status"` region that is mounted empty and
filled after mount; an empty list renders nothing. `WarningTexts` lists the texts alone (cells). Where they show:

- **Form preview**: above the number and the journal lines, with the field label. A form without a preview does not
  simulate for them (decision 9); leaving a field of a form whose values were never simulated (opened filled in)
  simulates them, as after a change (not while submitting; spec erratum 28).
- **Landing** on the record after saving (U50): under the *Saved* notice. The form hands the warnings and the labels of
  the fields they name to the record page in the history entry (`CommitLanding.warnings`, `.fieldLabels`), taken once
  like the notice (not again on reload, Back or Forward) and kept with that record's entity and id, so moving to
  another record does not show them. The record landed on: a record action whose commit drew no number lands on the
  record it was started from when the commit's events name it (`landingOrigin`: reversing MP-1 changes MO-1 first and
  still lands on MP-1, production-web PW135); otherwise the first record the events name, so a credit memo lands on
  the credit memo.
- **Result page** (`CommittedResult`, a commit without a landing): under *Done* and the number, with field labels.
- **Each**: a count above the table (*1 warning — check it before you execute.* / *{count} warnings — …*), each row's
  warnings in its outcome cell (no field label), follow-ups' warnings after the table named by the command's label (the
  adapted step's `command`); after *Execute* and while waiting for approval, *With warnings:* with each warning named by
  its row or command.
- **History**: a *Warnings* column only when some change has warnings.
- **Grids**: a read member with the hint `warnings: true` (the C# `[Warnings]`, type `lines`; the activity log's
  *Warnings* column) shows each warning's text in any grid (`records/gridColumns.tsx`), so other lists can reuse it.
- **Explain**: under the command's reason, *Warnings* and the stored warnings of the posting command.
- **VAT period page**: each annex warning names its party by number only; the page shows the party's current name from
  `preview.warningParties` (matched by `confirmKey`) in bold before the warning's text (CW58, IN52).

## Events

Not consumed. Event labels from the catalog name a command's result events (E21), the kernel's own too (`messages.events`).

## Read side

**API client.** `ApiClient` (`src/api/client.ts`) is the interface; `HttpApiClient` (`src/api/http.ts`) implements it
and the module clients (documents, reports, bank, downloads, VAT returns, annual reports, key figures, system, approvals). It sends the bearer
token and `X-Company-Id`, pages with `after` and the `X-Next-After` header (plus `X-Query-Summary` for grid summaries such as WIP reconciliation unreferenced-balance checks, #538), reloads the catalog after `feature.*` or
`release-ring.set` commits (FF43), also as part of a person's approval, and on 401 signs in again. A committed answer
names the other commands it carried out in `CommandResult.alsoRan` (#116). `src/api/adapt.ts` adapts the wire format (including
commands that arrive as JSON Schema with `x-` annotations) to the client model and parses JSON with exact decimals.
A command's own `hints` become `CommandMeta.hint`, per language and without falling back to the other one. A command with no members (`fields: []` beside a schema, e.g.
`company.archive`) is read in the server's shape, so its form still sends a `commandId` (spec company-archive CA59).

Routes it reads: `/contracts`, `/views`, `/companies?includeArchived=true` (company-archive CA29), `/queue`, `/approvals/{approvalId}`, `/me/commands`, `/queries/{name}`, `/lookup/{entity}`,
`/records/{entity}/{id}`, `/history/{category}/{key}`, `/explain`, `/principals/{id}`, `/home/key-figures`,
`/reports`, `/reports/run/{code}`, `/reports/gl-detail`, `/reports/aged/{kind}`, `/reports/explain`, `/vat/periods`,
`/vat/periods/{returnCode}/{periodStart}`, `/vat/reconciliation/{returnCode}`, `/annual-reports`,
`/annual-reports/{definition}/{fiscalYearStart}` (and its
`/file`), `/annual-reports/{definition}/mapping`, `/system/modules`, `/bank/statements`, `/attachments/content`,
`/attachments/{id}/content`, `/documents/{type}/{number}`; it posts plans to `/simulate` and `/plans`.

A report read that the server refuses with typed errors (400, 403, 404, or 503 when it is busy or cannot read) rejects
with `ReportRequestError`, for a 503 with the seconds of the `Retry-After` header (`retryAfterSeconds`, #95). An
annual report read (the years, a report, its mapping) refused the same way rejects with `AnnualReportRequestError`
(without the seconds of `Retry-After`), and the page and its *Mapping* tab show the server's reason (`FailureNotice` in
`src/annualReport/common.tsx`). A VAT period read rejects with `VatReturnsRequestError` for the same statuses. The pages show the reason in the UI language;
any other failure is *Could not load …*.

**Generated route types.** `scripts/generate-contracts.mjs` (`npm run contracts:generate`) runs `openapi-typescript` on
`contracts/openapi.json` and writes three files. `src/api/generated/openapi.ts` keeps only the paths that carry a route
operation (`x-operation`) and the schemas they reach (GR28): commands and the generic surface have their own clients, so
a command change never touches this file. `src/api/generated/reads.ts` holds the generic reads named in the script's
`READS`, today `GET /approvals/{approvalId}` ([approval-review-card](../../specs/approval-review-card.md), A1); a read
that is gone from the contract stops the script. `src/api/generated/results.ts` holds the schemas named in `RESULTS`,
today `CommandResult`, which types the steps of the approval card's effect. It runs under TypeScript 5 through a
`module.registerHooks` alias (`typescript-5`), since TypeScript 7 has no JS API. `--check` fails when a file is stale;
`tools/merge-main.sh` and the test `reports.generatedTypes.test.ts` run it. Used by `src/api/reports.ts`,
`vatReconciliation.ts`, `system.ts` and `keyFigures.ts`.

## How pages come from UI metadata

1. After sign-in `SessionProvider` loads `/contracts`, `/views` and `/companies` together. Views are untrusted data
   (an agent may draft one): only those that pass `validateView` (known kind, known command or query, widgets from the
   catalog and compatible with the field type, ...) are used; the others are reported in the console. A form view with
   sections must place every required field of its command (`view.missing-required-field`), but not a company's custom
   field, which a view made for every company cannot know (#503,
   [invoice-logo-and-address](../../specs/invoice-logo-and-address.md) decision 13).
2. **Navigation** (`navigationSections`): grid and page views only, never forms; views without a section first, then
   sections by `order`, inside a section by `navOrder`; a view whose `scope` the user lacks is left out. Since #504
   there are nine sections, *Inventory* / *Ladu* (25) and *Manufacturing* / *Tootmine* (27) between Purchases and
   Finance; nothing in the web names them, they come from the views. The list a record belongs to (breadcrumb, the
   current sidebar entry, the way back from a missing record) is `listViewForEntity(entity, views, queries, scopes)`:
   the first grid of the entity in navigation order (section `order`, then `navOrder`) among those the person may see,
   else the first in navigation order regardless (`item` → *Items*, never *Stock on hand*; a hidden *Cost versions*
   is still the breadcrumb; spec operations-web OW6, OW6a).
3. **Forms** (`FormRenderer`): `/commands/:name` uses the command's designed form view if there is one, otherwise the
   generated form. Only a form with nothing to fill in (no visible field; the Reason box does not count, e.g.
   `company.archive`) shows its command's hint (`[Hint]`, metadata `hints`) under the title until the command commits,
   and only in the person's language: with no hint in that language nothing is shown, never the other language's
   (company-archive CA59). Forms with fields show no command hint; those hints are written for API callers.
   A designed view with sections shows its fields where it places them and hides an optional field it does not place. A
   company's custom fields always show (`designedLayout`): a required one at once, in a last section *Other fields* / *Muud
   väljad*, an optional one behind *More fields* / *Rohkem välju*.
   Without designed sections the layout algorithm (`layoutAlgorithm.ts`) groups fields by importance
   (primary, secondary, tertiary → a "More" section), puts wide fields (lines, long text) across, and uses 1 column
   under 640 px, at most 2 under 1024 px, at most 3 above. The widget is the hinted one if compatible, else the
   default per field type (`reference`/`enum`/`boolean` → `lookup`, `lines` → `grid`, ...). Hidden and `id` fields are
   not shown. An array field with a reference (metadata `kind: "array"` with `reference`, or a schema array with
   `x-reference`; today only `stock.post-count`'s `countedBy`, #140 A2) is adapted as `{ type: 'reference', reference,
   multiple: true }` (`FieldMeta.multiple`): the form shows `MultiLookupWidget` (the picked records as tags with a remove
   button, a lookup that adds one more, no record twice), errors on one pick (`countedBy[1]`) show on the picker, and
   `buildPayload` / `serializeCommand` send an array of the picked ids (one pick is still an array). Every change runs simulate after 150 ms (aborting the previous call); the preview shows the server's
   journal lines and totals. Unposted forms are guarded on leave (`LeaveGuard`, `useBlocker`); a company switch is no
   navigation, so the guard gives its question to the app frame (`AskFirstContext`), which asks before it switches (#1009); the current company chosen again only reads a failed command list again. After Leave the cursor goes to `#main` when the next page takes it nowhere itself. In a lines grid
   (F26, F27) Enter moves to the next cell and from the last cell adds a line (or goes to the next line); Ctrl+Delete
   removes the line. The cursor moves in the commit that draws the new line (a layout effect, #901), so a render that was
   already under way cannot take the request. Removing a line, with Ctrl+Delete or its trash button, puts the cursor in
   the line that takes its place, or the last one, and on Add line when none is left. Since orders O2 (#194) a line also ends when Enter is pressed in an optional cell and only
   optional, empty cells follow it (each cell's `td` carries `data-field`), so a sales invoice line ends at Tax
   category without walking through Shipment no., Shipment line no. and Supply date. From a required cell Enter still
   moves on, so the first optional cell is always reached.
   **Standard codes (#1014).** A reference to a lookup whose metadata says `codesOf` (today `country`, `region`) is shown by
   `CodeLookup`: the server's codes, read once per form, named by the browser's `Intl.DisplayNames` in the UI language and
   searched here by name and code. Every picker takes typed
   text without its accents, and keeps the option of the arrow keys in view. A code without a name shows alone; a stored code that is not on the list stays, with a note.
   **Tertiary line cells (#478).** A line field the contract marks tertiary (`x-ui.importance: "tertiary"` on the item
   schema, from `[Importance(FieldImportance.Tertiary)]` on the C# line record; today a `SalesLine`'s `shipmentNo`,
   `shipmentLineNo` and `supplyDate`, so the sales invoice, the credit memo with lines and the quote forms alike) is
   not a column by default: a line typed by hand keeps the table narrow enough to sit beside the Simulation panel.
   `lineColumns.ts` decides the columns: a tertiary cell is shown when the grid's "More line fields" toggle (a button
   beside Add line, `aria-expanded`, `aria-controls` the table) is open, when any line has a value or an error in it,
   and stays shown once revealed that way (it does not vanish when its last value is cleared; a new form starts over).
   Text that does not parse (an invalid date, a code that matches nothing) reveals its cell like an error, so it can
   never sit behind the toggle; as a safety net Post opens the grid's toggle when its first invalid cell is not
   rendered, then focuses it. When "Fewer line fields" removes its own button, focus goes to Add line.
   A required tertiary cell is always a column. Hidden cells are not rendered, so Enter and Tab walk only the shown
   cells and a sales line still ends at Tax category.
4. **Lists** (`GridViewRenderer`): the query's rows in the view's columns, with search, sortable headers and the view's
   filters (selects, lookup pickers, single-date filters such as *Planning date* / `asOf` (#544, list-usability-2 §6 LV85–LV89), date ranges, amount ranges). The server answers every search, sort and filter;
   rows are never filtered or sorted in the browser. A picker filter in the query's `filterMultiple`
   (`MultiReferenceFilter`, filter-pickers FP71–FP74) shows the shared `MultiLookupWidget`: each pick adds a tag
   ("Remove {label}" / "Eemalda {label}", erratum PE14), the values go as one comma-separated parameter, and values
   from the address are sent at once and labelled by one lookup each. While a filter in the query's `filterRequired`
   is empty (list-usability-2 LV81–LV83) the grid sends no request (`usePagedQuery`'s `enabled`) and says "Fill in
   {field} to see this." / "Selle nägemiseks täida {field}." for the first one; `validateView` refuses a grid view that
   leaves one out of its `filters` with one `view.invalid-shape` at `filters` per missing filter, naming it (LV84,
   erratum PE15). `adaptQuery` keeps only entries of both lists that name a filter of the query. A create button appears when the view names a form or the entity
   has an `<entity>.create` command, and the session permits it; a grid view with `create: false` offers none whatever
   its entity's commands (`listCreateAction`; `validateView` accepts `false` or `{ view }` and refuses anything else
   with `view.invalid-shape` at `create`).
   **Which record a row opens** (`rowRecord` / `recordHref` in `recordModel.ts`, spec operations-web "OpenField"): the
   row's `id` in the query's entity, unless the query has an `openField` (UI metadata `queries[].openField`); then the
   row's value of that member (empty: the row is no link, e.g. `stock.on-hand` → `item/{itemNo}`). When the `openField`
   column has a `link` hint, the row's link fields name the entity and the id, so a stock ledger row opens its document's
   own record and a standard revaluation (empty entity) is no link. The grid page and a record's related lists use the
   same rule.
5. **Records** (`RecordView`, `/records/:entity/:id`): header, details, lines, journal entries, related lists, the
   History tab (`/history`), attachments and issued documents; amounts with an explain hint open the explain panel
   (`/explain`). `/records/:entity/:id/do/:command` opens a command offered on the record, prefilled from it and
   simulated at once (e.g. credit a posted invoice). The record page opens it with `?expected=` (the version on screen,
   `actionSearch`), so an action checks against what the person saw there. An action that prefills the record's content
   (a prefill source naming a record field, `prefillsContent`: every *Edit*, *Open in the invoice form*) shows the content
   loaded on its own page, so it sends that content's version and ignores `?expected=`: after a version conflict,
   reloading the page shows the new content and the next try is checked against it (review of #876). An action without
   content (*Discard draft*, a restore, *Accept VAT treatment*) keeps the version from the address.
   **Lists on change forms (#360, #391, #358).** `buildPayload` compares with what the form opened with
   (`openingValues`: the start values without the lists its caller did not give). An optional list the form opened
   without (a blank Ctrl+K *Change project*, *Change contract* or *Change recurring journal*) is left out while it has
   no line, so the server keeps the stored lines (a list that is sent replaces them); once it has a line it is sent. A
   list the caller gave (a record's Edit, a list action) is sent: unchanged as it is, emptied as `[]` (the person
   removed its lines; a list prefilled empty, J77, too). A `keepWhenEmpty` list is the exception: emptied, it is left
   out and the stored lines stay (production mechanism 3 below). A required list is always sent, so the server names it when it is
   empty. In a form opened from a record (`prefilledFromRecord`, the record's actions), a cell of a prefilled line that
   still holds the record's value counts as filled, also empty text (`givenRows` in `formValues.ts`, read by
   `cellFilled` in `FormRenderer`): a budget line stored with an empty description neither holds back the simulation
   nor is marked "Required."; the server judges it. A form given lines by another caller, and a new line, still wait
   for their required cells.
   `prefillFor` keeps a required text line member the record holds empty as `""` (#360 item 3), so the line goes out
   with it rather than without a member the command requires.
   **One plan from a list** (`each`, spec operations-web OW55–OW58; `records/eachPlan.ts`, `records/EachAction.tsx`).
   A record action may carry `each: { query, filters, rowPrefill, asked }` (*Activate all* on a cost version). Its
   button opens a small dialog that asks the `asked` fields once (a date defaults to the company's today), reads every
   page of `query` with `filters` (`$self` → the record id), and `buildEachPlan` makes one plan: a new `planId`, one step
   per row in the list's order, each with a new `commandId` and its input from `rowPrefill` (`$row.<member>` the row's
   value, `$self`, `$today`, `=text` and field names as `prefillFor`, sent as plain values). No row: *Nothing to
   activate.*; more rows than `limits.planMaxSteps` (UI metadata, the running kernel's limit): the cap message; neither
   sends anything. Otherwise the plan is simulated and each row's key is shown with its journal lines, or the first
   refused row as `{row}: {error}` with no *Execute*; *Execute* posts the same body to `/plans` and the record reloads.
   The catalog's `limits` stays absent when the metadata has none: then the action says it is not available and reads
   nothing (the web never supplies its own number). The action is offered only when the person may run its command.
6. **Permissions in the UI**: a command is offered when it is in the catalog and in `GET /me/commands` for the active
   company (U66); if that read fails, the token's scopes must cover the command's scopes. A route operation that is not a
   command (`attachment.upload`) is offered only from the server's list. The server still decides every call.

Spec for the list, navigation and plan mechanisms above: [`docs/specs/operations-web.md`](../../specs/operations-web.md).

**Production in the web (#517, [`docs/specs/production-web.md`](../../specs/production-web.md)).** Six mechanisms the
production screens need, generic for every command and record:
1. *Scalar lists* (`adapt.ts` `fromServerFields`, by the metadata's `items.kind`): a text array without a reference is
   `type: 'text-list'` (one input, values separated by commas, spaces or line breaks; sent as an array in typed order,
   duplicates kept, nothing typed leaves the member out); a date array is `'date-list'` (`DateListWidget`: each picked
   day a removable chip, sent in picked order); an enum array is `type: 'enum'` with `multiple` (`CheckboxGroupWidget`,
   sent in option order); a uuid array without a reference is left out of the form; an array with a reference stays
   the multi-picker. In a line a list is a cell (`lines[].serials`). Options arrive as `{ value, label }` too.
2. *Object fields*: the declared scalar members of an object become fields `{object}.{member}` (cells in a line),
   labelled "{object}: {member}", required only when the object is (`objectRequired`), tertiary in a line unless the
   object is required. The serializer sends one object with the filled members, `{}` for a required object with none,
   and leaves an optional one out; a prefilled object fills its fields by member name (`initialValues`). Maps,
   `custom` and arrays of objects inside lines stay out.
3. *keepWhenEmpty*: a lines field so marked drops its blank lines and is left out when none is left (keep the stored
   lines); another optional list emptied is sent as `[]`, unless the form opened without it (then it is left out,
   *Lists on change forms* above). An optional member the metadata marks `nullable: false` (a server
   default, e.g. a production order's cost sharing) is adapted with `omitWhenEmpty` and left out when empty, as null
   would be refused as missing (found by PW136).
   A member that takes any JSON value (metadata kind `any`, e.g. the arguments of a schedule's step) is a text field with
   `json`: it shows the value as JSON text and `serializeCommand` sends what was typed as that JSON, number literals as
   typed; text that is not JSON goes out as a string, so the server refuses it at the field (#1102).
4. *Record warnings*: a record member with `hints.warnings` (C# `[Hidden, Warnings]`) shows as one amber notice per
   warning above the details through the shared `WarningList` (#324), with the suggestion as a button when the person
   may run the command (the record's own action's prefill when it offers one), else the next step as text.
5. *Query preview*: a form view's `queryPreview: { query, filters, title }` (`QueryPreviewPanel`) says which field to
   fill in while a `$field` is empty, then reads the query (debounced as the simulation) and shows its rows read-only
   under the fields; a refused read shows its text; nothing of it is sent. `validateView` refuses an unknown query
   (`view.unknown-query`), an undeclared filter (`view.unknown-filter`) and a `$field` the command lacks
   (`view.unknown-field`), when the catalog's queries are known (`FormRendererProps.queries`).
6. *Line-number pickers*: a view's `lookup` hint may sit on an integer field (`lookupInteger`); a prefilled number is
   shown as the option whose id equals it, found among the lookup's options for its filters (no text, limit 100: the
   lookup's most; falling back to `search(plain)` and exact id match when the first page is full at 100 options so
   line numbers past 100 resolve, #535), fetched once per scope and shared by every row of the form (`ExactLookup`,
   cleared on simulate completion and commit so freshly created options stay current, #535); the picked id is sent
   as a JSON number. An option whose id is no whole number is left out of the picker and reported in the console as
   `view.invalid-shape` (PW-E7). A check-box group is labelled by its field's label (`aria-labelledby`), and a record's
   action buttons are keyed by command, condition and label, so one command offered twice (*Change*, *Change lines*)
   keeps two buttons.
   The mock server's production views (`mock/productionViews.ts`) load `mock/productionViews.json`, generated directly
   from the server's views and pinned against drift by `ProductionWebContractTests` (#535).
A record shows a text or date list as its values joined by ", " and an enum list as its option labels.

### List actions (planning P3, #492)

A grid view may declare `listActions` (`ViewListAction`: `command`, `label`, `prefill`), commands the list offers
above its rows next to New. It is generic metadata, not a planning special case; the first user is *Planned orders*
(entry 37), whose *Save proposals* / *Salvesta ettepanekud* opens `planning.save-proposals` (spec planning MRP82,
erratum PE47).

- **Offered** when the session permits the command (`/me/commands`) and the list's required filters are filled in
  (`offeredListActions`), also when the list has no rows (the form then opens with what the filters give); `validateView` checks that only a grid has them, that the command exists and that each has a
  label in both languages and a `prefill` object.
- **On click** (`ListActionButton` in `shell/pages.tsx`) the web reads **every page** of the list with the same search,
  sort and filters as the grid (`readEveryRow`), builds the starting values (`listActionPrefill`) and opens
  `/commands/{command}` with them in the history entry's state. That form is simulated as it opens, like a record
  action, and its landing after execute is the usual one (the record the first event names: the saved set).
- **Prefill specs** (`views/listActions.ts`), per top-level field: `$filter.{name}` (the filter's value),
  `$filterList.{name}` (the filter's values as a list; a multi-value filter is comma separated), `$first.{member}`
  (the first row's member), `{ "$each": "$rows", "map": {…} }` (one object per row, each map member `$.{member}` of the
  row or a nested `{ "$each": "$.{member}", "map": {…} }` over a list in the row), any other object (an object of
  specs) or a literal. A member that resolves to null or nothing, and an object or list left empty, is left out, so the
  form keeps its default and the contract's optional members stay unset.
- **Typed nested lists.** A prefilled line can carry lists of objects the widgets do not edit (a proposal's `cuts`).
  The adapter keeps such a list's fields as the line field's `nested` lines (`FieldMeta.nested`, from the metadata's
  `lines[].cuts[].…` paths; deeper lists are left out), and `serializeCommand` sends them with their types, numbers as
  JSON numbers (the server's JSON is strict). An object value of an object field (`receipt: { orderNo, lineNo }`) is
  sent member by member as its `{object}.{member}` fields.
- **Checked by the session.** `GridViewRenderer` re-checks its view against its own query only, so issues under
  `listActions` (like `create`) do not make it drop the view; the session's full check of the command names stands.

### Preview lists (planning P3, #492)

A form view may declare `previewLists` (`ViewPreviewList`: `label`, `event`, `field`, `columns` of `{ field, label }`).
The simulation panel shows each as a table named by its label, under the number and the totals: the rows of the list
member `field` of the first simulated event of type `event`, one column per row member, values as the simulation
returned them (the UI computes nothing, like `totals`). `validateView` allows them only on a form view and requires
the event, the member, the label in both languages and at least one labelled column. The first user is
*Save proposals*, whose panel lists the proposals of `planning.proposals-saved` (spec planning MRP82).

A record's line sections (`RecordView`) are named by their label, so each is a region people and tests find by name,
e.g. *Created orders* / *Loodud tellimused* on a planning proposal set (spec planning PE47, MRP83).

## The main screens (`src/App.tsx`)

| Path | Screen |
|---|---|
| `/signin`, `/signin-callback`, `/signout` | Sign-in (OIDC authorization code with PKCE; dev sign-in against the mock), callback, sign-out (revokes the refresh token, then the token service's end-session) |
| `/` | Home: key figures (`/home/key-figures`: cash, payables, receivables, work queue, with links into reports, lists and records; link kind `page` goes to an app page by its `APP_PAGES` key, e.g. *Country pack updates* to `/setup/system`, #505), then the queue of what waits for this person (`home/Queue.tsx`). A waiting approval whose item names `documents.set-company-logo` shows, under its title, the picture it would make the logo (`src/home/WaitingCompanyLogo.tsx`, [invoice-logo-and-address](../../specs/invoice-logo-and-address.md) CL45, CL46, #920): asked for from `GET /documents/logo/approvals/{approvalId}` only when the person may use the operation `documents.upload-logo` (who may approve it), and only for that item, never for a notice. It is shown in its own proportions, at most 180 × 80 CSS pixels and never enlarged, with the alt text *Company logo waiting for approval* / *Kinnitamist ootav ettevõtte logo*. Each row keeps its own picture whatever order the answers come in, and gives its object URL back when the page is left. A damaged picture says *The stored picture cannot be read.*; a failed read, any other refusal, or a file the browser cannot show (the `img`'s `onError`, CL46a, which also gives the object URL back) says *The picture could not be loaded.*; an approval answered meanwhile shows nothing. The queue is shown in every case. An item whose plan sets the logo later than its first step shows the picture on its card only, and one that approves another approval shows none |
| `/approvals/:approvalId` | [The approval card](#the-approval-card-116): one request, what approving it does, and the answer |
| `/commands/:name` | A command's form |
| `/views/:id` | A grid view, or a form view; a page view redirects to its page |
| `/records/:entity/:id` and `.../do/:command` | Record view; command on a record |
| `/reports`, `/reports/run/:code`, `/reports/gl-detail`, `/reports/aged/:kind` | Report catalog, statement reports, G/L detail, aged receivables/payables (CSV export guarded against formula injection) |
| `/reports/vat-reconciliation` | [VAT reconciliation](#vat-reconciliation-page-95) of a tax return over a range of periods |
| `/bank/statements/upload` | Bank statement upload |
| `/vat-returns`, `/vat-returns/:returnCode/:periodStart` | VAT returns and one period (annex warnings, filing) |
| `/annual-report` | Annual report (`page: "annual-report"`, [annual-report](../../specs/annual-report.md) §7, #89; `src/annualReport`): the fiscal year (newest ended first) and, with several, the report form. Tabs *Statements* (errors and warnings with their next step as a button, the statements with explainable amounts, the filings with their files as filed), *Mapping* (every account with its line, source and amounts, the prior ones headed by the books' own prior fiscal year and left out without one; only changed rows are simulated and the dialog shows the rows the company will have; a save without an answer that is then cancelled reads the mapping and the report again, keeping the choices the server does not have) and *Comparatives* (the prior year's figures; totals and checks computed while typing by `totals.ts` from the server's formulas, exact decimals, and shown again from the server after saving; a line says that saved figures replace the whole column while the books give it). *Download* and *Record filing* are disabled with the reason while the report has errors; recording simulates with the hash of the report shown and commits the same command. *Download* hashes the bytes: when they are not the file of the report shown, nothing is saved, the page says that the report has changed and reads it again. The filing dialog names the year, form, date, file and hash, asks the person to tick that they uploaded this file (each time it opens; *Record* waits for it) and warns, without blocking, when no file with this hash was downloaded on the page since sign-in (kept in memory only; also when the browser cannot hash). A notice says when the current file differs from this form's latest filing. A read that fails takes nothing off the page (#959): what was read before, unsaved mapping choices and typed figures stay, and the reason has *Try again* beside it, for the page's reads and for the *Mapping* tab's. No filing is recorded until the page's reads have succeeded again, and no line is chosen or saved in *Mapping* until its read has. A 403 takes the page down, or only the *Mapping* tab when it is the mapping's. Unsaved mapping choices and comparatives are guarded as unposted forms are (`LeaveGuard`), also when another fiscal year or report form is chosen; what waits for approval is not asked about; a list of years read again never moves the page to another year or form (#988) |
| `/setup/system` | System and modules (`/system/modules`): each country pack's status from the server (Up to date, Update available, Needs confirmation, Automatic update refused); an unread automatic update has a notice under the packs table (a refusal's notice no longer once the pack is up to date) (role `status`) saying what was added, what waits or why it was refused, with *Mark as read* (`countrypack.acknowledge-update`, its own permission) and a link to the activity log of `countrypack.apply-additions` (#505, spec auto-pack-updates §7). `adaptSystemModules` also reads `demoDataAllowed` (false when an older server leaves it out; demo data spec 1.3); the page does not show it (#406) |
| `/setup/e-invoicing` | E-invoicing (`page: "e-invoicing"`, [e-invoice-channel-seams](../../specs/e-invoice-channel-seams.md) ES94, #84; `src/company/EInvoicingPage.tsx`): the row of `e-invoice.channel-status`, with *Connect* and *Disconnect* when the channel needs a connection and the person may run the commands. Each opens a dialog that asks for a reason; *Connect* also says that the operator may charge for a connected company and has *Send only*, on by default and locked when the channel cannot receive. The dialog names the operator's service (test, live or the local stand-in), and the request carries that `environment`. The state and the dialog name the company with the registration number on its card, and the request carries it too. A connection for another number is shown with that number and *End that connection*, and the connect dialog then warns that it will no longer be shown while its agreement may go on. The dialogs say that an agreement may also serve another program, and that connecting may change an existing one. While a request is pending the buttons are off and *Check again* reads the state anew. The same request sent again after no answer has the same command id (`useBoundIds`), and after no answer or a refusal the state is read again before anything can be sent. A reading that fails keeps the last state and the open dialog. An earlier connection made at the operator's other service is named in one line. The operator's texts are plain text, never links. A channel that cannot receive is said to be so. |
| `/setup/company-logo` | Company logo (`page: "company-logo"`, [invoice-logo-and-address](../../specs/invoice-logo-and-address.md) CL34–CL38, #503; `src/company`): the logo in use from `GET /documents/logo`, with *Replace* (operation `documents.upload-logo`) and *Remove* (`documents.clear-company-logo`), or *No logo* and *Upload*. A stored picture that cannot be read is said to be so, never shown as no logo. A chosen file is shown first; *Save* appears only once the browser has drawn it, because the server does not decode a JPEG. After a save the page reads the logo again and shows what the server has; a change that waits for approval (an upload's `approvalId`, a removal's `pending-approval`) says so with a link to the queue (`ApprovalNotice`), and the logo in use stays |
| `/manufacturing/shop-floor` | Shop floor terminal (`page: "shop-floor"`, [shop-floor-planning-board](../../specs/shop-floor-planning-board.md), #154): released order selector with scan/search, shortage warnings, and touch-friendly Time (`production.post-time`), Consumption (`production.post-consumption`), and Output (`production.post-output`) capture gated by `permitted` |
| `/manufacturing/planning-board` | Planning board (`page: "planning-board"`, [shop-floor-planning-board](../../specs/shop-floor-planning-board.md), #154): 14-day schedule timeline grouped by work center (with remaining load hours) or by order, status filter, order inspector, and rescheduling via `production.change-order` gated by `permitted` |
| `/crm/follow-ups` | Follow-ups (`page: "follow-ups"`, [sales-assistant](../../specs/sales-assistant.md) SA83, SA84, #582): `follow-up.list` grouped by target in the list's order, with a Kind filter and, for `follow-up.manage-all` (`operationPermitted`), the Salesperson column and filter. Each row: *Done* (a dialog: kind call, meeting or email, contact from the lookup `follow-up.target-contact`, subject, time; an opportunity row also logs on its `opportunityId` (SA62); a target with no contact and no opportunity gets a hint instead of a submit that would be refused; simulates and then executes one plan through `PlanClient`: `crm.log-interaction`, then `follow-up.complete` for every row of the target), *Snooze* (until, one week ahead), *Not relevant* (reason code and the command's reason as `provenance.reason`), and *Open customer*; each row's buttons are described (`aria-describedby`) by the target and the reason |
| `/catalog` | Widget catalog (development aid) |

Report, bank, VAT, annual report and system pages load lazily, so the first load stays small. The app frame has the top bar (company
switch, palette, language, user), the grouped sidebar and the page.
On a phone (below 768 px) the sidebar is behind a Menu button and the bar shows its menus as icons; below 360 px the Menu
button is an icon too, with its text kept as its accessible name, so the bar fits a 320 px screen in a wide font (#931).
**No page scrolls sideways on a phone (#935).** The last block of `styles/app.css` (screens below 768 px only, not print; it
stays the last one, so new styles go above it) keeps the layout grids
as wide as the screen, so what is wider scrolls in its own box: a table in `.grid-scroll`, or in `.table-scroll` where a
table has no frame (the follow-ups, a plan's preview, a bank statement's preview). Give a new table one of
the two, by a `ScrollBox`. The lines of a form do not scroll there: they are cards (#950, below). Long button texts wrap, so do the labels of a list of facts (`.vat-period-facts`), and rows of buttons and tabs go on on the next line; the
shop floor's touch buttons stay 44 px high; a list's filters are each as wide as the screen. `e2e/page-width.spec.ts` opens
every command's form, list, record type (with its tabs and actions), report and route of `App.tsx` at 320 px in both
languages with a wide font, and lists the pages that are too wide, that show nothing or are still loading after 5 seconds,
or that show only a notice (a short list names the two that may). A route with a parameter needs a sample address in its `SAMPLES`; without one the test fails. Lists
and records the mock has no data for are made up from the contract.
**On a phone each line of a form is a card (#950).** Spec [form-usability](../../specs/form-usability.md) section 7. The same
rows, cells and widgets of `FormRenderer`'s lines table are laid out as cards (`.line-cards`), so turning the phone keeps
what is typed, a number that does not parse, and the cursor; the cell with the cursor is then in view in the other layout too.
`usePhone` (`views/usePhone.ts`) says when, at the width of that last block of `app.css`. `lineCard` in
`views/lineColumns.ts` says which cells a card has in view: the first five, those the line must have, and those that have or
had a value or a mistake; the others are behind the card's own *More line fields*. The path of a mistake is matched with the
whole name of a cell, which may have a dot (`lotAttributes.width`), for cards and columns alike. A widget on a card gets its
whole name ("Quantity, Line 1") and in `labelHidden` the end of it that is not visible. A text that wraps (`TextWidget`) takes
its height again when its width changes. The table has the role `presentation` and each row is a group, so no table is
announced. Tests: `givenPhone` of `test/phone.ts`, and `e2e/line-cards.spec.ts` for what needs a browser.
**Lines wider than their place (#1072).** A form's lines table keeps the least widths of its cells
([form-usability](../../specs/form-usability.md) section 8). Where it does not fit beside the Simulation panel, the panel goes
below the form first; then the table scrolls in its `.table-scroll` box; and a form whose lines need more than the usual
`--content-max-width` takes it where the window has it. For this the table's least width has to reach `.form-layout`, so
`.form-main`, `.form` and `.lines-editor` are flex columns and the columns of `.form-grid` are in percent: a grid counts a part
that may shrink, and one that spans several `1fr` columns, as nothing. The option list of a picker in a line stands against
`.lines-editor`, outside the box that scrolls, which would cut it off; `LookupWidget` puts it at its picker by measuring
(`placeList`), again after every drawing (an answer of the simulation may move the columns) and whenever something scrolls or
the window changes. The list of any other picker stays in the window the same way. `e2e/wide-lines.spec.ts` opens every form
with lines in both languages: the cards at 320 px in a wide font and at 767 px, the table from 768 to 1920 px.
**A table's scroll box can be reached with the keyboard (#955).** Every table that may be wider or longer than its place is
in a `ScrollBox` (`widgets/ScrollBox.tsx`). Safari's keyboard cannot reach a box that scrolls by itself, so while the box
scrolls and has no control inside it is a Tab stop (`tabindex="0"`) with the role `region` and the table's name (its label
or caption; `label` for a table without one). A box that does not scroll, or has a control, adds no stop; one that has the
focus stays a stop until the person leaves it. The section around a box is not named the same: a
record's lines, related lists and emails are sections by their label, and the box inside is *title · label* (`boxLabel` of
`Grid`); a form's query preview is *title · query's label*.
**Company switch and archived companies** (spec company-archive section 6). The switcher lists the active companies by
name; below them, when there are archived ones, a separator and a closed group "Archived (n)" / "Arhiveeritud (n)": a
menu item with `aria-expanded` that folds the archived companies open (by name) inside the menu, and is closed again
whenever the switcher opens. A closed group's companies are not rendered, so the arrow keys pass it. While the app is
in an archived company every page shows, above the page, the banner "This company is archived. Everything can be
looked at; nothing can be changed." / "See ettevõte on arhiveeritud. Kõike saab vaadata, midagi muuta ei saa." (a
`notice-warning`, role `status`, so it is announced once) with the link "Unarchive company" / "Taasta arhiivist" to the
`company.unarchive` form when the person may run it. After an archive moved the person (CA53), the app opens the new
company's Home page (never the Archive company form again, now pointing at the next company), and a notice (role
`status`) there says "{B} was archived. You are now in {C}." / "{B} arhiveeriti. Oled nüüd ettevõttes {C}." until they
close it, go to another page themselves or switch company; the app's own move to Home does not close it. With no other
active company (CA54) nothing moves: the app stays on the same page, in the archived company, with the banner. Commands are not hidden in an archived company: the server refuses them with
`company.archived`, shown like any typed error. The palette still offers every company. The command palette (Ctrl+K / Cmd+K) is a
structured search over commands, views, companies and settings with per-language keywords; no AI.
Each query word matches a word of the item by prefix, inside a word when it has 3+ letters, or with one typo
(optimal string alignment distance 1 against a beginning of the word) when it has 5+ letters; prefix matches rank
first, then inside-word matches, then typo matches, ties in input order (`searchPalette`, spec explain-palette-et
decision 8a, E29–E33).

## i18n (en/et)

- Shell strings: `src/i18n/messages.ts`, objects `en` and `et`; `et` is typed `Messages` so it must have exactly the
  keys of `en`. `{name}` placeholders.
- Contract labels (commands, fields, options, views) come in both languages from the metadata (generated from C#
  attributes, ADR 0016); `text()` falls back to the other language.
- A command is named by `commandLabelIn` (`src/i18n/serverText.ts`; `useSession().commandLabel`): the label of its catalog
  entry, else the one in `messages.commands` (internal and kernel commands that a history or an approval names, #1022),
  else the contract name.
- Server texts (refusals, explain facts) use the message catalogue from `/contracts` (`src/i18n/serverText.ts`), with
  dates and decimals formatted per language (`src/format/`). An argument with fixed values is shown by the words the
  catalogue has for its value (`errors[code].args`), in the form the sentence needs. A command or a route operation is named by
  its label (the session's `commandLabel`); one that nobody can send but somebody can approve has its label in
  `messages.commands` (#116).
- The approval page names a record that a request saves by `recordLabel` (`src/approvals/labels.ts`): the label of its kind,
  else the one in `messages.records` (#1027), else its stream category.
- Initial language: stored choice, else Estonian when the browser prefers it, else English. `<html lang>` follows.

## Extension points

None. New screens come from views and contracts that modules ship; app pages (`page` views) need a route here.

## Workers and integrations

The token service of the [Host](Host.md) (`newday-web` public client). In Aspire the AppHost starts the Vite dev server
on port 5173 against the real server, or on the mock with `Web:UseMock=true`.

## Invariants and tests

| Suite | Command | What |
|---|---|---|
| Unit and component | `npm test` (Vitest, `src/**/*.test.ts(x)`, `mock/**/*.test.ts`) | Renderers, layout, validation, adapters, formats, i18n, permissions. `realContracts.*` tests run the renderers on the checked-in `contracts/ui-metadata.json`. |
| Mock e2e | `npm run test:e2e` (Playwright `e2e/`, Vite in mock mode on port 5199) | Smoke (home, palette, et/en, company switch), records, lists, forms, reports navigation, permissions, home key figures, system modules, automatic pack updates (the mock's demo company has EE 11 → 17 run automatically with two changes waiting), command warnings (the mock's `customer.create` / `customer.update` warn about another customer's registration or VAT number like the server, store the warnings with the change's history and the audit, and return them on a duplicate command id), production (`mock/production.ts`, `mock/productionViews.ts`: the server's
Manufacturing views, orders MO-1, MO-10, MO-85, MO-86 and postings MP-1 to MP-3 with the read models' fields, new
orders from MO-100, canned create, release, post consumption / time / output, reverse posting and GLUE's costing method
change with journal lines; admin@dev's dev token carries the production scopes, `inventory.setup` and `cost.adjust`),
planning (`mock/planning.ts`, `mock/planningViews.ts`, MRP87: the server's planning views, MRP51's requirement rows
and proposals for DOOR at PLANT on 7 Dec 2026, the set PLN-1, canned save, accept (the three draft orders from MO-100
in the production mock) and discard; admin@dev also carries `planning.setup`, `planning.propose` and
`planning.approve`), the annual report (`mock/annualReports.ts`: the generic report T-AR of the spec with the account
1700 unmapped; mapping, comparatives and filings change it, and `POST /__annual-report/late-posting` posts after a filing),
the VAT reconciliation (`mock/vatReturns.ts`: for KMD the spec's example SR60, one difference in November, whatever the
range; no period in a range that ends before 1 Nov 2026; VD has no checks).
`npm run screenshots` writes images to `docs/design/screenshots`. |
| Acceptance e2e | `npm run test:e2e:real` (`e2e-real/`, `playwright.real.config.ts`) | The Slice 1 acceptance test, CRM, UI polish and the approval of an agent's invoice on the real stack: `tools/NewDay.E2EHost` (the shipped server on a throwaway PostgreSQL 17 in Docker, seeded) on port 5181 and Vite on 5174, signing in through the token service. |
| Generated types | `npm run contracts:check` | `src/api/generated/openapi.ts`, `reads.ts` and `results.ts` match `contracts/openapi.json`. |

Local CI (`tools/local-ci.sh`) runs the build and unit tests when `web/` or `contracts/` changed; the fast gate never
runs the e2e suites.

Rules enforced in code: views that fail `validateView` are not used; a production build with the mock is refused; dev
sign-in is used only against a same-origin API; return URLs must be local paths (open-redirect guard).

## Closing entries in report reads (#71)

The report adapters (`web/src/api/reports.ts`) carry `closing` on G/L detail lines and cell explanation lines, and
cell queries pass their `closingEntries` mode back to explain unchanged. Showing the mark and the column's
closing-entries choice in the screens comes with year-end increment B ([year-end close](../../specs/year-end-close.md) §9).

## VAT reconciliation page (#95)

Spec: [standard-reports](../../specs/standard-reports.md) section 5 (SR70–SR73, SR117) and SRG1–SRG11. The page
`/reports/vat-reconciliation?returnCode&from&to` (`src/reports/VatReconciliationReport.tsx`) opens from the report
catalogue, whose entry exists only with the tax returns module. It shows what
[Modules.TaxReturns](Modules.TaxReturns.md) answers and computes no amount.

- **Which return.** *Return* offers the returns of `GET /vat/periods`, each once. The address's return is chosen, else
  the first one, for the current month; the defaults are written to the address. With all three in the address the report
  does not wait for the list, and is shown also when the list cannot be read. A return without checks is offered too: its
  answer says that there is nothing to compare.
- **Verdict.** *The return reconciles with the books.* (green) stands only for the server's `reconciles: true`. Anything
  else is *It is not confirmed that the return reconciles with the books.*, with the number of failing checks and the
  server's warnings; a warning about a period (`periods[i]`) links to its VAT period page. A body without `reconciles`,
  or with a status or amount of another shape, is refused as a failed read.
- **Tables.** One row per period and check, then the totals; a check that does not reconcile says *No* on a coloured row,
  one compared without the ledger *Yes, without the ledger*. An unknown amount is an empty cell. A ledger difference
  links to the G/L detail of the check's accounts over its period, a box difference to the period. *Movement on the tax
  accounts* links each check's accounts to the G/L detail over the periods shown, and says that the G/L detail is by
  posting date and the ledger columns by tax date.
- **Running.** The form stays mounted, so the focus stays on *Run* or in the date field. A *Run* sends one request, also
  with unchanged parameters, cancels the one before it, and takes the figures, the verdict, *Print* and *Download CSV*
  away until the answer is there. A busy server (503 `vat.reconciliation-busy`) shows its text and *Try again in 10
  seconds.*; the page never asks again by itself.
- **Print and CSV.** The return and the range stand outside the form, which is not printed; the columns close up so that
  all eleven fit an A4 page. The file (`vatReconciliationCsv`) has the shown fields: the wording that both use is in
  `src/reports/vatReconciliationText.ts`.
- **Narrow windows.** The tables scroll in their own boxes.

Tests: `VatReconciliationReportPage.test.tsx`, `vatReconciliationCsv.test.ts`, `api/vatReconciliation.test.ts` and
`e2e/vat-reconciliation.spec.ts`.

## Decision rules on System and modules (#549)

Spec: [rule bindings](../../specs/rule-bindings.md) §6, RB83. `SystemModulesPage` shows a "Decision rules" table
(`src/system/DecisionRules.tsx`) under the extension points when the company has rules: rule, module, who answers it
(the built-in rule, the bound provider's title, or a "Provider not installed" tag) and the other providers. "Change"
is shown only when `permitted('rule-binding.set')` and opens a dialog with the slot read-only, a native select of the
built-in rule and the providers, and an optional reason; it simulates first and Apply sends the same payload (same
command id), then re-reads the page. Field labels come from the command's UI metadata. `adaptSystemModules` reads
`company.rules` (none from an older server).

## The second person on System and modules (#1107)

Spec: [second-person-setting](../../specs/second-person-setting.md) decision 9. The row "Second person" (`src/system/SecondPerson.tsx`) says
*Required* or *Not needed*, from `secondPersonRequired` (an older server does not say: required). "Change" is shown only when
`permitted('policy.set-second-person')` and opens a dialog with the opposite value and a required reason. It simulates first,
shows the warning, and Apply sends the same payload with the same command id; then the page is read again. When the sign-in is too
old, it says to sign in again. The dialog and the one for the decision rules share `src/system/simulatedChange.ts`.

## Define number series (#549 decision 26)

Spec: [numbering rules](../../specs/reservation-due-date-numbering-rules.md) Model §4, RDN105. No web code of its own:
the server's number series grid (`number-series.list`) names the form view `number-series.define` as its `create`, a
form view without sections, so the list's create button (`listCreateAction`) offers *Define number series* /
*Määra numbriseeria* only when `permitted('number-series.define')`, and it opens the generated form of the command with
the code and last sequence hints from the metadata. The mock's views (`mock/data.ts`) mirror it.

## Prices on order lines (#549)

Spec [price-rules](../../specs/price-rules.md) "Web and agents" (PR55, PR56, PR38), ADR
[0041](../../adr/0041-replaceable-decision-rules.md). The sales and purchase order forms are generated as before; *Unit price* is
optional in the contract and its hint shows under the lines grid.

- **Hidden line cells.** A line child marked hidden (`ui.hidden`, e.g. an order line's `priceRule`) is never a column
  (`lineColumns`) and, left empty, is not sent (`buildPayload`): the form adds nothing to the wire (decision 10).
- **Line help.** In a lines grid with a `priceRule` child (sales and purchase order lines), each cell's hint (`help`) is
  shown once under the grid as "{column}: {hint}", so the optional *Unit price* carries its hint. Other grids still
  show no line hints.
- **Simulated price and marker.** For lines with a `priceRule` child, a row left without a unit price shows under its
  *Unit price* cell the price of the simulated event's line (by `lineNo`) and, when that line's `priceRule` is set,
  "Price rule: {title}" / "Hinnareegel: {title}" (`PriceRuleMarker`). On a create the k-th line sent is lineNo k; on a
  change (a command with `expectedVersion`) a row is matched by its own `lineNo`, and a new row shows nothing until
  saved. The browser computes nothing; a refused simulation shows no price.
- **Record view.** A record's lines grid with a `priceRule` member (read rows mark it `[Hidden]`) shows the unit price
  with at least two decimals and, on a line with a `priceRule`, the marker under it (`withPriceRuleMarker`); a line
  without one shows nothing extra.
- **Provider titles.** `adaptCatalog` flattens the metadata's `rules[].providers` into `ContractCatalog.ruleProviders`;
  `AppFrame` provides them through `RuleProvidersContext`. An unlisted provider shows by its name.
  `useRuleProviderTitle(slot?)` matches by name, and by slot too when one is given (the reservation and due-date
  markers; the price-rule marker still matches by name).
- **Reservation and due-date markers (#626,
  [spec](../../specs/reservation-due-date-numbering-rules.md) Model §4, RDN16, RDN58).** `records/RuleMarkers.tsx`:
  a record's lines grid with a `reservedByRule` member (the `production-order` components) shows under the reserved
  quantity *Reserved by rule: {title}* / *Reserveeris reegel: {title}* (`withReservedByRuleMarker`, slot
  `manufacturing.reserve-material`); a record with a `dueDateRule` member (`sales-invoice`, `purchase-invoice`) shows
  *Due date rule: {title}* / *Maksetähtaja reegel: {title}* inside the due date's `<dd>`, under the date
  (`withDueDateRuleMarker`, slot `finance.due-date`). Nothing when the member is null. The number series list shows the
  generated *Family* / *Pere* column in the order the read gives (RDN107).
- **Reversal difference marker (#910, [spec](../../specs/production-web.md) PW138).** `records/ReversalDifferenceMarker.tsx`:
  under a `reversalDifference` other than zero that is not booked stands *Booked when the order is closed* /
  *Konteeritakse tellimuse sulgemisel* (`record.bookedAtClose`) while the order is open, and *Not booked yet* / *Veel
  konteerimata* (`record.notBookedYet`) on a closed order whose cost is pending with the amount still in its WIP. It is on
  the order record's header (`withReversalDifferenceMarker`), in its *Unit costs* and in the *Work in progress* list
  (`withReversalDifferenceMarkers`); a unit cost row knows only its amount, so the related list takes the status, WIP and
  *Cost pending* from its record.
- **Save proposals** no longer prefills `unitPrice` (the list action's prefill in `PlanningModule` and the mock's
  `planningViews.ts`): a purchase proposal's read price is the sourcing default, which the save fills and marks
  `priceDefaulted`; a price the person types is sent (decision 14).
- **Mock.** `mock/salesOrders.ts` serves PR10's world for company `demo`: `toy.list-price` ("Toy list price") under
  `sales.price` in the served rules, WIDGET listed at 20.00, OR100's SO-1 (no marker) and PR10's SO-2 (marker), the
  sales order list and record, `sales.create-order` (a line without a price takes the list price and the marker), and
  the lookups C1, MAIN and WIDGET once text is typed. The mock's `planning.save-proposals` marks a purchase proposal sent
  without a price `priceDefaulted: true`. The dev admin user has the `sales.order` scope.

## Who proposed a bank match (#549)

Spec [bank-entry-rules](../../specs/bank-entry-rules.md) *Reads and web*, BER16, BER70, BER71 and erratum BERE4. The
server sends `proposedBy` as one English text: "Built-in rule", "External: {source}", or the bound provider's title.
`src/bank/proposedByDisplay.tsx` translates the two fixed texts (`bank.proposedBy.builtIn`, `bank.proposedBy.external`:
*Sisseehitatud reegel*, *Väline: {source}*) and shows a provider's title as it is.

- **Record view.** On the `bank-entry` record, the `proposedBy` field shows that text, and `proposedByActor` (a
  principal id) shows the principal's name (or email) from the session's principal directory (`GET /principals/{id}`,
  `usePrincipal`), or the id while loading or when the directory has no name. `proposalExternalRef` is plain text.
  `RecordView` picks these renderers by field name; only the bank entry has these fields.
- **Grid.** A `proposedBy` column (the `bank-proposal.list` *Match proposals* grid) translates the same way
  (`fieldColumns`). The `rule` filter's new options (*Other rule*, *External matcher*) come from the metadata.
- **Upload preview.** Each proposed line of the statement upload preview says "Proposed by: {who}" / "Pakkuja: {who}"
  under the proposal (`StatementUploadLine.proposedBy`; the proposal carries `provider`).
- **Statements in parts (#787).** The server splits a statement of more than 500 lines into parts `{id}~{j}` and
  answers one result per part; `BankStatementUploadPage` shows one section per result as it always did, so each part
  has its own heading (`{account} {id}~{j}`), period, balances, lines or errors, and a committed part links to its own
  `bank-statement` record. No web code changed.

## Invoice line person names (#508)

Spec [invoice-line-person-names](../../specs/invoice-line-person-names.md). The pages come from UI metadata; the
one web change is in the contract reader (`src/api/adapt.ts`): an object field marked hidden (`ui.hidden`, e.g. a sales
line's `personText`) gives no `{object}.{member}` fields, so forms never show or send it (IL19f). The resource form gains the *Role* field (lookup
`resource-role`), the project record shows *Person on invoice lines* with "from the project" / "from the company" and
the action *Person on invoice lines*; the roles and the company's billing settings open as records
(`records/resource-role/{code}`, `records/project-billing-settings/company`), with their actions. Labels and error texts
(en/et) come from the contracts.

## Activity sources as objects (#576)

Spec [agent-redaction](../../specs/agent-redaction.md). The activity log's `sources` column is a list of `{kind, id, label}` objects; `displayRows`
(`records/gridColumns.tsx`) shows them as `kind:id (label)`, without the label when it is null. The web app is a person
on REST, so it gets no `redacted` member and every value as before.

## Honest screens (#812, #748, #698, #799, #474, #468)

**A command held for approval (#812,** [policy-engine](../../specs/slice-4/policy-engine.md) decisions 5 and 10**).** An
execute answer with `committed: false` and a `policy.approvalId` is adapted as `CommandResult.status:
'pending-approval'` with `approvalId` (a refusal stays a refusal; a simulation stays a simulation); its steps are the
proposal, so its numbers stay previews, `landingAfterCommit` gives no landing (the record does not exist yet) and
`HttpApiClient` does not reload the contracts. An execute answered `committed: false` without an approval id (and
without errors) is never reported as committed: it is a refusal with the web's own code `client.not-committed` (*Not
done: the server answered that nothing was committed.* / *Ei tehtud: serveri vastuse järgi ei salvestatud midagi.*,
`error.notCommitted`, which `localizeError` uses for a code the catalogue does not have). A plan's outcome
(`PlanOutcome`) carries the `approvalId` too; a plan accepted but not committed waits (operations-web m3).

Every screen that executes a command says so with the shared `ApprovalNotice` (`widgets/ApprovalNotice.tsx`,
`role="status"`, `data-approval-id`): *Waiting for approval: nothing changes until a person approves it.* / *Ootab
kinnitamist: midagi ei muutu enne, kui inimene selle kinnitab.* and the link *Open the queue* / *Ava töölaud* to
`/#queue` (the home page brings its queue into view once it has loaded; the queue item's id is the approval id, PE58).
Never *Saved*, *Done* or a result page. A screen may give its own wording (Each, an attachment) and further lines; with
`focusKey` the notice is scrolled to and focused each time a hold is answered (the form, Follow-ups). A `.notice` has
`scroll-margin-top` of the sticky top bar's height plus a gap, so a notice scrolled into view stops below the bar, not
under it (review 2 of #871, `e2e/approval-notice-scroll.spec.ts`: a 12-line invoice at a desktop and a phone width).

**The command ids of a held command (review of #871).** The server keeps a command id with the payload it was executed
with: a retry of the same payload under the same id is answered as the first (a commit, or the same approval, PE30); the
same id with another payload is refused (`kernel.command-id-reused`) by simulate and execute; the same payload under a
new id is a second request (a second approval and, once both are approved, a second posting). So every screen that
executes binds its ids to the payload with `views/commandIds.ts`: `BoundIds` keeps the working ids and, per payload key
(the payload without its ids, with the reason when the screen asks for one: a corrected reason alone is a new payload,
so it reaches the approver), the ids an execute of it went out with. Preview and execute use the bound ids for exactly
that payload and the working ids for any other; an execute binds them and draws new working ids. A hold, or no answer at
all, keeps the binding; a commit unbinds it (the next identical entry is a new one, with new ids); an ordinary refusal
unbinds it and a corrected retry keeps the ids, as before, except that a refusal of a payload sent again (`again`: it
was held or got no answer before) keeps the binding, since what was sent first may still wait or have committed (review
2 of #871); `approval.rejected`, `kernel.command-id-reused` and a plan step's `approval.command-already-pending` spend
them, and the next send draws new ones; `release` drops a binding (the shop floor, below). `useBoundIds` keeps them while
the screen is open, `sessionBoundIds` while the session's client lives (by company and command), so leaving a page and
coming back still sends a held filing's id; `namedIds` and `inOrder` give a plan's ids by name, so the same input makes
the same plan. Used by the form (its id fields, and *Save draft*'s own), the annual report (the filing, kept for the
session; the mapping; the comparatives), the VAT period's filing (kept for the session), the shop floor's bookings, the
planning board's reschedule, System > Modules (apply, Mark as read, a decision rule's Apply while its dialog is open), a
document's *Render again* and attachment removal, Follow-ups (one plan per action: plan id, step ids and the interaction
id) and Each (the plan's id and step ids).

After a hold the form (`FormRenderer`) keeps its values, calls no `onDone`, and counts as unsaved once its values or its
reason differ from what was sent, or while source documents are not attached yet. The notice then says, as it applies:
*What you sent earlier still waits for approval; the changes since are not part of it.* (the values changed since), *What
you sent before the last change still waits for approval too.* (a changed payload was held while an earlier approval
waits) and *Not attached yet: {names}. They are attached when you send this form again after the approval.* (files on a
held posting: they are linked only to a committed posting, FU37; sending the same form again after the approval sends
the same id, is answered as committed and links them). A committed posting whose `attachment.add` is held says *{number}
was posted; attaching {name} waits for approval.* with the queue link, not a failure. Follow-ups keeps its dialog with the
input and the notice; the planning board's notice belongs to the order it was sent for (another order selected does not
show it); the Attachments tab says *{name} is not attached yet: attaching it waits for approval.*; *Render again* and
*Mark as read* held show the notice; a changed prior year start clears the comparatives' notice.

**Other content after a lost answer (reviews 2 and 3 of #871).** Sending again after no answer is safe for the same
content only: *No answer from the server, so the result is unknown. Sending again is safe if nothing is changed: it is
never saved twice.* Other content goes under new ids, so before the form posts it, it simulates every payload whose
answer was lost under that payload's own ids (`lookUpUnanswered` in `views/commandIds.ts`), before the fresh simulation
of what it sends (which would refuse a record change such a payload made: its version moved on). The lookup returns
the commits it found together with the payloads that may still wait:

- The kernel answers a committed id from what it keeps, with `duplicate: true` (`found`, `storedCommit`, its numbers
  final). Then nothing is sent, and the form does not show the commit as the result of the change: it stays, with the
  change on it, and says what was done (`views/FoundNotice.tsx`, focused): *What you sent before was posted as SI-1.
  Your changes since then were not.* (*saved as {number}* when it posted no journal lines, *What you sent before was
  saved.* without a number; et *Varem saadetu kinnitati numbriga {number}. Hilisemaid muudatusi ei kinnitatud.*), with
  *Open SI-1* for each document found. The form is not clean while the notice shows, so leaving asks; sending again
  sends the change as a new entry. A change of the record a record action was opened on (no number drawn, and the action
  fills a field from `$version`: `versionFields`, e.g. `expectedVersion`) re-reads that record and takes its new version
  only when nobody else changed it meanwhile (review 4 of #871): the record's version must be the form's moved on by the
  events the found commits appended to its stream (`stream`). Then the next press sends the change (*They are still on
  the form, with the record as it is now: send it again to save them.*). Someone else changed it (a colleague's payment
  terms, another bank account change requested), the form keeps its version and does not say to send it again, and the
  server's version check refuses the next press and says to reload, so what someone else changed is never saved over or
  confirmed unseen. Files on the form are not attached to the document found (*The files on the form were not attached:
  {names}.*). *Already posted as …* stays for a retry of the same content (below).
  When a form with a preview took the record's new version, the preview is emptied and simulated again, so a conflict it
  showed for the version before does not stay beside *send it again* (#1111).
- Any other answer of the kernel, a refusal by a rule included, means nothing committed under the ids: the payload may
  still wait for approval. A 400 before the kernel (the contract does not take the payload now) tells nothing either
  way, as the gateway checks the contract before the kernel looks up the id, and a server upgraded since may have taken
  that send (review 4 of #871): it may have been saved, or may wait (`mayWait`). With a find, the same notice says
  *Another send whose answer was lost may have been saved, or may still wait for approval: see the queue.*; otherwise
  the form sends and says *What you sent before, whose answer was lost, may have been saved, or may still wait for
  approval: see the queue.* (et *Varem saadetu, mille vastus kadus, võib olla salvestatud või veel kinnitamist oodata:
  vaata töölauda.*) on the result page and in the landing's notice (`withEarlierMayWait` in `shell/landing.ts`), *... may
  have been saved, or may wait for approval too.* beside a hold. Each is told once (`check`).
- Any other refusal before the kernel (`CommandResult.gatewayStatus`: `HttpApiClient` keeps the status of a refusal that
  is not a 422, the only status of the kernel's refusals) says nothing of what the id keeps: a 503
  (`tenant.check-unavailable`) or a 403 stops the lookup, nothing is settled or sent, and the form shows that refusal. A
  lookup that fails sends nothing and says the request failed; a lost send that was rejected spends its ids.

*Save draft* looks up the posts first, the content on the form included: found, no draft is saved; the same content is
the posting's retry (it lands on the document, *Already posted as SI-1*), other content stays with the notice and *No
draft was saved.* Not found, the draft is saved and its landing says the post may still wait. A posting that commits
while a *Save draft* of the form waits for approval says so on its result and landing: *The draft save you sent before
still waits for approval: see the queue.* (`withDraftSaveWaits`). Proven by `FormRenderer.lostAnswer.test.tsx`,
`FormRenderer.foundEarlier.test.tsx`, `foundEarlier.records.test.tsx` (an edited customer with the server's version check,
a corrected invoice), `foundEarlier.colleague.test.tsx` (a colleague's change, another bank account change),
`FormRenderer.badRequest.test.tsx` (a lookup answered 400 through `HttpApiClient`), `invoiceDraftFoundPost.test.tsx`,
`commandIds.lookup.test.ts`, `http.gatewayStatus.test.ts`, and
by a property over every order of up to five actions (post A or B, an answer lost before or after the server acted,
approve, reject, a refusal for access, a hold, an invalid payload; `commandIds.orders.test.ts`): no answered id is sent
with other content, no two approvals wait for the same content, no rejection is answered twice, no other content is sent
while a lost send is untold, and a lost send counts as told only when the lookup found it, or said it may wait while it
was not committed.

**Duplicates (review 2 of #871).** `CommandResult.duplicate` is the server's `duplicate` of a commit or a simulation
(the kernel answered it from what it keeps under the id); a retry of what waits for approval and a refusal are never
duplicates (`adaptResult`). A duplicate commit lands with *Already posted as {number}; nothing new was posted* / *Juba
kinnitatud numbriga {number}; uut ei kinnitatud* (with a number and no journal lines *Already saved as {number}; nothing
new was saved*, with neither *Already saved; nothing new was saved*), and the form's result page adds *Already done by
an earlier send; nothing new was done.*

**The same work booked again on the shop floor (reviews 2 and 3 of #871).** After a hold, a booking's Post stays off,
with *Enter the next booking to post again.* / *Uuesti konteerimiseks sisesta järgmine kanne.* as its description,
until an input of its own tab is touched (an operation, the hours or a quick hours button; a component, a quantity, a
lot or a serial; an output line and its inputs): that drops the held binding (`release`), so the next post is a new
booking with new ids, never swallowed by the first one's approval. The other tabs' holds stay; the order and the posting
date belong to every booking and drop them all. Typing the same value again counts (each tab's `onInput`), and so does a
touch while the booking was on its way: held then, its button is not held back (`touches`). A retry after no answer
stays the same booking: *No answer from the server, so the result is unknown. Posting again is safe if nothing is
changed: it is never booked twice.*; a duplicate answer reads *Already posted as {documentNo}; nothing new was booked.* /
*Juba konteeritud: {documentNo}; uut kannet ei tehtud.* The shop floor does not look up a lost booking before other
content: its bookings are separate documents (`ShopFloorPage.touchTab.test.tsx`). Another order of the company picked
while a booking is on its way (review 4 of #871), its answer is told all the same on the order now shown, naming the
order it was for: a hold as *The booking for MO-1 waits for approval: nothing changes until a person approves it.* /
*Tellimuse MO-1 konteering ootab kinnitamist: …* (`ApprovalNotice` with its `message`, the queue link kept), a refusal
or no answer under the heading *The booking for MO-1* / *Tellimuse MO-1 konteering* (`ErrorDisplay`'s `title`, which
otherwise reads *Please fix the following*), until another order is picked or a booking is sent; the held booking stays
waiting and that order's next booking is a new one. A commit is not told there (`ShopFloorPage.otherOrder.test.tsx`).

**A second filing (review 2 of #871).** The VAT period's and the annual report's filing bind their ids to the content
and to the number of filings recorded so far, so a filing after one was recorded (approved meanwhile, then sent back by
the authority) is a new filing with new ids, not the recorded one's id, which the server would answer as that filing.

The mock server (`mock/handlers.ts`) imitates the policy engine for persons: `policy.update` stores the company's rules,
and an `approval-required` rule holds a matching command (exact name over `prefix.*` over `*`, the most restrictive level
wins): the answer in the server's form and a waiting queue item titled with the command's label. The agent *Intake* (token
`dev:intake`, for accountant@dev) sends commands too, so a rule for agents holds something a person may approve. It keeps each
executed or held command id with its company, command and payload (without provenance, keys in order), as the kernel's
fingerprint does: another payload under it is refused `kernel.command-id-reused` by simulate and execute, a retry of a
held one answers the same approval (`duplicate: false`), a retry of a committed one (a simulation too) the commit with
`duplicate: true`, as the kernel says it; plans the same. `approval.approve` (never by the requester: `approval.self-approval`) runs what was held as its
requester and commits it, so a retry is answered committed; `approval.reject` (`approval.note-required` for `other`)
refuses every retry with `approval.rejected`; both take the item off the queue, answer `approval.not-found` and
`approval.not-pending`, and are taken from any person (decision 13), never from the agent (`approval.person-required`). An
approval needs the scope of every command it runs, else it is refused 403 `auth.missing-scope`. `GET
/approvals/{approvalId}` and a simulated or executed `approval.approve` answer in the server's form (`mock/approvals.ts`), the
effect with the approval's own step first. `POST /simulate` and `POST /plans` run plans: a plan
with a held step waits as a whole, a retry by its plan id answers the same approval, the plan id with other steps is a
reused id, a step id that waits in another approval is `approval.command-already-pending` (sent on its own too), and a
plan of committed steps answers with their commit (one committed step among new ones is a reused id). Proven by
`adapt.approval.test.ts`, `adapt.notCommitted.test.ts`, `landing.approval.test.ts`, `FormRenderer.approval.test.tsx`,
`FormRenderer.heldIds.test.tsx`, `FormRenderer.heldFiles.test.tsx`, `FormRenderer.lostAnswer.test.tsx`,
`commandIds.orders.test.ts`, `invoiceDraftHeld.test.tsx`, `invoiceDraftHeldPost.test.tsx`, `AnnualReport.approval.test.tsx`,
`AnnualReport.heldIds.test.tsx`, `AnnualReport.filedAgain.test.tsx`, `VatPeriodView.heldIds.test.tsx`,
`VatPeriodView.filedAgain.test.tsx`, `ShopFloorPage.held.test.tsx`, `ShopFloorPage.heldTouched.test.tsx`,
`ShopFloorPage.touchTab.test.tsx`, `adapt.duplicate.test.ts`, `landing.duplicate.test.ts`, `http.gatewayStatus.test.ts`,
`commandIds.lookup.test.ts`, `FormRenderer.foundEarlier.test.tsx`, `foundEarlier.records.test.tsx`,
`foundEarlier.colleague.test.tsx`, `FormRenderer.badRequest.test.tsx`, `ShopFloorPage.otherOrder.test.tsx`,
`invoiceDraftFoundPost.test.tsx`,
`PlanningBoardPage.held.test.tsx`, `SystemModulesPage.held.test.tsx`, `DecisionRules.held.test.tsx`,
`DocumentSections.held.test.tsx`,
`EachAction.held.test.tsx`, `FollowUpsPage.held.test.tsx`, `mock/approvals.test.ts`, `mock/approvals.duplicate.test.ts`,
`e2e/approval-pending.spec.ts`, `e2e/approval-retry.spec.ts` and `e2e/approval-notice-scroll.spec.ts` (the screens'
tests answer through `test/approvalServer.ts`, a stand-in with the kernel's answers: an approval commits at once, a
retry of what committed is a duplicate, and it can lose an answer after acting, `loseNextAnswer`, or fail a simulation,
`failNextSimulate`).

**A refusal kept on a record (#748, contracts C54, C68).** A record member of type `object` (a record inside the view,
with its `fields`) is shown as text in the details, as before, unless one of its fields is a list with hint
`storedErrors` (`isProblemField`): then `RecordProblem` (`records/RecordProblem.tsx`) shows it above the details, headed
by its label (*Billing problem* / *Arveldamise probleem*), with each error's text and next step from the message
catalogue filled from its args in the screen's language and date format (`localizeStoredError` in `i18n/serverText.ts`,
the filler `localizeError` uses; without a catalogue text the code, without a next step the suggested command named in a
neutral sentence), its code, a button for the suggested command when the person may run it (the record's own action's
prefill when it offers one), and the member's other values by their labels (the refused period, first and latest
billing date). Nothing when the member is null. Proven by `RecordView.billingProblem.test.tsx`.

**The operator already had this invoice (#84, e-invoice-channel-seams decision 29, ES64a).** `EInvoiceWarning`
(`records/EInvoiceWarning.tsx`) shows one amber warning above the details of a sales invoice, a sales credit memo and an
`outbound-e-invoice` record when the latest attempt that was sent has `alreadySent`: another system may have sent the number, and
then the customer never got this one. The operator's own words, or a later delivery report's, are under it as plain text. A sales
document's record does not have the attempts, so its page also reads `outbound-e-invoice/{type}:{number}`, the number escaped as
the server does; no e-invoice (404), or one the person may not read (403), shows
nothing. When the read fails otherwise, the page keeps what it last read for the same record, or says that the e-invoice could not
be checked. Proven by
`RecordView.eInvoiceAlreadySent.test.tsx` and `EInvoiceWarning.test.tsx`.

**A tenant without a company (#698).** `SessionProvider` no longer treats an empty `GET /companies` as a load failure: it
shows `FirstCompany` (`shell/FirstCompany.tsx`) outside the app frame. A person whose scopes cover `company.create`
(there is no company to ask `GET /me/commands` about; the server still decides) gets its generated form, run without a
company (the command is tenant-level, so no `X-Company-Id`); after the commit the companies are read again and the app
opens with the new company, remembered (a failed read is the load failure with *Try again*). The list of companies is
the person's own, so an empty one says nothing about the tenant: the screen says *There is no company you can work in.*
(*Pole ühtegi ettevõtet, milles saaksid töötada.*), to the creator followed by *Create one to start working; you can add
more later.*, to anyone else by *An administrator can create one or give you access to one.* with *Try again* (a link
that loads the same address again, so a company given since opens) and *Sign out*. A failed `GET /companies` is still
*Could not load the application data.* with the *Try again* button. Proven by `session.firstCompany.test.tsx` and
`FirstCompany.noCompany.test.tsx`.

**The palette offers only what can be filled in (#799).** `paletteEntries` takes the catalogue's `lookups` (AppFrame
passes them): a command without a form view whose required, visible, top-level reference names an entity without a
lookup is not offered, since nobody could pick its id there (`bank-import.confirm`, `bank-import.reject`, the inbound
e-invoice commands, `project-entry.reject`, `project-entry.reverse`, ...); each keeps its action on its record. An older
server that sends no `lookups` gets every command as before; `lookups: []` means none can be picked. Proven by
`paletteItems.lookups.test.ts`, `paletteItems.emptyLookups.test.ts`, `paletteItems.invoiceDrafts.test.ts` (*Discard
invoice draft* leaves the palette, *Save invoice draft* stays) and `AppFrame.paletteLookups.test.tsx`.

**Removing a pick keeps the keyboard in place (#474).** `MultiLookupWidget` moves the focus, after a tag is removed, to
the next tag's remove button, else to the lookup's input, so a keyboard user is never dropped to the page
(`MultiLookupWidget.focus.test.tsx`, `FormRenderer.multiPicker.test.tsx`).

**Required unless (#468).** A field's `requiredUnless` (UI metadata, from the C# `[RequiredUnless]`) makes it required
while none of the named fields of its line (or of the form, for a top-level field) has a value: the cell is
`aria-required`, its column header has the asterisk while any line needs it, Enter does not end a line on it, and
submit marks it *Required.* with the other empty required fields. A purchase line's Account is required unless the line
names a receipt, a return or a charge; the standalone credit memo has no receipt cells (`ui.hidden` from
`[HiddenItemMembers]`). Proven by `FormRenderer.purchaseAccount.test.tsx` and
`FormRenderer.purchaseAccountReturnCharge.test.tsx`.

## The approval card (#116)

Spec [approval-review-card](../../specs/approval-review-card.md), increment A2 with its errata RVA20–RVA48. Code in
`src/approvals/`; `/approvals/:approvalId` shows one request, what approving it does, and takes the person's answer.

**The queue** (`home/Queue.tsx`) leads there. An item of the `kind` `approval` has its title, in the reader's language, as the
link; a notice has the status *Notice*, and neither it nor a problem is a link. *From* names the person or the agent by the id
the queue has, with whom the agent works for. Times are in the company's time zone. After an answer the person is back in
the queue, which says once what became of the request (`Answered`, handed over in the history entry).

**What the card reads.** `GET /approvals/{approvalId}` for the request, and a simulation of `approval.approve` for what
approving it does. That is the code path of the approval itself, so the card works nothing out by itself. It asks for the
simulation only when the person may approve and the request is not their own, or is one of `ownMayApprove`. Both answers are read by `parseJsonKept`
(`api/exactJson.ts`), which keeps the type and the digits of every number. The names of people and records come from
`GET /principals/{id}` and `GET /records/{entity}/{id}`, each read once per card.

**What it shows**, from top to bottom: what is asked, by whom, for whom and when; why a person is needed; the asker's reason
and sources; each stored command with its input (`RequestParts.tsx`); the effect, with its warnings first and then each step
with its events, the records it saves and its journal entries (`Effect.tsx`); the actions.

- A step of the effect that the request does not ask for itself says where it comes from (`originsOf`): *Added
  automatically*, or, when it runs because the request approves another one, that it comes from another request (RVA36).
- Labels, the order of the members, the words of fixed values and the kind of record an id names come from the contracts of
  the commands, events and records, which `Contracts` (`labels.ts`) indexes once per catalogue. So a new command needs
  nothing here, and what the catalogue does not know keeps its contract name. A member of an event that has an English label
  only is called in Estonian what the commands call a field of its name that says the same in English, if they have one
  word for it; otherwise it keeps its English label (`borrowed`, RVA27, RVA40).
- A source that names a kind of record with a page stands there by the record's name with a link to it, read like every
  other id on the card. What the asker calls it follows when it says something else; it stands alone when the reader cannot
  read the record (RVA49).
- Every value that a command leaves empty is told (`CommandFields` in `values.tsx`, RVA38): a null in a member that the
  contract marks with `x-null-clears` reads *(empty)* in its place, and all the others are named in one line under the
  fields (`emptyIn`), those in an object of the command too. A member that is not in the stored input counts as null
  when it may be null and has no such mark. Only an empty `expectedVersion` of the product's own commands is not named:
  it is no value of the record. The line warns that a value that is there now may be cleared (`mayClear` in `labels.ts`,
  RVA50), but for a command of the product that makes something new, by its name or the id it draws, and names no record that
  is being worked on, such as a draft or an order. An invitation keeps the warning, since it takes the place of the one that
  waits for the same e-mail (`REPLACES`). Whatever the contract does not say counts as such a record, so a new
  command or a new kind of record has the warning until `ONLY_NAMED` says otherwise. A table of lines has a column for each
  of its members, and *(empty)* in a cell without a value (RVA39).
- A journal line has under its text what else it holds: its global dimensions by their numbers, its set of dimensions,
  the tax date, the amount in the transaction's currency, the ledger; an entry that closes a year is marked
  (`journal.ts`, RVA42). The members of an entry are typed from the generated contract, so a new one does not compile
  before it has a label here.
- A record whose title is not known is named by its key, as it is written there. Only a number that the approval draws is
  shown without the escapes of the key, since not every kind of record escapes its keys (`madeBy`, RVA48).
- A command that sets the company's logo has the picture under its name, as long as the request waits (RVA47): the queue's
  `WaitingCompanyLogo`, and only for a person who may use `documents.upload-logo`. Anyone else reads that they may not see
  it, and it is not asked for. A request that sets the logo more than once has the picture at the last such command, as the
  route gives that one's.
- What a partner module brought (`"partner": true` in the metadata) is marked as the module's, and its words are lent to
  nothing of the product's (RVA28).
- A text from the request is only text: `Said` sets it apart in a `<bdi>`, `visible` (`format/visible.ts`) writes a code
  such as `[U+202E]` for every character that cannot be seen or turns text, and nothing of it becomes markup or a link
  (decision 8). `ActorName` does the same with the names of people, agents and modules wherever the app shows them
  (RVA41). Long texts and lists are cut behind *Show all ({count})* (`useCut`).

**Approving** (`useApproval.ts`). What was seen is what is approved: *Approve* simulates once more and compares the two
answers (`compareEffects.ts`, a pure function). When they differ in nothing but the numbers that were drawn, also where a
key has one escaped (RVA46), and the payment references that the company's scheme makes from those (RVA45), the card sends
`approval.approve`. Otherwise it sends nothing and shows the new effect with a table of what changed
(`ChangedTable.tsx`), which can be approved after one second, so that a second press is not taken for a decision on it
(RVA43). A card has one command id for approving as long as it is open, so nothing is carried out twice; a rejection has
one bound to its reason and note (`useBoundIds`). One thing runs at a time, also for two clicks before the page is drawn
again. When the card finds the request approved and no answer told it, since the answer was lost or another person
approved, the session reads again what the commands changed: the companies and the contracts (`foundCommitted`, RVA44).

| The server answers the simulation or the approval with | The card |
|---|---|
| nothing, 429 or a 5xx | Reads the request and says where it stands; it never says that the approval failed |
| `approval.not-pending`, or a simulation with `duplicate` true | Reads the request: approved by this person, back to the queue; else who answered it and how. When it cannot be read, the card says so, to somebody who sees no effect beside the actions, and offers *Try again* |
| 401 | Signs in and comes back to the card; nothing is sent again by itself |
| 403 | The server's text, and that the request can still be rejected |
| `kernel.recent-sign-in-required`, `kernel.signed-in-person-required` | The server's text, and to sign in again |
| `company.archived` | The server's text; no actions. When the app did not know it yet, it reads the companies again, and the card the request, which may be what archived it (RVA44). In an archived company this is every request but one: the one for exactly `company.unarchive` is approved, rejected and withdrawn as in any company (#885) |
| any other refusal | *This request cannot be carried out now.* with the server's errors and *Try again*; it can still be rejected |

**Rights.** The card offers what `GET /me/commands` names and otherwise shows the server's refusals; it holds no rule of its
own. One's own request, or one's agent's, can only be withdrawn: the same `approval.reject`. The exception is a request with
`ownMayApprove` (#1105): a general journal that one's own agent prepared. The card then shows the effect and *Approve* beside
*Withdraw*, and, while it can be approved, says above them that the agent prepared it and that it is posted when it is approved
(`ApprovalPage.agentJournal.test.tsx`). In a company that needs no second person (#1107) the server says `ownMayApprove` for
every request of one's own or one's agent; the card then says to check it, because nobody else has to approve it.

**Held always**: for any order of answers, lost and late answers, repeats and other people, the stored commands commit at most
once and never after a rejection, and the card says what the server's state is (property RV-P1,
`ApprovalPage.lostAnswer.test.tsx`); two effects that differ in more than a drawn number are never the same (the property in
`compareEffects.test.ts`). The scenarios are in `ApprovalPage.*.test.tsx`, over the real `HttpApiClient` and
`test/approvalCardServer.ts`, a stand-in with the kernel's answers.

## Drafts of a form (#350)

Spec [sales-invoice-drafts](../../specs/sales-invoice-drafts.md) *Contracts* and *Web*, DR70–DR84. Nothing in the web
knows invoices: a form view names its draft command, and the shipped view `sales.invoice` names
`sales.save-invoice-draft`.

- **View member `draft`** (`ViewDefinition.draft`). `validateView` refuses it on a view that is not a form, or as
  anything but a command name (`view.invalid-shape`), an unknown command (`view.unknown-command`), and a form or draft
  command without both members `draftId` and `draftVersion` (`DRAFT_MEMBERS`, `view.unknown-field`), each at path
  `draft`. The rule is the members, not the name.
- **The page gives the draft command.** `CommandPage`, `ViewPage` and `RecordActionPage` pass `FormRenderer` the draft
  command's metadata (`draftCommand`) only when the session permits it (`draftCommandOf` in `shell/pages.tsx`).
  `FormRenderer` checks its view with the commands it was given, so without the prop it drops `draft` before the check
  (as it drops a query preview without queries) and is still the designed form, without *Save draft* (DR79).
- ***Save draft*** / *Salvesta mustand* (`saveDraft`), beside Post. Input that does not parse stops it as it stops a
  posting (`inputSettled`, shared with Post). Only the draft command's own required fields are marked when empty, and
  then nothing is sent (DR77). The payload is built from the draft command's metadata (`valuesFor`): each of its fields
  takes the form's value of the same name; a line keeps the cells the draft's lines have and nested lists such as
  dimensions, not cells only the form's command has (a sales line's person text). Blank lines are left out, and its
  partial custom field slot (`nullClears`) sends a field emptied since opening as null and leaves out one empty all
  along (DR82). It has command ids of its own (`draftIds`, never the posting's, DR74), bound to the content a save went
  out with as the posting's are (`useBoundIds` of `views/commandIds.ts`, by the payload without its ids): kept for a
  retry after a refusal, a lost answer or a hold, freed by a commit (DR16). They are drawn by name when a save needs
  them, so a draft command that comes after the form (the commands of a company just switched to arrive later) has them
  too, and a retry never makes a second draft.
- **A lost answer** (review of #876). The form remembers the save whose answer was lost (`lostSave`: its command id, its
  content's key, the values then). A retry with the same content goes under the same ids, which the server answers
  once; other content takes new ids, never a used one. On a new form the save may have made the draft, whose id is the
  save's command id: before the next *Save draft* or Post the form looks it up (`settleLostSave`, `getRecord`). Found,
  the form continues as opened from it: the draft's id and version go into the values, so a save changes that draft and
  a posting closes it, what the save sent counts as what the form opened with (an emptied custom field is cleared), and
  that save's ids are spent. When the lookup fails, the form says the request failed and sends nothing.
- **A save held for approval** (#812). The form says so with the `ApprovalNotice`, focused, and the queue link, lands
  nowhere (there is no draft yet) and keeps its values; saving the same content again asks about the same approval (the
  same ids), other content is another save with new ids, and the notice says, as for a held posting, that the earlier
  one still waits. A rejection shows on the next save, and the save after it takes new ids. After a held *posting* *Save
  draft* is off until a value changes: that content waits for its posting's approval (on a new form too). A held save
  is remembered as a lost one is (`lostSave`, review 2 of #871): its command id is the new draft's id, so a Post from
  the still open form looks the draft up first. Approved meanwhile, the posting closes that draft (its id and version
  go with it); still waiting, the posting goes without one, and a posting held too says that the save still waits as
  well (`invoiceDraftHeldPost.test.tsx`).
- **The posting date.** A field the view's `$today` default filled when the form opened (`todayDefaultsOf`) is left
  out of the draft unless the person has since entered something in it (any change or a typed commit of the field, even
  the same date: `entered`), DR70, DR71, DR73a. Post still sends it. On a form with a draft command such an entry is a
  change even when the date is the same (`todayEntered`): *Save draft* turns on and leaving asks first.
- **The currency.** A new form fills the base currency and saves it (DR83). A form opened from a draft (a prefilled
  `draftId`) fills none: the field stays empty, null is sent by Post and by *Save draft*, and amounts and the preview
  totals show no currency code.
- **On a form that holds a draft** (opened from it, or found after a lost answer: a `draftId` in the values) *Save
  draft* is off until a value differs from what the form opened with. *Save draft* and Post share one guard
  (`submittingRef`), so of two clicks in the same tick only the first is sent. A save lands on the
  draft's record with *Saved* / *Salvestatud* (the form is clean, so the leave question is not asked); a commit without
  events (nothing differed on the server, DR74a) lands on the draft the form was opened from (`savedLanding` in
  `shell/landing.ts`). A refusal shows on the form; one on the hidden `draftId` or `draftVersion` (the version conflict,
  DR76) as an error of the whole form. Posting from a draft lands on the invoice as before (it drew a number).
- **Field type `custom`.** A record view's custom field values (`custom` in the UI metadata, always hidden, no
  `fields`) are never shown; they only prefill a form: the record action's prefill copies the object, and
  `initialValues` spreads it over the form's `custom.<name>` fields, a link field's value as a reference labelled with
  its id. `defaultWidgetFor` gives it the text widget as a stand-in.
- **Mock.** `mock/invoiceDrafts.ts` serves the three commands' draft parts (save, discard, the draft check and closing of
  `sales.post-invoice`), the record and the list with the server's codes and texts, once the generated contracts have
  the draft query; `mock/data.ts` then adds `draft` to the invoice form and the list view *Invoice drafts*.
  `e2e/invoice-drafts.spec.ts` runs save, list, open, change, post, discard, the leave question and a lost answer.

## Known limits and follow-ups

- The widget catalog is a Slice 1 subset of the design doc's ~30 widgets.
- Views ship with module metadata; storing views with a `ui.define-view` command is not built.
- App pages (`page` views) still need a route and a page component in `src/App.tsx`.
- The VAT reconciliation page opens for the current month. For a return with longer periods that range can hold no period
  start; the answer then says so, and the person sets the dates. Its links to the G/L detail have the limit named in
  [Modules.Reporting](Modules.Reporting.md#known-limits-and-follow-ups).
- A list action's form shows the prefilled lines it can edit; nested lists (a proposal's cuts) are sent as prefilled
  and not shown.
- The mock server imitates the policy engine for `approval-required` only (#812); conditions, consequence classes, commands
  that run along and the auto-run levels are the real server's, and so is a request that approves another request. No agent
  asks for anything there, so its `ownMayApprove` is always false.
- The approval card shows the global dimensions of a journal line by their numbers and its set of dimensions by its id:
  no read gives their names or what a set holds. The `kind` of an entry, a code for Explain, is not shown. A change
  between the card's last simulation and the commit is not shown to the person (approval-review-card, decision 14).
- Custom field values are not shown on record pages; a draft's only prefill the form.
- Command ids live in the open page or in the session's client (`useBoundIds`, `sessionBoundIds`): they do not survive
  a reload and are not shared between tabs. The annual report's filing held for approval, then the page reloaded (or
  opened in another tab) and the filing recorded again, is a second command with a new id: a second approval of the
  same filing waits beside the first, and approving both records two filings. Whether the server should refuse that is
  #898 (review 2 of #871).
- After a lost answer whose send turned out committed (review 3 of #871), the form keeps the change and says it was not
  sent; sending it again makes it a new entry (a second document, as the person chose after the notice), not a
  correction of the one found. The files on the form are not attached to the document found: the person attaches them
  on its record. A refusal of a retry keeps the ids bound whatever refused it, so after a rule refused the retry of a
  send that never arrived, the next other content still says that send may wait.
- A lookup answered 400 (review 4 of #871) cannot tell a send the server took before an upgrade from one that never
  arrived: both are told as *may have been saved, or may still wait for approval*. On the shop floor, a booking that
  commits after another order was picked is not told on the order now shown.
