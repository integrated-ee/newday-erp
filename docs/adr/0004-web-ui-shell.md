# ADR 0004: Web UI shell, views as data and the wire shape it expects

Status: accepted (issues #54, #114, #115). Date: 2026-11-05.

Decisions made in the web app (`web/`) that the design doc does not spell out.

1. **Stack.** TypeScript, React 19, Vite (all MIT). Radix primitives (MIT) for the dialog and menus,
   styled only with our tokens (`web/src/styles/tokens.css`, the single place for colours, type,
   spacing, radius and borders, per `docs/design/visual-language.md`). Tabler Icons (MIT), always next
   to a text label. React Router (MIT). oidc-client-ts (Apache-2.0) for sign-in. Vitest, Testing
   Library, jsdom (MIT) and Playwright (Apache-2.0) for tests. No CSS framework, no component kit.
2. **i18n is ~60 lines of our own** (`web/src/i18n`), not i18next: two languages, no plurals yet, and
   the shell has few strings because labels come from the contract metadata. `et` is type-checked to
   have exactly the keys of `en`. Revisit when plurals or a third language arrive.
3. **Money and quantities are strings in the browser.** Form values, results and grid rows carry
   decimals as canonical strings ("434.00"); a small BigInt-based helper parses, formats, adds and
   rounds them (half away from zero). Command bodies are serialized with the decimals written as JSON
   number literals exactly as typed, and responses are parsed with JSON source-text access so
   `434.00` never passes through a binary float.
4. **The UI holds no business rules.** It does not check required fields; the server refuses with
   typed errors, and the simulate result supplies journal lines and number previews. The only
   client-side checks are input syntax ("enter a number", "enter a date"), and a form refuses to
   post while one of them fails, so a value the person did not mean is never sent. A form's currency
   field starts with the company's base currency until the server's defaulter supplies it (ADR 0005). One display-only
   exception: the journal-lines table sums debit and credit exactly to show totals and "Balanced";
   when an amount cannot be read exactly or lines mix currencies it shows no total and no verdict.
   *Amended 10 Nov 2026 (#240, spec form-usability F30):* on submit the form marks every empty
   required field (top level and every line cell) "Required." at once and puts the cursor in the
   first, but **still sends the command**; the server's errors are added to the marks, so the server
   stays the judge. A designed form view may declare `defaults` (`$today` or a literal) for its
   starting values (#238); the posting date of a new sales invoice starts as today.
5. **Live simulate runs when a field is left** (blur after a change, 150 ms debounce), never per
   keystroke, as the design doc's latency budget says. Stale responses are dropped, including one
   still running when the entry is posted or a new one is started.
6. **Enter in a field does not post.** Ctrl+Enter or the primary button submits a form, so a stray
   Enter cannot post a document. Ctrl+K opens the palette everywhere. After a refusal, focus moves
   to the first field in error, else to the error summary.
7. **Idempotency from the browser.** A form generates its `commandId` once per intent and reuses it
   for every retry and resubmission after a refusal (refused commands are not stored, ADR 0001 §6); a
   new id is drawn only after a commit. When the server does not answer, the person is told the
   result is unknown and that sending again is safe.
8. **Views as data.** A view is `{ id, version, kind: form|grid, title{et,en}, command|query,
   sections|columns, preview }` (`web/src/views/viewDefinition.ts`). `validateView` checks any view
   (for example one an agent drafts) against the widget catalog and the contract catalog and reports
   every problem with a stable code (`view.unknown-widget`, `view.missing-required-field`, ...).
   Views from the server are validated when they load; invalid ones never reach the navigation, the
   palette or a renderer, and a renderer given an invalid view shows the generated form with a
   notice. Error boundaries keep a render error in a page or the palette from blanking the app. The
   catalog is the Slice 1 subset: text, number, money, date, lookup, grid, journal-lines,
   form-section, error-display, record-header, tag (`/catalog` shows each with sample data). Adding a
   widget stays an architecture decision. The text widget may be chosen for numbers and dates, but
   such fields still get the number or date input so their values are parsed exactly.
9. **Layout algorithm.** Ungrouped fields first, then groups in declared order; primary, secondary,
   tertiary within a group (tertiary fields of every group collapse into "More fields", which opens
   when an error lands in it); one column below 640 px, at most two below 1024 px, at most three
   above, measured on the form column (not the preview); lines and long text span the row. A
   designed view's sections win. `validateView` refuses a view that leaves out a required field;
   the layout also appends such fields as defence in depth for views that reach it unvalidated.
10. **Wire shape.** The client works on its own view model (`web/src/contracts/types.ts`), filled by
    `web/src/api/adapt.ts` from what the server generates. It is not a second contract: nothing in it
    is written per command, and the adapter reads the generated UI metadata of #31 as of this
    writing (`GET /contracts` → `{ version, languages, commands: [{ name, module, labels, hints,
    schema, fields: [{ path, kind, required, labels, hints, scale, options }] }] }`; `lines[].x`
    paths become line fields; `commandId` comes from the schema). Results may be the plan shape
    `{ committed, succeeded, steps: [{ events, journalEntries: [{ currency, lines: [{ account,
    amount }] }], numbers: [{ series, sequence, value }], errors }], errors }` (signed amounts, debit
    positive) or the flat shape the mock uses. Refusals are 4xx with `errors: TypedError[]`.
    Routes: `GET /contracts`, `POST /commands/{name}`, `POST /commands/{name}/simulate`; and, not
    yet on the server, `GET /companies`, `GET /views`, `GET /queue`, `GET /queries/{name}`,
    `GET /lookup/{entity}?q=` (views and queue fall back to empty on 404). The company travels in
    `X-Company-Id`; the token as `Authorization: Bearer`. The Vite dev server proxies `/api/*` to the
    server with the prefix removed.
    **Until the generated metadata carries UI hints**, the adapter infers: `number` → decimal (no
    money widget or currency), a `uuid` member named `<entity>Id` → a reference to `<entity>`,
    `<entity>.create` commands → palette words "new" / "uus"; there are no groups or importance tiers.
    The proposal is to generate these hints from attributes on the records (follow-up issue).
11. **A mock API until the real one is up.** `npm run dev:mock` (and the Playwright smoke test) serve
    the routes above from `web/mock` with dev sign-in (`admin@dev`, `accountant@dev`, token
    `dev:<email>`). Its metadata is a stand-in for the generated one, richer than today's (hints,
    money, keywords). Aspire starts the web app in mock mode until `Web:UseMock` is set to false.
    The mock computes only to return realistic shapes; it is not the business logic.
12. **Sign-in.** Authorization code with PKCE against our token service (`VITE_OIDC_AUTHORITY`,
    client `newday-web`, redirect `/signin-callback`; tenant from the `nd_tenant` claim); tokens in
    session storage; `returnTo` only to paths on this site. Aspire pins the web app to port 5173 so
    the token service can register `http://localhost:5173/signin-callback`. Dev sign-in is used only
    in mock mode with a same-origin API, and `vite build` refuses to build with the mock, so it can
    never ship.