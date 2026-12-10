# Internal commands and the dev Accountant's bank and e-invoicing permissions

**Goal.** Commands that only a platform worker runs are marked internal: no client is offered them and REST and
MCP refuse them with one clear code, while their workers keep running them through the kernel. Every other shipped
command maps to a scope, so "no scope" never again means "nobody may run it", and the web app can drop the rule it
inferred from missing scopes. The dev tenant's Accountant gets the bank and e-invoicing commands an accountant
uses every day, while setup stays with the admin and the bank spec's step-up and four-eyes rules stay as they are.

**Status.** Draft by the test author, 1 Dec 2026, from #280 and #288. Agents build from it; Villem reviews it
afterwards and changes become follow-up issues. Changes approved tests (listed under "Approved tests changed").

**Issues.** #280 (worker-only commands are `[InternalCommand]`; guard that every non-internal command has a
scope; drop the web heuristic `canRun(..., scopesKnown)`), #288 (dev Accountant permission set: bank and
e-invoicing commands).

Notation as in `docs/specs/slice-1.md`: **Given** state or committed commands · **When** a command or a request ·
**Then** records, a typed error (`code`, field, rule) or an HTTP outcome. "Shipped" means the modules of
`NewDay.Server.Distribution.Modules()` and the kernel commands they surface; "the scope of a command" is
`ScopeCatalog.Default.ScopeFor(name)`.

## Model (public surface)

Nothing new: `InternalCommandAttribute` (`NewDay.Kernel`), `CommandContract.Internal`,
`AccessErrorCodes.InternalCommand` (`auth.internal-command`, rule `internal-command`) and the generators that
leave internal commands out of the UI metadata, the MCP tools and the OpenAPI document already exist (identity
I29, I59; platform hooks Q6). This change puts the attribute on three more command records:

- `RecordDocumentRendering` (`documents.record-rendering`) and `RecordDocumentRenderFailure`
  (`documents.record-render-failure`): only the render worker records a PDF or a failure (documents D27, D45).
- `RecordTaxFilingResult` (`vat.record-filing-result`): only the filing worker records a channel's answer
  (tax returns K36, K42, K62).

Their handlers do not change, and they keep having no scope (D45, K62). Internal commands do not need a scope;
`identity.*` happens to cover the two internal identity commands.

## 1. Internal commands (#280)

| # | Given | When | Then |
| --- | --- | --- | --- |
| IC1 | The shipped distribution | — | Exactly these commands are internal: `documents.record-rendering`, `documents.record-render-failure`, `vat.record-filing-result`, `e-invoice.receive`, `e-invoice.record-sent`, `e-invoice.record-send-failure`, `e-invoice.record-auto-send-refusal`, `e-invoice.record-delivery-status`, `identity.accept-invitation`, `identity.issue-invitation-link`, and (auto-pack-updates, #505) `countrypack.apply-additions`, `countrypack.record-additions-refusal`. A new internal command is added to this list on purpose, so marking a people command internal to dodge IC3 shows up in a review |
| IC2 | The shipped contracts, generated with the scope catalog, and the checked-in `contracts/` files | — | No internal command is in the UI metadata's commands, the MCP tools (neither its contract name nor its tool name, e.g. `documents_record_rendering`) or the OpenAPI paths |
| IC3 | The shipped distribution | — | Guard: every shipped command that is not internal has a scope. The failure names each command without one |
| IC4 | admin@dev (role Admin, `*`) signed in with every scope; the documents and tax returns modules installed | `POST /commands/documents.record-rendering`, `/commands/documents.record-render-failure`, `/commands/vat.record-filing-result`, each also on `/simulate` | 403 `auth.internal-command`, rule `internal-command`, for all six; nothing is recorded. (D27's last sentence said `auth.unknown-command`; it is `auth.internal-command` now) |
| IC5 | Same | MCP `tools/list` | Has `documents_request_render` and `vat_file_return`; has none of `documents_record_rendering`, `documents_record_render_failure`, `vat_record_filing_result` |
| IC6 | The workers | A posting is rendered (or fails to render); an electronic filing gets the channel's answer; an e-invoice is sent or received | Unchanged: the workers run their internal commands through the kernel directly (`IKernel.ExecuteAsync`, system actor), never through the access policy. Proved by the existing worker tests: documents B3 and the D-series render tests (`DocumentsHostTests`), `TaxFilingHostTests`, tax returns K36–K41, and the e-invoicing worker tests |
| IC7 | The checked-in `contracts/ui-metadata.json` | — | Every command lists at least one scope. So the web app needs no rule for unscoped commands: `canRun(command, userScopes)` decides by the listed scopes alone (a command without listed scopes is offered and the server decides, explain-palette-et decision 10's first rule), and `permissions.ts` no longer exports `listsScopes` nor takes `scopesKnown` |

## 2. The dev Accountant's bank and e-invoicing commands (#288)

The dev seed's Bookkeeping permission set (identity I32) is, in this order:

`customer.*`, `sales.*`, `vendor.*`, `purchase.*`, `contact.*`, `crm.*`, `payment.*`, `settlement.*`,
then the services commands of spec J62 (`resource.create`, `resource.update`, `resource.set-price`,
`project.create`, `project.update`, `project.complete-milestone`, `project.invoice-time-and-expenses`,
`project.invoice-billing-plan`, `project.post-wip`, `project-entry.record-time`, `project-entry.record-expense`,
`project-entry.approve`, `project-entry.reject`, `project-entry.reverse`),
then the bank commands `bank-statement.*`, `bank-entry.*`, `payment-file.*`,
then the e-invoicing commands one by one: `e-invoice.send`, `e-invoice.assign-vendor`,
`e-invoice.propose-purchase-invoice`, `e-invoice.discard-inbound`, `e-invoice.reopen-inbound`, and since #346
(`docs/specs/ui-permissions.md` U91) `e-invoice.accept-duplicate`.

The e-invoicing commands are exact names because `e-invoice.*` would also cover `e-invoice.set-up` (a
`setup.admin` command, so the accountant's token would get `setup.admin`) and the internal `e-invoice.record-*`.

| # | Given | When | Then |
| --- | --- | --- | --- |
| IC10 | Empty database, Development or Testing | Start | Bookkeeping has exactly the patterns above, in that order (I32 updated); the restart and Slice 1 upgrade scenarios I33, I34 and I49 hold with this list (I49: the existing patterns first, then the seeded ones they lack, in the seed's order) |
| IC11 | The seeded Bookkeeping set and the shipped distribution (the modules of `NewDay.Server.Distribution.Modules()`, the same source as IC3, so a new module cannot escape the guard) | — | Guard: some pattern of the set matches each of `bank-statement.import`, `bank-statement.void`, `bank-entry.match-payment`, `bank-entry.unmatch`, `payment-file.create`, `payment-file.regenerate`, `payment-file.mark-sent`, `payment-file.cancel`, `e-invoice.send`, `e-invoice.assign-vendor`, `e-invoice.propose-purchase-invoice`, `e-invoice.discard-inbound`, `e-invoice.reopen-inbound`; no pattern matches a shipped command whose scope is `setup.admin` or `identity.admin` (among them `calendar.*`, `project.set-posting-setup`, `bank-account.*`, `e-invoice.set-up`) nor an internal command |
| IC12 | Mari invited as Accountant for the demo company, signed in with Entra asking for every scope of the catalog | — | Her token has exactly `crm.write`, `customer.write`, `e-invoice.inbound`, `e-invoice.send`, `payment.post`, `project.post`, `project.write`, `purchase.post`, `resource.write`, `sales.post`, `time.approve`, `time.write`, `vendor.write` (I56 updated): still no `setup.admin`, `identity.admin`, `documents.*` or `vat.file` |
| IC13 | accountant@dev; the bank seed of `BankDownloadTests` (demo company, bank account LHV, vendor V with account A in effect the four-eyes way, payment PM-1 and its payment file F) | accountant@dev signs in on the web app asking `openid payment.post e-invoice.send e-invoice.inbound setup.admin` | The token has `payment.post`, `e-invoice.send` and `e-invoice.inbound` and not `setup.admin` |
| IC14 | Same, signed in a moment ago | `GET /bank/payment-files/{F}`; upload a camt.053 statement for LHV to `POST /bank/statements`; `POST /commands/payment-file.regenerate` (F, reason) | 200 with the file; the statement is committed; the regeneration commits (a step-up command: the fresh sign-in satisfies it) |
| IC15 | Same | `POST /commands/bank-account.create` | 403 `auth.missing-scope`, rule `setup.admin`: bank accounts stay with the admin |
| IC16 | Same, but the accountant signed in more than 15 minutes ago (by the kernel's clock) | `POST /commands/payment-file.regenerate` (F, reason) | Refused `kernel.recent-sign-in-required`, rule `recent-sign-in`; F stays version 1. After a fresh sign-in the same request commits (F version 2): the new permission does not bypass step-up |

The bank spec's rules are unchanged and still apply to the accountant: `payment-file.create`,
`payment-file.regenerate`, `vendor.confirm-bank-account-change` and `vendor.set-callback-phone` need a sign-in in the
last 15 minutes (bank B60, B92, B93), and a vendor bank account change needs two different people (B85–B88).

## 3. The dev agent and the dev integration (review of #280/#288)

Agents never handle payment files in the dev tenant. The dev MCP agent (`DevTenant.McpAgentId`, owned by
accountant@dev) is seeded with an allow-list of the Bookkeeping patterns of section 2, in that order, without
`payment-file.*` (it was `*`). Otherwise the agent and the dev integration principal (`DevTenant.ServicePrincipalId`,
role Accountant for the demo company, no allow-list) inherit the accountant's new bank and e-invoicing commands. An
agent still never has more than its owner has now (identity I57).

| # | Given | When | Then |
| --- | --- | --- | --- |
| IC20 | Empty database, Development or Testing | Start | The dev agent's allow-list is exactly the Bookkeeping patterns without `payment-file.*`: no `*`, and no pattern matches a `payment-file.*` command |
| IC21 | A dev database whose agent still has the old seeded allow-list `[*]`; another whose agent's list an admin changed to `[payment.*]` | Restart | The first gets the IC20 list (the old seed is replaced, as no admin chose it); the second keeps `[payment.*]` |
| IC22 | The bank seed of IC13; the accountant's MCP agent (token with `payment.post`) | `GET /bank/payment-files/{F}`; upload the camt.053 statement of IC14 | 403 for the download; the statement is committed |
| IC23 | The bank seed; the dev integration's client credentials | Token asking `payment.post e-invoice.send e-invoice.inbound setup.admin`; upload the statement | The token has the first three and not `setup.admin`; the statement is committed |

## 4. Every way in refuses an internal command (review of #280)

| # | Given | When | Then |
| --- | --- | --- | --- |
| IC24 | admin@dev (role Everything, every scope) | `POST /plans` with steps `documents.request-render` (SI-1) and `documents.record-rendering` | 403 `auth.internal-command`, rule `internal-command`; neither step runs (no audit record) |
| IC25 | Same, MCP client connected | `tools/call` `documents_record_rendering` (a well-formed forgery) | An error result with `auth.internal-command`; nothing is recorded |
| IC26 | A test module with an internal command that a scope covers, and the toy module; a person with that scope | `schedule.create` with that command as step 2; `schedule.update` of a schedule to it; both also simulated | Refused `schedule.command-not-schedulable`, field `steps[1].command` (`steps[0].command` for the update), rule `internal-command`; nothing saved |
| IC27 | A schedule saved while its step's command was public; the command is internal now (the same contract name, a newer module version); the runner has a scope catalog that covers it and the schedule stores that scope | The occurrence is due | Recorded `Refused` by the scheduler with `schedule.command-not-schedulable`, rule `internal-command`, field `steps[0].command`; the step does not run |

## Approved tests changed

- `tests/NewDay.Host.Tests/DocumentsHostTests.cs` `D27_the_record_commands_are_refused_over_rest_even_for_an_admin`
  (#260, on `main`): the refusal is 403 `auth.internal-command` (IC4), for both record commands and on `/simulate`.
- `tests/NewDay.Host.Tests/Identity/Slice2/DevSeedCommandTests.cs` I32, I34 (the `Bookkeeping` list) and I49 (the
  merged list): IC10.
- `tests/NewDay.Host.Tests/Identity/Slice2/EntraScopeTests.cs` I56: the accountant's scopes (IC12); the property's
  pattern pool gains `bank-statement.*`, `payment-file.*`, `bank-account.*`, `e-invoice.*` and `e-invoice.send`.
- `tests/NewDay.Host.Tests/Identity/PurchaseCommandScopeTests.cs` (the ADR 0010 restart test): the merged list (IC10).
- Not yet on `main` (from the 1 Dec integration branch): `tests/NewDay.Contracts.Tests/UiMetadataScopeTests.cs` (#272:
  now IC7), `tests/NewDay.Contracts.Tests/TaxReturnContractTests.cs` K61 (the filing result command is now absent
  from the UI metadata and the MCP tools, IC2), `tests/NewDay.Host.Tests/BankDownloadTests.cs`
  `A_caller_whose_role_does_not_allow_payment_files_is_refused` (the accountant may now make payment files, so the
  test takes `payment-file.*` out of Bookkeeping first: the role still decides), and
  `web/src/auth/permissions.scopesKnown.test.ts` (#272, deleted: it pinned the heuristic IC7 removes).
  `BankDownloadTests` changes the Bookkeeping set through `identity.define-permission-set`, not the identity tables.

## Open questions (decided by the test author)

1. **One new spec, not an edit of the identity spec.** Both issues cut across identity, documents, tax returns, bank
   and e-invoicing; a short spec of their own keeps the approved specs stable. The superseded sentences (documents
   D27's `auth.unknown-command`, e-invoicing decision 23, explain-palette-et decision 10's second rule) point here.
2. **Which commands are internal.** The shipped commands without a scope were exactly the three above; the
   e-invoicing worker commands were already internal. No bank, email or other worker command exists yet. Commands a
   scheduler may also run (`currency.import-rates`, `sales.expire-quote`) stay public: people run them too.
3. **Internal commands keep having no scope** (D45, K62 unchanged) rather than getting a scope that would be
   meaningless; IC3 exempts them and IC1 pins the list.
4. **Not added to Bookkeeping:** `documents.request-render` and `attachment.*` (`documents.write`) and
   `vat.file-return` / `vat.amend-return` (`vat.file`). #288 asks for bank and e-invoicing only; an accountant adding
   attachments and filing VAT is likely wanted, recommended as a follow-up issue.
5. **Bank patterns as wildcards, e-invoicing as exact names.** Every `bank-statement.*`, `bank-entry.*` and
   `payment-file.*` command is `payment.post` (bank B97), so the wildcards give nothing more; `e-invoice.*` would
   (see section 2).
6. **The web dev mock users** (`web/src/auth/devUsers.ts`) are unchanged: they serve the mock API only, and the real
   token service decides what the accountant gets.
7. **(Review decision) Internal commands in schedules** are refused with the existing
   `schedule.command-not-schedulable` (rule `internal-command`) rather than a new code: to a person saving a schedule
   it is the same answer as for a `schedule.*` or kernel-internal step. The runner checks it again, because a schedule
   may predate the command becoming internal (IC27).
8. **(Review decision) MCP `tools/call` of an internal tool** answers `auth.internal-command` like REST (IC25), not an
   unknown-tool error: one code for "only the platform runs this" on every surface.
9. **(Review decision) The dev agent's allow-list** cannot say "everything but payment files", so it lists the
   Bookkeeping patterns without `payment-file.*`. The old seed `[*]` is replaced on start (IC21), since no admin chose
   it; an admin's own list is kept. The dev integration has no allow-list and so gets payment files too, through its
   Accountant role (an integration is not an agent).
