# New Day web app

The browser UI: app shell (sign-in, company switch, command palette, Estonian and English), the
views-as-data renderer with its layout algorithm, and the Slice 1 widgets. Decisions: `docs/adr/0004-web-ui-shell.md`.
The record view, History and explain panel: `docs/adr/0005-record-and-explain-ui.md`.
Look and feel: `docs/design/visual-language.md`; all styling goes through `src/styles/tokens.css`.

Needs Node 22 or later.

```
npm ci
npm run dev:mock     # http://localhost:5173 with the mock API and dev sign-in, no server needed
npm run dev          # against the server: /api is proxied to NEWDAY_API_URL (default http://localhost:5180)
npm run build        # type-check and production build
npm test             # Vitest unit and component tests
npm run test:e2e     # Playwright smoke test against the mock (first: npx playwright install chromium)
npm run test:e2e:real # Slice 1 acceptance test on the real server and a throwaway PostgreSQL (Docker, .NET SDK)
npm run screenshots  # images for pull requests, into docs/design/screenshots
```

**The real server serves everything the UI reads** (Slice 1, `docs/adr/0008-slice1-read-surface.md`):
commands and simulate, `GET /contracts` with `queries` and `records` generated from the modules' C# view
records, `GET /companies`, `GET /queue` (empty until approvals land), `GET /views` (designed layouts and
their field hints, shipped by the modules), `GET /records/{entity}/{id}`, `GET /queries/{name}` (equality
filters, `limit`/`after` paging with the `X-Next-After` header), `GET /lookup/{entity}`, `POST /explain`,
`GET /history/…` and `period.reopen`. The mock (`npm run dev:mock`, `npm run test:e2e`) imitates the same
routes for UI work without a server; nothing in the app needs it.

`aspire run` (or `dotnet run --project src/NewDay.AppHost`) starts the web app against the real server and
its token service (sign in as `accountant@dev` or `admin@dev`); set `Web:UseMock=true` in the AppHost's
configuration to run it on the mock instead. `npm run test:e2e:real` is the Slice 1 acceptance test on the
real stack: the shipped server on a throwaway PostgreSQL (`tools/NewDay.E2EHost`, needs Docker and the
.NET SDK) and this app, signing in through the token service (`e2e-real/`).

| Folder | What it is |
| --- | --- |
| `src/contracts` | Client model of the generated contract metadata |
| `src/api` | `ApiClient` interface, the HTTP client and the wire adapter |
| `src/auth` | OIDC (authorization code + PKCE) and the dev sign-in |
| `src/views` | View definitions, `validateView`, the layout algorithm, form and grid renderers |
| `src/records` | Record view, History, explain panel (`docs/adr/0005-record-and-explain-ui.md`) |
| `src/widgets` | The widget catalog |
| `src/shell` | App frame, command palette, pages |
| `src/format` | Exact decimals and dates |
| `mock` | The local mock API (development and smoke tests only) |
| `e2e` | Playwright tests against the mock (smoke, records U3–U6) and screenshot specs |
| `e2e-real` | The Slice 1 acceptance test against the real server (`npm run test:e2e:real`) |
