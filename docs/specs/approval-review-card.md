# The approval card: see a waiting request, approve it, reject it (#116)

**Goal.** A person opens a request that waits in the queue, sees who asked for it, why it needs a person and what
it will do to the books, and approves or rejects it in the web app. Today the home page lists what waits (`/#queue`,
`GET /queue`), but the only way to answer is the API.

**Status.** Draft by the spec agent for the orchestrator, 22 Dec 2026. Every decision below is marked *decided by the
orchestrator, 22 Dec 2026* once, at the head of its section, and is logged on #194 when this spec merges. Three questions
for Villem are at the end; none of them blocks A1, A2 or A3.

**Issues.** #116. Waits for #921 (an approval inside an approval) and, for the picture of a logo, #920. #104 keeps the
autonomy ladder, promotion and audit samples.

**Design doc.** `docs/design/architecture.md`, *The review card*, *Interaction model*, *Against rubber-stamping*;
`docs/design/visual-language.md`. This spec changes no decision there.

Notation as in `docs/specs/slice-1.md`: **Given** · **When** · **Then**. Ids start with **RV**. Texts are given en / et;
the exact texts are in *Texts*, named T1, T2, and so on.

## Words

| Word | Meaning |
| --- | --- |
| Request | A plan of one or more commands that a policy holds for a person: an approval with the status `pending` |
| Asker | The actor that sent the plan (`requestedBy`), and the person it acted for (`onBehalfOf`), if any |
| Card | The page `/approvals/{approvalId}` |
| Effect | What a simulation of `approval.approve` answers now: steps, records, journal entries, numbers, warnings |

## Increments

Each is one PR of one to three hours. Each is useful without the later ones.

| # | Increment | Needs | Hours |
| --- | --- | --- | --- |
| A1 | **The read.** `GET /approvals/{approvalId}` and its tool, the new members of the queue, the contracts and the system documentation | #921 | 2 |
| A2 | **Open, see, approve, reject.** The card with the request and its effect, *Approve*, *Reject* with a reason, every outcome told plainly, also after a lost answer | A1 | 3 |
| A3 | **The checks in a browser.** Playwright at 320 px, with the keyboard, for a screen reader, in both languages; what they find is mended here | A2 | 1–2 |
| B | **What changes.** Before and after of each changed record, the policy rule in words, vouched sources, text from outside marked. The links of sources came before it (RVA49) | A2 | 2–3 |
| C | **Requests in requests.** An inner request shown inside the outer one. The picture of a waiting logo came with A2 (RVA47) | A2 | 2 |
| D | **Faster work.** Sign in again from the card, keys, next and previous, a card that notices changes, the whole queue | A2 | 2–3 |
| E | **Notices.** A notice of work that ran by itself can be opened and dismissed | A2 | 1–2 |
| F | **Routine, on the server.** A policy rule can call its requests routine; an approval can be limited to routine ones | A1 | 2–3 |
| G | **Approve several routine requests at once** | A2, F | 2–3 |
| H | **Edit before approving** a request with one command | B | 3 |

*A* below means A1, A2 and A3 together.

### Left out

- Ranking the queue by risk, promotion of agents, audit samples, approver statistics (#104).
- Asking the agent, delegating, snoozing, routing to a named role, two approvers for one request.
- Telling the asker about the answer. The card's address keeps showing it.
- Editing a request with several commands; approving from e-mail or Teams.
- The effect for someone who may not approve (decision 5).
- Refusing a second request for the same filing (#898).

## What exists, and what is added

| Need | Exists | Added |
| --- | --- | --- |
| The list | `GET /queue`, tool `get_queue`: `id`, `title` (English), `command`, `actor`, `createdAt`, `status` | A1: `kind` (`approval`, `notice`, `problem`), `labels` (the title in every language) |
| One request | The approval's stream in `GET /history/approval/{key}`: raw state, not made for people | A1: `GET /approvals/{approvalId}`, tool `get_approval` |
| The effect | `POST /commands/approval.approve/simulate`: the stored commands decided on today's state, follow-ups included | — |
| Approve | `POST /commands/approval.approve` (`commandId`, `approvalId`) | F: `routineOnly` |
| Reject | `POST /commands/approval.reject` (`reason`, `note`) | A1: labels for the reasons. H: the reason `replaced` |
| Rights | `approval.decide`; the right to run every command the request holds, checked when approving | — |
| Names | `GET /principals/{id}`, `GET /records/{entity}/{id}` | — |
| Before and after | `GET /history/{category}/{key}` | — |
| Notices | `notice.dismiss` | E: `GET /notices/{noticeId}`, tool `get_notice` |

No kernel table, event or migration is added before increment F, and F adds only members with a default.

### `GET /approvals/{approvalId}` (increment A1)

A read of the read surface (`ReadRoutes.All`), so OpenAPI, the tool, the web types and `docs/system/reference/` are
generated from its records.

| Member | Meaning |
| --- | --- |
| `id`, `status` | The approval id; `pending`, `approved` or `rejected` |
| `labels` | The title in each language: the first command's label, then *+ n more* / *+ veel n* |
| `openedAt` | When it was asked for (UTC); null when the store does not know |
| `requestedBy`, `onBehalfOf` | `{ kind, id }`; the second may be null |
| `own` | True when the caller is the asker or the person it acted for |
| `ownMayApprove` | True when the caller may approve it all the same ([agent-journals](agent-journals.md) decision 6, #1105) |
| `steps[]` | `command`, `commandId` (may be null, RVA10), `labels`, `partnerModule`, `input` (as stored), `withheld`, `withheldReason`, `redacted` |
| `followUps[]` | As in `steps[]`, without `commandId`: what the asker was shown to run along; null when it was not recorded |
| `policy` | `rule`, `policyVersion`, `consequenceClass`, `followUp`, as in `PolicyResult` |
| `reason`, `sources[]`, `vouched` | The provenance: `sources` are `{ kind, id, label }` |
| `decidedBy`, `rejectionReason`, `note` | Who answered and how; null while pending |

It never returns the asker's token scopes or the stored policy facts. It writes nothing.

| Refusal | When |
| --- | --- |
| 401 `auth.unauthenticated`, 400 `auth.company-required`, 403 `auth.not-permitted` | As for `GET /queue` |
| 404 `approval.not-found`, field `approvalId` | Unknown id, not a UUID, or a request of another company, when the company in the header is one where the caller has a role: the same answer. Without a role there, 403 |

## The card

From top to bottom. One column at every width; no cards inside cards.

1. **Heading.** The title, with the line *Waiting for approval* or who answered it.
2. **Who and when.** The asker, for whom, and the time in the company's zone. An agent has the neutral tag *Agent*.
3. **Why a person is needed.** The sentence for the rule or for the kind of change.
4. **The asker's words.** The reason and the sources, set apart as text from the request.
5. **What was asked.** Each command by its label, with the fields of its stored input by their labels (decision 7). A list of
   lines is a table.
6. **What happens if you approve.** The effect, with the time it was worked out: warnings first, then each step with the
   records and documents it creates or changes, what it does to each (the event's label), and its journal lines
   (`JournalLinesTable`). Under each event and each record, behind *Details*, are its fields by their labels, so
   everything the approval writes can be read. A step the request does not hold itself is marked as added automatically.
7. **Actions.** *Approve*, *Reject* (or *Withdraw*), *Back to the queue*. They come last, so the effect is read first.

## Decisions

*Decided by the orchestrator, 22 Dec 2026.* All of them.

### What is shown

1. **A page with its own address, not a dialog.** The design doc wants a stable address for every view; a link can be
   sent to a colleague; Back works; it fits 320 px.
2. **The effect is a simulation of `approval.approve`, asked for when the card opens.** It is the same code path as the
   approval, so what is shown is what would be committed. A stored preview would be old.
3. **The card holds no rules of its own.** Which actions it offers comes from `GET /me/commands`: without
   `approval.approve` and `approval.reject` there are none. Whose request it is comes from `own` in the read. Whether this
   request can be approved is what the simulation answers. A rule repeated in the web app would drift from the server's.
4. **Who may read a request: whoever may read the company's books,** as for the queue and the history today. The input
   of an `identity.*` or `person-data.*` command is withheld (`input` null, `withheld` true) from a reader without
   `identity.admin`, in `steps` and in `followUps`; its label is shown. A file is shown only with the right its own
   route asks for (#920). See question 2.
5. **Someone who may not approve sees the request but not the effect.** The simulation is the approver's and is refused for
   others. A second way to simulate would need its own rights. The card says why the effect is missing.
   *With `ownMayApprove` the effect is shown (agent-journals decision 8, #1105).*
6. **References show names.** A field that names a record by a UUID shows that record's title; when it cannot be read, the
   id. Otherwise the person cannot tell which customer is meant.
7. **Every member of the stored input is shown.** A null in a member that can be cleared (`nullClears`) reads T40, since
   approving clears the value; so does an empty list. False and 0 are shown. Every other member that the command leaves
   empty is named in one line under its fields (T58 or T61, RVA38). A field without a label shows its contract name. Internal and
   partner commands may have no field labels in the web app, and hiding the field would be worse.
8. **Text from a request is only text.** It is shown as typed, never as markup. An address in it is not a link. It sits
   under a heading that says who wrote it and that the system has not checked it. Characters that change the direction of
   text or cannot be seen (RVA41) are shown as their code, for example `[U+202E]`, and each value is isolated from the text
   around it. The only links on the card are made by the app from a record's type and id. No text can press, prefill or
   preselect anything.
9. **Long text and long lists are cut, and say so.** A value over 300 characters, more than 20 commands and more than 50
   journal lines are cut behind *Show all*. The headings give the full counts.

### The decision

10. **Only a person decides, on every surface.** An agent, an integration and the system are refused
    `approval.person-required`, as today. A person's own token may approve and reject over REST and over MCP, as today:
    what the web app can do, the other surfaces can do too. No increment changes this. See question 1.
11. **Nobody approves their own request or their agent's** (`approval.self-approval`, policy-engine decision 8;
<<<<<<< HEAD
    *amended by [agent-journals](agent-journals.md), #1105, for an agent's general journals*). They may
=======
    *amended by [agent-journals](agent-journals.md), #1105, for an agent's general journals, and by
    [second-person-setting](second-person-setting.md), #1107*). They may
>>>>>>> origin/main
    take it back: the same `approval.reject`, called *Withdraw*.
12. **The rights are the API's.** The web app sends the same two commands. It shows the server's refusal and adds none.
13. **Approving has no second question.** The effect is on the same page, above the button. The button works only when
    the effect is shown and nothing in it is refused. A second dialog is soon clicked away unread.
14. **What was seen is what is approved.** On *Approve* the app simulates once more and compares (*When the effect
    differs*). If it differs, nothing is sent: the card shows the new effect and says so, and the person decides again. A
    change in the moment between this check and the commit is caught by the server only where it checks already (state,
    follow-ups, policy facts). A stricter check would need the server to keep what each person saw.
15. **One card has one command id for approving.** It is made when the card opens, is used for every simulation and for
    the approval, and is kept until the server has accepted the approval or the person leaves the card. The answer
    names the id in its first step, so two simulations with different ids would never be equal. The server commits an id
    once and answers a repeat with the stored result. A rejection has an id of its own, bound to its reason and note
    (`BoundIds`): the same rejection sent again keeps it, a changed one gets a new one.
16. **No answer is never told as a failure.** After a network error or a 5xx answer the app reads the request again and
    says what it found. It does the same when a simulation or an approval is refused `approval.not-pending`, and when a
    simulation is answered with `duplicate` true (this card's approval was committed). Approved by this person: as RV50.
    By another: T28 or T29. Still waiting: the refusal is about a request inside this one, and it is shown under T27.
17. **After a decision the person is back in the queue,** not on the next card. A next card that opens by itself invites
    pressing *Approve* without reading.
18. **Rejecting needs a typed reason;** none is preselected, since the reasons are used later to judge the agent. The note
    is optional, except with *Another reason*.
19. **A request that can no longer be carried out can still be rejected.** *Reject* never waits for the effect. The
    exception is an archived company: nothing in it can be changed, so the card has no actions. *(Erratum #885: a waiting
    request of exactly `company.unarchive` can be answered there, so its card has the effect and the actions of any other;
    company-archive CA65–CA68.)*

### Later increments

20. **Routine is said by a policy rule, not by the web app** (F). `PolicyRule` gains `routine` (default false), allowed
    only on `approval-required`. A request is routine only when every rule that held it says so. It is never routine when
    a consequence class held it, when it holds an `approval.approve`, or when a command in it needs a recent sign-in. A
    request stored before F is not routine.
21. **The server enforces it** (F, G). `approval.approve` gains `routineOnly` (default false). With true, a request that is
    not routine is refused `approval.not-routine`. So several at once cannot take in another one, whoever calls.
22. **Several at once are several approvals** (G), one command each, one after the other, at most 50. One that is refused
    does not stop the rest, and every one has its own audit record.
23. **An edited request is a new command by the editor** (H). The app sends one plan: `approval.reject` with the reason
    `replaced`, then the edited command with a new id. Both commit or neither, so never both versions. The command is the
    editor's own, and the policy decides on it as on anything they send: it may have to wait for another person. A company
    that wants two people on every large invoice writes that rule for people too.
24. **Keys work only while the focus is on the card** (D), not in a field, and not while a key is held down. So a stray
    letter elsewhere decides nothing (WCAG 2.1.4). *A* does exactly what the button does, and nothing when it is disabled.

### When the effect differs

Two effects are the same when the `steps` of the two answers are equal as JSON, in order: commands, events, records,
journal entries, warnings and errors. Both simulations use the same command id (decision 15), so derived ids are equal.

Before comparing, every number a step drew (`numbers`) is replaced by its place in that list: numbers are previews, and on
a busy day they change every minute. The card says that they may differ. The replacement is narrow, so that it cannot
hide a real change:

- Only a whole token is replaced: no letter or digit stands directly before or after it. The longest number goes first.
  So SI-1 is not found in SI-10.
- Only in the keys of streams and records; in fields that hold a document number (text members named `no` or `number`, or
  whose name ends in `No`); in the descriptions of journal entries and of their lines, which often start with the document
  number; and in the texts of warnings and errors and in their `args`.
- `numbers` itself is compared by its series and order, not by sequence and value.
- The payment reference of an open item is made from the document's number, and goes with it (RVA45). Nothing else does.
- Never in `account` or another field that holds an account, never in an amount, a quantity or a date, and never inside a
  UUID. So the document number 1200 leaves account 1200 as it is.

When they differ, the card lists under T26 each value that changed: the field by its label, the value before and the value
now. A step, event, record, journal line or warning that was added or is gone is one row, with T40 on the side where it
is missing.

## Increment A: open, see, approve, reject

RV1 to RV8 belong to **A1**. RV10 to RV66 and RV-P1 belong to **A2**. RV70 to RV74 belong to **A3**.

**Givens.** Company *Demo OÜ* (EUR, Europe/Tallinn). Mari and Peeter are people who may approve and post sales invoices.
Anne may do the same.
Kati may approve but not post sales invoices. Jaan may not approve. *Billing agent* works for Mari. Rule `agent-invoices`
(agent, `sales.post-invoice`, approval-required). **R1**: on 22 Dec 2026 at 08:12 UTC the agent asks to post an invoice
for customer *Põhja Kohvik OÜ*, 100.00 and 24.00 VAT, reason "Monthly fee for December", source the customer. It
follows that Peeter may approve R1 and Mari may not.

### The read, REST and MCP (A1)

| Id | Given | When | Then |
| --- | --- | --- | --- |
| RV1 | R1 | Peeter reads `GET /approvals/{R1}` | 200: `pending`, the labels *Post sales invoice* in both languages, `openedAt` 08:12 UTC, asked by the agent for Mari, `own` false, one step with the stored input, rule `agent-invoices`, the reason, one source with its label |
| RV2 | R1 | Mari reads it; the agent reads it with `get_approval` | `own` true for both. For the agent, `reason` and the sources' labels are null, and untrusted members of the input are null and named in `redacted` |
| RV3 | R1; Peeter has a role in a second company and none in a third | He reads an unknown id, `abc`, and R1 with the second company in the header; then R1 with the third | 404 `approval.not-found`, field `approvalId`: the same answer three times. Then 403 `auth.not-permitted` |
| RV4 | R1 approved by Peeter; another request rejected by him, `duplicate`, "See SI-7" | Each is read | `approved` and `decidedBy` Peeter; `rejected`, `decidedBy`, `rejectionReason` and `note` |
| RV5 | A plan with `customer.create` and `identity.invite-person`, held by a policy rule | It is read without `identity.admin`; with it | The invitation has `withheld` true and `input` null, and its label; the customer's input is there. With the right, both inputs. The same for a `person-data.*` command, and for either among `followUps` |
| RV6 | R1, a notice, and a schedule that did not run | `GET /queue` | `kind` is `approval`, `notice`, `problem`; every other member as before; `labels` in both languages for the first two, null for the third |
| RV7 | R1, and a second request like it | Over MCP, the agent's token approves, rejects, and simulates and executes a plan that approves; then Peeter's own token approves R1 and rejects the other | Each of the agent's calls is refused `approval.person-required`, and both requests wait. Peeter's calls answer as over REST. `get_approval` is in the tool list, next to `approval_approve` and `approval_reject` as before |
| RV8 | — | The contracts are generated | The route, its tool, the refusals and the labels of the five reasons are in OpenAPI, the tools and the UI metadata |

### The card (A2)

| Id | Given | When | Then |
| --- | --- | --- | --- |
| RV10 | R1 | Peeter opens the queue | The title is a link to `/approvals/{R1}`, in his language. *From* shows *Agent · Billing agent* and for whom. A notice has the status T31, and only requests are links |
| RV11 | R1 | He opens the card | T1; T2 with the agent and Mari, 22 Dec 2026 10:12; T3 with `agent-invoices`; T6, the reason and the source as text; the customer by name; T9 with the time; one journal entry with 1200 at 124.00 debit, 3000 at 100.00 and 2410 at 24.00 credit; T12. *Approve* and *Reject* work |
| RV12 | A request held by a consequence class | It is opened | T4 in place of T3 |
| RV13 | A request held because of a command that runs along | It is opened | T5 with that command's label; its step is marked T11 |
| RV14 | A request without a reason or sources | It is opened | T7; no list of sources |
| RV15 | A plan of three commands | It is opened | Three numbered commands under *What was asked*, their effects in the same order, and T13. *Approve* covers all of them |
| RV16 | The simulation gives a warning | The card is opened | The warning stands first in the effect, under *Warnings*. *Approve* works |
| RV17 | A request that posts nothing | It is opened | T10 in place of journal lines |
| RV18 | A reason with `<b>`, `https://example.com/approve`, `[Approve](x)` and U+202E | The card is opened | The characters as typed, U+202E as `[U+202E]`; no element, link or button is made from them |
| RV19 | A note of 900 characters; a plan of 25 commands; 80 journal lines | The card is opened | 300 characters, 20 commands and 50 lines, each with T14 giving the full count; the button shows the rest |
| RV20 | A step that is withheld | The card is opened | The command's label and T15 |
| RV21 | A request that approves another request | The card is opened | The step shows its label and T16, a link to the inner card. The effect lists what the inner request runs. T44 with 1 stands above *Approve*: the `approval.approved` events in the effect, without this request's own |
| RV22 | The simulation is slow | The card is opened | The request is shown at once; T17 in the effect; *Approve* is disabled, *Reject* works |
| RV23 | The simulation gets no answer | The card is opened | T18 and *Try again*; *Approve* is disabled, *Reject* works |
| RV24 | An unknown id, or the company is switched on an open card | The page is shown | T19 and T30; nothing of another company's request |
| RV25 | A request that changes a customer: the VAT number null, the payment terms 0, a yes-or-no field false; another request with an empty list and a null in a member that cannot be cleared | Each card is opened | *VAT number* T40, *Payment terms (days)* 0, and *No*; T40 for the list, and the last one is named in T58 (RVA38) |
| RV26 | R1 | *Details* of the event *Sales invoice posted* is opened | Its fields by their labels, among them the due date, the customer's name and the lines. *Details* is closed at first, and works by keyboard |

### Who may not approve (A2)

| Id | Given | When | Then |
| --- | --- | --- | --- |
| RV30 | R1 | Mari opens it; then an asker who may not run `approval.reject` | T20 in place of the effect, and no simulation is sent; no *Approve*; *Withdraw*. The second sees T20 and no *Withdraw* |
| RV31 | R1 | Kati opens it | The server's text for the missing right, naming *Post sales invoice*, then T21; no *Approve*; *Reject* works |
| RV32 | R1; `GET /me/commands` does not name the two commands for Jaan | He opens it | The request, T22, no actions; no simulation is sent |
| RV33 | A command in the request needs a recent sign-in; Peeter signed in 20 minutes ago | He opens it | The server's text, then T23; no *Approve*; *Reject* works. After signing out and in he sees the effect |
| RV34 | The company is archived | Peeter opens R1; Mari opens it | The server's `company.archived` text in the effect for him, T20 for her; no actions for either, not even *Reject* or *Withdraw* |
| RV34a | The company is archived; Mari asked to unarchive it, a request of exactly `company.unarchive` (erratum #885) | Peeter opens it and approves; Mari opens it | As for a company that is not archived: he sees the effect, *Approve* and *Reject*, and the company is unarchived; she sees T20 and *Withdraw* |

### Approving (A2)

| Id | Given | When | Then |
| --- | --- | --- | --- |
| RV40 | R1 | Peeter presses *Approve* | One more simulation, then one `approval.approve`. The queue opens with T24 and the link *Open* to the invoice, R1 is gone from it, and *Waiting for you* counts one less. The invoice is audited as the agent's, for Mari, approved by Peeter |
| RV41 | R1 | He double-clicks *Approve* | The button is disabled at the first click and says T25. One approval is sent |
| RV42 | R1 open; the customer's payment terms changed since, and so the due date | *Approve* | Nothing is sent. The new effect is shown with T26 and under it one row: *Due date*, before, now. The focus is on T26. *Approve* again sends it, with the same command id |
| RV43 | R1 open; another invoice took the previewed number | *Approve* | It is approved; the invoice has the next number, and the payment reference made from that (RVA45) |
| RV44 | R1; the period was closed since | The card is opened; or *Approve* is pressed on a card opened before | T27 and the server's errors with their next steps; *Approve* is gone, *Reject* works, *Try again* simulates again. R1 waits |
| RV45 | The follow-ups or the policy facts changed | The card is opened | T27 with `approval.follow-ups-changed` or `approval.facts-changed` and its next step |
| RV46 | R1 open for Peeter and Anne | Anne approves, then Peeter presses *Approve*; the same with Anne rejecting | His simulation is refused `approval.not-pending`, and the card reads the request again: T28 with Anne's name, or T29 with her name and reason, and not T27; no actions; T30. The invoice exists once, or not at all |
| RV47 | R1; the right is taken away while the card is open | *Approve* | The server's 403 text; nothing is approved |
| RV48 | R1 open with the number SI-1 in its effect, also in the description of the journal entry and of a line and in the `args` of a warning, and another document SI-10 named in a text; another invoice took SI-1. The same with the number 1200, and an entry on account 1200 | *Approve* | It is approved: only the drawn number differs. SI-10 and account 1200 were compared as they are |
| RV49 | As RV48, and the entry's account 1200 is another account now; or the text names SI-11 | *Approve* | Nothing is sent; T26 with that field, before and now |

### No answer (A2)

| Id | Given | When | Then |
| --- | --- | --- | --- |
| RV50 | The approval commits but its answer is lost | *Approve* | T32 while the request is read again; it is approved by this person, so as RV40, without the link *Open* |
| RV51 | The approval never arrived | *Approve* | T33; *Approve* works and sends the same command id |
| RV52 | It arrives late, before or after the person pressed *Approve* again | — | The simulation is answered with `duplicate` true or `approval.not-pending`, and the card reads the request: as RV50. If it arrives between that simulation and the approval, the server answers with the stored result: as RV40. The invoice exists once |
| RV53 | Nothing can be read either | *Approve* | T34 and *Try again*, which reads the request. *Approve* and *Reject* are disabled until it is read |
| RV54 | A 5xx answer | *Approve* or *Reject* | As no answer |
| RV55 | The token has expired | *Approve* | Sign-in, then back to the card, which shows where the request stands. Nothing is sent again by itself |

### Rejecting (A2)

| Id | Given | When | Then |
| --- | --- | --- | --- |
| RV60 | R1 | *Reject* | The question T35 opens under the actions with five reasons, none chosen, a note, *Reject request* and *Cancel*. The focus is on the question |
| RV61 | RV60 | *Reject request* with no reason; *Another reason* with no note; a note over 500 characters | T36 at the reasons; the server's texts at the note (`approval.note-required`, `approval.note-too-long`), and the note is kept. The focus moves there; nothing is rejected |
| RV62 | RV60 | *It was already done*, note "See SI-7", *Reject request* | `approval.reject` with `duplicate` and the note. The queue opens with T37; nothing was posted. The agent's retry is refused `approval.rejected` |
| RV63 | RV30 | Mari presses *Withdraw*, chooses *It is not needed* and confirms | The same command. The buttons say *Withdraw* and *Withdraw request*; the queue opens with T38 |
| RV64 | RV60 | *Cancel*, or Escape | The question closes, nothing is sent, the focus is on *Reject* |
| RV65 | The rejection's answer is lost; somebody else answered first | *Reject request* | As RV50 to RV54, with T39 in place of T33; as RV46 |
| RV66 | A card opened after the answer | Its address is opened | T28 or T29, the request, no effect, no actions |

### Focus, screen reader, small screen (A3)

| Id | Given | When | Then |
| --- | --- | --- | --- |
| RV70 | Three requests wait | The middle one is answered | The queue has the focus on the next older request's link; after the oldest, on the first request's; with none left, on the page's heading. The outcome is read out (`role="status"`) |
| RV71 | — | The card is opened by keyboard | The focus is on its heading. Tab goes through links and buttons in reading order; everything can be done with Tab, Enter and Space; the focus is visible |
| RV72 | — | A screen reader reads the card | One level-1 heading; each part is a region named by its level-2 heading; the effect has `aria-busy` while it loads and then T13 is read out; a refusal is an alert; the reasons are a radio group named by T35; the actor's kind is in words, not only in colour |
| RV73 | 320 px wide, English and Estonian, and at 200% zoom | The queue, the card and the rejection are used | The page does not scroll sideways, only the journal table inside its own frame; no text is cut; buttons are full width, and at least 24 px high |
| RV74 | The mock API | Playwright | RV11 with RV40 and RV62 from the queue to the queue, in both languages |

### Property (A2)

- **RV-P1.** For random orders of approve, reject, lost answers, late answers, repeats and a second person: the stored
  commands commit at most once, and never after a rejection. When the server can be read, the card says what the server's
  state is.

## Increment B: what changes

| Id | Given | When | Then |
| --- | --- | --- | --- |
| RV80 | An agent asks to change a customer's address | The card is opened | A table for the record with *Field*, *Now* and *After*; only fields that change; an empty value reads T40. A new record reads T41 and has no *Now* |
| RV81 | The record's history cannot be read | The card is opened | The new values and T42. *Approve* works, since the effect is complete |
| RV82 | R1 | The card is opened | Under T3, the rule as saved in the policy version that held the request: who it is for, which command, and its condition as written, in fixed-width type |
| RV83 | That version cannot be read | The card is opened | T3 alone |
| RV84 | Sources: a customer, a bank entry, a file, and a kind the app does not know | The card is opened | The customer and the bank entry link to their records; the others are text (RVA49, built before B). An unvouched source stands under T8; a vouched one under *Sources* / *Allikad* |
| RV85 | A request whose fields hold text from outside (`[UntrustedText]`) | A person opens it; an agent reads it | Each such value is marked T43. The read names their paths in `outsideText` for a person; for an agent they are null and in `redacted` |

`GET /approvals/{approvalId}` gains `policy.ruleText` (`actorKind`, `actorId`, `command`, `condition`; null when unknown) and
`outsideText`.

## Increment C: requests in requests, and pictures

| Id | Given | When | Then |
| --- | --- | --- | --- |
| RV90 | Peeter's plan approves R1 and creates a customer; it waits as R2 | Anne opens R2 | In that step: the inner card's parts 2 to 5, in place of the link alone (RV21). T44 and the effects are as in A2 |
| RV91 | R2 inside R3, and R3 inside R4 | R4 is opened | One level is shown open; each deeper one is a link with its title. T44 says 3, as counted in RV21 |
| RV92 | R1 was answered meanwhile | R2 is opened | The server's `approval.not-pending` is about R1; the card reads R2, which still waits, so T27 with the server's text. R2 can only be rejected |
| RV93 | Anne, or anyone the rules of #921 name, may not run something inside | R2 is opened | The server's refusal as it is: the command and the right, and nothing of who lacks it. No *Approve* |
| RV94 | Mari asked for R1 | She opens R2 | T55. No *Approve*; *Reject*, not *Withdraw*, since R2 is not hers |
| RV95 (built with A2, RVA47) | A waiting `documents.set-company-logo` | A person who may upload logos opens the card; one who may not | The picture with #920's alt text, or #920's text when it cannot be shown; T45 |

`steps[]` gains `approvalId` for an `approval.approve`. The web app reads the inner request with the same route.

## Increment D: faster work

| Id | Given | When | Then |
| --- | --- | --- | --- |
| RV100 | RV33 | *Sign in again* | The token service asks for a fresh sign-in (`prompt=login`) and returns to the card, which simulates again. Nothing is approved by itself. A cancelled sign-in returns to the card as it was |
| RV101 | The focus is on the card | *A*; *R*; *J*; *K* | As *Approve*; as *Reject*; the next and the previous request of the queue. The buttons name their keys. In a field, with Ctrl, Alt or Cmd, or with a held key: nothing |
| RV102 | The first or the last request | *K* or *J* | T46 is read out; the card stays |
| RV103 | A card left open; the request was answered elsewhere | The window gets the focus | The card reads the request again and shows T28 or T29. A half-written rejection keeps its note until the person leaves |
| RV104 | 130 requests wait | The queue is opened | The first 100 and *Show more*; what the server sends is never silently cut |
| RV105 | Mari's own requests are in the queue | She opens it | They have the tag T47 |

`GET /queue` items gain `own`, worked out from the approvals of the page when it is read; nothing new is stored. *Sign in
again* takes the place of T23.

## Increment E: notices

| Id | Given | When | Then |
| --- | --- | --- | --- |
| RV110 | An agent's command ran with notice | A person opens the notice | Who ran it, for whom, when, under which rule, each command by its label with a link to the activity log for that command and day; T48; *Dismiss* |
| RV111 | RV110 | *Dismiss* | `notice.dismiss`; back in the queue, focus as RV70. Dismissed meanwhile by somebody else: the same, without an error |
| RV112 | An agent | Reads it with `get_notice`; calls `notice_dismiss` | The notice; `notice.person-required` |

## Increments F and G: routine requests

| Id | Given | When | Then |
| --- | --- | --- | --- |
| RV120 | — | `policy.update` with `routine` true on `approval-required`; on another level | Saved; refused `policy.routine-needs-approval` on `rules[i].routine` |
| RV121 | Two equally specific rules hold a command, one routine | It is asked for | Not routine |
| RV122 | A plan with one routine and one other command; a consequence class; an `approval.approve` inside; a command that needs a recent sign-in; a request stored before F | Each is asked for or read | `routine` false |
| RV123 | A routine and another request | `approval.approve` with `routineOnly` on each, executed and simulated | It runs; refused `approval.not-routine` (field `approvalId`, rule `routine-only`), still waiting |
| RV124 | Both kinds in the queue | It is opened | Two lists: *Needs your attention* / *Vajab tähelepanu*, and *Routine* / *Tavapärased*. Only the second has checkboxes, and none on one's own |
| RV125 | Three chosen | *Review selected* | Each is simulated. A table with title, asker, document total and warnings; T49 for one that cannot be approved, which is left out. Nothing is sent yet |
| RV126 | RV125 | *Approve {count}* | One `approval.approve` with `routineOnly` each, in the order shown; T50 at the end, and each that failed with its reason |
| RV127 | The effect of one differs from what was shown; the answer to one is lost | RV126 | That one is not sent and says T26. The lost one is read again (decision 16) before the next is sent; if it cannot be read, the rest are not sent and T51 is shown |
| RV128 | 51 chosen | — | The 51st cannot be chosen; T52 |

**Property RV-P2.** For random policies and requests, an approval with `routineOnly` never runs a command that a rule not
marked routine, or a consequence class, held.

## Increment H: edit before approving

| Id | Given | When | Then |
| --- | --- | --- | --- |
| RV130 | R1 | Peeter presses *Edit* | The command's form with the stored values, simulated as he leaves a field; T53. The fields he changed are marked |
| RV131 | RV130 | He lowers the amount and sends it | One plan: R1 is rejected as `replaced`, and the invoice is posted as Peeter's own, with a new command id. The agent's retry is refused `approval.rejected` |
| RV132 | A rule also holds people's invoices | RV131 | The plan waits as a new request; T54. R1 still waits. If the new one is approved, R1 is rejected as `replaced`; if R1 is approved first, the new one can only be rejected |
| RV133 | R1 was answered meanwhile; the edited command is refused | RV131 | T28 or T29; the errors at their fields. Nothing is written |
| RV134 | A request with several commands; one whose command the person may not run, or that no form offers | The card is opened | No *Edit* |
| RV135 | — | `approval.reject` with `replaced`, sent alone | Refused `approval.replacement-missing` (field `reason`), executed and simulated: the plan must hold another command after it. Checked on the plan, before any handler runs |

## Texts

Names in braces are filled in. Existing texts are used where they exist: *Approve* / *Kinnita*, *Reject* / *Lükka tagasi*,
*Try again* / *Proovi uuesti*, *Details* / *Andmed*, *Warnings* / *Hoiatused*, and the server's own error texts.

| # | en | et |
| --- | --- | --- |
| T1 | Waiting for approval | Ootab kinnitamist |
| T2 | Asked by {who}, {time} | Taotles {who}, {time} |
| T3 | The policy rule “{rule}” asks for a person's approval. | Poliitika reegel „{rule}” nõuab inimese kinnitust. |
| T4 | A change like this needs a person's approval when it does not come from a person. | Selline muudatus vajab inimese kinnitust, kui see ei tule inimeselt. |
| T5 | It needs a person because of “{command}”, which runs along with it. | See vajab inimest, sest koos sellega käivitub „{command}”. |
| T6 | Written by the one who asked. The system has not checked it. | Selle kirjutas taotleja. Süsteem ei ole seda kontrollinud. |
| T7 | No reason was given. | Põhjust ei antud. |
| T8 | Sources named by the one who asked | Taotleja nimetatud allikad |
| T9 | Worked out at {time} from the books as they are now. | Arvutatud kell {time} praeguse seisu järgi. |
| T10 | Nothing is posted to the ledger. | Pearaamatusse ei kanta midagi. |
| T11 | Added automatically | Lisandub automaatselt |
| T12 | Document numbers may differ: they are given when you approve. | Dokumendinumbrid võivad erineda: need antakse kinnitamisel. |
| T13 | Commands: {steps}. Journal entries: {entries}. | Käske: {steps}. Kandeid: {entries}. |
| T14 | Show all ({count}) | Näita kõiki ({count}) |
| T15 | You do not have permission to see the content of this command. | Sul pole õigust selle käsu sisu näha. |
| T16 | Open the request it approves | Ava taotlus, mille see kinnitab |
| T17 | Working out what happens… | Arvutan, mis juhtub… |
| T18 | What happens could not be worked out, so you cannot approve yet. | Mõju ei õnnestunud arvutada, seega ei saa veel kinnitada. |
| T19 | There is no such request in this company. | Selles ettevõttes sellist taotlust pole. |
| T20 | This is your own request, or your agent's. Another person has to approve it, and sees here what happens. | See on sinu enda või sinu agendi taotlus. Selle peab kinnitama teine inimene; tema näeb siin, mis juhtub. |
| T21 | You can reject the request, but not approve it. | Saad taotluse tagasi lükata, aga mitte kinnitada. |
| T22 | You can read this request but not answer it. Ask an administrator of this company for permission to approve. | Saad seda taotlust lugeda, aga mitte sellele vastata. Küsi kinnitamise õigust selle ettevõtte administraatorilt. |
| T23 | Sign out, sign in again and open the request within 15 minutes. | Logi välja, logi uuesti sisse ja ava taotlus 15 minuti jooksul. |
| T24 | Approved: {title}. | Kinnitatud: {title}. |
| T25 | Approving… | Kinnitan… |
| T26 | What happens has changed since you looked. Nothing was approved. Check it and approve again. | Mõju on pärast vaatamist muutunud. Midagi ei kinnitatud. Vaata üle ja kinnita uuesti. |
| T27 | This request cannot be carried out now. | Seda taotlust ei saa praegu täita. |
| T28 | {name} has approved this request. | {name} on selle taotluse kinnitanud. |
| T29 | {name} has rejected this request: {reason}. | {name} on selle taotluse tagasi lükanud: {reason}. |
| T30 | Back to the queue | Tagasi töölauale |
| T31 | Notice | Teade |
| T32 | No answer came. Checking what happened… | Vastust ei tulnud. Kontrollin, mis juhtus… |
| T33 | The request still waits: your approval has not gone through yet. You can approve again; it is never carried out twice. | Taotlus ootab endiselt: sinu kinnitus ei ole veel jõustunud. Võid uuesti kinnitada; kaks korda seda ei täideta. |
| T34 | There is no connection, so we do not know yet whether your answer went through. | Ühendust pole, seega me ei tea veel, kas sinu vastus jõudis kohale. |
| T35 | Why do you reject it? | Miks sa selle tagasi lükkad? |
| T36 | Choose a reason. | Vali põhjus. |
| T37 | Rejected: {title}. Nothing was changed. | Tagasi lükatud: {title}. Midagi ei muudetud. |
| T38 | Withdrawn: {title}. Nothing was changed. | Tagasi võetud: {title}. Midagi ei muudetud. |
| T39 | The request still waits: your answer has not gone through yet. You can send it again. | Taotlus ootab endiselt: sinu vastus ei ole veel jõustunud. Võid selle uuesti saata. |
| T40 | (empty) | (tühi) |
| T41 | New: {record} | Uus: {record} |
| T42 | The values before the change could not be read. | Muudatuse-eelseid väärtusi ei õnnestunud lugeda. |
| T43 | From outside the company | Väljastpoolt ettevõtet |
| T44 | Requests you approve with this one: {count}. | Taotlusi, mille sellega kinnitad: {count}. |
| T45 | You do not have permission to see this picture. | Sul pole õigust seda pilti näha. |
| T46 | There are no more requests in this direction. | Selles suunas rohkem taotlusi pole. |
| T47 | Your request | Sinu taotlus |
| T48 | This has already been done. | See on juba tehtud. |
| T49 | Cannot be approved now | Praegu ei saa kinnitada |
| T50 | Approved: {done}. Not approved: {failed}. | Kinnitatud: {done}. Kinnitamata: {failed}. |
| T51 | There is no connection. The rest were not sent. | Ühendust pole. Ülejäänuid ei saadetud. |
| T52 | You can choose up to 50 at a time. | Korraga saab valida kuni 50. |
| T53 | You are changing the request. It will be sent in your name, and the original is rejected. | Sa muudad taotlust. See saadetakse sinu nimel ja algne taotlus lükatakse tagasi. |
| T54 | Your version waits for another person. Until then the original waits too. | Sinu variant ootab teist inimest. Seni ootab ka algne taotlus. |
| T55 | This request approves one of your own, or your agent's. Another person has to approve it. | See taotlus kinnitab sinu enda või sinu agendi taotluse. Selle peab kinnitama teine inimene. |
| T56 | This comes from the module “{module}”. Its name and the names of its fields are the module's own. | See tuleb moodulist „{module}”. Nimetus ja väljade nimed on mooduli enda antud. |
| T57 | Comes from another request that this one approves | Tuleb teisest taotlusest, mille see taotlus kinnitab |
| T58 | Left empty. A value that is there now may be cleared: {fields} | Tühjaks jäetud. Praegune väärtus võib kustuda: {fields} |
| T59 | Closing entry | Sulgemiskanne |
| T60 | Document numbers and their payment references may differ: they are given when you approve. | Dokumendinumbrid ja nende viitenumbrid võivad erineda: need antakse kinnitamisel. |
| T61 | Left empty: {fields} | Tühjaks jäetud: {fields} |

| Where | en | et |
| --- | --- | --- |
| Headings | Why a person is needed · Reason and sources · What was asked · What happens if you approve | Miks on vaja inimest · Põhjus ja allikad · Mida taotleti · Mis juhtub, kui kinnitad |
| Buttons | Withdraw · Reject request · Withdraw request · Cancel · Sign in again · Edit · Dismiss · Review selected · Approve {count} | Võta tagasi · Lükka taotlus tagasi · Võta taotlus tagasi · Loobu · Logi uuesti sisse · Muuda · Sulge teade · Vaata valitud üle · Kinnita {count} |
| T35 for one's own | Why do you withdraw it? | Miks sa selle tagasi võtad? |
| Table under T26 (A2) | Field · Before · Now | Väli · Enne · Praegu |
| Table (B) | Field · Now · After | Väli · Praegu · Pärast |
| `incorrect` | It is wrong | See on vale |
| `duplicate` | It was already done | See on juba tehtud |
| `not-needed` | It is not needed | Seda pole vaja |
| `suspicious` | It looks suspicious | See tundub kahtlane |
| `other` | Another reason | Muu põhjus |
| `replaced` (H) | Replaced by an edited version | Asendatud muudetud variandiga |

New error codes, each with its next step:

| Code | en | et |
| --- | --- | --- |
| `policy.routine-needs-approval` (F) | Only a rule that asks for approval can be routine. *Change the level, or clear the mark.* | Tavapärane saab olla ainult reegel, mis nõuab kinnitamist. *Muuda taset või eemalda märge.* |
| `approval.not-routine` (F) | This request is not routine. *Open it and approve it by itself.* | See taotlus ei ole tavapärane. *Ava see ja kinnita eraldi.* |
| `approval.replacement-missing` (H) | A replaced request needs the command that replaces it. *Send both in one plan.* | Asendatud taotluse juurde kuulub seda asendav käsk. *Saada mõlemad ühes plaanis.* |

The Estonian texts say *kinnitama* and never *heaks kiitma* (#887).

## The same for people, REST and agents

| Action | Web | REST | MCP |
| --- | --- | --- | --- |
| List and read | Queue, card | `GET /queue`, `GET /approvals/{approvalId}` | `get_queue`, `get_approval`, redacted |
| See the effect | Card | Simulate `approval.approve`, a person only | The same, with a person's own token |
| Approve, reject | Card | The two commands, a person only | The same tools as today, with a person's own token; never an agent's |
| Take back an own request | Card | `approval.reject`, a person only | The same, with a person's own token |
| Several at once, edit | G, H | One command each with `routineOnly`; a plan | The same, with a person's own token |

## Changes to other specs

- policy-engine decision 13: queue items gain `kind` and `labels`, later `own` and `routine`. Its *Not in this
  increment* points here for bulk approval and editing.
- mcp-parity MP1: the tool list gains `get_approval` (A1) and `get_notice` (E).
- Approved tests that pin the tool list and the read routes change with A1; those that pin the status text of a notice
  (*Snoozed* today) with A2.
- `docs/system/components/`: `Contracts.md` with A1; `Web.md` with A2; `Kernel.Abstractions.md` and `Kernel.md` with F and H.

## Errata to A1

*Decided by the orchestrator, 22 Dec 2026*, while the tests and the code were written.

- **RVA1.** `get_approval` stands after `search` and before `describe_read` in the tool list, and `GET /approvals/{approvalId}`
  last in `ReadRoutes.All`. Its input is `approvalId`.
- **RVA2.** `redacted` of a step or a command that runs along holds the paths within its own `input` (`text`,
  `lines[].description`), null when nothing is hidden. What is hidden outside the inputs (`reason`, `sources[].label`) is
  named in the answer's own `redacted`, as in every read (agent-redaction decision 10). A withheld input has no paths.
- **RVA3.** A person's own token over MCP, and an agent over REST, get the redacted answer: only a person on REST sees text
  from outside (agent-redaction decision 1). `own` does not change that.
- **RVA4.** Whose input is withheld is decided by the one rule of identity I61, which also decides who reads the request's
  history: a command about access or personal data, or one that carries such a command (a `schedule.create` or
  `schedule.update` with such a step), needs the scope `identity.admin` in the reader's token. A command whose contents no
  longer read is withheld too. A role taken away counts from the next token. The rest of such a request is for every person
  who may read it: its reason, its sources and the note of a rejection, as in the activity log
  (provenance-and-activity-log PV71). An agent gets of them what it gets of any other request.
- **RVA5.** The labels of the reasons are labelled options of the field `reason` of `approval.reject` (`{ value, label }`), as
  other fields with labelled options have them.
- **RVA6.** An item of the queue that names no kind is a `problem`, with `labels` null.
- **RVA7.** A command without a label in a language has its contract name there in `labels`, as the English title in the
  queue has. The labels of a partner module's command are those of its manifest, in the title too.
- **RVA8.** A reader that gets the redacted answer (RVA3) gets no input of a stored command that no installed .NET module
  registers: nobody can say which of its texts came from outside (agent-redaction decision 6), and a partner module's
  manifest cannot say it yet. Nor of one that does not read as its command's type, because another version of the command
  stored it, say. The command then has `withheld` true. `withheldReason` says why an input is withheld, so that an agent can
  tell its person: `outside-text-unknown` here, `not-permitted` by RVA4 (also when both apply), and null when it is not
  withheld.
- **RVA9.** The `input` of a partner module's command is its payload, the form its contract describes, not the envelope the
  kernel stores it in; the envelope names its command, so that also holds for a module that is gone. Anything else is shown
  as it was stored. `command` stays the contract name, and `partnerModule` names the module that brought it: null for the
  product's own commands, and for a module that is gone. The label and the names of the fields are the module's own, and
  the card says so.
- **RVA10.** `commandId` is null when the input is withheld as `not-permitted`, and when what was stored has none. The id of
  an `email` source recorded before such ids were hashed is shown as its hash, to a person too (agent-redaction decision 8).
- **RVA11** (*#960*). The rule for the inputs of a request also holds where a saved schedule is read: its record, its history
  and command results (agent-redaction decision 6, AR49). In the history of a request, as in a schedule's, a redacted reader
  gets the change of the field `steps` when none of its commands has something to hide.

## Errata to A2

*Decided by the orchestrator, 22 Dec 2026*, while the tests and the code were written.

- **RVA20.** The approval's own step (the first of the answer, with the card's command id) is not shown in the effect, not
  marked T11 and not counted in T13. {steps} counts every other step, those that run along included.
- **RVA21.** A number that a step drew is replaced in every step of the answer, since a later step can name it. In a text, a
  date (`2026-12-22`) and an amount (`1200.00`) stay as they are, also when they hold the number. A member whose name says
  that it holds an account stays too when it ends in `No` (`accountNo`, `bankAccountNo`).
- **RVA22.** A row under T26 is a value where both sides have one. Something added or gone is one row wherever it stands in
  its list, and does not make the rows after it differ.
- **RVA23.** Each part of the card is a region named by its level-2 heading from A2 on (RV72 checks it in a browser).
- **RVA24.** The queue names no person an agent acts for, so *From* (RV10) shows the person the agent is registered for, as
  `GET /principals/{id}` answers.
- **RVA25.** When the last simulation before the approval gets no answer, nothing was sent: T18 or T34 is shown.
- **RVA26.** The number is also replaced in a journal entry's own description and in the `args` of a warning or an error, by
  the same rule for whole tokens (RV48).
- **RVA27.** Where the contracts have only an English label for a member of an event or a record, the card takes in Estonian
  what the commands call a field of the same name that says the same, when they agree (RVA40); else the English label.
- **RVA28.** The UI metadata marks the commands and events of a partner module with `"partner": true`. The card says T56 with
  the contract name, once under such a command in *What was asked* and once for each module under a step of the effect that
  runs its command or writes its events. A module's labels name nothing of the product's, nor the product's anything of a
  module's.
- **RVA29.** Among the fields of a command its own `commandId` is not shown, nor the `approvalId` that T16 links to. A
  null reads T40 in the effect, and in a member that the contract does not know. RVA38 and RVA39 say what a command
  leaves empty.
- **RVA30.** The limits of decision 9 hold for each list: 20 commands in *What was asked* and 20 steps in the effect, 20 events
  and records of a step, 50 journal lines of a step, 50 rows of another table of lines and under T26, and 20 values of a
  plain list or sources. The totals of an entry are those of all its lines.
- **RVA31.** Rows under T26 that read the same are one row: a due date is in the event, in the document and in its open item.
- **RVA32.** An event or a record whose content the server withholds in the effect has T15, as a withheld command has.
- **RVA33.** The note of a rejection stands under T29, as text like the asker's words (decision 8).
- **RVA34.** When the request itself cannot be read, the page says *Could not load the request.* / *Taotlust ei õnnestunud
  laadida.*, with *Try again* and T30.
- **RVA35.** The times in the queue are in the company's time zone, as on the card. They were in the browser's.
- **RVA36.** A step that runs because the request approves another one has T57 in place of T11: a person asked for it, in that
  request. It holds for that request's commands and for what they add. A step is known by its place: after the command that
  approves the other request, up to the next command of this one. Which request it is and a link to it come with increment C.
- **RVA37.** The UI metadata names in `messages.commands`, in every language, each internal command that a person can approve
  (`ApproverOperation`, [invoice-logo-and-address](invoice-logo-and-address.md) erratum E2 of part B) and the operation that is the right
  to it. No client can send them, so `commands` does not list them, but a card, a text or an error can name them.
- **RVA38.** Every value that a command leaves empty is told. A null in a member that can be cleared (`nullClears`)
  reads T40 in its place. All other members that are null are named by their labels in one line under the fields of the
  command (T58), those inside an object of it too: *Address · City*. A member that the contract knows and that may be
  null counts as null when the stored input does not have it; one that can be cleared keeps its value then, and is not
  named. The same holds for a partner module's command. The arguments of a scheduled step are a command of their own,
  with a line of their own. The version that a command of the product expects its record to have, a member named exactly
  `expectedVersion`, is no value of the record: it is not named when it is empty, and shown when it has a value.
- **RVA39.** A table of lines has a column for every member that one of its rows has, and in a command also for those
  that may be null. A cell without a value reads T40.
- **RVA40.** Two labels say the same when their English words are the same, but for capitals, full stops and the word
  *id*. Then the Estonian label of the field is taken for a member of an event or a record, if there is one word for it: an
  English word can be two things, as *Rate* is a tax rate and an exchange rate. What the commands of the same module say
  counts first, and the others only when none of its commands has such a field. When they use two words, the member keeps
  its English label.
- **RVA41.** The characters of decision 8 are all that Unicode gives the property `Default_Ignorable_Code_Point` or
  `Bidi_Control`. The names of people, agents and modules show them as their codes too, wherever the app names who did
  something.
- **RVA42.** Under the text of a journal line stands what else the line has: the global dimensions by their numbers, the
  id of its set of dimensions, the tax date, the amount and the currency of the transaction, and the ledger; nothing is
  said of what is empty. An entry that closes a year is marked T59. A row under T26 for a line or an entry says the
  same.
- **RVA43.** An effect that has changed (T26) can be approved one second after it is shown. A second press before that
  was meant for the effect before it.
- **RVA44.** When a request turns out to be approved and no answer told the app so, because it was lost or another
  person approved the request, the app reads again what that changed, as after an answer: the companies when one was
  archived or taken out of the archive, and the contracts when a feature or the release ring was changed. After another
  person's answer the app stays in its company, also when that is archived now. When an answer is refused because the
  company was archived since the card was opened, the card reads the request again too (decision 16): T28 or T29, or
  that the company is archived. When it cannot read the request after such a refusal, somebody who sees no effect (one's
  own request, or no right to approve) reads T34 with *Try again*.
- **RVA45.** The payment reference of an open item (`paymentReference` in `payments.item-opened`) is made from the number of
  its document by the company's scheme of references. It is not compared when that number is one that a step drew and is
  another one now; the card says so beforehand, with T60 in place of T12. With the same number it is compared, and whether
  there is a reference is always compared. Nothing else is left out: a reference that a person typed is another field
  (`reference`), compared like any other.
- **RVA46.** In the key of a stream or a record a number is found as it is written there. A key has no slash, so 2026/7 is
  `2026%2F7` in it. A part of a key without such a number is compared as it is written.
- **RVA47.** The picture of a waiting logo (RV95) is on the card from A2 on, since #920 is built. It stands under the name of
  the command that sets the logo, and before its fields; when a request sets it more than once, at the last of them, whose
  picture the route of #920 gives. Until the picture is there the card says that it is loading. A request that was answered
  shows none, and no T45, as the route gives none then.
- **RVA48** (#1055). A record without a title is named by its key as it is written there. Only a number that the approval draws
  is shown as itself (2026/7, not `2026%2F7`): documents, bank accounts and lots are escaped in their keys, but items,
  locations, projects, accounts and addresses are not, so any other `%2F` may be what somebody typed.
- **RVA49.** A source whose kind is a kind of record with a page is shown by the record's name with a link to it, when the
  reader may read the record. What the asker calls it stands after the name when it says something that the name does not:
  the name is the system's, the other words are nobody's but the asker's. A record that cannot be read, and a source of any
  other kind, is shown by what the asker calls it, else by its id, as text.
- **RVA50.** What a command of the product leaves empty is named under T61 when there is no value yet that it could clear: it
  makes something new and names no record that is being worked on. It makes something new when its name says that it creates
  or posts something (`customer.create`, `sales.post-invoice`), when it records a payment, or when it draws the id of what it
  makes (`x-new-id`), and it does not expect a version. An invitation (`identity.invite-person`) does not: it takes the place of
  the one that waits for the same e-mail. Any record that a field of the stored command names is one that is
  being worked on, such as a draft, an order or a bank entry, but for those that a new record only names: customer, vendor,
  contact, person, project, resource and its role, item, location, calendar, sales stage, country, bank account, currency, tax category,
  account and posting group. So is a version, an id whose kind the contract does not say, and a field that the contract does
  not know. What its lines name does not count: they are part of what is new. All other commands, those of a partner module and
  those that the catalogue does not know have T58. An approver is told once too often rather than once too little.

## Known limits

- The names of the global dimensions and what a set of dimensions holds are not on the card: no read gives them (RVA42).
  Nor is the `kind` of an entry, a code for Explain (ADR 0044).
- Decision 14: a change in the instant between the last simulation and the commit is not shown to the person. The server
  still decides on the state at the commit.
- A payment reference is also made by the company's scheme of references. When somebody changes the scheme while the card is
  open and the document's number is another one too, the card does not say that the reference is made another way (RVA45).
- Whoever loses the role with `identity.admin` keeps reading withheld inputs until their token is renewed (RVA4), as for the
  history of identity records.
- A person held only in a waiting or rejected request cannot be erased yet (#354).
- Titles of problems from schedules, e-mail and contract billing stay in English in the queue.

## Questions for Villem

None of them blocks an increment before the one it names. Until he answers, 1 stays as it is today, and for 2 and 3 the
recommendation is built.

1. **May a person's own token approve and reject over MCP?** Today it may; an agent's token may not. *Reason to ask:* over
   MCP a language model stands between the person and the server. It can choose to approve without the person having
   read the request, and the audit then names the person. Untrusted text is already kept from every MCP caller for this
   reason (agent-redaction decision 1). *Recommendation:* refuse both commands over MCP for every token, and keep reading
   there. It would be an exception to the rule that REST and MCP can do what the web app can. Until he answers, today's
   behaviour stays.
2. **Who may read a waiting request?** *Recommendation:* everybody who may read the company's books, as for the queue and
   the history today. The alternative is only those who could run its commands; then a colleague cannot see what is stuck
   and whom to ask. It can be narrowed later in one place.
3. **May requests that post to the ledger be called routine** (before F)? *Recommendation:* yes, by a rule with an amount
   in its condition, written by an administrator who has just signed in. Never a bank account, price, address, VAT number
   or payment term that a consequence class held.
