using System.Globalization;
using NewDay.Kernel;

namespace NewDay.Modules.Projects;

// Invoice line person names (docs/specs/invoice-line-person-names.md, #508).

/// <summary>
/// What a time line of a project invoice says about the person (spec invoice-line-person-names decision 1). JSON
/// <c>name</c>, <c>role</c>, <c>none</c>. The effective value for a project is its override, else the company setting,
/// else <see cref="Role"/>.
/// </summary>
public enum InvoiceLinePerson
{
    /// <summary>The person's name, sealed with the person's document key, in <c>personText</c>.</summary>
    Name,

    /// <summary>The person's role (the default).</summary>
    Role,

    /// <summary>Nothing about the person.</summary>
    None,
}

/// <summary>
/// Sets the company's choice of what time lines of project invoices say about the person (decision 2): record
/// <c>projects.billing-settings/{company}</c>. Person-only (decision 4), with a reason. No record means <c>role</c>;
/// setting the value already in effect saves nothing.
/// </summary>
/// <param name="CommandId">The command id.</param>
/// <param name="PersonOnInvoiceLines">The company's value.</param>
[ContractName("project.set-billing-settings")]
[RequiresReason]
[Label("en", "Set project billing settings")]
[Label("et", "Määra projektide arveldamise seaded")]
public sealed record SetProjectBillingSettings(
    Guid CommandId,
    [Label("en", "Person on invoice lines"), Label("et", "Isik arve ridadel")] InvoiceLinePerson PersonOnInvoiceLines) : Command(CommandId);

/// <summary>The state of <c>projects.billing-settings/{company}</c> (decision 2).</summary>
/// <param name="PersonOnInvoiceLines">The company's value.</param>
/// <param name="Version">The record version.</param>
public sealed record ProjectBillingSettingsState(InvoiceLinePerson PersonOnInvoiceLines, long Version);

/// <summary>
/// Sets or clears a project's override of the company setting (decision 3). Person-only (decision 4), with a reason.
/// An explicit null clears the override. Accepted on any existing project.
/// </summary>
/// <param name="CommandId">The command id.</param>
/// <param name="ProjectCode">The project.</param>
/// <param name="PersonOnInvoiceLines">The project's value, or null for the company setting.</param>
/// <param name="ExpectedVersion">The project version the caller looked at, or null.</param>
[ContractName("project.set-invoice-line-person")]
[RequiresReason]
[Label("en", "Set person on invoice lines")]
[Label("et", "Määra isik arve ridadel")]
public sealed record SetProjectInvoiceLinePerson(
    Guid CommandId,
    [Label("en", "Project"), Label("et", "Projekt"), Reference(ProjectReadNames.Project)] string ProjectCode,
    [Label("en", "Person on invoice lines"), Label("et", "Isik arve ridadel")] InvoiceLinePerson? PersonOnInvoiceLines,
    [Label("en", "Expected version"), Label("et", "Oodatav versioon")] long? ExpectedVersion = null) : Command(CommandId);

/// <summary>Creates a resource role (decision 5): record <c>projects.resource-role/{company}:{code}</c>.</summary>
/// <param name="CommandId">The command id.</param>
/// <param name="Code">1–20 characters: A–Z, 0–9, '.', '-' or '_'.</param>
/// <param name="Name">The role's name as invoices show it; required, at most 100 characters.</param>
[ContractName("resource-role.create")]
[Keywords("en", "new resource role")]
[Keywords("et", "uus ressursi roll")]
[Label("en", "Create resource role")]
[Label("et", "Loo ressursi roll")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record CreateResourceRole(
    Guid CommandId,
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [NotPersonalData("a role's name, e.g. Konsultant, not a person's")] [Label("en", "Name"), Label("et", "Nimi")] string Name) : Command(CommandId);

/// <summary>Renames a resource role (decision 5). Leaving the name unchanged saves nothing.</summary>
/// <param name="CommandId">The command id.</param>
/// <param name="Code">The role.</param>
/// <param name="Name">The new name.</param>
/// <param name="ExpectedVersion">The role version the caller looked at, or null.</param>
[ContractName("resource-role.update")]
[Label("en", "Change resource role")]
[Label("et", "Muuda ressursi rolli")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record UpdateResourceRole(
    Guid CommandId,
    [Label("en", "Role"), Label("et", "Roll"), Reference(ProjectReadNames.ResourceRole)] string Code,
    [NotPersonalData("a role's name, e.g. Konsultant, not a person's")] [Label("en", "Name"), Label("et", "Nimi")] string Name,
    [Label("en", "Expected version"), Label("et", "Oodatav versioon")] long? ExpectedVersion = null) : Command(CommandId);

/// <summary>The state of <c>projects.resource-role/{company}:{code}</c>.</summary>
/// <param name="Code">The role code.</param>
/// <param name="Name">The role name: company master data, not personal data.</param>
/// <param name="Version">The record version.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ResourceRoleState(string Code, [NotPersonalData("a role's name, e.g. Konsultant, not a person's")] string Name, long Version);

/// <summary>
/// What an entry line of a billing request is (decision 6): parallel to <see cref="ProjectBillingRequested.Lines"/>.
/// The line text is composed from it when the invoice is built.
/// </summary>
/// <param name="EntryId">The entry.</param>
/// <param name="Kind">Time or expense.</param>
/// <param name="Date">The entry's date.</param>
/// <param name="ResourceId">The entry's resource, or null (an expense without one).</param>
public sealed record ProjectBillingLineRef(Guid EntryId, ProjectEntryKind Kind, DateOnly Date, Guid? ResourceId);

/// <summary>The request of the decision rule <c>projects.invoice-line-text</c> (decision 7, <i>The slot</i>).</summary>
/// <param name="Company">The company.</param>
/// <param name="ProjectCode">The project.</param>
/// <param name="Kind">Time or expense.</param>
/// <param name="Date">The entry's date.</param>
/// <param name="Description">The entry's own description.</param>
/// <param name="Person">The effective value for the project.</param>
/// <param name="ResourceId">The entry's resource, or null.</param>
/// <param name="ResourceName">The resource's name; null when there is no resource or the subject is erased.</param>
/// <param name="RoleCode">The resource's role, or null.</param>
/// <param name="RoleName">The role's name, or null.</param>
[ContractName("projects.invoice-line-text-request")]
public sealed record InvoiceLineTextRequest(
    CompanyId Company,
    string ProjectCode,
    ProjectEntryKind Kind,
    DateOnly Date,
    string Description,
    InvoiceLinePerson Person,
    Guid? ResourceId,
    [PersonalData("resource", nameof(ResourceId))] string? ResourceName,
    string? RoleCode,
    string? RoleName) : IRuleRequest;

/// <summary>The result of <c>projects.invoice-line-text</c>: the plaintext line and, only under <c>name</c>, the line with the name.</summary>
/// <param name="Text">The plaintext line text; never names the person.</param>
/// <param name="PersonText">The line as it names the person, or null.</param>
[ContractName("projects.invoice-line-text-result")]
public sealed record InvoiceLineText(string Text, string? PersonText);

/// <summary>The decision rules of the projects module (decision 7).</summary>
public static class ProjectSlots
{
    /// <summary>The slot name of the invoice line text rule.</summary>
    public const string InvoiceLineTextSlot = "projects.invoice-line-text";

    /// <summary>The problem texts of the slot's check (<i>Check</i>), in check order.</summary>
    public const string TextEmpty = "The line text is empty.";

    /// <summary>Check 2: the plaintext names the person.</summary>
    public const string TextNamesPerson = "The line text must not name the person; put the name in personText.";

    /// <summary>Check 3: a person text where none is allowed.</summary>
    public const string PersonTextNotAllowed = "A person text is allowed only when the setting is name and the person's name is available.";

    /// <summary>Check 4: an empty person text.</summary>
    public const string PersonTextEmpty = "The person text is empty.";

    /// <summary>
    /// <c>projects.invoice-line-text</c>: a chained decision rule whose initial value is the built-in rule and whose check
    /// refuses a result that leaks the name into the plaintext (decision 10).
    /// </summary>
    public static ProviderSlot<InvoiceLineTextRequest, InvoiceLineText> InvoiceLineText { get; } =
        ProviderSlot.Chained<InvoiceLineTextRequest, InvoiceLineText>(InvoiceLineTextSlot, BuiltIn, Check);

    /// <summary>
    /// The built-in rule (<i>Model</i>, "Built-in rule"): an expense is <c>"{d} {Description}"</c> under every setting; a
    /// time line names the role (<c>"{d} {RoleName}: {Description}"</c>, or <c>"{d} {Description}"</c> without a role) under
    /// <c>role</c>, nobody under <c>none</c>, and under <c>name</c> keeps the role text in plaintext and the line with the
    /// person's name, today's text, as the person text. Pure; the date is ISO whatever the culture.
    /// </summary>
    /// <param name="request">The request.</param>
    public static InvoiceLineText BuiltIn(InvoiceLineTextRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var day = request.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var plain = $"{day} {request.Description}";
        if (request.Kind != ProjectEntryKind.Time)
        {
            return new InvoiceLineText(plain, null);
        }

        var role = string.IsNullOrWhiteSpace(request.RoleName) ? plain : $"{day} {request.RoleName}: {request.Description}";
        return request.Person switch
        {
            InvoiceLinePerson.None => new InvoiceLineText(plain, null),
            InvoiceLinePerson.Name when !string.IsNullOrWhiteSpace(request.ResourceName) => new InvoiceLineText(role, $"{day} {request.ResourceName}: {request.Description}"),
            _ => new InvoiceLineText(role, null),
        };
    }

    /// <summary>
    /// The check of a provider's result (<i>Model</i>, "Check"): null when acceptable, else the first problem.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <param name="result">The provider's result.</param>
    public static string? Check(InvoiceLineTextRequest request, InvoiceLineText result)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(result);
        if (string.IsNullOrWhiteSpace(result.Text))
        {
            return TextEmpty;
        }

        if (request.ResourceName is { } name
            && name.Any(char.IsLetter)
            && PersonalDataText.ContainsWords(result.Text, name.Trim())
            && !PersonalDataText.ContainsWords(request.Description ?? "", name.Trim())
            && !PersonalDataText.ContainsWords(request.RoleName ?? "", name.Trim()))
        {
            return TextNamesPerson;
        }

        if (result.PersonText is not null && (request.Person != InvoiceLinePerson.Name || string.IsNullOrWhiteSpace(request.ResourceName)))
        {
            return PersonTextNotAllowed;
        }

        return result.PersonText is not null && string.IsNullOrWhiteSpace(result.PersonText) ? PersonTextEmpty : null;
    }
}
