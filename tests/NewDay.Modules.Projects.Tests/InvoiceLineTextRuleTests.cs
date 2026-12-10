using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Projects.Tests.Il;
using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests;

/// <summary>
/// docs/specs/invoice-line-person-names.md decision 7 and §4: the built-in rule and the check of
/// <c>projects.invoice-line-text</c> (pure, through <see cref="ProjectSlots.InvoiceLineText"/>), and the slot in a plan
/// with bound toy providers (IL18, IL24–IL29, IL33, IL34). A rule error in the billing reactor refuses the
/// <c>project.invoice-time-and-expenses</c> step (decision 8, M1).
/// </summary>
public sealed class InvoiceLineTextRuleTests
{
    private static readonly CompanyId Co = Company;

    private static InvoiceLineTextRequest Req(
        ProjectEntryKind kind = ProjectEntryKind.Time,
        InvoiceLinePerson person = InvoiceLinePerson.Role,
        string description = "Requirements workshop",
        string? resourceName = R1Name,
        string? roleName = AnalystName,
        Guid? resource = null) =>
        new(Co, Web1, kind, Nov2, description, person, resource ?? R1, resourceName, roleName is null ? null : RoleAnalyst, roleName);

    private static InvoiceLineText BuiltIn(InvoiceLineTextRequest request) => ProjectSlots.InvoiceLineText.Initial(request);

    private static string? Check(InvoiceLineTextRequest request, InvoiceLineText result) => ProjectSlots.InvoiceLineText.Check(request, result);

    // ==== the slot ======================================================================================================

    [Fact]
    public void The_slot_is_a_chained_rule_named_projects_invoice_line_text_with_contract_named_records()
    {
        // Decision 7, rule-bindings decision 17.
        Assert.Equal(("projects.invoice-line-text", SlotMode.Chained), (ProjectSlots.InvoiceLineText.Name, ProjectSlots.InvoiceLineText.Mode));
        Assert.Equal("projects.invoice-line-text-request", ContractNameAttribute.Of(typeof(InvoiceLineTextRequest)));
        Assert.Equal("projects.invoice-line-text-result", ContractNameAttribute.Of(typeof(InvoiceLineText)));
        var described = ModuleCatalog.Build(AllModules()).DescribeSlot(Slot);
        Assert.NotNull(described);
        Assert.Equal((SlotMode.Chained, true), (described.Mode, described.IsRule));
        var declared = Assert.Single(ModuleCatalog.Build(AllModules()).DecisionRules, r => r.Point.Code == Slot);
        Assert.Equal(ProjectsModule.ModuleName, declared.Module);
    }

    [Fact]
    public void The_requests_resource_name_is_personal_data_of_the_resource()
    {
        // Decision 10: the request carries the name as a sealed member, never stored.
        var attribute = (PersonalDataAttribute?)typeof(InvoiceLineTextRequest).GetConstructors().Single().GetParameters()
            .Single(p => p.Name == nameof(InvoiceLineTextRequest.ResourceName))
            .GetCustomAttributes(typeof(PersonalDataAttribute), false).SingleOrDefault();
        Assert.NotNull(attribute);
        Assert.Equal((ProjectReadNames.Resource, nameof(InvoiceLineTextRequest.ResourceId)), (attribute.SubjectKind, attribute.SubjectMember));
    }

    // ==== the built-in rule (Model, "Built-in rule") =====================================================================

    [Theory]
    [InlineData(InvoiceLinePerson.Name)]
    [InlineData(InvoiceLinePerson.Role)]
    [InlineData(InvoiceLinePerson.None)]
    public void BuiltIn_an_expense_is_date_and_description_under_every_setting(InvoiceLinePerson person)
    {
        Assert.Equal(new InvoiceLineText("2026-11-02 Taxi to client", null), BuiltIn(Req(ProjectEntryKind.Expense, person, "Taxi to client")));
    }

    [Fact]
    public void BuiltIn_time_under_none_is_date_and_description()
    {
        Assert.Equal(new InvoiceLineText("2026-11-02 Requirements workshop", null), BuiltIn(Req(person: InvoiceLinePerson.None)));
    }

    [Fact]
    public void BuiltIn_time_under_role_names_the_role_or_nothing_without_one()
    {
        Assert.Equal(new InvoiceLineText("2026-11-02 Analüütik: Requirements workshop", null), BuiltIn(Req()));
        Assert.Equal(new InvoiceLineText("2026-11-02 Requirements workshop", null), BuiltIn(Req(roleName: null)));
    }

    [Fact]
    public void BuiltIn_time_under_name_puts_the_name_only_in_person_text()
    {
        Assert.Equal(
            new InvoiceLineText("2026-11-02 Analüütik: Requirements workshop", "2026-11-02 Mari Maasikas: Requirements workshop"),
            BuiltIn(Req(person: InvoiceLinePerson.Name)));
        Assert.Equal(
            new InvoiceLineText("2026-11-02 Requirements workshop", "2026-11-02 Mari Maasikas: Requirements workshop"),
            BuiltIn(Req(person: InvoiceLinePerson.Name, roleName: null)));
    }

    [Fact]
    public void BuiltIn_time_under_name_without_the_name_falls_back_to_the_role_text()
    {
        // Decision 11: an erased subject (or no resource) has no ResourceName.
        Assert.Equal(new InvoiceLineText("2026-11-02 Analüütik: Requirements workshop", null), BuiltIn(Req(person: InvoiceLinePerson.Name, resourceName: null)));
        Assert.Equal(new InvoiceLineText("2026-11-02 Requirements workshop", null), BuiltIn(Req(person: InvoiceLinePerson.Name, resourceName: null, roleName: null)));
    }

    [Fact]
    public void BuiltIn_the_date_is_iso_whatever_the_culture()
    {
        // Decision 12: yyyy-MM-dd, culture-invariant.
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("et-EE");
            Assert.Equal("2026-11-02 Requirements workshop", BuiltIn(Req(person: InvoiceLinePerson.None)).Text);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = culture;
        }
    }

    [Theory]
    [InlineData(InvoiceLinePerson.Name)]
    [InlineData(InvoiceLinePerson.Role)]
    [InlineData(InvoiceLinePerson.None)]
    public void BuiltIn_results_always_pass_the_check(InvoiceLinePerson person)
    {
        foreach (var request in new[] { Req(person: person), Req(person: person, roleName: null), Req(person: person, resourceName: null), Req(ProjectEntryKind.Expense, person) })
        {
            Assert.Null(Check(request, BuiltIn(request)));
        }
    }

    // ==== the check (Model, "Check") ====================================================================================

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Check_1_an_empty_text_is_refused_first(string text)
    {
        // Even with a person text that check 3 would refuse: the first failure is the problem.
        Assert.Equal(ProjectSlots.TextEmpty, Check(Req(), new InvoiceLineText(text, "Mari")));
        Assert.Equal("The line text is empty.", ProjectSlots.TextEmpty);
    }

    [Theory]
    [InlineData("2026-11-02 Mari Maasikas: Requirements workshop")]
    [InlineData("2026-11-02 mari maasikas: Requirements workshop")]
    [InlineData("MARI MAASIKAS")]
    [InlineData("Workshop (Mari Maasikas)")]
    public void Check_2_a_plaintext_that_names_the_person_is_a_leak(string text)
    {
        Assert.Equal(ProjectSlots.TextNamesPerson, Check(Req(), new InvoiceLineText(text, null)));
        Assert.Equal(ProjectSlots.TextNamesPerson, Check(Req(person: InvoiceLinePerson.None), new InvoiceLineText(text, null)));
        Assert.Equal("The line text must not name the person; put the name in personText.", ProjectSlots.TextNamesPerson);
    }

    [Theory]
    [InlineData("2026-11-02 Marimaasikas workshop")]
    [InlineData("2026-11-02 Mari workshop")]
    [InlineData("2026-11-02 Maasikas")]
    public void Check_2_only_the_whole_name_as_whole_words_is_a_leak(string text)
    {
        Assert.Null(Check(Req(), new InvoiceLineText(text, null)));
    }

    [Fact]
    public void Check_2_a_name_already_in_the_description_or_the_role_name_passes()
    {
        // Known limits, IL26b: free text the person typed; the check cannot tell.
        var inDescription = Req(description: "Workshop with Mari Maasikas");
        Assert.Null(Check(inDescription, new InvoiceLineText("2026-11-02 Workshop with Mari Maasikas", null)));
        var inRole = Req(roleName: "Mari Maasikas team");
        Assert.Null(Check(inRole, new InvoiceLineText("2026-11-02 Mari Maasikas team: Requirements workshop", null)));
    }

    [Fact]
    public void Check_2_a_name_without_a_letter_is_never_a_leak_and_no_name_means_no_leak_check()
    {
        // Decision 10: callers apply the "contains a letter" filter.
        Assert.Null(Check(Req(resourceName: "123"), new InvoiceLineText("2026-11-02 123: Requirements workshop", null)));
        Assert.Null(Check(Req(resourceName: null), new InvoiceLineText("2026-11-02 Mari Maasikas: Requirements workshop", null)));
    }

    [Theory]
    [InlineData(InvoiceLinePerson.Role)]
    [InlineData(InvoiceLinePerson.None)]
    public void Check_3_a_person_text_is_refused_unless_the_setting_is_name(InvoiceLinePerson person)
    {
        Assert.Equal(ProjectSlots.PersonTextNotAllowed, Check(Req(person: person), new InvoiceLineText("2026-11-02 Analüütik: Requirements workshop", "Mari")));
        Assert.Equal("A person text is allowed only when the setting is name and the person's name is available.", ProjectSlots.PersonTextNotAllowed);
    }

    [Fact]
    public void Check_3_a_person_text_is_refused_under_name_without_the_name()
    {
        Assert.Equal(ProjectSlots.PersonTextNotAllowed, Check(Req(person: InvoiceLinePerson.Name, resourceName: null), new InvoiceLineText("2026-11-02 Analüütik: Requirements workshop", "Mari")));
    }

    [Fact]
    public void Check_3_a_person_text_on_an_expense_under_name_with_the_name_is_allowed()
    {
        // Known limits: "The check allows personText on an expense line only under name".
        Assert.Null(Check(Req(ProjectEntryKind.Expense, InvoiceLinePerson.Name, "Taxi to client"), new InvoiceLineText("2026-11-02 Taxi to client", "2026-11-02 Mari Maasikas: Taxi to client")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void Check_4_an_empty_person_text_is_refused(string personText)
    {
        Assert.Equal(ProjectSlots.PersonTextEmpty, Check(Req(person: InvoiceLinePerson.Name), new InvoiceLineText("2026-11-02 Analüütik: Requirements workshop", personText)));
        Assert.Equal("The person text is empty.", ProjectSlots.PersonTextEmpty);
    }

    [Fact]
    public void Check_a_valid_provider_result_passes()
    {
        Assert.Null(Check(Req(person: InvoiceLinePerson.Name), new InvoiceLineText("Week 45: Requirements workshop", "2026-11-02 M.M.: Requirements workshop")));
        Assert.Null(Check(Req(), new InvoiceLineText("Week 45: Requirements workshop", null)));
    }

    // ==== in a plan, with bound providers ================================================================================

    private static (InMemoryKernel Kernel, InvoiceLineTextSpy Spy) Bound(string provider, InvoiceLinePerson company = InvoiceLinePerson.Role, params Command[] more)
    {
        var spy = new InvoiceLineTextSpy();
        var kernel = Il.Kernel([.. AllModules(), new InvoiceLineTextToys(spy)], company, true, [new SetRuleBinding(Id(), Slot, provider), .. more]);
        spy.Reset();
        return (kernel, spy);
    }

    private static TypedError RefusedOnTheBillingStep(ExecutionResult result, string code)
    {
        Assert.False(result.Committed, "A refused plan must not commit.");
        var error = Assert.Single(result.Errors);
        Assert.Equal(code, error.Code);
        var refused = Assert.Single(result.Steps, s => !s.Succeeded);
        Assert.IsType<InvoiceProjectTimeAndExpenses>(refused.Command);
        Assert.DoesNotContain(result.Steps, s => s.Command is PostSalesInvoice && !s.Succeeded);
        return error;
    }

    [Fact]
    public void IL18_a_billing_plan_invoice_never_asks_the_slot()
    {
        // [SCENARIO] IL18: "the slot is not asked".
        var (kernel, spy) = Bound("toy.record", InvoiceLinePerson.Name, NewFix1());

        var result = Bill(kernel, InvoicePlan(Fix1, Nov30, "F1"));

        Assert.Equal("November instalment", Assert.Single(Invoice(result).Lines).Description);
        Assert.Empty(spy.Calls);
    }

    [Fact]
    public void IL24_a_bound_provider_composes_every_entry_line_and_the_plan_reads_the_binding()
    {
        // [SCENARIO] IL24 (and IL33 for IL24: Bill simulates first and compares).
        var (kernel, spy) = Bound("toy.week");

        var result = Bill(kernel, InvoiceWeb1());

        Assert.Equal(
            new (string, string?)[] { ("Week 45: Requirements workshop", null), ("Week 45: Taxi to client", null), ("Week 45: Checkout page", null), ("Week 45: Checkout page", null) },
            Texts(Invoice(result).Lines));
        Assert.Contains(result.Steps.SelectMany(ReadStreams), s => s == RuleBindings.RecordOf(Company, Slot).ToString());
    }

    [Fact]
    public void IL24_the_slot_is_asked_once_per_entry_line_in_line_order_with_the_effective_value_name_and_role()
    {
        // Decision 7 (asked once per entry line, in line order), decision 10 and minor 7 (the request carries the
        // resource's name under every setting), decision 8 (the effective value).
        var (kernel, spy) = Bound("toy.week");

        Run(kernel, InvoiceWeb1(), Ann);

        var asked = spy.Calls.Where(c => c.Provider == "toy.week").Select(c => c.Request).ToArray();
        Assert.Equal(
            Json(new[]
            {
                new InvoiceLineTextRequest(Company, Web1, ProjectEntryKind.Time, Nov2, "Requirements workshop", InvoiceLinePerson.Role, R1, R1Name, RoleAnalyst, AnalystName),
                new InvoiceLineTextRequest(Company, Web1, ProjectEntryKind.Expense, Nov2, "Taxi to client", InvoiceLinePerson.Role, R1, R1Name, RoleAnalyst, AnalystName),
                new InvoiceLineTextRequest(Company, Web1, ProjectEntryKind.Time, Nov3, "Checkout page", InvoiceLinePerson.Role, R2, R2Name, RoleDev, DevName),
                new InvoiceLineTextRequest(Company, Web1, ProjectEntryKind.Time, Nov4, "Checkout page", InvoiceLinePerson.Role, R2, R2Name, RoleDev, DevName),
            }),
            Json(asked));
        // The provider's previous value is the built-in rule's answer.
        Assert.Equal(new InvoiceLineText("2026-11-02 Analüütik: Requirements workshop", null), spy.Calls[0].Previous);
    }

    [Fact]
    public void IL24_with_an_override_the_request_carries_the_projects_value()
    {
        var (kernel, spy) = Bound("toy.record", InvoiceLinePerson.Role, Override(Web1, InvoiceLinePerson.None));

        Run(kernel, InvoiceWeb1(), Ann);

        Assert.All(spy.Calls, c => Assert.Equal(InvoiceLinePerson.None, c.Request.Person));
        Assert.Equal(4, spy.Calls.Count);
    }

    [Fact]
    public void IL26_a_leaking_provider_refuses_the_billing_step_with_rule_result_invalid_and_nothing_is_written()
    {
        // [SCENARIO] IL26
        var (kernel, _) = Bound("toy.leak");
        var before = Everything(kernel);

        var result = kernel.Execute(Ann, CommandPlan.Of(InvoiceWeb1()));

        var error = RefusedOnTheBillingStep(result, KernelErrorCodes.RuleResultInvalid);
        Assert.Equal(
            (Slot, "toy.leak", ProjectSlots.TextNamesPerson),
            (error.Args?.GetValueOrDefault("slot"), error.Args?.GetValueOrDefault("provider"), error.Args?.GetValueOrDefault("problem")));
        Assert.Equal("rule-binding.set", error.Suggestion?.Command);
        Assert.Equal(before, Everything(kernel));
        Assert.Null(Entry(kernel, E1).InvoiceNo);
        Assert.Equal(0L, kernel.LastSequence(Company, SalesNumberSeries.Invoice));
    }

    [Fact]
    public void IL26b_a_name_in_the_entrys_own_description_passes_the_check()
    {
        // [SCENARIO] IL26b
        var spy = new InvoiceLineTextSpy();
        var kernel = new InMemoryKernel(ModuleCatalog.Build([.. AllModules(), new InvoiceLineTextToys(spy)]));
        Given(kernel, TestContexts.Default, [.. Resources(), NewWeb1(), RecordE1() with { Description = "Workshop with Mari Maasikas" }, Approve(E1), .. Roles()]);
        Given(kernel, Ann, Settings(InvoiceLinePerson.Role), new SetRuleBinding(Id(), Slot, "toy.echo"));

        var result = Bill(kernel, InvoiceWeb1());

        var line = Assert.Single(Invoice(result).Lines);
        Assert.Equal(("2026-11-02 Workshop with Mari Maasikas", (LinePersonText?)null), (line.Description, line.PersonText));
    }

    [Fact]
    public void IL27_a_person_text_under_role_refuses_the_billing_step()
    {
        // [SCENARIO] IL27, first case.
        var (kernel, _) = Bound("toy.person");
        var before = Everything(kernel);

        var error = RefusedOnTheBillingStep(kernel.Execute(Ann, CommandPlan.Of(InvoiceWeb1())), KernelErrorCodes.RuleResultInvalid);

        Assert.Equal(("toy.person", ProjectSlots.PersonTextNotAllowed), (error.Args?.GetValueOrDefault("provider"), error.Args?.GetValueOrDefault("problem")));
        Assert.Equal(before, Everything(kernel));
    }

    [Fact]
    public void IL27_a_person_text_under_name_for_an_erased_resource_refuses_the_billing_step()
    {
        // [SCENARIO] IL27, second case: company name and R1 erased (IL20's given).
        var clock = new IlClock(Start);
        var spy = new InvoiceLineTextSpy();
        var kernel = Erasable(clock, [.. AllModules(), new InvoiceLineTextToys(spy)], InvoiceLinePerson.Name, more: [new SetRuleBinding(Id(), Slot, "toy.person")]);
        Erase(kernel, clock, R1);
        var before = Everything(kernel);

        var error = RefusedOnTheBillingStep(kernel.Execute(Ann, CommandPlan.Of(InvoiceWeb1())), KernelErrorCodes.RuleResultInvalid);

        Assert.Equal(ProjectSlots.PersonTextNotAllowed, error.Args?.GetValueOrDefault("problem"));
        Assert.Equal(before, Everything(kernel));
        Assert.Null(spy.Calls.First(c => c.Request.ResourceId == R1).Request.ResourceName);
    }

    [Fact]
    public void IL28_a_provider_may_word_the_person_text_and_it_is_kept_for_the_resource()
    {
        // [SCENARIO] IL28
        var (kernel, _) = Bound("toy.initials", InvoiceLinePerson.Name);

        var result = Bill(kernel, InvoiceWeb1());

        var e1 = Invoice(result).Lines[0];
        Assert.Equal("2026-11-02 Analüütik: Requirements workshop", e1.Description);
        Assert.Equal(new LinePersonText(ProjectReadNames.Resource, R1, "2026-11-02 M.M.: Requirements workshop"), e1.PersonText);
        Assert.Equal(new LinePersonText(ProjectReadNames.Resource, R2, "2026-11-03 J.T.: Checkout page"), Invoice(result).Lines[2].PersonText);
    }

    [Fact]
    public void IL29_a_binding_to_an_uninstalled_provider_refuses_the_billing_step()
    {
        // [SCENARIO] IL29
        var (full, _) = Bound("toy.week");
        var kernel = full.Replay(ModuleCatalog.Build(AllModules()));
        var before = Everything(kernel);

        var error = RefusedOnTheBillingStep(kernel.Execute(Ann, CommandPlan.Of(InvoiceWeb1())), KernelErrorCodes.RuleProviderMissing);

        Assert.Equal("rule-binding.set", error.Suggestion?.Command);
        Assert.Equal((Slot, "toy.week"), (error.Args?.GetValueOrDefault("slot"), error.Args?.GetValueOrDefault("provider")));
        Assert.Equal(before, Everything(kernel));
    }

    [Fact]
    public void IL34_simulating_a_leak_returns_the_same_refusal_and_the_refused_step_lists_the_reactors_reads()
    {
        // [SCENARIO] IL34
        var (kernel, _) = Bound("toy.leak");
        var before = State(kernel);
        var command = InvoiceWeb1(); // one command, one id: simulate and execute must agree on the same plan

        var simulated = kernel.Simulate(Ann, CommandPlan.Of(command));

        Assert.Equal(before, State(kernel));
        var error = RefusedOnTheBillingStep(simulated, KernelErrorCodes.RuleResultInvalid);
        Assert.Equal("toy.leak", error.Args?.GetValueOrDefault("provider"));
        var reads = ReadStreams(Step<InvoiceProjectTimeAndExpenses>(simulated));
        Assert.Contains(ProjectStreams.BillingSettings(Company).ToString(), reads);
        Assert.Contains(ProjectStreams.Resource(Company, R1).ToString(), reads);
        Assert.Contains(ProjectStreams.ResourceRole(Company, RoleAnalyst).ToString(), reads);
        Assert.Contains(RuleBindings.RecordOf(Company, Slot).ToString(), reads);
        Assert.Contains(ProjectStreams.Project(Company, Web1).ToString(), reads);

        var executed = kernel.Execute(Ann, CommandPlan.Of(command));
        Assert.Equal(Describe(simulated), Describe(executed));
    }

    [Fact]
    public void IL34_the_built_in_plan_reads_the_setting_the_resources_the_roles_and_the_binding()
    {
        // Decision 8: every read of the composition enters the plan's read set (so IL30's conflicts can happen).
        var result = Bill(Il.Kernel(InvoiceLinePerson.Role), InvoiceWeb1());

        var reads = result.Steps.SelectMany(ReadStreams).ToHashSet();
        Assert.Contains(ProjectStreams.BillingSettings(Company).ToString(), reads);
        Assert.Contains(ProjectStreams.Resource(Company, R1).ToString(), reads);
        Assert.Contains(ProjectStreams.Resource(Company, R2).ToString(), reads);
        Assert.Contains(ProjectStreams.ResourceRole(Company, RoleAnalyst).ToString(), reads);
        Assert.Contains(ProjectStreams.ResourceRole(Company, RoleDev).ToString(), reads);
        Assert.Contains(RuleBindings.RecordOf(Company, Slot).ToString(), reads);
    }
}
