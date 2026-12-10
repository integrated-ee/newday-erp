using NewDay.Kernel;

namespace NewDay.Modules.Projects;

/// <summary>
/// Stable error codes of the projects module (spec services). Checks shared with other modules keep their codes:
/// <c>customer.not-found</c>, <c>posting.group-not-found</c>, <c>tax.category-not-found</c>, <c>dimension.value-not-found</c>,
/// <c>calendar.not-found</c>, <c>account.*</c>, <c>setup.missing-account</c> and the kernel's <c>period.closed</c>.
/// </summary>
public static class ProjectErrors
{
    /// <summary>
    /// Close blocker (hard, spec period-close PC30–PC35): <c>project.post-wip</c> as of the period end would post. Field
    /// <c>start</c>, rule <c>wip-posted</c>. Args: <c>project</c>, <c>date</c>. Suggests <c>project.post-wip</c>.
    /// </summary>
    [Text("en", "The WIP of project {project} as of {date:date} is not posted.")]
    [Text("et", "Projekti {project} lõpetamata tööd seisuga {date:date} on kirjendamata.")]
    [NextStep("en", "Post the project's WIP as of {date:date}.")]
    [NextStep("et", "Kirjenda projekti lõpetamata tööd seisuga {date:date}.")]
    public const string WipNotPosted = "project.wip-not-posted";

    // --- resources (J6–J10) -----------------------------------------------------------------------

    /// <summary>A resource needs a non-empty id.</summary>
    [Text("en", "The new resource needs an id.")]
    [Text("et", "Uuel ressursil peab olema tunnus.")]
    public const string ResourceIdRequired = "resource.id-required";

    /// <summary>A resource with this id exists. Suggests <c>resource.update</c>.</summary>
    [Text("en", "A resource with this id already exists.")]
    [Text("et", "Selle tunnusega ressurss on juba olemas.")]
    [NextStep("en", "Change the existing resource instead.")]
    [NextStep("et", "Muuda hoopis olemasolevat ressurssi.")]
    public const string ResourceExists = "resource.exists";

    /// <summary>A resource needs a name.</summary>
    [Text("en", "The resource needs a name.")]
    [Text("et", "Ressursil peab olema nimi.")]
    public const string ResourceNameRequired = "resource.name-required";

    /// <summary>A unit cost must be 0 or more with at most 6 decimals.</summary>
    [Text("en", "The unit cost must be 0 or more, with at most 6 decimals.")]
    [Text("et", "Ühiku omahind peab olema 0 või rohkem ja kuni 6 komakohaga.")]
    public const string ResourceUnitCostInvalid = "resource.unit-cost-invalid";

    /// <summary>A unit price must be 0 or more with at most 6 decimals.</summary>
    [Text("en", "The unit price must be 0 or more, with at most 6 decimals.")]
    [Text("et", "Ühiku hind peab olema 0 või rohkem ja kuni 6 komakohaga.")]
    public const string ResourceUnitPriceInvalid = "resource.unit-price-invalid";

    /// <summary>The company has no such resource. Suggests <c>resource.create</c>.</summary>
    [Text("en", "The resource does not exist.")]
    [Text("et", "Sellist ressurssi pole.")]
    [NextStep("en", "Create the resource first.")]
    [NextStep("et", "Loo kõigepealt ressurss.")]
    public const string ResourceNotFound = "resource.not-found";

    /// <summary>The resource changed since the version the caller looked at.</summary>
    [Text("en", "The resource was changed meanwhile. Open it again and repeat the change.")]
    [Text("et", "Ressurssi on vahepeal muudetud. Ava see uuesti ja tee muudatus uuesti.")]
    public const string ResourceVersionConflict = "resource.version-conflict";

    /// <summary>The resource is blocked: no new entries.</summary>
    [Text("en", "The resource is blocked; no new entries can be recorded for it.")]
    [Text("et", "Ressurss on blokeeritud; sellele ei saa uusi kandeid lisada.")]
    [NextStep("en", "Unblock the resource, or record the entry for another resource.")]
    [NextStep("et", "Eemalda ressursilt blokeering või lisa kanne teisele ressursile.")]
    public const string ResourceBlocked = "resource.blocked";

    // --- projects (J11–J17) -----------------------------------------------------------------------

    /// <summary>A project code is not 1–20 uppercase letters, digits, '.', '-' or '_'.</summary>
    [Text("en", "The project code must be 1–20 uppercase letters, digits, '.', '-' or '_'.")]
    [Text("et", "Projekti kood peab olema 1–20 suurtähte, numbrit, '.', '-' või '_'.")]
    public const string ProjectCodeInvalid = "project.code-invalid";

    /// <summary>The company has a project with this code. Suggests <c>project.update</c>.</summary>
    [Text("en", "A project with this code already exists.")]
    [Text("et", "Selle koodiga projekt on juba olemas.")]
    [NextStep("en", "Change the existing project instead.")]
    [NextStep("et", "Muuda hoopis olemasolevat projekti.")]
    public const string ProjectExists = "project.exists";

    /// <summary>A project needs a name.</summary>
    [Text("en", "The project needs a name.")]
    [Text("et", "Projektil peab olema nimi.")]
    public const string ProjectNameRequired = "project.name-required";

    /// <summary>The company has no such project. Suggests <c>project.create</c>.</summary>
    [Text("en", "The project does not exist.")]
    [Text("et", "Sellist projekti pole.")]
    [NextStep("en", "Create the project first.")]
    [NextStep("et", "Loo kõigepealt projekt.")]
    public const string ProjectNotFound = "project.not-found";

    /// <summary>The project changed since the version the caller looked at.</summary>
    [Text("en", "The project was changed meanwhile. Open it again and repeat the change.")]
    [Text("et", "Projekti on vahepeal muudetud. Ava see uuesti ja tee muudatus uuesti.")]
    public const string ProjectVersionConflict = "project.version-conflict";

    /// <summary>A project needs at least one task.</summary>
    [Text("en", "The project needs at least one task.")]
    [Text("et", "Projektil peab olema vähemalt üks ülesanne.")]
    public const string TasksRequired = "project.tasks-required";

    /// <summary>A task code appears twice in the project.</summary>
    [Text("en", "A task code appears twice in the project.")]
    [Text("et", "Ülesande kood esineb projektis kaks korda.")]
    public const string TaskDuplicate = "project.task-duplicate";

    /// <summary>A task code is not 1–20 uppercase letters, digits, '.', '-' or '_'.</summary>
    [Text("en", "The task code must be 1–20 uppercase letters, digits, '.', '-' or '_'.")]
    [Text("et", "Ülesande kood peab olema 1–20 suurtähte, numbrit, '.', '-' või '_'.")]
    public const string TaskCodeInvalid = "project.task-code-invalid";

    /// <summary>A task needs a name.</summary>
    [Text("en", "The task needs a name.")]
    [Text("et", "Ülesandel peab olema nimi.")]
    public const string TaskNameRequired = "project.task-name-required";

    /// <summary>The project has no such task.</summary>
    [Text("en", "The project has no such task.")]
    [Text("et", "Projektil pole sellist ülesannet.")]
    public const string TaskNotFound = "project.task-not-found";

    /// <summary>A task with entries cannot be removed from the project.</summary>
    [Text("en", "A task with entries cannot be removed from the project.")]
    [Text("et", "Kannetega ülesannet ei saa projektist eemaldada.")]
    public const string TaskInUse = "project.task-in-use";

    /// <summary>A budget line names a task the project does not have.</summary>
    [Text("en", "A budget line names a task the project does not have.")]
    [Text("et", "Eelarverida viitab ülesandele, mida projektil pole.")]
    public const string BudgetTaskNotFound = "project.budget-task-not-found";

    /// <summary>A budget quantity must be more than 0 with at most 6 decimals.</summary>
    [Text("en", "The budget quantity must be more than 0, with at most 6 decimals.")]
    [Text("et", "Eelarve kogus peab olema suurem kui 0 ja kuni 6 komakohaga.")]
    public const string BudgetQuantityInvalid = "project.budget-quantity-invalid";

    /// <summary>A budget unit cost or unit price must be 0 or more with at most 6 decimals.</summary>
    [Text("en", "The budget unit cost and unit price must be 0 or more, with at most 6 decimals.")]
    [Text("et", "Eelarve ühiku omahind ja hind peavad olema 0 või rohkem ja kuni 6 komakohaga.")]
    public const string BudgetPriceInvalid = "project.budget-price-invalid";

    /// <summary>A resource has two prices on the project.</summary>
    [Text("en", "The resource has two prices on the project.")]
    [Text("et", "Ressursil on projektis kaks hinda.")]
    public const string ResourcePriceDuplicate = "project.resource-price-duplicate";

    /// <summary>A project's resource price must be 0 or more with at most 6 decimals.</summary>
    [Text("en", "The project's resource price must be 0 or more, with at most 6 decimals.")]
    [Text("et", "Projekti ressursihind peab olema 0 või rohkem ja kuni 6 komakohaga.")]
    public const string ResourcePriceInvalid = "project.resource-price-invalid";

    /// <summary>The end date is before the start date.</summary>
    [Text("en", "The end date is before the start date.")]
    [Text("et", "Lõppkuupäev on enne alguskuupäeva.")]
    public const string EndBeforeStart = "project.end-before-start";

    /// <summary>A time-and-materials project has no billing plan.</summary>
    [Text("en", "A time-and-materials project has no billing plan.")]
    [Text("et", "Aja ja materjali projektil ei ole arveldusplaani.")]
    public const string BillingPlanNotAllowed = "project.billing-plan-not-allowed";

    /// <summary>A fixed-price or milestone project needs a billing plan.</summary>
    [Text("en", "A fixed-price or milestone project needs a billing plan.")]
    [Text("et", "Kindla hinnaga või etapipõhisel projektil peab olema arveldusplaan.")]
    public const string BillingPlanRequired = "project.billing-plan-required";

    /// <summary>A billing plan amount must be more than 0 with at most the currency's decimals.</summary>
    [Text("en", "The billing plan amount must be more than 0, within the currency's decimals.")]
    [Text("et", "Arveldusplaani summa peab olema suurem kui 0 ja valuuta komakohtade piires.")]
    public const string PlanLineAmountInvalid = "project.plan-line-amount-invalid";

    /// <summary>A billing plan line code appears twice.</summary>
    [Text("en", "A billing plan line code appears twice.")]
    [Text("et", "Arveldusplaani rea kood esineb kaks korda.")]
    public const string PlanLineDuplicate = "project.plan-line-duplicate";

    /// <summary>A billing plan line code is not 1–20 characters of A–Z, 0–9, '.', '-' or '_'.</summary>
    [Text("en", "The billing plan line code must be 1–20 characters: A–Z, 0–9, '.', '-' or '_'.")]
    [Text("et", "Arveldusplaani rea kood peab olema 1–20 märki: A–Z, 0–9, '.', '-' või '_'.")]
    public const string PlanLineCodeInvalid = "project.plan-line-code-invalid";

    /// <summary>A billing plan line needs a description.</summary>
    [Text("en", "The billing plan line needs a description.")]
    [Text("et", "Arveldusplaani real peab olema kirjeldus.")]
    public const string PlanLineDescriptionRequired = "project.plan-line-description-required";

    /// <summary>An invoiced plan line or a completed milestone cannot be changed or removed.</summary>
    [Text("en", "An invoiced plan line or a completed milestone cannot be changed or removed.")]
    [Text("et", "Arveldatud plaanirida või lõpetatud etappi ei saa muuta ega eemaldada.")]
    public const string PlanLineLocked = "project.plan-line-locked";

    /// <summary>The project has no billing plan line with this code.</summary>
    [Text("en", "The project has no billing plan line with this code.")]
    [Text("et", "Projektil pole selle koodiga arveldusplaani rida.")]
    public const string PlanLineNotFound = "project.plan-line-not-found";

    // --- entries (J18–J31) ------------------------------------------------------------------------

    /// <summary>An entry needs a non-empty id.</summary>
    [Text("en", "The new entry needs an id.")]
    [Text("et", "Uuel kandel peab olema tunnus.")]
    public const string EntryIdRequired = "project-entry.id-required";

    /// <summary>An entry with this id exists.</summary>
    [Text("en", "An entry with this id already exists.")]
    [Text("et", "Selle tunnusega kanne on juba olemas.")]
    public const string EntryExists = "project-entry.exists";

    /// <summary>Hours must be more than 0, at most 24, with at most 2 decimals.</summary>
    [Text("en", "Hours must be more than 0 and at most 24, with at most 2 decimals.")]
    [Text("et", "Tunnid peavad olema suuremad kui 0 ja kuni 24, kuni 2 komakohaga.")]
    public const string HoursInvalid = "project-entry.hours-invalid";

    /// <summary>An entry needs a description.</summary>
    [Text("en", "The entry needs a description.")]
    [Text("et", "Kandel peab olema kirjeldus.")]
    public const string DescriptionRequired = "project-entry.description-required";

    /// <summary>The entry's date is outside the project's start and end dates.</summary>
    [Text("en", "The entry's date is outside the project's start and end dates.")]
    [Text("et", "Kande kuupäev on väljaspool projekti algus- ja lõppkuupäeva.")]
    public const string OutsideProjectDates = "project-entry.outside-project-dates";

    /// <summary>The resource's hours on the day would exceed 24.</summary>
    [Text("en", "The resource's hours on this day would exceed 24.")]
    [Text("et", "Ressursi tunnid sellel päeval ületaksid 24.")]
    public const string DayOver24Hours = "project-entry.day-over-24-hours";

    /// <summary>Entries on a fixed-price or milestone project are not billable.</summary>
    [Text("en", "Entries on a fixed-price or milestone project are not billable.")]
    [Text("et", "Kindla hinnaga või etapipõhise projekti kanded ei ole arveldatavad.")]
    public const string BillableNotAllowed = "project-entry.billable-not-allowed";

    /// <summary>An expense amount must be more than 0 with at most the currency's decimals.</summary>
    [Text("en", "The expense amount must be more than 0, within the currency's decimals.")]
    [Text("et", "Kulu summa peab olema suurem kui 0 ja valuuta komakohtade piires.")]
    public const string AmountInvalid = "project-entry.amount-invalid";

    /// <summary>A billable amount must be 0 or more with at most the currency's decimals.</summary>
    [Text("en", "The billable amount must be 0 or more, within the currency's decimals.")]
    [Text("et", "Arveldatav summa peab olema 0 või rohkem ja valuuta komakohtade piires.")]
    public const string BillableAmountInvalid = "project-entry.billable-amount-invalid";

    /// <summary>Only a signed-in person approves entries; agents and integrations may record them.</summary>
    [Text("en", "Only a signed-in person can approve entries.")]
    [Text("et", "Kandeid saab kinnitada ainult sisse loginud inimene.")]
    public const string ApprovalNeedsPerson = "project-entry.approval-needs-person";

    /// <summary>Name at least one entry.</summary>
    [Text("en", "Name at least one entry.")]
    [Text("et", "Vali vähemalt üks kanne.")]
    public const string EntriesRequired = "project-entry.entries-required";

    /// <summary>The company has no such entry.</summary>
    [Text("en", "The entry does not exist.")]
    [Text("et", "Sellist kannet pole.")]
    public const string EntryNotFound = "project-entry.not-found";

    /// <summary>An entry appears twice in the list.</summary>
    [Text("en", "An entry appears twice in the list.")]
    [Text("et", "Kanne esineb loetelus kaks korda.")]
    public const string EntryDuplicate = "project-entry.duplicate";

    /// <summary>The entry is not waiting for approval.</summary>
    [Text("en", "The entry is not waiting for approval.")]
    [Text("et", "Kanne ei oota kinnitamist.")]
    public const string EntryNotSubmitted = "project-entry.not-submitted";

    /// <summary>The entry is not approved. Suggests <c>project-entry.reject</c> for a submitted entry.</summary>
    [Text("en", "The entry is not approved.")]
    [Text("et", "Kanne pole kinnitatud.")]
    [NextStep("en", "Approve or reject the entry first.")]
    [NextStep("et", "Kinnita kanne või lükka see kõigepealt tagasi.")]
    public const string EntryNotApproved = "project-entry.not-approved";

    /// <summary>The entry is invoiced and cannot be reversed. Suggests <c>sales.post-credit-memo</c>.</summary>
    [Text("en", "The entry is invoiced and cannot be reversed.")]
    [Text("et", "Kanne on arveldatud ja seda ei saa tühistada.")]
    [NextStep("en", "Credit the invoice instead.")]
    [NextStep("et", "Koosta hoopis arvele kreeditarve.")]
    public const string EntryInvoiced = "project-entry.invoiced";

    /// <summary>The entry is already invoiced (the error names the invoice).</summary>
    [Text("en", "The entry is already invoiced.")]
    [Text("et", "Kanne on juba arveldatud.")]
    public const string EntryAlreadyInvoiced = "project-entry.already-invoiced";

    /// <summary>The entry is not billable.</summary>
    [Text("en", "The entry is not billable.")]
    [Text("et", "Kanne ei ole arveldatav.")]
    public const string EntryNotBillable = "project-entry.not-billable";

    /// <summary>The entry belongs to another project.</summary>
    [Text("en", "The entry belongs to another project.")]
    [Text("et", "Kanne kuulub teise projekti.")]
    public const string EntryNotInProject = "project-entry.not-in-project";

    /// <summary>The entry is dated after the billing period's end (<c>upTo</c>).</summary>
    [Text("en", "The entry is dated after the end of the billing period.")]
    [Text("et", "Kande kuupäev on pärast arveldusperioodi lõppu.")]
    public const string EntryAfterUpTo = "project-entry.after-up-to";

    // --- billing (J32–J52) ------------------------------------------------------------------------

    /// <summary>The command does not fit the project's billing method.</summary>
    [Text("en", "This does not fit the project's billing method.")]
    [Text("et", "See ei sobi projekti arveldusviisiga.")]
    public const string BillingMethodMismatch = "project.billing-method-mismatch";

    /// <summary>No approved, billable, uninvoiced entry up to the date.</summary>
    [Text("en", "There are no approved, billable, uninvoiced entries up to this date.")]
    [Text("et", "Selle kuupäevani pole kinnitatud, arveldatavaid ja arveldamata kandeid.")]
    public const string NothingToBill = "project.nothing-to-bill";

    /// <summary>The sales invoice of a project billing came to another net than the entries or plan lines it billed (a defect; nothing is marked).</summary>
    [Text("en", "The project invoice came to a different net amount than what it billed.")]
    [Text("et", "Projekti arve netosumma erineb arveldatust.")]
    public const string InvoiceMismatch = "project.invoice-mismatch";

    /// <summary>Name at least one billing plan line.</summary>
    [Text("en", "Name at least one billing plan line.")]
    [Text("et", "Vali vähemalt üks arveldusplaani rida.")]
    public const string PlanLinesRequired = "project.plan-lines-required";

    /// <summary>The plan line is already invoiced.</summary>
    [Text("en", "The plan line is already invoiced.")]
    [Text("et", "Plaanirida on juba arveldatud.")]
    public const string PlanLineInvoiced = "project.plan-line-invoiced";

    /// <summary>The milestone is not completed. Suggests <c>project.complete-milestone</c>.</summary>
    [Text("en", "The milestone is not completed.")]
    [Text("et", "Etapp pole lõpetatud.")]
    [NextStep("en", "Complete the milestone first.")]
    [NextStep("et", "Lõpeta kõigepealt etapp.")]
    public const string MilestoneNotCompleted = "project.milestone-not-completed";

    /// <summary>The milestone is already completed.</summary>
    [Text("en", "The milestone is already completed.")]
    [Text("et", "Etapp on juba lõpetatud.")]
    public const string MilestoneAlreadyCompleted = "project.milestone-already-completed";

    /// <summary>Plan lines with different tax points cannot share one invoice.</summary>
    [Text("en", "Plan lines with different tax points cannot share one invoice.")]
    [Text("et", "Erineva maksustamise hetkega plaaniread ei saa olla samal arvel.")]
    public const string PlanLineDatesDiffer = "project.plan-line-dates-differ";

    // --- WIP (J53–J60) ----------------------------------------------------------------------------

    /// <summary>The WIP account and the WIP revenue account must differ.</summary>
    [Text("en", "The WIP account and the WIP revenue account must differ.")]
    [Text("et", "Lõpetamata töö konto ja lõpetamata töö tulu konto peavad erinema.")]
    public const string WipAccountsSame = "project.wip-accounts-same";

    /// <summary>The as-of date is before the project's last WIP posting.</summary>
    [Text("en", "The date is before the project's last WIP posting.")]
    [Text("et", "Kuupäev on enne projekti viimast lõpetamata töö kannet.")]
    public const string WipAsOfBeforeLast = "project.wip-as-of-before-last";

    /// <summary>
    /// A credit memo with lines credits part of a project invoice (docs/specs/orders.md S4); a project invoice is credited
    /// whole, so its time and expenses are uninvoiced again as a whole.
    /// </summary>
    [Text("en", "A project invoice is credited whole.")]
    [Text("et", "Projekti arve krediteeritakse tervikuna.")]
    [NextStep("en", "Leave the lines out to credit the whole invoice.")]
    [NextStep("et", "Jäta read välja, et krediteerida kogu arve.")]
    public const string PartialCreditNotAllowed = "project.partial-credit-not-allowed";

    // --- invoice line person names (spec invoice-line-person-names, #508) ---------------------------------------------

    /// <summary>Only a person may choose what invoices say about employees (decision 4). No field, rule <c>person-only</c>.</summary>
    [Text("en", "Only a person can choose what invoices say about employees.")]
    [Text("et", "Seda, mida arved töötajate kohta ütlevad, saab valida ainult inimene.")]
    public const string PersonOnly = "project.person-only";

    /// <summary>
    /// <c>record.restore-version</c> of a <c>projects.billing-settings/*</c> record (decision 2, M5). Field <c>record</c>, rule
    /// <c>billing-settings-restore-command</c>. Suggests <c>project.set-billing-settings</c>.
    /// </summary>
    [Text("en", "Billing settings are changed with Set project billing settings, not by restoring a version.")]
    [Text("et", "Arveldamise seadeid muudetakse käsuga „Määra projektide arveldamise seaded“, mitte versiooni taastamisega.")]
    [NextStep("en", "Set the project billing settings instead.")]
    [NextStep("et", "Määra hoopis projektide arveldamise seaded.")]
    public const string BillingSettingsRestoreNotSupported = "project.billing-settings-restore-not-supported";

    /// <summary>
    /// <c>record.restore-version</c> of a project whose restored override differs from the current one (decision 3, M5).
    /// Field <c>record</c>, rule <c>invoice-line-person-command</c>. Suggests <c>project.set-invoice-line-person</c>.
    /// </summary>
    [Text("en", "Restoring this version would change the person on invoice lines; use Set person on invoice lines.")]
    [Text("et", "Selle versiooni taastamine muudaks isikut arve ridadel; kasuta käsku „Määra isik arve ridadel“.")]
    [NextStep("en", "Set the person on invoice lines instead.")]
    [NextStep("et", "Määra hoopis isik arve ridadel.")]
    public const string RestoreChangesInvoiceLinePerson = "project.restore-changes-invoice-line-person";

    /// <summary>A role code is not 1–20 characters of A–Z, 0–9, '.', '-' or '_'. Field <c>code</c>, rule <c>code-format</c>.</summary>
    [Text("en", "'{code}' is not a valid role code: 1–20 characters, A–Z, 0–9, '.', '-' or '_'.")]
    [Text("et", "'{code}' ei ole sobiv rolli kood: 1–20 märki, A–Z, 0–9, '.', '-' või '_'.")]
    public const string ResourceRoleCodeInvalid = "resource-role.code-invalid";

    /// <summary>A role needs a name. Field <c>name</c>, rule <c>name-required</c>.</summary>
    [Text("en", "A role needs a name.")]
    [Text("et", "Rollil peab olema nimi.")]
    public const string ResourceRoleNameRequired = "resource-role.name-required";

    /// <summary>A role name has more than 100 characters. Field <c>name</c>, rule <c>name-length</c>.</summary>
    [Text("en", "A role name has at most 100 characters.")]
    [Text("et", "Rolli nimes on kuni 100 märki.")]
    public const string ResourceRoleNameInvalid = "resource-role.name-invalid";

    /// <summary>A role with this code exists. Field <c>code</c>, rule <c>code-unique</c>. Suggests <c>resource-role.update</c>.</summary>
    [Text("en", "Role {code} already exists.")]
    [Text("et", "Roll {code} on juba olemas.")]
    [NextStep("en", "Change the existing role instead.")]
    [NextStep("et", "Muuda hoopis olemasolevat rolli.")]
    public const string ResourceRoleExists = "resource-role.exists";

    /// <summary>The company has no such role. Field <c>code</c>, rule <c>role-exists</c>. Suggests <c>resource-role.create</c>.</summary>
    [Text("en", "Role {code} does not exist.")]
    [Text("et", "Rolli {code} ei ole olemas.")]
    [NextStep("en", "Create the role first.")]
    [NextStep("et", "Loo kõigepealt roll.")]
    public const string ResourceRoleNotFound = "resource-role.not-found";

    /// <summary>The role changed since the version the caller looked at. Field <c>expectedVersion</c>, rule <c>version-current</c>.</summary>
    [Text("en", "Role {code} was changed meanwhile; open it again.")]
    [Text("et", "Rolli {code} on vahepeal muudetud; ava see uuesti.")]
    public const string ResourceRoleVersionConflict = "resource-role.version-conflict";

    /// <summary>A resource names a role the company does not have. Field <c>roleCode</c>, rule <c>role-exists</c>. Suggests <c>resource-role.create</c>.</summary>
    [Text("en", "Role {code} does not exist.")]
    [Text("et", "Rolli {code} ei ole olemas.")]
    [NextStep("en", "Create the role first.")]
    [NextStep("et", "Loo kõigepealt roll.")]
    public const string ResourceRoleCodeNotFound = "resource.role-not-found";
}
