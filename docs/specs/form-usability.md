# Form usability — sign out, keyboard-first forms, no lost invoices

**Goal.** Fix six usability faults that exploratory QA found on 10 Nov (#235–#240). The person using the
app is a long-time Business Central user: the cursor starts in the first field, typing a code and pressing
Tab takes it, Enter in a lines grid moves on, and an unposted document is not thrown away without a
question. Sign out must visibly sign out.

**Status.** Draft by the orchestrator, 10 Nov 2026 (decisions logged on #194). Needs `villem-approved`. Section 8 (lines wider
than their place, #1072): by its implementer, 23 Dec 2026, with decisions 21–24 for the orchestrator. Section 7, F33 to F45 and
decisions 15–20 are kept for the lines on a phone (#950).

**Issues.** #235 #236 #237 #238 #239 #240 #1072.

Notation: **Given** state · **When** action · **Then** what the person sees or what the server answers.
"The form" is any command form (`FormRenderer`); "the invoice form" is the designed view `sales.invoice`.
Dates in examples are in the English UI (ISO); Estonian shows `pp.kk.aaaa`.

## 1. Sign out (#235)

The token service publishes an OIDC end-session endpoint `/connect/endsession` (`IdentityPaths.EndSession`).
Allowed post-logout redirect URIs for `newday-web` are the site roots of its registered redirect URIs
(`http://localhost:5180/`, `http://localhost:5173/`, and the root of each `Identity:WebRedirectUris` entry).

| # | Given | When | Then |
| --- | --- | --- | --- |
| F1 | Signed in on the web app; discovery lists `end_session_endpoint` | Sign out (user menu or Ctrl+K "Sign out") | The browser goes to the end-session endpoint with `id_token_hint` and `post_logout_redirect_uri` = the site root; the server ends its session and returns to the site root, which shows *Sign in* |
| F2 | Signed in; the token service has no end-session endpoint, or the sign-out call fails | Sign out | The stored session is removed and *Sign in* shows at once; no uncaught error |
| F3 | Token service running | `GET /.well-known/openid-configuration` | `end_session_endpoint` = `{issuer}connect/endsession` |
| F4 | A browser signed in at the token service (session cookie), holding the web app's id token | `GET /connect/endsession?id_token_hint=…&post_logout_redirect_uri=http://localhost:5180/&state=s1` | Redirect to `http://localhost:5180/?state=s1`; the next authorization request from that browser is sent to the sign-in page (the server session is gone) |
| F5 | Same | End session with `post_logout_redirect_uri=https://evil.example/` | No redirect to `evil.example` (an error, not an open redirect) |

## 2. Pickers take a typed code (#236)

Applies to every `LookupWidget` (customer, posting groups, product posting group, tax category, …).
"Match" is computed over the options `search(text)` returned for the typed text:
1. **exact**: an option whose `label` or `id` equals the text, case-insensitive;
2. otherwise **unique prefix**: exactly one option whose `label` starts with the text, case-insensitive.

| # | Given | When | Then |
| --- | --- | --- | --- |
| F6 | Posting group empty; options DOMESTIC, EU, EXPORT | Type `domestic`, press Tab | DOMESTIC is picked (`onChange(DOMESTIC)`, `onCommit` once) and the cursor is in the next field |
| F7 | Same | Type `DOM`, press Enter (no option highlighted) | DOMESTIC is picked and the list closes |
| F8 | Same | Type `zzz`, press Tab | The text `zzz` stays, the field is invalid with "No match for “zzz”." (et: "„zzz” ei leitud."); the value does not change and the form refuses to post (`onInputValidity(false)`), like an unreadable number |
| F9 | Posting group is DOMESTIC | Type `EX` over it, press Escape | The list closes and the field shows DOMESTIC again; the value does not change |
| F10 | Customer empty; one customer "Põhja Puit OÜ" | Type `põhja`, Tab | Põhja Puit OÜ is picked |
| F11 | Typed `Ac`, list open | ArrowDown, Enter | The highlighted option is picked, as before (typing does not highlight) |

## 3. Leaving an unposted form asks first (#237)

A form is **dirty** when a value differs from what it opened with (defaults and prefills count as the
starting point). A committed form is clean again.

| # | Given | When | Then |
| --- | --- | --- | --- |
| F12 | Dirty invoice form | Click another page in the sidebar | An in-app dialog (`role="alertdialog"`) "Leave without posting?" — "What you entered has not been posted and will be lost." with **Stay** (focused) and **Leave**. Stay: the form and its values remain, the URL is unchanged. Leave: the navigation happens |
| F13 | Dirty invoice form | Browser Back | The same dialog |
| F14 | Dirty form | Reload or close the tab | `beforeunload` is cancelled, so the browser asks (the only place a browser prompt is used) |
| F15 | Dirty form with a refusal that suggests a next step | Click the Next step button | The same dialog; Stay keeps the invoice |
| F15a | Dirty form (#1009) | Choose another company in the header or the palette | The same dialog. Stay: the company, the form, its values and the cursor remain. Leave: the other company opens and the cursor goes to its page, not to the page that is gone. The company the app is in, chosen again, asks nothing and keeps the form. With a link waiting for the same answer, the last choice is the one Leave carries out. When the form is posted while the question is open, the question goes and the company stays |
| F16 | A clean form (just opened, only defaults) or a committed one | Navigate, Back, reload, another company | No question |
| F17 | Any | Any of the above | `window.confirm` and `window.alert` are never called |

Estonian: "Lahkuda kinnitamata?" — "Sisestatud andmed ei ole kinnitatud ja lähevad kaotsi." — **Jää** / **Lahku**.

*Amended by [sales-invoice-drafts](sales-invoice-drafts.md) (#350):* on a form whose view names a draft command (the
invoice form), unposted input can also be kept by saving a draft (*Save draft* / *Salvesta mustand*). The leave question
itself does not change; a saved form is committed, so it lands on the draft's record without the question.

## 4. Invoice header defaults (#238)

A form view may declare `defaults`: field name → `$today` or a literal. `$today` is the form's today (the
company's time zone when known, #225; else the browser's), the same as a record action's `$today`.
Prefilled values win over view defaults. `validateView` refuses a default for a field the command lacks
(`view.unknown-field`, path `defaults.<field>`).

| # | Given | When | Then |
| --- | --- | --- | --- |
| F18 | 10 Nov 2026 | Open *New sales invoice* (`/views/sales.invoice`, reached from Ctrl+K and from the Sales invoices list) | Posting date is 2026-11-10 |
| F19 | Company zone Pacific/Auckland, 2026-11-10 12:00 UTC | Open the form | Posting date is 2026-11-11 |
| F20 | Opened prefilled with posting date 2026-11-05 (a record action) | Open | Posting date stays 2026-11-05 |
| F21 | The shipped `sales.invoice` view | Read it | `defaults.postingDate` = `$today`; the header has `supplyDate` (Supply date / Tarne kuupäev) beside `documentDate` and `dueDate` |
| F22 | Customer (14 days), date and lines filled; simulate answers `sales.invoice-posted` with `documentDate` 2026-11-10 and `dueDate` 2026-11-24 | The simulation arrives | The empty Document date and Due date fields show 2026-11-10 and 2026-11-24 as their placeholders (from the simulation, never computed in the browser); they stay empty in the payload |
| F23 | A view with `defaults: { "noSuchField": "$today" }` | `validateView` | `view.unknown-field` at `defaults.noSuchField` |

A general rule behind F22: an empty date field of a form with a preview shows, as its placeholder, the
date in the same-named member of the simulated result's first event.

## 5. Invoice lines (#239)

| # | Given | When | Then |
| --- | --- | --- | --- |
| F24 | Invoice form with one line | Click *Add line* | Line 2 is added and the cursor is in its Description |
| F25 | Two lines; simulate answers lines with `amount` 300.00 and 20.00 | The simulation arrives | A read-only **Amount** column (et **Summa**) shows 300.00 and 20.00 on lines 1 and 2 (from the simulation; no input) |
| F26 | Cursor in a line cell | Enter | The cursor moves to the next cell of the line; in a picker cell Enter takes the match (F6/F7) and moves on; Enter in the last cell of the last line adds a line and puts the cursor in its Description |
| F27 | Several lines | Tab through the grid | *Remove* buttons are not in the Tab order; **Ctrl+Delete** in a line removes that line (BC's "Delete line") |
| F28 | 1440 px wide | Type a 45-character description | The whole text is visible (the description column takes the free width; pickers keep a fixed width, #222 tokens) |

## 6. Focus and required fields (#240)

| # | Given | When | Then |
| --- | --- | --- | --- |
| F29 | — | Open a form (New customer, New sales invoice) | The cursor is in the first editable field (Name; Customer), so Ctrl+Enter works at once |
| F30 | Several required fields empty | Submit | Every empty required field (top level and every line) is marked "Required." at once and the cursor goes to the first in form order. The command is still sent and the server's errors are added (the server stays the judge; amends ADR 0004 item 4) |
| F31 | Cursor in a field | Ctrl+K, then Escape | The cursor is back in that field |
| F32 | An explainable amount opened the explain panel | Close it (Escape or Close) | The focus is back on that amount |

## 8. Lines wider than their place (#1072)

From 768 px up the lines of a form are a table, and its cells have a least width at which they can be read (#222). So a table
needs from about 640 px (a sales invoice) to about 1,450 px (a purchase invoice), and a few need more. Only the narrow ones
fitted: the others lay over the Simulation panel or made the whole page scroll sideways. In some windows, 1280 px among them,
the panel also jumped between its place beside the form and the one below it, without end.

| # | Given | When | Then |
| --- | --- | --- | --- |
| F46 | Every form with lines, with and without *More line fields*, in a window of 768 px or more, in English and Estonian | Open it | The page is no wider than the window. The lines, their buttons and their totals are within the form's column, and never over the Simulation panel. No input of a line is over another one; nor on a phone. A date in a line is seen whole |
| F47 | Lines that do not fit beside the panel, such as a purchase invoice's at 1440 px | Open the form | The panel stands below the form and stays there, and the form has the whole width. Only when that is not enough either do the lines scroll sideways, in a box of their own |
| F48 | Lines that need more than the usual 1280 px, in a window that has it, such as a purchase invoice's at 1920 px | Open the form | The form is as wide as its lines need, and nothing scrolls sideways |
| F49 | The cursor in a picker of a line | Open its list with arrow down or its button; then scroll the lines or the page | Nothing covers the list or cuts it off. It stands under its picker and from its left edge, or as far left of that as it needs to stay in the window (#218). It goes along with its picker, also when an answer of the simulation moves the columns, but never leaves the lines on the left. It opens downwards, as before: near the lower edge of the window one scrolls to see the rest |
| F50 | A page with a table in such a box | Print it | The box cuts nothing off |

## Not in this change

- Restoring an unposted form after Back or reload from `sessionStorage` (#237 suggestion).
- Opening a suggested next command beside the form (side sheet or new tab) and prefilling it from the
  refusal (currency code, posting group, period) (#237 d).
- Showing the VAT date before posting; sales-only tax categories and a default tax category (#216);
  unit of measure and discount % on a line (#239).
- Simulation refusals on their fields before Post; clearing the preview when an input does not parse;
  dropping a removed line's error (#240, second half).
- Tab from the last cell adding a line (Enter does; see open question 4).

## Decisions (orchestrator, 10 Nov 2026; logged on #194)

1. **Due date before lines (F22):** (a) accepted. The due date shows once the live simulation runs, i.e.
   when every required field is filled.
2. **Where the simulated dates show (F22):** (a) placeholders of the empty fields.
3. **Line amount before a simulation (F25):** (a) empty until the simulation answers.
4. **Tab at the end of the last line (F26):** (a) Enter only adds a line; Tab leaves the grid.
5. **Ambiguous prefix (F6–F8):** (a) no match: the text stays and the field reads "More than one match for
   “Ac”: pick one from the list." (et "„Ac” sobib mitmele: vali loendist."); the form refuses to post it.
6. **Required marks on submit (F30):** (a) mark and still send; amends web ADR 0004 item 4.
7. **Generated forms:** `/commands/sales.post-invoice` (no designed view) gets no `$today` default.
8. **Refresh tokens on sign out (F1):** yes. Sign out revokes the refresh token at `/connect/revocation`
   (RFC 7009, in discovery) before it ends the server session; a failed revocation still signs out.

Decisions from the code review of PR #257 (orchestrator, 10 Nov 2026):

9. **Blank lines (M2):** a line with nothing typed in it is left out of both simulate and Post (Business
   Central ignores a blank line); a partly filled line is sent and its empty required cells are marked. When
   every line is blank, the first one is marked. Enter in the last cell of a blank last line adds no other
   line. The server's line errors and the simulated line amounts are matched to the form's lines by the
   lines actually sent (the event's `lineNo`), not by position.
10. **Description width (M3, reverses the first version's 1440 px stacking):** a line's description is a
    one-row text area that wraps and grows, at `--lines-text-min-width`; the Simulation panel stays beside
    the invoice form at 1440 and 1280 px. Enter in it moves on like any cell; it never inserts a line break.
    To fit at 1280 px the line tokens are 104 px (text), 8ch (numbers) and 112 px (pickers).
11. **Sign out (M4):** the user menu and Ctrl+K "Sign out" go to `/signout` first, so a dirty form asks in
    the app and is gone before the browser leaves (no `beforeunload` prompt); `/signout` signs out. A 401
    from the API only signs in again here (forgets the local tokens, back to the page after Sign in): no
    end-session, no revocation.
12. **Logout CSRF:** `/connect/endsession` without `id_token_hint` does not sign out by itself; it asks
    "Sign out of New Day?" and signs out only on the posted confirmation with this server's antiforgery token.
13. **Pickers waiting for a search (M1):** a typed code whose search has not answered makes the field not
    valid until it does; Post waits for it, so the previous value is never sent.
14. **Line amounts** are shown as the server rounded them, never rounded in the browser, padded to two
    decimals like the preview totals (the wire drops trailing zeros and the browser does not know currency
    precisions yet). The Amount header does not repeat the currency: the Unit price header names it once (an
    existing test requires a single "EUR" per line).

Decisions of section 8 (its implementer, 23 Dec 2026; for the orchestrator):

21. **The panel goes below before the lines scroll.** What a person types comes first; what the panel says of it is read
    afterwards. A sales invoice keeps the panel beside it at 1280 px (decision 10).
22. **A form is wider than the usual 1280 px** only when its lines need it, and only by what they need.
23. **A list in the lines is placed by measuring.** Inside the box that scrolls it would be cut off, and outside it the styles
    alone cannot place it. The newer ways of the browsers (anchor positioning, popovers) are not used, as nothing says yet
    which browsers the app has to work in.
24. **Which cells a table shows stays as it is.** Six cells of a purchase invoice could go behind *More line fields*, so that it
    fits into more windows: a proposal in #1072.

## Open questions

1. **Due date before lines (F22).** The live simulation waits for every required field (ADR 0009 item 8),
   so the due date shows only once lines are filled, not "as soon as customer and date are known".
   (a) accept for now (recommended); (b) let the preview simulate a header-only payload and read `dueDate`
   from a partial refusal; (c) a server read `sales.invoice-defaults` (customer, date → due date, document
   date). The browser computing it from payment terms is ruled out.
2. **Where the simulated dates show (F22).** (a) placeholders of the empty fields (recommended, chosen
   here); (b) a "Due date" line in the preview; (c) both.
3. **Line amount before a simulation (F25).** (a) empty until the simulation answers (chosen here, no
   rounding rule in the browser); (b) quantity × unit price computed exactly in the browser, display-only,
   like the journal totals.
4. **Tab at the end of the last line (F26).** BC starts a new line; on the web this traps Tab inside the
   grid. (a) Enter only (chosen here); (b) Tab too.
5. **Ambiguous prefix (F6–F8).** `Ac` matches two customers and none exactly. (a) treat as no match:
   keep the text, mark "More than one match" (recommended); (b) take the first; (c) keep the list open.
6. **Required marks on submit (F30).** (a) mark and still send (chosen here, keeps the server the judge);
   (b) mark and do not send while a required field is empty (one round trip less, but a client-side rule).
7. **Generated forms.** `/commands/sales.post-invoice` (no designed view) gets no `$today` default. Add
   `defaults` to the generated metadata later, or accept?
8. **Refresh tokens on sign out (F1).** Ending the server session does not revoke the 30-day refresh
   token; revoke it at sign-out (`/connect/revocation`) too?
