# Public surface for #508 (invoice line person names)

The test author added these members so the tests compile (docs/specs/invoice-line-person-names.md, Model, and the
test-author errata ILE1–ILE20 at the end of the spec). Records, enums, constants, labels and stream ids are the
contract. Every behaviour throws `NotImplementedException` or is not registered yet.

The implementer:
- replaces the stubs;
- registers the four commands, the two records (billing settings, resource role, with its directory), the views
  `project.billing-settings`, `resource-role` and `resource-role.list`, and the decision rule `projects.invoice-line-text`
  (built-in plus the check) in `ProjectsModule`;
- adds the scopes (`project.set-billing-settings` to `setup.admin`, `resource-role.*` to `resource.write`);
- implements M1 in `PlanRunner`;
- moves `ContainsWords` from `PersonalDataRules` to `PersonalDataText`;
- regenerates `contracts/` and `docs/system/reference/`.

## NewDay.Kernel.Abstractions

| File | Member | State |
| --- | --- | --- |
| `PersonalData.cs` | `public static class PersonalDataText { bool ContainsWords(string text, string value) }` (decision 10) | stub (throws) |

## NewDay.Modules.Sales

| File | Member | State |
| --- | --- | --- |
| `LinePersonText.cs` | `sealed record LinePersonText(string SubjectKind, Guid SubjectId, [PersonalData(customer, SubjectId, KindMember = SubjectKind, Document = true)] string Text)` | record |
| `LinePersonText.cs` | `static class SalesLineText { string Display(string description, LinePersonText? personText) }` | stub (throws) |
| `SalesDocuments.cs` | `SalesLine(..., [Hidden] LinePersonText? PersonText = null)` (label "Text with the person's name" / "Tekst isiku nimega") | member, not validated |
| `SalesDocuments.cs` | `PostedSalesLine(..., LinePersonText? PersonText = null)` | member, not copied |
| `SalesErrors.cs` | `PersonTextInvalid = "sales.person-text-invalid"` (en/et texts) | constant |

## NewDay.Modules.Crm

| File | Member | State |
| --- | --- | --- |
| `CrmErrors.cs` | `QuotePersonTextNotAllowed = "quote.person-text-not-allowed"` (en/et texts) | constant, not raised |

## NewDay.Modules.EInvoicing

| File | Member | State |
| --- | --- | --- |
| `EInvoice.cs` | `EInvoiceLine(..., LinePersonText? PersonItemName = null)` | member, not set |

## NewDay.Modules.Projects

| File | Member | State |
| --- | --- | --- |
| `InvoiceLinePersons.cs` | `enum InvoiceLinePerson { Name, Role, None }` | contract |
| `InvoiceLinePersons.cs` | `SetProjectBillingSettings(CommandId, InvoiceLinePerson PersonOnInvoiceLines)`, `project.set-billing-settings`, `[RequiresReason]` | record, not registered |
| `InvoiceLinePersons.cs` | `ProjectBillingSettingsState(InvoiceLinePerson PersonOnInvoiceLines, long Version)` | record |
| `InvoiceLinePersons.cs` | `SetProjectInvoiceLinePerson(CommandId, ProjectCode, InvoiceLinePerson? PersonOnInvoiceLines, long? ExpectedVersion = null)`, `project.set-invoice-line-person`, `[RequiresReason]` | record, not registered |
| `InvoiceLinePersons.cs` | `CreateResourceRole(CommandId, Code, Name)` `resource-role.create`; `UpdateResourceRole(CommandId, Code, Name, long? ExpectedVersion = null)` `resource-role.update` | records, not registered |
| `InvoiceLinePersons.cs` | `ResourceRoleState(Code, Name, long Version)` | record |
| `InvoiceLinePersons.cs` | `ProjectBillingLineRef(Guid EntryId, ProjectEntryKind Kind, DateOnly Date, Guid? ResourceId)` | record |
| `InvoiceLinePersons.cs` | `InvoiceLineTextRequest(Company, ProjectCode, Kind, Date, Description, Person, ResourceId, [PersonalData("resource", ResourceId)] ResourceName, RoleCode, RoleName) : IRuleRequest`, `projects.invoice-line-text-request` | record |
| `InvoiceLinePersons.cs` | `InvoiceLineText(string Text, string? PersonText)`, `projects.invoice-line-text-result` | record |
| `InvoiceLinePersons.cs` | `ProjectSlots.InvoiceLineTextSlot`, problem texts `TextEmpty`, `TextNamesPerson`, `PersonTextNotAllowed`, `PersonTextEmpty`, slot `ProjectSlots.InvoiceLineText` (`ProviderSlot.Chained`) | slot built; its built-in and check throw |
| `Projects.cs` | `ProjectState(..., InvoiceLinePerson? PersonOnInvoiceLines = null)` | member |
| `Resources.cs` | `CreateResource(..., string? RoleCode = null)`; `UpdateResource(..., Optional<string?>? RoleCode = null)` (after `ExpectedVersion`); `ResourceState(..., string? RoleCode = null)` | members, ignored |
| `ProjectIndexes.cs` | `ProjectBillingRequested(..., IReadOnlyList<ProjectBillingLineRef>? LineRefs = null)` (parallel to `Lines`, empty for plan lines) | member, not set |
| `ProjectStreams.cs` | `BillingSettingsCategory` `projects.billing-settings`, `ResourceRoleCategory` `projects.resource-role`, `ResourceRoleDirectoryCategory`; `BillingSettings(company)`, `ResourceRole(company, code)` | implemented (format) |
| `ProjectReadNames.cs` | `ResourceRole` `resource-role`, `ResourceRoleList` `resource-role.list`, `BillingSettings` `project.billing-settings` | constants |
| `ProjectReadViews.cs` | `ProjectView(..., string? PersonOnInvoiceLines = null /* name, role, none: effective */, string? PersonOnInvoiceLinesFrom = null /* project, company */)` | members, not filled |
| `ProjectErrors.cs` | `PersonOnly`, `BillingSettingsRestoreNotSupported`, `RestoreChangesInvoiceLinePerson`, `ResourceRoleCodeInvalid`, `ResourceRoleNameRequired`, `ResourceRoleNameInvalid`, `ResourceRoleExists`, `ResourceRoleNotFound`, `ResourceRoleVersionConflict`, `ResourceRoleCodeNotFound` (`resource.role-not-found`), all with en/et texts (Labels table) | constants |

## Not stubbed, left to the implementer (see the errata)

- `DocumentLine` (Documents) keeps its shape in the stubs. The tests only require that `Description` is the display
  text (ILE1).
- `EInvoiceBuilder` and the outbound worker: ILE2, ILE3.
- `PlanRunner` M1: `RuleInReactorTests` in NewDay.Kernel.Tests.

## Tests per project

| Project | Files |
| --- | --- |
| NewDay.Modules.Projects.Tests | `InvoiceLinePersonKit.cs`, `InvoiceLinePersonSettingsTests.cs` (IL1–IL12, IL8b), `InvoiceLineTextTests.cs` (IL13a–IL19c, IL25, IL31–IL33, IL35, IL40), `InvoiceLineTextRuleTests.cs` (IL18, IL24, IL26–IL29, IL34, the check), `InvoiceLineTextToys.cs`, `InvoiceLinePersonErasureTests.cs` (IL20–IL22c), `InvoiceLinePersonPropertyTests.cs` (IL100–IL102), `InvoiceLinePersonPostgresTests.cs` (IL13a/c, IL19 at rest, IL22d, IL30), `Fixtures/il40-*.json`; `TimeAndMaterialsBillingTests.cs` (J32), `ProjectsRegistrationTests.cs` |
| NewDay.Kernel.Tests | `RuleBindings/RuleInReactorTests.cs` (M1), `PersonalDataTextTests.cs` |
| NewDay.Modules.Sales.Tests | `SalesLineTextTests.cs` |
| NewDay.Modules.Documents.Tests | `DocumentLinePersonTextTests.cs` (IL13c, IL21, IL22 PDF model) |
| NewDay.Modules.EInvoicing.Tests | `EInvoicePersonItemNameTests.cs` (IL13c, IL21b, N1, N3); csproj references Projects |
| NewDay.Localization.EU.Tests / .EE.Tests | N62 / N70 round trips: no `PersonItemName` |
| NewDay.Modules.Crm.Tests | `QuotePersonTextTests.cs` (IL19d) |
| NewDay.Modules.Contracts.Tests / NewDay.Modules.Orders.Tests | IL19e in `ContractPropertyTests` invariants and OR120 |
| NewDay.Contracts.Tests | `InvoiceLinePersonContractTests.cs` (IL19f, IL23); `ProjectContractTests`, `ProvenanceContractTests` (PV40) lists |
| NewDay.Host.Tests | `ProjectCommandScopeTests` (scopes) |
| NewDay.Architecture.Tests | `UpdateCommandOptionalTests` (`resource-role.update`, `resource.update.RoleCode`) |
| NewDay.Modules.Payments.Tests | PD52 extended (`PersonalDataPaymentsTests`) |
| NewDay.DemoData.Tests | DD52 without the exception, IL41, IL42 (`LocalTargetTests`), `ResourceRoleDemoTests.cs`, version renumbering (ILE8), `ActorTable` |
