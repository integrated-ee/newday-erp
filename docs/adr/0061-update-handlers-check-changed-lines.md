# ADR 0061: Update handlers check again only what changed

Status: accepted. Decided by the orchestrator under Villem's delegation (5 Nov 2026); for review on #194 with PR #836.
Date: 2026-12-22. Issues #360 (item 2) and #358. It builds on spec services §11 (J75–J80, "Edit shows the project as it
is") and spec contracts C44 with open question 15 (bill-from).

**Context.** A record's *Change* action prefills every list and value its update command takes (#352, #358), so an Edit
that only renames a project sends every task, budget line, resource price and dimension back as stored. `project.update`
checked every line it was given against today's master data. A resource or dimension value erased or blocked since would
then refuse an Edit that never touched the line naming it. The same holds for a single value: `contract.update` checked
any bill-from it was given against the first open accounting period, so a period closed since refused a *Change* that
sent the stored bill-from back.

**Decision.**
1. *What is checked.* An update handler checks again only the lines whose value changed against the stored ones, and
   always every rule over a list as a whole. A changed or added line gets the create checks: format, existence of what
   it names, amounts. For `project.update` the rules over a whole list are: at least one task, unique task and plan line
   codes, one price per resource, a dimension once per set, the billing plan by billing method, and every budget line's
   task among the project's tasks.
2. *What "changed" means: matching as a multiset, by value.* A sent line is unchanged when it equals in value
   (40 = 40.00) a stored line that no earlier sent line has matched. Each stored line matches at most one sent line. So a
   moved line, and a line after a removed one, are unchanged; a copy of a stored line is new and is checked
   (`ProjectHandlers.Changed`). When a whole-set check names an unchanged entry (a dimension given twice), its error
   stays. When it names an unchanged entry's own value (a value that no longer exists), its error is left out.
3. *A single value too.* A member sent equal to the stored value counts as not changed, the same as left out.
   `contract.update` checks bill-from only when it differs from the stored one, so the contract record can show bill-from
   and *Change* can prefill it. C44's "the check runs only when bill-from is given" now means "given and different"; the
   spec text is unchanged. So an end date moved before the stored bill-from (a contract ended before billing starts) is
   accepted whether bill-from is left out or sent as stored, and nothing is billed. Before, sending the stored bill-from
   with that end date was refused `contract.bill-from-not-period-start`.
4. *Not a decision rule.* This is data integrity: what the server checks again on a change. It is not a company's choice,
   so it has no slot and no rule binding under ADR 0041.

**Alternatives rejected.**
- *Compare by position.* Moving a line, or removing one before a stale line, would make the stale line "changed", and
  the Edit would be refused again (PL6, PL7).
- *Compare as a set, where any equal stored line matches.* A copy of a stale line would then go unchecked (PL5).
- *Stop checking references on update.* A line added with a resource that does not exist would be saved.
- *Let the form send only the changed lines.* A list that is sent replaces the stored one, so the server could not tell
  a removed line from one left out. The server stays the judge.

**Consequences.** An Edit that sends a record back as it is is accepted and saves nothing, whatever was erased since.
A change is checked as before. Done for `project.update` (#360) and for bill-from on `contract.update`. The lines of
`contract.update` are still all checked (#849): `ContractLine.Dimensions` is a list, so record equality compares it by
reference, and the matching needs a value comparer like `ContractRules.SameLines`. Tests:
`ProjectEditChangedLinesTests` (PL1–PL4), `ProjectEditMultisetTests` (PL5–PL8; properties PL9 for the budget and PL10
for dimensions, simulate equals execute), `ContractEditTests` (CE5), `ContractEditBillFromTests` (CE6–CE8), web
`contractBillFrom.test.tsx` (CE-W7–CE-W10). System documentation: docs/system/components/Modules.Projects.md and
Modules.Contracts.md.
