# Invoice line person names: name, role or nothing on time-and-expense invoices (#508)

**Goal.** Today `project.invoice-time-and-expenses` writes each time line as `"{date} {resource name}: {description}"`
(`src/NewDay.Modules.Projects/BillingHandlers.cs` line 94). The employee's name is therefore stored in plaintext in
`project.billing-requested`, in `sales.invoice-posted` and in the credit memos that copy its lines, although every
other copy of the person's name is sealed (`pd1:`, ADR 0024). This spec lets the company choose what a time line
says about the person:
- the person's **name**;
- the person's **role**, the default;
- **nothing**.

The project can override the company's choice. The billing request no longer carries any text about the person, only
the resource id. The line text is composed when the invoice is built. A name that reaches an issued invoice, or the
e-invoice sent for it, is sealed with the person's document key, like the customer's name on the same invoice.

**Status.** Draft by the spec agent, 5 Dec 2026, for #508. Revised the same day after the spec review of PR #559
(majors M1–M6 and minors 1–12), and again after the re-check (majors N1–N3 and minors 1–7), with the orchestrator's
rulings. Agents build from it; Villem reviews afterwards.

**Issue.** #508. Villem decided on 5 Dec 2026 (issue comment):
- a per-company setting with a per-project override, values `name` / `role` / `none`, default **role**;
- the billing request stores only the resource id, and the line text is resolved when the invoice is built.

This spec touches:
- the kernel's plan runner (M1);
- `docs/specs/slice-3/services.md` (J32 and the billing line texts);
- `docs/specs/demo-data.md` (DD52 restored, 3.2 roles, modules to `@2`);
- `docs/specs/slice-4/personal-data.md` (new sealed members in Sales and EInvoicing);
- `docs/specs/slice-3/e-invoicing.md` and `docs/specs/documents-as-posted.md`;
- CRM quotes, Contracts billing and Orders invoicing (M6).

All of these are amended in *Changes to other specs*. Applies ADR 0041 and `docs/specs/rule-bindings.md`.

**Design doc.** *Tab 1*, *Personal data*: "Personal data in events and evidence (names, emails, documents) is
encrypted with a key per person", and "Accounting source documents are kept for seven years". *Services*: "project
billing (time and materials, fixed price, milestones)". The design doc does not describe invoice line texts. Nothing
here changes a design-doc decision.

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command or read · **Then** events,
record versions, rows or a typed error (`code`, field). Every command scenario is also simulated: the simulation
returns exactly what execute writes and writes nothing (design rule 3).

## Decisions

These are the orchestrator's decisions under Villem's delegation (5 Nov), except where marked **[Villem]**. Each is
logged on #194 with this spec's PR. Nothing here needs escalation: no money, production or legal commitment.

1. **[Villem] Three values, default role, project override.** The enum `InvoiceLinePerson` has the values `name`,
   `role` and `none` (JSON kebab-case, like every enum). The **effective** value for a project is:
   1. the project's override, when set;
   2. otherwise the company setting, when its record exists;
   3. otherwise `role`.

   The core knows no country. A localization may not change the default; the company changes it with the command.

2. **The company setting is a new versioned setting record of Projects.**
   - Record `projects.billing-settings/{company}`, state `ProjectBillingSettingsState(InvoiceLinePerson
     PersonOnInvoiceLines, long Version)`.
   - The record is set by the new command **`project.set-billing-settings`** `(commandId, personOnInvoiceLines)`,
     which is `[RequiresReason]`. Its history is the kernel's record versions (`record.versions`), as for
     `project.set-posting-setup`.
   - **No record means `role`.** Setting `role` where no record exists saves nothing. Setting the value the record
     already holds saves nothing. Both are accepted, as rule-bindings decision 5 does.
   - It is a separate record from `projects.setup/{company}` (the WIP posting setup). That record requires both WIP
     accounts, and a company that bills by time and materials may have no WIP setup. A separate record also keeps the
     billing step's read set narrow: changing the WIP accounts does not conflict with a running invoice.
   - **(M5) The generic restore is refused.** `record.restore-version` of a `projects.billing-settings/*` record is
     refused `project.billing-settings-restore-not-supported` (field `record`, rule `billing-settings-restore-command`),
     suggesting `project.set-billing-settings`. The refusal comes from an `ICommandValidator<RestoreRecordVersion>`, the
     pattern of `company.details-restore-not-supported`. Without it, a restore would bypass the person check of
     decision 4 and the reason.

   *Why a record and not a rule binding:* the value is a company policy that the built-in rule reads as its input
   (decision 7). ADR 0041 "Rule parameters" says a rule's parameters live in the owner's settings records, and the
   binding only names who answers.

3. **The project override is a member of the project record, set by its own command.**
   - `ProjectState` gains `InvoiceLinePerson? PersonOnInvoiceLines`. Null, the value on every existing project, means
     "the company setting".
   - It is set only by the new command **`project.set-invoice-line-person`** `(commandId, projectCode,
     personOnInvoiceLines?, expectedVersion?)`, which is `[RequiresReason]`. An explicit null clears the override. Its
     history is the project's record versions.
   - `project.create` and `project.update` do not take the member. `project.update` keeps it unchanged.
   - It is a separate command, not a member of `project.update`, because of the next decision: agents create and
     change projects (demo-data 1.4), but this choice is a person's.
   - Projects have no closed or blocked status, so the override is accepted on any existing project: one past its end
     date, one whose customer is blocked, and one that is fully invoiced (IL9). It changes no posting.
   - **(M5)** `record.restore-version` of a `projects.project/*` record is refused
     `project.restore-changes-invoice-line-person` (field `record`, rule `invoice-line-person-command`), suggesting
     `project.set-invoice-line-person`. This applies when the restored state's `PersonOnInvoiceLines` differs from the
     current state's. A restore that leaves the override unchanged works as today.

4. **Both setting commands are person-only.** Showing an employee's name to a customer is a privacy decision about
   that employee. An agent may suggest it but never run it, as for `rule-binding.set` (rule-bindings decision 9).
   - An actor that is not a person is refused `project.person-only` (rule `person-only`, no field). Nothing is saved.
     The code follows the `<module>.person-only` naming that most modules use (`journal.person-only`,
     `year-end.person-only`).
   - This applies to every value, `none` included. One rule is simpler to reason about and to test than a rule that
     depends on the direction of the change.

   Scopes:
   - `project.set-billing-settings` needs **`setup.admin`**. It is added to that scope's command list next to
     `project.set-posting-setup` (`src/NewDay.Host/Identity/ScopeCatalog.cs`).
   - `project.set-invoice-line-person` needs **`project.write`**, through the existing `project.*` pattern. This is
     deliberate (minor 11): Villem's decision is a per-project override, and project managers own their projects. The
     person-only rule and the reason still apply.

5. **"Role" comes from a new company list of resource roles.** Today a resource has no role. The demo generator
   keeps one only in its own data (demo-data 3.2). Decision on the source:
   - New versioned record **`projects.resource-role/{company}:{code}`**, state `ResourceRoleState(string Code, string
     Name, long Version)`, listed through a record directory `projects.resource-role-directory/{company}` (ADR 0022).
   - Commands **`resource-role.create`** `(commandId, code, name)` and **`resource-role.update`** `(commandId, code,
     name, expectedVersion?)`.
     - Code: 1–20 characters, A–Z, 0–9, `.`, `-` or `_`, as a project code.
     - Name: required after trimming (`resource-role.name-required`), at most 100 characters
       (`resource-role.name-invalid`).
     - An update that leaves the name unchanged saves nothing.
     - Both commands need `resource.write`, whose pattern gains `resource-role.*`.
   - The resource gains **`RoleCode`** (string?):
     - on `resource.create`, optional;
     - on `resource.update`, as `Optional<string?>`: left out keeps it, and an explicit null clears it, like `UserId`.
     - On both commands the role must exist (`resource.role-not-found`, field `roleCode`).

   *Why a list and not a free-text job title on the resource:* a free text attached to one person's record is data
   about that person. It would need sealing, and then the role could not appear on the invoice in plaintext. A role is
   a company category shared by many people, such as "Arendaja" (developer), so its name is company master data and
   not personal data. The resource holds only the code, like its `CalendarCode`. A company can still type a person's
   name as a role name. That is free text, which the personal-data inventory does not cover (personal-data *Not in
   this increment*), and it is a known limit.

6. **(M4) The billing request stores ids, not texts.**
   - `project.billing-requested.lines` keeps its type `IReadOnlyList<SalesLine>`.
     - For an entry line, `description` is the **entry's own description** ("Requirements workshop"). It holds no
       date, no name and no role.
     - For a plan line, `description` is the plan line's description, as today.
     - Lines never carry `personText`.
   - The event gains **`lineRefs`** (`IReadOnlyList<ProjectBillingLineRef>?`), parallel to `lines`. Each element is
     `ProjectBillingLineRef(Guid EntryId, ProjectEntryKind Kind, DateOnly Date, Guid? ResourceId)`, and the list is in
     the same order as `lines`.
     - On a time-and-expense request it has one element per line.
     - On a billing-plan request it is empty.
   - Every `project.billing-requested` stored before this change still deserializes unchanged: `lineRefs` is absent
     (null), and its lines hold the full old text (IL40). Nothing that folds the request reads its lines:
     `InvoiceContributor` reads `net`, `entryIds` and `planLineCodes`.

7. **The line text is a decision rule: slot `projects.invoice-line-text`.** ADR 0041 defines a decision rule as "a
   choice a business could reasonably make differently". What an invoice line says about the work is such a choice.
   Today's format, the date first and then the person and the description, is one company's taste. Another company
   wants the task name, the week, or the person's initials. The rule is not statutory: no law in any country fixes
   the wording of a line description. It is not arithmetic that defines the books either: the text posts nothing.
   So the composition is a chained slot whose built-in rule is driven by the setting. A company or a partner plugin
   can replace it by binding the slot with `rule-binding.set`. The details are under *Model*.
   - **Asked:** once per entry line, time and expense alike, in line order, at invoice build (decision 8). Plan lines
     are not asked: their text is the plan line's description, typed by a person, and it names nobody.
   - **What the request carries:** the effective setting, the role's name and the resource's name (decision 10). The
     built-in rule does not read state (ADR 0041 item 1). The caller reads the setting, the resource and the role, and
     puts them in the request.
   - **The result has two texts.** `text` is plaintext and never names the person. `personText` is the line as it
     names the person, or null. Only `personText` may hold the name (decisions 9 and 10).
   - **(minor 5) No external command for the whole function is offered.** The line text is presentation only: it
     decides no amount, account, tax or number. A bound provider covers every way a company may want to word it.
     ADR 0041 item 6 is for functions whose outcome an outside system computes, such as an MRP run, matching or costing.
     Line wording is not such a function, so the item does not apply here. This spec does not claim it is met.

8. **The text is resolved at invoice build, inside the deterministic plan, from state.**
   - "Invoice build" is `BillingHandlers.Reactor`, the sync reactor that turns `project.billing-requested` into the
     `sales.post-invoice` step of the **same plan**. For each line with a line ref it:
     1. reads the effective setting (the project and `projects.billing-settings/{company}`);
     2. reads the resource record and the role record, at their current versions. A resource name that opens as
        `ErasedPersonalData.Placeholder` means the subject is erased (decision 11);
     3. asks the slot;
     4. builds the `SalesLine`.

     All of these reads, and the rule binding, enter the plan's read set. The reactor is pure: no clock, no I/O.
   - **(M1) Kernel change: rule errors thrown in a sync reactor refuse the step.**
     - Today `PlanRunner` runs sync reactors (`PlanRunner.cs` 243–245) outside the `try` that turns
       `RuleRefusedException` and `MissingProviderException` into refusals (613–621). A rule error in a reactor
       therefore escapes as an exception.
     - The runner now catches both exceptions around the reactor calls and refuses the **triggering step**, the step
       whose event the reactor reacted to. Here that is the `project.invoice-time-and-expenses` step.
     - The error is the exception's typed error: `kernel.rule-result-invalid`, `kernel.rule-provider-failed` or
       `kernel.rule-provider-missing`, or `kernel.no-provider` for a missing provider.
     - The refused step keeps the reactor's recorded reads with its own reads, so a conflict on those streams decides
       the plan again, as for any refusal.
     - The plan returns that step's refusal. No later step runs, and nothing is written (IL26, IL29, IL34).
     - Other exceptions from reactors are unchanged.
   - There is no stored request that waits for a later invoice, because the request and the invoice commit together
     or not at all. "The setting changes between the request and the build" therefore means one of four cases, and
     each has a fixed answer:
     - **a concurrent change commits first:** the plan conflicts, is decided again and uses the new value (IL30);
     - **the sales step is refused** (for example, a closed period): nothing of the plan is kept, and the next billing
       command reads the setting as it is then (IL31);
     - **a retry of the same command id after the change:** the stored result is returned, with the old text (IL32);
     - **a plan held for approval** (policy engine): approval runs the stored commands on today's state. Since #562 the
       approval also stores the decided `sales.post-invoice` follow-up. When the setting at approval time gives other
       texts, the approval is refused `approval.follow-ups-changed` and stays pending (IL35, ILE21).
   - The name and role are those **at build**, not at the entry's date. A resource renamed or given another role
     after the work shows its current name or role (IL25, Known limits).
   - Expense lines go through the slot too. Their built-in text is today's `"{date} {description}"`, whatever the
     setting (decision 1 covers time lines only). An expense never names its resource (IL19b).

9. **The posted invoice keeps the chosen text. A name is stored only when the setting is `name`, and then sealed.**
   An issued invoice is an accounting record, so its line texts are kept as issued.
   - `SalesLine` and `PostedSalesLine` gain the optional member **`personText`**, a new record **`LinePersonText`**
     `(subjectKind, subjectId, text)`.
     - Its `text` is `[PersonalData(SalesStreams.CustomerPartyKind, nameof(SubjectId), KindMember =
       nameof(SubjectKind), Document = true)]`. This is the pattern of Payments' `PartySubjects.DefaultKind`.
     - **Every value carries its own subject kind**, which Sales checks is well-formed and held (below), so the
       attribute's usual kind is never used to seal. It names an existing kind, so no new kind enters
       `PersonalDataKinds` (re-check minor 3). There is no `UsualKind` constant.
     - Projects passes its resource kind, `resource`. Sales names no module.
     - The member is `[Hidden]` in generated forms (M6). People do not type it, and Projects sets it.
   - **`role` and `none`:** `description` is the composed text and `personText` is null. No name is stored anywhere in
     the invoice or its credit memos.
   - **`name`:** `description` holds the role text (or the none text when the resource has no role), and `personText`
     holds the line with the name. The invoice record, the PDF and the e-invoice **show `personText.text` in place of
     `description`**. They show `description` when `personText` is null, or when it reads as the erasure placeholder
     `[erased]`.
   - **Checks.** Sales checks `personText` on `sales.post-invoice` and `sales.post-standalone-credit-memo`:
     - the kind is well-formed (`PersonalDataAttribute.IsValidKind`);
     - the subject id is not empty;
     - the subject is held: `PersonalDataSlots.Subjects` answers non-null for `(kind, id)` (minor 4);
     - the text is not empty after trimming.

     A failure is refused `sales.person-text-invalid` with the rule `person-kind-valid`, `person-subject-set`,
     `person-subject-known` or `person-text-set`, on `lines[i].personText.subjectKind` / `.subjectId` / `.subjectId` /
     `.text`.
   - **(M2) A credit memo of an invoice drops the person text of an erased subject.**
     - `sales.post-credit-memo` copies the invoice's `PostedSalesLine`s with their `personText`, except when that
       subject is erased, fully or partly.
     - When the subject is erased, the line is posted without `personText`. Its `description` already holds the role
       text or the none text.
     - So no credit memo step seals for an erased subject, which the kernel would refuse with
       `personal-data.subject-erased` (IL22, IL22b).
     - Dropping applies **only to lines copied from an invoice**.
   - **(re-check minor 4) A standalone credit memo is refused, not dropped.** `sales.post-standalone-credit-memo` takes
     caller-typed lines. A `personText` for an erased subject there is refused like on `sales.post-invoice`: the
     kernel's `personal-data.subject-erased` (IL22c).
   - **(N2) How erasure is detected.** Modules cannot read `PersonalDataSubjectState`. The reactor, the credit memo and
     the e-invoice builder test the opened value against `ErasedPersonalData.Placeholder`:
     - the reactor tests `ResourceState.Name`;
     - the credit memo and the e-invoice builder test `personText.Text`.

     No module reads the subject stream itself. The kernel's own read of the subject stream on every step that seals
     (personal-data decision 6) still makes a concurrent erasure conflict with the step. The step is then decided again,
     sees the placeholder and drops or falls back.
   - **(M6) Other users of `SalesLine`:**
     - CRM quotes (`sales.create-quote` and `sales.update-quote`) refuse a line with `personText`:
       `quote.person-text-not-allowed` (field `lines[i].personText`, rule `quote-no-person-text`). A quote is an offer,
       not an accounting document, so nothing justifies keeping a name with a document key.
     - Contracts billing (`contract.run-billing`, `contract.bill-period`) and Orders invoicing never set `personText`.
       Their tests assert this.
   - Journal lines do not carry line descriptions (receivable "SI-1", personal-data decision 3), so
     `personal-data.in-ledger-text` is not affected.

10. **Recommendation, adopted: the name is sealed with the resource's document key, not stored in plaintext.**
    Reasons:
    - The design doc encrypts "personal data in events and evidence (names …) … with a key per person". The kernel's
      invariant is that no table holds a person's name in plaintext (PD8, PD52, DD52). A plaintext name on an
      invoice line would be the only exception, and erasure could never reach it.
    - The customer's name on the same invoice already works this way. It is sealed with the **document** key, which
      survives an erasure while retention runs (restricted) and is shredded when retention ends (personal-data
      decisions 4 and 5). The person's name on a line is the same kind of data: part of the issued document, kept for
      the accounting retention, then gone.
    - Keeping the name out of `description` and in a separate sealed member also keeps `description` usable after the
      name is erased. The invoice then reads with the role text instead of `[erased]` (IL21).

    **(M3) The e-invoice event seals it too.**
    - `EInvoiceLine` gains `LinePersonText? PersonItemName`, sealed with the same subject and the document key (the
      same `LinePersonText` type).
    - `EInvoiceBuilder` puts the line's `description` into the plaintext `ItemName` and the line's `personText` into
      `PersonItemName`.
    - The worker writes BT-153 (item name) at send time from the display rule of decision 9: `PersonItemName.Text`
      unless null or `[erased]`, else `ItemName`.
    - So `e-invoice.send-requested` and every other stored e-invoice event hold the name only sealed (IL13c).
    - The serialized XML file is a stored render (Known limits).
    - **(N1) After an erasure.** When the line's `personText.Text` opens as the placeholder, the builder sets
      `PersonItemName` to null and sends `ItemName`, the role text. This is the credit-memo rule. An e-invoice sent or
      resent after the erasure therefore seals nothing for the erased subject (IL21b).
    - **(N3) Determinism and round trip** (amending the e-invoicing invariants):
      - **Redelivery of an attempt already written** resends the stored bytes of that attempt.
      - **A new attempt after an erasure** builds from the role text, so its bytes differ from an earlier attempt's.
        This is the one explicit exception to "the same model serializes to the same bytes", N62 and N70: the model
        itself changed.
      - **Inbound parsing never sets `PersonItemName`.** The round-trip generators leave it out, and `Parse(Serialize(m))
        = m` holds for models without it.

    *Consequence:* an invoice step that seals for the resource names the resource as a subject. A later erasure of the
    resource therefore keeps its document key until the retention of that invoice ends (`restrictedUntil`, personal-data
    decision 5), as for a customer with invoices.

    **The plaintext `text` must never name the person (minor 3).** A bound provider is trusted .NET code or, later,
    Wasm with `get`/`use`, so it could read the resource and write the name into `text`. That is why the request
    carries the resource's name (a sealed member, never stored) and the slot's check refuses a leak.
    - The check refuses when `text` contains `ResourceName` and neither `Description` nor `RoleName` contains it.
    - Where the entry's own description or the role name already contains the name, which is free text the person
      typed, the check cannot tell a leak from that text, so it lets the result pass (Known limits).
    - The comparison is `PersonalDataText.ContainsWords(text, value)`: whole words, case-insensitive and
      culture-invariant (`StringComparison.OrdinalIgnoreCase`). It is the comparison of `personal-data.in-warning` and
      `in-ledger-text`.
      - Today it is `ContainsWords` in the internal class `PersonalDataRules` (`src/NewDay.Kernel/PersonalDataKernel.cs`,
        class at line 156, method at line 246), which modules cannot reference.
      - It moves to `NewDay.Kernel.Abstractions/PersonalData.cs` as `public static class PersonalDataText`, and the
        kernel calls it from there.
      - The method itself does not test for a letter. Its callers apply the "contains a letter" filter, as the kernel's
        callers do today, and so does this check.

11. **An erased resource never stops billing.** The request carries the resource's name to the slot under every
    setting, unless the subject is erased (Known limits). When the subject is erased, fully or partly (retention
    running), `ResourceState.Name` opens as the placeholder and the reactor sends `resourceName` null. The built-in rule then falls
    back to the role text, or to the none text when there is no role. The check refuses a `personText` without a
    `resourceName`. No step therefore seals for an erased subject, which the kernel would refuse with
    `personal-data.subject-erased` (personal-data decision 6). The entries of an erased person are still billed (IL20).
    Under `role` and `none` the same test applies, and the line names no person anyway.

12. **Estonian and English texts.** The line text itself has no words of its own: the date is ISO (`yyyy-MM-dd`, as
    today), followed by the role name or person name as stored and the entry's description. The labels, option names
    and errors have `en` and `et` texts (*Labels*). A role has one name, which the company writes in the language of
    its invoices (Known limits).

13. **No migration.** Events are immutable.
    - Every `project.billing-requested`, `sales.invoice-posted`, `sales.credit-memo-posted` and e-invoice event stored
      before this change keeps its plaintext line texts, names included. Nothing is rewritten, re-sealed or upcast.
      Their `personText`, `lineRefs` and `personItemName` read as null.
    - The company can erase such a name only by crediting the invoice and issuing it again. That is an accounting act
      that this spec does not automate.
    - Existing projects read the override as null, so they follow the company setting and, with no record, `role`.
      This changes the text of every **new** time-and-expense invoice of every company from "name" to "role" (or to
      the none text when the resource has no role) on the day this ships. That is Villem's default. The release note
      says so.
    - Dev databases need no rebuild.
    - **Demo data (re-check minor 5).** This product change alters the invoice texts that `projects-company@1`
      generates. An existing `@1` demo company keeps what it holds, but cannot be continued with `@2`: the run is
      refused `demo.options-changed`. A new company name is needed.

14. **No ADR.** The decisions are local to Projects and to optional Sales and EInvoicing members, plus one runner fix
    in the kernel. They are recorded here and on #194.

## Model

### Records and commands (Projects)

```csharp
public enum InvoiceLinePerson { Name, Role, None }            // JSON "name", "role", "none"

[ContractName("project.set-billing-settings")] [RequiresReason]
public sealed record SetProjectBillingSettings(Guid CommandId, InvoiceLinePerson PersonOnInvoiceLines) : Command(CommandId);
public sealed record ProjectBillingSettingsState(InvoiceLinePerson PersonOnInvoiceLines, long Version);

[ContractName("project.set-invoice-line-person")] [RequiresReason]
public sealed record SetProjectInvoiceLinePerson(Guid CommandId, string ProjectCode,
    InvoiceLinePerson? PersonOnInvoiceLines, long? ExpectedVersion = null) : Command(CommandId);
// ProjectState gains: InvoiceLinePerson? PersonOnInvoiceLines (null = the company setting)

[ContractName("resource-role.create")]
public sealed record CreateResourceRole(Guid CommandId, string Code, string Name) : Command(CommandId);
[ContractName("resource-role.update")]
public sealed record UpdateResourceRole(Guid CommandId, string Code, string Name, long? ExpectedVersion = null) : Command(CommandId);
public sealed record ResourceRoleState(string Code, string Name, long Version);
// CreateResource gains string? RoleCode = null; UpdateResource gains Optional<string?>? RoleCode = null;
// ResourceState gains string? RoleCode.

public sealed record ProjectBillingLineRef(Guid EntryId, ProjectEntryKind Kind, DateOnly Date, Guid? ResourceId);
// ProjectBillingRequested keeps Lines : IReadOnlyList<SalesLine> (entry lines: the entry's own description)
// and gains IReadOnlyList<ProjectBillingLineRef>? LineRefs = null (parallel to Lines; empty for plan lines).
```

Read side:
- the record views `project.billing-settings` (setup) and `resource-role`;
- the query `resource-role.list`;
- the lookup `resource-role` for the resource form's `roleCode`;
- the project record shows the effective value with a marker "from the project" or "from the company", and the
  action *Person on invoice lines*;
- the Projects setup page shows the company value (`role` when no record exists) with the action *Set billing
  settings*.

### The slot (Projects)

```csharp
[ContractName("projects.invoice-line-text-request")]
public sealed record InvoiceLineTextRequest(
    CompanyId Company, string ProjectCode, ProjectEntryKind Kind, DateOnly Date, string Description,
    InvoiceLinePerson Person,               // the effective value for the project
    Guid? ResourceId,
    [PersonalData("resource", nameof(ResourceId))] string? ResourceName,  // null: no resource, or erased under name
    string? RoleCode, string? RoleName) : IRuleRequest;

[ContractName("projects.invoice-line-text-result")]
public sealed record InvoiceLineText(string Text, string? PersonText);
```

Declared with `IModuleBuilder.DecisionRule(ProjectSlots.InvoiceLineText, title, description)`.

**Built-in rule** (pure; `d` = `Date` as `yyyy-MM-dd`):
- `Kind` = expense → `("{d} {Description}", null)`, today's expense text.
- `Kind` = time. The role text `R` is `"{d} {RoleName}: {Description}"` when `RoleName` is set, else `"{d}
  {Description}"`. Then:
  - `Person` = `none` → `("{d} {Description}", null)`;
  - `Person` = `role` → `(R, null)`;
  - `Person` = `name` with `ResourceName` set → `(R, "{d} {ResourceName}: {Description}")`. The person text equals
    today's text;
  - `Person` = `name` with `ResourceName` null → `(R, null)`.

**Check** (for every result that does not come from the built-in rule; the first failure is the problem):
1. `Text` is not empty after trimming: "The line text is empty."
2. A leak (decision 10): `ResourceName` is set and contains a letter, `PersonalDataText.ContainsWords(Text,
   ResourceName)` holds, and neither `Description` nor `RoleName` contains it. The problem is "The line text must not
   name the person; put the name in personText."
3. `PersonText` is null unless `Person` = `name` and `ResourceName` is set: "A person text is allowed only when the
   setting is name and the person's name is available."
4. `PersonText`, when set, is not empty after trimming: "The person text is empty."

A failure refuses the triggering step (decision 8, M1) with `kernel.rule-result-invalid` (args `slot`, `provider`,
`problem`; rule-bindings decision 7).

**Effect** on the `SalesLine` of an entry line:
- `Description` = `Text`;
- `PersonText` = `new LinePersonText("resource", ResourceId, PersonText)` when `PersonText` is set, else null;
- quantity, price, group, category and dimensions come from the request line, as today.

A plan line becomes a `SalesLine` with its description unchanged.

### Sales and EInvoicing

```csharp
public sealed record LinePersonText(
    string SubjectKind, Guid SubjectId,   // always set; Projects passes "resource"
    [PersonalData(SalesStreams.CustomerPartyKind, nameof(SubjectId), KindMember = nameof(SubjectKind), Document = true)] string Text);
// SalesLine gains [Hidden] LinePersonText? PersonText = null; PostedSalesLine gains LinePersonText? PersonText = null.
// EInvoiceLine gains LinePersonText? PersonItemName = null.
```

- `PostedSalesLine.PersonText` is the command line's `PersonText`, copied as given.
- Credit memos of an invoice copy it unless its text opens as the placeholder (decision 9).
- `EInvoiceBuilder` sets `PersonItemName` from it on the same terms (N1).
- `SalesDocumentLineView`, `DocumentLine` (Documents) and BT-153 (EInvoicing) use the **display text**:
  `PersonText.Text` unless null or `[erased]`, else `Description`. A shared helper in Sales (`SalesLineText.Display`)
  defines it once.

### Kernel

`PlanRunner` (`src/NewDay.Kernel/PlanRunner.cs`) wraps the sync-reactor calls of a step. It catches
`RuleRefusedException` and `MissingProviderException`, and refuses that step with the error and its reads plus the
reactor's reads (decision 8, M1).

### Errors

Every error has English and Estonian texts and a next step (#272).

| Code | Field | Rule | Suggestion |
| --- | --- | --- | --- |
| `project.person-only` | — | `person-only` | none |
| `project.billing-settings-restore-not-supported` | `record` | `billing-settings-restore-command` | `project.set-billing-settings` |
| `project.restore-changes-invoice-line-person` | `record` | `invoice-line-person-command` | `project.set-invoice-line-person` |
| `project.not-found` (existing) | `projectCode` | `project-exists` | `project.create` |
| `project.version-conflict` (existing) | `expectedVersion` | `version-current` | none |
| `resource-role.code-invalid` | `code` | `code-format` | none |
| `resource-role.name-required` | `name` | `name-required` | none |
| `resource-role.name-invalid` | `name` | `name-length` | none |
| `resource-role.exists` | `code` | `code-unique` | `resource-role.update` |
| `resource-role.not-found` | `code` | `role-exists` | `resource-role.create` |
| `resource-role.version-conflict` | `expectedVersion` | `version-current` | none |
| `resource.role-not-found` | `roleCode` | `role-exists` | `resource-role.create` |
| `sales.person-text-invalid` | `lines[i].personText.subjectKind` / `.subjectId` / `.text` | `person-kind-valid` / `person-subject-set`, `person-subject-known` / `person-text-set` | none |
| `quote.person-text-not-allowed` | `lines[i].personText` | `quote-no-person-text` | none |
| `kernel.rule-result-invalid` (existing) | — | the check's problem | `rule-binding.set` |
| `kernel.rule-provider-missing` (existing) | — | — | `rule-binding.set` |
| `kernel.reason-required` (existing) | `reason` | — | none |

## Givens

The test data of `docs/specs/slice-3/services.md`: company EE (Demo OÜ), customer C, resources R1 "Mari Maasikas"
and R2 "Jaan Tamm", project WEB-1 (time and materials) and "the month" E1–E4, X1, all approved. In addition:
- roles **ANALYST** "Analüütik" and **DEV** "Arendaja";
- R1 has role ANALYST and R2 has role DEV (`resource.update`), unless stated;
- project **APP-2**: customer C, time and materials, like WEB-1, with one approved billable entry **E9**: R2, DEV,
  2 Nov, 4 h "API design", 4 × 65.00;
- the actor is person **Ann**, with `setup.admin`, `project.write`, `project.post`, `resource.write` and
  `sales.post`; **Bot** is an agent with the same scopes;
- reasons are "privacy policy" unless stated;
- C receives e-invoices (e-invoicing givens);
- "invoice WEB-1" means `project.invoice-time-and-expenses` WEB-1, up to 30 Nov, posting 30 Nov (services J32): net
  1529.65, VAT 367.12, total 1896.77 in every mode.

Line texts of "invoice WEB-1", by effective value, as `description` [`personText.text`]:

| Line | `none` | `role` | `name` |
| --- | --- | --- | --- |
| E1 | 2026-11-02 Requirements workshop | 2026-11-02 Analüütik: Requirements workshop | 2026-11-02 Analüütik: Requirements workshop [2026-11-02 Mari Maasikas: Requirements workshop] |
| X1 | 2026-11-02 Taxi to client | 2026-11-02 Taxi to client | 2026-11-02 Taxi to client [none] |
| E2 | 2026-11-03 Checkout page | 2026-11-03 Arendaja: Checkout page | 2026-11-03 Arendaja: Checkout page [2026-11-03 Jaan Tamm: Checkout page] |
| E3 | 2026-11-04 Checkout page | 2026-11-04 Arendaja: Checkout page | 2026-11-04 Arendaja: Checkout page [2026-11-04 Jaan Tamm: Checkout page] |

In `name`, the `personText` of E1 is `("resource", R1, …)` and that of E2 and E3 is `("resource", R2, …)`.

## Scenarios

### 1. Settings and roles

| # | Given | When | Then |
| --- | --- | --- | --- |
| IL1 | Company EE, no settings record | Read the Projects setup | Person on invoice lines: `role` (default); no record version |
| IL2 | IL1 | Ann: `project.set-billing-settings` `name` | Record `projects.billing-settings/EE` version 1 {`name`}; no events. Again `name`: accepted, nothing saved. Then `role`: version 2 {`role`}; `record.versions` lists both with Ann and the reasons |
| IL3 | IL1 | Ann: `project.set-billing-settings` `role` | Accepted; nothing saved (no record means `role`) |
| IL4 | IL1 | Bot: `project.set-billing-settings` `none`; Bot: `project.set-invoice-line-person` WEB-1 `name`; Ann without a reason | `project.person-only` (twice), nothing saved; `kernel.reason-required` (`reason`) |
| IL5 | WEB-1 version n | Ann: `project.set-invoice-line-person` WEB-1 `none`, `expectedVersion` n | Project version n+1 with the override `none`, every other member unchanged; the project record shows `none`, "from the project". Again `none`: nothing saved. With `expectedVersion` n: `project.version-conflict`. Unknown project X: `project.not-found` (`projectCode`) |
| IL6 | IL5 | Bot: `project.update` WEB-1, a new name | Version n+2: the new name, override still `none` |
| IL7 | IL5 | Ann: `project.set-invoice-line-person` WEB-1 null | Version n+2 without an override; the project record shows the company's value, "from the company" |
| IL8 | IL2 (versions 1 `name`, 2 `role`) | Ann: `record.restore-version` of `projects.billing-settings/EE` version 1 | `project.billing-settings-restore-not-supported` (`record`), suggesting `project.set-billing-settings`; nothing saved |
| IL8b | IL5 (version n without, n+1 with the override `none`) | Ann: `record.restore-version` of WEB-1 version n; then, after `project.update` renamed WEB-1 in version n+2, restore version n+1 | First: `project.restore-changes-invoice-line-person` (`record`), suggesting `project.set-invoice-line-person`; nothing saved. Second (override equal): restored as today, the override stays `none` |
| IL9 | WEB-1 with end date 30 Nov, read on 5 Dec; C blocked; every entry invoiced | Ann: `project.set-invoice-line-person` WEB-1 `name` | Accepted: a new project version (projects have no closed or blocked status; the override posts nothing) |
| IL10 | — | `resource-role.create` ANALYST "Analüütik"; again ANALYST; code "a b"; name "  "; a 101-character name | Role record version 1; `resource-role.exists` (`code`); `resource-role.code-invalid` (`code`); `resource-role.name-required` (`name`); `resource-role.name-invalid` (`name`, `name-length`) |
| IL11 | IL10 | `resource.update` R1 `roleCode` ANALYST; then `roleCode` NOPE; then `roleCode` null; then `resource.create` R3 with `roleCode` DEV | R1 version with ANALYST; `resource.role-not-found` (`roleCode`), nothing saved; R1 version without a role; R3 version 1 with DEV |
| IL12 | IL10 | `resource-role.update` ANALYST "Ärianalüütik", `expectedVersion` 1; again with 1; "Ärianalüütik" again without a version; unknown code | Version 2; `resource-role.version-conflict` (`expectedVersion`); accepted, nothing saved; `resource-role.not-found` (`code`) |

### 2. The line texts

| # | Given | When | Then |
| --- | --- | --- | --- |
| IL13a | Givens, no settings record | Invoice WEB-1 | SI-1 with the `role` column; no `personText`. `project.billing-requested` lines: "Requirements workshop" 6.5 × 80.00, "Taxi to client" 1 × 18.40, "Checkout page" 8 × 65.00, "Checkout page" 7.25 × 65.00; `lineRefs` [{E1, time, 2026-11-02, R1}, {X1, expense, 2026-11-02, R1}, {E2, time, 2026-11-03, R2}, {E3, time, 2026-11-04, R2}]. **No member of the request holds "Mari", "Maasikas", "Jaan", "Tamm", "Analüütik" or "Arendaja"**. `project.invoiced` and `project-entry.invoiced` as J32 |
| IL13b | Company `none` | Invoice WEB-1 | SI-1 with the `none` column; no `personText` |
| IL13c | Company `name` | Invoice WEB-1, then `e-invoice.send` SI-1 | SI-1 with the `name` column. In `sales.invoice-posted` (and the stored `sales.post-invoice` step command), each `personText.text` is a `pd1:d:` value bound to `resource:{R1 or R2}`; `description` is plaintext. In `e-invoice.send-requested`, lines 1, 3, 4 have `itemName` = the `description` and `personItemName.text` a `pd1:d:` value; line 2 has no `personItemName`; no plaintext name in the event. The SI-1 record, its PDF model and the e-invoice's BT-153 show "2026-11-02 Mari Maasikas: Requirements workshop", "2026-11-02 Taxi to client", "2026-11-03 Jaan Tamm: Checkout page", "2026-11-04 Jaan Tamm: Checkout page" |
| IL14 | Company `role`; R2 without a role | Invoice WEB-1 | E1 "2026-11-02 Analüütik: Requirements workshop"; E2 "2026-11-03 Checkout page"; E3 "2026-11-04 Checkout page" |
| IL15 | Company `name`; R2 without a role | Invoice WEB-1 | E2 `description` "2026-11-03 Checkout page", `personText` "2026-11-03 Jaan Tamm: Checkout page" |
| IL16 | Company `name`; WEB-1 override `none` | Invoice WEB-1; invoice APP-2 up to 30 Nov | SI-1 (WEB-1) with the `none` column, no `personText`; SI-2 (APP-2): "2026-11-02 Arendaja: API design" with `personText` "2026-11-02 Jaan Tamm: API design" |
| IL17 | No settings record; WEB-1 override `name` | Invoice WEB-1; invoice APP-2 | SI-1 with the `name` column; SI-2 "2026-11-02 Arendaja: API design", no `personText` |
| IL18 | Company `name`, FIX-1 (fixed price, services J41) | `project.invoice-billing-plan` FIX-1 [F1] | The line is the plan line's description, no `personText`; `lineRefs` empty; the slot is not asked |
| IL19 | Company `role` | `sales.post-invoice` with a line whose `personText` is ("resource", R1, "Mari Maasikas, 2 h"); with kind "Resource!"; with an empty subject id; with ("resource", an id no module knows, "X"); with text "  " | First: posted, sealed as IL13c, shown "Mari Maasikas, 2 h". Then `sales.person-text-invalid` on `lines[0].personText.subjectKind` (`person-kind-valid`), `.subjectId` (`person-subject-set`), `.subjectId` (`person-subject-known`), `.text` (`person-text-set`); nothing written |
| IL19b | Company `name`; WEB-1 expense X2, 3 Nov, "Parking" 6.00, **no resource**, approved | Invoice WEB-1 | X2's line "2026-11-03 Parking", no `personText`; X1 as the `name` column (no `personText`) |
| IL19c | Company `name` | `sales.post-standalone-credit-memo` to C, original invoice "OLD-7", a line "2026-10-01 Analüütik: Workshop" 2 × 80.00 with `personText` ("resource", R1, "2026-10-01 Mari Maasikas: Workshop"); then the same with ("resource", unknown id, "X") | SC-1: the line's `personText` sealed `pd1:d:` for R1, shown "2026-10-01 Mari Maasikas: Workshop"; the second: `sales.person-text-invalid` (`lines[0].personText.subjectId`, `person-subject-known`) |
| IL19d | — | `sales.create-quote` for C with a line carrying `personText` ("resource", R1, "Mari"); `sales.update-quote` of an open quote with such a line | `quote.person-text-not-allowed` (`lines[0].personText`) on both; nothing written |
| IL19e | A contract billed by `contract.run-billing`; a sales order shipment invoiced (orders S2) | Read the posted invoices | No line has `personText` |
| IL19f | — | The generated `sales.post-invoice`, standalone credit memo and quote forms | `personText` is not shown |

### 3. Erasure

| # | Given | When | Then |
| --- | --- | --- | --- |
| IL20 | Company `name`; R1 has no posting that names R1, and is erased (`person-data.erase`, full) | Invoice WEB-1 | Committed. E1 "2026-11-02 Analüütik: Requirements workshop" without `personText`; E2, E3 as the `name` column; nothing sealed for R1; no `personal-data.subject-erased` |
| IL21 | IL13c committed (SI-1) | `person-data.erase` `resource:R1` on 1 Feb 2027 | `person-data.erased(resource, R1, 2027-02-01, restrictedUntil 2033-12-31)` (SI-1's step named R1; the EE retention). SI-1 record, PDF model and e-invoice BT-153 of line 1 read "2026-11-02 Analüütik: Requirements workshop" (the display text falls back from `[erased]`); lines 3 and 4 still name Jaan Tamm. `person-data.export` of R1 with `includeRestricted` holds SI-1's `lines[0].personText.text` "2026-11-02 Mari Maasikas: Requirements workshop", restricted |
| IL21b | IL21 (R1 erased during retention) | `e-invoice.send` of SI-1 (first send); and, for an SI-1 sent once before the erasure, a resend (a new attempt) | Both commit. The new attempt's `e-invoice.send-requested` line 1 has `itemName` "2026-11-02 Analüütik: Requirements workshop" and **no `personItemName`**; lines 3 and 4 keep R2's sealed `personItemName`; nothing sealed for R1; no `personal-data.subject-erased`. A redelivery of the attempt written before the erasure resends that attempt's stored bytes (N3) |
| IL22 | IL13c committed | Accountant: `sales.post-credit-memo` of SI-1 | `sales.credit-memo-posted` SC-1 lines carry the same `personText`, sealed `pd1:d:`; `project.invoice-credited` as services J49. Invoice WEB-1 again: SI-2 with texts by the setting at that time |
| IL22b | IL21 (R1 erased during retention) | Accountant: `sales.post-credit-memo` of SI-1 | SC-1 commits. Line 1: `description` "2026-11-02 Analüütik: Requirements workshop", **no `personText`**; lines 3 and 4 keep R2's sealed `personText`; nothing sealed for R1; no `personal-data.subject-erased` |
| IL22c | IL21 (R1 erased) | `sales.post-standalone-credit-memo` with IL19c's line, its `personText` for R1 | Refused `personal-data.subject-erased`; nothing written (caller-typed lines are refused, not dropped). Without the `personText`: posted |
| IL22d | Company `name`; IL13c's plan decided; before it commits, `person-data.erase` of R1 commits (PostgreSQL) | The billing plan commits | The kernel's subject read conflicts the plan; it is decided again; `ResourceState.Name` opens as the placeholder; E1 is posted with the role text and no `personText` (as IL20) |

### 4. Rule slot

| # | Given | When | Then |
| --- | --- | --- | --- |
| IL23 | The shipped catalog | `GET /system/modules` for Demo OÜ | `Rules` has `projects.invoice-line-text`, module `projects`, provider `built-in`; the reference has its request and result schemas |
| IL24 | Company `role`; a test module's provider `toy.week` (`text` = "Week {ISO week}: {Description}", `personText` null) bound with `rule-binding.set` | Invoice WEB-1 | E1 "Week 45: Requirements workshop", X1 "Week 45: Taxi to client", E2 "Week 45: Checkout page", E3 "Week 45: Checkout page"; the plan read the binding |
| IL25 | Company `role`; ANALYST renamed "Ärianalüütik" after E1 was approved | Invoice WEB-1 | E1 "2026-11-02 Ärianalüütik: Requirements workshop" (role at build) |
| IL26 | Company `role`; `toy.leak` returns `text` "2026-11-02 mari maasikas: Requirements workshop" for E1 | Invoice WEB-1 | The plan returns the refusal of the **`project.invoice-time-and-expenses` step** (the reactor's triggering step), not of the sales step: `kernel.rule-result-invalid` (`slot` projects.invoice-line-text, `provider` toy.leak, `problem` "The line text must not name the person; put the name in personText."); no exception escapes; nothing written |
| IL26b | Company `role`; E1's description "Workshop with Mari Maasikas"; `toy.echo` returns `text` = "{d} {Description}" | Invoice WEB-1 | Committed: E1 "2026-11-02 Workshop with Mari Maasikas" (the name is in the person's own description, so the check lets it pass; Known limits) |
| IL27 | Company `role`; `toy.person` returns the built-in text plus `personText` "Mari" | Invoice WEB-1 | `kernel.rule-result-invalid` on the billing step, problem "A person text is allowed only when the setting is name and the person's name is available."; nothing written. Same with company `name` and R1 erased (IL20's given) |
| IL28 | Company `name`; `toy.initials` returns (`text` = built-in `text`, `personText` = "{d} M.M.: {Description}") | Invoice WEB-1 | Committed; E1's `personText` "2026-11-02 M.M.: Requirements workshop", sealed for R1 |
| IL29 | IL24, then `toy.week`'s module uninstalled | Invoice WEB-1 | The billing step is refused `kernel.rule-provider-missing` (suggests `rule-binding.set`); nothing written |

### 5. Concurrency, retries, approval, simulation

| # | Given | When | Then |
| --- | --- | --- | --- |
| IL30 | Company `role` | Invoice WEB-1 is decided; before it commits, Ann's `project.set-billing-settings` `none` commits (PostgreSQL and in memory) | The billing plan conflicts on `projects.billing-settings/EE`, is decided again and commits SI-1 with the `none` column. Same for a concurrent `project.set-invoice-line-person` on WEB-1, `resource-role.update` of ANALYST, `resource.update` of R1's name (under `name`), and `rule-binding.set` of the slot |
| IL31 | Company `role`; November closed | Invoice WEB-1 (command K1) | Refused `period.closed` from the sales step; nothing of the plan written. Then `name`, November reopened, invoice WEB-1 as command K2: SI-1 with the `name` column |
| IL32 | IL13a committed with command K1 | Ann sets `name`; K1 sent again with the same members | Duplicate: the stored result, SI-1 with the `role` texts; nothing written |
| IL33 | Each of IL13a, IL13b, IL13c, IL16, IL24 | Simulate, then execute | The simulation returns exactly the events, lines (with `personText`, shown as the requester reads it) and number preview SI-1 that execute writes, and writes nothing; in IL13c the simulation creates no document key for R1 or R2 (personal-data decision 4) |
| IL34 | Company `role`; IL26's binding | Simulate invoice WEB-1 | The same refusal as IL26, on the billing step; the simulation's refused step lists the reactor's reads (the settings record, R1, ANALYST, the binding) |
| IL35 | Company `role`; a policy rule holds `project.invoice-time-and-expenses` for approval; **Ben**, a person with `project.post` and the right to approve (`approval.approve`), not the requester; Bot runs invoice WEB-1 (pending approval A) | Ann sets `name`; Ben approves A | Refused `approval.follow-ups-changed` (`command` `sales.post-invoice`, `change` `changed`): the invoice texts A stored are no longer the ones the reactor composes. A stays pending; no invoice is posted (ILE21) |

### 6. History and demo data

| # | Given | When | Then |
| --- | --- | --- | --- |
| IL40 | A `project.billing-requested` and its `sales.invoice-posted` as today's code (main 963b1631) serializes them for services J32, captured by the test author as JSON fixtures: lines `{"description":"2026-11-02 Mari Maasikas: Requirements workshop","quantity":6.5,…}` and no `lineRefs` member | Load the fixtures into the event store; replay; read SI-1; credit it | Both events deserialize; the request's `lineRefs` is null and its lines hold the old text; folds, positions and `projects.invoice/…` equal live; SI-1 shows the old text, `personText` null; the credit memo copies the old text. No event is rewritten |
| IL41 | `projects-company@2`, small run on `local` (demo-data 2.x), with the demo changes below | Read the `event` table | **DD52 restored:** no resource or contact name occurs in plaintext in any event, including `project.billing-requested`, `sales.invoice-posted`, `sales.credit-memo-posted` and the e-invoice events. The first time-and-materials project (by code) with billed time has the `name` override: its invoices' `personText` values are `pd1:d:` and their line descriptions hold role names only. Every other time line names a role |
| IL42 | IL41 | Read the `record_version` and read-model tables, and the server log | No resource name in plaintext (PD52 extended to invoice lines) |

## Invariants (property-tested)

| # | Invariant |
| --- | --- |
| IL100 | **No name outside `personText`.** For random projects, settings, overrides, roles and erasures (the generators keep resource names out of entry descriptions and role names), no `description` of a `project.billing-requested` line or posted sales line, and no `itemName` of an e-invoice line, contains a resource's name (whole words, case-insensitive); `personText` is set only on lines whose effective value was `name` and whose resource was not erased |
| IL101 | **The setting does not change money.** The same entries billed under `name`, `role` and `none` give equal quantities, prices, nets, taxes, journal entries and `project.invoiced` events; only line texts differ |
| IL102 | **No binding, no change to the composition.** With no binding, the slot answers exactly the built-in function for every request (ADR 0041) |

## Labels (en / et)

| Item | en | et |
| --- | --- | --- |
| `project.set-billing-settings` (action *Set billing settings*) | Set project billing settings | Määra projektide arveldamise seaded |
| view `project.billing-settings` | Project billing settings | Projektide arveldamise seaded |
| `personOnInvoiceLines` | Person on invoice lines | Isik arve ridadel |
| `name` / `role` / `none` | Name / Role / Not shown | Nimi / Roll / Ei näidata |
| `project.set-invoice-line-person` (action *Person on invoice lines*) | Set person on invoice lines | Määra isik arve ridadel |
| override null | Company setting | Ettevõtte seade |
| marker | from the project / from the company | projektist / ettevõttelt |
| `resource-role.create` / `.update` | Create resource role / Change resource role | Loo ressursi roll / Muuda ressursi rolli |
| `resource-role.list` | Resource roles | Ressursside rollid |
| `roleCode` | Role | Roll |
| `personText` | Text with the person's name | Tekst isiku nimega |
| slot `projects.invoice-line-text` | Invoice line text: what a time or expense line of a project invoice says | Arve rea tekst: mida projekti arve aja- või kulurida ütleb |
| `project.person-only` | Only a person can choose what invoices say about employees. | Seda, mida arved töötajate kohta ütlevad, saab valida ainult inimene. |
| `project.billing-settings-restore-not-supported` | Billing settings are changed with Set project billing settings, not by restoring a version. | Arveldamise seadeid muudetakse käsuga „Määra projektide arveldamise seaded“, mitte versiooni taastamisega. |
| `project.restore-changes-invoice-line-person` | Restoring this version would change the person on invoice lines; use Set person on invoice lines. | Selle versiooni taastamine muudaks isikut arve ridadel; kasuta käsku „Määra isik arve ridadel“. |
| `resource.role-not-found` | Role {code} does not exist. | Rolli {code} ei ole olemas. |
| `resource-role.exists` | Role {code} already exists. | Roll {code} on juba olemas. |
| `resource-role.not-found` | Role {code} does not exist. | Rolli {code} ei ole olemas. |
| `resource-role.version-conflict` | Role {code} was changed meanwhile; open it again. | Rolli {code} on vahepeal muudetud; ava see uuesti. |
| `resource-role.code-invalid` | '{code}' is not a valid role code: 1–20 characters, A–Z, 0–9, '.', '-' or '_'. | '{code}' ei ole sobiv rolli kood: 1–20 märki, A–Z, 0–9, '.', '-' või '_'. |
| `resource-role.name-required` | A role needs a name. | Rollil peab olema nimi. |
| `resource-role.name-invalid` | A role name has at most 100 characters. | Rolli nimes on kuni 100 märki. |
| `sales.person-text-invalid` | The person's line text needs a known subject and a text. | Isikuga reatekstil peavad olema teadaolev andmesubjekt ja tekst. |
| `quote.person-text-not-allowed` | A quote line cannot carry a person's name text. | Pakkumise real ei saa olla isiku nimega teksti. |

## Changes to other specs

Applied under `villem-approved` with this spec. The tests that assert the old texts change with it.

- **`docs/specs/slice-3/services.md`**
  - *Billing* (the command table in `docs/system/components/Modules.Projects.md` too): the time line text is
    "composed by `projects.invoice-line-text` (invoice-line-person-names)". The default is `"{date} {role}:
    {description}"`, or `"{date} {description}"` without a role.
  - **J32** keeps its amounts. In the services givens R1 and R2 have no role and no settings record exists, so its
    lines read "2026-11-02 Requirements workshop", "2026-11-02 Taxi to client", "2026-11-03 Checkout page",
    "2026-11-04 Checkout page". Today's text is IL13c's `personText` under `name`.
  - J33 follows J32.
- **`docs/specs/demo-data.md`**
  - **DD52** returns to its text before #508, with the exception removed: "No resource or contact name occurs in
    plaintext; they are stored sealed (`pd1:`), as for any person." Proved by IL41.
  - **Versions (minor 1).** The modules whose output changes move to `@2`: `people` (roles), `projects` (the
    override) and the scenario `projects-company@2`. The `@1` outputs stay reproducible from their tags.
  - **4.2 (re-check minor 5)** is amended explicitly:
    - its module list names `people@2` and `projects@2`, and `projects-company@2` replaces `@1` in the scenario line.
    - It adds: "A product change can also alter what an unchanged module version generates. #508 changed the line
      texts of project invoices, so `projects-company@1` no longer reproduces its old invoices bit for bit on a
      product version after #508."
    - An existing `@1` company cannot be continued with `@2` (`demo.options-changed`, decision 13).
  - **3.2:** the owner creates the six roles of the table as resource roles with Estonian names: PARTNER "Partner",
    PM "Projektijuht", SENIOR "Vanemkonsultant", CONSULTANT "Konsultant", JUNIOR "Nooremkonsultant", OFFICE "Kontor ja
    finants". `resource.create` passes `roleCode`. When a person's role changes, `resource.update` sets the new one.
  - **3.x Running work (minor 2):** the first time-and-materials project, in code order, that has billed time gets
    `project.set-invoice-line-person` `name` from the owner (reason "Client asks for names") before its first invoice.
  - **1.4 Actors:** the owner also sends `resource-role.create` and `project.set-invoice-line-person`.
- **`docs/specs/slice-4/personal-data.md`**
  - Inventory: `LinePersonText.Text` is `[PersonalData(…, Document = true)]` with `KindMember`, used by
    `SalesLine.personText`, `PostedSalesLine.personText` and `EInvoiceLine.personItemName`.
  - `PersonalDataText.ContainsWords` moves to Kernel.Abstractions (decision 10).
  - PD52's module list gains a time-and-expense invoice under `name` for M as a resource. After M's erasure during
    retention, the invoice line reads its fallback text and the restricted export holds the person text.
- **`docs/specs/slice-3/e-invoicing.md` (M3, N1, N3):**
  - `EInvoiceLine` gains `personItemName`. BT-153 is the display text (decision 10), and the XML is written at send
    time.
  - After an erasure, the builder leaves `personItemName` out and sends the role text (IL21b).
  - *Deterministic output* is amended:
    - a redelivered `send-requested` for an attempt already written resends that attempt's stored bytes;
    - a new attempt after an erasure builds from the role text, so its bytes may differ from an earlier attempt's.
      This is the explicit erasure exception to N62 and N70.
  - *Round trip* is amended:
    - inbound parsing never sets `personItemName`;
    - the round-trip generators of N62 and N70 leave it out;
    - `Parse(Serialize(m)) = m` holds for models without it.
- **`docs/specs/documents-as-posted.md`:** a line's text is the display text of decision 9.
- **`docs/specs/slice-4/contracts.md`, `docs/specs/orders.md` and the CRM quote scenarios of `docs/specs/slice-1.md`
  / `slice-2` (M6):** quotes refuse `personText`, and contract billing and order invoicing never set it (IL19d, IL19e).
- **`docs/specs/slice-4/policy-engine.md`:** no change. IL35 relies on approvals running on today's state.
- **`docs/specs/rule-bindings.md`:**
  - the System page lists one more rule (IL23);
  - §2 gains the sync-reactor case of M1 (decision 8). A rule error in a reactor refuses the triggering step.
  - The rule count in `docs/system/architecture.md` is updated by the increment.
- **System docs (minor 12)**, in the same PR as the code:
  - `components/Kernel.md`: the plan runner refuses a step on a rule error from its sync reactors (M1);
  - `components/Kernel.Abstractions.md`: `PersonalDataText`;
  - `components/Host.md`: scope catalog changes;
  - `components/Modules.Projects.md`: setting, override, roles, slot, restore guards; extension points "Declares:
    `projects.invoice-line-text`";
  - `components/Modules.Sales.md`: `personText`, the display text, the credit-memo rule;
  - `components/Modules.EInvoicing.md`: `personItemName`, BT-153;
  - `components/Modules.Documents.md`: the display text;
  - `components/Modules.Crm.md`: the quote refusal;
  - `components/Modules.Contracts.md` and `components/Modules.Orders.md`: no `personText` is set;
  - `components/Web.md`: settings, override and role forms, the marker, the hidden member;
  - `reference/` regenerated.

## Known limits

- **Old invoices keep plaintext names** (decision 13). Only crediting and reissuing removes them.
- **Rendered PDFs and e-invoice XML** of a `name` invoice hold the name in the stored file, as they hold the customer's
  name today. Sealing and deleting stored renders is personal-data increment 2.
- **Name and role at build, not at work.** A line shows the resource's current name and role when the invoice is
  built, not those of the entry's date.
- **The leak check compares the whole resource name.** A partial name, such as the first name only, is not caught.
- **One name per role.** A role has no translations; invoices in another language show the same role name.
- **Role names and entry descriptions are free text.** Nothing stops a person from typing an employee's name into
  either. They are not inventoried, like other free text (personal-data *Not in this increment*). When they hold the
  name, the slot's leak check cannot tell and lets the text pass (IL26b).
- **(minor 7) Providers see the name under every setting.** The request carries `ResourceName` to a bound provider
  under `name`, `role` and `none` alike, unless the subject is erased, so that the check can find a leak. A provider is installed by the host operator and
  bound by a person with `setup.admin`, and it could read the resource record anyway.
- **The expense line never names its resource**, under any setting, unless a bound provider does so through
  `personText`. The check allows `personText` on an expense line only under `name`.
- **One setting for every customer.** A per-customer choice is not offered. The project override covers the
  known case of a customer who asks for names.

## Not in this spec

- Translations of role names, or a role per project (a person working as "Architect" on one project and "Developer"
  on another).
- Using roles for pricing or capacity planning. A role is a label only.
- Grouping or summarising lines (one line per person per week, for example). A bound provider can change the text
  but not the number of lines.
- Retroactive re-sealing of stored invoices, billing requests or e-invoice events.
- Line texts of recurring contracts, quotes and orders. They name no person today, and they never carry
  `personText`.
- The web layout beyond the actions and fields listed in *Model*, which follows the generated forms.

## Test-author errata (ILE1…)

The test author's readings where the spec leaves a choice open. Each one says what the tests require. Implementer and
reviewer: if a reading is wrong, say so and get the spec fixed; do not change the test silently.

- **ILE1 — `DocumentLine` shape.** The tests require only that `DocumentLine.Description` in the invoice and credit
  memo models is the display text (`SalesLineText.Display`). `EInvoiceBuilder` builds from the document model, which
  today has the display text only. It still needs the plaintext `description` and the `personText`.
  - Proposal: `DocumentLine` gains two members, `ItemName` (the posted `description`) and `PersonText` (the line's
    `LinePersonText?`).
  - The tests do not pin how the builder gets them (`DocumentLinePersonTextTests`, `EInvoicePersonItemNameTests`).
- **ILE2 — BT-153 is applied by the worker, not by the formats.** The outbound worker gives the format a model whose
  `ItemName` is the display text and whose `PersonItemName` is null. Formats stay unchanged, never see
  `PersonItemName`, and the sent bytes hold the name once.
  - The tests read the sent bytes back with the test format and check both.
- **ILE3 — "Redelivery of an attempt already written" (N3).** The tested case:
  1. the first delivery fails because the channel is down;
  2. the subject is erased;
  3. the redelivery sends the bytes serialized at the first delivery, which still hold the name.
  - Proposal: the worker keeps the attempt's stored content (N23 already stores it before sending) and reuses it on a
    redelivery instead of rebuilding.
- **ILE4 — IL30 runs on PostgreSQL only.** `KernelTestHooks.BetweenPhases`, the hook that lets a change commit while
  a plan is decided, exists only in the PostgreSQL kernel.
  - IL30 is a theory over setting, override, role, name and binding in `InvoiceLinePersonPostgresTests`.
- **ILE5 — M1, "other exceptions from reactors are unchanged."** Pinned as today's behaviour:
  - an `InvalidOperationException` thrown by a sync reactor escapes `Execute`;
  - nothing is written.
- **ILE6 — IL23 title and description.** The Labels row "Invoice line text: what a time or expense line of a project
  invoice says" is read as:
  - title "Invoice line text" / "Arve rea tekst";
  - description "what a time or expense line of a project invoice says" / "mida projekti arve aja- või kulurida
    ütleb". The comparison ignores case and a final full stop.
- **ILE7 — `PersonalDataText.ContainsWords` boundaries.**
  - A match counts only when the characters on either side of it are not letters or digits.
  - The comparison is ordinal and case-insensitive, and the current culture never applies.
  - Non-ASCII letters (ü, õ) are letters.
  - The method does not filter for letters ("42" in "Room 42" matches).
  - Whitespace inside the value is not normalised, and no test pins that.
- **ILE8 — Demo versions.**
  - The shipped scenario is `projects-company@2`, with `people@2` and `projects@2`. `--scenario projects-company`
    resolves to `@2`.
  - The test-only scenario versions move up one: DD21 uses `@3`, DD77 `@4`, and DD71's duplicate module is
    `projects@3`.
  - The test add-ons depend on `projects@2`.
  - `DemoIdsTests` keeps the literal name `projects-company@1`, because it tests the id function, not the catalog.
  - The tests do not require `@1` to stay registered in `DemoCatalog.Default`. Open question: keep `@1` registered
    (so `demo.options-changed` can name it) or rely on the tags?
- **ILE9 — Dev seed permissions.** The spec does not say whether the dev accountant's explicit command list gains
  `resource-role.*` or `project.set-invoice-line-person`.
  - The tests leave `DevSeedCommandTests` and the bookkeeping list in `PurchaseCommandScopeTests` unchanged.
  - Proposal: no. Demo-data 1.4 gives both commands to the owner.
- **ILE10 — Toy providers (IL24–IL29, IL34).** As defined in `InvoiceLineTextToys`:
  - `toy.week` returns "Week {ISO week}: {description}";
  - `toy.leak` writes "{date} mari maasikas: {description}" for E1;
  - `toy.echo` returns "{date} {description}";
  - `toy.person` adds the person text "Mari";
  - `toy.initials` returns a person text "{date} {initials}: {description}" when the name is given;
  - `toy.record` returns the previous result.
- **ILE11 — IL35 contexts.**
  - Bot is an agent acting for Ann.
  - A policy rule makes `project.invoice-time-and-expenses` by an agent `ApprovalRequired`.
  - Person `ben` approves.
- **ILE12 — Export item path (IL21, PD52).** The restricted export item has:
  - contract `sales.invoice-posted`;
  - a member path ending in `personText.text`;
  - `Restricted` true.
- **ILE13 — Check 2 compares with `ContainsWords` throughout.** "Neither `Description` nor `RoleName` contains it"
  uses the same whole-word comparison as for `Text`.
- **ILE14 — IL19 order.** `person-subject-known` is a Sales validation (`sales.person-text-invalid`) and runs before
  the kernel seals. An unknown subject is never a kernel error.
- **ILE15 — IL19f forms.** "The quote forms" are `sales.create-quote` and `sales.update-quote`. The field is
  `lines[].personText`, labelled "Text with the person's name" / "Tekst isiku nimega".
- **ILE16 — PD52 extension, concretely.**
  - M is a resource with role CONS "Konsultant". WEB-1 has the `name` override, set with the reason "Client asks for
    names", and SI-2 bills M's 2 h on 5 Nov.
  - The PostgreSQL scan runs before and after the 2034 erasure.
  - The in-memory test erases M as a resource on 1 Feb 2027, during SI-2's retention.
- **ILE17 — IL41 pairing.** Each `project.billing-requested` is paired with the `sales.invoice-posted` that follows
  it in log position (the same plan).
  - `lineRefs[i].kind` is the JSON string `time` (case-insensitive).
  - Time-and-materials projects come from `project.create` `billingMethod`.
  - Every time line's description holds one of the six role names.
- **ILE18 — IL42 scope.** Every base table except `event`, which DD52 covers. The server log is not checked: the local
  target fixture has no access to it. That part of IL42 is not covered.
- **ILE19 — E-invoice sealing at rest.** `EInvoicePersonItemNameTests` runs in memory, where values read as opened. The
  `pd1:d:` form of `personItemName` in `e-invoice.send-requested` on PostgreSQL is covered only by DD52/IL41 on a demo
  run that sends e-invoices. Proposal: the implementer adds one PostgreSQL assertion to `EInvoicingPostgresTests`.
- **ILE20 — Contract snapshots.** `contracts/` and `docs/system/reference/` are regenerated by the implementer, not in
  the test commits. `ContractDriftTests` and `IL23_the_reference_decision_rules_page_lists_the_rule` fail until then.
- **ILE21 — IL35 after #562 (orchestrator's ruling, 5 Dec 2026).** `docs/specs/reactor-follow-up-policy.md` decisions 7
  and 8: an approval stores the decided follow-ups and runs only those. IL35's approval stored `sales.post-invoice` with
  the `role` texts; after Ann sets `name`, the reactor composes the `name` texts, so Ben's approval is refused
  `approval.follow-ups-changed` (`changed`, `command` `sales.post-invoice`). The approval stays pending and nothing is
  posted. Ben rejects it and Bot bills again, which shows the new texts. #562 wins over "the setting at approval time
  applies" (decision text and IL35 row amended).
