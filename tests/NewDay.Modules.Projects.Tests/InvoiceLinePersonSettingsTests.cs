using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Projects.Tests.Il;
using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests;

/// <summary>
/// docs/specs/invoice-line-person-names.md §1, settings and roles (IL1–IL12, IL8b): the company setting
/// <c>projects.billing-settings/{company}</c> (no record means <c>role</c>), the project override set only by
/// <c>project.set-invoice-line-person</c>, both person-only with a reason, the restore guards, and the resource roles.
/// Every command is simulated first where the scenario DSL is used; direct kernel runs check simulate separately (IL33).
/// </summary>
public sealed class InvoiceLinePersonSettingsTests
{
    private static StreamId BillingSettings => ProjectStreams.BillingSettings(Company);

    private static StreamId Web1Record => ProjectStreams.Project(Company, Web1);

    private static ExecutionResult Exec(InMemoryKernel kernel, CommandContext context, Command command) =>
        kernel.Execute(context, CommandPlan.Of(command));

    private static ExecutionResult Ok(InMemoryKernel kernel, CommandContext context, Command command)
    {
        var simulated = kernel.Simulate(context, CommandPlan.Of(command));
        var result = Exec(kernel, context, command);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(result.Errors)}");
        Assert.Equal(
            Json(result.Records.Select(r => new { record = r.Record.ToString(), r.Version, r.State })),
            Json(simulated.Records.Select(r => new { record = r.Record.ToString(), r.Version, r.State })));
        return result;
    }

    private static TypedError Refused(ExecutionResult result, string code)
    {
        Assert.False(result.Committed, $"Expected {code}, but the plan committed.");
        return Assert.Single(result.Errors, e => e.Code == code);
    }

    private static StoredRecordVersion[] Versions(InMemoryKernel kernel, StreamId record) =>
        [.. kernel.RecordVersions.Where(v => v.Record == record).OrderBy(v => v.Version)];

    /// <summary>Reads a record the way <c>GET /records/{entity}/{id}</c> does.</summary>
    internal static async Task<TView> View<TView>(InMemoryKernel kernel, string entity, string id)
    {
        var record = Assert.Single(kernel.Catalog.RecordReads, r => r.Entity == entity);
        var scope = new ReadScope(TestContexts.Default.Tenant, Company, kernel, kernel, kernel.Explainer());
        var snapshot = await record.Read(scope, id, Ct);
        Assert.NotNull(snapshot);
        return Assert.IsType<TView>(snapshot.Values);
    }

    // ==== IL1–IL4: the company setting ===================================================================================

    [Fact]
    public async Task IL1_without_a_settings_record_the_company_value_is_role_and_no_version_exists()
    {
        // [SCENARIO] IL1
        var kernel = Il.Kernel();

        Assert.Null(kernel.State<ProjectBillingSettingsState>(BillingSettings));
        Assert.Empty(Versions(kernel, BillingSettings));
        var view = await View<ProjectView>(kernel, ProjectReadNames.Project, Web1);
        Assert.Equal(("role", "company"), (view.PersonOnInvoiceLines, view.PersonOnInvoiceLinesFrom));
    }

    [Fact]
    public void IL2_setting_name_saves_version_1_again_saves_nothing_then_role_saves_version_2_with_actor_and_reason()
    {
        // [SCENARIO] IL2
        var kernel = Il.Kernel();
        var secondReason = Ann with { Provenance = new Provenance("client asks for names no more") };

        var first = Ok(kernel, Ann, Settings(InvoiceLinePerson.Name));
        var again = Ok(kernel, Ann, Settings(InvoiceLinePerson.Name));
        var role = Ok(kernel, secondReason, Settings(InvoiceLinePerson.Role));

        Assert.Empty(first.Events);
        var saved = Assert.Single(first.Records);
        Assert.Equal((BillingSettings, 1L), (saved.Record, saved.Version));
        Assert.Equal(Json(new ProjectBillingSettingsState(InvoiceLinePerson.Name, 1)), Json(saved.State));
        Assert.Empty(again.Records);
        Assert.Empty(again.Events);
        Assert.Equal(Json(new ProjectBillingSettingsState(InvoiceLinePerson.Role, 2)), Json(Assert.Single(role.Records).State));
        Assert.Equal(Json(new ProjectBillingSettingsState(InvoiceLinePerson.Role, 2)), Json(kernel.State<ProjectBillingSettingsState>(BillingSettings)));

        var versions = Versions(kernel, BillingSettings);
        Assert.Equal([1L, 2L], versions.Select(v => v.Version));
        var audit = versions.Select(v => Assert.Single(kernel.Audit, a => a.CommandId == v.CommandId)).ToArray();
        Assert.Equal(
            new[] { ("ann", (string?)Reason), ("ann", (string?)"client asks for names no more") },
            audit.Select(a => (a.Actor.Id, a.Provenance.Reason)));
        Assert.All(audit, a => Assert.Equal("project.set-billing-settings", a.CommandName));
    }

    [Fact]
    public void IL2_the_values_are_kebab_case_in_json()
    {
        // Decision 1: JSON "name", "role", "none", like every enum.
        Assert.Equal("\"name\"", Json(InvoiceLinePerson.Name));
        Assert.Equal("\"role\"", Json(InvoiceLinePerson.Role));
        Assert.Equal("\"none\"", Json(InvoiceLinePerson.None));
        Assert.Contains("\"personOnInvoiceLines\":\"none\"", Json(Settings(InvoiceLinePerson.None)), StringComparison.Ordinal);
    }

    [Fact]
    public void IL3_setting_role_without_a_record_is_accepted_and_saves_nothing()
    {
        // [SCENARIO] IL3
        var kernel = Il.Kernel();
        var before = DataSnapshot(kernel);

        var result = Ok(kernel, Ann, Settings(InvoiceLinePerson.Role));

        Assert.Empty(result.Records);
        Assert.Empty(result.Events);
        Assert.Equal(before, DataSnapshot(kernel));
        Assert.Null(kernel.State<ProjectBillingSettingsState>(BillingSettings));
    }

    [Fact]
    public void IL4_an_agent_cannot_choose_what_invoices_say_about_employees_and_a_person_needs_a_reason()
    {
        // [SCENARIO] IL4: person-only for every value, none included (decision 4); no field; nothing saved.
        var kernel = Il.Kernel();
        var before = DataSnapshot(kernel);

        var setting = Refused(Exec(kernel, Bot, Settings(InvoiceLinePerson.None)), ProjectErrors.PersonOnly);
        var projectOverride = Refused(Exec(kernel, Bot, Override(Web1, InvoiceLinePerson.Name)), ProjectErrors.PersonOnly);
        var noReason = Refused(Exec(kernel, TestContexts.WithoutReason(Ann), Settings(InvoiceLinePerson.Name)), KernelErrorCodes.ReasonRequired);
        var noReasonOverride = Refused(Exec(kernel, TestContexts.WithoutReason(Ann), Override(Web1, InvoiceLinePerson.Name)), KernelErrorCodes.ReasonRequired);

        Assert.Equal((null, "person-only"), (setting.Field, setting.Rule));
        Assert.Equal((null, "person-only"), (projectOverride.Field, projectOverride.Rule));
        // No reason member on either command: the kernel names the provenance's reason (as for every such command).
        Assert.Equal("provenance.reason", noReason.Field);
        Assert.Equal("provenance.reason", noReasonOverride.Field);
        Assert.Equal(before, DataSnapshot(kernel));
        Assert.Null(kernel.State<ProjectBillingSettingsState>(BillingSettings));
        Assert.Null(Project(kernel)!.PersonOnInvoiceLines);
    }

    [Theory]
    [InlineData(ActorKind.System)]
    [InlineData(ActorKind.Plugin)]
    public void IL4_no_actor_but_a_person_may_set_either_value(ActorKind kind)
    {
        // Decision 4: "an actor that is not a person is refused".
        var kernel = Il.Kernel();
        var context = As(kind) with { Provenance = new Provenance(Reason) };

        Refused(Exec(kernel, context, Settings(InvoiceLinePerson.None)), ProjectErrors.PersonOnly);
        Refused(Exec(kernel, context, Override(Web1, InvoiceLinePerson.None)), ProjectErrors.PersonOnly);
    }

    // ==== IL5–IL9: the project override ==================================================================================

    [Fact]
    public async Task IL5_the_override_is_a_new_project_version_with_every_other_member_unchanged()
    {
        // [SCENARIO] IL5
        var kernel = Il.Kernel();
        var before = Project(kernel)!;
        var n = before.Version;

        var result = Ok(kernel, Ann, Override(Web1, InvoiceLinePerson.None, expectedVersion: n));

        Assert.Empty(result.Events);
        var saved = Assert.Single(result.Records);
        Assert.Equal((Web1Record, n + 1), (saved.Record, saved.Version));
        Assert.Equal(Json(before with { PersonOnInvoiceLines = InvoiceLinePerson.None, Version = n + 1 }), Json(Project(kernel)));
        var view = await View<ProjectView>(kernel, ProjectReadNames.Project, Web1);
        Assert.Equal(("none", "project"), (view.PersonOnInvoiceLines, view.PersonOnInvoiceLinesFrom));

        var again = Ok(kernel, Ann, Override(Web1, InvoiceLinePerson.None));
        Assert.Empty(again.Records);
        Assert.Equal(n + 1, Project(kernel)!.Version);

        var stale = Refused(Exec(kernel, Ann, Override(Web1, InvoiceLinePerson.Name, expectedVersion: n)), ProjectErrors.ProjectVersionConflict);
        Assert.Equal(("expectedVersion", "version-current"), (stale.Field, stale.Rule));
        var unknown = Refused(Exec(kernel, Ann, Override("X", InvoiceLinePerson.Name)), ProjectErrors.ProjectNotFound);
        Assert.Equal(("projectCode", "project.create"), (unknown.Field, unknown.Suggestion?.Command));
        Assert.Equal(InvoiceLinePerson.None, Project(kernel)!.PersonOnInvoiceLines);
    }

    [Fact]
    public void IL6_project_update_keeps_the_override()
    {
        // [SCENARIO] IL6: an agent changes the project; the person's choice stays.
        var kernel = Il.Kernel(more: [Override(Web1, InvoiceLinePerson.None)]);
        var n1 = Project(kernel)!.Version;

        var result = Ok(kernel, Bot, new UpdateProject(Id(), Web1, Name: "Acme web shop 2"));

        Assert.Single(result.Records);
        var project = Project(kernel)!;
        Assert.Equal(("Acme web shop 2", InvoiceLinePerson.None, n1 + 1), (project.Name, project.PersonOnInvoiceLines, project.Version));
    }

    [Fact]
    public void IL6_project_create_has_no_override()
    {
        // Decision 3: project.create and project.update do not take the member; a new project follows the company.
        Assert.DoesNotContain(typeof(CreateProject).GetProperties(), p => p.Name == nameof(ProjectState.PersonOnInvoiceLines));
        Assert.DoesNotContain(typeof(UpdateProject).GetProperties(), p => p.Name == nameof(ProjectState.PersonOnInvoiceLines));
        var kernel = Il.Kernel(InvoiceLinePerson.Name);
        Assert.Null(Project(kernel)!.PersonOnInvoiceLines);
    }

    [Fact]
    public async Task IL7_an_explicit_null_clears_the_override_and_the_project_shows_the_companys_value()
    {
        // [SCENARIO] IL7
        var kernel = Il.Kernel(InvoiceLinePerson.Name, more: [Override(Web1, InvoiceLinePerson.None)]);
        var n1 = Project(kernel)!.Version;

        var result = Ok(kernel, Ann, Override(Web1, null));

        Assert.Equal(n1 + 1, Assert.Single(result.Records).Version);
        Assert.Null(Project(kernel)!.PersonOnInvoiceLines);
        var view = await View<ProjectView>(kernel, ProjectReadNames.Project, Web1);
        Assert.Equal(("name", "company"), (view.PersonOnInvoiceLines, view.PersonOnInvoiceLinesFrom));
    }

    [Fact]
    public void IL8_the_generic_restore_of_the_billing_settings_is_refused()
    {
        // [SCENARIO] IL8 (decision 2, M5)
        var kernel = Il.Kernel(InvoiceLinePerson.Name, more: [Settings(InvoiceLinePerson.Role)]);
        var before = DataSnapshot(kernel);

        var error = Refused(Exec(kernel, Ann, new RestoreRecordVersion(Id(), BillingSettings.ToString(), 1)), ProjectErrors.BillingSettingsRestoreNotSupported);

        Assert.Equal(("record", "billing-settings-restore-command", "project.set-billing-settings"), (error.Field, error.Rule, error.Suggestion?.Command));
        Assert.Equal(before, DataSnapshot(kernel));
        Assert.Equal(InvoiceLinePerson.Role, kernel.State<ProjectBillingSettingsState>(BillingSettings)!.PersonOnInvoiceLines);
    }

    [Fact]
    public void IL8b_a_restore_that_would_change_the_override_is_refused_one_that_keeps_it_works_as_today()
    {
        // [SCENARIO] IL8b
        var kernel = Il.Kernel();
        var n = Project(kernel)!.Version;
        Given(kernel, Ann, Override(Web1, InvoiceLinePerson.None));
        var before = DataSnapshot(kernel);

        var error = Refused(Exec(kernel, Ann, new RestoreRecordVersion(Id(), Web1Record.ToString(), n)), ProjectErrors.RestoreChangesInvoiceLinePerson);

        Assert.Equal(("record", "invoice-line-person-command", "project.set-invoice-line-person"), (error.Field, error.Rule, error.Suggestion?.Command));
        Assert.Equal(before, DataSnapshot(kernel));
        Assert.Equal(InvoiceLinePerson.None, Project(kernel)!.PersonOnInvoiceLines);

        // Second: rename in n+2, restore n+1 (the override equal): the name comes back, the override stays none.
        Given(kernel, Ann, new UpdateProject(Id(), Web1, Name: "Renamed"));
        var restored = Ok(kernel, Ann, new RestoreRecordVersion(Id(), Web1Record.ToString(), n + 1));

        // The kernel's generic restore saves version n+1's state as stored (its Version member included) as record
        // version n+3 (kernel scenario C4, MasterDataScenarios).
        var saved = Assert.Single(restored.Records);
        Assert.Equal((Web1Record, n + 3), (saved.Record, saved.Version));
        var project = Project(kernel)!;
        Assert.Equal(("Acme web shop", InvoiceLinePerson.None, n + 1), (project.Name, project.PersonOnInvoiceLines, project.Version));
    }

    [Fact]
    public void IL8b_a_restore_of_a_project_without_overrides_works_as_today()
    {
        // Control: decision 3 refuses only when the override differs; a plain rename is restored.
        var kernel = Il.Kernel();
        var n = Project(kernel)!.Version;
        Given(kernel, Ann, new UpdateProject(Id(), Web1, Name: "Renamed"));

        Ok(kernel, Ann, new RestoreRecordVersion(Id(), Web1Record.ToString(), n));

        Assert.Equal(("Acme web shop", (InvoiceLinePerson?)null), (Project(kernel)!.Name, Project(kernel)!.PersonOnInvoiceLines));
    }

    [Fact]
    public void IL9_the_override_is_accepted_on_a_finished_fully_invoiced_project_of_a_blocked_customer()
    {
        // [SCENARIO] IL9: projects have no closed or blocked status; the override posts nothing.
        var kernel = Il.Kernel();
        Given(kernel, Ann, new UpdateProject(Id(), Web1, EndDate: Optional.Of((DateOnly?)Nov30)), InvoiceWeb1(), new UpdateCustomer(Id(), CustomerC, Blocked: true));
        var n = Project(kernel)!.Version;
        var journal = kernel.Journal.Count;

        var result = Ok(kernel, Ann, Override(Web1, InvoiceLinePerson.Name));

        Assert.Equal(n + 1, Assert.Single(result.Records).Version);
        Assert.Equal(InvoiceLinePerson.Name, Project(kernel)!.PersonOnInvoiceLines);
        Assert.Empty(result.JournalEntries);
        Assert.Equal(journal, kernel.Journal.Count);
    }

    // ==== IL10–IL12: resource roles ======================================================================================

    [Fact]
    public void IL10_creating_a_role_and_its_checks()
    {
        // [SCENARIO] IL10
        var kernel = NewKernel();

        var created = Ok(kernel, TestContexts.Default, Analyst());

        var saved = Assert.Single(created.Records);
        Assert.Equal((ProjectStreams.ResourceRole(Company, RoleAnalyst), 1L), (saved.Record, saved.Version));
        Assert.Equal(Json(new ResourceRoleState(RoleAnalyst, AnalystName, 1)), Json(kernel.State<ResourceRoleState>(ProjectStreams.ResourceRole(Company, RoleAnalyst))));
        var before = DataSnapshot(kernel);

        var exists = Refused(Exec(kernel, TestContexts.Default, Analyst()), ProjectErrors.ResourceRoleExists);
        var badCode = Refused(Exec(kernel, TestContexts.Default, new CreateResourceRole(Id(), "a b", "Role")), ProjectErrors.ResourceRoleCodeInvalid);
        var blank = Refused(Exec(kernel, TestContexts.Default, new CreateResourceRole(Id(), "PM2", "  ")), ProjectErrors.ResourceRoleNameRequired);
        var tooLong = Refused(Exec(kernel, TestContexts.Default, new CreateResourceRole(Id(), "PM3", new string('a', 101))), ProjectErrors.ResourceRoleNameInvalid);

        Assert.Equal(("code", "code-unique", "resource-role.update"), (exists.Field, exists.Rule, exists.Suggestion?.Command));
        Assert.Equal(("code", "code-format"), (badCode.Field, badCode.Rule));
        Assert.Equal(("name", "name-required"), (blank.Field, blank.Rule));
        Assert.Equal(("name", "name-length"), (tooLong.Field, tooLong.Rule));
        Assert.Equal(before, DataSnapshot(kernel));
    }

    [Theory]
    [InlineData("A")]
    [InlineData("ABCDEFGHIJKLMNOPQRST")]
    [InlineData("SR.DEV-1_X")]
    public void IL10_a_role_code_is_1_to_20_of_A_Z_digits_dot_dash_underscore(string code)
    {
        var kernel = NewKernel();

        Ok(kernel, TestContexts.Default, new CreateResourceRole(Id(), code, "Role " + code));

        Assert.NotNull(kernel.State<ResourceRoleState>(ProjectStreams.ResourceRole(Company, code)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("ABCDEFGHIJKLMNOPQRSTU")]
    [InlineData("dev")]
    [InlineData("DEV/1")]
    public void IL10_other_role_codes_are_refused(string code)
    {
        var kernel = NewKernel();

        var error = Refused(Exec(kernel, TestContexts.Default, new CreateResourceRole(Id(), code, "Role")), ProjectErrors.ResourceRoleCodeInvalid);

        Assert.Equal("code", error.Field);
    }

    [Fact]
    public void IL10_a_name_of_exactly_100_characters_is_accepted_and_is_trimmed_for_the_required_check()
    {
        var kernel = NewKernel();

        Ok(kernel, TestContexts.Default, new CreateResourceRole(Id(), "LONG", new string('a', 100)));

        Assert.Equal(100, kernel.State<ResourceRoleState>(ProjectStreams.ResourceRole(Company, "LONG"))!.Name.Length);
    }

    [Fact]
    public void IL11_a_resources_role_is_set_checked_cleared_and_given_at_creation()
    {
        // [SCENARIO] IL11
        var kernel = NewKernel(Analyst(), DevRole());
        var v = Resource(kernel, R1)!.Version;

        Ok(kernel, TestContexts.Default, GiveRole(R1, RoleAnalyst));
        Assert.Equal((RoleAnalyst, v + 1), (Resource(kernel, R1)!.RoleCode, Resource(kernel, R1)!.Version));
        var before = DataSnapshot(kernel);

        var missing = Refused(Exec(kernel, TestContexts.Default, GiveRole(R1, "NOPE")), ProjectErrors.ResourceRoleCodeNotFound);
        Assert.Equal(("roleCode", "role-exists", "resource-role.create"), (missing.Field, missing.Rule, missing.Suggestion?.Command));
        Assert.Equal(before, DataSnapshot(kernel));

        Ok(kernel, TestContexts.Default, GiveRole(R1, null));
        Assert.Equal(((string?)null, v + 2), (Resource(kernel, R1)!.RoleCode, Resource(kernel, R1)!.Version));

        var r3 = Guid.NewGuid();
        var created = Ok(kernel, TestContexts.Default, new CreateResource(Id(), r3, "Kati Karu", 20m, 50m, Standard, RoleCode: RoleDev));
        Assert.Equal(1L, Assert.Single(created.Records).Version);
        Assert.Equal(RoleDev, Resource(kernel, r3)!.RoleCode);

        var unknownAtCreate = Refused(Exec(kernel, TestContexts.Default, new CreateResource(Id(), Guid.NewGuid(), "Kalle Kask", 20m, 50m, Standard, RoleCode: "NOPE")), ProjectErrors.ResourceRoleCodeNotFound);
        Assert.Equal("roleCode", unknownAtCreate.Field);
    }

    [Fact]
    public void IL11_leaving_the_role_out_of_resource_update_keeps_it()
    {
        // Decision 5: on resource.update the role is Optional; left out keeps it.
        var kernel = NewKernel(Analyst(), GiveRole(R1, RoleAnalyst));

        Ok(kernel, TestContexts.Default, new UpdateResource(Id(), R1, CalendarCode: Standard, Blocked: true));

        Assert.Equal(RoleAnalyst, Resource(kernel, R1)!.RoleCode);
    }

    [Fact]
    public void IL12_renaming_a_role_with_version_checks()
    {
        // [SCENARIO] IL12
        var kernel = NewKernel(Analyst());
        var stream = ProjectStreams.ResourceRole(Company, RoleAnalyst);

        var renamed = Ok(kernel, TestContexts.Default, new UpdateResourceRole(Id(), RoleAnalyst, "Ärianalüütik", ExpectedVersion: 1));
        Assert.Equal(2L, Assert.Single(renamed.Records).Version);
        Assert.Equal(Json(new ResourceRoleState(RoleAnalyst, "Ärianalüütik", 2)), Json(kernel.State<ResourceRoleState>(stream)));
        var before = DataSnapshot(kernel);

        var stale = Refused(Exec(kernel, TestContexts.Default, new UpdateResourceRole(Id(), RoleAnalyst, "Other", ExpectedVersion: 1)), ProjectErrors.ResourceRoleVersionConflict);
        Assert.Equal(("expectedVersion", "version-current"), (stale.Field, stale.Rule));
        Assert.Equal(before, DataSnapshot(kernel));

        var same = Ok(kernel, TestContexts.Default, new UpdateResourceRole(Id(), RoleAnalyst, "Ärianalüütik"));
        Assert.Empty(same.Records);
        Assert.Equal(2L, kernel.State<ResourceRoleState>(stream)!.Version);

        var unknown = Refused(Exec(kernel, TestContexts.Default, new UpdateResourceRole(Id(), "NOPE", "X")), ProjectErrors.ResourceRoleNotFound);
        Assert.Equal(("code", "role-exists", "resource-role.create"), (unknown.Field, unknown.Rule, unknown.Suggestion?.Command));
    }

    [Fact]
    public void IL12_a_role_name_is_company_master_data_not_personal_data()
    {
        // Decision 5: a role is a company category, so its name is not inventoried as personal data (it appears on
        // invoices in plaintext). The resource keeps only the code.
        Assert.DoesNotContain(typeof(ResourceRoleState).GetProperties(), p => p.GetCustomAttributes(typeof(PersonalDataAttribute), true).Length > 0);
        Assert.DoesNotContain(
            typeof(ResourceRoleState).GetConstructors().Single().GetParameters(),
            p => p.GetCustomAttributes(typeof(PersonalDataAttribute), true).Length > 0);
        Assert.Equal(typeof(string), typeof(ResourceState).GetProperty(nameof(ResourceState.RoleCode))!.PropertyType);
    }
}
