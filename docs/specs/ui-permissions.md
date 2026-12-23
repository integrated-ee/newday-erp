# UI permissions and autofill: offer only what the person may run; password managers stay out of business forms

**Goal.** A person is offered only the commands the server would accept from them, in the company they work in.
The palette, a list's *New* button, record actions and next-step buttons agree with the server, which stays the
judge. Password managers (LastPass, 1Password, Bitwarden, Dashlane) do not put their autofill icons into business
fields; the sign-in page keeps working with them.

**Status.** Draft by the test author, 1 Dec 2026, from the orchestrator's decisions of 1 Dec 2026 (logged on #194).
Villem reviews afterwards; changes become follow-up issues.

**Issues.** #244 (commands a user may not run are offered; the refusal talks about tokens), #217 (password managers
must not offer autofill in business forms). Section 4: #346 items 1 and 2 (the web app's hand-kept scope list;
Bookkeeping lacks `e-invoice.accept-duplicate`, #310), added 2 Dec 2026 by the test author from the orchestrator's decision.

**What exists.** `docs/specs/explain-palette-et.md` E25 to E28 (merged with #272) already hide, by the token's
**scopes**, the palette's commands, form views, record actions and next-step buttons, and give `auth.missing-scope`
a person-facing text in en/et (*You do not have permission to Create G/L account (Company setup). Ask an
administrator of this company to give it to you.*). The list *New* button checks scopes itself (#221). What is still
wrong:

- **Scopes are coarser than roles.** A token carries a scope when the person's role overlaps it (identity I56). The
  seeded Accountant role (Bookkeeping) allows `payment.*` and `settlement.*`, so her token carries `payment.post`;
  that scope also covers `bank-statement.*`, `bank-entry.*` and `payment-file.*`, which her role does not allow.
  The web app offers *Import bank statement*, *Create payment file* and *Match bank entry to payment*, and the server
  refuses them with `auth.not-permitted`. A role granted for some companies only has the same problem in the other
  companies.
- The list *New* button offers a create command the metadata lists no scope for, while the palette does not (E25
  rule, `canRun` with known scopes).
- #217 is not done: only some widgets set `autocomplete="off"`, none set the password-manager ignore attributes.

Notation as in `docs/specs/slice-1.md`. Ids start at U60 (ui-polish ends at U57). The dev tenant: admin@dev (Admin,
every company), accountant@dev (Accountant = Bookkeeping, on the demo company only).

## 1. What the person may run: `GET /me/commands`

A read on the read surface (`ReadPaths.MyCommands`), generated into OpenAPI with the other reads. It answers
`MyCommandsResponse { commands: string[] }`: the names of the commands of the caller's contracts that the command
access policy (`ICommandAccessPolicy`, the same check REST and MCP use) accepts from the caller in the company named
by `X-Company-Id`, in ordinal order, each once. It is computed by the server from the policy, never by a second rule.

| # | Given | When | Then |
| --- | --- | --- | --- |
| U60 | admin@dev with the web app's scopes; the demo company | `GET /me/commands`, `X-Company-Id` demo | 200. Lists `account.create`, `company.create`, `period.reopen`, `currency.create`, `tax.set-rate`, `bank-statement.import`, `payment-file.create`, `identity.invite-person`, `sales.post-invoice`. Never `identity.accept-invitation` (internal) nor `documents.record-rendering` (no scope covers it). Ordinal order, no repeats |
| U61 | accountant@dev, token with `customer.write sales.post payment.post` | Same | Lists `customer.create`, `sales.post-invoice`, `sales.post-credit-memo`, `payment.record-received`, `settlement.apply-payment`. Never `account.create`, `company.create`, `currency.create`, `tax.set-rate`, `period.reopen` (no `setup.admin`), nor `bank-statement.import`, `bank-entry.match-payment`, `payment-file.create` (her scope covers them, her role does not) |
| U62 | accountant@dev; another company of the tenant (her role is for demo only); admin@dev in that company | `GET /me/commands` with that company | Accountant: 200 with an empty list. Admin: the same list as in the demo company |
| U63 | admin@dev and accountant@dev in the demo company | For every command C of `GET /contracts`: `POST /commands/C/simulate` with `{}` as the same caller | C is in the list exactly when the simulation is **not** refused 403 with `auth.missing-scope`, `auth.not-permitted`, `auth.unknown-command`, `auth.internal-command` or `auth.no-membership` (property: the list is the authority's answer) |
| U64 | — | `GET /me/commands` without a token; with a token but no company | 401; 400 `auth.company-required`, field `companyId` |
| U82 | accountant@dev; a log capture | `GET /me/commands`; then `account.create` over REST | The listing logs no refusal warning (EventId 4601, "Refused {Command} …") for the commands it leaves out; the refused `account.create` still logs one |
| U83 | The accountant's MCP agent (token asked with `customer.write sales.post setup.admin`) | `GET /me/commands` in demo; the U63 property for the agent | The agent never gets more than its owner: no `account.create`, no `bank-statement.import`; the list is a subset of the accountant's and equals the agent's own access decisions |
| U84 | accountant@dev whose membership is revoked after sign-in | `GET /me/commands` in demo; the U63 property | 200 with an empty list; every command is refused on access (`auth.no-membership`) |
| U65 | The toy module; a policy allowing `toy.deposit` and `toy.open-account` | `GET /me/commands` | `{ "commands": ["toy.deposit", "toy.open-account"] }`. Without a policy (Testing: allow all) every toy command. OpenAPI documents `GET /me/commands` as operation `list_my_commands` with a 200 `MyCommandsResponse` (`commands`: array of string) and a 401 |

## 2. The web app offers only those

| # | Given | When | Then |
| --- | --- | --- | --- |
| U66 | Signed in; `/me/commands` for the company lists `sales.post-invoice` but not `bank-statement.import`, though the token's scopes cover both | The session loads | `permitted(name)` is true only for a catalogue command in the list. The session asks `getMyCommands(company)` once per company. Until the first list answers, the app shows *Loading*. Only when the read answers **404** (an older server without it) does the scope rule of E25 apply (`canRun` with known scopes); see U81 |
| U67 | Two companies with different lists | Switch company | The list is asked for the new company; `permitted` follows it (U80) |
| U68 | As U66 | Ctrl+K "bank statement" | No *Import bank statement* entry and no form view of it; *New sales invoice* is there |
| U69 | As U66; a grid whose create command (or named form's command) is not in the list | Open the list | No *New* button; the list shows. `listCreateAction` takes the session's `permitted`; without one, it follows `canRun` with known scopes (a create command the metadata lists no scope for, while it lists scopes for others, is not offered) |
| U70 | As U66 | A record action, or a refusal suggesting a command not in the list | The action is not offered; the next step's text shows without a button (E26) |
| U71 | The mock API (Playwright) | accountant@dev: Ctrl+K "G/L account", "bank statement"; admin@dev the same | The accountant gets neither *Create G/L account* nor *Import bank statement*; the admin gets both. The mock answers `/me/commands` from the seeded roles (Admin: every command its scopes cover; Accountant: Bookkeeping's patterns and her scopes) |
| U80 | Signed in, a page open with a half-filled form, the company menu focused | Switch company; the new company's list has not answered yet | The app frame stays mounted, the focus stays on the company menu, and no *Loading* replaces it (that is for the first load only). The page opens anew in the other company; a form with typed values asks first, and Stay keeps it (form-usability F15a). Until the new list answers nothing is permitted; then `permitted` follows it |
| U81 | Signed in | `GET /me/commands` answers 404; answers 5xx or the network fails | 404: the scope rule (E25) for that session. 5xx or network: nothing is permitted for that company and the failure is not remembered: the next switch to it asks again, and a later success is used. When it is the **first** list of the session, the app shows a visible notice with the existing *Try again* / *Proovi uuesti* button (`app.retry`), which reads the list again; nothing is offered until it succeeds, then the notice goes |
| U72 | accountant@dev | `account.create` over REST | 403 `auth.missing-scope`, `args.command` account.create, `args.scope` setup.admin, **no suggestion**; the message catalogue has no next step for `auth.missing-scope`, so the screen shows no *Next step* (nothing the person can run grants a permission). Text as E27 |

## 3. Password managers stay out of business forms (#217)

**The ignore set:** `autocomplete="off"`, `data-lpignore="true"` (LastPass), `data-1p-ignore` (1Password),
`data-bwignore` (Bitwarden), `data-form-type="other"` (Dashlane). It is defined once, in `web/src/widgets/noAutofill.ts`;
the shared widgets and the screens that render their own fields spread it (U93 to U100).

| # | Given | When | Then |
| --- | --- | --- | --- |
| U73 | The real generated contracts | Render the generated form of every command | Every `input` (hidden inputs aside), `select` and `textarea` carries the ignore set |
| U74 | The designed sales invoice (customer and code pickers, dates, lines) | Render; *Add line*; type in a picker so its list opens | The header fields and every line cell (description, quantity, unit price, product posting group, tax category) carry it, also on the added line |
| U75 | `TextWidget`, `NumberWidget`, `DateWidget`, `LookupWidget` alone | Render | Their inputs carry it |
| U76 | The command palette open | — | Its input carries it |
| U77 | The web sources | — | The attribute `data-lpignore` is written in exactly one non-test file, under `web/src/widgets/` |
| U78 | The token service's password sign-in page | Open it | `user` has `autocomplete="username"`, `password` has `autocomplete="current-password"`; the page has none of the ignore attributes (password managers keep working there and on the invitation page) |
| U79 | The mock API (Playwright) | Open *Create customer* and *New sales invoice* (with an added line) | Every `input`, `select` and `textarea` in the page's main area carries the ignore set |
| U85 | The web app's global stylesheet `web/src/styles/app.css` (imported by `web/src/main.tsx`) | LastPass, which ignores `data-lpignore`, injects next to the focused field a `div[data-lastpass-icon-root]` (icon) and a `div[data-lastpass-root]` (autofill popup), each with an inline `display: initial !important` | One rule whose selector list has both `[data-lastpass-icon-root]` and `[data-lastpass-root]` sets `visibility: hidden !important` (not `display`: LastPass sets display inline with `!important`, which a stylesheet cannot override), so both have computed `visibility` `hidden`. The rule is written once, in `app.css`; no other web source mentions `data-lastpass`. The token service's password sign-in page is served by the API host with its own inline style and links no external stylesheet, so nothing on it hides LastPass's elements and LastPass keeps working there (U78 unchanged). The invitation page is covered by construction (the same `IdentityPages` inline style, no web-app stylesheet), not by a test |
| U93 | A list view (`GridViewRenderer`) with a search box, an enum filter, a reference filter (customer picker), a date range and an amount range | Render; type in the customer picker so its list opens | The search box, the filter selects, both boxes of each range and the picker carry the ignore set |
| U94 | The report pages: a statement report (`/reports/run/TB`), the G/L detail (`/reports/gl-detail`), aged receivables (`/reports/aged/receivables`) | Render each | Every parameter field (From, To, As of, Accounts, Buckets) carries the ignore set |
| U95 | The shop floor terminal (`/manufacturing/shop-floor`), a released order loaded | Render; open the *Time*, *Consumption* and *Output* tabs in turn | The order search, Hours, and every Quantity, Lot and Serials field carry the ignore set |
| U96 | The planning board (`/manufacturing/planning-board`) | Render | Its *Orders* and *Group by* selects carry the ignore set |
| U97 | A record action that runs a command for each row and asks for a posting date (*Activate all*, `EachAction`) | Open its dialog | The asked fields (Posting date) carry the ignore set; likewise the *Reason* field of *Remove attachment* on the Attachments tab |
| U98 | Setup → System and modules, a decision rule a person may change | Click *Change* on the rule | Every field of the change dialog (the slot, the provider select) carries the ignore set |
| U99 | A VAT period page whose preview has a warning to confirm (`/vat-returns/KMD/<period>`) | Render | Its fields, the confirmation checkbox included, carry the ignore set |
| U100 | The web sources (`web/src/**/*.tsx`, tests aside) | — | Every `<input>`, `<select>` and `<textarea>` element spreads `NO_AUTOFILL`, directly or through an object in the same file built from it, unless it is `type="file"` or `type="hidden"`; a new screen with a bare field fails. The token service's sign-in pages are not in `web/src` (U78) |

U93 to U100 (added 13 Dec 2026, #217 reopened): the rule is "every field the web app renders", not only the command
forms. Screens that render their own fields (list filter bars, report parameters, the shop floor terminal, the planning
board, record-action dialogs, setup dialogs, the VAT period page) take the ignore set from the same shared place in
`web/src/widgets/` (U77 unchanged: `data-lpignore` is still written in exactly one non-test file). A file input
(attachment and bank-statement upload) is not checked: password managers do not decorate it (open question 16).

## 4. The token asks for every scope the token service offers (#346)

**What was wrong.** The web app asked for a hand-kept scope list (`web/src/config.ts`, overridable by
`VITE_OIDC_SCOPE`), and the dev image build (`infra/dev/build-images.sh`) passed an even shorter one. Every scope
added since was missing: `resource.write`, `project.write`, `project.post`, `time.write`, `time.approve`,
`contract.write`, `documents.admin`, `reporting.admin`, `reporting.read`, `ledger.post`, `approval.decide`. A
signed-in Dev Admin's token carried none of them, so the server refused those commands (projects, time, contracts,
journals, reports, approvals) with `auth.missing-scope`, `/me/commands` left them out, and the project record offered
no *Edit*, *Record time* or *Record expense*. The mock e2e did not see it (the mock grants by role).

**Rule (one contract).** The token service already advertises its whole catalogue in OIDC discovery
(`GET /.well-known/openid-configuration` → `scopes_supported`, from `ScopeCatalog`) and grants only the scopes the
person's roles reach (identity I56). So, when `VITE_OIDC_SCOPE` is not set, the web app asks for exactly the
advertised `scopes_supported` of the discovery document it already loads for sign-in, in the advertised order, each
once; a new scope never needs a web change. `VITE_OIDC_SCOPE` still overrides (a deployment pinning a narrower set).
An empty or blank `VITE_OIDC_SCOPE` counts as not set. When discovery has no `scopes_supported` (or an empty one) the
web app asks for `openid profile offline_access` only: the person can sign in, and the server refuses each command
with `auth.missing-scope` until the token service advertises its scopes.

| # | Given | When | Then |
| --- | --- | --- | --- |
| U86 | `VITE_OIDC_SCOPE` not set; discovery's `scopes_supported` is `openid profile offline_access project.write time.write ledger.post approval.decide brand-new.write` (a scope no web build knows); another lists `setup.admin` and `openid` twice | Sign in on the web app (OIDC, not the mock) | The authorization request's `scope` is exactly the advertised list in its order: `openid profile offline_access project.write time.write ledger.post approval.decide brand-new.write`; a repeated scope is asked once, at its first place. Nothing is added from any hand-kept list (a token service advertising only `openid offline_access customer.write` is asked for exactly those). Discovery is read from the configured authority |
| U87 | `VITE_OIDC_SCOPE` = `openid customer.write sales.post`; discovery advertises more (or no `scopes_supported` at all) | Sign in | `scope` is exactly `openid customer.write sales.post` |
| U88 | `VITE_OIDC_SCOPE` empty or only spaces (the web Dockerfile sets it to the empty string when the build has no such argument) | Sign in | As U86: the advertised scopes |
| U89 | `VITE_OIDC_SCOPE` not set; discovery without `scopes_supported`, or with `[]` | Sign in | `scope` is `openid profile offline_access` |
| U90 | The real host with the shipped distribution (`NewDay.Server.Distribution.Modules()`), the dev seed | `GET /.well-known/openid-configuration`; admin@dev and accountant@dev sign in on the web app asking for exactly its `scopes_supported` | Discovery lists `openid`, `profile` and `offline_access`, each scope once, and every scope a seeded dev role (Admin, Accountant) needs: the scope of every shipped public command a pattern of the role's permission sets matches, and every catalogue scope whose commands a pattern overlaps (the grant rule of I56, which also covers read scopes such as `reporting.read`). Admin needs, among others, the eleven scopes listed above. Admin's token carries every scope Admin needs, and a refresh token; the accountant's carries every scope Bookkeeping needs and none beyond it (no `setup.admin`, no `identity.admin`) |
| U91 | Empty database, Development or Testing | Start; accountant@dev signs in asking `openid e-invoice.inbound`; `GET /me/commands` in demo; simulate `e-invoice.accept-duplicate` with `{}` | The seeded Bookkeeping set has `e-invoice.accept-duplicate` right after `e-invoice.reopen-inbound` (before the approval commands), once, as an exact name (still no `e-invoice.*`, which would reach `e-invoice.set-up`). A database seeded earlier gains it on the next start (I49). The accountant's list has `e-invoice.accept-duplicate` (as the admin's does), and the simulation is not refused on access (U63). Her token's scopes are unchanged (IC12: `e-invoice.inbound` already) |
| U92 | `infra/dev/build-images.sh` | — | Passes no `VITE_OIDC_SCOPE`: the deployed dev web app asks for the advertised scopes too |

**Where the implementation hooks in (the seam the tests use).** The app builds `new OidcAuthService(loadConfig().oidc)`
(`App.tsx`) and calls `signIn()`. The tests stub `fetch` for the discovery document (oidc-client-ts reads it with
`fetch`) and read the authorization request where oidc-client-ts builds it (`OidcClient.createSigninRequest`, called
through). `OidcSettings.scope` may become optional or empty to mean "not set"; how `signIn` gets the advertised list
(for example `UserManager.metadataService.getMetadata()` and `signinRedirect({ scope })`) is the implementer's choice.

**Approved tests changed.** Superseded by U86 and U90, removed or rewritten: `web/src/auth/scope.test.ts` (identity
I48: the hand-kept list contains `identity.admin`; now U86 to U89 and U92), `web/src/config.email.test.ts` (email E46's
"the web app asks for it by default"), `web/src/config.inbox.test.ts` (inbound-channels IN54's default-scope part),
`web/src/config.payments.test.ts` (payments open question 13), and the P52 block of
`web/src/api/realContracts.purchases.test.ts` (purchases P52's "the web app asks for both"). For U91, the Bookkeeping
list pinned by `tests/NewDay.Host.Tests/Identity/Slice2/DevSeedCommandTests.cs` (I32, I34, I49; IC10) and
`tests/NewDay.Host.Tests/Identity/PurchaseCommandScopeTests.cs` (the ADR 0010 restart test) gains
`e-invoice.accept-duplicate` after `e-invoice.reopen-inbound`.

## Invariants touched (property-tested)

- The web app's offer equals the server's authority: a command is in `/me/commands` exactly when the server does
  not refuse it on access (U63). The server stays the judge: hiding never replaces a refusal.
- The web app's token can reach every scope a seeded role needs: discovery advertises each of them, and a sign-in
  asking for exactly the advertised scopes gets them and no scope the role does not reach (U90).

## Not in this change

- Naming the role to ask for in the refusal (open question 2).
- Refreshing the list when roles change during a session: the list is read per company once (and again after a failed
  read); a role assigned or removed meanwhile shows after a reload. The server refuses at once either way.
- The missing-scope refusals of reads that are not commands (document preview, identity history): they carry the
  scope in `rule` but no `args.command`.
- Hiding a command form opened by its URL; read permissions on lists; the navigation's Setup section stays by view
  `scope` (U48).
- A browser check with LastPass installed (#217 "checked by hand"): checked by hand in Villem's Chrome on 2 Dec 2026;
  the extension ignores `data-lpignore` and injects its icon and popup anyway, hence U85. With LastPass and the U85
  rule applied (same day, same browser), clicking a business field and pressing Down, Down, Enter filled nothing (no
  hidden autofill), and in the VAT-treatment combobox the same keys behaved exactly as in a browser without LastPass.

## Open questions (with the test author's choices)

1. **Token scopes or a read.** Chosen: a read, `GET /me/commands`, because roles are finer than scopes (Bookkeeping vs
   `payment.post`) and can be granted per company; the token cannot say either. The web app keeps the scope rule as
   the fallback for a server without the read.
2. **"Ask an administrator for the … role".** Chosen: the refusal keeps naming the missing permission by its label
   (*Company setup*), not a role. Roles are tenant data (any number, or none, may allow the command), and the access
   check is synchronous and per command. A follow-up can add `args.roles` with the tenant's roles that would allow it.
3. **Next step on `auth.missing-scope`.** Chosen: none. No command the person can run grants a permission.
4. **Company for `/me/commands`.** Chosen: required, like every read (`auth.company-required`); tenant-level commands
   (`company.create`, `identity.*`) are listed when the caller's tenant-wide role allows them.
5. **Before the list arrives.** Chosen: the session shows *Loading* on the first load only (no buttons that would
   vanish a moment later). On a company switch the app stays mounted and nothing is permitted until the new list
   answers (orchestrator after code review, 1 Dec 2026; U80).
6. **Ignore attribute values.** Chosen: `data-lpignore="true"`, `data-form-type="other"`, `autocomplete="off"`; the
   1Password and Bitwarden attributes need only be present (tests check presence). Check boxes and every other
   input carry the set too: one rule, no exceptions to remember.
7. **The mock's grants** (implementer, 1 Dec 2026). Chosen: the mock has no per-company grants, so its
   `/me/commands` answers the same list in every company (Admin: every command whose scope the token carries;
   Accountant: Bookkeeping's patterns as `IdentityStartup` seeds them, and her scopes). U62 is proven on the real host.
8. **Refusal logs while listing** (implementer, 1 Dec 2026). Chosen: `GET /me/commands` asks the same
   `ICommandAccessPolicy.Check` as simulate and execute, so each command the person may not run logs the identity
   module's refusal warning (as MCP `tools/list` already does). A quieter check for listing is a follow-up, so the
   decision itself stays one code path. **Reversed** (orchestrator after code review, 1 Dec 2026): listing must not
   log a refusal per command the person may not run; refusals of commands actually sent still log (U82).
9. **When to fall back to scopes** (orchestrator after code review, 1 Dec 2026). Only on 404 (a server without the
   read). A 5xx or a network failure is transient: it offers nothing and is not cached (U81).
10. **A transient failure of the first list** (implementer, 1 Dec 2026). Chosen: the app mounts as after any first
    read, with nothing permitted for that company; switching to it again asks again. The quiet listing path is
    `ICommandAccessPolicy.Permits` (default: `Check`), which identity implements with the same decision without the
    refusal log (U82).
    **Answered** (orchestrator, 1 Dec 2026): a transient failure (5xx or network) of the **first** list shows a visible
    notice with the existing *Try again* button (`app.retry`, et *Proovi uuesti* from the catalogue), which reads the
    list again; nothing is offered until it succeeds (U81). A failure on a later company switch offers nothing for that
    company and is asked again on the next switch to it.
11. **Which scopes the web app asks for** (orchestrator, 2 Dec 2026, #346). Chosen: exactly discovery's
    `scopes_supported` when `VITE_OIDC_SCOPE` is not set, so the scope catalogue stays the one contract and a new scope
    needs no web change; the token service grants only what the roles reach, so asking for everything gives no one
    more. The fallback without `scopes_supported` is `openid profile offline_access`.
12. **Blank override** (test author, 2 Dec 2026). Chosen: an empty or blank `VITE_OIDC_SCOPE` counts as not set (U88).
    Why: the web Dockerfile turns a missing build argument into an empty variable, and an empty `scope` makes
    oidc-client-ts refuse to sign in.
13. **Advertised list without `openid`** (test author, 2 Dec 2026). Chosen: the web app still asks for exactly what is
    advertised (no scope is added). Our token service always advertises `openid`, `profile` and `offline_access`
    (U90); another authority that does not would be a deployment to fix with `VITE_OIDC_SCOPE`.
14. **Empty `scopes_supported`** (test author, 2 Dec 2026). Chosen: treated like a missing one (U89): asking for no
    scope at all cannot sign in.
15. **Where `e-invoice.accept-duplicate` goes in Bookkeeping** (test author, 2 Dec 2026). Chosen: right after the
    other e-invoicing commands (`e-invoice.reopen-inbound`), before the approval commands; an exact name like its
    neighbours (IC10's reason). Existing dev databases gain it by the I49 merge.
16. **File inputs** (test author, 13 Dec 2026, #217). Chosen: `input type="file"` (attachment upload, bank statement
    upload) is left out of U93 to U99, like hidden inputs in U73: no password manager offers to fill it, and it has no
    typed value. Decision 6 ("no exceptions") is read as covering every field a person types into or picks from.
