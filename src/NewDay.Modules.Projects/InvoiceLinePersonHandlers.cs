using System.Globalization;
using NewDay.Kernel;

namespace NewDay.Modules.Projects;

/// <summary>
/// Handlers of invoice line person names (docs/specs/invoice-line-person-names.md, #508): the company setting
/// <c>projects.billing-settings/{company}</c> (decision 2), the project override (decision 3), both person-only (decision
/// 4), the resource roles (decision 5), and the guards that keep <c>record.restore-version</c> from bypassing them (M5).
/// </summary>
internal static class InvoiceLinePersonHandlers
{
    /// <summary>The longest role name.</summary>
    private const int MaxRoleName = 100;

    /// <summary>
    /// The value that applies to a project (decision 1): its override, else the company setting, else <c>role</c>.
    /// </summary>
    public static InvoiceLinePerson Effective(ProjectState project, ProjectBillingSettingsState? settings) =>
        project.PersonOnInvoiceLines ?? settings?.PersonOnInvoiceLines ?? InvoiceLinePerson.Role;

    public static Decision SetBillingSettings(SetProjectBillingSettings c, IReadContext reads)
    {
        if (PersonOnly(reads) is { } refusal)
        {
            return refusal;
        }

        if (ProjectRules.AccountingCurrency(reads) is null)
        {
            return Decision.Refuse(ProjectRules.CompanyNotFound());
        }

        var stream = ProjectStreams.BillingSettings(reads.Context.Company);
        var state = reads.Get<ProjectBillingSettingsState>(stream);

        // No record means role (decision 2): setting the value in effect saves nothing.
        var current = state?.PersonOnInvoiceLines ?? InvoiceLinePerson.Role;
        return current == c.PersonOnInvoiceLines
            ? Decision.None
            : Decision.Save(stream, new ProjectBillingSettingsState(c.PersonOnInvoiceLines, (state?.Version ?? 0) + 1));
    }

    public static Decision SetInvoiceLinePerson(SetProjectInvoiceLinePerson c, IReadContext reads)
    {
        if (PersonOnly(reads) is { } refusal)
        {
            return refusal;
        }

        if (ProjectRules.Project(c.ProjectCode, reads) is not { } state)
        {
            return Decision.Refuse(ProjectRules.ProjectNotFound(c.ProjectCode, "projectCode"));
        }

        if (c.ExpectedVersion is { } expected && expected != state.Version)
        {
            return Decision.Refuse(new TypedError(
                ProjectErrors.ProjectVersionConflict,
                string.Create(CultureInfo.InvariantCulture, $"Project {state.ProjectCode} is at version {state.Version}, not {expected}; reload it and apply the change again."),
                "expectedVersion",
                "version-current"));
        }

        return state.PersonOnInvoiceLines == c.PersonOnInvoiceLines
            ? Decision.None
            : Decision.Save(ProjectStreams.Project(reads.Context.Company, state.ProjectCode), state with { PersonOnInvoiceLines = c.PersonOnInvoiceLines, Version = state.Version + 1 });
    }

    public static Decision CreateRole(CreateResourceRole c, IReadContext reads)
    {
        if (ProjectRules.AccountingCurrency(reads) is null)
        {
            return Decision.Refuse(ProjectRules.CompanyNotFound());
        }

        var errors = new List<TypedError>();
        var codeValid = IsRoleCode(c.Code);
        if (!codeValid)
        {
            errors.Add(new TypedError(
                ProjectErrors.ResourceRoleCodeInvalid,
                $"'{c.Code}' is not a valid role code: 1–20 characters, A–Z, 0–9, '.', '-' or '_'.",
                "code",
                "code-format",
                args: ErrorArgs.Of(("code", c.Code ?? ""))));
        }

        CheckRoleName(c.Name, errors);
        if (codeValid && Role(c.Code, reads) is not null)
        {
            errors.Add(new TypedError(
                ProjectErrors.ResourceRoleExists,
                $"Role {c.Code} already exists.",
                "code",
                "code-unique",
                new SuggestedCommand(ProjectRules.Name<UpdateResourceRole>(), "Change the existing role instead."),
                ErrorArgs.Of(("code", c.Code))));
        }

        if (ProjectRules.RefuseIfAny(errors) is { } refusal)
        {
            return refusal;
        }

        return Decision.Save(ProjectStreams.ResourceRole(reads.Context.Company, c.Code!), new ResourceRoleState(c.Code!, c.Name.Trim(), 1));
    }

    public static Decision UpdateRole(UpdateResourceRole c, IReadContext reads)
    {
        if (Role(c.Code, reads) is not { } state)
        {
            return Decision.Refuse(RoleNotFound(c.Code, ProjectErrors.ResourceRoleNotFound, "code"));
        }

        var errors = new List<TypedError>();
        CheckRoleName(c.Name, errors);
        if (c.ExpectedVersion is { } expected && expected != state.Version)
        {
            errors.Add(new TypedError(
                ProjectErrors.ResourceRoleVersionConflict,
                string.Create(CultureInfo.InvariantCulture, $"Role {state.Code} is at version {state.Version}, not {expected}; open it again."),
                "expectedVersion",
                "version-current",
                args: ErrorArgs.Of(("code", state.Code))));
        }

        if (ProjectRules.RefuseIfAny(errors) is { } refusal)
        {
            return refusal;
        }

        var name = c.Name.Trim();
        return name == state.Name
            ? Decision.None
            : Decision.Save(ProjectStreams.ResourceRole(reads.Context.Company, state.Code), state with { Name = name, Version = state.Version + 1 });
    }

    /// <summary>The role of a code, or null (an invalid code names no role).</summary>
    public static ResourceRoleState? Role(string? code, IReadContext reads) =>
        IsRoleCode(code) ? reads.Get<ResourceRoleState>(ProjectStreams.ResourceRole(reads.Context.Company, code!)) : null;

    /// <summary>A role code: 1–20 of A–Z, 0–9, '.', '-', '_', as a project code (decision 5).</summary>
    public static bool IsRoleCode(string? code) => ProjectRules.IsCode(code);

    /// <summary>The refusal of a role that does not exist.</summary>
    public static TypedError RoleNotFound(string? code, string errorCode, string field) => new(
        errorCode,
        $"Role {code} does not exist.",
        field,
        "role-exists",
        new SuggestedCommand(ProjectRules.Name<CreateResourceRole>(), "Create the role first."),
        ErrorArgs.Of(("code", code ?? "")));

    private static void CheckRoleName(string? name, List<TypedError> errors)
    {
        if (ProjectRules.IsBlank(name))
        {
            errors.Add(new TypedError(ProjectErrors.ResourceRoleNameRequired, "A role needs a name.", "name", "name-required"));
        }
        else if (name!.Trim().Length > MaxRoleName)
        {
            errors.Add(new TypedError(
                ProjectErrors.ResourceRoleNameInvalid,
                string.Create(CultureInfo.InvariantCulture, $"A role name has at most {MaxRoleName} characters."),
                "name",
                "name-length"));
        }
    }

    /// <summary>Decision 4: only a person chooses what invoices say about employees; for every value.</summary>
    private static Decision? PersonOnly(IReadContext reads) =>
        reads.Context.Actor.Kind == ActorKind.Person
            ? null
            : Decision.Refuse(new TypedError(ProjectErrors.PersonOnly, "Only a person can choose what invoices say about employees.", rule: "person-only"));

    /// <summary>
    /// Refuses the kernel's generic <c>record.restore-version</c> where it would bypass the person-only rule and the
    /// reason (M5): any version of <c>projects.billing-settings/*</c>, and a project version whose override differs from
    /// the current one.
    /// </summary>
    internal sealed class RestoreGuard : ICommandValidator<RestoreRecordVersion>
    {
        public IEnumerable<TypedError> Validate(RestoreRecordVersion command, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(command);
            ArgumentNullException.ThrowIfNull(reads);
            if (command.Record is not { } record)
            {
                return [];
            }

            if (record.StartsWith(ProjectStreams.BillingSettingsCategory + "/", StringComparison.Ordinal))
            {
                return
                [
                    new TypedError(
                        ProjectErrors.BillingSettingsRestoreNotSupported,
                        "Billing settings are changed with project.set-billing-settings, not by restoring a version.",
                        "record",
                        "billing-settings-restore-command",
                        new SuggestedCommand(ProjectRules.Name<SetProjectBillingSettings>(), "Set the project billing settings instead.")),
                ];
            }

            if (!record.StartsWith(ProjectStreams.ProjectCategory + "/", StringComparison.Ordinal) || command.Version < 1)
            {
                return [];
            }

            StreamId stream;
            try
            {
                stream = StreamId.Parse(record);
            }
            catch (Exception e) when (e is FormatException or ArgumentException)
            {
                return [];
            }

            if (reads.Get<ProjectState>(stream) is not { } current || reads.GetVersion<ProjectState>(stream, command.Version) is not { } restored)
            {
                // The kernel's restore refuses a missing record or version itself.
                return [];
            }

            return restored.PersonOnInvoiceLines == current.PersonOnInvoiceLines
                ? []
                :
                [
                    new TypedError(
                        ProjectErrors.RestoreChangesInvoiceLinePerson,
                        "Restoring this version would change the person on invoice lines; use project.set-invoice-line-person.",
                        "record",
                        "invoice-line-person-command",
                        new SuggestedCommand(ProjectRules.Name<SetProjectInvoiceLinePerson>(), "Set the person on invoice lines instead.")),
                ];
        }
    }
}
