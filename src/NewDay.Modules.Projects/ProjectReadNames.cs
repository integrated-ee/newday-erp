namespace NewDay.Modules.Projects;

/// <summary>Names of the projects module's read surface: record entities, queries and lookups (spec services J64–J67).</summary>
public static class ProjectReadNames
{
    /// <summary>The resource record (<c>/records/resource/{resourceId}</c>) and lookup.</summary>
    public const string Resource = "resource";

    /// <summary>The project record (<c>/records/project/{code}</c>) and lookup.</summary>
    public const string Project = "project";

    /// <summary>The time or expense entry record (<c>/records/project-entry/{entryId}</c>).</summary>
    public const string Entry = "project-entry";

    /// <summary>The resources of the company, by name.</summary>
    public const string ResourceList = "resource.list";

    /// <summary>The projects of the company, by code.</summary>
    public const string ProjectList = "project.list";

    /// <summary>The time and expense entries of the company, newest first; filters <c>projectCode</c>, <c>kind</c>, <c>billable</c>, <c>status</c>, a date range.</summary>
    public const string EntryList = "project-entry.list";

    /// <summary>The resource role record (<c>/records/resource-role/{code}</c>) and lookup (spec invoice-line-person-names, <i>Read side</i>).</summary>
    public const string ResourceRole = "resource-role";

    /// <summary>The resource roles of the company, by code.</summary>
    public const string ResourceRoleList = "resource-role.list";

    /// <summary>
    /// The company's project billing settings (setup): the query the Projects setup lists, one row that opens the record
    /// <see cref="BillingSettingsRecord"/>.
    /// </summary>
    public const string BillingSettings = "project.billing-settings";

    /// <summary>The billing settings record (<c>/records/project-billing-settings/company</c>), with the action <i>Set billing settings</i>.</summary>
    public const string BillingSettingsRecord = "project-billing-settings";
}
