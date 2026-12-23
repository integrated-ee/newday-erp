namespace NewDay.Modules.Projects;

/// <summary>
/// The projects module's views (spec services J64–J67): lists and forms as data, served by <c>GET /views</c>. They name
/// only fields of the generated contracts, which the web app checks before it uses a view. Pickers come from
/// <c>[Reference]</c> on the commands.
/// </summary>
internal static class ProjectViews
{
    /// <summary>The project list ("Projects").</summary>
    internal const string ProjectList = """
        {
          "id": "project.list",
          "version": 1,
          "kind": "grid",
          "title": { "et": "Projektid", "en": "Projects" },
          "query": "project.list",
          "section": { "id": "projects", "title": { "en": "Projects and services", "et": "Projektid ja teenused" }, "order": 40 },
          "navOrder": 10,
          "create": { "view": "project.create" },
          "columns": [
            { "field": "code" },
            { "field": "name" },
            { "field": "billingMethod" },
            { "field": "startDate" },
            { "field": "endDate" },
            { "field": "budgetValue" }
          ],
          "filters": [
            { "field": "billingMethod" }
          ]
        }
        """;

    /// <summary>The resource list ("Resources").</summary>
    internal const string ResourceList = """
        {
          "id": "resource.list",
          "version": 1,
          "kind": "grid",
          "title": { "et": "Ressursid", "en": "Resources" },
          "query": "resource.list",
          "section": { "id": "projects", "title": { "en": "Projects and services", "et": "Projektid ja teenused" }, "order": 40 },
          "navOrder": 20,
          "create": { "view": "resource.create" },
          "columns": [
            { "field": "name" },
            { "field": "calendarCode" },
            { "field": "unitPrice" },
            { "field": "blocked" }
          ],
          "filters": [
            { "field": "blocked" }
          ]
        }
        """;

    /// <summary>The time and expense list ("Time and expenses"), newest first; filter <c>status</c> = submitted for approval.</summary>
    internal const string EntryList = """
        {
          "id": "project-entry.list",
          "version": 1,
          "kind": "grid",
          "title": { "et": "Aeg ja kulud", "en": "Time and expenses" },
          "query": "project-entry.list",
          "section": { "id": "projects", "title": { "en": "Projects and services", "et": "Projektid ja teenused" }, "order": 40 },
          "navOrder": 30,
          "create": { "view": "project-entry.record-time" },
          "columns": [
            { "field": "date" },
            { "field": "projectCode" },
            { "field": "taskCode" },
            { "field": "kind" },
            { "field": "resourceName" },
            { "field": "description" },
            { "field": "quantity" },
            { "field": "value" },
            { "field": "status" },
            { "field": "invoiceNo" }
          ],
          "filters": [
            { "field": "projectCode" },
            { "field": "kind" },
            { "field": "billable" },
            { "field": "status" },
            { "field": "date" }
          ]
        }
        """;

    /// <summary>The project form.</summary>
    internal const string CreateProject = """
        {
          "id": "project.create",
          "version": 1,
          "kind": "form",
          "title": { "et": "Uus projekt", "en": "New project" },
          "command": "project.create",
          "sections": [
            {
              "id": "project",
              "columns": 2,
              "fields": [
                { "field": "projectCode" },
                { "field": "name" },
                { "field": "customerId" },
                { "field": "billingMethod" },
                { "field": "productGroup" },
                { "field": "taxCategory" },
                { "field": "startDate" },
                { "field": "endDate" }
              ]
            },
            { "id": "tasks", "title": { "et": "Ülesanded", "en": "Tasks" }, "columns": 1, "fields": [{ "field": "tasks" }] },
            { "id": "budget", "title": { "et": "Eelarve", "en": "Budget" }, "columns": 1, "fields": [{ "field": "budget" }] },
            { "id": "plan", "title": { "et": "Arveldusplaan", "en": "Billing plan" }, "columns": 1, "fields": [{ "field": "billingPlan" }] },
            { "id": "prices", "title": { "et": "Hinnad ja dimensioonid", "en": "Prices and dimensions" }, "columns": 1, "fields": [{ "field": "resourcePrices" }, { "field": "dimensions" }] }
          ]
        }
        """;

    /// <summary>
    /// The project change form ("Change project", spec services J80): the create form's sections and titles, with the
    /// fields <c>project.update</c> takes. Expected version is not shown; the record's Edit action fills it in.
    /// </summary>
    internal const string UpdateProject = """
        {
          "id": "project.update",
          "version": 1,
          "kind": "form",
          "title": { "et": "Muuda projekti", "en": "Change project" },
          "command": "project.update",
          "sections": [
            {
              "id": "project",
              "columns": 2,
              "fields": [
                { "field": "projectCode" },
                { "field": "name" },
                { "field": "startDate" },
                { "field": "endDate" }
              ]
            },
            { "id": "tasks", "title": { "et": "Ülesanded", "en": "Tasks" }, "columns": 1, "fields": [{ "field": "tasks" }] },
            { "id": "budget", "title": { "et": "Eelarve", "en": "Budget" }, "columns": 1, "fields": [{ "field": "budget" }] },
            { "id": "plan", "title": { "et": "Arveldusplaan", "en": "Billing plan" }, "columns": 1, "fields": [{ "field": "billingPlan" }] },
            { "id": "prices", "title": { "et": "Hinnad ja dimensioonid", "en": "Prices and dimensions" }, "columns": 1, "fields": [{ "field": "resourcePrices" }, { "field": "dimensions" }] }
          ]
        }
        """;

    /// <summary>The resource form.</summary>
    internal const string CreateResource = """
        {
          "id": "resource.create",
          "version": 1,
          "kind": "form",
          "title": { "et": "Uus ressurss", "en": "New resource" },
          "command": "resource.create"
        }
        """;

    /// <summary>The time entry form.</summary>
    internal const string RecordTime = """
        {
          "id": "project-entry.record-time",
          "version": 1,
          "kind": "form",
          "title": { "et": "Registreeri aeg", "en": "Record time" },
          "command": "project-entry.record-time",
          "sections": [
            {
              "id": "entry",
              "columns": 2,
              "fields": [
                { "field": "projectCode" },
                { "field": "taskCode" },
                { "field": "resourceId" },
                { "field": "date" },
                { "field": "hours" },
                { "field": "billable" },
                { "field": "description" }
              ]
            }
          ]
        }
        """;

    /// <summary>The expense form.</summary>
    internal const string RecordExpense = """
        {
          "id": "project-entry.record-expense",
          "version": 1,
          "kind": "form",
          "title": { "et": "Registreeri kulu", "en": "Record expense" },
          "command": "project-entry.record-expense",
          "sections": [
            {
              "id": "entry",
              "columns": 2,
              "fields": [
                { "field": "projectCode" },
                { "field": "taskCode" },
                { "field": "resourceId" },
                { "field": "date" },
                { "field": "amount" },
                { "field": "billableAmount" },
                { "field": "billable" },
                { "field": "description" }
              ]
            }
          ]
        }
        """;

    /// <summary>The time-and-materials invoice form, with its simulated journal lines.</summary>
    internal const string InvoiceTimeAndExpenses = """
        {
          "id": "project.invoice-time-and-expenses",
          "version": 1,
          "kind": "form",
          "title": { "et": "Arvelda aeg ja kulud", "en": "Invoice time and expenses" },
          "command": "project.invoice-time-and-expenses",
          "preview": "journal-lines",
          "totals": [
            { "label": { "et": "Netosumma", "en": "Net" }, "event": "sales.invoice-posted", "field": "net" },
            { "label": { "et": "Käibemaks", "en": "VAT" }, "event": "sales.invoice-posted", "field": "tax" },
            { "label": { "et": "Kokku", "en": "Total" }, "event": "sales.invoice-posted", "field": "total" }
          ]
        }
        """;

    /// <summary>The resource role form.</summary>
    internal const string CreateResourceRole = """
        {
          "id": "resource-role.create",
          "version": 1,
          "kind": "form",
          "title": { "et": "Uus ressursi roll", "en": "New resource role" },
          "command": "resource-role.create"
        }
        """;

    /// <summary>Every view, in navigation order.</summary>
    internal static IReadOnlyList<string> All { get; } = [ProjectList, ResourceList, EntryList, CreateProject, UpdateProject, CreateResource, CreateResourceRole, RecordTime, RecordExpense, InvoiceTimeAndExpenses];
}
